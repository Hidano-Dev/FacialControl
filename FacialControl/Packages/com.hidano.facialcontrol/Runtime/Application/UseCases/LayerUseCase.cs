using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Application.UseCases
{
    /// <summary>
    /// レイヤーの補間更新と最終 BlendShape 出力の計算を管理するユースケース。
    /// 内部では <see cref="LayerInputSourceAggregator"/> /
    /// <see cref="LayerInputSourceRegistry"/> に委譲し、per-layer Expression 遷移を
    /// <see cref="IInputSource"/> アダプタとして供給する。公開 API シグネチャは非破壊に維持する
    /// 。
    /// </summary>
    public class LayerUseCase : IDisposable, IWeightInjectionGate, IExpressionWeightReader, IExpressionWeightSource
    {
        private static readonly List<Expression> EmptyExpressionList = new List<Expression>(0);

        private FacialProfile _profile;
        private readonly ExpressionUseCase _expressionUseCase;
        private string[] _blendShapeNames;
        private readonly Dictionary<string, float> _layerWeights;
        private IReadOnlyList<(int layerIdx, IInputSource source)> _additionalInputSources;
        private IReadOnlyList<string> _additionalInputSourceIds;
        private readonly List<Expression> _activeBuffer = new List<Expression>();
        // 抑止で外す前の系1 のアクティブ表情（HID-550）。抑止係数は抑止を差し引かない適用度で決めるので、
        // Tick 後の再計算でも、抑止で外した系1 の表情を適用度 1 として読む。
        private readonly List<Expression> _activatedBeforeSuppression = new List<Expression>();
        private readonly Dictionary<string, List<Expression>> _groupedByLayer = new Dictionary<string, List<Expression>>();
        private readonly List<string> _activeGroupedLayerKeys = new List<string>();
        // layerOverrideMask 抑制計算用: 系2(ExpressionTriggerInputSource)から集約した active 表情の再利用バッファ（GC 回避）。
        private readonly List<Expression> _layer2ActiveBuffer = new List<Expression>();

        private LayerInputSourceRegistry _registry;
        private LayerInputSourceAggregator _aggregator;
        private ILayerSourceValueObserver _sourceValueObserver;
        private LayerExpressionSource[] _layerSources;
        private int[] _layerPriorities;
        private float[] _layerInterWeights;
        private LayerBlender.LayerInput[] _layerInputScratch;
        private LayerBlender.LayerInput[] _filteredLayerInputs;
        private ILayerWeightObserver _weightObserver;
        private float[] _lastNotifiedLayerWeights;
        private bool _liveWeightsSuspended;
        private bool _layerNamesAreUnique;
        // プロファイルで inputSources を宣言したレイヤーは、そのレイヤー自体を
        // 恒常的に blend 対象とみなす (legacy HasBeenActive フィルタを補完する)。
        // 宣言したソースが未トリガ状態でも intra-layer aggregator 出力はゼロに保たれるため
        // blend 結果を損ねない一方、trigger が入った瞬間に最終出力へ反映される。
        private bool[] _layerHasAdditionalSources;
        // アクティブ表情の OverrideMask により抑制される（最終ブレンドから除外される）レイヤーのフラグ。
        // UpdateWeights で per-frame 再計算する。
        private bool[] _layerSuppressed;
        // 抑止リスト (HID-531) の抑止係数。抑止リストを持つ Expression が無いプロファイルでは null。
        private ExpressionSuppressionState _expressionSuppression;
        // 入力源の Tick 後に抑止係数を計算し直す通知（HID-550）。毎フレームの確保を避けるため 1 度だけ作る。
        private Action _recomputeExpressionSuppression;

        // OverrideMask 抑制の計算に加える、レイヤー入力源ではない状態入力源（HID-297。Timeline の state sink 等）。
        // Profile の切り替え（パイプラインの作り直し）をまたいで保つ。
        private readonly List<ExpressionTriggerInputSourceBase> _suppressionStateSources =
            new List<ExpressionTriggerInputSourceBase>();
        private float[] _finalOutput;
        // ベース表情を BlendShape index 順に解決した出力初期値。
        // プロファイル構築時に 1 度だけ確保し、毎フレーム _finalOutput へコピーする（GC ゼロ維持）。
        private float[] _baseValues;
        private int _lastSeenResetGeneration;
        private bool _disposed;
        // 入力源ごとの出力の記録先（HID-580）。記録していないときは null。
        private SourceOutputFrame _captureFrame;
        // 記録した入力源ごとの出力の再生（HID-582）。再生していないときは null。
        private SourceOutputReplayPipeline _replay;
        private DownstreamConfigSnapshot _replaySnapshot;

        /// <summary>
        /// LayerUseCase を生成する。
        /// </summary>
        /// <param name="profile">対象の表情設定プロファイル</param>
        /// <param name="expressionUseCase">Expression 管理ユースケース</param>
        /// <param name="blendShapeNames">BlendShape 名の配列</param>
        public LayerUseCase(FacialProfile profile, ExpressionUseCase expressionUseCase, string[] blendShapeNames)
            : this(profile, expressionUseCase, blendShapeNames, additionalInputSources: null)
        {
        }

        /// <summary>
        /// LayerUseCase を生成する (追加 <see cref="IInputSource"/> を組み込む overload, 8.2)。
        /// </summary>
        /// <param name="profile">対象の表情設定プロファイル</param>
        /// <param name="expressionUseCase">Expression 管理ユースケース</param>
        /// <param name="blendShapeNames">BlendShape 名の配列</param>
        /// <param name="additionalInputSources">
        /// 既定の per-layer Expression スロット (sourceIdx=0) に加えて
        /// <see cref="LayerInputSourceRegistry"/> / <see cref="LayerInputSourceAggregator"/> に
        /// 同レイヤー上で追加登録する <see cref="IInputSource"/> の列。
        /// sourceIdx は各レイヤー内で 1 から昇順に自動割当される。<c>null</c> は空列と同義。
        /// 各 binding は VContainer LifetimeScope 経由で <c>InputSourceRegistry</c> に IInputSource を登録し、
        /// 解決済みインスタンスを per-layer の和に合流させる。
        /// </param>
        public LayerUseCase(
            FacialProfile profile,
            ExpressionUseCase expressionUseCase,
            string[] blendShapeNames,
            IReadOnlyList<(int layerIdx, IInputSource source)> additionalInputSources)
            : this(profile, expressionUseCase, blendShapeNames, additionalInputSources, null)
        {
        }

        /// <param name="additionalInputSourceIds">
        /// <paramref name="additionalInputSources"/> と同じ並びのレイヤー宣言 id（<c>InputSourceRegistry</c> の登録キー）。
        /// 各スロットの同定キーになる。null 要素・未指定は <c>source.Id</c> を使う。
        /// <c>OscInputSource</c> のように <c>Id</c> が常に同じ入力源を同一レイヤーに複数宣言しても、
        /// 後付けバインド・解除で宣言 id ごとにスロットを区別できる。
        /// </param>
        public LayerUseCase(
            FacialProfile profile,
            ExpressionUseCase expressionUseCase,
            string[] blendShapeNames,
            IReadOnlyList<(int layerIdx, IInputSource source)> additionalInputSources,
            IReadOnlyList<string> additionalInputSourceIds)
        {
            if (blendShapeNames == null)
                throw new ArgumentNullException(nameof(blendShapeNames));

            _profile = profile;
            _expressionUseCase = expressionUseCase;
            _blendShapeNames = blendShapeNames;
            _additionalInputSources = additionalInputSources;
            _additionalInputSourceIds = additionalInputSourceIds;
            _layerWeights = new Dictionary<string, float>();
            _lastSeenResetGeneration = expressionUseCase.ResetGeneration;

            BuildAggregatorPipeline();
        }

        /// <summary>
        /// レイヤーウェイトを設定する。値は 0〜1 にクランプされる。
        /// </summary>
        /// <param name="layer">レイヤー名</param>
        /// <param name="weight">ウェイト値（0〜1）</param>
        public void SetLayerWeight(string layer, float weight)
        {
            if (layer == null)
                throw new ArgumentNullException(nameof(layer));

            if (_liveWeightsSuspended)
                return;

            float clamped = Clamp01(weight);
            _layerWeights[layer] = clamped;

            if (_layerInterWeights == null)
                return;

            var layerSpan = _profile.Layers.Span;
            for (int i = 0; i < layerSpan.Length; i++)
            {
                if (layerSpan[i].Name == layer)
                {
                    _layerInterWeights[i] = clamped;
                    break;
                }
            }
        }

        /// <summary>
        /// 全レイヤーの補間を deltaTime 分だけ進行させる。
        /// アクティブな Expression の変更を検出し、遷移割込を処理したうえで、
        /// Aggregator 経由で per-layer の和 + LayerBlender による優先度ブレンドを行う。
        /// </summary>
        /// <param name="deltaTime">経過時間（秒）</param>
        public void UpdateWeights(float deltaTime)
        {
            bool resetGenerationChanged = _expressionUseCase.ResetGeneration != _lastSeenResetGeneration;
            _lastSeenResetGeneration = _expressionUseCase.ResetGeneration;

            int bsCount = _blendShapeNames.Length;
            if (bsCount == 0 || _aggregator == null)
                return;

            _expressionUseCase.CollectActiveExpressions(_activeBuffer);
            SourceOutputFrame captureFrame = _captureFrame;
            if (captureFrame != null)
            {
                BeginCaptureFrame(captureFrame, deltaTime);
            }
            UpdateExpressionSuppression();
            var expressionsByLayer = GroupByLayer(_activeBuffer);

            var layerSpan = _profile.Layers.Span;

            // アクティブ表情の OverrideMask による他レイヤー抑制を計算する（抑制方式）。
            // アクティブ表情が OverrideMask に立てたレイヤー（自己レイヤーを除く）を最終ブレンドから除外する。
            // 自己レイヤーは「レイヤー内ブレンド担保」のため抑制対象外（LayerDefinition.layerOverrideMask の仕様）。
            // bit position l は _profile.Layers の宣言順（= 変換時の orderedLayerNames）に対応する。
            if (_layerSuppressed != null && _layerSuppressed.Length > 0)
            {
                Array.Clear(_layerSuppressed, 0, _layerSuppressed.Length);
                // 抑制は実機の active 表情（系2 = ExpressionTriggerInputSource 群）から計算する。
                // 系1(GetActiveExpressions)は InputSystem 経路で空のため、レイヤーに接続された系2 と状態入力源を集約する。
                CollectActiveExpressionsFromAdditionalSources(_layer2ActiveBuffer);
                for (int e = 0; e < _layer2ActiveBuffer.Count; e++)
                {
                    var mask = _layer2ActiveBuffer[e].OverrideMask;
                    if (mask == LayerOverrideMask.None)
                    {
                        continue;
                    }
                    string selfLayer = _profile.GetEffectiveLayer(_layer2ActiveBuffer[e]);
                    for (int l = 0; l < layerSpan.Length && l < 32; l++)
                    {
                        if (layerSpan[l].Name == selfLayer)
                        {
                            continue;
                        }
                        if (((int)mask & (1 << l)) != 0)
                        {
                            _layerSuppressed[l] = true;
                        }
                    }
                }
            }

            for (int l = 0; l < layerSpan.Length; l++)
            {
                string layerName = layerSpan[l].Name;
                var exclusionMode = layerSpan[l].ExclusionMode;

                // active が空でも、直前まで active だったレイヤーには UpdateExpressions(空) を呼ぶ。
                // これがないと「全表情を Deactivate した直後」に LayerExpressionSource の _targetValues
                // が直前 active の値で凍結し、別の表情が入るまで OFF にならない (Toggle/Hold いずれも
                // latched に見える)。一度も active になっていないレイヤーは従来通り blend 集合から除外。
                if (expressionsByLayer.TryGetValue(layerName, out var layerExpressions)
                    && layerExpressions.Count > 0)
                {
                    if (resetGenerationChanged)
                    {
                        _layerSources[l].SnapToExpressions(layerExpressions, exclusionMode, _blendShapeNames);
                    }
                    else
                    {
                        _layerSources[l].UpdateExpressions(layerExpressions, exclusionMode, _blendShapeNames);
                    }
                }
                else if (_layerSources[l].HasBeenActive)
                {
                    if (resetGenerationChanged)
                    {
                        _layerSources[l].SnapToExpressions(EmptyExpressionList, exclusionMode, _blendShapeNames);
                    }
                    else
                    {
                        _layerSources[l].UpdateExpressions(EmptyExpressionList, exclusionMode, _blendShapeNames);
                    }
                }
                else if (resetGenerationChanged)
                {
                    _layerSources[l].SnapToExpressions(EmptyExpressionList, exclusionMode, _blendShapeNames);
                }
            }

            _aggregator.Aggregate(
                deltaTime,
                _layerPriorities,
                _layerInterWeights,
                _layerInputScratch);

            if (captureFrame != null)
            {
                EndCaptureFrame(captureFrame);
            }

            NotifyWeightChanges();

            int activeCount = 0;
            for (int l = 0; l < layerSpan.Length; l++)
            {
                if (IsBlendedLayer(l))
                {
                    _filteredLayerInputs[activeCount++] = _layerInputScratch[l];
                }
            }

            // 出力バッファをベース表情の値で初期化する。どのレイヤーも contribute しない index
            // (= 全 layer の ContributeMask が false) にはこの値が最終出力として残る。
            // ベース表情が未設定なら _baseValues は全 0 のため従来の Array.Clear と等価。
            Array.Copy(_baseValues, _finalOutput, _finalOutput.Length);
            if (activeCount > 0)
            {
                LayerBlender.Blend(
                    new ReadOnlySpan<LayerBlender.LayerInput>(_filteredLayerInputs, 0, activeCount),
                    new Span<float>(_finalOutput));
            }
        }

        /// <summary>
        /// 直近の <see cref="UpdateWeights"/> で最終ブレンドに入ったレイヤーが書いた BlendShape を、
        /// <paramref name="contributes"/>[layerIndex * BlendShape 数 + BlendShape index] へ true として積む（false には戻さない）。
        /// layerIndex は Profile のレイヤー宣言順。weight 0 のレイヤーは最終値に影響しないので積まない。
        /// AnimationClip への書き出しで、BlendShape ごとの担当レイヤーを決めるために使う（HID-410）。
        /// </summary>
        /// <param name="contributes">長さ「レイヤー数 × BlendShape 数」以上のバッファ。足りなければ何もしない。</param>
        public void AccumulateBlendedContributions(Span<bool> contributes)
        {
            int bsCount = _blendShapeNames.Length;
            if (bsCount == 0 || _layerInputScratch == null || _layerSources == null)
                return;

            int layerCount = Math.Min(_layerInputScratch.Length, _layerSources.Length);
            if (contributes.Length < layerCount * bsCount)
                return;

            for (int l = 0; l < layerCount; l++)
            {
                if (!IsBlendedLayer(l))
                    continue;

                LayerBlender.LayerInput input = _layerInputScratch[l];
                if (!(input.Weight > 0f))
                    continue;

                BitArray mask = input.ContributeMask;
                int length = Math.Min(bsCount, input.BlendShapeValues.Length);
                int offset = l * bsCount;
                for (int i = 0; i < length; i++)
                {
                    if (mask == null || (i < mask.Length && mask[i]))
                        contributes[offset + i] = true;
                }
            }
        }

        /// <summary>
        /// レイヤー <paramref name="l"/> が最終ブレンドに入るか。
        /// LayerExpressionSource (sourceIdx=0) の HasBeenActive に加え、
        /// プロファイル由来の追加 IInputSource を持つレイヤーも blend 対象に含める。
        /// これがないと profile.inputSources だけで駆動するレイヤー
        /// (input のみが intra-layer に居る場合など)
        /// が LayerBlender から除外され、実機上で反映されない。
        /// OverrideMask で抑制されたレイヤーは除く。
        /// </summary>
        private bool IsBlendedLayer(int l)
        {
            bool hasAdditional = _layerHasAdditionalSources != null
                && l < _layerHasAdditionalSources.Length
                && _layerHasAdditionalSources[l];
            bool suppressed = _layerSuppressed != null
                && l < _layerSuppressed.Length
                && _layerSuppressed[l];
            return (_layerSources[l].HasBeenActive || hasAdditional) && !suppressed;
        }

        /// <summary>
        /// 全レイヤーのブレンド結果を計算し、最終出力 BlendShape 値を返す。
        /// 返されるのは防御的コピーである。
        /// </summary>
        /// <returns>BlendShape ウェイト配列</returns>
        public float[] GetBlendedOutput()
        {
            int bsCount = _blendShapeNames.Length;
            var output = new float[bsCount];
            if (_replay != null)
            {
                ReadOnlySpan<float> replayed = _replay.Output;
                int replayLen = Math.Min(bsCount, replayed.Length);
                replayed.Slice(0, replayLen).CopyTo(output);
                return output;
            }

            if (bsCount > 0 && _finalOutput != null)
            {
                int copyLen = Math.Min(bsCount, _finalOutput.Length);
                Array.Copy(_finalOutput, output, copyLen);
            }
            return output;
        }

        /// <summary>
        /// 直近 <see cref="UpdateWeights"/> の結果を zero-alloc で参照する Span アクセサ。
        /// 毎フレーム呼ばれる <see cref="Adapters.Playable.FacialController"/> の LateUpdate から
        /// BlendShape 出力を読み取る用途を想定する（GC スパイク回避）。
        /// 返される Span の内容は次回 <see cref="UpdateWeights"/> / <see cref="SetProfile"/>
        /// / <see cref="Dispose"/> 呼出で無効化されるため、フレームをまたいで保持しないこと。
        /// </summary>
        /// <remarks>
        /// 記録の再生中（<see cref="IsReplayingSourceOutput"/>）は、ライブの出力ではなく直近の
        /// <see cref="ApplyRecordedFrame"/> で計算し直した出力を返す（HID-582）。
        /// </remarks>
        public ReadOnlySpan<float> BlendedOutputSpan
        {
            get
            {
                if (_replay != null)
                {
                    return _replay.Output;
                }

                return _finalOutput == null ? ReadOnlySpan<float>.Empty : new ReadOnlySpan<float>(_finalOutput);
            }
        }

        /// <summary>ライブの出力（再生中も入力源から計算した値）。再生中にライブの状態を確かめるため。</summary>
        public ReadOnlySpan<float> LiveBlendedOutputSpan
            => _finalOutput == null ? ReadOnlySpan<float>.Empty : new ReadOnlySpan<float>(_finalOutput);

        /// <summary>記録した入力源ごとの出力を再生しているか（HID-582）。</summary>
        public bool IsReplayingSourceOutput => _replay != null;

        /// <summary>
        /// 記録した入力源ごとの出力の再生を始める（HID-582）。以後 <see cref="ApplyRecordedFrame"/> に渡したフレームから
        /// 下流を <paramref name="snapshot"/>（記録の開始時の設定）で計算し直し、<see cref="BlendedOutputSpan"/> と
        /// <see cref="TryGetExpressionWeight"/> はその結果を返す。
        /// </summary>
        /// <remarks>
        /// ライブの入力源は差し替えず、<see cref="UpdateWeights"/> もそのまま回る（状態が途切れないので、
        /// <see cref="StopSourceOutputReplay"/> の後はライブにそのまま戻る）。出力だけが再生の値になる。
        /// 最初の <see cref="ApplyRecordedFrame"/> までは今のベース値を出す。
        /// </remarks>
        /// <param name="snapshot">記録の開始時に固めた下流の設定。</param>
        public void StartSourceOutputReplay(DownstreamConfigSnapshot snapshot)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            _replaySnapshot = snapshot;
            _replay = new SourceOutputReplayPipeline(snapshot, _blendShapeNames, _baseValues);
        }

        /// <summary>
        /// 記録の 1 フレームから出力を計算し直す（HID-582）。再生していなければ何もしない。ヒープ確保をしない。
        /// </summary>
        public void ApplyRecordedFrame(SourceOutputFrame frame)
        {
            if (_replay == null || frame == null)
            {
                return;
            }

            _replay.Apply(frame);
        }

        /// <summary>記録の再生をやめ、ライブの出力に戻す。再生していなければ何もしない。</summary>
        public void StopSourceOutputReplay()
        {
            _replay = null;
            _replaySnapshot = null;
        }

        public bool IsLiveWeightSuspended => _liveWeightsSuspended;
        public bool LayerNamesAreUnique => _layerNamesAreUnique;

        public bool SuspendLiveWeights()
        {
            if (_liveWeightsSuspended) return false;
            _liveWeightsSuspended = true;
            return true;
        }

        public bool ResumeLiveWeights()
        {
            if (!_liveWeightsSuspended) return false;
            _liveWeightsSuspended = false;
            return true;
        }

        public void ResetWeightsToDeclared()
        {
            if (_layerInterWeights == null) return;
            for (int l = 0; l < _layerInterWeights.Length; l++)
            {
                _layerInterWeights[l] = 1f;
                _lastNotifiedLayerWeights[l] = 1f;
            }
        }

        public bool TrySetBaselineLayerWeight(string layerName, float weight)
        {
            int layerIdx = FindLayerIndex(layerName);
            if (layerIdx < 0) return false;
            float clamped = Clamp01(weight);
            _layerInterWeights[layerIdx] = clamped;
            _lastNotifiedLayerWeights[layerIdx] = clamped;
            return true;
        }

        public bool TryInjectLayerWeight(string layerName, float weight)
        {
            int layerIdx = FindLayerIndex(layerName);
            if (layerIdx < 0) return false;
            _layerInterWeights[layerIdx] = Clamp01(weight);
            return true;
        }

        public void CollectLayerWeights(List<LayerWeightEntry> buffer)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            buffer.Clear();
            var layers = _profile.Layers.Span;
            for (int l = 0; l < layers.Length; l++)
                buffer.Add(new LayerWeightEntry(layers[l].Name, _layerInterWeights[l]));
        }

        private int FindLayerIndex(string layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return -1;
            var layers = _profile.Layers.Span;
            for (int l = 0; l < layers.Length; l++)
                if (layers[l].Name == layerName) return l;
            return -1;
        }

        /// <summary>
        /// 消費点で確定したレイヤー weight の観測者を設定する。
        /// 接続時は現在の実効値を前回通知値へ同期し、接続そのものでは通知しない。
        /// </summary>
        public void SetWeightObserver(ILayerWeightObserver observer)
        {
            _weightObserver = observer;
            if (observer != null)
            {
                SyncLastNotifiedWeights();
            }
        }

        /// <summary>
        /// 起動後に登録された入力源を指定レイヤーへ後付けバインドする。auto mapping OSC の
        /// heartbeat 受信後など、layer 解決時点で未登録だった source を反映するための経路。
        /// heartbeat ごとに新インスタンスが来るため、同 id が既存なら差し替える（内部 registry の
        /// TryRemove/TryAdd 警告を避けるため既存有無を先に確認する）。追加した source は次フレームの
        /// Aggregate で拾われる。
        /// </summary>
        /// <param name="layerIdx">後付けバインド先レイヤー。</param>
        /// <param name="source">登録する入力源。</param>
        public void BindLateInputSource(int layerIdx, IInputSource source)
        {
            BindLateInputSource(layerIdx, source?.Id, source);
        }

        /// <summary>
        /// <see cref="BindLateInputSource(int, IInputSource)"/> の宣言 id 指定版。
        /// <paramref name="declaredId"/>（レイヤー宣言の id = <c>InputSourceRegistry</c> の登録キー）でスロットを同定する。
        /// <c>OscInputSource</c> のように <c>source.Id</c> が常に同じ入力源を同一レイヤーに複数宣言していても、
        /// 置換対象のスロットを取り違えない。
        /// </summary>
        public void BindLateInputSource(int layerIdx, string declaredId, IInputSource source)
        {
            if (source == null || _registry == null)
            {
                return;
            }

            string slotId = string.IsNullOrEmpty(declaredId) ? source.Id : declaredId;
            int existingIdx = _registry.FindSourceIndex(layerIdx, slotId);
            IInputSource slotSource = AcquireLayerSlotSource(layerIdx, source);
            if (existingIdx >= 0)
            {
                // 同 id は同じスロットへその場置換する（スロット順を保つ）。
                IInputSource previousSlotSource = _registry.GetSource(layerIdx, existingIdx);
                if (!_registry.TryReplaceSource(layerIdx, existingIdx, slotSource))
                {
                    ExpressionTriggerInputSourceBase.ReleaseLayerStack(slotSource);
                    return;
                }

                // 同じ入力源の差し替えなら同じ子スタックを取り直しているので、参照数だけが戻る（遷移状態は保たれる）。
                ExpressionTriggerInputSourceBase.ReleaseLayerStack(previousSlotSource);

                MarkLayerHasAdditionalSources(layerIdx);
                return;
            }

            // TryAddSource は末尾スロット（現在の source 数）へ置く。
            if (!_registry.TryAddSource(layerIdx, slotSource, slotId))
            {
                ExpressionTriggerInputSourceBase.ReleaseLayerStack(slotSource);
                return;
            }

            // blend フィルタ（UpdateWeights）がこのレイヤーを含めるよう追加ソース有りフラグを立てる。
            // init 済み解決ソースは 457 行で立つが、購読経由の late-bind はこの経路で立てないと
            // (HasBeenActive || hasAdditional) が false のままレイヤーごと最終ブレンドから外れる。
            MarkLayerHasAdditionalSources(layerIdx);
        }

        private void MarkLayerHasAdditionalSources(int layerIdx)
        {
            if (_layerHasAdditionalSources != null
                && (uint)layerIdx < (uint)_layerHasAdditionalSources.Length)
            {
                _layerHasAdditionalSources[layerIdx] = true;
            }
        }

        /// <summary>
        /// 遅延バインドされた追加入力ソースをレイヤーから除去する。
        /// Unregister 伝搬時に当該 id を合成対象から外し、未解決時挙動へ戻すための薄いラッパ。
        /// </summary>
        /// <param name="layerIdx">対象レイヤー index。</param>
        /// <param name="id">除去する入力ソース id。</param>
        public void UnbindLateInputSource(int layerIdx, string id)
        {
            if (_registry == null || string.IsNullOrEmpty(id))
            {
                return;
            }

            int removedIdx = _registry.FindSourceIndex(layerIdx, id);
            IInputSource removedSource = removedIdx >= 0 ? _registry.GetSource(layerIdx, removedIdx) : null;
            if (!_registry.TryRemoveSource(layerIdx, Hidano.FacialControl.Domain.Models.InputSourceId.Parse(id)))
            {
                return;
            }

            ExpressionTriggerInputSourceBase.ReleaseLayerStack(removedSource);

            if (_layerHasAdditionalSources != null
                && (uint)layerIdx < (uint)_layerHasAdditionalSources.Length)
            {
                _layerHasAdditionalSources[layerIdx] = _registry.GetSourceCountForLayer(layerIdx) > 1;
            }
        }

        /// <summary>
        /// 表情の状態だけを持つトリガー型入力源（レイヤー入力源として登録しない Timeline の state sink など）を、
        /// OverrideMask による他レイヤー抑制の計算対象に加える（HID-297）。スタックに積まれている表情の
        /// OverrideMask が、宣言経路のトリガー型入力源と同じ規則で他レイヤーを抑制する。
        /// 同じインスタンスは重複登録しない。null は無視する。
        /// </summary>
        /// <param name="source">抑制の計算に加える入力源。</param>
        public void RegisterSuppressionStateSource(ExpressionTriggerInputSourceBase source)
        {
            if (source == null || _suppressionStateSources.Contains(source))
            {
                return;
            }

            _suppressionStateSources.Add(source);
        }

        /// <summary>
        /// <see cref="RegisterSuppressionStateSource"/> の逆操作。
        /// </summary>
        /// <returns>取り除いた場合 true。未登録・null は false。</returns>
        public bool UnregisterSuppressionStateSource(ExpressionTriggerInputSourceBase source)
        {
            return source != null && _suppressionStateSources.Remove(source);
        }

        /// <summary>
        /// 指定レイヤーに宣言 id <paramref name="id"/> の追加入力源が接続済みかを返す。
        /// init 時に解決された宣言経路のスロットと、<see cref="BindLateInputSource(int, string, IInputSource)"/>
        /// による後付け接続のどちらも同じスロット同定キー（宣言 id）で判定する。
        /// 範囲外レイヤー・null / 空 id・未初期化（Dispose 済）は false。
        /// </summary>
        /// <param name="layerIdx">対象レイヤー index。</param>
        /// <param name="id">スロット同定キー（レイヤー宣言の id = <c>InputSourceRegistry</c> の登録キー）。</param>
        public bool IsLateInputSourceBound(int layerIdx, string id)
        {
            if (_registry == null || string.IsNullOrEmpty(id))
            {
                return false;
            }

            return _registry.FindSourceIndex(layerIdx, id) >= 0;
        }

        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度を、レイヤーに登録された入力源のうち
        /// <see cref="IExpressionWeightSource"/> を実装するものから集めて返す (HID-530)。
        /// 複数の入力源が同じ Expression を扱うときは最大値を返す。
        /// 適用度は入力源の中での値で、レイヤー weight は掛けていない。
        /// 抑止リスト (HID-531) で止められている Expression は、止められているぶんを差し引いた値
        /// （適用度 × (1 − 抑止係数)）を返す。
        /// 毎フレーム呼んでもヒープ確保をしない。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="weight">適用度 (0..1)。扱う入力源が無ければ 0。</param>
        /// <returns>どれかの入力源が <paramref name="expressionId"/> を扱うなら true。</returns>
        public bool TryGetExpressionWeight(string expressionId, out float weight)
        {
            // 記録の再生中は、記録した適用度から計算し直した値を返す（HID-582。目線バイアスなども再生の値で動く）。
            if (_replay != null)
            {
                return _replay.TryGetExpressionWeight(expressionId, out weight);
            }

            // Overlay の差し替え先（HID-544）は、差し替え元に掛かる抑止も入力源の側で差し引いた値を読む。
            bool found = TryGetSourceExpressionWeight(expressionId, _expressionSuppression, out weight);
            if (found && _expressionSuppression != null)
            {
                weight *= 1f - _expressionSuppression.GetFactor(expressionId);
            }
            return found;
        }

        /// <inheritdoc />
        /// <remarks>
        /// 抑止係数の計算に使う適用度。抑止を差し引かない値（抑止の連鎖で振動しないように）に、
        /// <c>FacialController.Activate</c> でアクティブな表情（系1）を適用度 1 として加える。
        /// </remarks>
        float IExpressionWeightReader.ReadExpressionWeight(string expressionId)
        {
            TryGetRawExpressionWeight(expressionId, out float weight);
            if (weight < 1f)
            {
                for (int i = 0; i < _activatedBeforeSuppression.Count; i++)
                {
                    if (string.Equals(_activatedBeforeSuppression[i].Id, expressionId, StringComparison.Ordinal))
                    {
                        return 1f;
                    }
                }
            }
            return weight;
        }

        /// <summary>
        /// 抑止リスト (HID-531) の抑止係数を計算し直し、Expression を扱う入力源へ渡す。
        /// 系1（<c>FacialController.Activate</c>）の表情は、抑止係数が 0 より大きい間アクティブ集合から外す
        /// （外す・戻すときはその表情の遷移時間でフェードする）。
        /// 系1 から外すかどうかは、このフレームの入力源の Tick より前の値（1 フレーム前の値）で決める。
        /// 入力源の出力に掛ける抑止係数は、Tick の後に <see cref="RecomputeExpressionSuppressionAfterTick"/> で
        /// このフレームの値に計算し直す（HID-550）。
        /// </summary>
        private void UpdateExpressionSuppression()
        {
            if (_expressionSuppression == null || _registry == null)
            {
                return;
            }

            _activatedBeforeSuppression.Clear();
            for (int i = 0; i < _activeBuffer.Count; i++)
            {
                _activatedBeforeSuppression.Add(_activeBuffer[i]);
            }

            _expressionSuppression.Recompute(this);

            for (int l = 0; l < _registry.LayerCount; l++)
            {
                int sourceCount = _registry.GetSourceCountForLayer(l);
                for (int s = 0; s < sourceCount; s++)
                {
                    if (_registry.GetSource(l, s) is IExpressionSuppressible suppressible)
                    {
                        suppressible.SetExpressionSuppression(_expressionSuppression);
                    }
                }
            }

            if (!_expressionSuppression.HasAny)
            {
                return;
            }

            for (int i = _activeBuffer.Count - 1; i >= 0; i--)
            {
                if (_expressionSuppression.GetFactor(_activeBuffer[i].Id) > 0f)
                {
                    _activeBuffer.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// 全入力源の Tick の後、書込みの前に Aggregator から呼ばれる（HID-550）。
        /// 抑止元のこのフレームの適用度で抑止係数を計算し直す。入力源は同じ状態オブジェクトを参照しているので、
        /// 書込み（TryWriteValues）はこのフレームの係数で止める。抑止元が遷移で入る・抜けるフレームでも、
        /// 止められる側との合計がずれない。
        /// </summary>
        private void RecomputeExpressionSuppressionAfterTick()
        {
            _expressionSuppression?.Recompute(this);
        }

        private bool TryGetRawExpressionWeight(string expressionId, out float weight)
        {
            return TryGetSourceExpressionWeight(expressionId, null, out weight);
        }

        // suppression が null なら生の適用度。null でなければ、差し替え元の抑止を差し引ける入力源はその値を返す。
        private bool TryGetSourceExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight)
        {
            weight = 0f;
            if (string.IsNullOrEmpty(expressionId) || _registry == null)
            {
                return false;
            }

            bool found = false;
            for (int l = 0; l < _registry.LayerCount; l++)
            {
                int sourceCount = _registry.GetSourceCountForLayer(l);
                for (int s = 0; s < sourceCount; s++)
                {
                    IInputSource source = _registry.GetSource(l, s);
                    float sourceWeight;
                    if (suppression != null && source is ISuppressionAwareExpressionWeightSource suppressionAware)
                    {
                        if (!suppressionAware.TryGetSuppressedExpressionWeight(expressionId, suppression, out sourceWeight))
                        {
                            continue;
                        }
                    }
                    else if (!(source is IExpressionWeightSource weightSource)
                        || !weightSource.TryGetExpressionWeight(expressionId, out sourceWeight))
                    {
                        continue;
                    }

                    found = true;
                    if (sourceWeight > weight)
                    {
                        weight = sourceWeight;
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// プロファイルの <c>inputSources</c> 宣言から生成された Expression トリガー型
        /// 入力源を id で検索する。ランタイム UI（<see cref="Adapters.Playable.FacialController"/>
        /// 経由のデモ HUD / Editor ツール）から特定アダプタを掴んで <c>TriggerOn</c> /
        /// <c>TriggerOff</c> を直接呼びたい場合に利用する。
        /// </summary>
        /// <param name="id">検索する <see cref="IInputSource.Id"/>。null / 空文字は false。</param>
        /// <param name="source">見つかった <see cref="ExpressionTriggerInputSourceBase"/>
        /// インスタンス、見つからない場合は null。</param>
        /// <returns>id が一致し、かつ <see cref="InputSourceType.ExpressionTrigger"/> 型の
        /// 追加ソースとして登録されていれば true。ValueProvider 型および未登録 id では false。</returns>
        public bool TryGetExpressionTriggerSourceById(string id, out ExpressionTriggerInputSourceBase source)
        {
            source = null;
            if (string.IsNullOrEmpty(id) || _additionalInputSources == null)
            {
                return false;
            }

            for (int i = 0; i < _additionalInputSources.Count; i++)
            {
                var entry = _additionalInputSources[i];
                if (!(entry.source is ExpressionTriggerInputSourceBase triggerSource))
                {
                    continue;
                }

                string declaredId = _additionalInputSourceIds != null && i < _additionalInputSourceIds.Count
                    ? _additionalInputSourceIds[i]
                    : null;
                if (triggerSource.Id == id || string.Equals(declaredId, id, StringComparison.Ordinal))
                {
                    source = triggerSource;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// プロファイルを切り替え、遷移状態をリセットする。
        /// </summary>
        /// <param name="profile">新しいプロファイル</param>
        /// <param name="blendShapeNames">新しい BlendShape 名リスト</param>
        public void SetProfile(FacialProfile profile, string[] blendShapeNames)
        {
            _profile = profile;
            _blendShapeNames = blendShapeNames ?? throw new ArgumentNullException(nameof(blendShapeNames));
            _layerWeights.Clear();
            BuildAggregatorPipeline();

            // 再生中は、記録の設定のまま出力の並び（今の BlendShape 名）だけを合わせ直す。
            if (_replaySnapshot != null)
            {
                _replay = new SourceOutputReplayPipeline(_replaySnapshot, _blendShapeNames, _baseValues);
            }
        }

        /// <summary>
        /// Sets the optional observer for values consumed by the layer aggregator.
        /// The setting is retained when the profile rebuilds the aggregator pipeline.
        /// </summary>
        public void SetSourceValueObserver(ILayerSourceValueObserver observer)
        {
            _sourceValueObserver = observer;
            _aggregator?.SetSourceValueObserver(observer);
        }

        /// <summary>
        /// 入力源ごとの出力の記録中に使っているバッファ（HID-580）。記録していないときは null。
        /// </summary>
        public SourceOutputFrame SourceOutputCaptureFrame => _captureFrame;

        /// <summary>
        /// 入力源ごとの出力の記録を始める（HID-580）。以後の <see cref="UpdateWeights"/> ごとに、返したバッファへ
        /// 1 フレームぶんを記録する: 全スロットの出力と付随情報（Aggregator の記録点）、レイヤー weight と合成への参加、
        /// 系1 で Activate されている表情（抑止で外す前）、抑止だけに登録される状態入力源。
        /// </summary>
        /// <remarks>
        /// 記録は次の <see cref="UpdateWeights"/> から始まる（フレーム境界）。既に記録中なら同じバッファを返す。
        /// バッファはこの時点のレイアウトで確保する。Profile の切り替えでは同じバッファのレイアウトを作り直し、
        /// 後付けの入力源で registry が広がったときはスロットを広げる（いずれも <see cref="SourceOutputFrame.LayoutVersion"/> が変わる）。
        /// </remarks>
        public SourceOutputFrame StartSourceOutputCapture()
        {
            if (_captureFrame != null)
            {
                return _captureFrame;
            }

            int slotsPerLayer = _registry?.MaxSourcesPerLayer ?? 0;
            _captureFrame = new SourceOutputFrame(_profile.Layers.Length, slotsPerLayer, _blendShapeNames.Length, CollectExpressionIds());
            _captureFrame.EnsureStateSourceCapacity(_suppressionStateSources.Count);
            _aggregator?.SetSourceOutputCapture(_captureFrame, _expressionSuppression);
            return _captureFrame;
        }

        /// <summary>入力源ごとの出力の記録をやめる。記録していなければ何もしない。</summary>
        public void StopSourceOutputCapture()
        {
            _captureFrame = null;
            _aggregator?.SetSourceOutputCapture(null, null);
        }

        /// <summary>
        /// 下流（合成・OverrideMask・抑止・目線）の再計算が読む設定を、今の Profile から複製して返す（HID-580）。
        /// 記録の開始時に呼び、再生時に今の Profile を読まないようにするために使う。
        /// </summary>
        /// <param name="gazeChannels">目線の channel の設定（目線は Adapters 層が持つので呼び出し側が渡す）。null は空。</param>
        public DownstreamConfigSnapshot CreateDownstreamConfigSnapshot(IReadOnlyList<GazeChannelConfigSnapshot> gazeChannels = null)
        {
            var layerSpan = _profile.Layers.Span;
            var layers = new LayerConfigSnapshot[layerSpan.Length];
            for (int l = 0; l < layerSpan.Length; l++)
            {
                layers[l] = new LayerConfigSnapshot(layerSpan[l].Name, layerSpan[l].Priority, layerSpan[l].ExclusionMode);
            }

            var expressionSpan = _profile.Expressions.Span;
            var expressions = new ExpressionConfigSnapshot[expressionSpan.Length];
            for (int i = 0; i < expressionSpan.Length; i++)
            {
                Expression expression = expressionSpan[i];
                expressions[i] = new ExpressionConfigSnapshot(
                    expression.Id,
                    _profile.GetEffectiveLayer(expression),
                    expression.OverrideMask,
                    expression.SuppressedExpressionIds.ToArray());
            }

            return new DownstreamConfigSnapshot(_blendShapeNames, _baseValues, layers, expressions, gazeChannels);
        }

        private string[] CollectExpressionIds()
        {
            var expressionSpan = _profile.Expressions.Span;
            var ids = new string[expressionSpan.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = expressionSpan[i].Id;
            }
            return ids;
        }

        // フレームの頭で呼ぶ。容量を合わせてフレームを始め、系1 で Activate されている表情（抑止で外す前）を記録する。
        private void BeginCaptureFrame(SourceOutputFrame frame, float deltaTime)
        {
            frame.EnsureSlotsPerLayer(_registry.MaxSourcesPerLayer);
            frame.EnsureStateSourceCapacity(_suppressionStateSources.Count);
            frame.BeginFrame(deltaTime);
            frame.CaptureSystem1Activated(_activeBuffer);
        }

        // 合成の後で呼ぶ。Aggregator を通らない情報（レイヤー weight と合成への参加、抑止だけの状態入力源）を記録する。
        private void EndCaptureFrame(SourceOutputFrame frame)
        {
            int layerCount = _layerSources.Length < frame.LayerCount ? _layerSources.Length : frame.LayerCount;
            for (int l = 0; l < layerCount; l++)
            {
                bool hasAdditional = _layerHasAdditionalSources != null
                    && l < _layerHasAdditionalSources.Length
                    && _layerHasAdditionalSources[l];
                frame.SetLayerState(l, _layerInterWeights[l], _layerSources[l].HasBeenActive || hasAdditional);
            }

            int stateCount = _suppressionStateSources.Count;
            for (int i = 0; i < stateCount; i++)
            {
                ExpressionTriggerInputSourceBase state = _suppressionStateSources[i];
                frame.CaptureStateSource(i, state, state);
            }
            frame.SetStateSourceCount(stateCount);
        }

        /// <summary>
        /// 内部の Registry が保持する NativeArray を解放する。
        /// 呼出後に <see cref="UpdateWeights"/> / <see cref="SetProfile"/> を呼ぶと
        /// 再構築は行われず、<see cref="GetBlendedOutput"/> は直近の出力コピーを返し続ける。
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            StopSourceOutputCapture();
            StopSourceOutputReplay();
            ReleaseLayerSlotSources();
            DisposePipeline();
            _suppressionStateSources.Clear();
            _disposed = true;
            GC.SuppressFinalize(this);
        }

        ~LayerUseCase()
        {
            // Finalizer による保険: NativeArray.Dispose は明示 Dispose を想定しているが、
            // 既存テストが LayerUseCase を Dispose しないため、漏れた NativeArray を回収する。
            // 子スタックの返却は入力源（別スレッドから触れない管理オブジェクト）を書き換えるため、ここでは行わない。
            DisposePipeline();
        }

        /// <summary>
        /// レイヤー <paramref name="layerIdx"/> のスロットへ登録するものを返す。トリガー型入力源は、そのレイヤー専用の
        /// 子スタックに差し替える（HID-418。表情は Expression.Layer のレイヤーの子スタックにだけ積まれ、
        /// そのレイヤーの排他モードで合成され、Tick もレイヤーごとに 1 回になる）。
        /// </summary>
        private IInputSource AcquireLayerSlotSource(int layerIdx, IInputSource source)
        {
            var layerSpan = _profile.Layers.Span;
            if ((uint)layerIdx >= (uint)layerSpan.Length)
            {
                return source;
            }

            return ExpressionTriggerInputSourceBase.AcquireLayerStack(
                source,
                layerSpan[layerIdx].Name,
                layerSpan[layerIdx].ExclusionMode);
        }

        /// <summary>
        /// registry の全スロットで取っている子スタックを入力源へ返却する。パイプラインを捨てる直前に呼ぶ。
        /// </summary>
        private void ReleaseLayerSlotSources()
        {
            ReleaseLayerSlotSources(CollectLayerSlotSources());
        }

        private List<IInputSource> CollectLayerSlotSources()
        {
            var sources = new List<IInputSource>();
            if (_registry == null)
            {
                return sources;
            }

            for (int l = 0; l < _registry.LayerCount; l++)
            {
                int count = _registry.GetSourceCountForLayer(l);
                for (int s = 0; s < count; s++)
                {
                    IInputSource source = _registry.GetSource(l, s);
                    if (source != null)
                    {
                        sources.Add(source);
                    }
                }
            }

            return sources;
        }

        private static void ReleaseLayerSlotSources(List<IInputSource> sources)
        {
            for (int i = 0; i < sources.Count; i++)
            {
                ExpressionTriggerInputSourceBase.ReleaseLayerStack(sources[i]);
            }
        }

        private void DisposePipeline()
        {
            _registry?.Dispose();
            _registry = null;
            _aggregator = null;
        }

        private void BuildAggregatorPipeline()
        {
            // 旧スロットの子スタックは、新しいスロットで取り直した後に返却する。先に返すと、作り直しの途中で
            // 子スタックが一時的に減り、残りへの振り分け直しと深さ制限で表情が失われる。
            List<IInputSource> previousSlotSources = CollectLayerSlotSources();
            DisposePipeline();

            int bsCount = _blendShapeNames.Length;
            _finalOutput = new float[bsCount];
            _baseValues = BuildBaseExpressionValues(bsCount);
            InitializeGroupedByLayerBuffer();

            int layerCount = _profile.Layers.Length;
            _layerNamesAreUnique = true;
            var layerNames = new HashSet<string>();
            for (int i = 0; i < layerCount; i++)
                if (!layerNames.Add(_profile.Layers.Span[i].Name)) _layerNamesAreUnique = false;
            _layerPriorities = layerCount == 0 ? Array.Empty<int>() : new int[layerCount];
            _layerInterWeights = layerCount == 0 ? Array.Empty<float>() : new float[layerCount];
            _layerSources = layerCount == 0 ? Array.Empty<LayerExpressionSource>() : new LayerExpressionSource[layerCount];
            _layerInputScratch = layerCount == 0 ? Array.Empty<LayerBlender.LayerInput>() : new LayerBlender.LayerInput[layerCount];
            _filteredLayerInputs = layerCount == 0 ? Array.Empty<LayerBlender.LayerInput>() : new LayerBlender.LayerInput[layerCount];
            _layerHasAdditionalSources = layerCount == 0 ? Array.Empty<bool>() : new bool[layerCount];
            _layerSuppressed = layerCount == 0 ? Array.Empty<bool>() : new bool[layerCount];
            var suppression = new ExpressionSuppressionState(_profile);
            _expressionSuppression = suppression.HasSuppressors ? suppression : null;

            var bindings =new List<(int layerIdx, int sourceIdx, IInputSource source)>(layerCount);
            var bindingSlotIds = new List<string>(layerCount);
            var layerSpan = _profile.Layers.Span;
            for (int l = 0; l < layerCount; l++)
            {
                _layerPriorities[l] = layerSpan[l].Priority;
                _layerInterWeights[l] = 1f;
                var src = new LayerExpressionSource(bsCount);
                _layerSources[l] = src;
                bindings.Add((l, 0, src));
                bindingSlotIds.Add(null);
            }

            // 追加の IInputSource を各レイヤー内 sourceIdx=1,2,... に割当。
            // sourceIdx=0 は LayerExpressionSource の予約枠。
            if (_additionalInputSources != null && _additionalInputSources.Count > 0 && layerCount > 0)
            {
                var nextSourceIdx = new int[layerCount];
                for (int l = 0; l < layerCount; l++)
                {
                    nextSourceIdx[l] = 1;
                }
                for (int i = 0; i < _additionalInputSources.Count; i++)
                {
                    var entry = _additionalInputSources[i];
                    if ((uint)entry.layerIdx >= (uint)layerCount || entry.source == null)
                    {
                        continue;
                    }
                    int sourceIdx = nextSourceIdx[entry.layerIdx]++;
                    bindings.Add((entry.layerIdx, sourceIdx, AcquireLayerSlotSource(entry.layerIdx, entry.source)));
                    bindingSlotIds.Add(
                        _additionalInputSourceIds != null && i < _additionalInputSourceIds.Count
                            ? _additionalInputSourceIds[i]
                            : null);
                    _layerHasAdditionalSources[entry.layerIdx] = true;
                }
            }

            _registry = new LayerInputSourceRegistry(_profile, bsCount, bindings, bindingSlotIds);
            _aggregator = new LayerInputSourceAggregator(_registry, bsCount);
            _aggregator.SetSourceValueObserver(_sourceValueObserver);
            if (_expressionSuppression != null)
            {
                _recomputeExpressionSuppression ??= RecomputeExpressionSuppressionAfterTick;
                _aggregator.SetSourcesTickedCallback(_recomputeExpressionSuppression);
            }
            if (_captureFrame != null)
            {
                // 記録中の Profile 切り替え: 同じバッファのレイアウトを作り直して記録を続ける（HID-580）。
                _captureFrame.Relayout(layerCount, _registry.MaxSourcesPerLayer, bsCount, CollectExpressionIds());
                _aggregator.SetSourceOutputCapture(_captureFrame, _expressionSuppression);
            }
            ReleaseLayerSlotSources(previousSlotSources);

            _lastNotifiedLayerWeights = layerCount == 0 ? Array.Empty<float>() : new float[layerCount];
            InitializeUnobservedWeights(_lastNotifiedLayerWeights);
            if (_weightObserver != null)
            {
                SyncLastNotifiedWeights();
            }
        }

        private void NotifyWeightChanges()
        {
            if (_weightObserver == null)
            {
                return;
            }

            var layerSpan = _profile.Layers.Span;
            for (int l = 0; l < layerSpan.Length; l++)
            {
                float layerWeight = _layerInterWeights[l];
                if (WeightsDiffer(layerWeight, _lastNotifiedLayerWeights[l]))
                {
                    _lastNotifiedLayerWeights[l] = layerWeight;
                    _weightObserver.OnLayerWeightSample(layerSpan[l].Name, layerWeight);
                }
            }
        }

        private void SyncLastNotifiedWeights()
        {
            if (_registry == null)
            {
                return;
            }

            var layerSpan = _profile.Layers.Span;
            for (int l = 0; l < layerSpan.Length; l++)
            {
                _lastNotifiedLayerWeights[l] = _layerInterWeights[l];
            }
        }

        private static void InitializeUnobservedWeights(float[] weights)
        {
            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] = float.NaN;
            }
        }

        private static bool WeightsDiffer(float current, float previous)
        {
            return BitConverter.SingleToInt32Bits(current) != BitConverter.SingleToInt32Bits(previous);
        }

        /// <summary>
        /// レイヤーに接続された系2（<see cref="ExpressionTriggerInputSourceBase"/>。構築時の宣言経路と後付け）と、
        /// <see cref="RegisterSuppressionStateSource"/> で登録した状態入力源の
        /// <see cref="ExpressionTriggerInputSourceBase.ActiveExpressionIds"/> を走査し、
        /// 実機で active な表情を <paramref name="buffer"/> に集約する（layerOverrideMask 抑制計算用）。
        /// 同一 id が複数 sink に積まれていても OverrideMask 適用は冪等なので重複は許容する。
        /// </summary>
        private void CollectActiveExpressionsFromAdditionalSources(List<Expression> buffer)
        {
            buffer.Clear();
            // レイヤーに接続されたトリガー型入力源（構築時の宣言経路と BindLateInputSource の後付けの両方）。
            // スロットに入っているのはレイヤー別の子スタック（HID-418）で、全レイヤー分を合わせると親のスタックと同じ集合になる。
            if (_registry != null)
            {
                // slot 0 は通常は系1（LayerExpressionSource。対象外）。ただし id が同じ "input" の入力源を後付けすると
                // slot 0 が置き換わるので、slot 0 も型で判定する。REC の再生（HID-582）は記録から型を区別できないため
                // slot 1 以降で読む（この置き換えのケースだけライブとずれる）。
                for (int l = 0; l < _registry.LayerCount; l++)
                {
                    int sourceCount = _registry.GetSourceCountForLayer(l);
                    for (int s = 0; s < sourceCount; s++)
                    {
                        if (_registry.GetSource(l, s) is ExpressionTriggerInputSourceBase trigger)
                        {
                            AddActiveExpressions(trigger, buffer);
                        }
                    }
                }
            }

            for (int i = 0; i < _suppressionStateSources.Count; i++)
            {
                AddActiveExpressions(_suppressionStateSources[i], buffer);
            }
        }

        private void AddActiveExpressions(IActiveExpressionIdSource trigger, List<Expression> buffer)
        {
            var ids = trigger.ActiveExpressionIds;
            if (ids == null)
            {
                return;
            }
            for (int j = 0; j < ids.Count; j++)
            {
                var expr = _profile.FindExpressionById(ids[j]);
                if (expr.HasValue)
                {
                    buffer.Add(expr.Value);
                }
            }
        }

        private Dictionary<string, List<Expression>> GroupByLayer(List<Expression> expressions)
        {
            ClearGroupedByLayerBuffer();

            for (int i = 0; i < expressions.Count; i++)
            {
                string effectiveLayer = _profile.GetEffectiveLayer(expressions[i]);

                // 事前確保辞書（_groupedByLayer のキー = profile.Layers 名）に無い宣言外レイヤー名は
                // 新規 List を確保せずスキップする（毎フレヒープ確保を避ける / 設計 OQ2）。
                // GetEffectiveLayer は空レイヤー（Layers.Span.Length==0）時に expression.Layer＝宣言外名を
                // 返し得るが、消費側（UpdateWeights 出力ループ）は profile.Layers をキーに走査するため、
                // 宣言外レイヤー名の表情は元々下流で読まれず、ドロップしても結果は不変。
                if (!_groupedByLayer.TryGetValue(effectiveLayer, out var list))
                {
                    continue;
                }
                if (list.Count == 0)
                {
                    _activeGroupedLayerKeys.Add(effectiveLayer);
                }
                list.Add(expressions[i]);
            }

            return _groupedByLayer;
        }

        private void InitializeGroupedByLayerBuffer()
        {
            _groupedByLayer.Clear();

            var layerSpan = _profile.Layers.Span;
            for (int i = 0; i < layerSpan.Length; i++)
            {
                _groupedByLayer[layerSpan[i].Name] = new List<Expression>();
            }
        }

        private void ClearGroupedByLayerBuffer()
        {
            for (int i = 0; i < _activeGroupedLayerKeys.Count; i++)
            {
                string layerName = _activeGroupedLayerKeys[i];
                if (_groupedByLayer.TryGetValue(layerName, out var list))
                {
                    list.Clear();
                }
            }
            _activeGroupedLayerKeys.Clear();
        }

        /// <summary>
        /// プロファイルのベース表情 (<see cref="FacialProfile.BaseExpression"/>) を
        /// BlendShape index 順の初期値配列へ解決する。
        /// <para>
        /// 照合は BlendShape 名ベース（Ordinal 完全一致）で行い、モデルに存在しない名前は無視する。
        /// 同名 BlendShape が複数 renderer に存在する場合は該当する全 index へ同じ値を適用する
        /// （出力ライター側の名前ベース転写と整合させるため）。値は 0..1 にクランプする。
        /// </para>
        /// </summary>
        private float[] BuildBaseExpressionValues(int bsCount)
        {
            var values = bsCount == 0 ? Array.Empty<float>() : new float[bsCount];

            var baseSpan = _profile.BaseExpression.Span;
            if (bsCount == 0 || baseSpan.Length == 0)
            {
                return values;
            }

            for (int i = 0; i < baseSpan.Length; i++)
            {
                string name = baseSpan[i].Name;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                float value = Clamp01(baseSpan[i].Value);
                for (int k = 0; k < bsCount; k++)
                {
                    if (string.Equals(_blendShapeNames[k], name, StringComparison.Ordinal))
                    {
                        values[k] = value;
                    }
                }
            }

            return values;
        }

        private static float Clamp01(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        /// <summary>
        /// 1 レイヤー分の Expression ベース遷移を <see cref="IInputSource"/> として
        /// <see cref="LayerInputSourceAggregator"/> へ供給する内部アダプタ。
        /// 旧 <c>LayerUseCase.LayerTransitionState</c> が保持していた
        /// snapshot / target / current / elapsed / curve / previousActiveIds を内包し、
        /// <see cref="Tick"/> で <see cref="TransitionCalculator.ComputeBlendWeight"/> +
        /// <see cref="ExclusionResolver.ResolveLastWins"/> による補間を進める。
        /// </summary>
        private sealed class LayerExpressionSource : IInputSource, IActiveExpressionIdSource
        {
            // 値を「触っていない」とみなす閾値。これ未満は ContributeMask に乗せない。
            // LipSyncProvider の ContributeThreshold と同値で整合させる。
            private const float ContributeThreshold = 1e-4f;

            public string Id => "input";
            public InputSourceType Type => InputSourceType.ExpressionTrigger;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask => _contributeMask;

            public bool HasBeenActive { get; private set; }

            /// <summary>このレイヤーで今 active な系1 の表情（抑止で外した後。末尾が最新）。</summary>
            public IReadOnlyList<string> ActiveExpressionIds => _previousActiveIds;

            private readonly BitArray _contributeMask;
            private readonly float[] _snapshotValues;
            private readonly float[] _targetValues;
            private readonly float[] _currentValues;
            private readonly List<string> _previousActiveIds;
            private float _elapsedTime;
            private float _duration;
            private TransitionCurve _curve;
            private bool _isComplete;

            public LayerExpressionSource(int blendShapeCount)
            {
                BlendShapeCount = blendShapeCount;
                // 初期状態は「何も触らない」: 表情未活性のレイヤーが他レイヤーを上書きするのを防ぐ。
                // UpdateExpressions / Tick で snapshot/target/current の非ゼロ index に応じて動的に再計算する。
                _contributeMask = new BitArray(blendShapeCount, false);
                _snapshotValues = new float[blendShapeCount];
                _targetValues = new float[blendShapeCount];
                _currentValues = new float[blendShapeCount];
                _previousActiveIds = new List<string>();
                _elapsedTime = 0f;
                _duration = 0f;
                _curve = TransitionCurve.Linear;
                _isComplete = true;
                HasBeenActive = false;
            }

            public void UpdateExpressions(
                List<Expression> currentExpressions,
                ExclusionMode exclusionMode,
                string[] blendShapeNames)
            {
                bool changed = DetectExpressionChange(currentExpressions);
                if (changed)
                {
                    Array.Copy(_currentValues, _snapshotValues, _currentValues.Length);
                    ComputeTargetValues(currentExpressions, exclusionMode, blendShapeNames);

                    if (currentExpressions.Count > 0)
                    {
                        var lastExpr = currentExpressions[currentExpressions.Count - 1];
                        _duration = lastExpr.TransitionDuration;
                        _curve = lastExpr.TransitionCurve;
                    }
                    else
                    {
                        // active が空に遷移した場合は、直前 active だった expression の transition を
                        // 流用してゼロ (= rest) へ補間する。Curve は直前と同じものを保つ。
                        // Duration は直前 active の値が残っているのでそのまま再利用する
                        // (もし 0 のままだと _isComplete が即 true になり一気にゼロへスナップする)。
                    }
                    _elapsedTime = 0f;
                    _isComplete = false;

                    UpdateActiveIds(currentExpressions);
                    // snapshot ∪ target で遷移中に触る index を mask に乗せる。
                    // 直前 active から target 0 へ抜けるケースでも snapshot 側で拾える。
                    RebuildContributeMaskForTransition();
                }

                HasBeenActive = true;
            }

            public void SnapToExpressions(
                List<Expression> currentExpressions,
                ExclusionMode exclusionMode,
                string[] blendShapeNames)
            {
                ComputeTargetValues(currentExpressions, exclusionMode, blendShapeNames);
                Array.Copy(_targetValues, _snapshotValues, _targetValues.Length);
                Array.Copy(_targetValues, _currentValues, _targetValues.Length);
                _elapsedTime = _duration;
                _isComplete = true;
                UpdateActiveIds(currentExpressions);
                RebuildContributeMaskFromCurrent();
                HasBeenActive = HasBeenActive || currentExpressions.Count > 0;
            }

            public void Tick(float deltaTime)
            {
                if (_isComplete)
                    return;

                _elapsedTime += deltaTime;
                float weight = TransitionCalculator.ComputeBlendWeight(_curve, _elapsedTime, _duration);
                ExclusionResolver.ResolveLastWins(_snapshotValues, _targetValues, weight, _currentValues);

                if (_elapsedTime >= _duration)
                {
                    _isComplete = true;
                    // 遷移が完了したら mask を current 値で再評価する。
                    // 表情が完全に rest (全 0) に戻ったレイヤーはここで mask が空になり、
                    // 上位レイヤーが下位レイヤーを上書き潰す問題が止まる (= リップシンクと表情のブレンド維持)。
                    RebuildContributeMaskFromCurrent();
                }
            }

            public bool TryWriteValues(Span<float> output)
            {
                // mask が空 (= 触る index がない) のときは無効ソース扱いにし、
                // aggregator 側で layerMask への OR 集約をスキップさせる。
                // これにより「表情未活性レイヤー」が下位レイヤーを 0 で上書きしなくなる。
                if (!HasAnyContributeIndex())
                {
                    return false;
                }

                int len = output.Length < _currentValues.Length ? output.Length : _currentValues.Length;
                for (int i = 0; i < len; i++)
                {
                    output[i] = _currentValues[i];
                }
                return true;
            }

            private void RebuildContributeMaskForTransition()
            {
                int n = _contributeMask.Length;
                for (int i = 0; i < n; i++)
                {
                    float s = _snapshotValues[i];
                    float t = _targetValues[i];
                    float c = _currentValues[i];
                    bool any = (s > ContributeThreshold || s < -ContributeThreshold)
                        || (t > ContributeThreshold || t < -ContributeThreshold)
                        || (c > ContributeThreshold || c < -ContributeThreshold);
                    _contributeMask[i] = any;
                }
            }

            private void RebuildContributeMaskFromCurrent()
            {
                int n = _contributeMask.Length;
                for (int i = 0; i < n; i++)
                {
                    float c = _currentValues[i];
                    _contributeMask[i] = c > ContributeThreshold || c < -ContributeThreshold;
                }
            }

            private bool HasAnyContributeIndex()
            {
                int n = _contributeMask.Length;
                for (int i = 0; i < n; i++)
                {
                    if (_contributeMask[i]) return true;
                }
                return false;
            }

            private bool DetectExpressionChange(List<Expression> currentExpressions)
            {
                if (_previousActiveIds.Count != currentExpressions.Count)
                    return true;

                for (int i = 0; i < currentExpressions.Count; i++)
                {
                    if (_previousActiveIds[i] != currentExpressions[i].Id)
                        return true;
                }

                return false;
            }

            private void UpdateActiveIds(List<Expression> expressions)
            {
                _previousActiveIds.Clear();
                for (int i = 0; i < expressions.Count; i++)
                {
                    _previousActiveIds.Add(expressions[i].Id);
                }
            }

            private void ComputeTargetValues(
                List<Expression> expressions,
                ExclusionMode exclusionMode,
                string[] blendShapeNames)
            {
                Array.Clear(_targetValues, 0, _targetValues.Length);

                // expressions が空の場合は target = ゼロのまま (= rest 状態へ補間)。
                if (expressions.Count == 0)
                {
                    return;
                }

                if (exclusionMode == ExclusionMode.LastWins)
                {
                    var lastExpr = expressions[expressions.Count - 1];
                    MapBlendShapeValues(lastExpr, _targetValues, blendShapeNames);
                }
                else
                {
                    for (int e = 0; e < expressions.Count; e++)
                    {
                        MapBlendShapeValuesAdditive(expressions[e], _targetValues, blendShapeNames);
                    }
                }
            }

            private static void MapBlendShapeValues(Expression expression, float[] target, string[] blendShapeNames)
            {
                var bsSpan = expression.BlendShapeValues.Span;
                for (int v = 0; v < bsSpan.Length; v++)
                {
                    int idx = FindBlendShapeIndex(bsSpan[v].Name, blendShapeNames);
                    if (idx >= 0)
                    {
                        target[idx] = bsSpan[v].Value;
                    }
                }
            }

            private static void MapBlendShapeValuesAdditive(Expression expression, float[] target, string[] blendShapeNames)
            {
                var bsSpan = expression.BlendShapeValues.Span;
                for (int v = 0; v < bsSpan.Length; v++)
                {
                    int idx = FindBlendShapeIndex(bsSpan[v].Name, blendShapeNames);
                    if (idx >= 0)
                    {
                        float sum = target[idx] + bsSpan[v].Value;
                        if (sum < 0f) sum = 0f;
                        else if (sum > 1f) sum = 1f;
                        target[idx] = sum;
                    }
                }
            }

            private static int FindBlendShapeIndex(string name, string[] blendShapeNames)
            {
                for (int i = 0; i < blendShapeNames.Length; i++)
                {
                    if (blendShapeNames[i] == name)
                        return i;
                }
                return -1;
            }
        }
    }
}
