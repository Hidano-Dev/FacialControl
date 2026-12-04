using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Adapters.InputSources
{
    /// <summary>
    /// 目線バイアス (HID-532): 目線の入力 y から「Expression の適用度 × バイアス量」を引き、-1..1 に収める。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class GazeExpressionBiasTests : SizedTestFixture
    {
        [Test]
        public void ApplyToY_WeightedExpression_SubtractsWeightTimesAmount()
        {
            var channel = MakeChannel(("blink", 0.4f));
            var weights = new StubWeights(("blink", 0.5f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0.3f);

            Assert.That(y, Is.EqualTo(0.3f - (0.5f * 0.4f)).Within(1e-6f));
        }

        [Test]
        public void ApplyToY_MultipleEntries_SubtractsSum()
        {
            var channel = MakeChannel(("blink", 0.4f), ("smile", 0.2f));
            var weights = new StubWeights(("blink", 1f), ("smile", 0.5f));

            float y = GazeExpressionBias.ApplyToY(channel, weights, 0f);

            Assert.That(y, Is.EqualTo(-(0.4f + 0.1f)).Within(1e-6f));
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
