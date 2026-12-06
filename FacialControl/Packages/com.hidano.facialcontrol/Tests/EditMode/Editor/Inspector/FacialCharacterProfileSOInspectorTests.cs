using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Editor.Inspector;
using Hidano.FacialControl.Editor.Thumbnails;
using Hidano.FacialControl.Editor.Windows.Routing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Hidano.FacialControl.Testing;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Inspector
{
    /// <summary>
    /// <see cref="FacialCharacterProfileSOInspector"/> の smoke テスト。
    /// UI ツリーの細部ではなく、次の 3 点と実機で発生した不具合の再発だけを守る。
    /// <list type="bullet">
    /// <item>生成できる: <c>CreateInspectorGUI()</c> が例外なく VisualElement を返す</item>
    /// <item>保存が通る: 「リップシンクの口形の差し替え」欄の追加・削除が SerializedObject 経由で SO に書かれる</item>
    /// <item>破棄・再構築で例外を出さず、破棄時に自動保存と Foldout 状態を取りこぼさない
    /// （編集直後に別オブジェクトを選択すると保存が失われる不具合 / panel 未接続で ChangeEvent が
    /// 届かない Foldout 状態を OnDisable の一括スイープで保存する仕組み）</item>
    /// </list>
    /// </summary>
    [TestFixture]
    [MediumTest]
    public class FacialCharacterProfileSOInspectorTests : SizedTestFixture
    {
        private const string ProfileName = "FacialCharacterProfileSOInspectorTestProfile";
        private const string EmotionLayerName = "Emotion";
        private const string LipSyncLayerName = "LipSync";

        private FacialCharacterProfileSO _so;
        private UnityEditor.Editor _editor;
        private readonly List<Object> _tracked = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            if (_editor != null)
            {
                // 編集操作で予約された自動保存 delayCall を解除してから Editor を破棄する
                // （破棄時の同期フラッシュで StreamingAssets へ書き出されるのを防ぐ）。
                CancelPendingAutoSave(_editor);
                Object.DestroyImmediate(_editor);
                _editor = null;
            }

            for (int i = 0; i < _tracked.Count; i++)
            {
                if (_tracked[i] != null)
                {
                    Object.DestroyImmediate(_tracked[i]);
                }
            }
            _tracked.Clear();

            if (_so != null)
            {
                Object.DestroyImmediate(_so);
                _so = null;
            }

            // 自動保存フラッシュ検証テストが StreamingAssets へ書き出した profile.json を掃除する。
            DeleteStreamingAssetsExport(ProfileName);
        }

        // ====================================================================
        // smoke 1: 生成できる
        // ====================================================================

        [Test]
        public void CreateInspectorGUI_PopulatedProfile_ReturnsRootWithoutThrowing()
        {
            _so = CreateProfile();
            _so.BaseExpression.animationClip = CreateClip("BaseExpression_Clip");
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName,
                new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" }));
            _so.Expressions.Add(CreateExpression("mouth_a_smile", "MouthASmile", LipSyncLayerName));

            VisualElement root = null;
            Assert.DoesNotThrow(() => root = BuildInspectorRoot());

            Assert.That(root, Is.Not.Null);
            Assert.That(root.Q<TabView>(FacialCharacterProfileSOInspector.TabViewName), Is.Not.Null);
        }

        [Test]
        public void CreateInspectorGUI_Expression_BuildsCollapsibleRowWithDetailsAndRemoveButton()
        {
            // HID-534: 各 Expression は Foldout。見出しに × ボタン、抑止する表情などは「詳細設定」に入る。
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName));

            var root = BuildInspectorRoot();
            var row = root.Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowFoldoutName);
            Assert.That(row, Is.Not.Null);
            Assert.That(row.Q<Button>(FacialCharacterProfileSOInspector.ExpressionRowRemoveButtonName), Is.Not.Null);

            var details = row.Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowDetailsFoldoutName);
            Assert.That(details, Is.Not.Null);
            Assert.That(details.Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionRowSuppressedFieldName), Is.Not.Null);
            Assert.That(details.Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverridesFoldoutName), Is.Not.Null);
        }

        [Test]
        public void CreateInspectorGUI_LayerSourceNotOfferedByAnyBinding_ShowsSourcesDropdownWithWarning()
        {
            // HID-536: レイヤーのソース欄は候補から選ぶだけ。候補にない既存値は警告で知らせる。
            _so = CreateProfile();
            _so.Layers[0].inputSources.Add(new InputSourceDeclarationSerializable { id = "ghost" });

            VisualElement root = BuildInspectorRoot();

            Assert.That(root.Q<DropdownField>(FacialCharacterProfileSOInspector.LayerSourcesFieldNamePrefix + 0), Is.Not.Null);
            var warning = root.Q<HelpBox>(FacialCharacterProfileSOInspector.LayerSourcesWarningNamePrefix + 0);
            Assert.That(warning, Is.Not.Null);
            StringAssert.Contains("ghost", warning.text);
            Assert.That(warning.style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        // ルーティングエディタ本体は com.hidano.facialcontrol.routing-editor にあり、
        // core は RoutingEditorLauncher への登録有無でボタンの表示を切り替える。
        [Test]
        public void CreateInspectorGUI_RoutingEditorUnavailable_OmitsRoutingButton()
        {
            Func<ScriptableObject, EditorWindow> previous = RoutingEditorLauncher.OpenHandler;
            try
            {
                RoutingEditorLauncher.OpenHandler = null;
                _so = CreateProfile();

                VisualElement root = BuildInspectorRoot();

                Assert.That(root.Q<Button>(FacialCharacterProfileSOInspector.RoutingEditorOpenButtonName), Is.Null);
            }
            finally
            {
                RoutingEditorLauncher.OpenHandler = previous;
            }
        }

        [Test]
        public void CreateInspectorGUI_RoutingEditorAvailable_ShowsRoutingButton()
        {
            Func<ScriptableObject, EditorWindow> previous = RoutingEditorLauncher.OpenHandler;
            try
            {
                RoutingEditorLauncher.OpenHandler = _ => null;
                _so = CreateProfile();

                VisualElement root = BuildInspectorRoot();

                Assert.That(root.Q<Button>(FacialCharacterProfileSOInspector.RoutingEditorOpenButtonName), Is.Not.Null);
            }
            finally
            {
                RoutingEditorLauncher.OpenHandler = previous;
            }
        }

        // ====================================================================
        // リップシンクの口形の差し替え欄（HID-533）
        // ====================================================================

        [Test]
        public void CreateInspectorGUI_PhonemeOverrides_ShowsRowPerEntryWithPhonemeAndTargetExpression()
        {
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName,
                new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" },
                new PhonemeOverrideSerializable { phoneme = "O", expressionId = "ghost_expression" }));
            _so.Expressions.Add(CreateExpression("mouth_a_smile", "MouthASmile", LipSyncLayerName));

            var root = BuildInspectorRoot();
            var section = FindPhonemeOverridesSection(root, 0);

            var rows = section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideRowName).ToList();
            Assert.That(rows, Has.Count.EqualTo(2));

            Assert.That(rows[0].Q<TextField>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverridePhonemeFieldName).value,
                Is.EqualTo("A"));
            Assert.That(rows[0].Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideExpressionDropdownName).value,
                Is.EqualTo("MouthASmile"));

            // 表情リストに無い差し替え先は、消さずに「見つかりません」と示す。
            StringAssert.Contains("ghost_expression",
                rows[1].Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideExpressionDropdownName).value);
            Assert.That(_so.Expressions[0].phonemeOverrides[1].expressionId, Is.EqualTo("ghost_expression"),
                "Inspector を表示しただけでデータを書き換えてはいけません。");
        }

        [Test]
        public void PhonemeOverrideAddButton_Click_AppendsEmptyEntryAndRow()
        {
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName,
                new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" }));
            _so.Expressions.Add(CreateExpression("mouth_a_smile", "MouthASmile", LipSyncLayerName));

            var root = BuildInspectorRoot();
            var section = FindPhonemeOverridesSection(root, 0);
            var addButton = section.Q<Button>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideAddButtonName);
            Assert.That(addButton, Is.Not.Null);

            Click(addButton);

            Assert.That(_so.Expressions[0].phonemeOverrides, Has.Count.EqualTo(2));
            Assert.That(_so.Expressions[0].phonemeOverrides[0].phoneme, Is.EqualTo("A"), "既存の行は保つこと。");
            Assert.That(_so.Expressions[0].phonemeOverrides[1].phoneme, Is.Empty, "追加した行は空で始まること。");
            Assert.That(_so.Expressions[0].phonemeOverrides[1].expressionId, Is.Empty, "追加した行は空で始まること。");
            Assert.That(
                section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideRowName).ToList(),
                Has.Count.EqualTo(2));

            // Inspector の SerializedObject の書き戻しで巻き戻らないこと。
            _editor.serializedObject.ApplyModifiedProperties();
            var fresh = new SerializedObject(_so)
                .FindProperty("_expressions")
                .GetArrayElementAtIndex(0)
                .FindPropertyRelative("phonemeOverrides");
            Assert.That(fresh.arraySize, Is.EqualTo(2));
        }

        [Test]
        public void PhonemeOverrideRemoveButton_Click_RemovesThatEntry()
        {
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName,
                new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" },
                new PhonemeOverrideSerializable { phoneme = "O", expressionId = "mouth_o_smile" }));
            _so.Expressions.Add(CreateExpression("mouth_a_smile", "MouthASmile", LipSyncLayerName));
            _so.Expressions.Add(CreateExpression("mouth_o_smile", "MouthOSmile", LipSyncLayerName));

            var root = BuildInspectorRoot();
            var section = FindPhonemeOverridesSection(root, 0);
            var rows = section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideRowName).ToList();
            Assert.That(rows, Has.Count.EqualTo(2));

            Click(rows[0].Q<Button>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideRemoveButtonName));

            Assert.That(_so.Expressions[0].phonemeOverrides, Has.Count.EqualTo(1));
            Assert.That(_so.Expressions[0].phonemeOverrides[0].phoneme, Is.EqualTo("O"));
            Assert.That(_so.Expressions[0].phonemeOverrides[0].expressionId, Is.EqualTo("mouth_o_smile"));
            Assert.That(
                section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideRowName).ToList(),
                Has.Count.EqualTo(1));
        }

        // ====================================================================
        // Overlay の差し替え欄（HID-544）
        // ====================================================================

        [Test]
        public void CreateInspectorGUI_OverlayOverrides_ShowsRowPerEntryWithOverlayAndTargetExpression()
        {
            _so = CreateProfile();
            var jitome = CreateExpression("jitome", "Jitome", EmotionLayerName);
            jitome.overlayOverrides = new List<OverlayOverrideSerializable>
            {
                new OverlayOverrideSerializable { overlayExpressionId = "blink", expressionId = "blink_jitome" },
                new OverlayOverrideSerializable { overlayExpressionId = "blink", expressionId = "ghost_expression" },
            };
            _so.Expressions.Add(jitome);
            _so.Expressions.Add(CreateExpression("blink", "Blink", LipSyncLayerName));
            _so.Expressions.Add(CreateExpression("blink_jitome", "BlinkJitome", LipSyncLayerName));

            var root = BuildInspectorRoot();
            var section = FindOverlayOverridesSection(root, 0);

            var rows = section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideRowName).ToList();
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows[0].Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideOverlayDropdownName).value,
                Is.EqualTo("Blink"));
            Assert.That(rows[0].Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideExpressionDropdownName).value,
                Is.EqualTo("BlinkJitome"));
            StringAssert.Contains("ghost_expression",
                rows[1].Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideExpressionDropdownName).value);
            Assert.That(_so.Expressions[0].overlayOverrides[1].expressionId, Is.EqualTo("ghost_expression"),
                "Inspector を表示しただけでデータを書き換えてはいけません。");
        }

        [Test]
        public void OverlayOverrideAddAndRemoveButtons_Click_EditEntries()
        {
            _so = CreateProfile();
            var jitome = CreateExpression("jitome", "Jitome", EmotionLayerName);
            jitome.overlayOverrides = new List<OverlayOverrideSerializable>
            {
                new OverlayOverrideSerializable { overlayExpressionId = "blink", expressionId = "blink_jitome" },
            };
            _so.Expressions.Add(jitome);
            _so.Expressions.Add(CreateExpression("blink", "Blink", LipSyncLayerName));
            _so.Expressions.Add(CreateExpression("blink_jitome", "BlinkJitome", LipSyncLayerName));

            var root = BuildInspectorRoot();
            var section = FindOverlayOverridesSection(root, 0);

            Click(section.Q<Button>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideAddButtonName));

            Assert.That(_so.Expressions[0].overlayOverrides, Has.Count.EqualTo(2));
            Assert.That(_so.Expressions[0].overlayOverrides[1].overlayExpressionId, Is.Empty, "追加した行は空で始まること。");
            Assert.That(_so.Expressions[0].overlayOverrides[1].expressionId, Is.Empty, "追加した行は空で始まること。");

            var rows = section.Query<VisualElement>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideRowName).ToList();
            Assert.That(rows, Has.Count.EqualTo(2));
            Click(rows[0].Q<Button>(FacialCharacterProfileSOInspector.ExpressionOverlayOverrideRemoveButtonName));

            Assert.That(_so.Expressions[0].overlayOverrides, Has.Count.EqualTo(1));
            Assert.That(_so.Expressions[0].overlayOverrides[0].overlayExpressionId, Is.Empty, "残ったのは追加した空の行。");
        }

        // ====================================================================
        // smoke 3: 破棄・再構築で例外を出さない / 破棄時の取りこぼし防止
        // ====================================================================

        [Test]
        public void DestroyEditor_ThenRebuildForAnotherProfile_DoesNotThrow()
        {
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName,
                new PhonemeOverrideSerializable { phoneme = "A", expressionId = "smile" }));
            BuildInspectorRoot();

            var other = CreateProfile();
            other.name = ProfileName + "_Other";
            _tracked.Add(other);

            Assert.DoesNotThrow(() =>
            {
                Object.DestroyImmediate(_editor);
                _editor = UnityEditor.Editor.CreateEditor(other, typeof(FacialCharacterProfileSOInspector));
                Assert.That(_editor.CreateInspectorGUI(), Is.Not.Null);
                Object.DestroyImmediate(_editor);
                _editor = null;
            });
        }

        [Test]
        public void DestroyEditor_AutoSavePending_FlushesAutoSaveOnDisable()
        {
            // 回帰テスト（編集直後に別オブジェクトを選択すると保存が失われる不具合）。
            // ScheduleAutoSave は EditorApplication.delayCall へ保存を予約するが、発火前に
            // Inspector (Editor) が破棄されると delayCall 側の FlushAutoSave は target == null で
            // 何もせず、.asset / profile.json が未保存のまま残る。破棄（OnDisable）時点で
            // 保留中の自動保存を同期確定する必要がある。
            _so = CreateProfile();
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName));

            var root = BuildInspectorRoot();
            var addButton = FindPhonemeOverridesSection(root, 0)
                .Q<Button>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverrideAddButtonName);
            Assert.That(addButton, Is.Not.Null);

            Click(addButton);

            Object.DestroyImmediate(_editor);
            _editor = null;

            string jsonPath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(_so.name);
            Assert.That(File.Exists(jsonPath), Is.True,
                "Inspector 破棄時に保留中の自動保存が確定されていません（profile.json 未出力）。"
                + "破棄後の delayCall では target が null となり保存できないため、"
                + "OnDisable で FlushAutoSave を実行する必要があります。");
        }

        [Test]
        public void SectionFoldoutCollapse_PersistsAcrossInspectorRebuild()
        {
            // panel 未接続の Foldout は value 変更で ChangeEvent を発火しないため、
            // OnDisable の一括スイープ（SaveFoldoutViewStates）で SessionState へ保存される必要がある。
            _so = CreateProfile();

            var root = BuildInspectorRoot();
            var foldout = root.Q<Foldout>(FacialCharacterProfileSOInspector.LayersFoldoutName);
            Assert.That(foldout, Is.Not.Null);
            Assert.That(foldout.value, Is.True, "前提: レイヤーと表情セクションは既定で展開されています。");

            try
            {
                foldout.value = false;

                Object.DestroyImmediate(_editor);
                _editor = null;
                root = BuildInspectorRoot();
                foldout = root.Q<Foldout>(FacialCharacterProfileSOInspector.LayersFoldoutName);

                Assert.That(foldout.value, Is.False,
                    "Inspector 再構築後も直前の Foldout 折りたたみ状態が復元される必要があります。");
            }
            finally
            {
                // 既定（展開）に戻し、後続テストや手作業の表示に持ち越さない。
                foldout.value = true;
            }
        }

        // ====================================================================
        // Expression サムネイル: 参照モデル・clip が無くても例外を出さずプレースホルダを出す
        // ====================================================================

        [Test]
        public void CreateInspectorGUI_NoReferenceModel_ExpressionRowShowsReferenceModelPlaceholder()
        {
            _so = CreateProfile();
            var expression = CreateExpression("smile", "Smile", EmotionLayerName);
            expression.animationClip = CreateClip("Thumbnail_NoReferenceModel_Clip");
            _so.Expressions.Add(expression);

            var root = BuildInspectorRoot();

            var thumbnail = root.Q<ExpressionThumbnailView>(ExpressionThumbnailView.ElementName);
            Assert.That(thumbnail, Is.Not.Null);
            Assert.That(thumbnail.StatusText, Is.EqualTo(ExpressionThumbnailView.NoReferenceModelMessage));
            Assert.That(thumbnail.Texture, Is.Null);
            Assert.That(root.Q<Button>(FacialCharacterProfileSOInspector.ExpressionThumbnailRegenerateButtonName), Is.Not.Null);
        }

        [Test]
        public void CreateInspectorGUI_ReferenceModelWithoutClip_ExpressionRowShowsClipPlaceholder()
        {
            _so = CreateProfile();
            var model = new GameObject("Thumbnail_ReferenceModel");
            _tracked.Add(model);
            _so.ReferenceModel = model;
            _so.Expressions.Add(CreateExpression("smile", "Smile", EmotionLayerName));

            var root = BuildInspectorRoot();

            var thumbnail = root.Q<ExpressionThumbnailView>(ExpressionThumbnailView.ElementName);
            Assert.That(thumbnail, Is.Not.Null);
            Assert.That(thumbnail.StatusText, Is.EqualTo(ExpressionThumbnailView.NoClipMessage));
        }

        // ====================================================================
        // ヘルパー
        // ====================================================================

        private VisualElement BuildInspectorRoot()
        {
            _editor = UnityEditor.Editor.CreateEditor(_so, typeof(FacialCharacterProfileSOInspector));
            Assert.That(_editor, Is.Not.Null);
            return _editor.CreateInspectorGUI();
        }

        private static FacialCharacterProfileSO CreateProfile()
        {
            var so = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            so.name = ProfileName;
            so.Layers.Add(new LayerDefinitionSerializable
            {
                name = EmotionLayerName,
                priority = 0,
            });
            so.Layers.Add(new LayerDefinitionSerializable
            {
                name = LipSyncLayerName,
                priority = 1,
            });
            return so;
        }

        private static ExpressionSerializable CreateExpression(
            string id,
            string name,
            string layer,
            params PhonemeOverrideSerializable[] phonemeOverrides)
        {
            return new ExpressionSerializable
            {
                id = id,
                name = name,
                layer = layer,
                phonemeOverrides = new List<PhonemeOverrideSerializable>(phonemeOverrides),
            };
        }

        private static VisualElement FindPhonemeOverridesSection(VisualElement root, int expressionIndex)
        {
            var rows = root.Query<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowFoldoutName).ToList();
            Assert.That(rows.Count, Is.GreaterThan(expressionIndex), "Expression の行が見つかりません。");
            var section = rows[expressionIndex].Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionPhonemeOverridesFoldoutName);
            Assert.That(section, Is.Not.Null, "リップシンクの口形の差し替え欄が見つかりません。");
            return section;
        }

        private static VisualElement FindOverlayOverridesSection(VisualElement root, int expressionIndex)
        {
            var rows = root.Query<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowFoldoutName).ToList();
            Assert.That(rows.Count, Is.GreaterThan(expressionIndex), "Expression の行が見つかりません。");
            var section = rows[expressionIndex].Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionOverlayOverridesFoldoutName);
            Assert.That(section, Is.Not.Null, "Overlay の差し替え欄が見つかりません。");
            return section;
        }

        /// <summary>
        /// ボタンのクリックを模す。panel に接続されていない要素へはクリックイベントが配送されないため、
        /// UI Toolkit の <see cref="Clickable"/> が持つ通知メソッドを reflection で直接呼ぶ（操作の準備目的のみ。
        /// 検証は SO の公開状態で行う）。
        /// </summary>
        private static void Click(Button button)
        {
            Assert.That(button, Is.Not.Null);
            var invoke = typeof(Clickable).GetMethod(
                "Invoke",
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(EventBase) },
                null);
            Assert.That(invoke, Is.Not.Null, "Clickable.Invoke(EventBase) が見つかりません。");
            invoke.Invoke(button.clickable, new object[] { null });
        }

        private AnimationClip CreateClip(string name)
        {
            var clip = new AnimationClip { name = name };
            _tracked.Add(clip);
            return clip;
        }

        /// <summary>
        /// テスト後始末専用: 編集操作で予約された自動保存を解除し、破棄時の同期フラッシュで
        /// StreamingAssets へ書き出されないようにする（private への reflection は後始末目的のみ）。
        /// </summary>
        private static void CancelPendingAutoSave(UnityEditor.Editor editor)
        {
            if (editor == null) return;

            const BindingFlags instanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            var flush = typeof(FacialCharacterProfileSOInspector).GetMethod("FlushAutoSave", instanceNonPublic);
            if (flush != null)
            {
                var del = (EditorApplication.CallbackFunction)Delegate.CreateDelegate(
                    typeof(EditorApplication.CallbackFunction), editor, flush);
                EditorApplication.delayCall -= del;
            }

            var pending = typeof(FacialCharacterProfileSOInspector).GetField("_autoSavePending", instanceNonPublic);
            pending?.SetValue(editor, false);
        }

        private static void DeleteStreamingAssetsExport(string profileName)
        {
            string exportDir = Path.Combine(
                UnityEngine.Application.streamingAssetsPath,
                FacialCharacterProfileSO.StreamingAssetsRootFolder,
                profileName);
            if (Directory.Exists(exportDir))
            {
                Directory.Delete(exportDir, recursive: true);
            }

            string metaPath = exportDir + ".meta";
            if (File.Exists(metaPath))
            {
                File.Delete(metaPath);
            }
        }
    }
}
