using Hidano.FacialControl.Editor.Sampling;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Sampling
{
    /// <summary>
    /// <see cref="AnimationClipBoneCurveDetector"/>（HID-599）。表情の clip にボーンのキーがあるかの判定で、
    /// Inspector の注意書きを出すかどうかを決める。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class AnimationClipBoneCurveDetectorTests : SizedTestFixture
    {
        private AnimationClip _clip;

        [SetUp]
        public void SetUp()
        {
            _clip = new AnimationClip();
        }

        [TearDown]
        public void TearDown()
        {
            if (_clip != null) Object.DestroyImmediate(_clip);
        }

        [Test]
        public void ContainsBoneCurves_TransformCurve_ReturnsTrue()
        {
            SetCurve(_clip, "Armature/Head", typeof(Transform), "m_LocalRotation.x");
            SetCurve(_clip, "Face", typeof(SkinnedMeshRenderer), "blendShape.smile");

            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(_clip), Is.True);
        }

        [Test]
        public void ContainsBoneCurves_BlendShapeCurvesOnly_ReturnsFalse()
        {
            SetCurve(_clip, "Face", typeof(SkinnedMeshRenderer), "blendShape.smile");
            SetCurve(_clip, "Face", typeof(SkinnedMeshRenderer), "blendShape.blink");

            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(_clip), Is.False);
        }

        [Test]
        public void ContainsBoneCurves_EmptyClip_ReturnsFalse()
        {
            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(_clip), Is.False);
        }

        [Test]
        public void ContainsBoneCurves_NullClip_ReturnsFalse()
        {
            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves((AnimationClip)null), Is.False);
        }

        [Test]
        public void ContainsBoneCurves_RectTransformBinding_ReturnsTrue()
        {
            // RectTransform は Transform の派生。型の一致ではなく派生も含めて見る。
            var bindings = new[]
            {
                EditorCurveBinding.FloatCurve("Panel", typeof(RectTransform), "m_AnchoredPosition.x"),
            };

            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(bindings), Is.True);
        }

        [TestCase("Neck Nod Down-Up")]
        [TestCase("RootT.y")]
        [TestCase("LeftHand.Thumb.1 Stretched")]
        [TestCase("RightHandQ.w")]
        public void ContainsBoneCurves_HumanoidBoneCurve_ReturnsTrue(string propertyName)
        {
            var bindings = new[] { EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), propertyName) };

            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(bindings), Is.True);
        }

        [Test]
        public void ContainsBoneCurves_AnimatorParameterCurve_ReturnsFalse()
        {
            // Animator のパラメータのカーブはボーンを動かさない。
            var bindings = new[] { EditorCurveBinding.FloatCurve(string.Empty, typeof(Animator), "SmileWeight") };

            Assert.That(AnimationClipBoneCurveDetector.ContainsBoneCurves(bindings), Is.False);
        }

        private static void SetCurve(AnimationClip clip, string path, System.Type type, string propertyName)
        {
            var binding = EditorCurveBinding.FloatCurve(path, type, propertyName);
            AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 1f, 1f));
        }
    }
}
