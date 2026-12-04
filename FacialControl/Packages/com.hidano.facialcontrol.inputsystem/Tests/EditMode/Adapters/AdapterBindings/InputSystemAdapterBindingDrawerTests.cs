using System.Collections.Generic;
using System.Reflection;
using Hidano.FacialControl.Adapters.AdapterBindings.InputSystem;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.InputSystem.Adapters.ScriptableObject;
using Hidano.FacialControl.InputSystem.Editor.AdapterBindings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Hidano.FacialControl.Testing;
using InputBindingMode = Hidano.FacialControl.InputSystem.Adapters.ScriptableObject.BindingMode;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.InputSystem.Tests.EditMode.Adapters.AdapterBindings
{
    /// <summary>
    /// <see cref="InputSystemAdapterBindingDrawer"/> の smoke テスト。
    /// 「CreatePropertyGUI が例外なく生成できる」ことと、モードごとの欄の出し分けだけを守る。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public class InputSystemAdapterBindingDrawerTests : SizedTestFixture
    {
        private TestProfileSO _profileSo;
        private SerializedObject _serializedObject;

        [TearDown]
        public void TearDown()
        {
            _serializedObject?.Dispose();
            _serializedObject = null;

            if (_profileSo != null)
            {
                Object.DestroyImmediate(_profileSo);
                _profileSo = null;
            }
        }

        [Test]
        public void CreatePropertyGUI_ProfileBinding_ReturnsRootWithoutThrowing()
        {
            _profileSo = ScriptableObject.CreateInstance<TestProfileSO>();
            _profileSo.WritableAdapterBindings.Add(CreateBinding(InputBindingMode.Overlay));
            SerializedProperty bindingProperty = CreateProfileBindingProperty(_profileSo);

            VisualElement root = null;
            Assert.DoesNotThrow(() => root = new InputSystemAdapterBindingDrawer().CreatePropertyGUI(bindingProperty));

            Assert.That(root, Is.Not.Null);
            Assert.That(root.Q<ListView>(InputSystemAdapterBindingDrawer.ExpressionBindingsListName), Is.Not.Null);
        }

        // 応答カーブ (HID-427): Analog / Overlay の行でだけ表示する
        [TestCase(InputBindingMode.Overlay, DisplayStyle.Flex)]
        [TestCase(InputBindingMode.Analog, DisplayStyle.Flex)]
        [TestCase(InputBindingMode.Normal, DisplayStyle.None)]
        [TestCase(InputBindingMode.Gaze, DisplayStyle.None)]
        public void BindExpressionBindingRow_ResponseCurveField_ShownOnlyForAnalogAndOverlay(
            InputBindingMode mode, DisplayStyle expected)
        {
            VisualElement row = BindRow(mode);
            var curveField = row.Q<UnityEditor.UIElements.CurveField>(InputSystemAdapterBindingDrawer.ResponseCurveFieldName);

            Assert.That(curveField, Is.Not.Null);
            Assert.That(curveField.style.display.value, Is.EqualTo(expected));
        }

        // 重ね先レイヤー (HID-531): Overlay の行でだけ表示する
        [TestCase(InputBindingMode.Overlay, DisplayStyle.Flex)]
        [TestCase(InputBindingMode.Analog, DisplayStyle.None)]
        [TestCase(InputBindingMode.Normal, DisplayStyle.None)]
        public void BindExpressionBindingRow_OverlayTargetLayerField_ShownOnlyForOverlay(
            InputBindingMode mode, DisplayStyle expected)
        {
            VisualElement row = BindRow(mode);
            var field = row.Q(InputSystemAdapterBindingDrawer.OverlayTargetLayerFieldName);

            Assert.That(field, Is.Not.Null);
            Assert.That(field.style.display.value, Is.EqualTo(expected));
        }

        private VisualElement BindRow(InputBindingMode mode)
        {
            _profileSo = ScriptableObject.CreateInstance<TestProfileSO>();
            _profileSo.WritableAdapterBindings.Add(CreateBinding(mode));
            SerializedProperty bindingProperty = CreateProfileBindingProperty(_profileSo);

            var row = new VisualElement();
            InvokeBindExpressionBindingRow(row, 0, bindingProperty);
            return row;
        }

        private SerializedProperty CreateProfileBindingProperty(TestProfileSO so)
        {
            _serializedObject?.Dispose();
            _serializedObject = new SerializedObject(so);
            _serializedObject.Update();
            SerializedProperty list = _serializedObject.FindProperty("_adapterBindings");
            Assert.That(list, Is.Not.Null);
            Assert.That(list.arraySize, Is.EqualTo(1));
            return list.GetArrayElementAtIndex(0);
        }

        private static InputSystemAdapterBinding CreateBinding(InputBindingMode mode)
        {
            var binding = new InputSystemAdapterBinding();
            binding.Configure(
                asset: null,
                actionMapName: "Expression",
                expressionBindings: new[]
                {
                    new ExpressionBindingEntry
                    {
                        bindingMode = mode,
                        actionName = "RightTrigger",
                        expressionId = "close",
                        overlayTargetLayer = "overlay",
                    },
                });
            return binding;
        }

        // panel 未接続の EditMode で 1 行ぶんの UI を組むために private の行バインドを直接呼ぶ。
        // assert は公開されている要素名と style で行う。
        private static void InvokeBindExpressionBindingRow(
            VisualElement row,
            int index,
            SerializedProperty bindingProperty)
        {
            MethodInfo method = typeof(InputSystemAdapterBindingDrawer).GetMethod(
                "BindExpressionBindingRow",
                BindingFlags.Static | BindingFlags.NonPublic);

            Assert.That(method, Is.Not.Null);
            method.Invoke(null, new object[] { row, index, bindingProperty });
        }

        private sealed class TestProfileSO : FacialCharacterProfileSO
        {
            public List<AdapterBindingBase> WritableAdapterBindings => _adapterBindings;
        }
    }
}
