using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Hidano.FacialControl.Adapters;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Editor.AutoExport;
using Hidano.FacialControl.Editor.Common;
using Hidano.FacialControl.Editor.Inspector.AdapterBindings;
using Hidano.FacialControl.Editor.Sampling;
using Hidano.FacialControl.Editor.Thumbnails;
using Hidano.FacialControl.Editor.Variant;
using Hidano.FacialControl.Editor.Windows.Routing;
using Hidano.FacialControl.Editor.Windows.Routing.Logic;

namespace Hidano.FacialControl.Editor.Inspector
{
    /// <summary>
    /// <see cref="FacialCharacterProfileSO"/> 系アセットの汎用 UI Toolkit カスタム Inspector。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 入力方式 (InputSystem / OSC / ARKit 等) には依存しない汎用 UI を提供する。
    /// Layers / Expressions / Reference Model / Debug 表示と自動保存（profile.json）を担当する。
    /// </para>
    /// <para>
    /// 派生クラスは <c>OnResolveDerivedSerializedProperties</c> / <c>OnBuildPreLayersSections</c> /
    /// <c>FlushAutoExport</c> をオーバーライドして入力源固有 UI や保存処理を追加する。
    /// </para>
    /// </remarks>
    [CustomEditor(typeof(FacialCharacterProfileSO), editorForChildClasses: true)]
    public partial class FacialCharacterProfileSOInspector : UnityEditor.Editor
    {
        // ====================================================================
        // VisualElement の name 定数（汎用部分）
        // ====================================================================

        public const string LayersFoldoutName = "facial-character-layers-foldout";
        public const string BaseExpressionFoldoutName = "facial-character-base-expression-foldout";
        public const string BaseExpressionClipFieldName = "facial-character-base-expression-clip-field";
        public const string BaseExpressionUnsetHelpName = "facial-character-base-expression-unset-help";
        public const string GazeConfigsFoldoutName = "facial-character-gaze-configs-foldout";
        public const string DebugFoldoutName = "facial-character-debug-foldout";
        /// <summary>
        /// Adapter Bindings セクションのルート要素名。折りたたみは廃止したため
        /// <see cref="Foldout"/> ではなく素の <see cref="VisualElement"/> に付く（名前は互換のため据え置き）。
        /// </summary>
        public const string AdapterBindingsFoldoutName = "facial-character-adapter-bindings-foldout";

        public const string TabViewName = "facial-character-tabview";
        public const string TabExpressionLibraryName = "facial-character-tab-expression-library";
        public const string TabLayersName = "facial-character-tab-layers";
        public const string TabBaseExpressionName = "facial-character-tab-base-expression";
        public const string TabGazeName = "facial-character-tab-gaze";
        public const string TabAdapterBindingsName = "facial-character-tab-adapter-bindings";
        public const string TabDebugName = "facial-character-tab-debug";
        public const string TabExpressionsName = TabExpressionLibraryName;

        public const string ExpressionLibraryFoldoutName = "facial-character-expression-library-foldout";
        public const string ExpressionLibraryAddButtonName = "facial-character-expression-library-add-button";
        public const string ExpressionThumbnailRegenerateButtonName = "facial-character-expression-thumbnail-regenerate-button";
        public const string RoutingEditorOpenButtonName = "facial-character-routing-editor-open-button";
        public const string ExpressionPhonemeOverridesFoldoutName = "expression-row-phoneme-overrides-foldout";
        public const string ExpressionPhonemeOverrideRowName = "expression-row-phoneme-override-row";
        public const string ExpressionPhonemeOverridePhonemeFieldName = "expression-row-phoneme-override-phoneme";
        public const string ExpressionPhonemeOverrideExpressionDropdownName = "expression-row-phoneme-override-expression";
        public const string ExpressionPhonemeOverrideRemoveButtonName = "expression-row-phoneme-override-remove";
        public const string ExpressionPhonemeOverrideAddButtonName = "expression-row-phoneme-override-add";
        public const string ExpressionOverlayOverridesFoldoutName = "expression-row-overlay-overrides-foldout";
        public const string ExpressionOverlayOverrideRowName = "expression-row-overlay-override-row";
        public const string ExpressionOverlayOverrideOverlayDropdownName = "expression-row-overlay-override-overlay";
        public const string ExpressionOverlayOverrideExpressionDropdownName = "expression-row-overlay-override-expression";
        public const string ExpressionOverlayOverrideRemoveButtonName = "expression-row-overlay-override-remove";
        public const string ExpressionOverlayOverrideAddButtonName = "expression-row-overlay-override-add";

        /// <summary>「目線」タブの表示文字列（参照モデル変更時にアスタリスクを付与する基準値）。</summary>
        public const string GazeTabBaseLabel = "目線";

        /// <summary>「目線」タブに付与する「未確認」マーカー（参照モデルが変わった直後に表示）。</summary>
        public const string GazeTabAttentionMarker = " *";

        public const string ReferenceModelDirectFieldName = "facial-character-reference-model-field";

        public const string SaveStatusBarName = "facial-character-save-status-bar";
        public const string SaveStatusLabelName = "facial-character-save-status";
        public const string ExpressionsValidationHelpName = "facial-character-expressions-validation";
        public const string DebugExpressionIdMappingTitleName = "debug-expression-id-mapping-title";
        public const string DebugExpressionIdMappingName = "debug-expression-id-mapping";
        public const string DebugExpressionIdMappingRowName = "debug-expression-id-mapping-row";
        public const string DebugExpressionIdMappingNameCellName = "debug-expression-id-mapping-name";
        public const string DebugExpressionIdMappingExpressionIdCellName = "debug-expression-id-mapping-expression-id";
        public const string DebugExpressionIdMappingKindCellName = "debug-expression-id-mapping-kind";
        public const string DebugExpressionIdMappingLayerCellName = "debug-expression-id-mapping-layer";

        public const string ReferenceModelFoldoutName = "facial-character-reference-model-foldout";

        public const string ExpressionRowNameFieldName = "expression-row-name-field";
        public const string ExpressionRowLayerDropdownName = "expression-row-layer-dropdown";
        public const string ExpressionRowClipFieldName = "expression-row-clip-field";
        public const string ExpressionRowRendererSummaryName = "expression-row-renderer-summary";
        public const string ExpressionRowValidationHelpName = "expression-row-validation-help";
        public const string ExpressionRowTransitionDurationFieldName = "expression-row-transition-duration-field";
        public const string ExpressionRowSuppressedFieldName = "expression-row-suppressed-field";

        /// <summary>レイヤーのソース欄の name 接頭辞（末尾にレイヤー index）。</summary>
        public const string LayerSourcesFieldNamePrefix = "layer-sources-";

        /// <summary>レイヤーのソース欄の警告の name 接頭辞（末尾にレイヤー index）。</summary>
        public const string LayerSourcesWarningNamePrefix = "layer-sources-warning-";
        public const string ExpressionRowFoldoutName = "expression-row-foldout";
        public const string ExpressionRowDetailsFoldoutName = "expression-row-details-foldout";
        public const string ExpressionRowRemoveButtonName = "expression-row-remove-button";
        public const string GazeLegacyHelpName = "facial-character-gaze-legacy-help";
        public const string GazeLegacyClearButtonName = "facial-character-gaze-legacy-clear-button";
        public const string GazeChannelSettingsName = "facial-character-gaze-channel-settings";
        public const string GazeChannelLeftJointNameFieldName = "facial-character-gaze-channel-left-joint";
        public const string GazeChannelRightJointNameFieldName = "facial-character-gaze-channel-right-joint";
        public const string GazeChannelBoneResolutionHelpName = "facial-character-gaze-channel-bone-resolution";
        public const string GazeConfigLookUpAngleFieldName = "gaze-config-look-up-angle";
        public const string GazeConfigLookDownAngleFieldName = "gaze-config-look-down-angle";
        public const string GazeConfigOuterYawAngleFieldName = "gaze-config-outer-yaw-angle";
        public const string GazeConfigInnerYawAngleFieldName = "gaze-config-inner-yaw-angle";
        public const string GazeExpressionBiasFoldoutName = "gaze-expression-bias-foldout";

        // ====================================================================
        // 共通スタイル定数
        // ====================================================================

        protected const int HelpBoxFontSize = 12;

        protected const int SectionFoldoutFontSize = 13;

        private const string ExpressionRowNameHeaderClass = "facial-control-expression-row-name-header";
        private const string ExpressionRowNameHeaderLabelClass = "facial-control-expression-row-name-header__label";
        private const string ExpressionRowClass = "facial-control-expression-row";
        private const string ExpressionRowRemoveButtonClass = "facial-control-expression-row-name-header__remove";
        private const string ExpressionRowNameHeaderEmptyText = "(名前未設定)";

        /// <summary>
        /// Expression 行のパラメータ列の最小幅（px）。field のラベル幅を除いても入力欄が使える幅を確保し、
        /// サムネイルの右に収まらないときはパラメータ列をサムネイルの下へ折り返す。
        /// </summary>
        private const float ExpressionRowParametersMinWidth = 160f;

        // ====================================================================
        // SerializedProperty（汎用部分）
        // ====================================================================

        protected SerializedProperty _layersProperty;
        protected SerializedProperty _expressionsProperty;
        protected SerializedProperty _baseExpressionProperty;
        protected SerializedProperty _schemaVersionProperty;
        protected SerializedProperty _adapterBindingsProperty;
        protected SerializedProperty _gazeChannelsProperty;

#if UNITY_EDITOR
        protected SerializedProperty _referenceModelProperty;
#endif

        // ====================================================================
        // VisualElement キャッシュ
        // ====================================================================

        private Label _debugSchemaVersionLabel;
        private Label _debugLayerCountLabel;
        private Label _debugExpressionCountLabel;
        private Label _debugJsonPathLabel;
        private VisualElement _debugExpressionIdMappingContainer;
        private HelpBox _expressionsValidationHelp;
        private Label _saveStatusLabel;
        private VisualElement _layersContainer;
        private VisualElement _expressionLibraryContainer;
        private Tab _gazeTab;
        // CreateInspectorGUI が返す外側の要素。中身（_rootElement）は作り直すことがある。
        private VisualElement _outerRoot;
        // Inspector の中身のルート要素。
        private VisualElement _rootElement;
        private readonly List<ExpressionLayerDropdownField> _expressionLayerDropdowns = new List<ExpressionLayerDropdownField>();

        // ====================================================================
        // 候補リスト
        // ====================================================================

        protected readonly List<string> _layerNameChoices = new List<string>();

        protected IExpressionAnimationClipSampler _sampler;
        private bool _autoSavePending;
        private bool _gazeSettingsShowsMissingChannel;

        // Expression 行のサムネイル生成。最初の CreateInspectorGUI で生成し、OnDisable で破棄する
        // （プレビュー用の一時オブジェクトとテクスチャを Inspector より長く残さない）。
        private ExpressionThumbnailService _thumbnailService;

        // SessionState 永続化対象の Foldout（開閉状態を OnDisable で一括保存する）。
        private readonly List<(Foldout foldout, string key)> _persistedFoldouts =
            new List<(Foldout foldout, string key)>();
#if UNITY_EDITOR
        private GameObject _lastReferenceModel;
#endif

        // ====================================================================
        // Editor lifecycle
        // ====================================================================

        protected virtual void OnEnable()
        {
            // Play 突入直前に予約済みの自動保存を確定するため playModeStateChanged を購読する。
            // 二重登録を避けてから登録する。
            EditorApplication.playModeStateChanged -= OnPlayModeStateChangedFlushAutoSave;
            EditorApplication.playModeStateChanged += OnPlayModeStateChangedFlushAutoSave;
            FacialCharacterProfileVariantSync.Synced -= OnVariantSynced;
            FacialCharacterProfileVariantSync.Synced += OnVariantSynced;
            Undo.undoRedoPerformed -= OnVariantUndoRedo;
            Undo.undoRedoPerformed += OnVariantUndoRedo;
        }

        protected virtual void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChangedFlushAutoSave;
            FacialCharacterProfileVariantSync.Synced -= OnVariantSynced;
            Undo.undoRedoPerformed -= OnVariantUndoRedo;

            DisposeThumbnailService();

            // 破棄前に Foldout の開閉状態を保存し、再構築時に直前の表示状態を再現できるようにする。
            SaveFoldoutViewStates();

            // 予約済みの自動保存も破棄前に同期確定する。破棄後に delayCall で FlushAutoSave が
            // 発火しても target が null となり何も保存されず、suppress/override 編集がメモリ上の
            // SO にだけ残って .asset / profile.json が古いまま放置される
            // （編集直後に別オブジェクトを選択すると保存が失われる不具合の根因）。
            if (_autoSavePending)
            {
                EditorApplication.delayCall -= FlushAutoSave;
                FlushAutoSave();
            }
        }

        /// <summary>
        /// Edit モード終了（= Play 突入直前）に、予約済みの自動保存を即フラッシュする。
        /// delayCall はドメインリロードで実行されないため、ここでフラッシュしないと直前の編集が
        /// .asset / profile.json に保存されない。
        /// </summary>
        private void OnPlayModeStateChangedFlushAutoSave(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode) return;

