using System;
using System.Collections.Generic;
using UnityEngine;
using VContainer;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.DependencyInjection;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Adapters.Playable
{
    /// <summary>
    /// FacialControl のメインコンポーネント。
    /// <see cref="FacialCharacterProfileSO"/> を参照してレイヤー集約パイプラインを構築し、
    /// 確定した BlendShape 出力を <see cref="IBlendShapeOutputWriter"/> 経由で反映しながら、
    /// Expression のアクティブ化・非アクティブ化を制御する。
    /// OnEnable で自動初期化、Initialize() で手動初期化が可能。
    /// OnDisable で出力ライターと NativeArray を破棄する。
    /// </summary>
    [RequireComponent(typeof(Animator))]
    [AddComponentMenu("FacialControl/Facial Controller")]
    public class FacialController : MonoBehaviour, IBonePoseProvider, IBonePoseSource, IExpressionWeightSource
    {
        /// <summary>
        /// 同一 SkinnedMeshRenderer の重複制御を検出したときに出すログの共通接頭辞。
        /// テストおよび Editor 側の警告表示から参照する。
        /// </summary>
        public const string DuplicateOwnershipLogPrefix =
            "[FacialControl] FacialController: 同じ SkinnedMeshRenderer を複数の FacialController が制御しています";

        /// <summary>
        /// 重複制御の解決を繰り返す上限。3 つ以上が同じ renderer を掴んでいる場合に備えたループの安全弁。
        /// </summary>
        private const int MaxOwnershipResolutionIterations = 16;

        /// <summary>
        /// 統合キャラクター SO 参照。
        /// 設定されていれば SO 名から StreamingAssets/FacialControl/{name}/profile.json を自動探索し、
        /// 存在すれば JSON、不在なら SO の Inspector データから FacialProfile を構築する。
        /// </summary>
        [Tooltip("キャラクター単位の表情・入力統合 SO。これを 1 個 D&D するだけで動作する。")]
        [SerializeField]
        private FacialCharacterProfileSO _characterSO;

        /// <summary>
        /// SkinnedMeshRenderer の手動オーバーライドリスト。
        /// 空の場合は子オブジェクトから自動検索する。
        /// </summary>
        [Tooltip("SkinnedMeshRenderer のリスト（空の場合は自動検索）")]
        [SerializeField]
        private SkinnedMeshRenderer[] _skinnedMeshRenderers;

        private Animator _animator;
        private ExpressionUseCase _expressionUseCase;
        // 系2(ExpressionTriggerInputSource)ベースの active provider。リップシンクの音素差し替え等へ
        // 後期バインドで供給する（実機 InputSystem 経路の active 表情を解決するため）。
        private Layer2ActiveExpressionProvider _layer2Provider;
        private LayerUseCase _layerUseCase;
        private FacialProfile? _currentProfile;
        private string[] _blendShapeNames;
        private IBlendShapeOutputWriter _outputWriter;
        private bool _isInitialized;
        private BoneWriter _boneWriter;
        private FacialControllerLifetimeScope _childLifetimeScope;
        private IFacialOutputBus _facialOutputBus;
        private IInputSourceRegistry _inputSourceRegistry;
        private IReadOnlyList<GazeChannel> _gazeChannels = Array.Empty<GazeChannel>();
        private readonly List<string> _gazeChannelIds = new List<string>();
        private GazeSnapshot[] _gazeSnapshotBuffer = Array.Empty<GazeSnapshot>();

        // 再生中に送る目線の値を作るための、ライブの目線 channel → 記録の設定・エントリの表（HID-586）。
        private GazeChannelConfigSnapshot[] _replayGazeConfigs;
        private int[] _replayGazeLeftEntries;
        private int[] _replayGazeRightEntries;
        private DownstreamConfigSnapshot _replayGazeMapSnapshot;
        private SourceOutputFrame _replayGazeMapFrame;
        private int _replayGazeMapVersion;
        private readonly HashSet<string> _gazeSubscriptionIds =
            new HashSet<string>(StringComparer.Ordinal);
        // 宣言（Layer.inputSources）の無い後付け接続（TryBindLayerInputSource）と状態入力源登録
        // （TryRegisterLayerStateSource）の追跡。解放時に _layer2Provider から同じインスタンスを取り除くために保持する。
        // 宣言経路（registry 購読による解決・再束縛）とは独立しており、Cleanup で破棄する。
        private readonly Dictionary<(string layer, string id), IInputSource> _lateBoundLayerSources =
            new Dictionary<(string layer, string id), IInputSource>();
        private readonly Dictionary<(string layer, string id), ExpressionTriggerInputSourceBase> _lateLayerStateSources =
            new Dictionary<(string layer, string id), ExpressionTriggerInputSourceBase>();
        // 規約解決の gaze source が binding 起動後に登録される場合に備え、
        // child scope 構築時点の有効 binding slug を runtime で保持する。
        private readonly HashSet<string> _activeBindingSlugs =
            new HashSet<string>(StringComparer.Ordinal);
        // 目線(gaze)の目ボーン適用を集約する provider。各入力 binding(OSC/InputSystem/iFacialMocap)が
        // registry に登録した gaze 入力源を GazeChannelResolver 経由で解決し、単一 provider で適用する。
        private GazeBonePoseProvider _gazeBoneProvider;
        private bool _gazeEyeFallbackWarned;
        // 目線ボーン (ジョイント名 → Avatar の目線ボーン) と rest 回転・軸の resolver。初期化後最初の provider 構築時に
        // 1 回だけ作り、gaze 入力源の登録変化による再構築では使い回す (解決結果・警告をキャッシュする)。
        private GazeEyeBoneResolver _gazeEyeResolver;
        // 入力源ごとの出力の記録（HID-580）。記録していないときは null。
        private ISourceOutputFrameSink _sourceOutputSink;
        private SourceOutputFrame _sourceOutputFrame;
        private long _lastDeliveredSourceOutputFrame = -1;
        // 記録した入力源ごとの出力の再生（HID-582）。再生していないときは null。
        private ISourceOutputFrameSource _sourceOutputReplaySource;
        private DownstreamConfigSnapshot _sourceOutputReplaySnapshot;
        private SourceOutputFrame _sourceOutputReplayFrame;

        /// <summary>
        /// 初期化済みかどうか
        /// </summary>
        public bool IsInitialized => _isInitialized;

        /// <summary>
        /// 現在のプロファイル。未読み込みの場合は null。
        /// </summary>
        public FacialProfile? CurrentProfile => _currentProfile;

        /// <summary>
        /// 系1.5（weight）の遮断・注入面（Timeline のレイヤー weight トラックが使う）。未初期化時は null。
        /// </summary>
        public IWeightInjectionGate WeightInjectionGate =>
            _isInitialized ? _layerUseCase : null;

        /// <summary>
        /// 1 体ぶんの入力 source registry。未初期化時は null。
        /// </summary>
        public IInputSourceRegistry InputSourceRegistry => _inputSourceRegistry;

        /// <summary>
        /// 現在のプロファイルで解決された BlendShape の総数。未初期化時は 0。
        /// </summary>
        public int BlendShapeCount => _blendShapeNames?.Length ?? 0;

        /// <summary>
        /// 現在のプロファイルで解決された BlendShape 名（レイヤー合成の出力の並び）。未初期化時は空。
        /// </summary>
        /// <remarks>
        /// adapter binding を経由せずに 1 体ぶんの文脈（<see cref="CurrentProfile"/> / <see cref="InputSourceRegistry"/> /
        /// BlendShape 名）を読む拡張（Timeline 再生等）向け。
        /// </remarks>
        public IReadOnlyList<string> BlendShapeNames =>
            _isInitialized && _blendShapeNames != null ? _blendShapeNames : Array.Empty<string>();

        /// <summary>
        /// 初期化済みの状態（<see cref="InputSourceRegistry"/>・レイヤー構成など）を破棄する直前に通知する
        /// （再初期化・Profile の再読込・無効化・破棄のいずれでも、破棄の前に 1 回）。
        /// </summary>
        /// <remarks>
        /// adapter binding を経由せずに文脈を受け取った拡張が、registry やレイヤーへの後付け接続をこの時点で解放するために使う。
        /// 通知中は <see cref="IsInitialized"/> が true のまま。
        /// </remarks>
        public event Action<FacialController> Deinitializing;

        /// <summary>
        /// 目線ボーン (目線メニューのジョイント名 → Avatar の目線ボーンの順で、目線制御と同じ規則で解決したもの) の、
        /// Animator のルートからの相対パスを返す。REC が録画開始時に記録し、Export が Generic のモデルでも
        /// 目線ボーンを引けるようにする (HID-192)。解決できない目は null。Animator が無いときは両方 null。
        /// </summary>
        /// <remarks>
        /// 目線チャネルが複数ある場合は、各目について入力源があり実際に駆動している先頭の channel のボーンを使う
        /// (無ければ先頭から最初に解決できた channel のボーン)。目線チャネルが無い場合は Avatar の目線ボーンを使う。
        /// </remarks>
        public void GetGazeEyeBonePaths(out string leftEyeBonePath, out string rightEyeBonePath)
        {
            leftEyeBonePath = null;
            rightEyeBonePath = null;
            if (_animator == null)
            {
                return;
            }

            _gazeEyeResolver ??= GazeEyeBoneResolver.FromAnimator(_animator);
            leftEyeBonePath = ResolveGazeEyeBonePath(isLeftEye: true);
            rightEyeBonePath = ResolveGazeEyeBonePath(isLeftEye: false);
        }

        private string ResolveGazeEyeBonePath(bool isLeftEye)
        {
            // 目線制御は入力源のある channel だけを駆動するので、その目を実際に駆動している channel のボーンを優先する。
            // 駆動中の channel が無い (録画開始時点で入力源が未登録等) ときは、最初に解決できた channel のボーンを使う。
            Transform drivenBone = null;
            Transform firstBone = null;
            bool hasChannel = false;
            for (int i = 0; _gazeChannels != null && i < _gazeChannels.Count; i++)
            {
                GazeChannel channel = _gazeChannels[i];
                if (channel == null || string.IsNullOrWhiteSpace(channel.id))
                {
                    continue;
                }

                hasChannel = true;
                Transform bone = _gazeEyeResolver.Resolve(isLeftEye ? channel.leftEyeBonePath : channel.rightEyeBonePath, isLeftEye).Bone;
                if (bone == null)
                {
                    continue;
                }

                firstBone ??= bone;
                if (IsGazeEyeDriven(channel, isLeftEye))
                {
                    drivenBone = bone;
                    break;
                }
            }

            Transform resolved = drivenBone != null ? drivenBone : firstBone;
            if (!hasChannel)
            {
                GazeEyeBoneFallback fallback = _gazeEyeResolver.Fallback;
                resolved = isLeftEye ? fallback.Left.Bone : fallback.Right.Bone;
            }

            return GazeEyeBoneResolver.TryGetRelativePath(_animator.transform, resolved, out string path) ? path : null;
        }

        private bool IsGazeEyeDriven(GazeChannel channel, bool isLeftEye)
        {
            if (_inputSourceRegistry == null
                || !GazeChannelResolver.TryResolve(channel, _inputSourceRegistry, out ResolvedGazeInputSources resolved))
            {
                return false;
            }

            return (isLeftEye ? resolved.LeftSource : resolved.RightSource) != null;
        }

        /// <summary>
        /// 統合キャラクター SO の参照。
        /// </summary>
        public FacialCharacterProfileSO CharacterSO
        {
            get => _characterSO;
            set => _characterSO = value;
        }

        /// <summary>
        /// SkinnedMeshRenderer のリスト（手動オーバーライド用）
        /// </summary>
        public SkinnedMeshRenderer[] SkinnedMeshRenderers
        {
            get => _skinnedMeshRenderers;
            set => _skinnedMeshRenderers = value;
        }

        // ================================================================
        // ライフサイクル
        // ================================================================

        private void OnEnable()
        {
            // 統合 SO が設定されていれば自動初期化を試みる。
            if (_characterSO != null)
            {
                Initialize();
            }
        }

        private void OnDisable()
        {
            Cleanup();
        }

        private void LateUpdate()
        {
            if (!_isInitialized || _layerUseCase == null)
                return;

            // Aggregator パイプラインを 1 フレーム分進める。
            // sourceIdx=0 の LayerExpressionSource は ExpressionUseCase.GetActiveExpressions から駆動、
            // sourceIdx=1+ の IInputSource (input / osc 等) は
            // 各アダプタの TriggerOn/Off または WriteTick 経由で駆動される。
            float deltaTime = Time.deltaTime;
            _layerUseCase.UpdateWeights(deltaTime);

            // 記録の再生中（HID-582）: ライブの入力源は回したまま、出力だけを記録のフレームから計算し直した値にする。
            AdvanceSourceOutputReplay(deltaTime);

            // Aggregator 出力（正規化済み 0..1）を出力ライター経由で BlendShape に転写する。
            var output = _layerUseCase.BlendedOutputSpan;

            _outputWriter?.Write(output);

            // BoneWriter は LateUpdate 末尾で適用する（Animator → BlendShape → BoneWriter の順）。
            PublishFacialOutput(output);

            _boneWriter?.Apply();

            // 目線の目ボーン適用は BoneWriter(頭部等)の後（Animator → BlendShape → BoneWriter → 目ボーン）。
            _gazeBoneProvider?.Apply();

            // 入力源ごとの出力の記録（HID-580）: 合成と目線の適用が済んだフレームを 1 回だけ渡す。
            DeliverCapturedSourceOutputFrame();
        }

        // ================================================================
        // 入力源ごとの出力の記録（HID-580）
        // ================================================================

        /// <summary>入力源ごとの出力を記録中か。</summary>
        public bool IsCapturingSourceOutput => _sourceOutputSink != null;

        /// <summary>
        /// 入力源ごとの出力の記録を始める（HID-580。REC の記録点）。
        /// </summary>
        /// <remarks>
        /// <para>
        /// レイヤー合成で、全入力源の出力（<c>TryWriteValues</c> が書いた値）と付随情報（validity・ContributeMask・補間率・
        /// Expression ごとの適用度・active な Expression の集合）を記録する。利用者が自作した <see cref="IInputSource"/> も、
        /// レイヤーに接続されていれば何も登録せずに記録される。Aggregator を通らない目線の入力・レイヤー weight・
        /// 抑止だけに登録された状態入力源も同じフレームに入る。
        /// </para>
        /// <para>
        /// 開始時に <see cref="ISourceOutputFrameSink.OnCaptureStarted"/> へ下流の再計算が読む設定のスナップショットを渡し、
        /// 次の LateUpdate から毎フレーム <see cref="ISourceOutputFrameSink.OnFrameCaptured"/> を呼ぶ（フレーム境界で始まる）。
        /// 再初期化・無効化・破棄では記録を止めて <see cref="ISourceOutputFrameSink.OnCaptureStopped"/> を呼ぶ。
        /// </para>
        /// </remarks>
        /// <param name="sink">記録を受け取る口。</param>
        /// <returns>始めたら true。未初期化、または既に記録中なら false。</returns>
        public bool TryStartSourceOutputCapture(ISourceOutputFrameSink sink)
        {
            if (sink == null)
            {
                throw new ArgumentNullException(nameof(sink));
            }

            if (!_isInitialized || _layerUseCase == null || _sourceOutputSink != null)
            {
                return false;
            }

            SourceOutputFrame frame = _layerUseCase.StartSourceOutputCapture();
            _sourceOutputSink = sink;
            _sourceOutputFrame = frame;
            _lastDeliveredSourceOutputFrame = frame.FrameIndex;
            AttachGazeSourceOutputCapture();
            sink.OnCaptureStarted(_layerUseCase.CreateDownstreamConfigSnapshot(BuildGazeConfigSnapshots()), frame);
            return true;
        }

        /// <summary>入力源ごとの出力の記録を止める。記録していなければ何もしない。</summary>
        public void StopSourceOutputCapture()
        {
            ISourceOutputFrameSink sink = _sourceOutputSink;
            if (sink == null)
            {
                return;
            }

            _sourceOutputSink = null;
            _sourceOutputFrame = null;
            _lastDeliveredSourceOutputFrame = -1;
            _layerUseCase?.StopSourceOutputCapture();
            _gazeBoneProvider?.SetSourceOutputCapture(null);
            sink.OnCaptureStopped();
        }

        // ================================================================
        // 記録した入力源ごとの出力の再生（HID-582）
        // ================================================================

        /// <summary>記録した入力源ごとの出力を再生中か。</summary>
        public bool IsReplayingSourceOutput => _sourceOutputReplaySource != null;

        /// <summary>
        /// 記録した入力源ごとの出力の再生を始める（HID-582。REC の再生）。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 次の LateUpdate から毎フレーム <see cref="ISourceOutputFrameSource.AdvanceFrame"/> を 1 回呼び（フレーム境界で始まる）、
        /// 返したフレームの入力源ごとの出力から、下流（レイヤー内の和と clamp・OverrideMask・レイヤー間の合成・抑止・
        /// 目線のボーン）を <paramref name="snapshot"/>（記録の開始時の設定）でライブと同じ計算で作り直して出力する。
        /// 今の Profile の合成設定は読まない。
        /// </para>
        /// <para>
        /// ライブの入力源は差し替えず、毎フレーム回したまま出力だけを止める。<see cref="StopSourceOutputReplay"/> で
        /// ライブの出力にそのまま戻る。再生中の <see cref="TryGetExpressionWeight"/> は記録の適用度から計算した値を返す。
        /// 再初期化・無効化・破棄では再生を止めて <see cref="ISourceOutputFrameSource.OnReplayStopped"/> を呼ぶ。
        /// </para>
        /// </remarks>
        /// <returns>始めたら true。未初期化、または既に再生中なら false。</returns>
        public bool TryStartSourceOutputReplay(DownstreamConfigSnapshot snapshot, ISourceOutputFrameSource source)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (!_isInitialized || _layerUseCase == null || _sourceOutputReplaySource != null)
            {
                return false;
            }

            _layerUseCase.StartSourceOutputReplay(snapshot);
            _sourceOutputReplaySource = source;
            _sourceOutputReplaySnapshot = snapshot;
            _sourceOutputReplayFrame = null;
            InvalidateReplayGazeMap();

            // 記録した目線の channel を、今の目線の入力源の有無にかかわらず駆動できるよう provider を作り直す。
            if (snapshot.GazeChannels.Count > 0)
            {
                SetupGazeBoneProvider();
            }

            return true;
        }

        // 記録の再生中に、記録の開始時の設定に含まれる目線の channel か。
        private bool IsReplayedGazeChannel(string channelId)
        {
            DownstreamConfigSnapshot snapshot = _sourceOutputReplaySnapshot;
            if (snapshot == null || channelId == null)
            {
                return false;
            }

            var channels = snapshot.GazeChannels;
            for (int i = 0; i < channels.Count; i++)
            {
                if (string.Equals(channels[i].ChannelId, channelId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>記録の再生を止めてライブの出力に戻す。再生していなければ何もしない。</summary>
        public void StopSourceOutputReplay()
        {
            ISourceOutputFrameSource source = _sourceOutputReplaySource;
            if (source == null)
            {
                return;
            }

            DownstreamConfigSnapshot snapshot = _sourceOutputReplaySnapshot;
            _sourceOutputReplaySource = null;
            _sourceOutputReplaySnapshot = null;
            _sourceOutputReplayFrame = null;
            InvalidateReplayGazeMap();
            _layerUseCase?.StopSourceOutputReplay();
            if (snapshot != null && snapshot.GazeChannels.Count > 0 && _isInitialized)
            {
                // 再生のためだけに駆動していた目を外し、ライブの目線の provider に戻す。
                SetupGazeBoneProvider();
            }
            else
            {
                _gazeBoneProvider?.SetReplay(null, null);
            }

            source.OnReplayStopped();
        }

        private void AdvanceSourceOutputReplay(float deltaTime)
        {
            ISourceOutputFrameSource source = _sourceOutputReplaySource;
            if (source == null)
            {
                return;
            }

            SourceOutputFrame frame = source.AdvanceFrame(deltaTime);

            // AdvanceFrame の中（完了通知のハンドラー等）で再生が止められた・別の再生に替えられたら、
            // 戻ってきたフレームは適用しない（止めた後の目線を記録のフレームに固定しないため）。
            if (!ReferenceEquals(_sourceOutputReplaySource, source))
            {
                return;
            }

            if (frame != null)
            {
                _layerUseCase.ApplyRecordedFrame(frame);
                if (!ReferenceEquals(frame, _sourceOutputReplayFrame))
                {
                    _sourceOutputReplayFrame = frame;
                    _gazeBoneProvider?.SetReplay(frame, _sourceOutputReplaySnapshot);
                }
            }
        }

        // 目線の provider（gaze 入力源の登録変化で作り直される）を再生中のフレームへつなぎ直す。
        private void AttachGazeSourceOutputReplay()
        {
            if (_gazeBoneProvider != null && _sourceOutputReplayFrame != null)
            {
                _gazeBoneProvider.SetReplay(_sourceOutputReplayFrame, _sourceOutputReplaySnapshot);
            }
        }

        private void DeliverCapturedSourceOutputFrame()
        {
            ISourceOutputFrameSink sink = _sourceOutputSink;
            SourceOutputFrame frame = _sourceOutputFrame;
            if (sink == null || frame == null || frame.FrameIndex == _lastDeliveredSourceOutputFrame)
            {
                return;
            }

            _lastDeliveredSourceOutputFrame = frame.FrameIndex;
            sink.OnFrameCaptured(frame);
        }

        // 目線の provider（gaze 入力源の登録変化で作り直される）を記録先へつなぐ。provider が無ければ目線のエントリは空にする。
        private void AttachGazeSourceOutputCapture()
        {
            SourceOutputFrame frame = _sourceOutputFrame;
            if (frame == null)
            {
                return;
            }

            if (_gazeBoneProvider != null)
            {
                _gazeBoneProvider.SetSourceOutputCapture(frame);
            }
            else
            {
                frame.SetGazeLayout(Array.Empty<string>(), Array.Empty<bool>());
            }
        }

        private GazeChannelConfigSnapshot[] BuildGazeConfigSnapshots()
        {
            var snapshots = new List<GazeChannelConfigSnapshot>();
            for (int i = 0; _gazeChannels != null && i < _gazeChannels.Count; i++)
            {
                GazeChannel channel = _gazeChannels[i];
                if (channel == null || string.IsNullOrWhiteSpace(channel.id))
                {
                    continue;
                }

                var biases = new List<GazeBiasConfigSnapshot>();
                for (int b = 0; channel.expressionBiases != null && b < channel.expressionBiases.Count; b++)
                {
                    GazeExpressionBiasEntry entry = channel.expressionBiases[b];
                    if (entry != null && !string.IsNullOrEmpty(entry.expressionId))
                    {
                        biases.Add(new GazeBiasConfigSnapshot(entry.expressionId, GazeExpressionBias.ToInputAmount(entry.amount)));
                    }
                }

                snapshots.Add(new GazeChannelConfigSnapshot(
                    channel.id,
                    channel.lookUpAngle,
                    channel.lookDownAngle,
                    channel.outerYawAngle,
                    channel.innerYawAngle,
                    biases));
            }

            return snapshots.ToArray();
        }

        /// <summary>
        /// 手動初期化。<see cref="_characterSO"/> からプロファイルを読み込み、
        /// レイヤー集約パイプラインと出力ライターを構築する。SO 未設定の場合は何もしない。
        /// </summary>
        public void Initialize()
        {
            if (_characterSO == null)
            {
                return;
            }

            // Animator 取得
            _animator = GetComponent<Animator>();
            if (_animator == null)
            {
                Debug.LogWarning("Animator コンポーネントが見つかりません。初期化をスキップします。");
                return;
            }

            // SkinnedMeshRenderer を取得
            var renderers = ResolveSkinnedMeshRenderers();
            if (renderers.Length == 0)
            {
                Debug.LogWarning("SkinnedMeshRenderer が見つかりません。初期化をスキップします。");
                return;
            }

            // 同じ renderer を別の FacialController が既に制御していないか確認する。
            // 譲る側になった場合はこのコンポーネントが無効化され、初期化は行われない。
            if (!TryClaimRendererOwnership(renderers))
            {
                return;
            }

            // BlendShape 名を収集
            _blendShapeNames = CollectBlendShapeNames(renderers);

            // 統合 SO からプロファイルを構築。
            FacialProfile profile = LoadProfileFromCharacterSO(_characterSO);

            InitializeInternal(profile);
        }

        /// <summary>
        /// テスト・内部用: FacialProfile を直接指定して初期化する。
        /// JSON ファイルパスを経由せずにインメモリのプロファイルで初期化できる。
        /// </summary>
        /// <param name="profile">使用するプロファイル</param>
        public void InitializeWithProfile(FacialProfile profile)
        {
            // Animator 取得
            _animator = GetComponent<Animator>();
            if (_animator == null)
            {
                Debug.LogWarning("Animator コンポーネントが見つかりません。初期化をスキップします。");
                return;
            }

            // SkinnedMeshRenderer を取得
            var renderers = ResolveSkinnedMeshRenderers();

            if (!TryClaimRendererOwnership(renderers))
            {
                return;
            }

            // BlendShape 名を収集
            _blendShapeNames = CollectBlendShapeNames(renderers);

            InitializeInternal(profile);
        }

        private void InitializeInternal(FacialProfile profile)
        {
            // 既存のリソースがあればクリーンアップ (Registry の Dispose を含む)
            Cleanup();

            _currentProfile = profile;
            _expressionUseCase = new ExpressionUseCase(profile);
            _layer2Provider = new Layer2ActiveExpressionProvider(profile);

            var blendShapeNames = _blendShapeNames ?? Array.Empty<string>();
            var renderers = _skinnedMeshRenderers ?? Array.Empty<SkinnedMeshRenderer>();
            _outputWriter = new SkinnedMeshRendererBlendShapeWriter(renderers, blendShapeNames);

            // VContainer の per-FC child scope を無条件で build する。
            // 各 binding の OnStart は VContainer の IInitializable 経由で同期的に呼ばれ、
            // 自身の IInputSource を child scope の InputSourceRegistry に slug ベースで登録する。
            IReadOnlyList<AdapterBindingBase> bindings = BuildAdapterBindingsChildScope(profile, blendShapeNames);

            // binding が「既存レイヤーへ足す」と宣言した入力源を補う。Profile アセットは書き換えない。
            InputSourceDeclaration[][] layerInputSources = ResolveEffectiveLayerInputSources(profile, bindings);

            // レイヤー宣言を child scope 内 InputSourceRegistry 経由で IInputSource に解決する。
            var additionalSources = ResolveLayerInputSourcesFromRegistry(
                profile,
                layerInputSources,
                out List<string> declaredSourceIds);

            // active 表情の取得を系2(ExpressionTriggerInputSource)ベースにする。
            // adapter binding の入力源は child scope build 時点（additionalSources 解決前）に
            // _layer2Provider を受け取っているため、解決済みの系2 群をここで後期バインドで流し込む。
            PopulateLayer2Provider(profile, additionalSources);

            // LayerUseCase に組み立て済み IInputSource 列を注入し、
            // 内部で LayerInputSourceRegistry / LayerInputSourceAggregator を再構築させる。
            _layerUseCase = new LayerUseCase(profile, _expressionUseCase, blendShapeNames, additionalSources, declaredSourceIds);

            // BoneWriter を生成・初期化。
            SetupBoneWriter(profile);

            // 目線の目ボーン provider を構築。child scope build 済み・_inputSourceRegistry キャッシュ済みで、
            // 各 binding が登録した gaze 入力源(osc:eye_look 等)を registry から解決できる。
            SetupGazeBoneProvider();
            SetupInputSourceRebindIntegration(profile, layerInputSources, additionalSources);

            // Cleanup() が冒頭で登録を解除しているため、初期化完了後に登録し直す。
            FacialControllerRendererOwnership.Register(this, renderers);

            _isInitialized = true;
        }

        private IReadOnlyList<AdapterBindingBase> BuildAdapterBindingsChildScope(FacialProfile profile, string[] blendShapeNames)
        {
            // 無効の binding は child scope に載せず、gaze 設定・slug 解決の対象からも外す（設定値は SO に残る）。
            IReadOnlyList<AdapterBindingBase> bindings = AdapterBindingBase.SelectEnabled(
                _characterSO != null ? _characterSO.AdapterBindings : null);

            IReadOnlyList<GazeChannel> gazeChannels =
                _characterSO != null && _characterSO.GazeChannels != null
                    ? _characterSO.GazeChannels
                    : Array.Empty<GazeChannel>();

            CacheActiveBindingSlugs(bindings);

            _facialOutputBus = null;
            _inputSourceRegistry = null;
            _gazeChannels = gazeChannels ?? Array.Empty<GazeChannel>();
            InvalidateReplayGazeMap();
            _gazeChannelIds.Clear();
            for (int i = 0; i < _gazeChannels.Count; i++)
            {
                if (_gazeChannels[i] != null && !string.IsNullOrEmpty(_gazeChannels[i].id))
                    _gazeChannelIds.Add(_gazeChannels[i].id);
            }
            EnsureGazeSnapshotBufferCapacity(_gazeChannels.Count);

            ConfigureAdapterBindingsWithGazeChannels(bindings);

            var appScope = FacialControlAppLifetimeScope.GetOrCreate();
            if (appScope == null)
            {
                Debug.LogWarning(
                    "[FacialControl] FacialController: FacialControlAppLifetimeScope が取得できないため child scope build をスキップします。");
                return bindings;
            }

            // _characterSO が null または AdapterBindings が空でも child scope は build する
            // （新 binding 経路一本化: 無条件 build）。
            // bindings が無い場合は空 list を渡して InputSourceRegistry のみ container に登録される。
            try
            {
                _childLifetimeScope = FacialControllerLifetimeScope.Build(
                    appScope,
                    profile,
                    blendShapeNames,
                    bindings,
                    gameObject,
                    childScopeName: name,
                    activeExpressionProvider: _layer2Provider);
                CacheChildScopeServices();
            }
            catch (Exception ex)
            {
                Debug.LogError(
                    $"[FacialControl] FacialController: child LifetimeScope の build に失敗しました: {ex}");
                _childLifetimeScope = null;
            }

            return bindings;
        }

        private static InputSourceDeclaration[][] ResolveEffectiveLayerInputSources(
            FacialProfile profile,
            IReadOnlyList<AdapterBindingBase> bindings)
        {
            var warnings = new List<string>();
            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(profile, bindings, warnings);
            for (int i = 0; i < warnings.Count; i++)
            {
                Debug.LogWarning($"[FacialControl] FacialController: {warnings[i]}");
            }

            return result;
        }

        private void ConfigureAdapterBindingsWithGazeChannels(IReadOnlyList<AdapterBindingBase> bindings)
        {
            if (bindings == null || bindings.Count == 0)
            {
                return;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                AdapterBindingBase binding = bindings[i];
                if (binding == null)
                {
                    continue;
                }

                if (binding is IGazeChannelConsumer consumer)
                {
                    consumer.ConfigureGazeChannels(_gazeChannelIds);
                }
            }
        }

        private void CacheChildScopeServices()
        {
            if (_childLifetimeScope == null || _childLifetimeScope.Container == null)
            {
                return;
            }

            _childLifetimeScope.Container.TryResolve<IFacialOutputBus>(out _facialOutputBus);
            _childLifetimeScope.Container.TryResolve<IInputSourceRegistry>(out _inputSourceRegistry);
        }

        private void PublishFacialOutput(ReadOnlySpan<float> postBlendValues)
        {
            if (_facialOutputBus == null || !_facialOutputBus.HasObservers)
            {
                return;
            }

            ReadOnlySpan<GazeSnapshot> gazeSnapshots = BuildGazeSnapshotSpan();
            _facialOutputBus.Publish(postBlendValues, gazeSnapshots);
        }

        private ReadOnlySpan<GazeSnapshot> BuildGazeSnapshotSpan()
        {
            // 記録の再生中（HID-582）は、BlendShape と同じく目線の値も記録から計算し直したものを送る（HID-586）。
            if (_sourceOutputReplayFrame != null && _sourceOutputReplaySnapshot != null)
            {
                return BuildReplayedGazeSnapshotSpan(_sourceOutputReplayFrame, _sourceOutputReplaySnapshot);
            }

            if (_gazeChannels == null || _gazeChannels.Count == 0 || _inputSourceRegistry == null)
            {
                return Array.Empty<GazeSnapshot>();
            }

            EnsureGazeSnapshotBufferCapacity(_gazeChannels.Count);

            int count = 0;
            for (int i = 0; i < _gazeChannels.Count; i++)
            {
                if (TryBuildGazeSnapshot(_gazeChannels[i], out GazeSnapshot snapshot))
                {
                    _gazeSnapshotBuffer[count] = snapshot;
                    count++;
                }
            }

            return new ReadOnlySpan<GazeSnapshot>(_gazeSnapshotBuffer, 0, count);
        }

        // 再生中に送る目線の値を、ライブの TryBuildGazeSnapshot と同じ規則（ライブの目線 channel ごとに、左目の入力 →
        // 無ければ右目の入力、バイアスは適用度から）で、記録した目線の入力と記録の開始時の設定から作る。
        // 走査するのはライブの channel（プロファイルの設定）だけで、channel → 記録のエントリの対応はレイアウトが
        // 変わったときだけ作り直す（記録の channel 数・エントリ数に比例した処理を毎フレームしない）。
        // 記録に入るのは目線ボーンを解決できた目の入力だけなので、記録にエントリの無い目にライブの入力源があるときは、
        // その目を記録から再現できない。このときは channel ごとライブの入力源を読む（再生前と同じ）。
        private ReadOnlySpan<GazeSnapshot> BuildReplayedGazeSnapshotSpan(SourceOutputFrame frame, DownstreamConfigSnapshot snapshot)
        {
            if (_gazeChannels == null || _gazeChannels.Count == 0)
            {
                return Array.Empty<GazeSnapshot>();
            }

            EnsureGazeSnapshotBufferCapacity(_gazeChannels.Count);
            EnsureReplayGazeMap(frame, snapshot);

            int count = 0;
            for (int i = 0; i < _gazeChannels.Count; i++)
            {
                GazeChannel channel = _gazeChannels[i];
                GazeChannelConfigSnapshot config = _replayGazeConfigs[i];
                if (channel == null || string.IsNullOrEmpty(channel.id))
                {
                    continue;
                }

                if (config == null)
                {
                    // 記録の開始時に無かった channel は記録から計算できないので、ライブの値を送る。
                    if (TryBuildGazeSnapshot(channel, out GazeSnapshot live))
                    {
                        _gazeSnapshotBuffer[count] = live;
                        count++;
                    }

                    continue;
                }

                bool hasBias = GazeExpressionBias.HasSnapshotEntries(config);
                bool hasInput = TryReadReplayedGazeInput(
                    frame, channel, _replayGazeLeftEntries[i], _replayGazeRightEntries[i], out float x, out float y);
                if (!hasInput && !hasBias)
                {
                    continue;
                }

                if (hasBias)
                {
                    y = GazeExpressionBias.ApplyToYFromSnapshot(config, this, y);
                }

                _gazeSnapshotBuffer[count] = new GazeSnapshot(channel.id, x, y);
                count++;
            }

            return new ReadOnlySpan<GazeSnapshot>(_gazeSnapshotBuffer, 0, count);
        }

        // 左目 → 右目の順に、記録のエントリがあればその入力、無ければライブの入力源の有無で決める。
        private bool TryReadReplayedGazeInput(
            SourceOutputFrame frame, GazeChannel channel, int leftEntry, int rightEntry, out float x, out float y)
        {
            x = 0f;
            y = 0f;
            IAnalogInputSource liveLeft = null;
            IAnalogInputSource liveRight = null;
            if ((leftEntry < 0 || rightEntry < 0)
                && _inputSourceRegistry != null
                && GazeChannelResolver.TryResolve(channel, _inputSourceRegistry, out ResolvedGazeInputSources sources))
            {
                liveLeft = sources.LeftSource;
                liveRight = sources.RightSource;
            }

            if (leftEntry >= 0)
            {
                if (TryReadGazeEntry(frame, leftEntry, out x, out y))
                {
                    return true;
                }
            }
            else if (liveLeft != null)
            {
                return ReadLiveGaze(liveLeft, liveRight, out x, out y);
            }

            if (rightEntry >= 0)
            {
                return TryReadGazeEntry(frame, rightEntry, out x, out y);
            }

            // 左目は記録どおり入力なし（またはライブにも入力源が無い）。右目は記録が無いのでライブの入力源を読む。
            return GazeInputReader.TryReadXY(liveRight, out x, out y);
        }

        private static bool ReadLiveGaze(IAnalogInputSource left, IAnalogInputSource right, out float x, out float y)
        {
            return GazeInputReader.TryReadXY(left, out x, out y)
                || GazeInputReader.TryReadXY(right, out x, out y);
        }

        private static bool TryReadGazeEntry(SourceOutputFrame frame, int entry, out float x, out float y)
        {
            if (frame.IsGazePresent(entry) && frame.IsGazeValid(entry))
            {
                x = frame.GetGazeX(entry);
                y = frame.GetGazeY(entry);
                return true;
            }

            x = 0f;
            y = 0f;
            return false;
        }

        // ライブの目線 channel ごとに、記録の開始時の設定と、記録の目線のエントリ（左右それぞれ最初に一致したもの）を引く表。
        // 設定は再生の開始時（または channel 数が変わったとき）、エントリはレイアウトが変わったときだけ引き直す（確保しない）。
        private void EnsureReplayGazeMap(SourceOutputFrame frame, DownstreamConfigSnapshot snapshot)
        {
            int channelCount = _gazeChannels.Count;
            bool resized = _replayGazeConfigs == null || _replayGazeConfigs.Length != channelCount;
            if (resized)
            {
                _replayGazeConfigs = new GazeChannelConfigSnapshot[channelCount];
                _replayGazeLeftEntries = new int[channelCount];
                _replayGazeRightEntries = new int[channelCount];
            }

            if (resized || !ReferenceEquals(snapshot, _replayGazeMapSnapshot))
            {
                _replayGazeMapSnapshot = snapshot;
                for (int i = 0; i < channelCount; i++)
                {
                    GazeChannel channel = _gazeChannels[i];
                    _replayGazeConfigs[i] = channel == null ? null : FindGazeConfigSnapshot(snapshot, channel.id);
                }
            }

            if (resized || !ReferenceEquals(frame, _replayGazeMapFrame) || frame.LayoutVersion != _replayGazeMapVersion)
            {
                _replayGazeMapFrame = frame;
                _replayGazeMapVersion = frame.LayoutVersion;
                for (int i = 0; i < channelCount; i++)
                {
                    GazeChannel channel = _gazeChannels[i];
                    string channelId = channel != null ? channel.id : null;
                    int left = -1;
                    int right = -1;
                    for (int e = 0; channelId != null && e < frame.GazeCount && (left < 0 || right < 0); e++)
                    {
                        if (!string.Equals(frame.GetGazeChannelId(e), channelId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (frame.IsGazeLeftEye(e))
                        {
                            if (left < 0) left = e;
                        }
                        else if (right < 0)
                        {
                            right = e;
                        }
                    }

                    _replayGazeLeftEntries[i] = left;
                    _replayGazeRightEntries[i] = right;
                }
            }
        }

        // 目線 channel の並び・id（再初期化）や再生する記録が変わったら、対応表を作り直させる。
        private void InvalidateReplayGazeMap()
        {
            _replayGazeConfigs = null;
            _replayGazeLeftEntries = null;
            _replayGazeRightEntries = null;
            _replayGazeMapSnapshot = null;
            _replayGazeMapFrame = null;
        }
        private static GazeChannelConfigSnapshot FindGazeConfigSnapshot(DownstreamConfigSnapshot snapshot, string channelId)
        {
            if (snapshot == null || string.IsNullOrEmpty(channelId))
            {
                return null;
            }

            var channels = snapshot.GazeChannels;
            for (int c = 0; c < channels.Count; c++)
            {
                if (channels[c] != null && string.Equals(channels[c].ChannelId, channelId, StringComparison.Ordinal))
                {
                    return channels[c];
                }
            }

            return null;
        }

        private void EnsureGazeSnapshotBufferCapacity(int count)
        {
            if (_gazeSnapshotBuffer == null || _gazeSnapshotBuffer.Length != count)
            {
                _gazeSnapshotBuffer = count == 0
                    ? Array.Empty<GazeSnapshot>()
                    : new GazeSnapshot[count];
            }
        }

        private bool TryBuildGazeSnapshot(GazeChannel channel, out GazeSnapshot snapshot)
        {
            snapshot = default;
            if (channel == null || string.IsNullOrEmpty(channel.id))
            {
                return false;
            }

            // 目線バイアス (HID-532) を持つ channel は、目線の入力が無くても y = 0 からバイアス分を下げた値を送る
            // (目線ボーンと同じ値。受信側では Expression が動かず適用度 0 なので、受け取った値がそのまま使われる)。
            bool hasBias = GazeExpressionBias.HasEntries(channel);
            float x = 0f;
            float y = 0f;
            bool hasInput = GazeChannelResolver.TryResolve(
                    channel,
                    _inputSourceRegistry,
                    out ResolvedGazeInputSources sources)
                && (GazeInputReader.TryReadXY(sources.LeftSource, out x, out y)
                    || GazeInputReader.TryReadXY(sources.RightSource, out x, out y));
            if (!hasInput && !hasBias)
            {
                return false;
            }

            if (hasBias)
            {
                y = GazeExpressionBias.ApplyToY(channel, this, y);
            }

            snapshot = new GazeSnapshot(channel.id, x, y);
            return true;
        }

        private List<(int layerIdx, IInputSource source)> ResolveLayerInputSourcesFromRegistry(
            FacialProfile profile,
            InputSourceDeclaration[][] layerInputSources,
            out List<string> declaredIds)
        {
            var result = new List<(int layerIdx, IInputSource source)>();
            declaredIds = new List<string>();
            if (_inputSourceRegistry == null)
            {
                return result;
            }

            ReadOnlySpan<InputSourceDeclaration[]> layerInputSourcesSpan = layerInputSources;
            int layerCount = profile.Layers.Length;
            int declarationLayers = layerInputSourcesSpan.Length;
            int upper = layerCount < declarationLayers ? layerCount : declarationLayers;

            for (int l = 0; l < upper; l++)
            {
                var declarations = layerInputSourcesSpan[l];
                if (declarations == null || declarations.Length == 0)
                {
                    continue;
                }

                for (int d = 0; d < declarations.Length; d++)
                {
                    var decl = declarations[d];
                    if (_inputSourceRegistry.TryResolve(decl.Id, out var source) && source != null)
                    {
                        result.Add((l, source));
                        declaredIds.Add(decl.Id);
                    }
                    else
                    {
                        Debug.LogWarning(
                            $"FacialController: inputSource id '{decl.Id ?? "<null>"}' を InputSourceRegistry で解決できないため layer {l} でスキップします。 後から登録された場合は購読経由で layer へ後付けバインドします。");
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// 解決済みの追加入力源のうち系2（<see cref="Hidano.FacialControl.Domain.Services.ExpressionTriggerInputSourceBase"/>）を
        /// レイヤー名付きで <see cref="_layer2Provider"/> に後期バインドする。
        /// adapter binding の入力源は本メソッド実行前に空の provider を受け取っているため、
        /// ここで実体を流し込むことで実機 InputSystem 経路の active 表情がリップシンクの音素差し替え等に反映される。
        /// </summary>
        private void PopulateLayer2Provider(
            FacialProfile profile,
            System.Collections.Generic.List<(int layerIdx, Hidano.FacialControl.Domain.Interfaces.IInputSource source)> additionalSources)
        {
            if (_layer2Provider == null || additionalSources == null)
            {
                return;
            }

            var layerSpan = profile.Layers.Span;
            var list = new System.Collections.Generic.List<(string, Hidano.FacialControl.Domain.Services.ExpressionTriggerInputSourceBase)>(additionalSources.Count);
            for (int i = 0; i < additionalSources.Count; i++)
            {
                var entry = additionalSources[i];
                if (entry.source is Hidano.FacialControl.Domain.Services.ExpressionTriggerInputSourceBase trigger
                    && (uint)entry.layerIdx < (uint)layerSpan.Length)
                {
                    list.Add((layerSpan[entry.layerIdx].Name, trigger));
                }
            }

            _layer2Provider.SetSources(list);
        }

        private void SetupBoneWriter(FacialProfile profile)
        {
            if (_animator == null)
            {
                return;
            }

            var resolver = new BoneTransformResolver(_animator.transform);
            _boneWriter = new BoneWriter(resolver, _animator);

            // basisBoneName は Humanoid Avatar から解決し、未設定 / 非 Humanoid は "Head" をデフォルトとする。
            string basisBoneName = "Head";
            if (_animator.avatar != null && _animator.avatar.isHuman)
            {
                var resolved = HumanoidBoneAutoAssigner.ResolveBasisBoneName(_animator);
                if (!string.IsNullOrEmpty(resolved))
                {
                    basisBoneName = resolved;
                }
            }

            // 初期 BoneSnapshot 列は profile に保持しない設計のため空で初期化する。
            // analog-input-binding 等が後から SetActiveBoneSnapshots で流す。
            _boneWriter.Initialize(ReadOnlyMemory<BoneSnapshot>.Empty, basisBoneName);
        }

        /// <summary>
        /// profile の GazeChannel 群と registry 登録済みの gaze 入力源から、
        /// 目ボーンへ localRotation を直接書き込む単一の <see cref="GazeBonePoseProvider"/> を構築する。
        /// </summary>
        /// <remarks>
        /// 目ボーン適用の責務は本メソッド（core の FacialController）に集約する。各入力 binding
        /// (OSC / InputSystem / iFacialMocap) は gaze 入力源を registry に登録するのみで、
        /// 目ボーンは回さない。入力源は GazeChannelResolver が
        /// <c>{slug}:{expressionId}</c>（および <c>.left/.right</c>）で解決するため入力方式に依存せず、
        /// 目線メニューの可動範囲はどの入力にも同じく効く。目線ボーンはジョイント名 → Avatar の目線ボーンの順で
        /// 解決し、どちらも無い目は駆動せず警告を 1 回だけ出す。
        /// </remarks>
        private void SetupGazeBoneProvider()
        {
            SetupGazeBoneProviderCore();
            AttachGazeSourceOutputCapture();
            AttachGazeSourceOutputReplay();
        }

        private void SetupGazeBoneProviderCore()
        {
            if (_gazeBoneProvider != null)
            {
                _gazeBoneProvider.Dispose();
                _gazeBoneProvider = null;
            }

            if (_animator == null || _inputSourceRegistry == null
                || _gazeChannels == null || _gazeChannels.Count == 0)
            {
                return;
            }

            // 目線ボーンの解決と rest 回転・軸の導出 (元のアセットデータから) は resolver がキャッシュし、
            // 毎フレームは解決しない。先行 provider は上で Dispose 済みのため、目ボーンは書込み前の回転に戻っている。
            _gazeEyeResolver ??= GazeEyeBoneResolver.FromAnimator(_animator);

            var gazeBoneBindings = new List<GazeBoneBinding>();
            for (int i = 0; i < _gazeChannels.Count; i++)
            {
                GazeChannel channel = _gazeChannels[i];
                if (channel == null || string.IsNullOrWhiteSpace(channel.id))
                {
                    continue;
                }

                // 記録の再生中（HID-582）は、記録した channel を今の入力源の有無にかかわらず両目とも駆動する
                // （キャプチャ機器をつながずに保存済みテイクを再生しても、記録の目線で目を回す）。
                bool replayTarget = IsReplayedGazeChannel(channel.id);
                if (!GazeChannelResolver.TryResolve(
                        channel,
                        _inputSourceRegistry,
                        out ResolvedGazeInputSources resolved))
                {
                    // 目線の入力源が無くても、目線バイアス (HID-532) を持つ channel は y = 0 からバイアス分だけ下げる。
                    if (replayTarget || GazeExpressionBias.HasEntries(channel))
                    {
                        gazeBoneBindings.Add(new GazeBoneBinding(channel, null, null, replayTarget));
                    }

                    continue;
                }

                gazeBoneBindings.Add(new GazeBoneBinding(channel, resolved.LeftSource, resolved.RightSource, replayTarget));
            }

            if (gazeBoneBindings.Count == 0)
            {
                return;
            }

            _gazeBoneProvider = new GazeBonePoseProvider(_gazeEyeResolver, gazeBoneBindings, this);

            // provider は gaze 入力源の登録変化のたびに再構築されるため、警告は初期化 1 回につき 1 度に抑える。
            if (_gazeBoneProvider.HasUnresolvedFallbackEye && !_gazeEyeFallbackWarned)
            {
                _gazeEyeFallbackWarned = true;
                Debug.LogWarning(
                    $"[FacialControl] '{name}' の目線ボーンを解決できない (ジョイント名が未指定・不一致で、Humanoid の LeftEye / RightEye も無い) ため、"
                    + "該当する目の目線制御を無効にします。目線タブでジョイント名を指定するか、Avatar の Eye をマップしてください。");
            }
        }

        private void SetupInputSourceRebindIntegration(
            FacialProfile profile,
            InputSourceDeclaration[][] layerInputSources,
            IReadOnlyList<(int layerIdx, IInputSource source)> additionalSources)
        {
            if (_inputSourceRegistry == null)
            {
                return;
            }

            SubscribeDeclaredLayerInputSources(profile, layerInputSources);
            SubscribeGazeInputSources();
        }

        private void CacheActiveBindingSlugs(IReadOnlyList<AdapterBindingBase> bindings)
        {
            _activeBindingSlugs.Clear();
            if (bindings == null)
            {
                return;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                AdapterBindingBase binding = bindings[i];
                if (binding != null && !string.IsNullOrWhiteSpace(binding.Slug))
                {
                    _activeBindingSlugs.Add(binding.Slug);
                }
            }
        }

        private void SubscribeDeclaredLayerInputSources(
            FacialProfile profile,
            InputSourceDeclaration[][] layerInputSources)
        {
            ReadOnlySpan<InputSourceDeclaration[]> layerInputSourcesSpan = layerInputSources;
            int upper = Math.Min(profile.Layers.Length, layerInputSourcesSpan.Length);
            for (int layerIdx = 0; layerIdx < upper; layerIdx++)
            {
                InputSourceDeclaration[] declarations = layerInputSourcesSpan[layerIdx];
                if (declarations == null || declarations.Length == 0)
                {
                    continue;
                }

                for (int declarationIdx = 0; declarationIdx < declarations.Length; declarationIdx++)
                {
                    InputSourceDeclaration declaration = declarations[declarationIdx];
                    int capturedLayerIdx = layerIdx;
                    string capturedId = declaration.Id;
                    _inputSourceRegistry.Subscribe(capturedId, source =>
                    {
                        HandleLayerInputSourceRebound(capturedLayerIdx, capturedId, source);
                    });
                }
            }
        }

        private void HandleLayerInputSourceRebound(
            int layerIdx,
            string sourceId,
            IInputSource source)
        {
            if (_layerUseCase == null)
            {
                return;
            }

            if (source == null)
            {
                _layerUseCase.UnbindLateInputSource(layerIdx, sourceId);
                return;
            }

            // 宣言 id（registry キー）でスロットを同定する。source.Id は OscInputSource のように常に同じことがある。
            _layerUseCase.BindLateInputSource(layerIdx, sourceId, source);
        }

        private void SubscribeGazeInputSources()
        {
            _gazeSubscriptionIds.Clear();

            for (int i = 0; i < _gazeChannels.Count; i++)
            {
                GazeChannel channel = _gazeChannels[i];
                if (channel == null || string.IsNullOrWhiteSpace(channel.id))
                {
                    continue;
                }

                // 解決済み source だけを購読すると、binding が FacialController の
                // 初期化後に登録される構成（iFacialMocap 等）を取り逃がす。
                // 現在登録されているかどうかに依存せず、全 binding slug について
                // 規約上の3候補を先読み購読する。
                foreach (string slug in _activeBindingSlugs)
                {
                    AddGazeSubscriptionId(
                        GazeSourceIdConvention.Compose(slug, channel.id, GazeSide.Shared));
                    AddGazeSubscriptionId(
                        GazeSourceIdConvention.Compose(slug, channel.id, GazeSide.Left));
                    AddGazeSubscriptionId(
                        GazeSourceIdConvention.Compose(slug, channel.id, GazeSide.Right));
                }
            }
        }

        private void AddGazeSubscriptionId(string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId)
                || !_gazeSubscriptionIds.Add(sourceId))
            {
                return;
            }

            _inputSourceRegistry.Subscribe(sourceId, _ => SetupGazeBoneProvider());
        }

        private void ClearInputSourceSubscriptions()
        {
            _gazeSubscriptionIds.Clear();
            _activeBindingSlugs.Clear();
        }

        // ================================================================
        // 公開 API
        // ================================================================

        /// <summary>
        /// Expression をアクティブ化する。
        /// レイヤーの排他モードに基づいて処理される。
        /// </summary>
        /// <param name="expression">アクティブ化する Expression</param>
        public void Activate(Expression expression)
        {
            if (!_isInitialized)
            {
                Debug.LogWarning("FacialController が初期化されていません。Activate は無視されます。");
                return;
            }

            _expressionUseCase.Activate(expression);
        }

        /// <summary>
        /// Expression を非アクティブ化する。
        /// </summary>
        /// <param name="expression">非アクティブ化する Expression</param>
        public void Deactivate(Expression expression)
        {
            if (!_isInitialized)
            {
                Debug.LogWarning("FacialController が初期化されていません。Deactivate は無視されます。");
                return;
            }

            _expressionUseCase.Deactivate(expression);
        }

        /// <summary>
        /// 統合キャラクター SO を切り替える。レイヤー集約パイプラインと出力ライターを再構築する。
        /// </summary>
        /// <param name="characterSO">新しい統合キャラクター SO。</param>
        public void LoadCharacter(FacialCharacterProfileSO characterSO)
        {
            if (characterSO == null)
            {
                Debug.LogWarning("CharacterSO が null です。LoadCharacter は無視されます。");
                return;
            }

            _characterSO = characterSO;

            // Animator / Renderer を遅延解決する (SO 切替時に Initialize と同じ前段処理を踏む)。
            _animator = GetComponent<Animator>();
            if (_animator == null)
            {
                Debug.LogWarning("Animator コンポーネントが見つかりません。LoadCharacter は無視されます。");
                return;
            }

            var renderers = ResolveSkinnedMeshRenderers();

            if (!TryClaimRendererOwnership(renderers))
            {
                return;
            }

            _blendShapeNames = CollectBlendShapeNames(renderers);

            var profile = LoadProfileFromCharacterSO(characterSO);
            InitializeInternal(profile);
        }

        /// <summary>
        /// 現在のプロファイルを再読み込みする。レイヤー集約パイプラインと出力ライターを再構築する。
        /// </summary>
        public void ReloadProfile()
        {
            if (!_isInitialized)
            {
                Debug.LogWarning("FacialController が初期化されていません。ReloadProfile は無視されます。");
                return;
            }

            if (_currentProfile.HasValue)
            {
                InitializeInternal(_currentProfile.Value);
            }
        }

        /// <summary>
        /// 指定レイヤーの inter-layer weight を 0〜1 にクランプして書込む。
        /// Overlay 機能で「Trigger 押し量 = overlay レイヤー weight」を毎フレーム反映するために
        /// adapter binding (<see cref="Hidano.FacialControl.Adapters.AdapterBindings.InputSystem.InputSystemAdapterBinding"/> 等) から呼ばれる。
        /// 未初期化の場合は no-op。
        /// </summary>
        /// <param name="layerName">対象レイヤー名（profile.layers の name と一致）。</param>
        /// <param name="weight">レイヤー weight（範囲外は silent clamp）。</param>
        public void SetLayerWeight(string layerName, float weight)
        {
            if (!_isInitialized || _layerUseCase == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(layerName))
            {
                return;
            }

            _layerUseCase.SetLayerWeight(layerName, weight);
        }

        // ================================================================
        // 宣言の無い入力源の後付け接続 / 解放 / 判定（Timeline 等の実行時導出向け）
        // ================================================================

        /// <summary>
        /// 宣言（<c>Layer.inputSources</c>）の無い入力源を指定レイヤーへ後付けで接続する。接続した入力源は
        /// 系2 なら overlay suppress の active provider にも乗る。
        /// 既存の宣言経路（registry 購読による解決・再束縛）には触れない。
        /// </summary>
        /// <param name="layerName">対象レイヤー名（<see cref="CurrentProfile"/> の layers に存在すること）。</param>
        /// <param name="sourceId">スロット同定キー（<see cref="InputSourceId"/> 規約に従う id）。</param>
        /// <param name="source">接続する入力源。</param>
        /// <returns>接続した場合 true。未初期化・レイヤー名不一致・id 不正・null source は Warning を出して false。</returns>
        public bool TryBindLayerInputSource(string layerName, string sourceId, IInputSource source)
        {
            if (!TryResolveLateBindTarget(nameof(TryBindLayerInputSource), layerName, sourceId, out int layerIdx))
            {
                return false;
            }

            if (source == null)
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{nameof(TryBindLayerInputSource)}: source が null のため layer '{layerName}' / id '{sourceId}' の接続を無視します。");
                return false;
            }

            _layerUseCase.BindLateInputSource(layerIdx, sourceId, source);
            if (!_layerUseCase.IsLateInputSourceBound(layerIdx, sourceId))
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{nameof(TryBindLayerInputSource)}: layer '{layerName}' / id '{sourceId}' をレイヤーのソースへ登録できませんでした。");
                return false;
            }

            var key = (layerName, sourceId);
            if (_lateBoundLayerSources.TryGetValue(key, out IInputSource previous)
                && !ReferenceEquals(previous, source)
                && previous is ExpressionTriggerInputSourceBase previousTrigger)
            {
                _layer2Provider?.RemoveSource(layerName, previousTrigger);
            }
            _lateBoundLayerSources[key] = source;

            var trigger = source as ExpressionTriggerInputSourceBase;
            if (trigger != null)
            {
                _layer2Provider?.AddSource(layerName, trigger);
            }

            return true;
        }

        /// <summary>
        /// <see cref="TryBindLayerInputSource"/> の逆操作。レイヤー入力源から外し、
        /// active provider への登録を解除する。
        /// </summary>
        /// <returns>解放した場合 true。未接続なら no-op で false。未初期化・レイヤー名不一致・id 不正は Warning を出して false。</returns>
        public bool UnbindLayerInputSource(string layerName, string sourceId)
        {
            if (!TryResolveLateBindTarget(nameof(UnbindLayerInputSource), layerName, sourceId, out int layerIdx))
            {
                return false;
            }

            if (!_layerUseCase.IsLateInputSourceBound(layerIdx, sourceId))
            {
                return false;
            }

            _layerUseCase.UnbindLateInputSource(layerIdx, sourceId);

            var key = (layerName, sourceId);
            if (_lateBoundLayerSources.TryGetValue(key, out IInputSource bound))
            {
                if (bound is ExpressionTriggerInputSourceBase trigger)
                {
                    _layer2Provider?.RemoveSource(layerName, trigger);
                }
                _lateBoundLayerSources.Remove(key);
            }

            return true;
        }

        /// <summary>
        /// 指定レイヤーに id <paramref name="sourceId"/> の入力源が接続済みかを返す。
        /// 宣言経路で解決・後付けされたものと <see cref="TryBindLayerInputSource"/> によるものを区別しない。
        /// 未初期化・レイヤー名不一致・id 不正は（判定 API のため Warning を出さず）false。
        /// </summary>
        public bool IsLayerInputSourceBound(string layerName, string sourceId)
        {
            if (!_isInitialized || _layerUseCase == null)
            {
                return false;
            }

            int layerIdx = FindLayerIndex(layerName);
            if (layerIdx < 0)
            {
                return false;
            }

            return _layerUseCase.IsLateInputSourceBound(layerIdx, sourceId);
        }

        /// <summary>
        /// 系2（<see cref="ExpressionTriggerInputSourceBase"/>）入力源を「レイヤーの状態入力源」として登録する。
        /// overlay suppress の active provider にだけ登録し、レイヤー入力源（Aggregator）や
        /// registry には触れない。値を持たない状態 sink（Timeline の state sink 等）向け。
        /// </summary>
        /// <returns>登録した場合 true。未初期化・レイヤー名不一致・id 不正・null source は Warning を出して false。</returns>
        public bool TryRegisterLayerStateSource(string layerName, string sourceId, ExpressionTriggerInputSourceBase source)
        {
            if (!TryResolveLateBindTarget(nameof(TryRegisterLayerStateSource), layerName, sourceId, out _))
            {
                return false;
            }

            if (source == null)
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{nameof(TryRegisterLayerStateSource)}: source が null のため layer '{layerName}' / id '{sourceId}' の登録を無視します。");
                return false;
            }

            var key = (layerName, sourceId);
            if (_lateLayerStateSources.TryGetValue(key, out ExpressionTriggerInputSourceBase previous)
                && !ReferenceEquals(previous, source))
            {
                _layer2Provider?.RemoveSource(layerName, previous);
            }
            else
            {
                previous = null;
            }
            _lateLayerStateSources[key] = source;
            if (previous != null && !_lateLayerStateSources.ContainsValue(previous))
            {
                _layerUseCase.UnregisterSuppressionStateSource(previous);
            }

            _layer2Provider?.AddSource(layerName, source);
            // 積まれている表情の OverrideMask で他レイヤーを抑制する（HID-297。宣言経路のトリガー型入力源と同じ規則）。
            _layerUseCase.RegisterSuppressionStateSource(source);
            return true;
        }

        /// <summary>
        /// <see cref="TryRegisterLayerStateSource"/> の逆操作。
        /// </summary>
        /// <returns>解除した場合 true。未登録なら no-op で false。未初期化・レイヤー名不一致・id 不正は Warning を出して false。</returns>
        public bool UnregisterLayerStateSource(string layerName, string sourceId)
        {
            if (!TryResolveLateBindTarget(nameof(UnregisterLayerStateSource), layerName, sourceId, out _))
            {
                return false;
            }

            var key = (layerName, sourceId);
            if (!_lateLayerStateSources.TryGetValue(key, out ExpressionTriggerInputSourceBase source))
            {
                return false;
            }

            _lateLayerStateSources.Remove(key);
            _layer2Provider?.RemoveSource(layerName, source);
            if (!_lateLayerStateSources.ContainsValue(source))
            {
                _layerUseCase.UnregisterSuppressionStateSource(source);
            }
            return true;
        }

        /// <summary>
        /// 後付け接続 API 共通の前提確認。未初期化・レイヤー名不一致・id 不正は Warning を出して false。
        /// </summary>
        private bool TryResolveLateBindTarget(string apiName, string layerName, string sourceId, out int layerIdx)
        {
            layerIdx = -1;

            if (!_isInitialized || _layerUseCase == null || !_currentProfile.HasValue)
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{apiName}: 初期化されていないため layer '{layerName ?? "<null>"}' / id '{sourceId ?? "<null>"}' を無視します。");
                return false;
            }

            layerIdx = FindLayerIndex(layerName);
            if (layerIdx < 0)
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{apiName}: レイヤー '{layerName ?? "<null>"}' は現在のプロファイルに存在しません（id '{sourceId ?? "<null>"}'）。");
                return false;
            }

            if (!InputSourceId.TryParse(sourceId, out _))
            {
                Debug.LogWarning(
                    $"[FacialControl] FacialController.{apiName}: id '{sourceId ?? "<null>"}' は InputSourceId の規約を満たしません（layer '{layerName}'）。");
                return false;
            }

            return true;
        }

        private int FindLayerIndex(string layerName)
        {
            if (string.IsNullOrEmpty(layerName) || !_currentProfile.HasValue)
            {
                return -1;
            }

            var layers = _currentProfile.Value.Layers.Span;
            for (int i = 0; i < layers.Length; i++)
            {
                if (string.Equals(layers[i].Name, layerName, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// プロファイルの <c>inputSources</c> 宣言から生成された Expression トリガー型
        /// 入力源 (<c>input</c> など) を id で検索する。
        /// Samples のデモ HUD や Editor ツールから特定アダプタを掴んで
        /// <see cref="ExpressionTriggerInputSourceBase.TriggerOn"/> /
        /// <see cref="ExpressionTriggerInputSourceBase.TriggerOff"/> を直接呼びたい場合に利用する。
        /// </summary>
        /// <param name="id">検索対象の入力源 id。</param>
        /// <param name="source">見つかったアダプタ、見つからない場合は null。</param>
        /// <returns>id が一致する Expression トリガー型ソースが登録されていれば true。</returns>
        public bool TryGetExpressionTriggerSourceById(string id, out ExpressionTriggerInputSourceBase source)
        {
            source = null;
            if (!_isInitialized)
            {
                return false;
            }

            if (_inputSourceRegistry != null
                && _inputSourceRegistry.TryResolve(id, out IInputSource inputSource)
                && inputSource is ExpressionTriggerInputSourceBase triggerSource)
            {
                source = triggerSource;
                return true;
            }

            return _layerUseCase != null
                && _layerUseCase.TryGetExpressionTriggerSourceById(id, out source);
        }

        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度 (0..1) を返す (HID-530)。
        /// Normal（トリガー）は遷移の進み具合、Analog は応答カーブ × scale の値で、
        /// レイヤーに登録された入力源のうち Expression を扱うものから集める（複数あれば最大値）。
        /// レイヤー weight や入力源 weight は掛けていない。値を直接書く入力源（ARKit / リップシンク / OSC 受信など）は対象外。
        /// 値はその時点までに進んだ遷移のもので、<c>LateUpdate</c> の合成の後に読むとそのフレームの値になる。
        /// ヒープ確保をしないので毎フレーム呼んでよい。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="weight">適用度。扱う入力源が無ければ 0。</param>
        /// <returns>どれかの入力源が <paramref name="expressionId"/> を扱うなら true。</returns>
        public bool TryGetExpressionWeight(string expressionId, out float weight)
        {
            weight = 0f;
            return _isInitialized
                && _layerUseCase != null
                && _layerUseCase.TryGetExpressionWeight(expressionId, out weight);
        }

        /// <summary>
        /// 外部 (analog-input-binding 等) から現在 active な <see cref="BoneSnapshot"/> 列を差替える
        /// 。次フレームの <see cref="BoneWriter.Apply"/> から有効。
        /// </summary>
        public void SetActiveBoneSnapshots(ReadOnlyMemory<BoneSnapshot> snapshots)
        {
            if (_boneWriter == null)
            {
                Debug.LogWarning("FacialController が初期化されていません。SetActiveBoneSnapshots は無視されます。");
                return;
            }

            _boneWriter.SetActiveBoneSnapshots(snapshots);
        }

        /// <summary>
        /// 現在 active な <see cref="BoneSnapshot"/> 列を返す 。
        /// </summary>
        public ReadOnlyMemory<BoneSnapshot> GetActiveBoneSnapshots()
        {
            if (_boneWriter == null)
            {
                return default;
            }

            return _boneWriter.GetActiveBoneSnapshots();
        }

        /// <summary>
        /// 現在アクティブな Expression のリストを返す。
        /// </summary>
        /// <returns>アクティブな Expression のリスト</returns>
        public List<Expression> GetActiveExpressions()
        {
            if (_expressionUseCase == null)
            {
                return new List<Expression>();
            }

            return _expressionUseCase.GetActiveExpressions();
        }

        // ================================================================
        // 内部メソッド
        // ================================================================

        private SkinnedMeshRenderer[] ResolveSkinnedMeshRenderers()
        {
            // 手動オーバーライドが設定されていればそれを使用
            if (_skinnedMeshRenderers != null && _skinnedMeshRenderers.Length > 0)
            {
                return _skinnedMeshRenderers;
            }

            // 子オブジェクトから自動検索し、フィールドに保持する
            _skinnedMeshRenderers = GetComponentsInChildren<SkinnedMeshRenderer>();
            return _skinnedMeshRenderers;
        }

        /// <summary>
        /// <paramref name="renderers"/> を制御して良いかを判定し、必要なら競合相手を無効化する。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 「モデルを載せる空 GameObject」と「モデル prefab のルート」の両方に FacialController を
        /// 付けてしまうと、2 つの LateUpdate が同じ BlendShape を奪い合い、入力を受けていない側が
        /// 0 で上書きして表情が止まる。この誤設定を初期化時に検出して片方だけ生かす。
        /// </para>
        /// <para>
        /// 生き残るのは階層上位（祖先側）。<c>GetComponentsInChildren</c> による自動検索では
        /// 祖先が子孫の renderer をすべて包含するため、祖先を残せば制御対象の取りこぼしが出ない。
        /// </para>
        /// </remarks>
        /// <returns>初期化を続行して良ければ true。譲る側になった場合は false。</returns>
        private bool TryClaimRendererOwnership(SkinnedMeshRenderer[] renderers)
        {
            for (int iteration = 0; iteration < MaxOwnershipResolutionIterations; iteration++)
            {
                FacialController conflict = FacialControllerRendererOwnership.FindConflict(this, renderers);
                if (conflict == null)
                {
                    return true;
                }

                var resolution = FacialControllerConflictResolver.Resolve(transform, conflict.transform);
                if (resolution == FacialControllerConflictResolution.TakeOverFromExisting)
                {
                    Debug.LogWarning(
                        $"{DuplicateOwnershipLogPrefix}。'{GetHierarchyPath(conflict.transform)}' は "
                        + $"階層上位の '{GetHierarchyPath(transform)}' に制御を引き継ぎ、無効化されました。"
                        + " 1 つのモデルに対して FacialController は 1 つだけにしてください。");

                    conflict.enabled = false;
                    // enabled=false の OnDisable で登録は解除されるが、
                    // 既に無効だった場合に備えて明示的にも解除しておく。
                    FacialControllerRendererOwnership.Unregister(conflict);
                    continue;
                }

                Debug.LogWarning(
                    $"{DuplicateOwnershipLogPrefix}。'{GetHierarchyPath(transform)}' は "
                    + $"既に制御中の '{GetHierarchyPath(conflict.transform)}' に譲り、無効化されました。"
                    + " 1 つのモデルに対して FacialController は 1 つだけにしてください。");

                enabled = false;
                return false;
            }

            Debug.LogWarning(
                $"{DuplicateOwnershipLogPrefix}。'{GetHierarchyPath(transform)}' の競合解決が "
                + $"{MaxOwnershipResolutionIterations} 回で収束しなかったため無効化されました。");

            enabled = false;
            return false;
        }

        /// <summary>
        /// 診断ログ用に Transform のルートからのパスを組み立てる。
        /// </summary>
        private static string GetHierarchyPath(Transform target)
        {
            if (target == null)
            {
                return "(missing)";
            }

            var builder = new System.Text.StringBuilder(target.name);
            Transform current = target.parent;
            while (current != null)
            {
                builder.Insert(0, '/');
                builder.Insert(0, current.name);
                current = current.parent;
            }

            return builder.ToString();
        }

        /// <summary>
        /// ホストの SkinnedMeshRenderer 群から BlendShape 名を出現順・重複なしで収集する。
        /// FacialController の初期化で使うのと同じ規則で、Timeline の Edit プレビュー合成など
        /// controller を初期化せずに同じ名前列が必要な呼び出し側からも使える。
        /// null の renderer / sharedMesh は読み飛ばす。<paramref name="renderers"/> が null なら空配列。
        /// </summary>
        public static string[] CollectBlendShapeNames(IReadOnlyList<SkinnedMeshRenderer> renderers)
        {
            if (renderers == null || renderers.Count == 0)
            {
                return Array.Empty<string>();
            }

            var names = new List<string>();
            var nameSet = new HashSet<string>();

            for (int i = 0; i < renderers.Count; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || renderer.sharedMesh == null)
                    continue;

                var mesh = renderer.sharedMesh;
                int blendShapeCount = mesh.blendShapeCount;

                for (int j = 0; j < blendShapeCount; j++)
                {
                    string bsName = mesh.GetBlendShapeName(j);

                    if (nameSet.Add(bsName))
                    {
                        names.Add(bsName);
                    }
                }
            }

            return names.ToArray();
        }
        private void Cleanup()
        {
            if (_isInitialized)
            {
                NotifyDeinitializing();
            }

            // 記録中・再生中ならここで止める（レイヤー構成を捨てる前に。HID-580 / HID-582）。
            StopSourceOutputCapture();
            StopSourceOutputReplay();

            FacialControllerRendererOwnership.Unregister(this);

            ClearInputSourceSubscriptions();
            // LayerUseCase / _layer2Provider は再構築されるため、後付け接続の追跡もここで破棄する
            // （呼び出し側は次のセッション開始時に再接続する）。
            _lateBoundLayerSources.Clear();
            _lateLayerStateSources.Clear();

            // child scope を build していた場合は最初に Dispose し、binding.Dispose を完了させる。
            // host 群の Dispose を完了させてから既存 cleanup を行う。
            if (_childLifetimeScope != null)
            {
                _childLifetimeScope.Dispose();
                _childLifetimeScope = null;
            }

            _facialOutputBus = null;
            _inputSourceRegistry = null;
            _gazeChannels = Array.Empty<GazeChannel>();
            InvalidateReplayGazeMap();
            _gazeChannelIds.Clear();
            _gazeSnapshotBuffer = Array.Empty<GazeSnapshot>();

            // プロファイル再ロード時は Registry を Dispose して再構築する。
            if (_layerUseCase != null)
            {
                _layerUseCase.Dispose();
                _layerUseCase = null;
            }

            if (_outputWriter != null)
            {
                _outputWriter.Dispose();
                _outputWriter = null;
            }

            // BoneWriter は書込中だった bone の localRotation を初回書込み直前の値に戻してから Dispose する。
            if (_boneWriter != null)
            {
                _boneWriter.RestoreInitialRotations();
                _boneWriter.Dispose();
                _boneWriter = null;
            }

            // gaze provider も Dispose で目ボーンの初期回転を復元する。
            if (_gazeBoneProvider != null)
            {
                _gazeBoneProvider.Dispose();
                _gazeBoneProvider = null;
            }
            _gazeEyeFallbackWarned = false;
            _gazeEyeResolver = null;

            _expressionUseCase = null;
            _isInitialized = false;
        }

        private void NotifyDeinitializing()
        {
            Action<FacialController> handlers = Deinitializing;
            if (handlers == null)
            {
                return;
            }

            // 購読者の例外で後片付けが止まらないよう、1 件ずつ呼んで例外はログに出す。
            Delegate[] invocations = handlers.GetInvocationList();
            for (int i = 0; i < invocations.Length; i++)
            {
                try
                {
                    ((Action<FacialController>)invocations[i]).Invoke(this);
                }
                catch (Exception e)
                {
                    Debug.LogException(e, this);
                }
            }
        }

        /// <summary>
        /// 新統合 SO からプロファイルを構築する。SO の <see cref="FacialCharacterProfileSO.LoadProfile"/>
        /// がパス自動探索 + JSON 読込 + フォールバックを担当する。
        /// </summary>
        private static FacialProfile LoadProfileFromCharacterSO(FacialCharacterProfileSO so)
        {
            if (so == null)
            {
                return CreateDefaultProfile();
            }

            try
            {
                return so.LoadProfile();
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"FacialController: Character SO '{so.name}' からのプロファイル構築に失敗しました: {ex.Message}。デフォルトプロファイルで初期化します。");
                return CreateDefaultProfile();
            }
        }

        private static FacialProfile CreateDefaultProfile()
        {
            var layers = new LayerDefinition[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("lipsync", 1, ExclusionMode.Blend),
                new LayerDefinition("eye", 2, ExclusionMode.LastWins)
            };
            return new FacialProfile("1.0.0", layers);
        }
    }
}
