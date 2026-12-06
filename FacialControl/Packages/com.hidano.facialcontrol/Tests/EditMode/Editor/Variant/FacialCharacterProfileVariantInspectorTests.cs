using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Editor.Inspector;
using Hidano.FacialControl.Editor.Inspector.AdapterBindings;
using Hidano.FacialControl.Editor.Variant;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Variant
{
    /// <summary>
    /// Profile Variant (HID-540) の Inspector の smoke テスト。上書きできない欄がロックされ、
    /// 上書きのトグルが合成に反映されることだけを守る。
    /// </summary>
    /// <remarks>
    /// Inspector の生成と自動保存の予約（EditorApplication.delayCall）を伴うため Medium。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class FacialCharacterProfileVariantInspectorTests : SizedTestFixture
    {
        private const string VariantName = "FacialCharacterProfileVariantInspectorTestVariant";

        private readonly List<Object> _tracked = new List<Object>();
        private UnityEditor.Editor _editor;

        [TearDown]
        public void TearDown()
        {
            if (_editor != null)
            {
                CancelPendingAutoSave(_editor);
                Object.DestroyImmediate(_editor);
                _editor = null;
            }

            for (int i = 0; i < _tracked.Count; i++)
            {
                if (_tracked[i] != null) Object.DestroyImmediate(_tracked[i]);
            }

            _tracked.Clear();
            DeleteStreamingAssetsExport(VariantName);
        }

        private FacialCharacterProfileVariantSO CreateVariant()
        {
            var baseProfile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            baseProfile.name = "Base";
            _tracked.Add(baseProfile);
            baseProfile.Layers.Add(new LayerDefinitionSerializable { name = "emotion" });
            baseProfile.Expressions.Add(new ExpressionSerializable { id = "smile", name = "Smile", layer = "emotion" });
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase>
            {
                new VariantMergerTestBinding { Slug = "osc" },
            });

            var variant = ScriptableObject.CreateInstance<FacialCharacterProfileVariantSO>();
            variant.name = VariantName;
            _tracked.Add(variant);
            variant.BaseProfile = baseProfile;
            FacialCharacterProfileVariantMerger.Sync(variant);
            return variant;
        }

        private VisualElement BuildInspectorRoot(Object target)
        {
            _editor = UnityEditor.Editor.CreateEditor(target, typeof(FacialCharacterProfileSOInspector));
            return _editor.CreateInspectorGUI();
        }

        [Test]
        public void CreateInspectorGUI_Variant_ShowsHeaderAndLocksStructure()
        {
            var variant = CreateVariant();

            var root = BuildInspectorRoot(variant);

            Assert.That(root.Q(FacialCharacterProfileSOInspector.VariantHeaderName), Is.Not.Null);
            Assert.That(root.Q<Foldout>(FacialCharacterProfileSOInspector.LayersFoldoutName).enabledSelf, Is.False);
            Assert.That(root.Q(FacialCharacterProfileSOInspector.ExpressionRowNameFieldName).enabledSelf, Is.False);
            Assert.That(root.Q(FacialCharacterProfileSOInspector.ExpressionRowClipFieldName).enabledSelf, Is.False);
            var clipToggle = root.Q<Toggle>(FacialCharacterProfileSOInspector.ExpressionRowClipFieldName
                                            + FacialCharacterProfileSOInspector.VariantOverrideToggleNameSuffix);
            Assert.That(clipToggle, Is.Not.Null);
            Assert.That(clipToggle.value, Is.False);
            Assert.That(root.Q<Button>(FacialCharacterProfileSOInspector.ExpressionLibraryAddButtonName).style.display.value,
                Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void ClipOverrideToggle_TurnedOn_RecordsOverrideAndUnlocksField()
        {
            var variant = CreateVariant();
            var root = BuildInspectorRoot(variant);
            var clipToggle = root.Q<Toggle>(FacialCharacterProfileSOInspector.ExpressionRowClipFieldName
                                            + FacialCharacterProfileSOInspector.VariantOverrideToggleNameSuffix);

            // panel 未接続のトグルは ChangeEvent が配送されないため、トグルが持つ処理を直接呼ぶ。
            Assert.That(clipToggle.userData, Is.InstanceOf<Action<bool>>());
            ((Action<bool>)clipToggle.userData)(true);

            var record = variant.FindExpressionOverride("smile");
            Assert.That(record, Is.Not.Null);
            Assert.That(record.overrideAnimationClip, Is.True);
            // panel 未接続なので表示はその場で作り直される。
            Assert.That(root.Q(FacialCharacterProfileSOInspector.ExpressionRowClipFieldName).enabledSelf, Is.True);
        }

        [Test]
        public void CreateInspectorGUI_Variant_InheritedBindingShowsFieldOverridesAndCannotBeRemoved()
        {
            var variant = CreateVariant();

            var root = BuildInspectorRoot(variant);

            var overrides = root.Q<Foldout>(className: AdapterBindingsListView.VariantOverridesFoldoutClassName);
            Assert.That(overrides, Is.Not.Null);
            Assert.That(overrides.Q<Toggle>("adapter-binding-variant-override-_port"), Is.Not.Null);
            var removeButton = root.Q<Button>(className: AdapterBindingsListView.HeaderRemoveButtonClassName);
            Assert.That(removeButton.enabledSelf, Is.False);
        }

        [Test]
        public void CreateInspectorGUI_NormalProfile_HasNoVariantHeader()
        {
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            profile.name = VariantName;
            _tracked.Add(profile);

            var root = BuildInspectorRoot(profile);

            Assert.That(root.Q(FacialCharacterProfileSOInspector.VariantHeaderName), Is.Null);
        }

        private static void CancelPendingAutoSave(UnityEditor.Editor editor)
        {
            const BindingFlags instanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
            var flush = typeof(FacialCharacterProfileSOInspector).GetMethod("FlushAutoSave", instanceNonPublic);
            if (flush != null)
            {
                var del = (EditorApplication.CallbackFunction)Delegate.CreateDelegate(
                    typeof(EditorApplication.CallbackFunction), editor, flush);
                EditorApplication.delayCall -= del;
            }

            typeof(FacialCharacterProfileSOInspector).GetField("_autoSavePending", instanceNonPublic)?.SetValue(editor, false);
        }

        private static void DeleteStreamingAssetsExport(string profileName)
        {
            string exportDir = Path.Combine(
                UnityEngine.Application.streamingAssetsPath,
                FacialCharacterProfileSO.StreamingAssetsRootFolder,
                profileName);
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, recursive: true);
            if (File.Exists(exportDir + ".meta")) File.Delete(exportDir + ".meta");
        }
    }
}