            if (_autoSavePending)
            {
                FlushAutoSave();
            }
        }

        public override VisualElement CreateInspectorGUI()
        {
            ResolveSerializedProperties();
            OnResolveDerivedSerializedProperties();
            _gazeChannelsProperty = serializedObject.FindProperty("_gazeChannels");
            _sampler = new AnimationClipExpressionSampler();
            // 同じ Editor で UI を作り直す場合はサービスを使い回し、メモリ上のサムネイルを即表示に使う
            // （前回の行の割り当ては Expression 一覧の構築時に ClearBindings で外れる）。
            EnsureThumbnailService();

            _outerRoot = new VisualElement();
            var styleSheet = FacialControlStyles.Load();
            if (styleSheet != null)
            {
                _outerRoot.styleSheets.Add(styleSheet);
            }

            BuildInspectorContent();
            return _outerRoot;
        }

        /// <summary>
        /// Inspector の中身を作り直す。Profile Variant (HID-540) の上書きを切り替えて合成し直したときなど、
        /// 実体の値が SerializedProperty の Bind を経ずに変わったときに使う。
        /// </summary>
        internal void RebuildInspectorContent()
        {
            if (_outerRoot == null || target == null) return;

            SaveFoldoutViewStates();
            _rootElement?.RemoveFromHierarchy();
            serializedObject.Update();
            BuildInspectorContent();
            // CreateInspectorGUI の戻り値は Inspector が Bind するが、作り直した中身は自分で Bind する。
            _rootElement.Bind(serializedObject);
        }

        private void BuildInspectorContent()
        {
            var root = new VisualElement();
            _rootElement = root;
            _outerRoot.Add(root);

            // BuildLayersSection は内部で MaskField の choices を _layerNameChoices から構築する。
            // そのため先に RefreshLayerNameChoices() を呼んで候補を確定させてから section を構築する。
            RefreshLayerNameChoices();
            _persistedFoldouts.Clear();

            BuildSaveStatusBar(root);

            // Profile Variant (HID-540) の base と上書きの状態。
            BuildVariantHeader(root);

            // 参照モデルはタブの上に常時表示する（モデルタブを廃止してアクセス頻度を上げる）。
            BuildReferenceModelDirect(root);

            // 6 タブ構成: 表情ライブラリ / レイヤー / ベース表情 / 目線 / Adapter Bindings / Debug
            // レイヤー定義とベース表情を独立タブへ分離し、以降の overlay UI 拡張点を確保する。
            var tabView = new TabView { name = TabViewName };
            tabView.style.flexGrow = 1f;

            var expressionLibraryTab = new Tab("表情ライブラリ") { name = TabExpressionLibraryName };
            BuildExpressionLibrarySection(expressionLibraryTab.contentContainer);
            tabView.Add(expressionLibraryTab);

            var layersTab = new Tab("レイヤー") { name = TabLayersName };
            BuildLayersSection(layersTab.contentContainer);
            tabView.Add(layersTab);

            var baseExpressionTab = new Tab("ベース表情") { name = TabBaseExpressionName };
            BuildBaseExpressionSection(baseExpressionTab.contentContainer);
            tabView.Add(baseExpressionTab);

            _gazeTab = new Tab(GazeTabBaseLabel) { name = TabGazeName };
            BuildGazeConfigsSection(_gazeTab.contentContainer);
            // 目線タブのヘッダーをクリックした瞬間にアスタリスクを消す（参照モデル変更後の確認注意）。
            // Tab 直下のクリックでは header subelement に届かないことがあるため、capture 段階で受ける。
            _gazeTab.RegisterCallback<PointerDownEvent>(_ => ClearGazeTabAttention(), TrickleDown.TrickleDown);
            tabView.Add(_gazeTab);

            var adapterTab = new Tab("Adapter Bindings") { name = TabAdapterBindingsName };
            OnBuildPreLayersSections(adapterTab.contentContainer);
            BuildAdapterBindingsSection(adapterTab.contentContainer);
            tabView.Add(adapterTab);

            var debugTab = new Tab("Debug") { name = TabDebugName };
            BuildDebugSection(debugTab.contentContainer);
            tabView.Add(debugTab);

            root.Add(tabView);

            // domain reload / asset 再読み込みで Inspector が再構築されても、直前に選択していた
            // タブを復元する（既定は先頭の「表情ライブラリ」に戻ってしまう）。
            PersistSelectedTab(tabView, new List<Tab>
            {
                expressionLibraryTab,
                layersTab,
                baseExpressionTab,
                _gazeTab,
                adapterTab,
                debugTab,
            });

            UpdateValidation();
            UpdateDebugLabels();
            RebuildExpressionIdMapping();

            // 自動保存: SerializedObject の変更を監視
            root.TrackSerializedObjectValue(serializedObject, _ => OnSerializedObjectChanged());
            if (_layersProperty != null)
            {
                root.TrackPropertyValue(_layersProperty, _ => OnLayersPropertyChanged());
            }

#if UNITY_EDITOR
            TrackReferenceModelChanges(root);
#endif

            ApplyVariantLocks(root);
        }

        private void ResolveSerializedProperties()
        {
            _layersProperty = serializedObject.FindProperty("_layers");
            _expressionsProperty = serializedObject.FindProperty("_expressions");
            _baseExpressionProperty = serializedObject.FindProperty("_baseExpression");
            _schemaVersionProperty = serializedObject.FindProperty("_schemaVersion");
            _adapterBindingsProperty = serializedObject.FindProperty("_adapterBindings");

#if UNITY_EDITOR
            _referenceModelProperty = serializedObject.FindProperty("_referenceModel");
#endif
        }

        // ====================================================================
        // 派生クラス向け hook
        // ====================================================================

        /// <summary>派生クラスで追加のシリアライズプロパティを解決する。</summary>
        protected virtual void OnResolveDerivedSerializedProperties() { }

        /// <summary>Layers セクションの直前に追加するセクション群（入力源固有 UI）。</summary>
        protected virtual void OnBuildPreLayersSections(VisualElement root) { }

        /// <summary>
        /// 自動保存時の永続化処理。既定では profile.json + AnimationClip サンプリングのみ。
        /// 派生は <c>base.FlushAutoExport(...)</c> を呼び出してから追加処理（例: analog_bindings.json）を行う。
        /// </summary>
        protected virtual void FlushAutoExport(
            FacialCharacterProfileSO so, IExpressionAnimationClipSampler sampler)
        {
            // Profile Variant (HID-540) は上書きを取り込んで base から合成し直し、clip 由来のデータを焼き直してから書き出す。
            // 合成は managed モデルへ書くので、直後に SerializedObject を取り直して古い値を残さない。
            if (so is FacialCharacterProfileVariantSO variant && variant.HasUsableBase)
            {
                serializedObject.ApplyModifiedPropertiesWithoutUndo();
                FacialCharacterProfileVariantSync.SyncInMemory(variant, sampler);
                EditorUtility.SetDirty(variant);
                serializedObject.Update();
                FacialCharacterProfileExporter.ExportProfileJson(so);
                return;
            }

            // cachedSnapshot は clip から作る派生データのため Undo には積まない。
            // managed モデルへ直接書くと Inspector の SerializedObject に古い値が残るので、
            // SerializedObject 経由でベイクして確定する。
            serializedObject.Update();
            FacialCharacterProfileExporter.SampleAnimationClipsIntoSerializedObject(serializedObject, sampler);
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
            FacialCharacterProfileExporter.ExportProfileJson(so);
        }

        // ====================================================================
        // 自動保存
        // ====================================================================

        private void BuildSaveStatusBar(VisualElement root)
        {
            var bar = new VisualElement
            {
                name = SaveStatusBarName,
            };
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.paddingLeft = 6;
            bar.style.paddingRight = 6;
            bar.style.paddingTop = 4;
            bar.style.paddingBottom = 4;
            bar.style.marginBottom = 6;
            bar.style.borderBottomColor = new StyleColor(new Color(0.28f, 0.28f, 0.28f, 0.45f));
            bar.style.borderBottomWidth = 1;

            _saveStatusLabel = new Label("変更は自動的に保存されます")
            {
                name = SaveStatusLabelName,
            };
            _saveStatusLabel.style.flexGrow = 1f;
            _saveStatusLabel.style.unityFontStyleAndWeight = FontStyle.Italic;
            _saveStatusLabel.style.color = new StyleColor(new Color(0.55f, 0.55f, 0.55f));
            bar.Add(_saveStatusLabel);

            // ルーティング編集はレイヤー・配線・スロットを横断する操作のため、
            // タブ内ではなく全タブ共通バーに常時表示する。
            // エディタ本体は com.hidano.facialcontrol.routing-editor にあり、
            // 未導入（ハンドラ未登録）ならボタン自体を出さない。
            if (RoutingEditorLauncher.IsAvailable && target is ScriptableObject routingProfile)
            {
                var routingButton = new Button(() => RoutingEditorLauncher.Open(routingProfile))
                {
                    name = RoutingEditorOpenButtonName,
                    text = "ルーティングを編集",
                };
                routingButton.AddToClassList(FacialControlStyles.ActionButton);
                bar.Add(routingButton);
            }

            root.Add(bar);
        }

        private void OnSerializedObjectChanged()
        {
            if (target == null) return;

            EditorUtility.SetDirty(target);
            UpdateValidation();
            UpdateDebugLabels();
            RebuildExpressionIdMapping();
            RefreshLayerNameChoices();
            RebuildGazeChannelSettingsIfChannelRestored();

            ScheduleAutoSave();
        }

        /// <summary>
        /// 目線チャネルが無い表示のまま、別の編集の確定 (OnAfterDeserialize の補完) でチャネルが戻ったら作り直す。
        /// </summary>
        private void RebuildGazeChannelSettingsIfChannelRestored()
        {
            if (!_gazeSettingsShowsMissingChannel || _gazeChannelsProperty == null) return;
            if (_gazeChannelsProperty.arraySize == 0) return;
            BuildGazeChannelSettings(_rootElement?.Q<VisualElement>(GazeChannelSettingsName));
        }

        /// <summary>
        /// 自動保存（profile.json エクスポート + アセット保存）を次の delayCall で実行するよう予約する。
        /// </summary>
        /// <remarks>
        /// Inspector の編集はすべて SerializedProperty 経由で確定するため、通常は
        /// <c>TrackSerializedObjectValue</c>（<see cref="OnSerializedObjectChanged"/>）から呼ばれる。
        /// ただし <c>TrackSerializedObjectValue</c> は panel に接続された状態で一定間隔に差分を調べる仕組みで、
        /// 編集直後・次の確認より前に Inspector が破棄される（別オブジェクトを選ぶ）と通知が来ず、
        /// <see cref="OnDisable"/> の同期保存も予約が無いので走らない。
        /// そのため Inspector が独自に確定する編集（<see cref="ApplyModifiedPropertiesAndScheduleSave"/> /
        /// <see cref="ApplyModifiedPropertiesAndCollapseUndo"/> 経由）は、確定と同時に本メソッドでも予約する。
        /// 二重に呼ばれても予約は 1 回にまとまる。
        /// </remarks>
        private void ScheduleAutoSave()
        {
            if (_autoSavePending) return;

            _autoSavePending = true;
            EditorApplication.delayCall += FlushAutoSave;
            if (_saveStatusLabel != null)
            {
                _saveStatusLabel.text = "保存中…";
            }
        }

        private void FlushAutoSave()
        {
            _autoSavePending = false;
            if (target == null) return;

            try
            {
                if (target is FacialCharacterProfileSO profileSO)
                {
                    FlushAutoExport(profileSO, _sampler ?? new AnimationClipExpressionSampler());
                }
                AssetDatabase.SaveAssetIfDirty(target);

                if (_saveStatusLabel != null)
                {
                    _saveStatusLabel.text = $"保存しました ({DateTime.Now:HH:mm:ss})";
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"FacialCharacterProfileSOInspector: 自動保存に失敗しました: {ex.Message}");
                if (_saveStatusLabel != null)
                {
                    _saveStatusLabel.text = "保存エラー(コンソール参照)";
                }
            }
        }

        // ====================================================================
        // 共通ヘルパー: HelpBox / Foldout の見栄え調整
        // ====================================================================

        protected static HelpBox MakeHelpBox(string text, HelpBoxMessageType messageType = HelpBoxMessageType.Info)
        {
            var box = new HelpBox(text, messageType);
            box.style.fontSize = HelpBoxFontSize;
            box.style.marginTop = 2;
            box.style.marginBottom = 4;
            return box;
        }

        protected Foldout MakeSectionFoldout(string name, string text, bool open)
        {
            var foldout = new Foldout
            {
                name = name,
                text = text,
                value = open,
            };
            foldout.style.unityFontStyleAndWeight = FontStyle.Normal;
            foldout.style.fontSize = SectionFoldoutFontSize;
            PersistFoldoutOpenState(foldout, "section." + name, open);
            return foldout;
        }

        // ====================================================================
        // 表示状態（選択タブ / Foldout 開閉）の SessionState 永続化
        // ====================================================================

        /// <summary>
        /// Foldout の開閉状態を SessionState に保存・復元する。domain reload や asset 再読み込みで
        /// Inspector が再構築されても直前の展開状態を再現する（Editor 再起動でリセット）。
        /// </summary>
        private void PersistFoldoutOpenState(Foldout foldout, string keySuffix, bool defaultOpen)
        {
            string key = GetSessionStateKey(keySuffix);
            foldout.value = SessionState.GetBool(key, defaultOpen);
            foldout.RegisterValueChangedCallback(evt =>
            {
                // 内包する Toggle / 子 Foldout の ChangeEvent<bool> も bubble してくるため、
                // この Foldout 自身の開閉のみを保存する。
                if (evt.target == foldout)
                {
                    SessionState.SetBool(key, evt.newValue);
                }
            });
            // ChangeEvent は panel 未接続時にディスパッチされないため、破棄時の一括保存
            // （SaveFoldoutViewStates）でも確実に拾えるよう参照を保持する。
            _persistedFoldouts.Add((foldout, key));
        }

        /// <summary>
        /// 追跡中の全 Foldout の開閉状態を SessionState へ一括保存する。
        /// Inspector 破棄（OnDisable）時に呼び、ChangeEvent が届かない経路の変更も取りこぼさない。
        /// UI 再構築で同一キーの Foldout が重複しても、後から登録された（=最新の）値で上書きされる。
        /// </summary>
        private void SaveFoldoutViewStates()
        {
            for (int i = 0; i < _persistedFoldouts.Count; i++)
            {
                var (foldout, key) = _persistedFoldouts[i];
                if (foldout != null)
                {
                    SessionState.SetBool(key, foldout.value);
                }
            }
        }

        /// <summary>
        /// 選択中タブを SessionState に保存し、Inspector 再構築時に復元する。
        /// </summary>
        private void PersistSelectedTab(TabView tabView, List<Tab> tabs)
        {
            string key = GetSessionStateKey("tab");
            int savedIndex = SessionState.GetInt(key, 0);
            if (savedIndex > 0 && savedIndex < tabs.Count)
            {
                tabView.activeTab = tabs[savedIndex];
            }

            tabView.activeTabChanged += (_, next) =>
            {
                int index = tabs.IndexOf(next);
                if (index >= 0)
                {
                    SessionState.SetInt(key, index);
                }
            };
        }

        private string GetSessionStateKey(string suffix)
        {
            long id = target != null ? UnityObjectId.Of(target) : UnityObjectId.None;
            return $"Hidano.FacialControl.FacialCharacterProfileSOInspector.{id}.{suffix}";
        }

        /// <summary>展開状態の保存キー用に expression の id を返す（未解決時は index ベース）。</summary>
        private string GetExpressionIdAt(int exprIndex)
        {
            if (_expressionsProperty != null
                && exprIndex >= 0
                && exprIndex < _expressionsProperty.arraySize)
            {
                var idProp = _expressionsProperty
                    .GetArrayElementAtIndex(exprIndex)
                    .FindPropertyRelative("id");
                if (idProp != null && !string.IsNullOrEmpty(idProp.stringValue))
                {
                    return idProp.stringValue;
                }
            }

            return $"index-{exprIndex}";
        }

        // ====================================================================
        // Section: Adapter Bindings（[SerializeReference] AdapterBindingBase list）
        // ====================================================================

        private void BuildAdapterBindingsSection(VisualElement root)
        {
            if (_adapterBindingsProperty == null) return;

            // タブ直下に 1 つしかないセクションのため折りたたみは設けず、内容を直接並べる。
            var section = new VisualElement { name = AdapterBindingsFoldoutName };
            section.Add(MakeHelpBox(
                "レイヤーに値を出すソース（OSC / Input System / ARKit など）の Adapter Binding を登録します。"
                + "Add ボタンから利用可能な binding を追加し、各 binding は SO 内に直接保存されます。"));

            var listView = new AdapterBindingsListView(_adapterBindingsProperty, CreateAdapterBindingOverrideContext());
            // Adapter Binding 追加時に Layer が自動追加された場合は、Layers セクションも再描画する。
            listView.OnLayersAutoModified += () =>
            {
                RefreshLayerNameChoices();
                RebuildLayersUI();
                UpdateValidation();
            };
            listView.Bind(serializedObject);
            section.Add(listView);

            root.Add(section);
        }

        // ====================================================================
        // Section: ベース表情
        // ====================================================================

        private void BuildBaseExpressionSection(VisualElement root)
        {
            var foldout = MakeSectionFoldout(BaseExpressionFoldoutName, "ベース表情", open: true);

            if (_baseExpressionProperty == null)
            {
                foldout.Add(MakeHelpBox("ベース表情の保存先が見つかりません。", HelpBoxMessageType.Warning));
                root.Add(foldout);
                return;
            }

            var clipProp = _baseExpressionProperty.FindPropertyRelative("animationClip");
            if (clipProp == null)
            {
                foldout.Add(MakeHelpBox("ベース表情の AnimationClip 保存先が見つかりません。", HelpBoxMessageType.Warning));
                root.Add(foldout);
                return;
            }

            var clipField = new ObjectField("AnimationClip")
            {
                name = BaseExpressionClipFieldName,
                objectType = typeof(AnimationClip),
                allowSceneObjects = false,
            };
            clipField.BindProperty(clipProp);
            foldout.Add(clipField);

            var unsetHelp = MakeHelpBox(
                "ベース表情は、常時固定表情キャラや衣装固定 BlendShape など、"
                + "どのレイヤーも contribute しない BlendShape に残す初期値です。"
                + "AnimationClip を割り当てると自動保存時に cachedSnapshot が更新されます。");
            unsetHelp.name = BaseExpressionUnsetHelpName;
            SetBaseExpressionUnsetHelpVisibility(unsetHelp, clipProp.objectReferenceValue as AnimationClip);
            clipField.RegisterValueChangedCallback(evt =>
            {
                SetBaseExpressionUnsetHelpVisibility(unsetHelp, evt.newValue as AnimationClip);
            });
            foldout.Add(unsetHelp);

            root.Add(foldout);
        }

        private static void SetBaseExpressionUnsetHelpVisibility(HelpBox unsetHelp, AnimationClip clip)
        {
            if (unsetHelp == null) return;
            unsetHelp.style.display = clip == null ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void BuildExpressionLibrarySection(VisualElement root)
        {
            var foldout = MakeSectionFoldout(ExpressionLibraryFoldoutName, "Expression List", open: true);
            // Alt を押しながら開閉すると、各 Expression とその中の折りたたみをすべて開閉する。
            EnableAltRecursiveToggle(foldout);

            if (_expressionsProperty == null)
            {
                foldout.Add(MakeHelpBox("_expressions storage was not found.", HelpBoxMessageType.Warning));
                root.Add(foldout);
                return;
            }

            _expressionLibraryContainer = new VisualElement();
            _expressionLibraryContainer.style.flexDirection = FlexDirection.Column;
            foldout.Add(_expressionLibraryContainer);

            RebuildExpressionLibraryUI();

            var addExpressionButton = new Button(() =>
            {
                AddExpressionForLayer(ResolveDefaultExpressionLayer());
            })
            {
                name = ExpressionLibraryAddButtonName,
                text = "+ Expression",
            };
            var regenerateThumbnailsButton = new Button(() => EnsureThumbnailService()?.RegenerateAll())
            {
                name = ExpressionThumbnailRegenerateButtonName,
                text = "サムネイルを再生成",
                tooltip = "Expression のサムネイルをキャッシュから消して作り直します。",
            };
            regenerateThumbnailsButton.style.marginLeft = 6;

            var buttonRow = new VisualElement();
            buttonRow.style.flexDirection = FlexDirection.Row;
            buttonRow.style.marginTop = 4;
            buttonRow.Add(addExpressionButton);
            buttonRow.Add(regenerateThumbnailsButton);
            foldout.Add(buttonRow);

            root.Add(foldout);
        }

        /// <summary>
        /// サムネイル生成サービスを返す（無ければ作る）。OnDisable 後（Editor 破棄後）に UI から呼ばれた場合は
        /// 作らずに null を返す（破棄済み Editor が EditorApplication.update を購読し続けないように）。
        /// </summary>
        private ExpressionThumbnailService EnsureThumbnailService()
        {
            if (this == null || target == null) return null;

            // ドメインリロード直前に自身で Dispose 済みのものは作り直す。
            if (_thumbnailService == null || _thumbnailService.IsDisposed)
            {
                _thumbnailService = ExpressionThumbnailService.CreateDefault(
                    _sampler ?? new AnimationClipExpressionSampler());
            }
            return _thumbnailService;
        }

        private void DisposeThumbnailService()
        {
            if (_thumbnailService == null) return;

            _thumbnailService.Dispose();
            _thumbnailService = null;
        }

        private void RebuildExpressionLibraryUI()
        {
            if (_expressionLibraryContainer == null) return;

            _expressionLibraryContainer.Clear();
            _thumbnailService?.ClearBindings();
            if (_expressionsProperty == null) return;

            serializedObject.Update();
            // 目線バイアスの欄は表情ごとに並ぶので、表情の追加・削除・改名に合わせて作り直す。
            RebuildGazeExpressionBiasFoldout(_rootElement?.Q<Foldout>(GazeExpressionBiasFoldoutName));
            if (_expressionsProperty.arraySize == 0)
            {
                var empty = new Label("No Expressions.");
                empty.style.color = new StyleColor(new Color(0.55f, 0.55f, 0.55f));
                _expressionLibraryContainer.Add(empty);
                return;
            }

            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                _expressionLibraryContainer.Add(BuildExpressionRow(i));
            }
        }

        private string ResolveDefaultExpressionLayer()
        {
            const string preferredLayer = "emotion";

            RefreshLayerNameChoices();
            for (int i = 0; i < _layerNameChoices.Count; i++)
            {
                if (string.Equals(_layerNameChoices[i], preferredLayer, StringComparison.Ordinal))
                {
                    return preferredLayer;
                }
            }

            return _layerNameChoices.Count > 0 ? _layerNameChoices[0] : string.Empty;
        }

        // ====================================================================
        // Section: GazeConfigs
        // ====================================================================

        private void BuildGazeConfigsSection(VisualElement root)
        {
            var section = MakeSectionFoldout(GazeConfigsFoldoutName, "Gaze", open: true);
            var profile = target as FacialCharacterProfileSO;
            bool legacy = profile != null && profile.HasLegacyGazeConfigs;
            var help = MakeHelpBox("旧 gaze_configs を検出しました。目線の設定を確認し、旧データをクリアしてください。", HelpBoxMessageType.Warning);
            help.name = GazeLegacyHelpName;
            help.style.display = legacy ? DisplayStyle.Flex : DisplayStyle.None;
            section.Add(help);
            var clear = new Button(() => ClearLegacyGazeConfigs(help)) { name = GazeLegacyClearButtonName, text = "旧データをクリア" };
            clear.style.display = legacy ? DisplayStyle.Flex : DisplayStyle.None;
            clear.style.alignSelf = Align.FlexStart;
            section.Add(clear);

            var settings = new VisualElement { name = GazeChannelSettingsName };
            settings.style.flexDirection = FlexDirection.Column;
            section.Add(settings);
            BuildGazeChannelSettings(settings);
            root.Add(section);
        }

        /// <summary>
        /// 目線メニュー: 既定チャネル (gaze) の可動範囲と、任意の左右ジョイント名だけを編集する (HID-191)。
        /// チャネル ID・入力プロバイダ・チャネルの追加削除・初期回転・軸は出さない
        /// (初期回転・軸は実行時に元のアセットデータから求め、可動範囲はどの目線制御にも効く)。
        /// </summary>
        private void BuildGazeChannelSettings(VisualElement container)
        {
            if (container == null || _gazeChannelsProperty == null || !_gazeChannelsProperty.isArray) return;
            container.Clear();
            serializedObject.Update();
            _gazeSettingsShowsMissingChannel = _gazeChannelsProperty.arraySize == 0;
            if (_gazeSettingsShowsMissingChannel)
            {
                // 既定チャネルは読み込み時 (FacialCharacterProfileSO.OnAfterDeserialize) に補われる。
                // コードから空にされた場合だけここに来るので、描画では書き換えずボタンで作らせる。
                container.Add(MakeHelpBox("目線チャネルがありません。", HelpBoxMessageType.Warning));
                var create = new Button(() =>
                {
                    serializedObject.Update();
                    if (_gazeChannelsProperty.arraySize == 0)
                    {
                        int undoGroup = BeginUndoGroup("Create Gaze Channel");
                        // 空配列への Insert は C# の既定値（可動範囲など）を入れないため、既定値ごと書く。
                        _gazeChannelsProperty.InsertArrayElementAtIndex(0);
                        _gazeChannelsProperty.GetArrayElementAtIndex(0).boxedValue =
                            new Hidano.FacialControl.Adapters.ScriptableObject.GazeChannel { id = "gaze" };
                        ApplyModifiedPropertiesAndCollapseUndo(undoGroup);
                    }
                    BuildGazeChannelSettings(container);
                })
                {
                    text = "既定の目線チャネルを作成",
                };
                create.style.alignSelf = Align.FlexStart;
                container.Add(create);
                return;
            }

            var channel = _gazeChannelsProperty.GetArrayElementAtIndex(0);

            AddGazeChannelProperty(container, channel, "lookUpAngle", "上方向角度", GazeConfigLookUpAngleFieldName);
            AddGazeChannelProperty(container, channel, "lookDownAngle", "下方向角度", GazeConfigLookDownAngleFieldName);
            AddGazeChannelProperty(container, channel, "outerYawAngle", "外側角度", GazeConfigOuterYawAngleFieldName);
            AddGazeChannelProperty(container, channel, "innerYawAngle", "内側角度", GazeConfigInnerYawAngleFieldName);
            var leftJoint = AddGazeChannelProperty(container, channel, "leftEyeBonePath", "左目ジョイント名 (任意)", GazeChannelLeftJointNameFieldName);
            var rightJoint = AddGazeChannelProperty(container, channel, "rightEyeBonePath", "右目ジョイント名 (任意)", GazeChannelRightJointNameFieldName);
            const string jointTooltip = "空欄なら Avatar の目線ボーン (Humanoid の LeftEye / RightEye) を使います。"
                + "名前で GameObject を探し、完全一致を優先します。完全一致が無ければ Avatar の目線ボーンを使い、"
                + "それも無いときだけ名前を含む最初のものを警告付きで使います。"
                + "旧形式の path (Armature/.../LeftEye) は末尾の名前として扱います。";
            if (leftJoint != null) leftJoint.tooltip = jointTooltip;
            if (rightJoint != null) rightJoint.tooltip = jointTooltip;

            var help = MakeHelpBox(string.Empty, HelpBoxMessageType.Info);
            help.name = GazeChannelBoneResolutionHelpName;
            container.Add(help);
            UpdateGazeChannelBoneResolutionHelp(help, channel);
            help.TrackPropertyValue(channel.FindPropertyRelative("leftEyeBonePath"), _ => UpdateGazeChannelBoneResolutionHelp(help, channel));
            help.TrackPropertyValue(channel.FindPropertyRelative("rightEyeBonePath"), _ => UpdateGazeChannelBoneResolutionHelp(help, channel));

            var biasFoldout = new Foldout
            {
                text = "目線を下げる表情",
                value = false,
                name = GazeExpressionBiasFoldoutName,
                tooltip = "表情が効いている間、その適用度 × 下げる量だけ目線を下げてから角度に変換します。"
                    + " 下げる量 1 は上下の可動範囲いっぱいで、上端を見ていても下端まで下がります (0.5 で正面から下端まで)。"
                    + " 0 の表情は使いません。目線の入力が無いときも正面から下げます。下げた値は OSC でも送ります。",
            };
            container.Add(biasFoldout);
            RebuildGazeExpressionBiasFoldout(biasFoldout);
        }

        /// <summary>
        /// 目線バイアス (HID-532) の編集欄。表情ごとに「下げる量」(0..1。1 で上下の可動範囲いっぱい) のスライダーを並べ、0 より大きい表情を
        /// 既定チャネルの <c>expressionBiases</c> に入れる (0 にすると取り除く)。
        /// </summary>
        private void RebuildGazeExpressionBiasFoldout(Foldout foldout)
        {
            if (foldout == null || _gazeChannelsProperty == null || _expressionsProperty == null) return;
            foldout.Clear();
            if (_gazeChannelsProperty.arraySize == 0) return;

            var listProp = _gazeChannelsProperty.GetArrayElementAtIndex(0).FindPropertyRelative("expressionBiases");
            if (listProp == null) return;

            int onCount = 0;
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                var expression = _expressionsProperty.GetArrayElementAtIndex(i);
                string id = expression.FindPropertyRelative("id")?.stringValue;
                if (string.IsNullOrEmpty(id)) continue;

                string displayName = expression.FindPropertyRelative("name")?.stringValue;
                float amount = FindGazeBiasAmount(listProp, id);
                if (amount > 0f) onCount++;

                var slider = new Slider(string.IsNullOrEmpty(displayName) ? ExpressionRowNameHeaderEmptyText : displayName, 0f, 1f)
                {
                    showInputField = true,
                    tooltip = id,
                };
                slider.SetValueWithoutNotify(amount);
                string capturedId = id;
                slider.RegisterValueChangedCallback(evt =>
                {
                    serializedObject.Update();
                    if (_gazeChannelsProperty.arraySize == 0) return;
                    var p = _gazeChannelsProperty.GetArrayElementAtIndex(0).FindPropertyRelative("expressionBiases");
                    if (p == null) return;
                    SetGazeBiasAmount(p, capturedId, Mathf.Clamp01(evt.newValue));
                    ApplyModifiedPropertiesAndScheduleSave();
                });
                foldout.Add(slider);
            }

            foldout.text = onCount > 0 ? $"目線を下げる表情 ({onCount})" : "目線を下げる表情";
        }

        private static float FindGazeBiasAmount(SerializedProperty listProp, string expressionId)
        {
            for (int i = 0; i < listProp.arraySize; i++)
            {
                var entry = listProp.GetArrayElementAtIndex(i);
                if (string.Equals(entry.FindPropertyRelative("expressionId")?.stringValue, expressionId, StringComparison.Ordinal))
                {
                    return entry.FindPropertyRelative("amount")?.floatValue ?? 0f;
                }
            }
            return 0f;
        }

        // amount > 0 なら expressionId の項目を作る / 更新する。0 なら取り除く。同じ id の項目は 1 つにまとめる。
        private static void SetGazeBiasAmount(SerializedProperty listProp, string expressionId, float amount)
        {
            bool written = false;
            for (int i = listProp.arraySize - 1; i >= 0; i--)
            {
                var entry = listProp.GetArrayElementAtIndex(i);
                if (!string.Equals(entry.FindPropertyRelative("expressionId")?.stringValue, expressionId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (amount > 0f && !written)
                {
                    entry.FindPropertyRelative("amount").floatValue = amount;
                    written = true;
                }
                else
                {
                    listProp.DeleteArrayElementAtIndex(i);
                }
            }

            if (amount > 0f && !written)
            {
                int index = listProp.arraySize;
                listProp.InsertArrayElementAtIndex(index);
                var entry = listProp.GetArrayElementAtIndex(index);
                entry.FindPropertyRelative("expressionId").stringValue = expressionId;
                entry.FindPropertyRelative("amount").floatValue = amount;
            }
        }

        private void UpdateGazeChannelBoneResolutionHelp(HelpBox help, SerializedProperty channel)
        {
            if (help == null || channel == null) return;
            bool leftMissing = string.IsNullOrWhiteSpace(channel.FindPropertyRelative("leftEyeBonePath")?.stringValue);
            bool rightMissing = string.IsNullOrWhiteSpace(channel.FindPropertyRelative("rightEyeBonePath")?.stringValue);
            bool missing = leftMissing || rightMissing;
            // ジョイント名は任意。空欄の側はランタイムで Avatar の目線ボーン (Humanoid の LeftEye / RightEye) を使う。
            // 参照モデルが Humanoid の目を持たないと分かっている場合だけ警告にする。
            bool referenceLacksHumanoidEyes = missing && ReferenceModelLacksHumanoidEyes(leftMissing, rightMissing);
            help.messageType = referenceLacksHumanoidEyes ? HelpBoxMessageType.Warning : HelpBoxMessageType.Info;
            help.text = !missing
                ? string.Empty
                : referenceLacksHumanoidEyes
                    ? "参照モデルは Humanoid の目ボーン (LeftEye / RightEye) を持たないため、ジョイント名が空欄の側は目線が動きません。"
                        + "ジョイント名を指定してください。"
                    : "ジョイント名が空欄の側は、実行時に Avatar の目線ボーン (Humanoid の LeftEye / RightEye) を使用します。"
                        + "非 Humanoid モデルや Eye 未マップの場合は、ジョイント名を指定しないと目線が動きません。";
            help.style.display = missing ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>
        /// 参照モデルが割り当て済みで、空欄側の目に対応する Humanoid の Eye ボーンを持たないとき true。
        /// 参照モデル未割り当てのときは判定できないため false。
        /// </summary>
        private bool ReferenceModelLacksHumanoidEyes(bool leftMissing, bool rightMissing)
        {
            var referenceModel = _referenceModelProperty?.objectReferenceValue as GameObject;
            if (referenceModel == null) return false;
            var animator = referenceModel.GetComponentInChildren<Animator>(includeInactive: true);
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman) return true;
            return (leftMissing && animator.GetBoneTransform(HumanBodyBones.LeftEye) == null)
                || (rightMissing && animator.GetBoneTransform(HumanBodyBones.RightEye) == null);
        }

        private static VisualElement AddGazeChannelProperty(VisualElement parent, SerializedProperty channel, string propertyName, string label, string elementName)
        {
            var property = channel.FindPropertyRelative(propertyName);
            if (property == null) return null;
            IBindable bindable = property.propertyType == SerializedPropertyType.Float ? (IBindable)new FloatField(label) : new TextField(label);
            var field = bindable as VisualElement;
            if (!string.IsNullOrEmpty(elementName)) field.name = elementName;
            bindable.BindProperty(property);
            parent.Add(field);
            return field;
        }

        private void ClearLegacyGazeConfigs(HelpBox help)
        {
            serializedObject.Update();
            var legacy = serializedObject.FindProperty("_legacyGazeConfigs");
            if (legacy != null && legacy.isArray)
            {
                Undo.RecordObject(target, "旧 Gaze データをクリア");
                legacy.ClearArray();
                serializedObject.ApplyModifiedProperties();
            }
            if (help != null) help.style.display = DisplayStyle.None;
            _rootElement?.Q<Button>(GazeLegacyClearButtonName)?.SetEnabled(false);
        }

        private void TrackReferenceModelChanges(VisualElement root)
        {
            if (root == null || _referenceModelProperty == null) return;

            _lastReferenceModel = GetReferenceModel();
            root.TrackPropertyValue(_referenceModelProperty, _ => OnReferenceModelPropertyChanged());
        }

        private void OnReferenceModelPropertyChanged()
        {
            var previousReferenceModel = _lastReferenceModel;
            var currentReferenceModel = GetReferenceModel();
            _lastReferenceModel = currentReferenceModel;

            if (currentReferenceModel != previousReferenceModel)
            {
                _thumbnailService?.RebindReferenceModel(currentReferenceModel);
            }


            // 目線は参照モデルから自動設定しない (HID-191)。空欄のジョイント名に対する案内だけ更新する。
            if (currentReferenceModel != previousReferenceModel)
            {
                BuildGazeChannelSettings(_rootElement?.Q<VisualElement>(GazeChannelSettingsName));
            }
        }
        private void MarkGazeTabNeedsAttention()
        {
            if (_gazeTab == null) return;
            if (!string.Equals(_gazeTab.label, GazeTabBaseLabel + GazeTabAttentionMarker, StringComparison.Ordinal))
            {
                _gazeTab.label = GazeTabBaseLabel + GazeTabAttentionMarker;
            }
        }

        private void ClearGazeTabAttention()
        {
            if (_gazeTab == null) return;
            if (!string.Equals(_gazeTab.label, GazeTabBaseLabel, StringComparison.Ordinal))
            {
                _gazeTab.label = GazeTabBaseLabel;
            }
        }

        private GameObject GetReferenceModel()
        {
#if UNITY_EDITOR
            return _referenceModelProperty != null
                ? _referenceModelProperty.objectReferenceValue as GameObject
                : null;
#else
            return null;
#endif
        }

        private static bool IsEmptyString(SerializedProperty prop)
        {
            return prop == null || string.IsNullOrEmpty(prop.stringValue);
        }

        private static int BeginUndoGroup(string groupName)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(groupName);
            return Undo.GetCurrentGroup();
        }

        private void ApplyModifiedPropertiesAndCollapseUndo(int undoGroup)
        {
            ApplyModifiedPropertiesAndScheduleSave();
            Undo.CollapseUndoOperations(undoGroup);
        }

        /// <summary>
        /// 編集を確定し、変更があれば自動保存も予約する。
        /// 破棄直前の編集を取りこぼさないための予約（理由は ScheduleAutoSave の remarks）。
        /// </summary>
        private void ApplyModifiedPropertiesAndScheduleSave()
        {
            if (serializedObject.ApplyModifiedProperties())
            {
                ScheduleAutoSave();
            }
        }

        private static string ReadStringProperty(SerializedProperty owner, string propertyName)
        {
            var prop = owner.FindPropertyRelative(propertyName);
            return prop != null ? prop.stringValue : string.Empty;
        }

        // ====================================================================
        // Section: レイヤー (Layers + その配下の Expressions)
        // ====================================================================

        private void BuildLayersSection(VisualElement root)
        {
            var foldout = MakeSectionFoldout(LayersFoldoutName, "レイヤーと表情", open: true);

            foldout.Add(MakeHelpBox(
                "表情を重ねる優先順位レイヤーを定義します。"
                + "各レイヤーには所属する表情を登録し、レイヤー全体で他レイヤーへの上書き範囲を指定します。"));

            _expressionsValidationHelp = new HelpBox(string.Empty, HelpBoxMessageType.Error)
            {
                name = ExpressionsValidationHelpName,
            };
            _expressionsValidationHelp.style.fontSize = HelpBoxFontSize;
            _expressionsValidationHelp.style.display = DisplayStyle.None;
            foldout.Add(_expressionsValidationHelp);

            _layersContainer = new VisualElement();
            _layersContainer.style.flexDirection = FlexDirection.Column;
            foldout.Add(_layersContainer);

            var addLayerButton = new Button(AddLayer)
            {
                text = "+ レイヤーを追加",
            };
            addLayerButton.style.alignSelf = Align.FlexStart;
            addLayerButton.style.marginTop = 4;
            foldout.Add(addLayerButton);

            RebuildLayersUI();

            root.Add(foldout);
        }

        private void AddLayer()
        {
            serializedObject.Update();
            int newIndex = _layersProperty.arraySize;
            _layersProperty.InsertArrayElementAtIndex(newIndex);
            var layerProp = _layersProperty.GetArrayElementAtIndex(newIndex);
            var nameProp = layerProp.FindPropertyRelative("name");
            if (nameProp != null && string.IsNullOrEmpty(nameProp.stringValue))
            {
                nameProp.stringValue = "new-layer";
            }
            var priorityProp = layerProp.FindPropertyRelative("priority");
            if (priorityProp != null) priorityProp.intValue = newIndex;
            serializedObject.ApplyModifiedProperties();
            RefreshLayerNameChoices();
            RebuildLayersUI();
            RebuildExpressionLibraryUI();
            UpdateValidation();
        }

        private void RebuildLayersUI()
        {
            if (_layersContainer == null || _layersProperty == null) return;
            _layersContainer.Clear();

            serializedObject.Update();
            int layerCount = _layersProperty.arraySize;
            for (int i = 0; i < layerCount; i++)
            {
                int layerIndex = i;
                var layerCard = BuildLayerCard(layerIndex);
                _layersContainer.Add(layerCard);
            }
        }

        private VisualElement BuildLayerCard(int layerIndex)
        {
            var layerProp = _layersProperty.GetArrayElementAtIndex(layerIndex);
            var nameProp = layerProp.FindPropertyRelative("name");
            var priorityProp = layerProp.FindPropertyRelative("priority");
            var exclusionModeProp = layerProp.FindPropertyRelative("exclusionMode");
            var inputSourcesProp = layerProp.FindPropertyRelative("inputSources");

            string layerName = nameProp != null ? nameProp.stringValue : $"layer{layerIndex}";

            var card = new Foldout
            {
                text = string.IsNullOrEmpty(layerName) ? $"レイヤー [{layerIndex}]" : layerName,
                value = true,
            };
            card.style.borderLeftColor = new StyleColor(new Color(0.4f, 0.6f, 0.9f));
            card.style.borderLeftWidth = 3;
            card.style.paddingLeft = 6;
            card.style.marginBottom = 8;

            // 名前
            if (nameProp != null)
            {
                var nameField = new TextField("名前");
                nameField.SetValueWithoutNotify(nameProp.stringValue ?? string.Empty);
                // 1 文字ごとに RebuildLayersUI を呼ぶとフォーカスが外れるため、
                // SerializedProperty の更新だけ value change で行い、候補リスト同期と
                // UI 再構築はフォーカスアウト時にまとめて実施する。
                nameField.RegisterValueChangedCallback(evt =>
                {
                    serializedObject.Update();
                    var p = _layersProperty.GetArrayElementAtIndex(layerIndex).FindPropertyRelative("name");
                    if (p != null)
                    {
                        p.stringValue = evt.newValue ?? string.Empty;
                        serializedObject.ApplyModifiedProperties();
                    }
                });
                nameField.RegisterCallback<BlurEvent>(_ =>
                {
                    // レイヤー名は他レイヤーの「上書き対象」候補にも影響するため全体を再構築する
                    RefreshLayerNameChoices();
                    RebuildLayersUI();
                    RefreshAllExpressionLayerDropdownChoices();
                });
                card.Add(nameField);
            }

            if (priorityProp != null)
            {
                var priorityField = new IntegerField("優先度");
                priorityField.SetValueWithoutNotify(priorityProp.intValue);
                priorityField.RegisterValueChangedCallback(evt =>
                {
                    serializedObject.Update();
                    var p = _layersProperty.GetArrayElementAtIndex(layerIndex).FindPropertyRelative("priority");
                    if (p != null) { p.intValue = evt.newValue; serializedObject.ApplyModifiedProperties(); }
                });
                card.Add(priorityField);
            }

            if (exclusionModeProp != null)
            {
                var initialMode = (ExclusionMode)exclusionModeProp.enumValueIndex;
                var modeField = new EnumField("排他モード", initialMode);
                var modeHelp = MakeHelpBox(GetExclusionModeDescription(initialMode));
                modeField.RegisterValueChangedCallback(evt =>
                {
                    serializedObject.Update();
                    var p = _layersProperty.GetArrayElementAtIndex(layerIndex).FindPropertyRelative("exclusionMode");
                    if (p != null) { p.enumValueIndex = (int)(ExclusionMode)evt.newValue; serializedObject.ApplyModifiedProperties(); }
                    modeHelp.text = GetExclusionModeDescription((ExclusionMode)evt.newValue);
                });
                card.Add(modeField);
                card.Add(modeHelp);
            }

            // LayerOverrideMask: このレイヤーがアクティブな間に上書きする他レイヤー
            // 「排他モード」と一緒に管理する設定なので、入力源より上に配置する。
            var maskHelp = MakeHelpBox(
                "このレイヤーがアクティブな間、合成時に上書き対象とするレイヤーを選択します。"
                + "Nothing を選んだ場合はこのレイヤーは他レイヤーに何も上書きしません。");
            card.Add(maskHelp);

            var maskContainer = new VisualElement { name = $"layer-mask-container-{layerIndex}" };
            card.Add(maskContainer);
            RebuildLayerOverrideMaskFieldInto(maskContainer, layerIndex);

            if (inputSourcesProp != null)
            {
                card.Add(BuildLayerSourcesField(layerIndex));
            }

            // レイヤー削除
            var removeLayerButton = new Button(() => RemoveLayer(layerIndex))
            {
                text = "このレイヤーを削除",
            };
            removeLayerButton.style.alignSelf = Align.FlexEnd;
            removeLayerButton.style.marginTop = 8;
            card.Add(removeLayerButton);

            return card;
        }

        /// <summary>
        /// レイヤーのソース欄 (HID-536)。id を打たせず、Adapter Binding が公開するソースから LayerMask と同じ見せ方の
        /// メニューで選ぶ（<see cref="LayerSourceCandidates"/>）。候補に無い既存の値は残し、警告を出す。
        /// </summary>
        private VisualElement BuildLayerSourcesField(int layerIndex)
        {
            var container = new VisualElement();
            var field = new DropdownField("ソース")
            {
                name = LayerSourcesFieldNamePrefix + layerIndex,
                tooltip = "このレイヤーに値を出すソース（Input System・OSC 受信・リップシンクなど）を、Adapter Binding が公開するものから選びます。"
                    + " Input System の Overlay 行のように起動時に自動でつながるソースは選ぶ必要がありません。",
            };
            var warning = MakeHelpBox(string.Empty, HelpBoxMessageType.Warning);
            warning.name = LayerSourcesWarningNamePrefix + layerIndex;
            container.Add(field);
            container.Add(warning);
            RefreshLayerSourcesField(field, warning, layerIndex);

            // 既定のドロップダウン (単一選択) は開かず、チェック付きのメニューを開く。
            field.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                evt.StopImmediatePropagation();
                ShowLayerSourcesMenu(field, warning, layerIndex);
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.StopImmediatePropagation();
                ShowLayerSourcesMenu(field, warning, layerIndex);
            }, TrickleDown.TrickleDown);

            // binding の追加・slug 変更・行の編集で候補が変わるので、表示と警告を追従させる。
            if (_adapterBindingsProperty != null)
            {
                container.TrackPropertyValue(_adapterBindingsProperty, _ => RefreshLayerSourcesField(field, warning, layerIndex));
            }

            return container;
        }

        /// <summary>レイヤーのソース欄の候補（<see cref="LayerSourceCandidates.Build"/>）を Profile の現在値から求める。</summary>
        private IReadOnlyList<string> CollectLayerSourceCandidates()
        {
            var profile = target as FacialCharacterProfileSO;
            return LayerSourceCandidates.Build(
                profile != null ? profile.AdapterBindings : null,
                _layerNameChoices);
        }

        private SerializedProperty GetLayerInputSourcesProperty(int layerIndex)
        {
            if (_layersProperty == null || layerIndex < 0 || layerIndex >= _layersProperty.arraySize) return null;
            return _layersProperty.GetArrayElementAtIndex(layerIndex).FindPropertyRelative("inputSources");
        }

        private static List<string> ReadDeclaredSourceIds(SerializedProperty inputSourcesProp)
        {
            var ids = new List<string>();
            if (inputSourcesProp == null) return ids;
            for (int i = 0; i < inputSourcesProp.arraySize; i++)
            {
                string id = inputSourcesProp.GetArrayElementAtIndex(i).FindPropertyRelative("id")?.stringValue;
                if (!string.IsNullOrEmpty(id)) ids.Add(id);
            }
            return ids;
        }

        private void RefreshLayerSourcesField(DropdownField field, HelpBox warning, int layerIndex)
        {
            if (field == null || warning == null) return;
            serializedObject.Update();
            var inputSourcesProp = GetLayerInputSourcesProperty(layerIndex);
            if (inputSourcesProp == null) return;

            IReadOnlyList<string> candidates = CollectLayerSourceCandidates();
            List<string> declared = ReadDeclaredSourceIds(inputSourcesProp);
            int selectedCandidates = 0;
            for (int i = 0; i < declared.Count; i++)
            {
                if (ContainsOrdinal(candidates, declared[i])) selectedCandidates++;
            }

            // 候補に無い既存値も選ばれているものとして並べる（Everything は候補を全部選んだときだけ）。
            field.SetValueWithoutNotify(
                selectedCandidates == declared.Count
                    ? FormatMaskSummary(declared, candidates.Count)
                    : string.Join(", ", declared));

            string message = BuildLayerSourcesWarning(declared, candidates);
            warning.text = message;
            warning.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private string BuildLayerSourcesWarning(List<string> declared, IReadOnlyList<string> candidates)
        {
            var profile = target as FacialCharacterProfileSO;
            IReadOnlyList<AdapterBindingBase> bindings = profile != null ? profile.AdapterBindings : null;
            var lines = new List<string>();
            for (int i = 0; i < declared.Count; i++)
            {
                string id = declared[i];
                if (ContainsOrdinal(candidates, id)) continue;
                lines.Add(LayerSourceCandidates.IsAutoDeclared(bindings, id)
                    ? $"ソース '{id}' は起動時に自動でつながるので、ここで選ぶ必要はありません。"
                    : $"ソース '{id}' を出す Adapter Binding がありません（slug を変えた場合は選び直してください）。");
            }
            return string.Join("\n", lines);
        }

        private void ShowLayerSourcesMenu(DropdownField field, HelpBox warning, int layerIndex)
        {
            serializedObject.Update();
            var inputSourcesProp = GetLayerInputSourcesProperty(layerIndex);
            if (inputSourcesProp == null) return;

            IReadOnlyList<string> candidates = CollectLayerSourceCandidates();
            List<string> declared = ReadDeclaredSourceIds(inputSourcesProp);
            int onCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (declared.Contains(candidates[i])) onCount++;
            }

            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Nothing"), declared.Count == 0,
                () => ApplyLayerSourcesSelection(field, warning, layerIndex, null));
            menu.AddItem(new GUIContent("Everything"), candidates.Count > 0 && onCount == candidates.Count,
                () => ApplyLayerSourcesSelection(field, warning, layerIndex, candidates));
            if (candidates.Count > 0) menu.AddSeparator(string.Empty);
            if (candidates.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("選べるソースがありません（Adapter Binding を追加してください）"));
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                string id = candidates[i];
                bool isOn = declared.Contains(id);
                // '/' はメニューの階層区切りになるので見た目の近い文字に置き換える。
                menu.AddItem(new GUIContent(id.Replace('/', '∕')), isOn, () =>
                {
                    serializedObject.Update();
                    var p = GetLayerInputSourcesProperty(layerIndex);
                    if (p == null) return;
                    SetLayerSourcePresence(p, id, !isOn);
                    serializedObject.ApplyModifiedProperties();
                    RefreshLayerSourcesField(field, warning, layerIndex);
                });
            }

            var input = field.Q(className: "unity-base-popup-field__input") ?? field;
            menu.DropDown(input.worldBound);
        }

        /// <summary>
        /// Nothing（<paramref name="ids"/> = null）なら全部外し、Everything なら候補を全部入れる。候補に無い既存値は Everything では残す。
        /// </summary>
        private void ApplyLayerSourcesSelection(DropdownField field, HelpBox warning, int layerIndex, IReadOnlyList<string> ids)
        {
            serializedObject.Update();
            var p = GetLayerInputSourcesProperty(layerIndex);
            if (p == null) return;
            if (ids == null)
            {
                p.ClearArray();
            }
            else
            {
                for (int i = 0; i < ids.Count; i++) SetLayerSourcePresence(p, ids[i], true);
            }
            serializedObject.ApplyModifiedProperties();
            RefreshLayerSourcesField(field, warning, layerIndex);
        }

        // inputSources に id の宣言を入れる（present=true、末尾に options 無しで追加）／取り除く（false）。重複は作らない。
        private static void SetLayerSourcePresence(SerializedProperty inputSourcesProp, string id, bool present)
        {
            for (int i = inputSourcesProp.arraySize - 1; i >= 0; i--)
            {
                var element = inputSourcesProp.GetArrayElementAtIndex(i);
                if (!string.Equals(element.FindPropertyRelative("id")?.stringValue, id, StringComparison.Ordinal)) continue;
                if (present) return;
                inputSourcesProp.DeleteArrayElementAtIndex(i);
            }

            if (!present) return;
            int index = inputSourcesProp.arraySize;
            inputSourcesProp.InsertArrayElementAtIndex(index);
            var added = inputSourcesProp.GetArrayElementAtIndex(index);
            var idProp = added.FindPropertyRelative("id");
            if (idProp != null) idProp.stringValue = id;
            var optionsProp = added.FindPropertyRelative("optionsJson");
            if (optionsProp != null) optionsProp.stringValue = string.Empty;
        }

        private static bool ContainsOrdinal(IReadOnlyList<string> list, string value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static string GetExclusionModeDescription(ExclusionMode mode)
        {
            switch (mode)
            {
                case ExclusionMode.LastWins:
                    return "後勝ち: 同レイヤー内で別の表情がトリガされると、現在の表情から新しい表情へ遷移時間でクロスフェードします。";
                case ExclusionMode.Blend:
                    return "ブレンド: 同レイヤー内で同時にアクティブな表情のウェイトを加算し、最終値を 0〜1 にクランプします。";
                default:
                    return string.Empty;
            }
        }

        private void RebuildLayerOverrideMaskFieldInto(VisualElement container, int layerIndex)
        {
            var layerProp = _layersProperty.GetArrayElementAtIndex(layerIndex);
            var maskProp = layerProp.FindPropertyRelative("layerOverrideMask");
            if (maskProp == null) return;

            var maskField = new MaskField("上書きするレイヤー");
            var orderedNames = new List<string>(_layerNameChoices);
            maskField.choices = orderedNames;
            int maskValue = ReadMaskValueFromSerializedList(maskProp, orderedNames);
            maskField.SetValueWithoutNotify(maskValue);
            maskField.RegisterValueChangedCallback(evt =>
            {
                serializedObject.Update();
                var p = _layersProperty.GetArrayElementAtIndex(layerIndex).FindPropertyRelative("layerOverrideMask");
                if (p != null)
                {
                    WriteMaskValueToSerializedList(p, evt.newValue, orderedNames);
                    serializedObject.ApplyModifiedProperties();
                    UpdateValidation();
                }
            });
            container.Add(maskField);
        }

        private void RemoveLayer(int layerIndex)
        {
            if (!EditorUtility.DisplayDialog(
                "レイヤーを削除", "このレイヤーと、所属する全表情を削除します。よろしいですか？", "削除", "キャンセル"))
            {
                return;
            }

            serializedObject.Update();
            if (layerIndex < 0 || layerIndex >= _layersProperty.arraySize) return;

            int undoGroup = BeginUndoGroup("Remove Layer with Expressions");
            string layerName = string.Empty;
            var layerProp = _layersProperty.GetArrayElementAtIndex(layerIndex);
            var nameProp = layerProp.FindPropertyRelative("name");
            if (nameProp != null) layerName = nameProp.stringValue ?? string.Empty;

            // 所属する表情を削除
            for (int i = _expressionsProperty.arraySize - 1; i >= 0; i--)
            {
                var exprElem = _expressionsProperty.GetArrayElementAtIndex(i);
                var exprLayerProp = exprElem.FindPropertyRelative("layer");
                if (exprLayerProp != null
                    && string.Equals(exprLayerProp.stringValue, layerName, StringComparison.Ordinal))
                {
                    var idProp = exprElem.FindPropertyRelative("id");
                    if (idProp != null)
                    {
                    }
                    _expressionsProperty.DeleteArrayElementAtIndex(i);
                }
            }

            _layersProperty.DeleteArrayElementAtIndex(layerIndex);
            ApplyModifiedPropertiesAndCollapseUndo(undoGroup);

            RefreshLayerNameChoices();
            RebuildLayersUI();
            RebuildExpressionLibraryUI();
            UpdateValidation();
        }

        private void AddExpressionForLayer(string layerName)
        {
            serializedObject.Update();
            int newIndex = _expressionsProperty.arraySize;
            _expressionsProperty.InsertArrayElementAtIndex(newIndex);
            var entryProp = _expressionsProperty.GetArrayElementAtIndex(newIndex);

            var idProp = entryProp.FindPropertyRelative("id");
            var nameProp = entryProp.FindPropertyRelative("name");
            var layerProp = entryProp.FindPropertyRelative("layer");

            string newId = Guid.NewGuid().ToString("N");
            if (idProp != null) idProp.stringValue = newId;
            if (nameProp != null) nameProp.stringValue = "新規表情";
            if (layerProp != null) layerProp.stringValue = layerName ?? string.Empty;

            serializedObject.ApplyModifiedProperties();

            RebuildLayersUI();
            RebuildExpressionLibraryUI();
            RebuildExpressionIdMapping();
            UpdateValidation();
        }

        private void ChangeExpressionLayer(int exprIndex, string layerName)
        {
            if (_expressionsProperty == null) return;

            serializedObject.Update();
            if (exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return;

            var entryProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex);
            var layerProp = entryProp.FindPropertyRelative("layer");
            if (layerProp == null) return;

            string nextLayer = layerName ?? string.Empty;
            if (string.Equals(layerProp.stringValue, nextLayer, StringComparison.Ordinal)) return;

            int undoGroup = BeginUndoGroup("Change Expression Layer");
            layerProp.stringValue = nextLayer;
            ApplyModifiedPropertiesAndCollapseUndo(undoGroup);

            RebuildLayersUI();
            RebuildExpressionLibraryUI();
            RebuildExpressionIdMapping();
            UpdateValidation();
        }

        // ====================================================================
        // Expression 行
        // ====================================================================

        private VisualElement BuildExpressionRow(int exprIndex)
        {
            var entryProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex);
            var idProp = entryProp.FindPropertyRelative("id");
            var nameProp = entryProp.FindPropertyRelative("name");
            var layerProp = entryProp.FindPropertyRelative("layer");
            var transitionDurationProp = entryProp.FindPropertyRelative("transitionDuration");

            // Id 自動採番
            if (idProp != null && string.IsNullOrEmpty(idProp.stringValue))
            {
                idProp.stringValue = Guid.NewGuid().ToString("N");
                serializedObject.ApplyModifiedProperties();
                serializedObject.Update();
            }

            // 行全体を Foldout にする。見出し (Foldout のトグル) に名前と右端の × ボタンを置き、
            // Alt を押しながら開閉すると中の折りたたみもすべて開閉する (Hierarchy と同じ操作)。
            string expressionKey = GetExpressionIdAt(exprIndex);
            var row = new Foldout
            {
                name = ExpressionRowFoldoutName,
            };
            row.AddToClassList(ExpressionRowClass);
            PersistFoldoutOpenState(row, $"expression.{expressionKey}.row", defaultOpen: true);
            EnableAltRecursiveToggle(row);
            BuildExpressionNameHeader(row, nameProp != null ? nameProp.stringValue : string.Empty, exprIndex);

            // 本体: サムネイル左・パラメータ右の横並び。狭い Inspector でも折り返さず、パラメータ側を縮める。
            var body = new VisualElement();
            body.style.flexDirection = FlexDirection.Row;
            body.style.flexWrap = Wrap.NoWrap;
            body.style.alignItems = Align.FlexStart;
            body.style.marginBottom = 4;

            var thumbnailView = new ExpressionThumbnailView();
            thumbnailView.style.marginRight = 8;
            thumbnailView.style.marginBottom = 4;
            thumbnailView.style.flexShrink = 0f;
            body.Add(thumbnailView);
            var clipPropForThumbnail = entryProp.FindPropertyRelative("animationClip");
            BindExpressionThumbnail(
                thumbnailView,
                clipPropForThumbnail != null ? clipPropForThumbnail.objectReferenceValue as AnimationClip : null);

            var parameters = new VisualElement();
            parameters.style.flexDirection = FlexDirection.Column;
            parameters.style.flexGrow = 1f;
            parameters.style.flexShrink = 1f;
            parameters.style.flexBasis = 0f;
            parameters.style.minWidth = ExpressionRowParametersMinWidth;
            body.Add(parameters);

            row.Add(body);

            // パラメータは 名前 → Layer → AnimationClip → 遷移時間 の順に並べる。
            var nameField = new TextField("名前")
            {
                name = ExpressionRowNameFieldName,
            };
            if (nameProp != null)
            {
                nameField.SetValueWithoutNotify(nameProp.stringValue ?? string.Empty);
                nameField.RegisterValueChangedCallback(evt =>
                {
                    serializedObject.Update();
                    var p = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("name");
                    if (p != null)
                    {
                        p.stringValue = evt.newValue ?? string.Empty;
                        serializedObject.ApplyModifiedProperties();
                        RebuildExpressionIdMapping();
                    }
                });
            }
            parameters.Add(nameField);

            // Undo / Redo・clip 割り当て時の自動命名など、どの経路で name が変わってもヘッダと入力欄を追従させる。
            if (nameProp != null)
            {
                row.TrackPropertyValue(nameProp, p =>
                {
                    string current = p.stringValue ?? string.Empty;
                    SetExpressionNameHeaderText(row, current);
                    nameField.SetValueWithoutNotify(current);
                });
            }

            var layerDropdown = new ExpressionLayerDropdownField
            {
                label = "Layer",
                name = ExpressionRowLayerDropdownName,
            };
            if (layerProp != null)
            {
                string currentLayer = layerProp.stringValue ?? string.Empty;
                RegisterExpressionLayerDropdown(layerDropdown, currentLayer);
                layerDropdown.OnValueAssigned = value =>
                {
                    ChangeExpressionLayer(exprIndex, value ?? string.Empty);
                };
            }
            else
            {
                layerDropdown.SetEnabled(false);
            }
            parameters.Add(layerDropdown);

            // 詳細設定: 影響する SkinnedMeshRenderer・抑止する表情・リップシンクの口形の差し替えをまとめて折りたたむ。
            var details = new Foldout
            {
                name = ExpressionRowDetailsFoldoutName,
                text = "詳細設定",
            };
            details.style.marginTop = 2;
            PersistFoldoutOpenState(details, $"expression.{expressionKey}.details", defaultOpen: false);
            EnableAltRecursiveToggle(details);

            // GazeConfig は専用セクションで opt-in 編集するため、Expression 行では共通 clip のみ表示する。
            // clip 欄はパラメータ列、影響する SkinnedMeshRenderer の一覧は詳細設定に置く。
            BuildAnimationClipFields(row, parameters, details, exprIndex);

            var transitionDurationField = new Slider("遷移時間 (秒)", 0f, 1f)
            {
                name = ExpressionRowTransitionDurationFieldName,
                showInputField = true,
            };
            if (transitionDurationProp != null)
            {
                transitionDurationField.BindProperty(transitionDurationProp);
            }
            parameters.Add(transitionDurationField);

            details.Add(BuildSuppressedExpressionsField(exprIndex));

            details.Add(BuildPhonemeOverridesSection(exprIndex));

            details.Add(BuildOverlayOverridesSection(exprIndex));
            row.Add(details);

            // Validation
            var validationHelp = new HelpBox(string.Empty, HelpBoxMessageType.Warning)
            {
                name = ExpressionRowValidationHelpName,
            };
            validationHelp.style.fontSize = HelpBoxFontSize;
            validationHelp.style.display = DisplayStyle.None;
            row.Add(validationHelp);

            UpdateRowValidation(row, exprIndex);

            ApplyVariantLocksToExpressionRow(row, exprIndex);
            return row;
        }

        /// <summary>
        /// 抑止リスト (HID-531) の編集欄。LayerMask と同じく、ドロップダウンのメニュー (Nothing / Everything / 各表情) で
        /// <c>suppressedExpressions</c> を選ぶ。この表情がアクティブな間、選んだ表情はどの入力から出ても止まる。
        /// </summary>
        /// <remarks>
        /// MaskField は 32 項目までしか扱えないため、表情数に上限の無いメニューを自前で開く。
        /// </remarks>
        private VisualElement BuildSuppressedExpressionsField(int exprIndex)
        {
            var field = new DropdownField("抑止する表情")
            {
                name = ExpressionRowSuppressedFieldName,
                tooltip = "この表情がアクティブな間、選んだ表情の出力を止めます（Normal / Analog / Overlay のどの入力から出ても止まる）。"
                    + " 止める強さはこの表情の適用度に比例します。",
            };
            field.style.marginTop = 4;
            RefreshSuppressedExpressionsFieldText(field, exprIndex);

            // 既定のドロップダウン (単一選択) は開かず、チェック付きのメニューを開く。
            field.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                evt.StopImmediatePropagation();
                ShowSuppressedExpressionsMenu(field, exprIndex);
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationSubmitEvent>(evt =>
            {
                evt.StopImmediatePropagation();
                ShowSuppressedExpressionsMenu(field, exprIndex);
            }, TrickleDown.TrickleDown);
            return field;
        }

        /// <summary>抑止候補 (自分以外で id のある表情) の (id, 表示名) を表情リストの順で返す。</summary>
        private List<(string id, string label)> CollectSuppressionCandidates(int exprIndex)
        {
            var result = new List<(string id, string label)>();
            if (_expressionsProperty == null || exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return result;
            string selfId = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("id")?.stringValue;
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                if (i == exprIndex) continue;
                var other = _expressionsProperty.GetArrayElementAtIndex(i);
                string otherId = other.FindPropertyRelative("id")?.stringValue;
                if (string.IsNullOrEmpty(otherId) || string.Equals(otherId, selfId, StringComparison.Ordinal)) continue;
                string otherName = other.FindPropertyRelative("name")?.stringValue;
                result.Add((otherId, string.IsNullOrEmpty(otherName) ? ExpressionRowNameHeaderEmptyText : otherName));
            }
            return result;
        }

        private void RefreshSuppressedExpressionsFieldText(DropdownField field, int exprIndex)
        {
            if (field == null || _expressionsProperty == null || exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return;
            var listProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("suppressedExpressions");
            var candidates = CollectSuppressionCandidates(exprIndex);
            var selected = new List<string>();
            for (int i = 0; i < candidates.Count; i++)
            {
                if (listProp != null && ContainsString(listProp, candidates[i].id)) selected.Add(candidates[i].label);
            }

            field.SetValueWithoutNotify(FormatMaskSummary(selected, candidates.Count));
        }

        /// <summary>LayerMask と同じ見せ方: 0 件は Nothing、全件は Everything、それ以外は選んだ名前を並べる。</summary>
        internal static string FormatMaskSummary(IReadOnlyList<string> selectedLabels, int candidateCount)
        {
            if (selectedLabels == null || selectedLabels.Count == 0) return "Nothing";
            if (candidateCount > 0 && selectedLabels.Count >= candidateCount) return "Everything";
            return string.Join(", ", selectedLabels);
        }

        private void ShowSuppressedExpressionsMenu(DropdownField field, int exprIndex)
        {
            serializedObject.Update();
            if (_expressionsProperty == null || exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return;
            var listProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("suppressedExpressions");
            if (listProp == null) return;

            var candidates = CollectSuppressionCandidates(exprIndex);
            int onCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (ContainsString(listProp, candidates[i].id)) onCount++;
            }

            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Nothing"), onCount == 0, () => ApplySuppressedSelection(field, exprIndex, candidates, setAll: false));
            menu.AddItem(new GUIContent("Everything"), candidates.Count > 0 && onCount == candidates.Count,
                () => ApplySuppressedSelection(field, exprIndex, candidates, setAll: true));
            if (candidates.Count > 0) menu.AddSeparator(string.Empty);

            var usedLabels = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < candidates.Count; i++)
            {
                string id = candidates[i].id;
                // '/' はメニューの階層区切りになるので見た目の近い文字に置き換え、同名は id で区別する。
                string label = candidates[i].label.Replace('/', '∕');
                if (!usedLabels.Add(label))
                {
                    label = $"{label} ({id})";
                    usedLabels.Add(label);
                }

                bool isOn = ContainsString(listProp, id);
                menu.AddItem(new GUIContent(label), isOn, () =>
                {
                    serializedObject.Update();
                    var p = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("suppressedExpressions");
                    if (p == null) return;
                    SetStringPresence(p, id, !isOn);
                    serializedObject.ApplyModifiedProperties();
                    RefreshSuppressedExpressionsFieldText(field, exprIndex);
                });
            }

            var input = field.Q(className: "unity-base-popup-field__input") ?? field;
            menu.DropDown(input.worldBound);
        }

        private void ApplySuppressedSelection(DropdownField field, int exprIndex, List<(string id, string label)> candidates, bool setAll)
        {
            serializedObject.Update();
            var p = _expressionsProperty.GetArrayElementAtIndex(exprIndex).FindPropertyRelative("suppressedExpressions");
            if (p == null) return;
            if (setAll)
            {
                for (int i = 0; i < candidates.Count; i++) SetStringPresence(p, candidates[i].id, true);
            }
            else
            {
                p.ClearArray();
            }
            serializedObject.ApplyModifiedProperties();
            RefreshSuppressedExpressionsFieldText(field, exprIndex);
        }

        private static bool ContainsString(SerializedProperty listProp, string value)
        {
            for (int i = 0; i < listProp.arraySize; i++)
            {
                if (string.Equals(listProp.GetArrayElementAtIndex(i).stringValue, value, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // listProp に value を入れる（present=true）／取り除く（false）。重複は作らない。
        private static void SetStringPresence(SerializedProperty listProp, string value, bool present)
        {
            for (int i = listProp.arraySize - 1; i >= 0; i--)
            {
                if (string.Equals(listProp.GetArrayElementAtIndex(i).stringValue, value, StringComparison.Ordinal))
                {
                    if (present)
                    {
                        return;
                    }
                    listProp.DeleteArrayElementAtIndex(i);
                }
            }

            if (present)
            {
                int index = listProp.arraySize;
                listProp.InsertArrayElementAtIndex(index);
                listProp.GetArrayElementAtIndex(index).stringValue = value;
            }
        }

        /// <summary>
        /// Expression 行 (Foldout) の見出しを作る。背景色付きの見出しに名前を大きめの文字で出し、右端に × (削除) ボタンを置く。
        /// 配色と文字の大きさは共通 USS の <c>facial-control-expression-row-name-header</c> で Light / Dark 両テーマ向けに定義する。
        /// </summary>
        private void BuildExpressionNameHeader(Foldout row, string expressionName, int exprIndex)
        {
            var toggle = row.Q<Toggle>(className: Foldout.toggleUssClassName);
            if (toggle == null) return;
            toggle.AddToClassList(ExpressionRowNameHeaderClass);

            var text = toggle.Q<Label>(className: Foldout.textUssClassName);
            if (text != null)
            {
                // 名前に含まれる <...> をリッチテキストとして解釈せず、入力欄と同じ文字列を表示する
                text.enableRichText = false;
                text.AddToClassList(ExpressionRowNameHeaderLabelClass);
            }

            var removeButton = new Button(() => RemoveExpression(exprIndex))
            {
                name = ExpressionRowRemoveButtonName,
                text = "×",
                tooltip = "この Expression を削除",
            };
            removeButton.AddToClassList(ExpressionRowRemoveButtonClass);
            // ボタンの押下で見出しの開閉が起きないようにする。
            removeButton.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            removeButton.RegisterCallback<PointerUpEvent>(evt => evt.StopPropagation());
            removeButton.RegisterCallback<ClickEvent>(evt => evt.StopPropagation());
            toggle.Add(removeButton);

            SetExpressionNameHeaderText(row, expressionName);
        }

        private static void SetExpressionNameHeaderText(Foldout row, string expressionName)
        {
            row.text = string.IsNullOrEmpty(expressionName) ? ExpressionRowNameHeaderEmptyText : expressionName;
        }

        /// <summary>
        /// Hierarchy と同じく、Alt を押しながら <paramref name="foldout"/> を開閉したら、中の Foldout もすべて同じ状態にする。
        /// </summary>
        private static void EnableAltRecursiveToggle(Foldout foldout)
        {
            var toggle = foldout.Q<Toggle>(className: Foldout.toggleUssClassName);
            if (toggle == null) return;

            bool altHeld = false;
            toggle.RegisterCallback<PointerDownEvent>(evt => altHeld = evt.altKey, TrickleDown.TrickleDown);
            toggle.RegisterCallback<PointerUpEvent>(evt => altHeld = evt.altKey, TrickleDown.TrickleDown);
            toggle.RegisterCallback<KeyDownEvent>(evt => altHeld = evt.altKey, TrickleDown.TrickleDown);
            foldout.RegisterValueChangedCallback(evt =>
            {
                // 子 Foldout・内側の Toggle の ChangeEvent<bool> も bubble してくるので、自分の開閉だけを見る。
                if (evt.target != foldout) return;
                bool recursive = altHeld;
                altHeld = false;
                if (recursive)
                {
                    SetFoldoutTreeOpen(foldout, evt.newValue);
                }
            });
        }

        /// <summary><paramref name="root"/> の中の Foldout をすべて開く / 閉じる (<paramref name="root"/> 自身は変えない)。</summary>
        internal static void SetFoldoutTreeOpen(VisualElement root, bool open)
        {
            if (root == null) return;
            root.Query<Foldout>().ForEach(f =>
            {
                if (f != root) f.value = open;
            });
        }

        private void BindExpressionThumbnail(ExpressionThumbnailView view, AnimationClip clip)
        {
            if (view == null) return;

            var service = EnsureThumbnailService();
            if (service == null)
            {
                view.ShowStatus(ExpressionThumbnailView.FailedMessage);
                return;
            }

            service.Bind(view, GetReferenceModel(), clip);
        }

        /// <summary>
        /// リップシンクの口形の差し替え (HID-533) の編集欄。「この表情の間は音素 X の口形を表情 Y にする」を行で並べる。
        /// </summary>
        /// <remarks>
        /// 音素 id は uLipSync の Profile で付けた名前（A / I / U / E / O 等。大文字小文字を区別しない）を自由入力する。
        /// 差し替え先は表情リストから選ぶ（自分自身は選べない）。
        /// </remarks>
        private VisualElement BuildPhonemeOverridesSection(int exprIndex)
        {
            var foldout = new Foldout
            {
                name = ExpressionPhonemeOverridesFoldoutName,
                text = "リップシンクの口形の差し替え",
                tooltip = "この表情がアクティブな間だけ、指定した音素の口形を別の表情に差し替えます。"
                    + " 差し替えない音素は、リップシンク binding の音素ごとの既定の口形のままです。",
            };
            foldout.style.marginTop = 4;
            string expressionKey = GetExpressionIdAt(exprIndex);
            PersistFoldoutOpenState(foldout, $"expression.{expressionKey}.phoneme-overrides", defaultOpen: false);

            var rows = new VisualElement();
            foldout.Add(rows);
            RebuildPhonemeOverrideRows(rows, exprIndex);

            var addButton = new Button(() =>
            {
                serializedObject.Update();
                var listProp = GetPhonemeOverridesProperty(exprIndex);
                if (listProp == null) return;
                int undoGroup = BeginUndoGroup("Add Phoneme Override");
                int newIndex = listProp.arraySize;
                listProp.InsertArrayElementAtIndex(newIndex);
                var element = listProp.GetArrayElementAtIndex(newIndex);
                // InsertArrayElementAtIndex は直前の要素を複製するため、新しい行は空にする。
                var phonemeProp = element.FindPropertyRelative(nameof(PhonemeOverrideSerializable.phoneme));
                if (phonemeProp != null) phonemeProp.stringValue = string.Empty;
                var targetProp = element.FindPropertyRelative(nameof(PhonemeOverrideSerializable.expressionId));
                if (targetProp != null) targetProp.stringValue = string.Empty;
                ApplyModifiedPropertiesAndCollapseUndo(undoGroup);
                RebuildPhonemeOverrideRows(rows, exprIndex);
            })
            {
                name = ExpressionPhonemeOverrideAddButtonName,
                text = "+ 差し替えを追加",
            };
            addButton.AddToClassList(FacialControlStyles.ActionButton);
            addButton.style.alignSelf = Align.FlexStart;
            addButton.style.marginTop = 2;
            foldout.Add(addButton);
            return foldout;
        }

        private SerializedProperty GetPhonemeOverridesProperty(int exprIndex)
        {
            if (_expressionsProperty == null || exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return null;
            return _expressionsProperty.GetArrayElementAtIndex(exprIndex)
                .FindPropertyRelative(nameof(ExpressionSerializable.phonemeOverrides));
        }

        private void RebuildPhonemeOverrideRows(VisualElement rows, int exprIndex)
        {
            rows.Clear();
            var listProp = GetPhonemeOverridesProperty(exprIndex);
            if (listProp == null)
            {
                rows.Add(MakeHelpBox("phonemeOverrides の保存先が見つかりません。", HelpBoxMessageType.Warning));
                return;
            }

            if (listProp.arraySize == 0)
            {
                var empty = new Label("差し替えはありません。");
                empty.style.unityFontStyleAndWeight = FontStyle.Italic;
                rows.Add(empty);
                return;
            }

            var candidates = CollectSuppressionCandidates(exprIndex);
            for (int i = 0; i < listProp.arraySize; i++)
            {
                rows.Add(BuildPhonemeOverrideRow(rows, exprIndex, i, listProp.GetArrayElementAtIndex(i), candidates));
            }
        }

        private VisualElement BuildPhonemeOverrideRow(
            VisualElement rows,
            int exprIndex,
            int entryIndex,
            SerializedProperty entryProp,
            List<(string id, string label)> candidates)
        {
            var line = new VisualElement { name = ExpressionPhonemeOverrideRowName };
            line.style.flexDirection = FlexDirection.Row;
            line.style.alignItems = Align.Center;

            string phoneme = ReadStringProperty(entryProp, nameof(PhonemeOverrideSerializable.phoneme));
            string targetId = ReadStringProperty(entryProp, nameof(PhonemeOverrideSerializable.expressionId));

            var phonemeField = new TextField
            {
                name = ExpressionPhonemeOverridePhonemeFieldName,
                tooltip = "音素 id（uLipSync の Profile で付けた名前。例: A / I / U / E / O）",
            };
            phonemeField.style.width = 60;
            phonemeField.style.flexShrink = 0;
            phonemeField.SetValueWithoutNotify(phoneme);
            phonemeField.RegisterValueChangedCallback(evt =>
            {
                WritePhonemeOverrideField(exprIndex, entryIndex, nameof(PhonemeOverrideSerializable.phoneme), evt.newValue);
            });
            line.Add(phonemeField);

            var arrow = new Label("→");
            arrow.style.marginLeft = 4;
            arrow.style.marginRight = 4;
            line.Add(arrow);

            var labels = new List<string>(candidates.Count + 1);
            int selected = -1;
            for (int c = 0; c < candidates.Count; c++)
            {
                labels.Add(MakeUniqueChoiceLabel(labels, candidates[c].label, candidates[c].id));
                if (string.Equals(candidates[c].id, targetId, StringComparison.Ordinal)) selected = c;
            }

            string missingLabel = null;
            if (selected < 0 && !string.IsNullOrEmpty(targetId))
            {
                missingLabel = $"{targetId} (見つかりません)";
                labels.Add(missingLabel);
            }

            var targetDropdown = new DropdownField(labels, -1)
            {
                name = ExpressionPhonemeOverrideExpressionDropdownName,
                tooltip = "差し替え先の口形を持つ表情",
            };
            targetDropdown.style.flexGrow = 1f;
            targetDropdown.style.flexShrink = 1f;
            targetDropdown.SetValueWithoutNotify(selected >= 0 ? labels[selected] : (missingLabel ?? "(未選択)"));
            targetDropdown.RegisterValueChangedCallback(evt =>
            {
                int index = labels.IndexOf(evt.newValue);
                if (index < 0 || index >= candidates.Count) return;
                WritePhonemeOverrideField(exprIndex, entryIndex, nameof(PhonemeOverrideSerializable.expressionId), candidates[index].id);
            });
            line.Add(targetDropdown);

            var removeButton = new Button(() =>
            {
                serializedObject.Update();
                var listProp = GetPhonemeOverridesProperty(exprIndex);
                if (listProp == null || entryIndex < 0 || entryIndex >= listProp.arraySize) return;
                int undoGroup = BeginUndoGroup("Remove Phoneme Override");
                listProp.DeleteArrayElementAtIndex(entryIndex);
                ApplyModifiedPropertiesAndCollapseUndo(undoGroup);
                RebuildPhonemeOverrideRows(rows, exprIndex);
            })
            {
                name = ExpressionPhonemeOverrideRemoveButtonName,
                text = "×",
                tooltip = "この差し替えを削除",
            };
            removeButton.style.flexShrink = 0;
            line.Add(removeButton);
            return line;
        }

        private void WritePhonemeOverrideField(int exprIndex, int entryIndex, string fieldName, string value)
        {
            serializedObject.Update();
            var listProp = GetPhonemeOverridesProperty(exprIndex);
            if (listProp == null || entryIndex < 0 || entryIndex >= listProp.arraySize) return;
            var p = listProp.GetArrayElementAtIndex(entryIndex).FindPropertyRelative(fieldName);
            if (p == null) return;
            p.stringValue = value ?? string.Empty;
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>
        /// 「Overlay の差し替え」欄（HID-544）。この表情の間だけ、InputSystem の Overlay 行で重ねる Expression を
        /// 別の Expression に差し替える対応表を編集する。どちらの Expression も表情リストから選ぶ（自分自身は選べない）。
        /// </summary>
        private VisualElement BuildOverlayOverridesSection(int exprIndex)
        {
            var foldout = new Foldout
            {
                name = ExpressionOverlayOverridesFoldoutName,
                text = "Overlay の差し替え",
                tooltip = "この表情がアクティブな間だけ、InputSystem の Overlay 行で重ねる表情を別の表情に差し替えます。"
                    + " 例: ジト目の間は、まばたき（Blink）をジト目用のまばたきにする。重ねる強さは Overlay 行の入力値のままです。",
            };
            foldout.style.marginTop = 4;
            string expressionKey = GetExpressionIdAt(exprIndex);
            PersistFoldoutOpenState(foldout, $"expression.{expressionKey}.overlay-overrides", defaultOpen: false);

            var rows = new VisualElement();
            foldout.Add(rows);
            RebuildOverlayOverrideRows(rows, exprIndex);

            var addButton = new Button(() =>
            {
                serializedObject.Update();
                var listProp = GetOverlayOverridesProperty(exprIndex);
                if (listProp == null) return;
                int undoGroup = BeginUndoGroup("Add Overlay Override");
                int newIndex = listProp.arraySize;
                listProp.InsertArrayElementAtIndex(newIndex);
                var element = listProp.GetArrayElementAtIndex(newIndex);
                // InsertArrayElementAtIndex は直前の要素を複製するため、新しい行は空にする。
                var overlayProp = element.FindPropertyRelative(nameof(OverlayOverrideSerializable.overlayExpressionId));
                if (overlayProp != null) overlayProp.stringValue = string.Empty;
                var targetProp = element.FindPropertyRelative(nameof(OverlayOverrideSerializable.expressionId));
                if (targetProp != null) targetProp.stringValue = string.Empty;
                ApplyModifiedPropertiesAndCollapseUndo(undoGroup);
                RebuildOverlayOverrideRows(rows, exprIndex);
            })
            {
                name = ExpressionOverlayOverrideAddButtonName,
                text = "+ 差し替えを追加",
            };
            addButton.AddToClassList(FacialControlStyles.ActionButton);
            addButton.style.alignSelf = Align.FlexStart;
            addButton.style.marginTop = 2;
            foldout.Add(addButton);
            return foldout;
        }

        private SerializedProperty GetOverlayOverridesProperty(int exprIndex)
        {
            if (_expressionsProperty == null || exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return null;
            return _expressionsProperty.GetArrayElementAtIndex(exprIndex)
                .FindPropertyRelative(nameof(ExpressionSerializable.overlayOverrides));
        }

        private void RebuildOverlayOverrideRows(VisualElement rows, int exprIndex)
        {
            rows.Clear();
            var listProp = GetOverlayOverridesProperty(exprIndex);
            if (listProp == null)
            {
                rows.Add(MakeHelpBox("overlayOverrides の保存先が見つかりません。", HelpBoxMessageType.Warning));
                return;
            }

            if (listProp.arraySize == 0)
            {
                var empty = new Label("差し替えはありません。");
                empty.style.unityFontStyleAndWeight = FontStyle.Italic;
                rows.Add(empty);
                return;
            }

            var candidates = CollectSuppressionCandidates(exprIndex);
            for (int i = 0; i < listProp.arraySize; i++)
            {
                rows.Add(BuildOverlayOverrideRow(rows, exprIndex, i, listProp.GetArrayElementAtIndex(i), candidates));
            }
        }

        private VisualElement BuildOverlayOverrideRow(
            VisualElement rows,
            int exprIndex,
            int entryIndex,
            SerializedProperty entryProp,
            List<(string id, string label)> candidates)
        {
            var line = new VisualElement { name = ExpressionOverlayOverrideRowName };
            line.style.flexDirection = FlexDirection.Row;
            line.style.alignItems = Align.Center;

            string overlayId = ReadStringProperty(entryProp, nameof(OverlayOverrideSerializable.overlayExpressionId));
            string targetId = ReadStringProperty(entryProp, nameof(OverlayOverrideSerializable.expressionId));

            line.Add(BuildExpressionChoiceDropdown(
                ExpressionOverlayOverrideOverlayDropdownName,
                "Overlay 行で重ねる表情（差し替え元）",
                candidates,
                overlayId,
                id => WriteOverlayOverrideField(exprIndex, entryIndex, nameof(OverlayOverrideSerializable.overlayExpressionId), id)));

            var arrow = new Label("→");
            arrow.style.marginLeft = 4;
            arrow.style.marginRight = 4;
            line.Add(arrow);

            line.Add(BuildExpressionChoiceDropdown(
                ExpressionOverlayOverrideExpressionDropdownName,
                "差し替え先の表情",
                candidates,
                targetId,
                id => WriteOverlayOverrideField(exprIndex, entryIndex, nameof(OverlayOverrideSerializable.expressionId), id)));

            var removeButton = new Button(() =>
            {
                serializedObject.Update();
                var listProp = GetOverlayOverridesProperty(exprIndex);
                if (listProp == null || entryIndex < 0 || entryIndex >= listProp.arraySize) return;
                int undoGroup = BeginUndoGroup("Remove Overlay Override");
                listProp.DeleteArrayElementAtIndex(entryIndex);
                ApplyModifiedPropertiesAndCollapseUndo(undoGroup);
                RebuildOverlayOverrideRows(rows, exprIndex);
            })
            {
                name = ExpressionOverlayOverrideRemoveButtonName,
                text = "×",
                tooltip = "この差し替えを削除",
            };
            removeButton.style.flexShrink = 0;
            line.Add(removeButton);
            return line;
        }

        // 表情リストから 1 つ選ぶドロップダウン。今の id が候補に無ければ「(見つかりません)」として残す。
        private static DropdownField BuildExpressionChoiceDropdown(
            string name,
            string tooltip,
            List<(string id, string label)> candidates,
            string currentId,
            Action<string> onSelected)
        {
            var labels = new List<string>(candidates.Count + 1);
            int selected = -1;
            for (int c = 0; c < candidates.Count; c++)
            {
                labels.Add(MakeUniqueChoiceLabel(labels, candidates[c].label, candidates[c].id));
                if (string.Equals(candidates[c].id, currentId, StringComparison.Ordinal)) selected = c;
            }

            string missingLabel = null;
            if (selected < 0 && !string.IsNullOrEmpty(currentId))
            {
                missingLabel = $"{currentId} (見つかりません)";
                labels.Add(missingLabel);
            }

            var dropdown = new DropdownField(labels, -1)
            {
                name = name,
                tooltip = tooltip,
            };
            dropdown.style.flexGrow = 1f;
            dropdown.style.flexShrink = 1f;
            dropdown.style.flexBasis = 0f;
            dropdown.SetValueWithoutNotify(selected >= 0 ? labels[selected] : (missingLabel ?? "(未選択)"));
            dropdown.RegisterValueChangedCallback(evt =>
            {
                int index = labels.IndexOf(evt.newValue);
                if (index < 0 || index >= candidates.Count) return;
                onSelected(candidates[index].id);
            });
            return dropdown;
        }

        private void WriteOverlayOverrideField(int exprIndex, int entryIndex, string fieldName, string value)
        {
            serializedObject.Update();
            var listProp = GetOverlayOverridesProperty(exprIndex);
            if (listProp == null || entryIndex < 0 || entryIndex >= listProp.arraySize) return;
            var p = listProp.GetArrayElementAtIndex(entryIndex).FindPropertyRelative(fieldName);
            if (p == null) return;
            p.stringValue = value ?? string.Empty;
            serializedObject.ApplyModifiedProperties();
        }

        private static string MakeUniqueChoiceLabel(List<string> existing, string label, string id)
        {
            // '/' は DropdownField のメニュー階層区切りになるので見た目の近い文字に置き換え、同名は id で区別する。
            string safe = (label ?? string.Empty).Replace('/', '∕');
            return existing.Contains(safe) ? $"{safe} ({id})" : safe;
        }

        private void BuildAnimationClipFields(VisualElement row, VisualElement fieldContainer, VisualElement summaryContainer, int exprIndex)
        {
            var entryProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex);
            var clipProp = entryProp.FindPropertyRelative("animationClip");

            var clipField = new ExpressionClipObjectField
            {
                name = ExpressionRowClipFieldName,
                label = "AnimationClip",
                objectType = typeof(AnimationClip),
                allowSceneObjects = false,
            };
            if (clipProp != null)
            {
                clipField.BindProperty(clipProp);
                clipField.RegisterCallback<ChangeEvent<UnityEngine.Object>>(evt =>
                {
                    OnClipChanged(exprIndex, evt.newValue as AnimationClip, row);
                });
                clipField.OnValueAssigned = newValue =>
                {
                    OnClipChanged(exprIndex, newValue as AnimationClip, row);
                };
                clipField.RefreshDisplayLabel();
            }
            fieldContainer.Add(clipField);

            var rendererSummary = new ListView
            {
                name = ExpressionRowRendererSummaryName,
                fixedItemHeight = 18f,
                showBorder = true,
                selectionType = SelectionType.None,
                showAddRemoveFooter = false,
                showFoldoutHeader = true,
                headerTitle = "影響する SkinnedMeshRenderer",
                reorderable = false,
            };
            rendererSummary.SetEnabled(false);
            rendererSummary.style.minHeight = 60f;
            summaryContainer.Add(rendererSummary);

            RefreshRendererSummary(row, clipProp != null ? clipProp.objectReferenceValue as AnimationClip : null);
        }

        private void RemoveExpression(int exprIndex)
        {
            serializedObject.Update();
            if (exprIndex < 0 || exprIndex >= _expressionsProperty.arraySize) return;

            var entryProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex);
            var idProp = entryProp.FindPropertyRelative("id");
            string id = idProp != null ? idProp.stringValue : string.Empty;

            int undoGroup = BeginUndoGroup("Remove Expression");
            _expressionsProperty.DeleteArrayElementAtIndex(exprIndex);
            ApplyModifiedPropertiesAndCollapseUndo(undoGroup);

            RebuildLayersUI();
            RebuildExpressionLibraryUI();
            RebuildExpressionIdMapping();
            UpdateValidation();
        }

        // ====================================================================
        // Section: 参照モデル（タブ外、常時表示）
        // ====================================================================

        private void BuildReferenceModelDirect(VisualElement root)
        {
#if UNITY_EDITOR
            if (_referenceModelProperty == null) return;

            var refModelField = new PropertyField(_referenceModelProperty, "参照モデル")
            {
                name = ReferenceModelDirectFieldName,
                tooltip = "BlendShape 名やボーン名の取得元となるモデル。"
                    + "AnimationClip の RendererPath 検証にも利用されます。",
            };
            refModelField.style.marginBottom = 6;
            root.Add(refModelField);
#endif
        }

        // ====================================================================
        // Section: デバッグ情報
        // ====================================================================

        private void BuildDebugSection(VisualElement root)
        {
            var foldout = MakeSectionFoldout(DebugFoldoutName, "状態", open: false);

            _debugSchemaVersionLabel = new Label();
            _debugSchemaVersionLabel.AddToClassList(FacialControlStyles.InfoLabel);
            foldout.Add(_debugSchemaVersionLabel);

            _debugLayerCountLabel = new Label();
            _debugLayerCountLabel.AddToClassList(FacialControlStyles.InfoLabel);
            foldout.Add(_debugLayerCountLabel);

            _debugExpressionCountLabel = new Label();
            _debugExpressionCountLabel.AddToClassList(FacialControlStyles.InfoLabel);
            foldout.Add(_debugExpressionCountLabel);

            _debugJsonPathLabel = new Label();
            _debugJsonPathLabel.AddToClassList(FacialControlStyles.InfoLabel);
            _debugJsonPathLabel.style.whiteSpace = WhiteSpace.Normal;
            foldout.Add(_debugJsonPathLabel);

            var mappingTitle = new Label("Expression ID マッピング")
            {
                name = DebugExpressionIdMappingTitleName,
            };
            mappingTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            mappingTitle.style.marginTop = 6;
            foldout.Add(mappingTitle);

            _debugExpressionIdMappingContainer = new VisualElement
            {
                name = DebugExpressionIdMappingName,
            };
            _debugExpressionIdMappingContainer.style.flexDirection = FlexDirection.Column;
            foldout.Add(_debugExpressionIdMappingContainer);

            RebuildExpressionIdMapping();

            root.Add(foldout);
        }

        private void UpdateDebugLabels()
        {
            var so = target as FacialCharacterProfileSO;
            if (so == null) return;

            if (_debugSchemaVersionLabel != null)
            {
                _debugSchemaVersionLabel.text = $"スキーマバージョン: {(string.IsNullOrEmpty(so.SchemaVersion) ? "(未設定)" : so.SchemaVersion)}";
            }
            if (_debugLayerCountLabel != null)
            {
                _debugLayerCountLabel.text = $"レイヤー数: {(so.Layers != null ? so.Layers.Count : 0)}";
            }
            if (_debugExpressionCountLabel != null)
            {
                _debugExpressionCountLabel.text = $"表情数: {(so.Expressions != null ? so.Expressions.Count : 0)}";
            }
            if (_debugJsonPathLabel != null)
            {
                var assetName = so.CharacterAssetName;
                var path = string.IsNullOrEmpty(assetName)
                    ? "(SO 名未設定)"
                    : Path.Combine(
                        UnityEngine.Application.streamingAssetsPath,
                        FacialCharacterProfileSO.StreamingAssetsRootFolder,
                        assetName,
                        FacialCharacterProfileSO.ProfileJsonFileName);
                _debugJsonPathLabel.text = $"JSON 出力先: {path}";
            }
        }

        private void RebuildExpressionIdMapping()
        {
            if (_debugExpressionIdMappingContainer == null) return;

            _debugExpressionIdMappingContainer.Clear();
            _debugExpressionIdMappingContainer.Add(BuildExpressionIdMappingHeaderRow());

            if (_expressionsProperty == null) return;

            serializedObject.Update();
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                var expr = _expressionsProperty.GetArrayElementAtIndex(i);
                _debugExpressionIdMappingContainer.Add(BuildExpressionIdMappingRow(expr));
            }
        }

        private VisualElement BuildExpressionIdMappingHeaderRow()
        {
            var row = BuildExpressionIdMappingRowContainer();
            row.Add(BuildExpressionIdMappingCell("name", null, bold: true));
            row.Add(BuildExpressionIdMappingCell("expressionId", null, bold: true));
            row.Add(BuildExpressionIdMappingCell("種別", null, bold: true));
            row.Add(BuildExpressionIdMappingCell("layer", null, bold: true));
            return row;
        }

        private VisualElement BuildExpressionIdMappingRow(SerializedProperty expr)
        {
            string kindLabel = "通常";

            var row = BuildExpressionIdMappingRowContainer();
            row.Add(BuildExpressionIdMappingCell(
                ReadStringProperty(expr, "name"),
                DebugExpressionIdMappingNameCellName));
            row.Add(BuildExpressionIdMappingCell(
                ReadStringProperty(expr, "id"),
                DebugExpressionIdMappingExpressionIdCellName));
            row.Add(BuildExpressionIdMappingCell(kindLabel, DebugExpressionIdMappingKindCellName));
            row.Add(BuildExpressionIdMappingCell(
                ReadStringProperty(expr, "layer"),
                DebugExpressionIdMappingLayerCellName));
            return row;
        }

        private static VisualElement BuildExpressionIdMappingRowContainer()
        {
            var row = new VisualElement
            {
                name = DebugExpressionIdMappingRowName,
            };
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.marginBottom = 2;
            return row;
        }

        private static Label BuildExpressionIdMappingCell(string text, string name, bool bold = false)
        {
            var label = new Label(text ?? string.Empty)
            {
                name = name,
            };
            label.style.minWidth = 96;
            label.style.flexGrow = 1f;
            label.style.whiteSpace = WhiteSpace.Normal;
            if (bold)
            {
                label.style.unityFontStyleAndWeight = FontStyle.Bold;
            }
            return label;
        }

        // ====================================================================
        // Validation
        // ====================================================================

        private void UpdateValidation()
        {
            if (_expressionsProperty == null) return;
            serializedObject.Update();

            var errors = new List<string>();

            // 重複 Id 検出
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                var elem = _expressionsProperty.GetArrayElementAtIndex(i);
                var idProp = elem.FindPropertyRelative("id");
                var id = idProp != null ? idProp.stringValue : string.Empty;
                if (string.IsNullOrEmpty(id)) continue;
                if (!seenIds.Add(id))
                {
                    errors.Add($"表情 ID '{id}' が重複しています。");
                }
            }

            // layerOverrideMask が空（= Nothing）はユーザーの明示的な選択として
            // 「このレイヤーは他レイヤーに何も上書きしない」と扱うため、警告にしない。

            // AnimationClip null タリー (通常表情のみ。目線操作は AnimationClip 任意)
            int nullClipCount = 0;
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                var elem = _expressionsProperty.GetArrayElementAtIndex(i);
                var clipP = elem.FindPropertyRelative("animationClip");
                if (clipP != null && clipP.objectReferenceValue == null) nullClipCount++;
            }
            if (nullClipCount > 0)
            {
                errors.Add($"AnimationClip が未割当の通常表情が {nullClipCount} 件あります。");
            }

            if (_expressionsValidationHelp != null)
            {
                if (errors.Count == 0)
                {
                    _expressionsValidationHelp.text = string.Empty;
                    _expressionsValidationHelp.style.display = DisplayStyle.None;
                }
                else
                {
                    _expressionsValidationHelp.text = string.Join("\n", errors);
                    _expressionsValidationHelp.style.display = DisplayStyle.Flex;
                }
            }

            // 各行 validation
            if (_expressionLibraryContainer != null)
            {
                UpdateAllRowValidations();
            }
        }

        private void UpdateAllRowValidations()
        {
            if (_expressionLibraryContainer == null || _expressionsProperty == null) return;

            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                if (i < _expressionLibraryContainer.childCount)
                {
                    UpdateRowValidation(_expressionLibraryContainer[i], i);
                }
            }
        }

        private void UpdateRowValidation(VisualElement rowElement, int exprIndex)
        {
            if (rowElement == null || _expressionsProperty == null) return;
            var help = rowElement.Q<HelpBox>(ExpressionRowValidationHelpName);
            if (help == null) return;
            var entryProp = _expressionsProperty.GetArrayElementAtIndex(exprIndex);
            var clipProp = entryProp.FindPropertyRelative("animationClip");
            var messages = new List<string>();
            if (clipProp == null || clipProp.objectReferenceValue == null)
                messages.Add("AnimationClip が未割り当てです。");
            var mismatchMessage = BuildRendererPathMismatchMessage(clipProp != null ? clipProp.objectReferenceValue as AnimationClip : null);
            if (!string.IsNullOrEmpty(mismatchMessage)) messages.Add(mismatchMessage);
            help.text = string.Join("\n", messages);
            help.style.display = messages.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }
        private void OnClipChanged(int index, AnimationClip newClip, VisualElement rowElement)
        {
            if (_expressionsProperty == null
                || index < 0
                || index >= _expressionsProperty.arraySize)
            {
                return;
            }

            serializedObject.Update();
            var entryProp = _expressionsProperty.GetArrayElementAtIndex(index);
            var clipProp = entryProp.FindPropertyRelative("animationClip");
            var nameProp = entryProp.FindPropertyRelative("name");

            if (clipProp != null) clipProp.objectReferenceValue = newClip;

            if (newClip != null && nameProp != null && string.IsNullOrEmpty(nameProp.stringValue))
            {
                nameProp.stringValue = ResolveAnimationClipFileName(newClip);
            }
            serializedObject.ApplyModifiedProperties();

            RefreshRendererSummary(rowElement, newClip);
            if (rowElement != null)
            {
                BindExpressionThumbnail(rowElement.Q<ExpressionThumbnailView>(ExpressionThumbnailView.ElementName), newClip);

                var nameField = rowElement.Q<TextField>(ExpressionRowNameFieldName);
                if (nameField != null && nameProp != null)
                {
                    nameField.SetValueWithoutNotify(nameProp.stringValue ?? string.Empty);
                }
                var clipField = rowElement.Q<ExpressionClipObjectField>(ExpressionRowClipFieldName);
                if (clipField != null) clipField.RefreshDisplayLabel();

                UpdateRowValidation(rowElement, index);
            }
        }

        private static string ResolveAnimationClipFileName(AnimationClip clip)
        {
            if (clip == null) return string.Empty;
            var path = AssetDatabase.GetAssetPath(clip);
            if (!string.IsNullOrEmpty(path))
            {
                return Path.GetFileNameWithoutExtension(path);
            }
            return clip.name;
        }

        private void RefreshRendererSummary(VisualElement rowElement, AnimationClip clip)
        {
            if (rowElement == null) return;
            var summary = rowElement.Q<ListView>(ExpressionRowRendererSummaryName);
            if (summary == null) return;

            List<string> rendererPaths = new List<string>();
            if (clip != null && _sampler != null)
            {
                try
                {
                    var clipSummary = _sampler.SampleSummary(clip);
                    if (clipSummary.RendererPaths != null)
                    {
                        for (int i = 0; i < clipSummary.RendererPaths.Count; i++)
                        {
                            rendererPaths.Add(clipSummary.RendererPaths[i]);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"FacialCharacterProfileSOInspector: SampleSummary に失敗: {ex.Message}");
                }
            }
            summary.itemsSource = rendererPaths;
            summary.makeItem = () => new Label();
            summary.bindItem = (el, i) =>
            {
                if (el is Label label && i >= 0 && i < rendererPaths.Count)
                {
                    label.text = rendererPaths[i];
                }
            };
            summary.Rebuild();

            if (clip == null)
            {
                summary.headerTitle = "影響する SkinnedMeshRenderer (AnimationClip 未割当)";
            }
            else
            {
                summary.headerTitle = $"影響する SkinnedMeshRenderer ({rendererPaths.Count} 件)";
            }
        }

        // ====================================================================
        // 共通 ListView ビルダ（派生クラスからも利用）
        // ====================================================================

        protected ListView BuildArrayListView(
            SerializedProperty arrayProperty,
            float itemHeight,
            Func<VisualElement> makeItem,
            Action<VisualElement, int> bindItem)
        {
            var indexProxy = new List<int>();
            for (int i = 0; i < arrayProperty.arraySize; i++) indexProxy.Add(i);

            var listView = new ListView
            {
                fixedItemHeight = itemHeight,
                itemsSource = indexProxy,
                showAddRemoveFooter = true,
                showBorder = true,
                reorderable = true,
                reorderMode = ListViewReorderMode.Animated,
                selectionType = SelectionType.Single,
                showFoldoutHeader = false,
                makeItem = makeItem,
                bindItem = bindItem,
            };
            listView.style.marginTop = 4;
            listView.style.minHeight = 80f;

            listView.itemsAdded += indices =>
            {
                serializedObject.Update();
                int addCount = 0;
                foreach (var _ in indices) addCount++;
                arrayProperty.arraySize += addCount;
                serializedObject.ApplyModifiedProperties();
                RebuildIndexProxy(indexProxy, arrayProperty);
                listView.Rebuild();
            };
            listView.itemsRemoved += indices =>
            {
                serializedObject.Update();
                var sorted = new List<int>(indices);
                sorted.Sort();
                for (int i = sorted.Count - 1; i >= 0; i--)
                {
                    var removeIndex = sorted[i];
                    if (removeIndex >= 0 && removeIndex < arrayProperty.arraySize)
                    {
                        arrayProperty.DeleteArrayElementAtIndex(removeIndex);
                    }
                }
                serializedObject.ApplyModifiedProperties();
                RebuildIndexProxy(indexProxy, arrayProperty);
                listView.Rebuild();
            };

            return listView;
        }

        private static void RebuildIndexProxy(List<int> indexProxy, SerializedProperty arrayProperty)
        {
            indexProxy.Clear();
            for (int i = 0; i < arrayProperty.arraySize; i++) indexProxy.Add(i);
        }

        // ====================================================================
        // 候補キャッシュ更新
        // ====================================================================

        protected void RefreshLayerNameChoices()
        {
            _layerNameChoices.Clear();
            if (_layersProperty == null) return;
            for (int i = 0; i < _layersProperty.arraySize; i++)
            {
                var elem = _layersProperty.GetArrayElementAtIndex(i);
                var nameProp = elem.FindPropertyRelative("name");
                var name = nameProp != null ? nameProp.stringValue : null;
                if (!string.IsNullOrEmpty(name)) _layerNameChoices.Add(name);
            }
        }

        private List<string> BuildLayerDropdownChoices(string currentValue)
        {
            var choices = new List<string>(_layerNameChoices.Count + 1);
            for (int i = 0; i < _layerNameChoices.Count; i++)
            {
                if (!choices.Contains(_layerNameChoices[i]))
                {
                    choices.Add(_layerNameChoices[i]);
                }
            }

            if (!string.IsNullOrEmpty(currentValue) && !choices.Contains(currentValue))
            {
                choices.Add(currentValue);
            }

            return choices;
        }

        private void OnLayersPropertyChanged()
        {
            RefreshLayerNameChoices();
            RefreshAllExpressionLayerDropdownChoices();
        }

        private void RegisterExpressionLayerDropdown(ExpressionLayerDropdownField dropdown, string currentValue)
        {
            if (dropdown == null) return;
            ApplyExpressionLayerDropdownChoices(dropdown, currentValue);
            if (!_expressionLayerDropdowns.Contains(dropdown))
            {
                _expressionLayerDropdowns.Add(dropdown);
            }
        }

        private void RefreshAllExpressionLayerDropdownChoices()
        {
            for (int i = _expressionLayerDropdowns.Count - 1; i >= 0; i--)
            {
                var dropdown = _expressionLayerDropdowns[i];
                if (dropdown == null || dropdown.parent == null)
                {
                    _expressionLayerDropdowns.RemoveAt(i);
                    continue;
                }

                ApplyExpressionLayerDropdownChoices(dropdown, dropdown.value);
            }
        }

        private void ApplyExpressionLayerDropdownChoices(ExpressionLayerDropdownField dropdown, string currentValue)
        {
            var choices = BuildLayerDropdownChoices(currentValue);
            dropdown.choices = choices;
            dropdown.SetValueWithoutNotify(currentValue ?? string.Empty);
            // Profile Variant (HID-540) では所属レイヤーは base のまま（ロックを戻さない）。
            dropdown.SetEnabled(choices.Count > 0 && !(target is FacialCharacterProfileVariantSO));
        }

        protected List<string> CollectExpressionIds()
        {
            var ids = new List<string>();
            if (_expressionsProperty == null) return ids;
            for (int i = 0; i < _expressionsProperty.arraySize; i++)
            {
                var elem = _expressionsProperty.GetArrayElementAtIndex(i);
                var idProp = elem.FindPropertyRelative("id");
                if (idProp != null && !string.IsNullOrEmpty(idProp.stringValue))
                {
                    ids.Add(idProp.stringValue);
                }
            }
            return ids;
        }

        protected static List<string> BuildSafeChoices(IReadOnlyList<string> baseChoices, string currentValue)
        {
            var result = new List<string>(baseChoices.Count + 2);
            result.Add(string.Empty);
            for (int i = 0; i < baseChoices.Count; i++)
            {
                if (!result.Contains(baseChoices[i])) result.Add(baseChoices[i]);
            }
            if (!string.IsNullOrEmpty(currentValue) && !result.Contains(currentValue))
            {
                result.Add(currentValue);
            }
            return result;
        }

        // ====================================================================
        // Mask <-> List<string> 変換
        // ====================================================================

        protected static int ReadMaskValueFromSerializedList(SerializedProperty listProp, IReadOnlyList<string> orderedLayerNames)
        {
            if (listProp == null || !listProp.isArray || orderedLayerNames == null || orderedLayerNames.Count == 0) return 0;
            int result = 0;
            int maxBits = orderedLayerNames.Count > 32 ? 32 : orderedLayerNames.Count;
            for (int i = 0; i < listProp.arraySize; i++)
            {
                var elem = listProp.GetArrayElementAtIndex(i);
                var name = elem.stringValue;
                if (string.IsNullOrEmpty(name)) continue;
                for (int b = 0; b < maxBits; b++)
                {
                    if (string.Equals(orderedLayerNames[b], name, StringComparison.Ordinal))
                    {
                        result |= 1 << b;
                        break;
                    }
                }
            }
            return result;
        }

        protected static void WriteMaskValueToSerializedList(SerializedProperty listProp, int maskValue, IReadOnlyList<string> orderedLayerNames)
        {
            if (listProp == null || !listProp.isArray) return;
            listProp.ClearArray();
            if (orderedLayerNames == null || orderedLayerNames.Count == 0 || maskValue == 0) return;
            int maxBits = orderedLayerNames.Count > 32 ? 32 : orderedLayerNames.Count;
            for (int b = 0; b < maxBits; b++)
            {
                if ((maskValue & (1 << b)) != 0)
                {
                    listProp.InsertArrayElementAtIndex(listProp.arraySize);
                    var elem = listProp.GetArrayElementAtIndex(listProp.arraySize - 1);
                    elem.stringValue = orderedLayerNames[b];
                }
            }
        }

        // ====================================================================
        // RendererPath mismatch 判定 (AnimationClip)
        // ====================================================================

        private string BuildRendererPathMismatchMessage(AnimationClip clip)
        {
            if (clip == null || _sampler == null) return null;
            var profileSO = target as FacialCharacterProfileSO;
            var referenceModel = profileSO != null ? profileSO.ReferenceModel : null;
            if (referenceModel == null) return null;

            HashSet<string> modelPaths;
            try { modelPaths = CollectReferenceModelRendererPaths(referenceModel); }
            catch (Exception) { return null; }
            if (modelPaths.Count == 0)
            {
                return $"参照モデル '{referenceModel.name}' に SkinnedMeshRenderer が見つかりません。";
            }

            List<string> rendererPaths;
            try
            {
                var summary = _sampler.SampleSummary(clip);
                rendererPaths = summary.RendererPaths != null ? new List<string>(summary.RendererPaths) : new List<string>();
            }
            catch (Exception) { return null; }

            var invalid = new List<string>();
            for (int i = 0; i < rendererPaths.Count; i++)
            {
                var path = rendererPaths[i] ?? string.Empty;
                if (!modelPaths.Contains(path)) invalid.Add(string.IsNullOrEmpty(path) ? "(ルート)" : path);
            }
            if (invalid.Count == 0) return null;

            return $"AnimationClip の RendererPath [{string.Join(", ", invalid)}] が参照モデル内の SkinnedMeshRenderer と一致しません。"
                + $" 参照モデル候補: [{string.Join(", ", modelPaths)}]";
        }

        private static HashSet<string> CollectReferenceModelRendererPaths(GameObject model)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (model == null) return result;
            var renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var smr = renderers[i];
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0) continue;
                var path = AnimationUtility.CalculateTransformPath(smr.transform, model.transform) ?? string.Empty;
                result.Add(path);
            }
            return result;
        }

        // ====================================================================
        // AnimationClip 表示用 ObjectField
        // ====================================================================

        private sealed class ExpressionLayerDropdownField : DropdownField
        {
            public Action<string> OnValueAssigned;

            public override string value
            {
                get => base.value;
                set
                {
                    var previous = base.value;
                    base.value = value;
                    if (!string.Equals(previous, value, StringComparison.Ordinal))
                    {
                        OnValueAssigned?.Invoke(value);
                    }
                }
            }
        }

        /// <summary>
        /// AnimationClip 名ではなく、プロジェクトのファイル名（拡張子なし）を表示するカスタム ObjectField。
        /// AnimationClip を複製・編集した場合に object 名がファイル名と一致しなくなる Unity の挙動を回避する。
        /// </summary>
        protected sealed class ExpressionClipObjectField : ObjectField
        {
            public Action<UnityEngine.Object> OnValueAssigned;

            public override void SetValueWithoutNotify(UnityEngine.Object newValue)
            {
                var previous = value;
                base.SetValueWithoutNotify(newValue);
                if (!ReferenceEquals(previous, newValue))
                {
                    MarkDirtyRepaint();
                    OnValueAssigned?.Invoke(newValue);
                }
                RefreshDisplayLabel();
            }

            public void RefreshDisplayLabel()
            {
                var clip = value as AnimationClip;
                var labelToSet = ResolveDisplayLabel(clip);
                if (string.IsNullOrEmpty(labelToSet)) return;

                // ObjectField 内部の表示テキスト要素を ".unity-object-field-display__label" で取得して上書き
                var displayLabel = this.Q<Label>(className: "unity-object-field-display__label");
                if (displayLabel != null)
                {
                    displayLabel.text = labelToSet;
                }
            }

            private static string ResolveDisplayLabel(AnimationClip clip)
            {
                if (clip == null) return string.Empty;
                var path = AssetDatabase.GetAssetPath(clip);
                if (string.IsNullOrEmpty(path)) return clip.name;
                var fileName = Path.GetFileNameWithoutExtension(path);
                return string.IsNullOrEmpty(fileName) ? clip.name : fileName;
            }
        }
    }
}
