using System.Collections.Generic;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Integration
{
    [TestFixture]
    [MediumTest]
    public sealed class SuppressOverlayRegressionTests : SizedTestFixture
    {
        private const float Tolerance = 0.0001f;
        private const string EmotionLayer = "emotion";
        private const string OverlayLayer = "overlay";
        private const string BrowName = "bs_brow";
        private const string EyeMakeupName = "bs_eye_lift";
        private const string EyeBlinkName = "bs_eye_blink";
        private const string MouthName = "bs_mouth";

        [Test]
        public void LayerOverrideMask_ActiveExpression_SuppressesTargetLayer()
        {
            var blendShapeNames = CreateBlendShapeNames();
            var profile = new FacialProfile(
                "1.0",
                new[]
                {
                    new LayerDefinition(EmotionLayer, 0, ExclusionMode.LastWins),
                    new LayerDefinition(OverlayLayer, 1, ExclusionMode.LastWins),
                },
                new[]
                {
                    new Expression(
                        "smile",
                        "Smile",
                        EmotionLayer,
                        0f,
                        TransitionCurve.Linear,
                        new[] { new BlendShapeMapping(BrowName, 1f) },
                        null,
                        LayerOverrideMask.Bit1),
                    new Expression(
                        "blink",
                        "Blink",
                        OverlayLayer,
                        0f,
                        TransitionCurve.Linear,
                        new[] { new BlendShapeMapping(EyeBlinkName, 1f) }),
                });

            var expressionUseCase = new ExpressionUseCase(profile);
            var triggerSource = new FakeTriggerSource(profile, blendShapeNames);
            var additional = new List<(int layerIdx, IInputSource source)>
            {
                (0, triggerSource),
            };
            using var layerUseCase = new LayerUseCase(profile, expressionUseCase, blendShapeNames, additional);
            expressionUseCase.Activate(profile.FindExpressionById("smile").Value);
            expressionUseCase.Activate(profile.FindExpressionById("blink").Value);
            triggerSource.TriggerOn("smile");

            layerUseCase.UpdateWeights(0f);

            AssertOutput(layerUseCase, 1f, 0f, 0f, 0f);
        }

        private static string[] CreateBlendShapeNames()
        {
            return new[] { BrowName, EyeMakeupName, EyeBlinkName, MouthName };
        }

        private static void AssertOutput(LayerUseCase useCase, params float[] expected)
        {
            var actual = useCase.BlendedOutputSpan;
            Assert.That(actual.Length, Is.EqualTo(expected.Length));

            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(Tolerance),
                    $"BlendShape index {i} did not match.");
            }
        }

        private sealed class FakeTriggerSource : ExpressionTriggerInputSourceBase
        {
            public FakeTriggerSource(FacialProfile profile, string[] blendShapeNames)
                : base(
                    InputSourceId.Parse("input"),
                    blendShapeNames.Length,
                    maxStackDepth: 4,
                    exclusionMode: ExclusionMode.LastWins,
                    blendShapeNames: blendShapeNames,
                    profile: profile)
            {
            }
        }
    }
}
