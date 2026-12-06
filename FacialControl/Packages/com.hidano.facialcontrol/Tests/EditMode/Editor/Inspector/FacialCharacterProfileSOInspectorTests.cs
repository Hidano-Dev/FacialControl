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
using UnityEditor.UIElements;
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
    /// <item>保存が通る: Overlay 編集が SerializedObject のラウンドトリップを経ても保持される
    /// （Suppress が Play 突入で Default に戻る不具合 / Default Overlays の clip が外れる不具合）</item>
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
        private const string BlinkSlotName = "blink";

        private FacialCharacterProfileSO _so;
        private UnityEditor.Editor _editor;
        private readonly List<Object> _tracked = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            if (_editor != null)
            {
                // overlay 操作で予約された自動保存 delayCall を解除してから Editor を破棄する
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
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.BaseExpression.animationClip = CreateClip("BaseExpression_Clip");
            _so.DefaultOverlays.Add(new OverlaySlotBindingSerializable { slot = BlinkSlotName });
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));

            VisualElement root = null;
            Assert.DoesNotThrow(() => root = BuildInspectorRoot());

            Assert.That(root, Is.Not.Null);
            Assert.That(root.Q<TabView>(FacialCharacterProfileSOInspector.TabViewName), Is.Not.Null);
        }

        [Test]
        public void CreateInspectorGUI_Expression_BuildsCollapsibleRowWithDetailsAndRemoveButton()
        {
            // HID-534: 各 Expression は Foldout。見出しに × ボタン、抑止する表情などは「詳細設定」に入る。
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));

            var root = BuildInspectorRoot();
            var row = root.Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowFoldoutName);
            Assert.That(row, Is.Not.Null);
            Assert.That(row.Q<Button>(FacialCharacterProfileSOInspector.ExpressionRowRemoveButtonName), Is.Not.Null);

            var details = row.Q<Foldout>(FacialCharacterProfileSOInspector.ExpressionRowDetailsFoldoutName);
            Assert.That(details, Is.Not.Null);
            Assert.That(details.Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionRowSuppressedFieldName), Is.Not.Null);
        }

        [Test]
        public void CreateInspectorGUI_LayerSourceNotOfferedByAnyBinding_ShowsSourcesDropdownWithWarning()
        {
            // HID-536: レイヤーのソース欄は候補から選ぶだけ。候補にない既存値は警告で知らせる。
            _so = CreateProfileWithSlots(BlinkSlotName);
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
                _so = CreateProfileWithSlots(BlinkSlotName);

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
                _so = CreateProfileWithSlots(BlinkSlotName);

                VisualElement root = BuildInspectorRoot();

                Assert.That(root.Q<Button>(FacialCharacterProfileSOInspector.RoutingEditorOpenButtonName), Is.Not.Null);
            }
            finally
            {
                RoutingEditorLauncher.OpenHandler = previous;
            }
        }

        // ====================================================================
        // smoke 2: 保存が通る
        // ====================================================================

        [Test]
        public void OverlayStateDropdownSelection_Suppress_SurvivesSerializedObjectRoundTrip()
        {
            // 回帰テスト（Suppress 設定が Play 突入で .asset 上 1→0 に戻る不具合）。
            // bound な ListView / ObjectField は SerializedObject の内部キャッシュを保持し、
            // Domain Reload 直前に ApplyModifiedProperties で書き戻す。Suppress 切替が
            // SerializedProperty 経由で確定されていないと、その書き戻しで suppress が
            // 旧値(false) に巻き戻る。
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));

            var root = BuildInspectorRoot();
            var dropdown = root.Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionOverlayStateDropdownName);
            Assert.That(dropdown, Is.Not.Null);

            dropdown.value = "Suppress";

            Assert.That(_so.Expressions[0].overlays[0].suppress, Is.True,
                "Suppress 切替直後の managed モデルで suppress=true である必要があります。");

            // bound UI が保持する SerializedObject の書き戻しを模す。
            _editor.serializedObject.ApplyModifiedProperties();
            Assert.That(_so.Expressions[0].overlays[0].suppress, Is.True,
                "Inspector serializedObject の ApplyModifiedProperties 後に suppress が巻き戻りました。");

            // .asset へ書かれる値（新規 SerializedObject 読み出し）でも保持されること。
            var fresh = new SerializedObject(_so);
            var suppressProp = fresh
                .FindProperty("_expressions")
                .GetArrayElementAtIndex(0)
                .FindPropertyRelative("overlays")
                .GetArrayElementAtIndex(0)
                .FindPropertyRelative("suppress");
            Assert.That(suppressProp, Is.Not.Null);
            Assert.That(suppressProp.boolValue, Is.True,
                "永続化対象の SerializedObject で suppress=true が保持されていません。");
        }

        [Test]
        public void DefaultOverlayClipSelection_SurvivesSerializedObjectRoundTrip()
        {
            // 回帰テスト（Default Overlays の clip が Play 突入で .asset 上から外れる不具合）。
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.DefaultOverlays.Add(new OverlaySlotBindingSerializable { slot = BlinkSlotName });

            var root = BuildInspectorRoot();
            var clipField = root.Q<ObjectField>(FacialCharacterProfileSOInspector.DefaultOverlayAnimationClipFieldName);
            Assert.That(clipField, Is.Not.Null);

            var clip = CreateClip("DefaultOverlayClipSelection_RoundTripClip");
            clipField.value = clip;

            Assert.That(_so.DefaultOverlays[0].animationClip, Is.SameAs(clip),
                "clip 割当直後の managed モデルで animationClip が保持される必要があります。");

            _editor.serializedObject.ApplyModifiedProperties();
            Assert.That(_so.DefaultOverlays[0].animationClip, Is.SameAs(clip),
                "Inspector serializedObject の ApplyModifiedProperties 後に animationClip が巻き戻りました。");

            var fresh = new SerializedObject(_so);
            var clipProp = fresh
                .FindProperty("_defaultOverlays")
                .GetArrayElementAtIndex(0)
                .FindPropertyRelative("animationClip");
            Assert.That(clipProp, Is.Not.Null);
            Assert.That(clipProp.objectReferenceValue, Is.SameAs(clip),
                "永続化対象の SerializedObject で animationClip が保持されていません。");
        }

        [Test]
        public void CreateInspectorGUI_DefaultOverlayWithStaleSnapshot_DoesNotRewriteData()
        {
            // HID-539: 描画でデータを書き換えない（以前は行の描画のたびに snapshot を消していた）。
            _so = CreateProfileWithSlots(BlinkSlotName);
            var binding = new OverlaySlotBindingSerializable
            {
                slot = BlinkSlotName,
                cachedSnapshot = new Hidano.FacialControl.Adapters.Json.Dto.OverlaySnapshotDto
                {
                    blendShapes = new List<Hidano.FacialControl.Adapters.Json.Dto.BlendShapeSnapshotDto>
                    {
                        new Hidano.FacialControl.Adapters.Json.Dto.BlendShapeSnapshotDto { rendererPath = "Body", name = "Blink", value = 1f },
                    },
                },
            };
            _so.DefaultOverlays.Add(binding);

            BuildInspectorRoot();

            Assert.That(_so.DefaultOverlays[0], Is.SameAs(binding));
            Assert.That(binding.cachedSnapshot.blendShapes, Has.Count.EqualTo(1),
                "Inspector を表示しただけで Default Overlay の snapshot が書き換えられました。");
        }

        [Test]
        public void DefaultOverlayClipSelection_ClipAssigned_BakesSnapshotThroughSerializedObject()
        {
            // HID-539: clip 割当時の cachedSnapshot ベイクは SerializedProperty 経由で確定する。
            // managed へ直接書くと Inspector の SerializedObject に古い値が残り、後の Apply で消える。
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.DefaultOverlays.Add(new OverlaySlotBindingSerializable { slot = BlinkSlotName });

            var root = BuildInspectorRoot();
            var clipField = root.Q<ObjectField>(FacialCharacterProfileSOInspector.DefaultOverlayAnimationClipFieldName);
            clipField.value = CreateBlendShapeClip("DefaultOverlay_BakeClip", "Body", "Blink", 100f);

            _editor.serializedObject.ApplyModifiedProperties();

            var blendShapes = new SerializedObject(_so)
                .FindProperty("_defaultOverlays")
                .GetArrayElementAtIndex(0)
                .FindPropertyRelative("cachedSnapshot")
                .FindPropertyRelative("blendShapes");
            Assert.That(blendShapes.arraySize, Is.EqualTo(1), "clip 割当で cachedSnapshot がベイクされていません。");
            Assert.That(blendShapes.GetArrayElementAtIndex(0).FindPropertyRelative("name").stringValue, Is.EqualTo("Blink"));
        }

        [Test]
        public void DefaultOverlayClipSelection_Undo_RestoresPreviousClipAndSnapshot()
        {
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.DefaultOverlays.Add(new OverlaySlotBindingSerializable { slot = BlinkSlotName });

            var root = BuildInspectorRoot();
            var clipField = root.Q<ObjectField>(FacialCharacterProfileSOInspector.DefaultOverlayAnimationClipFieldName);
            clipField.value = CreateBlendShapeClip("DefaultOverlay_UndoClip", "Body", "Blink", 100f);
            Assert.That(_so.DefaultOverlays[0].animationClip, Is.Not.Null, "前提: clip が割り当てられています。");

            Undo.PerformUndo();

            Assert.That(_so.DefaultOverlays[0].animationClip, Is.Null, "Undo で clip 割当が戻りません。");
            Assert.That(_so.DefaultOverlays[0].cachedSnapshot.blendShapes, Is.Empty,
                "Undo で clip と同時にベイクした snapshot も戻る必要があります。");
        }

        // ====================================================================
        // smoke 3: 破棄・再構築で例外を出さない / 破棄時の取りこぼし防止
        // ====================================================================

        [Test]
        public void DestroyEditor_ThenRebuildForAnotherProfile_DoesNotThrow()
        {
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));
            BuildInspectorRoot();

            var other = CreateProfileWithSlots(BlinkSlotName);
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
            _so = CreateProfileWithSlots(BlinkSlotName);
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));

            var root = BuildInspectorRoot();
            var dropdown = root.Q<DropdownField>(FacialCharacterProfileSOInspector.ExpressionOverlayStateDropdownName);
            Assert.That(dropdown, Is.Not.Null);

            dropdown.value = "Suppress";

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
            _so = CreateProfileWithSlots(BlinkSlotName);

            var root = BuildInspectorRoot();
            var foldout = root.Q<Foldout>(FacialCharacterProfileSOInspector.DefaultOverlaysFoldoutName);
            Assert.That(foldout, Is.Not.Null);
            Assert.That(foldout.value, Is.True, "前提: Default Overlays セクションは既定で展開されています。");

            foldout.value = false;

            Object.DestroyImmediate(_editor);
            _editor = null;
            root = BuildInspectorRoot();
            foldout = root.Q<Foldout>(FacialCharacterProfileSOInspector.DefaultOverlaysFoldoutName);

            Assert.That(foldout.value, Is.False,
                "Inspector 再構築後も直前の Foldout 折りたたみ状態が復元される必要があります。");
        }

        // ====================================================================
        // Expression サムネイル: 参照モデル・clip が無くても例外を出さずプレースホルダを出す
        // ====================================================================

        [Test]
        public void CreateInspectorGUI_NoReferenceModel_ExpressionRowShowsReferenceModelPlaceholder()
        {
            _so = CreateProfileWithSlots(BlinkSlotName);
            var expression = CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName });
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
            _so = CreateProfileWithSlots(BlinkSlotName);
            var model = new GameObject("Thumbnail_ReferenceModel");
            _tracked.Add(model);
            _so.ReferenceModel = model;
            _so.Expressions.Add(CreateExpression(new OverlaySlotBindingSerializable { slot = BlinkSlotName }));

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

        private static FacialCharacterProfileSO CreateProfileWithSlots(params string[] slots)
        {
            var so = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            so.name = ProfileName;
            so.Layers.Add(new LayerDefinitionSerializable
            {
                name = EmotionLayerName,
                priority = 0,
            });
            SetSlots(so, slots);
            return so;
        }

        private static ExpressionSerializable CreateExpression(OverlaySlotBindingSerializable binding)
        {
            return new ExpressionSerializable
            {
                id = "smile",
                name = "Smile",
                layer = EmotionLayerName,
                overlays = new List<OverlaySlotBindingSerializable> { binding },
            };
        }

        private AnimationClip CreateClip(string name)
        {
            var clip = new AnimationClip { name = name };
            _tracked.Add(clip);
            return clip;
        }

        private AnimationClip CreateBlendShapeClip(string name, string rendererPath, string blendShape, float value)
        {
            var clip = CreateClip(name);
            clip.SetCurve(rendererPath, typeof(SkinnedMeshRenderer), "blendShape." + blendShape, AnimationCurve.Constant(0f, 1f, value));
            return clip;
        }

        private static void SetSlots(FacialCharacterProfileSO so, params string[] slots)
        {
            var serialized = new SerializedObject(so);
            serialized.Update();
            var slotsProperty = serialized.FindProperty("_slots");
            Assert.That(slotsProperty, Is.Not.Null, "_slots SerializedProperty が見つかりません。");
            slotsProperty.ClearArray();

            for (int i = 0; i < slots.Length; i++)
            {
                slotsProperty.InsertArrayElementAtIndex(i);
                slotsProperty.GetArrayElementAtIndex(i).stringValue = slots[i];
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>
        /// テスト後始末専用: overlay 操作で予約された自動保存を解除し、破棄時の同期フラッシュで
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
