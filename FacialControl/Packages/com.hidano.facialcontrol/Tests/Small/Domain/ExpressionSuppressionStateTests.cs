using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// <see cref="ExpressionSuppressionState"/> のテスト (HID-531)。
    /// 抑止元の適用度がそのまま止める先の抑止係数になることを守る。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class ExpressionSuppressionStateTests : SizedTestFixture
    {
        private sealed class FakeWeightReader : IExpressionWeightReader
        {
            public readonly Dictionary<string, float> Weights = new Dictionary<string, float>();

            public float ReadExpressionWeight(string expressionId)
            {
                return Weights.TryGetValue(expressionId, out float w) ? w : 0f;
            }
        }

        private static Expression Expr(string id, params string[] suppressed)
        {
            return new Expression(
                id, id, "emotion", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping(id, 1f) },
                suppressedExpressionIds: suppressed);
        }

        private static ExpressionSuppressionState Create(params Expression[] expressions)
        {
            return new ExpressionSuppressionState(new FacialProfile(
                "1.0",
                layers: new[] { new LayerDefinition("emotion", 0, ExclusionMode.Blend) },
                expressions: expressions));
        }

        [Test]
        public void HasSuppressors_NoSuppressList_ReturnsFalse()
        {
            var state = Create(Expr("smile"), Expr("blink"));

            Assert.IsFalse(state.HasSuppressors);
        }

        [Test]
        public void HasSuppressors_OnlySelfOrUnknownTargets_ReturnsFalse()
        {
            var state = Create(Expr("smile", "smile", "missing"));

            Assert.IsFalse(state.HasSuppressors, "自分自身・Profile に無い id は止める先として数えない");
        }

        [Test]
        public void Recompute_SuppressorWeight_BecomesTargetFactor()
        {
            var state = Create(Expr("wink", "blink"), Expr("blink"));
            var reader = new FakeWeightReader();
            reader.Weights["wink"] = 0.4f;

            state.Recompute(reader);

            Assert.IsTrue(state.HasAny);
            Assert.AreEqual(0.4f, state.GetFactor("blink"), 1e-6f);
            Assert.AreEqual(0f, state.GetFactor("wink"), 1e-6f, "抑止元自身は止まらない");
        }

        [Test]
        public void Recompute_MultipleSuppressors_TakesMaxWeight()
        {
            var state = Create(Expr("wink", "blink"), Expr("sleep", "blink"), Expr("blink"));
            var reader = new FakeWeightReader();
            reader.Weights["wink"] = 0.3f;
            reader.Weights["sleep"] = 0.7f;

            state.Recompute(reader);

            Assert.AreEqual(0.7f, state.GetFactor("blink"), 1e-6f);
        }

        [Test]
        public void Recompute_WeightAboveOne_ClampsToOne()
        {
            var state = Create(Expr("wink", "blink"), Expr("blink"));
            var reader = new FakeWeightReader();
            reader.Weights["wink"] = 1.5f;

            state.Recompute(reader);

            Assert.AreEqual(1f, state.GetFactor("blink"), 1e-6f);
        }

        [Test]
        public void Recompute_SuppressorReleased_ClearsPreviousFactor()
        {
            var state = Create(Expr("wink", "blink"), Expr("blink"));
            var reader = new FakeWeightReader();
            reader.Weights["wink"] = 1f;
            state.Recompute(reader);

            reader.Weights["wink"] = 0f;
            state.Recompute(reader);

            Assert.IsFalse(state.HasAny);
            Assert.AreEqual(0f, state.GetFactor("blink"), 1e-6f);
        }

        [Test]
        public void GetFactor_UnknownOrNullId_ReturnsZero()
        {
            var state = Create(Expr("wink", "blink"), Expr("blink"));
            state.SetFactorForTesting("blink", 1f);

            Assert.AreEqual(0f, state.GetFactor("unknown"));
            Assert.AreEqual(0f, state.GetFactor(null));
        }
    }
}
