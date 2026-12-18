using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Adapters.InputSources
{
    /// <summary>
    /// 目線バイアス (HID-532): 目線の入力 y から「Expression の適用度 × バイアス量」を引き、-1..1 に収める。
    /// バイアス量 (amount) 1 は入力 y の上下の幅 2 にあたる (HID-600)。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class GazeExpressionBiasTests : SizedTestFixture
    {
        [Test]
        public void ApplyToY_WeightedExpression_SubtractsWeightTimesAmountTimesTwo()
        {
            var channel = MakeChannel(("blink", 0.4f));
            var weights = new StubWeights(("blink", 0.5f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f - (0.5f * 0.4f * 2f)).Within(1e-6f));
        }

        [Test]
        public void ApplyToY_FullAmountFromTopOfRange_ReachesBottomOfRange()
        {
            // amount 1 は上下の幅いっぱい: 上端 (+1) を見ていても下端 (-1) まで下がる。
            var channel = MakeChannel(("blink", 1f));
            var weights = new StubWeights(("blink", 1f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 1f);

            Assert.That(y, Is.EqualTo(-1f));
        }

        [Test]
        public void ToInputAmount_ProfileAmount_IsDoubled()
        {
            Assert.That(GazeExpressionBias.ToInputAmount(0.3f), Is.EqualTo(0.6f));
            Assert.That(GazeExpressionBias.ToInputAmount(1f), Is.EqualTo(2f));
        }

        [Test]
        public void ApplyToYFromSnapshot_RecordedAmount_IsSubtractedAsIs()
        {
            // 記録の設定の量は「入力 y から引く量」。Profile の amount と違って 2 倍にしない (変更前の記録を同じ見た目で再生する)。
            var channel = new GazeChannelConfigSnapshot(
                "gaze", 10f, 10f, 10f, 10f, new[] { new GazeBiasConfigSnapshot("blink", 0.4f) });
            var weights = new StubWeights(("blink", 0.5f));

            float y = GazeExpressionBias.ApplyToYFromSnapshot(channel, weights, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f - (0.5f * 0.4f)).Within(1e-6f));
        }

        [Test]
        public void ApplyToYFromSnapshot_AmountFromToInputAmount_MatchesApplyToYBitExact()
        {
            // 記録の開始時に ToInputAmount で固めた量で計算すると、ライブの計算と同じ値になる。
            var live = MakeChannel(("blink", 0.3f), ("smile", 0.7f));
            var recorded = new GazeChannelConfigSnapshot(
                "gaze",
                10f,
                10f,
                10f,
                10f,
                new[]
                {
                    new GazeBiasConfigSnapshot("blink", GazeExpressionBias.ToInputAmount(0.3f)),
                    new GazeBiasConfigSnapshot("smile", GazeExpressionBias.ToInputAmount(0.7f)),
                });
            var weights = new StubWeights(("blink", 0.37f), ("smile", 0.11f));

            float expected = GazeExpressionBias.ApplyToY(live, weights, 0.45f);
            float actual = GazeExpressionBias.ApplyToYFromSnapshot(recorded, weights, 0.45f);

            Assert.That(actual, Is.EqualTo(expected));
        }

        [Test]
        public void ApplyToY_MultipleEntries_SubtractsSum()
        {
            var channel = MakeChannel(("blink", 0.3f), ("smile", 0.2f));
            var weights = new StubWeights(("blink", 1f), ("smile", 0.5f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0f);

            Assert.That(y, Is.EqualTo(-(0.3f + 0.1f) * 2f).Within(1e-6f));
        }

        [Test]
        public void ApplyToY_ResultBelowRange_ClampsToMinusOne()
        {
            var channel = MakeChannel(("blink", 1f));
            var weights = new StubWeights(("blink", 1f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, -0.5f);

            Assert.That(y, Is.EqualTo(-1f));
        }

        [Test]
        public void ApplyToY_ExpressionNotHandled_ReturnsInputUnchanged()
        {
            var channel = MakeChannel(("blink", 0.4f));
            var weights = new StubWeights();

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f));
        }

        [Test]
        public void ApplyToY_NullWeightSource_ReturnsInputUnchanged()
        {
            var channel = MakeChannel(("blink", 0.4f));

            float y = GazeExpressionBias.ApplyToY(channel, null, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f));
        }

        [Test]
        public void ApplyToY_EmptyOrNullEntries_AreIgnored()
        {
            var channel = new GazeChannel { id = "gaze" };
            channel.expressionBiases.Add(null);
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = string.Empty, amount = 1f });
            var weights = new StubWeights((string.Empty, 1f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f));
        }

        [Test]
        public void HasEntries_NoEntries_ReturnsFalse()
        {
            Assert.That(GazeExpressionBias.HasEntries(new GazeChannel { id = "gaze" }), Is.False);
            Assert.That(GazeExpressionBias.HasEntries(null), Is.False);
        }

        [Test]
        public void HasEntries_WithEntry_ReturnsTrue()
        {
            Assert.That(GazeExpressionBias.HasEntries(MakeChannel(("blink", 0.4f))), Is.True);
        }

        [Test]
        public void Clone_ExpressionBiases_AreDeepCopied()
        {
            var channel = MakeChannel(("blink", 0.4f));

            GazeChannel clone = channel.Clone();
            clone.expressionBiases[0].amount = 0.9f;
            clone.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "smile", amount = 0.1f });

            Assert.That(channel.expressionBiases.Count, Is.EqualTo(1));
            Assert.That(channel.expressionBiases[0].amount, Is.EqualTo(0.4f));
        }

        private static GazeChannel MakeChannel(params (string id, float amount)[] entries)
        {
            var channel = new GazeChannel { id = "gaze" };
            for (int i = 0; i < entries.Length; i++)
            {
                channel.expressionBiases.Add(new GazeExpressionBiasEntry
                {
                    expressionId = entries[i].id,
                    amount = entries[i].amount,
                });
            }

            return channel;
        }

        private sealed class StubWeights : IExpressionWeightSource
        {
            private readonly Dictionary<string, float> _weights = new Dictionary<string, float>();

            public StubWeights(params (string id, float weight)[] weights)
            {
                for (int i = 0; i < weights.Length; i++)
                {
                    _weights[weights[i].id] = weights[i].weight;
                }
            }

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                return _weights.TryGetValue(expressionId ?? string.Empty, out weight);
            }
        }
    }
}
