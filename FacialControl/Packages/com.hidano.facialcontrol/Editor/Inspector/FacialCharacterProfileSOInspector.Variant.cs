using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Editor.Inspector.AdapterBindings;
using Hidano.FacialControl.Editor.Variant;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hidano.FacialControl.Editor.Inspector
{
    /// <summary>
    /// Profile Variant (HID-540) の Inspector。base の指定・上書きの切り替え・紐付かない上書きの表示を行う。
    /// </summary>
    /// <remarks>
    /// Variant も通常の Profile と同じ欄を表示する（中身は base と上書きを合成した実体）。
    /// 上書きできる欄には「上書き」トグルを付け、上書きしていない欄と構成（レイヤー・表情の追加削除・
    /// 名前・レイヤー）は編集できなくする。上書きを切り替えたら合成し直して表示を作り直す。
    /// </remarks>
    public partial class FacialCharacterProfileSOInspector
    {
        public const string VariantHeaderName = "facial-character-variant-header";
        public const string VariantBaseFieldName = "facial-character-variant-base-field";
        public const string VariantStatusHelpName = "facial-character-variant-status";
        public const string VariantOpenBaseButtonName = "facial-character-variant-open-base";
        public const string VariantOrphanExpressionRowName = "facial-character-variant-orphan-expression";
        public const string VariantOrphanBindingRowName = "facial-character-variant-orphan-binding";
        public const string VariantMissingSuppressedHelpName = "facial-character-variant-missing-suppressed";
        public const string VariantDuplicateSlugHelpName = "facial-character-variant-duplicate-slug";
        public const string VariantStructureHelpName = "facial-character-variant-structure-help";
        public const string VariantOverrideToggleClassName = "facial-control-variant-override-toggle";

        /// <summary>上書きトグルの name の接尾辞（欄の name + この接尾辞）。</summary>
        public const string VariantOverrideToggleNameSuffix = "-variant-override";

        public const string VariantBaseExpressionToggleName = "facial-character-variant-override-base-expression";
        public const string VariantGazeToggleName = "facial-character-variant-override-gaze";

        private FacialCharacterProfileVariantSO Variant => target as FacialCharacterProfileVariantSO;

        // ====================================================================
        // ヘッダー: base と診断
        // ====================================================================

        private void BuildVariantHeader(VisualElement root)
        {
            var variant = Variant;
            if (variant == null) return;

            var box = new VisualElement { name = VariantHeaderName };
            box.style.marginBottom = 6;
            box.style.paddingLeft = 6;
            box.style.paddingRight = 6;
            box.style.paddingTop = 4;
            box.style.paddingBottom = 4;
            box.style.borderLeftWidth = 3;
            box.style.borderLeftColor = new StyleColor(new Color(0.55f, 0.45f, 0.85f));

            var title = new Label("Profile Variant");
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            box.Add(title);

            var baseField = new ObjectField("Base Profile")
            {
                name = VariantBaseFieldName,
                objectType = typeof(FacialCharacterProfileSO),
                allowSceneObjects = false,
                tooltip = "継承元の Profile。上書きしていない項目は base の値を使います。",
            };
            baseField.SetValueWithoutNotify(variant.BaseProfile);
            baseField.RegisterValueChangedCallback(evt =>
                ChangeVariantBase(evt.newValue as FacialCharacterProfileSO));
            box.Add(baseField);

            var status = MakeHelpBox(string.Empty);
            status.name = VariantStatusHelpName;
            box.Add(status);

            if (variant.BaseProfile == null)
            {
                status.messageType = HelpBoxMessageType.Warning;
                status.text = "base の Profile を指定してください。指定するまで Variant は base に追従しません。";
            }
            else if (!variant.HasUsableBase)
            {
                status.messageType = HelpBoxMessageType.Error;
                status.text = ReferenceEquals(variant.BaseProfile, variant)
                    ? "自分自身は base にできません。"
                    : "Variant は base にできません（Variant の Variant は扱いません）。通常の Profile を指定してください。";
            }
            else
            {
                var baseProfile = variant.BaseProfile;
                string text = $"base「{baseProfile.name}」を継承しています。灰色の欄は base の値です。"
                              + "左のトグルで上書きすると、この Variant だけの値にできます。"
                              + "レイヤーと表情の構成（追加・削除・名前・所属レイヤー）は base で編集してください。";
                if (!FacialCharacterProfileVariantSync.IsWritableAsset(baseProfile))
                {
                    text += "\nbase は読み取り専用の場所（パッケージ）にあるため、base 自体は編集できません。";
                }

                status.text = text;

                var openBase = new Button(() =>
                {
                    Selection.activeObject = baseProfile;
                    EditorGUIUtility.PingObject(baseProfile);
                })
                {
                    name = VariantOpenBaseButtonName,
                    text = "base を選択",
                };
                openBase.style.alignSelf = Align.FlexStart;
                box.Add(openBase);

                BuildVariantDiagnostics(box, variant);
            }

            root.Add(box);
        }

        private void BuildVariantDiagnostics(VisualElement box, FacialCharacterProfileVariantSO variant)
        {
            var baseExpressions = variant.BaseProfile.Expressions ?? new List<ExpressionSerializable>();

            foreach (var record in FacialCharacterProfileVariantMerger.FindOrphanExpressionOverrides(variant))
            {
                string recordId = record.expressionId;
                var row = MakeVariantOrphanRow(
                    VariantOrphanExpressionRowName,
                    $"表情 id「{recordId}」の上書きが base の表情に紐付いていません（base で id が変わったか、表情が削除されました）。");

                var choices = new List<string>();
                var ids = new List<string>();
                for (int i = 0; i < baseExpressions.Count; i++)
                {
                    var expression = baseExpressions[i];
                    if (expression == null || string.IsNullOrEmpty(expression.id)) continue;
                    if (variant.FindExpressionOverride(expression.id) is { HasAnyOverride: true }) continue;
                    choices.Add(MakeUniqueChoiceLabel(choices, string.IsNullOrEmpty(expression.name) ? expression.id : expression.name, expression.id));
                    ids.Add(expression.id);
                }

                var relink = new DropdownField("付け直す", choices, -1);
                relink.SetEnabled(choices.Count > 0);
                relink.RegisterValueChangedCallback(evt =>
                {
                    int index = choices.IndexOf(evt.newValue);
                    if (index < 0) return;
                    string newId = ids[index];
                    ChangeVariantOverrides("Variant の上書きを付け直す",
                        v => FacialCharacterProfileVariantMerger.RelinkExpressionOverride(v, record, newId));
                });
                row.Add(relink);
                row.Add(new Button(() => ChangeVariantOverrides("Variant の上書きを削除", v => v.ExpressionOverrides.Remove(record)))
                {
                    text = "削除",
                });
                box.Add(row);
            }

            // 付け直し先は、Slug が一意な base の binding だけ（空・重複した Slug は上書きの対象にできない）。
            var baseSlugs = new List<string>();
            var baseSlugTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
            var baseBindings = variant.BaseProfile.AdapterBindings;
            for (int i = 0; i < baseBindings.Count; i++)
            {
                var baseBinding = baseBindings[i];
                string slug = baseBinding?.Slug;
                if (string.IsNullOrEmpty(slug)) continue;
                if (baseSlugTypes.ContainsKey(slug))
                {
                    baseSlugs.Remove(slug);
                    continue;
                }

                baseSlugTypes.Add(slug, baseBinding.GetType());
                baseSlugs.Add(slug);
            }

            foreach (var record in FacialCharacterProfileVariantMerger.FindOrphanAdapterBindingOverrides(variant))
            {
                var row = MakeVariantOrphanRow(
                    VariantOrphanBindingRowName,
                    $"Adapter Binding「{record.slug}」の上書き（{string.Join(", ", record.overriddenFields)}）が base の binding に紐付いていません"
                    + "（base で Slug が変わったか、binding が削除されました）。");

                var choices = new List<string>();
                for (int i = 0; i < baseSlugs.Count; i++)
                {
                    string slug = baseSlugs[i];
                    // 型の違う binding へ付け直すと、上書きの値が当たらないまま次の取り込みで消えるので候補にしない。
                    if (record.values == null || baseSlugTypes[slug] != record.values.GetType()) continue;
                    var existing = variant.AdapterBindingOverrides.Find(r => r != null && !r.added && string.Equals(r.slug, slug, StringComparison.Ordinal));
                    if (existing != null && existing.overriddenFields != null && existing.overriddenFields.Count > 0) continue;
                    choices.Add(slug);
                }

                var relink = new DropdownField("付け直す", choices, -1);
                relink.SetEnabled(choices.Count > 0);
                relink.RegisterValueChangedCallback(evt =>
                {
                    if (string.IsNullOrEmpty(evt.newValue)) return;
                    string newSlug = evt.newValue;
                    ChangeVariantOverrides("Variant の上書きを付け直す",
                        v => FacialCharacterProfileVariantMerger.RelinkAdapterBindingOverride(v, record, newSlug));
                });
                row.Add(relink);
                row.Add(new Button(() => ChangeVariantOverrides("Variant の上書きを削除", v => v.AdapterBindingOverrides.Remove(record)))
                {
                    text = "削除",
                });
                box.Add(row);
            }

            var missing = FacialCharacterProfileVariantMerger.FindMissingSuppressedExpressionIds(variant);
            if (missing.Count > 0)
            {
                var lines = new List<string>();
                for (int i = 0; i < missing.Count; i++)
                {
                    lines.Add($"表情「{ResolveExpressionLabel(baseExpressions, missing[i].expressionId)}」の抑止する表情に、base に無い id「{missing[i].missingId}」があります。");
                }

                var help = MakeHelpBox(string.Join("\n", lines), HelpBoxMessageType.Warning);
                help.name = VariantMissingSuppressedHelpName;
                box.Add(help);
            }

            var duplicates = FacialCharacterProfileVariantMerger.FindDuplicateSlugs(variant);
            if (duplicates.Count > 0)
            {
                var help = MakeHelpBox(
                    $"base と Variant の Adapter Binding で Slug が重複しています: {string.Join(", ", duplicates)}。"
                    + "Slug は入力源 id の接頭辞なので、重複したままだと Play 時に入力源が衝突します。Variant だけの binding の Slug を変えてください。",
                    HelpBoxMessageType.Error);
                help.name = VariantDuplicateSlugHelpName;
                box.Add(help);
            }
        }

        private static VisualElement MakeVariantOrphanRow(string name, string message)
        {
            var row = new VisualElement { name = name };
            row.style.marginTop = 2;
            row.style.marginBottom = 2;
            row.Add(MakeHelpBox(message, HelpBoxMessageType.Warning));
            return row;
        }

        private static string ResolveExpressionLabel(List<ExpressionSerializable> expressions, string id)
        {
            for (int i = 0; i < expressions.Count; i++)
            {
                var expression = expressions[i];
                if (expression != null && string.Equals(expression.id, id, StringComparison.Ordinal))
                {
                    return string.IsNullOrEmpty(expression.name) ? id : expression.name;
                }
            }

            return id;
        }

        private void ChangeVariantBase(FacialCharacterProfileSO newBase)
        {
            var variant = Variant;
            if (variant == null || ReferenceEquals(variant.BaseProfile, newBase)) return;

            ChangeVariantOverrides("Variant の base を変更", v => v.BaseProfile = newBase);
        }

        // ====================================================================
        // 上書きの切り替え
        // ====================================================================

        /// <summary>
        /// Variant の上書きを変更し、合成し直して表示を作り直す（Undo で戻せる）。
        /// </summary>
        private void ChangeVariantOverrides(string undoName, Action<FacialCharacterProfileVariantSO> mutate)
        {
            var variant = Variant;
            if (variant == null) return;

            // 編集中の値を確定してから、上書きの記録と実体をまとめて Undo に積む。
            serializedObject.ApplyModifiedProperties();
            Undo.RecordObject(variant, undoName);
            mutate(variant);
            FacialCharacterProfileVariantSync.SyncInMemory(variant);
            EditorUtility.SetDirty(variant);
            serializedObject.Update();
            ScheduleAutoSave();

            // トグルのイベント処理中に要素を捨てないよう、次の描画で作り直す。
            var outer = _outerRoot;
            if (outer != null && outer.panel != null)
            {
                outer.schedule.Execute(RebuildInspectorContent);
            }
            else
            {
                RebuildInspectorContent();
            }
        }

        private void OnVariantUndoRedo()
        {
            // 上書きのトグルは Bind していないので、Undo / Redo で上書きの記録が戻ったら表示を作り直す。
            if (this == null || Variant == null || _outerRoot == null) return;
            RebuildInspectorContent();
        }

        private void OnVariantSynced(FacialCharacterProfileVariantSO variant)
        {
            // base の変更が流し込まれた。表示中の値を最新にする。
            if (variant == null || !ReferenceEquals(variant, target)) return;
            RebuildInspectorContent();
        }

        /// <summary>
        /// <paramref name="field"/> の左に「上書き」トグルを付ける。<paramref name="field"/> は上書きしている間だけ編集できる。
        /// </summary>
        private static Toggle AttachVariantOverrideToggle(VisualElement field, bool overridden, Action<bool> onChanged, string toggleName = null)
        {
            if (field == null || field.parent == null) return null;

            var parent = field.parent;
            int index = parent.IndexOf(field);
            var wrapper = new VisualElement();
            wrapper.style.flexDirection = FlexDirection.Row;
            wrapper.style.alignItems = Align.Center;

            var toggle = new Toggle
            {
                name = toggleName ?? (string.IsNullOrEmpty(field.name) ? null : field.name + VariantOverrideToggleNameSuffix),
                tooltip = "上書きする（オフのときは base の値を使います）",
            };
            toggle.AddToClassList(VariantOverrideToggleClassName);
            toggle.style.marginRight = 2;
            toggle.style.flexShrink = 0;
            toggle.SetValueWithoutNotify(overridden);
            // panel に接続していない（テストの）トグルは ChangeEvent が配送されないため、処理を userData にも持たせる。
            toggle.userData = onChanged;
            toggle.RegisterValueChangedCallback(evt =>
            {
                // Foldout の開閉保存（ChangeEvent<bool> の bubble）に拾わせない。
                evt.StopPropagation();
                onChanged(evt.newValue);
            });

            parent.Insert(index, wrapper);
            wrapper.Add(toggle);
            wrapper.Add(field);
            field.style.flexGrow = 1f;
            field.style.flexShrink = 1f;
            field.SetEnabled(overridden);
            return toggle;
        }

        // ====================================================================
        // 欄のロック
        // ====================================================================

        private void ApplyVariantLocks(VisualElement root)
        {
            var variant = Variant;
            if (variant == null || root == null) return;

            bool usable = variant.HasUsableBase;

            // 参照モデル
            var referenceModelField = root.Q<VisualElement>(ReferenceModelDirectFieldName);
            if (referenceModelField != null)
            {
                if (usable)
                {
                    AttachVariantOverrideToggle(referenceModelField, variant.OverrideReferenceModel,
                        on => ChangeVariantOverrides("参照モデルの上書きを切り替え", v => v.OverrideReferenceModel = on));
                }
            }

            // レイヤー: 構成は base のまま。
            var layersFoldout = root.Q<Foldout>(LayersFoldoutName);
            if (layersFoldout != null)
            {
                InsertVariantStructureHelp(layersFoldout, "レイヤーは base の設定をそのまま使います。Variant では編集できません（base で編集してください）。");
                layersFoldout.SetEnabled(false);
            }

            // 表情ライブラリ: 追加はさせない（行ごとのロックは BuildExpressionRow の末尾で行う）。
            var expressionFoldout = root.Q<Foldout>(ExpressionLibraryFoldoutName);
            if (expressionFoldout != null)
            {
                InsertVariantStructureHelp(expressionFoldout,
                    "表情の追加・削除・名前・所属レイヤーは base のものです。表情ごとに AnimationClip・遷移時間・抑止する表情を上書きできます。");
                var addButton = expressionFoldout.Q<Button>(ExpressionLibraryAddButtonName);
                if (addButton != null) addButton.style.display = DisplayStyle.None;
            }

            // ベース表情: タブ単位で上書き。
            var baseExpressionFoldout = root.Q<Foldout>(BaseExpressionFoldoutName);
            if (baseExpressionFoldout != null && usable)
            {
                AttachSectionOverrideToggle(baseExpressionFoldout, VariantBaseExpressionToggleName, "ベース表情を上書きする",
                    variant.OverrideBaseExpression,
                    on => ChangeVariantOverrides("ベース表情の上書きを切り替え", v => v.OverrideBaseExpression = on));
            }

            // 目線: タブ単位で上書き（目線を下げる表情を含む）。
            var gazeFoldout = root.Q<Foldout>(GazeConfigsFoldoutName);
            if (gazeFoldout != null && usable)
            {
                AttachSectionOverrideToggle(gazeFoldout, VariantGazeToggleName, "目線を上書きする（目線を下げる表情を含む）",
                    variant.OverrideGaze,
                    on => ChangeVariantOverrides("目線の上書きを切り替え", v => v.OverrideGaze = on));
            }
        }

        private static void InsertVariantStructureHelp(VisualElement section, string message)
        {
            if (section?.parent == null) return;
            var help = MakeHelpBox(message);
            help.name = VariantStructureHelpName;
            section.parent.Insert(section.parent.IndexOf(section), help);
        }

        /// <summary>セクション（タブの中身）の上に上書きトグルを置き、上書きしている間だけ中身を編集できるようにする。</summary>
        private static void AttachSectionOverrideToggle(VisualElement section, string toggleName, string label, bool overridden, Action<bool> onChanged)
        {
            if (section?.parent == null) return;

            var toggle = new Toggle(label) { name = toggleName };
            toggle.AddToClassList(VariantOverrideToggleClassName);
            toggle.SetValueWithoutNotify(overridden);
            toggle.style.marginBottom = 4;
            toggle.RegisterValueChangedCallback(evt =>
            {
                evt.StopPropagation();
                onChanged(evt.newValue);
            });
            section.parent.Insert(section.parent.IndexOf(section), toggle);
            section.SetEnabled(overridden);
        }

        private void ApplyVariantLocksToExpressionRow(VisualElement row, int exprIndex)
        {
            var variant = Variant;
            if (variant == null || row == null) return;

            // 構成（名前・所属レイヤー・削除）と、上書きできない詳細（口形・Overlay の差し替え）はロックする。
            var removeButton = row.Q<Button>(ExpressionRowRemoveButtonName);
            if (removeButton != null) removeButton.style.display = DisplayStyle.None;
            row.Q<VisualElement>(ExpressionRowNameFieldName)?.SetEnabled(false);
            row.Q<VisualElement>(ExpressionRowLayerDropdownName)?.SetEnabled(false);
            row.Q<VisualElement>(ExpressionPhonemeOverridesFoldoutName)?.SetEnabled(false);
            row.Q<VisualElement>(ExpressionOverlayOverridesFoldoutName)?.SetEnabled(false);

            if (!variant.HasUsableBase)
            {
                row.Q<VisualElement>(ExpressionRowClipFieldName)?.SetEnabled(false);
                row.Q<VisualElement>(ExpressionRowTransitionDurationFieldName)?.SetEnabled(false);
                row.Q<VisualElement>(ExpressionRowSuppressedFieldName)?.SetEnabled(false);
                return;
            }

            string expressionId = ReadStringProperty(_expressionsProperty.GetArrayElementAtIndex(exprIndex), "id");
            var record = variant.FindExpressionOverride(expressionId);

            AttachVariantOverrideToggle(
                row.Q<VisualElement>(ExpressionRowClipFieldName),
                record != null && record.overrideAnimationClip,
                on => ChangeVariantOverrides("AnimationClip の上書きを切り替え",
                    v => FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(v, expressionId).overrideAnimationClip = on));
            AttachVariantOverrideToggle(
                row.Q<VisualElement>(ExpressionRowTransitionDurationFieldName),
                record != null && record.overrideTransition,
                on => ChangeVariantOverrides("遷移の上書きを切り替え",
                    v => FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(v, expressionId).overrideTransition = on));
            AttachVariantOverrideToggle(
                row.Q<VisualElement>(ExpressionRowSuppressedFieldName),
                record != null && record.overrideSuppressedExpressions,
                on => ChangeVariantOverrides("抑止する表情の上書きを切り替え",
                    v => FacialCharacterProfileVariantMerger.GetOrAddExpressionOverride(v, expressionId).overrideSuppressedExpressions = on));
        }

        // ====================================================================
        // Adapter Binding
        // ====================================================================

        private IAdapterBindingOverrideContext CreateAdapterBindingOverrideContext()
        {
            var variant = Variant;
            return variant != null && variant.HasUsableBase ? new VariantAdapterBindingOverrideContext(this) : null;
        }

        private sealed class VariantAdapterBindingOverrideContext : IAdapterBindingOverrideContext
        {
            private readonly FacialCharacterProfileSOInspector _owner;

            public VariantAdapterBindingOverrideContext(FacialCharacterProfileSOInspector owner)
            {
                _owner = owner;
            }

            public bool IsInherited(int index, string slug)
            {
                var variant = _owner.Variant;
                if (variant == null) return false;
                var inherited = variant.InheritedBindingSlugs;
                return index >= 0 && index < inherited.Count
                       && string.Equals(inherited[index], slug ?? string.Empty, StringComparison.Ordinal);
            }

            public bool CanOverrideFields(string slug)
            {
                var variant = _owner.Variant;
                return variant != null
                       && !FacialCharacterProfileVariantMerger.IsAmbiguousInheritedSlug(variant.InheritedBindingSlugs, slug);
            }

            public bool IsFieldOverridden(string slug, string fieldName)
            {
                return CanOverrideFields(slug)
                       && FacialCharacterProfileVariantMerger.IsAdapterBindingFieldOverridden(_owner.Variant, slug, fieldName);
            }

            public void SetFieldOverridden(string slug, string fieldName, bool overridden)
            {
                _owner.ChangeVariantOverrides("Adapter Binding の上書きを切り替え",
                    v => FacialCharacterProfileVariantMerger.SetAdapterBindingFieldOverridden(v, slug, fieldName, overridden));
            }
        }
    }
}
