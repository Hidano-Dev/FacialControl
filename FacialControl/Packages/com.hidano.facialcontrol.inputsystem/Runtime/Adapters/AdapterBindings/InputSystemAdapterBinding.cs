using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.InputSystem.Adapters.ScriptableObject;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Hidano.FacialControl.Adapters.AdapterBindings.InputSystem
{
    /// <summary>
    /// InputSystem 結線（Trigger + Analog + Gaze）を 1 binding に集約した
    /// <see cref="AdapterBindingBase"/> 派生。
    /// </summary>
    /// <remarks>
    /// Trigger / Analog / Gaze の経路を
    /// <see cref="ExpressionBindingEntry.bindingMode"/> で分別する単一の
    /// <c>_expressionBindings</c> リストに統合する。
    /// <list type="bullet">
    ///   <item><see cref="OnStart"/>: <see cref="InputActionAsset.Instantiate()"/> +
    ///         <see cref="InputActionMap.Enable"/> +
    ///         <see cref="ExpressionInputSourceAdapter"/> の AddComponent +
    ///         primary <see cref="IInputSource"/> 登録 + Analog source 登録 + Gaze provider 構築。</item>
    ///   <item><see cref="OnLateTick"/>: analog Tick + Gaze provider Apply（旧 LateUpdate 相当）。</item>
    ///   <item><see cref="Dispose"/>: ActionMap.Disable + runtime Asset destroy + provider dispose。</item>
    /// </list>
    /// </remarks>
    [Serializable]
    [FacialAdapterBinding(displayName: "Input System")]
    public sealed class InputSystemAdapterBinding : AdapterBindingBase, IAdapterBindingDeclaredInputs, IAdapterBindingTargetLayerInputs, IGazeChannelConsumer, IGazeSourceProvider, IAnalogExpressionBindingDeclaration
    {
        [Tooltip("キーアサインを定義する InputActionAsset。Project ウィンドウで作成した .inputactions をここに割り当てる。")]
        [SerializeField]
        private InputActionAsset _inputActionAsset;

        [Tooltip("対象 ActionMap の名前。既定は \"Expression\"。")]
        [SerializeField]
        private string _actionMapName = "Expression";

        [Tooltip("InputAction 名と Expression ID の対応一覧。動作モード (Normal/Gaze/Analog) はエントリ毎に指定。")]
        [SerializeField]
        private List<ExpressionBindingEntry> _expressionBindings = new List<ExpressionBindingEntry>();

        [NonSerialized] private InputActionAsset _runtimeActionAsset;
        [NonSerialized] private InputActionMap _runtimeActionMap;
        [NonSerialized] private ExpressionTriggerInputSource _triggerSink;
        [NonSerialized] private ExpressionInputSourceAdapter _adapter;
        [NonSerialized] private List<InputActionAnalogSource> _analogSources;
        [NonSerialized] private AnalogExpressionInputSource _analogExpressionSink;
        [NonSerialized] private IReadOnlyList<string> _injectedGazeChannelIds;
        [NonSerialized] private HashSet<string> _warnedMissingGazeChannelIds;
        [NonSerialized] private bool _isStarted;

        // Overlay 経路 (HID-531): 重ね先レイヤーごとの AnalogExpressionInputSource。
        [NonSerialized] private List<AnalogExpressionInputSource> _overlaySinks;

        // 実際に登録した Overlay ソースと重ね先レイヤー。起動時に重ね先レイヤーへ自動で宣言する (HID-536)。
        [NonSerialized] private List<TargetLayerInput> _registeredOverlayInputs;

        /// <summary>
        /// Overlay モードのソース id の接頭辞。<c>&lt;slug&gt;:overlay.&lt;重ね先レイヤー名&gt;</c> で登録し、
        /// 重ね先レイヤーへ起動時に自動で宣言する（Profile に書かなくてよい）。
        /// </summary>
        public const string OverlayIdPrefix = "overlay";

        /// <summary><see cref="ExpressionBindingEntry.overlayTargetLayer"/> が空のときの重ね先レイヤー名。</summary>
        public const string DefaultOverlayTargetLayer = "overlay";

        /// <summary>キーアサインを定義する InputActionAsset（Inspector / API 用）。</summary>
        public InputActionAsset InputActionAsset
        {
            get => _inputActionAsset;
            set => _inputActionAsset = value;
        }

        /// <summary>対象 ActionMap の名前。</summary>
        public string ActionMapName
        {
            get => _actionMapName;
            set => _actionMapName = value;
        }

        /// <summary><see cref="OnStart"/> 後に解決される runtime ActionAsset（<see cref="UnityEngine.Object.Instantiate(UnityEngine.Object)"/> clone）。</summary>
        public InputActionAsset RuntimeActionAsset => _runtimeActionAsset;

        /// <summary><see cref="OnStart"/> 後に解決される runtime ActionMap。</summary>
        public InputActionMap RuntimeActionMap => _runtimeActionMap;

        /// <summary><see cref="OnStart"/> 完了後 true、<see cref="Dispose"/> 後 false。</summary>
        public bool IsStarted => _isStarted;

        /// <summary>
        /// テスト / プログラムからの構成注入。Inspector 経由で設定される値と同等の効果を持つ。
        /// </summary>
        public void Configure(
            InputActionAsset asset,
            string actionMapName,
            IReadOnlyList<ExpressionBindingEntry> expressionBindings)
        {
            _inputActionAsset = asset;
            _actionMapName = actionMapName;
            _expressionBindings = expressionBindings == null
                ? new List<ExpressionBindingEntry>()
                : new List<ExpressionBindingEntry>(expressionBindings);
        }

        /// <inheritdoc />
        public void ConfigureGazeChannels(IReadOnlyList<string> channelIds)
        {
            _injectedGazeChannelIds = channelIds;
            _warnedMissingGazeChannelIds = null;
        }

        /// <inheritdoc />
        public IEnumerable<GazeSourceDeclaration> GetGazeSourceDeclarations()
        {
            if (_expressionBindings == null) yield break;
            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry != null && entry.bindingMode == BindingMode.Gaze
                    && GazeSourceIdConvention.IsValidChannelId(entry.expressionId))
                {
                    yield return new GazeSourceDeclaration(entry.expressionId, entry.useDistinctLeftRight);
                }
            }
        }

        /// <summary>
        /// この binding が OnStart でレジストリに登録する入力源 canonical id を静的に列挙する。
        /// ルーティングエディタのソースポート描画に使われる（ランタイム登録キーと同じ文字列）。
        /// </summary>
        /// <remarks>
        /// trigger sink は常に <c>&lt;slug&gt;</c> primary id で登録される。Analog エントリが 1 件でもあれば
        /// <c>&lt;slug&gt;:analog</c>、Overlay エントリは重ね先レイヤーごとに
        /// <c>&lt;slug&gt;:overlay.&lt;重ね先レイヤー名&gt;</c> を公開する（Overlay は起動時に重ね先レイヤーへ自動で宣言される）。
        /// </remarks>
        public IEnumerable<string> GetDeclaredInputSourceIds()
        {
            var ids = new List<string>();
            string slug = Slug;
            if (string.IsNullOrEmpty(slug))
            {
                return ids;
            }

            // trigger sink は OnStart で常に <slug> primary id として登録される。
            ids.Add(slug);

            if (_expressionBindings == null || _expressionBindings.Count == 0)
            {
                return ids;
            }

            bool hasAnalog = false;
            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry == null)
                {
                    continue;
                }

                if (entry.bindingMode == BindingMode.Analog)
                {
                    hasAnalog = true;
                }
                else if (entry.bindingMode == BindingMode.Gaze
                    && GazeSourceIdConvention.IsValidChannelId(entry.expressionId))
                {
                    if (entry.useDistinctLeftRight)
                    {
                        ids.Add(slug + ":" + GazeSourceIdConvention.ComposeSub(entry.expressionId, GazeSide.Left));
                        ids.Add(slug + ":" + GazeSourceIdConvention.ComposeSub(entry.expressionId, GazeSide.Right));
                    }
                    else
                    {
                        ids.Add(slug + ":" + GazeSourceIdConvention.ComposeSub(entry.expressionId, GazeSide.Shared));
                    }
                }
            }

            if (hasAnalog)
            {
                ids.Add($"{slug}:{AnalogExpressionInputSource.ReservedId}");
            }

            List<string> overlayLayers = CollectOverlayTargetLayers();
            for (int i = 0; i < overlayLayers.Count; i++)
            {
                ids.Add($"{slug}:{ComposeOverlaySubId(overlayLayers[i])}");
            }

            return ids;
        }

        /// <inheritdoc />
        /// <remarks>
        /// Overlay 行のソース（<c>&lt;slug&gt;:overlay.&lt;重ね先レイヤー名&gt;</c>）を重ね先レイヤーへ補う。
        /// ランタイム経路（<paramref name="configured"/> = false）は <see cref="OnStart"/> で実際に登録したものだけを返す。
        /// </remarks>
        public IReadOnlyList<TargetLayerInput> GetTargetLayerInputs(bool configured)
        {
            if (!configured)
            {
                return _registeredOverlayInputs != null
                    ? _registeredOverlayInputs
                    : (IReadOnlyList<TargetLayerInput>)Array.Empty<TargetLayerInput>();
            }

            var inputs = new List<TargetLayerInput>();
            string slug = Slug;
            if (string.IsNullOrEmpty(slug))
            {
                return inputs;
            }

            List<string> overlayLayers = CollectOverlayTargetLayers();
            for (int i = 0; i < overlayLayers.Count; i++)
            {
                inputs.Add(new TargetLayerInput(overlayLayers[i], $"{slug}:{ComposeOverlaySubId(overlayLayers[i])}"));
            }

            return inputs;
        }

        /// <summary>Expression が選ばれた Overlay 行の重ね先レイヤー名を、重複を除いて行の順に返す。</summary>
        private List<string> CollectOverlayTargetLayers()
        {
            var layers = new List<string>();
            if (_expressionBindings == null)
            {
                return layers;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry != null
                    && entry.bindingMode == BindingMode.Overlay
                    && !string.IsNullOrWhiteSpace(entry.expressionId))
                {
                    string layer = ResolveOverlayTargetLayer(entry);
                    if (seen.Add(layer))
                    {
                        layers.Add(layer);
                    }
                }
            }

            return layers;
        }

        /// <summary>Overlay エントリの重ね先レイヤー名。空なら <see cref="DefaultOverlayTargetLayer"/>。</summary>
        internal static string ResolveOverlayTargetLayer(ExpressionBindingEntry entry)
        {
            return entry == null || string.IsNullOrWhiteSpace(entry.overlayTargetLayer)
                ? DefaultOverlayTargetLayer
                : entry.overlayTargetLayer;
        }

        /// <summary>重ね先レイヤー名からソースの sub id（<c>overlay.&lt;レイヤー名&gt;</c>）を作る。</summary>
        internal static string ComposeOverlaySubId(string targetLayer)
        {
            return OverlayIdPrefix + "." + targetLayer;
        }

        /// <inheritdoc />
        public override void OnStart(in AdapterBuildContext ctx)
        {
            if (_isStarted)
            {
                return;
            }

            if (_inputActionAsset == null)
            {
                Debug.LogWarning(
                    "[InputSystemAdapterBinding] InputActionAsset が未設定のため OnStart を skip します。");
                return;
            }

            if (!AdapterSlug.TryParse(Slug, out var slug))
            {
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] Slug '{Slug ?? "<null>"}' が AdapterSlug 規約に合致しません。OnStart を skip します。");
                return;
            }

            _runtimeActionAsset = UnityEngine.Object.Instantiate(_inputActionAsset);
            _runtimeActionMap = _runtimeActionAsset.FindActionMap(_actionMapName);
            if (_runtimeActionMap == null)
            {
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] ActionMap '{_actionMapName}' が InputActionAsset に存在しません。OnStart を skip します。");
                UnityEngine.Object.Destroy(_runtimeActionAsset);
                _runtimeActionAsset = null;
                return;
            }
            _runtimeActionMap.Enable();

            int blendShapeCount = ctx.BlendShapeNames?.Count ?? 0;
            IReadOnlyList<string> blendShapeNames = ctx.BlendShapeNames ?? Array.Empty<string>();

            // レイヤーへ接続されると、出力は Expression.Layer のレイヤーごとの子スタックが、そのレイヤーの
            // ExclusionMode で合成する（HID-418）。ここで渡す LastWins はこの入力源自身のスタック（HUD 向け）にだけ効く。
            _triggerSink = new ExpressionTriggerInputSource(
                id: InputSourceId.Parse(ExpressionTriggerInputSource.InputReservedId),
                blendShapeCount: blendShapeCount,
                maxStackDepth: ExpressionTriggerInputSourceBase.DefaultMaxStackDepth,
                exclusionMode: ExclusionMode.LastWins,
                blendShapeNames: blendShapeNames,
                profile: ctx.Profile);
            ctx.InputSourceRegistry.Register(slug, _triggerSink);

            _adapter = ctx.HostGameObject.AddComponent<ExpressionInputSourceAdapter>();
            _adapter.Initialize(_triggerSink, _triggerSink);

            BindNormalEntries();

            _analogSources = new List<InputActionAnalogSource>();
            BuildAnalogSources(ctx, slug);

            BuildAnalogExpressionSink(ctx, slug, blendShapeCount, blendShapeNames);

            BuildOverlaySinks(ctx, slug, blendShapeCount, blendShapeNames);

            // 目ボーン適用は core に集約し、ここでは規約 ID の入力源登録だけを行う。
            WarnForGazeBindingsWithoutChannel();

            _isStarted = true;
        }

        /// <inheritdoc />
        public override void OnLateTick(float deltaTime)
        {
            if (!_isStarted)
            {
                return;
            }

            if (_analogSources != null)
            {
                for (int i = 0; i < _analogSources.Count; i++)
                {
                    _analogSources[i].Tick(deltaTime);
                }
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            if (!_isStarted)
            {
                return;
            }
            _isStarted = false;

            if (_adapter != null)
            {
                _adapter.UnbindAll();
                if (_adapter != null)
                {
                    UnityEngine.Object.Destroy(_adapter);
                }
                _adapter = null;
            }

            if (_analogSources != null)
            {
                for (int i = 0; i < _analogSources.Count; i++)
                {
                    _analogSources[i].Dispose();
                }
                _analogSources = null;
            }

            _analogExpressionSink = null;
            _triggerSink = null;
            _overlaySinks = null;
            _registeredOverlayInputs = null;

            if (_runtimeActionMap != null)
            {
                _runtimeActionMap.Disable();
                _runtimeActionMap = null;
            }

            if (_runtimeActionAsset != null)
            {
                UnityEngine.Object.Destroy(_runtimeActionAsset);
                _runtimeActionAsset = null;
            }
        }

        // bindingMode == Normal のみを ExpressionInputSourceAdapter に結線する。
        private void BindNormalEntries()
        {
            if (_expressionBindings == null || _expressionBindings.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry == null
                    || entry.bindingMode != BindingMode.Normal
                    || string.IsNullOrWhiteSpace(entry.actionName)
                    || string.IsNullOrWhiteSpace(entry.expressionId))
                {
                    continue;
                }

                var action = _runtimeActionMap.FindAction(entry.actionName);
                if (action == null)
                {
                    Debug.LogWarning(
                        $"[InputSystemAdapterBinding] Action '{entry.actionName}' が ActionMap '{_runtimeActionMap.name}' に見つかりません。binding を skip します。");
                    continue;
                }

                _adapter.BindExpression(action, entry.expressionId, entry.triggerMode);
            }
        }

        // bindingMode == Gaze / Analog / Overlay のエントリ参照する actionName を 1 度だけ analog source として登録する。
        private void BuildAnalogSources(in AdapterBuildContext ctx, AdapterSlug slug)
        {
            if (_expressionBindings == null) return;

            var registered = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry == null) continue;

                if (entry.bindingMode == BindingMode.Gaze)
                {
                    if (!GazeSourceIdConvention.IsValidChannelId(entry.expressionId))
                    {
                        continue;
                    }
                    if (entry.useDistinctLeftRight)
                    {
                        InputActionAnalogSource leftSource =
                            TryRegisterAnalogSource(ctx, slug, entry.actionNameLeft, registered, registerPublicSource: false);
                        InputActionAnalogSource rightSource =
                            TryRegisterAnalogSource(ctx, slug, entry.actionNameRight, registered, registerPublicSource: false);
                        RegisterGazeSource(ctx.InputSourceRegistry, slug, entry.expressionId, GazeSide.Left, leftSource);
                        RegisterGazeSource(ctx.InputSourceRegistry, slug, entry.expressionId, GazeSide.Right, rightSource);
                    }
                    else
                    {
                        InputActionAnalogSource sharedSource =
                            TryRegisterAnalogSource(ctx, slug, entry.actionName, registered, registerPublicSource: false);
                        RegisterGazeSource(ctx.InputSourceRegistry, slug, entry.expressionId, GazeSide.Shared, sharedSource);
                    }
                    continue;
                }

                if (entry.bindingMode == BindingMode.Analog
                    || entry.bindingMode == BindingMode.Overlay)
                {
                    TryRegisterAnalogSource(ctx, slug, entry.actionName, registered, registerPublicSource: true);
                }
            }
        }

        private static void RegisterGazeSource(
            IInputSourceRegistry registry,
            AdapterSlug slug,
            string channelId,
            GazeSide side,
            InputActionAnalogSource source)
        {
            if (registry == null || source == null || !GazeSourceIdConvention.IsValidChannelId(channelId)) return;
            string sub = GazeSourceIdConvention.ComposeSub(channelId, side);
            if (!registry.TryResolve(slug.Value + ":" + sub, out _))
            {
                registry.Register(slug, sub, new AnalogInputSourceWrapper(source));
            }
        }

        private InputActionAnalogSource TryRegisterAnalogSource(
            in AdapterBuildContext ctx,
            AdapterSlug slug,
            string actionName,
            HashSet<string> registered,
            bool registerPublicSource)
        {
            if (string.IsNullOrWhiteSpace(actionName)) return null;
            if (registered.Contains(actionName)) return FindAnalogSourceById(actionName);

            var action = _runtimeActionMap.FindAction(actionName);
            if (action == null)
            {
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] Analog 経路の Action '{actionName}' が ActionMap '{_runtimeActionMap.name}' に見つかりません。skip します。");
                return null;
            }

            AnalogInputShape shape = DetermineShape(action);

            if (!InputSourceId.TryParse(actionName, out var srcId))
            {
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] Action 名 '{actionName}' が InputSourceId 規約に合致しません。analog source の登録を skip します。");
                return null;
            }

            var src = new InputActionAnalogSource(srcId, action, shape);
            _analogSources.Add(src);
            if (registerPublicSource)
            {
                ctx.InputSourceRegistry.Register(slug, actionName, new AnalogInputSourceWrapper(src));
            }
            registered.Add(actionName);
            return src;
        }

        private InputActionAnalogSource FindAnalogSourceById(string id)
        {
            if (_analogSources == null || string.IsNullOrEmpty(id))
            {
                return null;
            }

            for (int i = 0; i < _analogSources.Count; i++)
            {
                InputActionAnalogSource source = _analogSources[i];
                if (source != null && string.Equals(source.Id, id, StringComparison.Ordinal))
                {
                    return source;
                }
            }

            return null;
        }

        private static void TryRegisterAnalogSourceAlias(
            IInputSourceRegistry registry,
            AdapterSlug slug,
            string sub,
            InputActionAnalogSource source)
        {
            if (registry == null || source == null || string.IsNullOrWhiteSpace(sub))
            {
                return;
            }

            string compositeId = slug.Value + ":" + sub;
            if (registry.TryResolve(compositeId, out _))
            {
                return;
            }

            registry.Register(slug, sub, new AnalogInputSourceWrapper(source));
        }

        /// <inheritdoc />
        /// <remarks>
        /// <see cref="OnStart"/> と同じ規則で絞る: InputActionAsset・Slug・ActionMap が揃っていなければ空
        /// （<see cref="OnStart"/> が skip し消費者を構築しない）。ActionMap に無い action や InputSourceId として不正な
        /// action 名の行は、<see cref="OnStart"/> が analog source を作らず消費者がその binding を捨てるため除く。
        /// InputActionAsset は複製・Enable しない。
        /// </remarks>
        public IReadOnlyList<AnalogExpressionBinding> GetAnalogExpressionBindings()
        {
            if (_inputActionAsset == null
                || string.IsNullOrEmpty(_actionMapName)
                || !AdapterSlug.TryParse(Slug, out _))
            {
                return Array.Empty<AnalogExpressionBinding>();
            }

            InputActionMap map = _inputActionAsset.FindActionMap(_actionMapName);
            if (map == null)
            {
                return Array.Empty<AnalogExpressionBinding>();
            }

            List<AnalogExpressionBinding> bindings = CollectAnalogExpressionBindings();
            bindings.RemoveAll(b => map.FindAction(b.SourceId) == null || !InputSourceId.TryParse(b.SourceId, out _));
            return bindings;
        }

        // Analog エントリのみ Domain 値型に変換する。scale は常に 1.0 として扱い、応答カーブはエントリの値を渡す
        // （null・キー無しの既存データは入力をそのまま使う）。
        private List<AnalogExpressionBinding> CollectAnalogExpressionBindings()
        {
            var bindings = new List<AnalogExpressionBinding>();
            if (_expressionBindings == null)
            {
                return bindings;
            }

            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry == null
                    || entry.bindingMode != BindingMode.Analog
                    || string.IsNullOrWhiteSpace(entry.actionName)
                    || string.IsNullOrWhiteSpace(entry.expressionId))
                {
                    continue;
                }

                bindings.Add(new AnalogExpressionBinding(
                    sourceId: entry.actionName,
                    sourceAxis: 0,
                    expressionId: entry.expressionId,
                    scale: 1f,
                    responseCurve: entry.responseCurve));
            }

            return bindings;
        }

        // bindingMode == Analog のエントリで AnalogExpressionInputSource を構築する。
        private void BuildAnalogExpressionSink(
            in AdapterBuildContext ctx,
            AdapterSlug slug,
            int blendShapeCount,
            IReadOnlyList<string> blendShapeNames)
        {
            List<AnalogExpressionBinding> bindings = CollectAnalogExpressionBindings();
            if (bindings.Count == 0)
            {
                return;
            }

            var sources = new Dictionary<string, IAnalogInputSource>(StringComparer.Ordinal);
            for (int i = 0; i < _analogSources.Count; i++)
            {
                var s = _analogSources[i];
                if (s == null) continue;
                sources[s.Id] = s;
            }

            // 予約 id を slug の sub に組み合わせて registry に登録する。
            // (例: slug='input', sub='analog' → 'input:analog')
            // 対応する SO の _layers[].inputSources[].id は同じキー文字列で宣言されている必要がある。
            if (!InputSourceId.TryParse(AnalogExpressionInputSource.ReservedId, out var sinkId))
            {
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] AnalogExpressionInputSource の予約 id 解決に失敗しました。analog expression の登録を skip します。");
                return;
            }

            _analogExpressionSink = new AnalogExpressionInputSource(
                id: sinkId,
                blendShapeCount: blendShapeCount,
                blendShapeNames: blendShapeNames,
                profile: ctx.Profile,
                sources: sources,
                bindings: bindings);

            ctx.InputSourceRegistry.Register(
                slug,
                AnalogExpressionInputSource.ReservedId,
                _analogExpressionSink);
            _analogExpressionSink.AttachRegistry(ctx.InputSourceRegistry, slug);
        }

        // bindingMode == Overlay のエントリで、重ね先レイヤーごとに AnalogExpressionInputSource を 1 個作る (HID-531)。
        // 下のレイヤーの値から選んだ Expression へ、Action の値（応答カーブ適用後）の割合で寄せる（HID-544。
        // BlendShape ごとの補間率で合成する。Expression の値 0 のキーも下の値から少しずつ 0 へ寄る）。レイヤー weight には触れない。
        // アクティブな表情が Expression.OverlayOverrides でこの Expression を差し替えていれば、差し替え先の形で重ねる（HID-544）。
        // ソースは <slug>:overlay.<重ね先レイヤー名> で登録し、FacialController が起動時に重ね先レイヤーへ自動で宣言する
        // (IAdapterBindingTargetLayerInputs。HID-536)。Profile の inputSources に書かなくてよい。
        // 同じレイヤーに複数のエントリを重ねられる（値は足し合わされる）。
        private void BuildOverlaySinks(
            in AdapterBuildContext ctx,
            AdapterSlug slug,
            int blendShapeCount,
            IReadOnlyList<string> blendShapeNames)
        {
            _overlaySinks = new List<AnalogExpressionInputSource>();
            _registeredOverlayInputs = new List<TargetLayerInput>();
            if (_expressionBindings == null || _expressionBindings.Count == 0)
            {
                return;
            }

            var bindingsByLayer = new Dictionary<string, List<AnalogExpressionBinding>>(StringComparer.Ordinal);
            var layerOrder = new List<string>();
            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                var entry = _expressionBindings[i];
                if (entry == null || entry.bindingMode != BindingMode.Overlay)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.expressionId))
                {
                    // 旧仕様（slot だけを指定した Overlay）は移行しない。Expression を選び直してもらう。
                    Debug.LogWarning(
                        $"[InputSystemAdapterBinding] Overlay binding (Action '{entry.actionName}') に Expression が設定されていません。" +
                        "Overlay モードは選んだ Expression を重ねる仕様になりました（slot は使いません）。Expression を選んでください。skip します。");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.actionName) || FindAnalogSourceById(entry.actionName) == null)
                {
                    Debug.LogWarning(
                        $"[InputSystemAdapterBinding] Overlay binding (Expression '{entry.expressionId}') の Action '{entry.actionName}' が analog source として登録されていません。skip します。");
                    continue;
                }

                string layer = ResolveOverlayTargetLayer(entry);
                if (!bindingsByLayer.TryGetValue(layer, out var list))
                {
                    list = new List<AnalogExpressionBinding>();
                    bindingsByLayer.Add(layer, list);
                    layerOrder.Add(layer);
                }

                list.Add(new AnalogExpressionBinding(
                    sourceId: entry.actionName,
                    sourceAxis: 0,
                    expressionId: entry.expressionId,
                    scale: 1f,
                    responseCurve: entry.responseCurve));
            }

            if (layerOrder.Count == 0)
            {
                return;
            }

            var sources = new Dictionary<string, IAnalogInputSource>(StringComparer.Ordinal);
            for (int i = 0; i < _analogSources.Count; i++)
            {
                var s = _analogSources[i];
                if (s == null) continue;
                sources[s.Id] = s;
            }

            for (int i = 0; i < layerOrder.Count; i++)
            {
                string layer = layerOrder[i];
                string subId = ComposeOverlaySubId(layer);
                if (!InputSourceId.TryParse(subId, out var sinkId))
                {
                    Debug.LogWarning(
                        $"[InputSystemAdapterBinding] Overlay の重ね先レイヤー名 '{layer}' からソース id を作れません。skip します。");
                    continue;
                }

                var sink = new AnalogExpressionInputSource(
                    id: sinkId,
                    blendShapeCount: blendShapeCount,
                    blendShapeNames: blendShapeNames,
                    profile: ctx.Profile,
                    sources: sources,
                    bindings: bindingsByLayer[layer],
                    blendFromLower: true,
                    activeExpressionProvider: ctx.ActiveExpressionProvider);

                ctx.InputSourceRegistry.Register(slug, subId, sink);
                sink.AttachRegistry(ctx.InputSourceRegistry, slug);
                _overlaySinks.Add(sink);
                _registeredOverlayInputs.Add(new TargetLayerInput(layer, slug.Value + ":" + subId));
            }
        }

        private void WarnForGazeBindingsWithoutChannel()
        {
            if (_expressionBindings == null || _expressionBindings.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _expressionBindings.Count; i++)
            {
                ExpressionBindingEntry entry = _expressionBindings[i];
                if (entry == null || entry.bindingMode != BindingMode.Gaze)
                {
                    continue;
                }

                if (_injectedGazeChannelIds == null || ContainsChannelId(entry.expressionId))
                {
                    continue;
                }

                if (_warnedMissingGazeChannelIds == null)
                {
                    _warnedMissingGazeChannelIds = new HashSet<string>(StringComparer.Ordinal);
                }
                if (!_warnedMissingGazeChannelIds.Add(entry.expressionId ?? string.Empty)) continue;
                Debug.LogWarning(
                    $"[InputSystemAdapterBinding] Gaze binding channel id '{FormatExpressionId(entry.expressionId)}' が注入チャネルに存在しません。skip します。");
            }
        }

        private bool ContainsChannelId(string channelId)
        {
            if (string.IsNullOrWhiteSpace(channelId))
            {
                return false;
            }

            for (int i = 0; i < _injectedGazeChannelIds.Count; i++)
            {
                if (string.Equals(_injectedGazeChannelIds[i], channelId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static string FormatExpressionId(string expressionId)
        {
            return string.IsNullOrWhiteSpace(expressionId) ? "<empty>" : expressionId;
        }

        private static AnalogInputShape DetermineShape(InputAction action)
        {
            if (!string.IsNullOrEmpty(action.expectedControlType)
                && string.Equals(action.expectedControlType, "Vector2", StringComparison.OrdinalIgnoreCase))
            {
                return AnalogInputShape.Vector2;
            }

            var controls = action.controls;
            if (controls.Count > 0 && controls[0] is InputControl<UnityEngine.Vector2>)
            {
                return AnalogInputShape.Vector2;
            }

            return AnalogInputShape.Scalar;
        }

        /// <summary>
        /// <see cref="InputActionAnalogSource"/>（<see cref="IAnalogInputSource"/>）を
        /// <see cref="IInputSource"/> contract で <see cref="IInputSourceRegistry"/> に登録するための
        /// 薄いラッパー。Aggregator 経由の BlendShape 出力には寄与せず（<see cref="TryWriteValues"/> は false）、
        /// 解決対象の analog source を <see cref="IAnalogInputSource"/> 利用者（GazeBonePoseProvider 等）に
        /// 引き渡すための識別チャネルとしてのみ機能する。
        /// </summary>
        private sealed class AnalogInputSourceWrapper : IInputSource, IAnalogInputSource
        {
            private readonly InputActionAnalogSource _inner;

            public AnalogInputSourceWrapper(InputActionAnalogSource inner)
            {
                _inner = inner ?? throw new ArgumentNullException(nameof(inner));
                ContributeMask = new BitArray(0);
            }

            public string Id => _inner.Id;

            public bool IsValid => _inner.IsValid;

            public int AxisCount => _inner.AxisCount;

            public InputSourceType Type => InputSourceType.ValueProvider;

            public int BlendShapeCount => 0;

            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime)
            {
                _inner.Tick(deltaTime);
            }

            public bool TryWriteValues(Span<float> output) => false;

            public bool TryReadScalar(out float value)
            {
                return _inner.TryReadScalar(out value);
            }

            public bool TryReadVector2(out float x, out float y)
            {
                return _inner.TryReadVector2(out x, out y);
            }

            public bool TryReadAxes(Span<float> output)
            {
                return _inner.TryReadAxes(output);
            }
        }
    }
}
