using Hidano.FacialControl.Editor.Inspector;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Inspector
{
    /// <summary>
    /// 表情の行の注意書き（HID-599）。ボーンのカーブを含む clip では AnimationClip 欄の直後に出し、
    /// 含まない clip では出さない。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class ExpressionClipBoneCurveNoticeTests : SizedTestFixture
    {
        private AnimationClip _boneClip;
        private AnimationClip _blendShapeClip;

        [SetUp]
        public void SetUp()
        {
            _boneClip = new AnimationClip();
            SetCurve(_boneClip, "Armature/Head", typeof(Transform), "m_LocalPosition.y");

            _blendShapeClip = new AnimationClip();
            SetCurve(_blendShapeClip, "Face", typeof(SkinnedMeshRenderer), "blendShape.smile");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_boneClip);
            Object.DestroyImmediate(_blendShapeClip);
        }

        [Test]
        public void Refresh_ClipWithBoneCurves_ShowsNoticeRightAfterClipField()
        {
            var row = CreateRow(out var parameters, out var clipField);

            bool shown = ExpressionClipBoneCurveNotice.Refresh(row, _boneClip);

            var notice = row.Q<HelpBox>(ExpressionClipBoneCurveNotice.ElementName);
            Assert.That(shown, Is.True);
            Assert.That(notice, Is.Not.Null);
            Assert.That(notice.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(notice.text, Is.EqualTo(ExpressionClipBoneCurveNotice.Message));
            Assert.That(parameters.IndexOf(notice), Is.EqualTo(parameters.IndexOf(clipField) + 1));
        }

        [Test]
        public void Refresh_ClipWithoutBoneCurves_ShowsNoNotice()
        {
            var row = CreateRow(out _, out _);

            bool shown = ExpressionClipBoneCurveNotice.Refresh(row, _blendShapeClip);

            Assert.That(shown, Is.False);
            Assert.That(row.Q<HelpBox>(ExpressionClipBoneCurveNotice.ElementName), Is.Null);
        }

        [Test]
        public void Refresh_ClipChangedToOneWithoutBoneCurves_HidesNotice()
        {
            var row = CreateRow(out _, out _);
            ExpressionClipBoneCurveNotice.Refresh(row, _boneClip);

            bool shown = ExpressionClipBoneCurveNotice.Refresh(row, _blendShapeClip);

            var notice = row.Q<HelpBox>(ExpressionClipBoneCurveNotice.ElementName);
            Assert.That(shown, Is.False);
            Assert.That(notice.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [Test]
        public void Refresh_ClipChangedBackToOneWithBoneCurves_ReusesSingleNotice()
        {
            var row = CreateRow(out _, out _);
            ExpressionClipBoneCurveNotice.Refresh(row, _boneClip);
            ExpressionClipBoneCurveNotice.Refresh(row, null);

            ExpressionClipBoneCurveNotice.Refresh(row, _boneClip);

            var notices = row.Query<HelpBox>(ExpressionClipBoneCurveNotice.ElementName).ToList();
            Assert.That(notices.Count, Is.EqualTo(1));
            Assert.That(notices[0].style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void Refresh_RowWithoutClipField_DoesNothing()
        {
            var row = new VisualElement();

            Assert.That(ExpressionClipBoneCurveNotice.Refresh(row, _boneClip), Is.False);
            Assert.That(ExpressionClipBoneCurveNotice.Refresh(null, _boneClip), Is.False);
            Assert.That(row.Q<HelpBox>(ExpressionClipBoneCurveNotice.ElementName), Is.Null);
        }

        [Test]
        public void Refresh_ClipFieldInHorizontalVariantWrapper_InsertsNoticeAfterWrapper()
        {
            // Variant では AnimationClip 欄が上書きトグルと横並びの wrapper に移される（AttachVariantOverrideToggle）。
            var row = CreateRow(out var parameters, out var clipField);
            int index = parameters.IndexOf(clipField);
            var wrapper = new VisualElement();
            wrapper.style.flexDirection = FlexDirection.Row;
            parameters.Insert(index, wrapper);
            wrapper.Add(new Toggle());
            wrapper.Add(clipField);

            ExpressionClipBoneCurveNotice.Refresh(row, _boneClip);

            var notice = row.Q<HelpBox>(ExpressionClipBoneCurveNotice.ElementName);
            Assert.That(notice.parent, Is.SameAs(parameters));
            Assert.That(parameters.IndexOf(notice), Is.EqualTo(parameters.IndexOf(wrapper) + 1));
        }

        private static VisualElement CreateRow(out VisualElement parameters, out VisualElement clipField)
        {
            var row = new VisualElement();
            parameters = new VisualElement();
            row.Add(parameters);
            parameters.Add(new TextField("Name"));
            clipField = new VisualElement { name = FacialCharacterProfileSOInspector.ExpressionRowClipFieldName };
            parameters.Add(clipField);
            parameters.Add(new Label("after"));
            return row;
        }

        private static void SetCurve(AnimationClip clip, string path, System.Type type, string propertyName)
        {
            var binding = EditorCurveBinding.FloatCurve(path, type, propertyName);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f, 1f));
        }
    }
}
