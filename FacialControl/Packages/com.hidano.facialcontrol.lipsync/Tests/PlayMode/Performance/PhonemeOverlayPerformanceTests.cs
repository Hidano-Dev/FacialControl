using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using Hidano.FacialControl.LipSync.Tests.Shared;
using NUnit.Framework;
using Unity.Profiling;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.PlayMode.Performance
{
    [TestFixture]
    [MediumTest]
    public sealed class PhonemeOverlayPerformanceTests : SizedTestFixture
    {
        private const int CharacterCount = 10;
        private const int BlendShapeCount = 25;
        private const int WarmUpFrames = 64;
        private const int MeasuredFrames = 1000;
        private const double FrameDt = 1.0 / 60.0;
        private const string EmotionLayer = "emotion";
        private const string LipSyncLayer = "lipsync";

        private static readonly string[] PhonemeIds = { "A", "I", "U", "E", "O" };

        [Test]
        public void TenCharacters_FivePhonemesEach_PerFrameZeroAllocation()
        {
            var pipelines = new CharacterPipeline[CharacterCount];
            try
            {
                for (int i = 0; i < pipelines.Length; i++)
                {
                    pipelines[i] = CharacterPipeline.CreateLipSyncOnly(i);
                }

                WarmUp(pipelines);
                ForceFullCollection();

                long gcAllocBytes = MeasureHotLoop(pipelines, switchExpressions: false);

                Assert.That(gcAllocBytes, Is.EqualTo(0L),
                    "10 characters x 5 phonemes aggregate hot path reported GC.Alloc: " + gcAllocBytes + " bytes.");
                AssertPipelinesProducedValues(pipelines);
            }
            finally
            {
                DisposeAll(pipelines);
            }
        }

        [Test]
        public void SingleCharacter_FivePhonemesWithOverridesAndSuppression_PerFrameZeroAllocation()
        {
            var pipelines = new[] { CharacterPipeline.CreatePhonemeOverrides(characterIndex: 0) };
            try
            {
                WarmUp(pipelines);
                ForceFullCollection();

                long gcAllocBytes = MeasureHotLoop(pipelines, switchExpressions: false);

                Assert.That(gcAllocBytes, Is.EqualTo(0L),
                    "single character x 5 phoneme overrides aggregate hot path reported GC.Alloc: " + gcAllocBytes + " bytes.");
                AssertPipelinesProducedValues(pipelines);
            }
            finally
            {
                DisposeAll(pipelines);
            }
        }

        [Test]
        public void ExpressionSwitch_PerFrameZeroAllocation()
        {
            var pipelines = new[] { CharacterPipeline.CreatePhonemeOverrides(characterIndex: 0) };
            try
            {
                WarmUp(pipelines);
                ForceFullCollection();

                long gcAllocBytes = MeasureHotLoop(pipelines, switchExpressions: true);

                Assert.That(gcAllocBytes, Is.EqualTo(0L),
                    "expression switch phoneme override aggregate hot path reported GC.Alloc: " + gcAllocBytes + " bytes.");
                AssertPipelinesProducedValues(pipelines);
            }
            finally
            {
                DisposeAll(pipelines);
            }
        }

        private static long MeasureHotLoop(CharacterPipeline[] pipelines, bool switchExpressions)
        {
            using var recorder = ProfilerRecorder.StartNew(
                ProfilerCategory.Memory,
                "GC.Alloc",
                1,
                ProfilerRecorderOptions.SumAllSamplesInFrame
                    | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);

            for (int frame = 0; frame < MeasuredFrames; frame++)
            {
                RunFrame(pipelines, frame, switchExpressions);
            }

            return recorder.LastValue;
        }

        private static void WarmUp(CharacterPipeline[] pipelines)
        {
            for (int frame = 0; frame < WarmUpFrames; frame++)
            {
                RunFrame(pipelines, frame, switchExpressions: true);
            }
        }

        private static void RunFrame(CharacterPipeline[] pipelines, int frame, bool switchExpressions)
        {
            for (int i = 0; i < pipelines.Length; i++)
            {
                CharacterPipeline pipeline = pipelines[i];

                if (switchExpressions)
                {
                    pipeline.ActiveProvider.Active = (frame & 1) == 0
                        ? pipeline.PrimaryExpression
                        : pipeline.SecondaryExpression;
                }

                pipeline.Aggregator.Aggregate(
                    deltaTime: (float)FrameDt,
                    pipeline.Priorities,
                    pipeline.LayerWeights,
                    pipeline.OutputPerLayer);
            }
        }

        private static void AssertPipelinesProducedValues(CharacterPipeline[] pipelines)
        {
            for (int i = 0; i < pipelines.Length; i++)
            {
                ReadOnlySpan<float> values = pipelines[i].OutputPerLayer[0].BlendShapeValues.Span;
                bool hasOutput = false;
                for (int k = 0; k < values.Length; k++)
                {
                    if (values[k] > 0f)
                    {
                        hasOutput = true;
                        break;
                    }
                }

                Assert.That(hasOutput, Is.True, "pipeline " + i + " did not produce phoneme overlay output.");
            }
        }

        private static void DisposeAll(CharacterPipeline[] pipelines)
        {
            for (int i = 0; i < pipelines.Length; i++)
            {
                pipelines[i]?.Dispose();
            }
        }

        private static void ForceFullCollection()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        /// <summary>
        /// 差し替えを持つ表情（primary / secondary）と、既定・差し替え先の口形 Expression を持つ Profile。
        /// </summary>
        private static FacialProfile BuildProfile(int characterIndex)
        {
            var expressions = new List<Expression>
            {
                CreateTriggerExpression(PrimaryId(characterIndex)),
                CreateTriggerExpression(SecondaryId(characterIndex)),
            };
            for (int i = 0; i < PhonemeIds.Length; i++)
            {
                expressions.Add(new Expression(DefaultMouthId(PhonemeIds[i]), PhonemeIds[i], LipSyncLayer));
                expressions.Add(new Expression(TargetMouthId(PrimaryId(characterIndex), PhonemeIds[i]), PhonemeIds[i], LipSyncLayer));
                expressions.Add(new Expression(TargetMouthId(SecondaryId(characterIndex), PhonemeIds[i]), PhonemeIds[i], LipSyncLayer));
            }

            return new FacialProfile(
                schemaVersion: "1.0",
                // 計測するのは lipsync レイヤー 1 つの集約。差し替えを持つ表情のアクティブ判定は stub が返す。
                layers: new[] { new LayerDefinition(LipSyncLayer, 0, ExclusionMode.Blend) },
                expressions: expressions.ToArray());
        }

        private static Expression CreateTriggerExpression(string id)
        {
            var overrides = new PhonemeOverride[PhonemeIds.Length];
            for (int i = 0; i < PhonemeIds.Length; i++)
            {
                overrides[i] = new PhonemeOverride(PhonemeIds[i], TargetMouthId(id, PhonemeIds[i]));
            }

            return new Expression(id, id, EmotionLayer, phonemeOverrides: overrides);
        }

        private static string PrimaryId(int characterIndex) => "primary-" + characterIndex;

        private static string SecondaryId(int characterIndex) => "secondary-" + characterIndex;

        private static string DefaultMouthId(string phonemeId) => "mouth-" + phonemeId;

        private static string TargetMouthId(string triggerId, string phonemeId) => triggerId + "-mouth-" + phonemeId;

        /// <summary>
        /// binding が Profile の PhonemeOverrides から組む差し替え表（音素ごと）と同じものを作る。
        /// </summary>
        private static PhonemeOverrideShape[] CreateOverrideShapes(int characterIndex, int phonemeIndex)
        {
            string phonemeId = PhonemeIds[phonemeIndex];
            string primary = PrimaryId(characterIndex);
            string secondary = SecondaryId(characterIndex);
            return new[]
            {
                new PhonemeOverrideShape(primary, EmotionLayer, TargetMouthId(primary, phonemeId), CreateShapeWeights(phonemeIndex, 0.50f)),
                new PhonemeOverrideShape(secondary, EmotionLayer, TargetMouthId(secondary, phonemeId), CreateShapeWeights(phonemeIndex, 0.25f)),
            };
        }

        private static float[] CreateShapeWeights(int phonemeIndex, float baseWeight)
        {
            var weights = new float[BlendShapeCount];
            weights[phonemeIndex] = baseWeight + (phonemeIndex * 0.05f);
            return weights;
        }

        private static PhonemeSnapshot[] CreatePhonemeSnapshots(int characterIndex)
        {
            var snapshots = new PhonemeSnapshot[PhonemeIds.Length];
            for (int i = 0; i < PhonemeIds.Length; i++)
            {
                var weights = new float[BlendShapeCount];
                weights[i] = 0.35f + (characterIndex * 0.01f);
                snapshots[i] = new PhonemeSnapshot(PhonemeIds[i], weights);
            }

            return snapshots;
        }

        private static Dictionary<string, float> CreateRatios()
        {
            var ratios = new Dictionary<string, float>(PhonemeIds.Length, StringComparer.Ordinal);
            for (int i = 0; i < PhonemeIds.Length; i++)
            {
                ratios[PhonemeIds[i]] = 0.2f;
            }

            return ratios;
        }

        private static void ApplyRatios(FakePhonemeWeightSource source, Dictionary<string, float> ratios)
        {
            source.CurrentVolume = 1f;
            foreach (KeyValuePair<string, float> ratio in ratios)
            {
                source.SetPhonemeWeight(ratio.Key, ratio.Value);
            }
        }

        private sealed class CharacterPipeline : IDisposable
        {
            private readonly ULipSyncProvider _provider;
            private readonly LayerInputSourceRegistry _registry;

            private CharacterPipeline(
                FacialProfile profile,
                StubActiveExpressionProvider activeProvider,
                Expression primaryExpression,
                Expression secondaryExpression,
                List<(int, int, IInputSource)> bindings,
                ULipSyncProvider provider)
            {
                ActiveProvider = activeProvider;
                PrimaryExpression = primaryExpression;
                SecondaryExpression = secondaryExpression;
                _provider = provider;

                _registry = new LayerInputSourceRegistry(profile, BlendShapeCount, bindings);
                Aggregator = new LayerInputSourceAggregator(_registry, BlendShapeCount);
                Priorities = new[] { 0 };
                LayerWeights = new[] { 1f };
                OutputPerLayer = new LayerBlender.LayerInput[1];
            }

            public StubActiveExpressionProvider ActiveProvider { get; }
            public Expression PrimaryExpression { get; }
            public Expression SecondaryExpression { get; }
            public LayerInputSourceAggregator Aggregator { get; }
            public int[] Priorities { get; }
            public float[] LayerWeights { get; }
            public LayerBlender.LayerInput[] OutputPerLayer { get; }

            public static CharacterPipeline CreateLipSyncOnly(int characterIndex)
            {
                FacialProfile profile = BuildProfile(characterIndex);
                var activeProvider = new StubActiveExpressionProvider();
                var weightSource = new FakePhonemeWeightSource();
                var provider = new ULipSyncProvider(
                    weightSource,
                    CreatePhonemeSnapshots(characterIndex),
                    BlendShapeCount);
                ApplyRatios(weightSource, CreateRatios());

                var bindings = new List<(int, int, IInputSource)>(PhonemeIds.Length);
                for (int i = 0; i < PhonemeIds.Length; i++)
                {
                    bindings.Add((
                        0,
                        i,
                        new LipSyncPhonemeOverlayInputSource(
                            InputSourceId.Parse(LipSyncPhonemeOverlayInputSource.ComposeId("lipsync" + characterIndex, PhonemeIds[i])),
                            PhonemeIds[i],
                            provider,
                            BlendShapeCount)));
                }

                return new CharacterPipeline(
                    profile,
                    activeProvider,
                    profile.FindExpressionById(PrimaryId(characterIndex)).Value,
                    profile.FindExpressionById(SecondaryId(characterIndex)).Value,
                    bindings,
                    provider);
            }

            /// <summary>
            /// 差し替えと抑止を解決する本番構成の <see cref="LipSyncPhonemeOverlayInputSource"/> で構成する。
            /// 差し替えは駆動 weight（音素 weight × 音量）で出力されるため、FakePhonemeWeightSource へ ratios を流す。
            /// 抑止係数を 0 より大きくして、毎フレームの抑止係数の参照も計測に含める。
            /// </summary>
            public static CharacterPipeline CreatePhonemeOverrides(int characterIndex)
            {
                FacialProfile profile = BuildProfile(characterIndex);
                Expression primary = profile.FindExpressionById(PrimaryId(characterIndex)).Value;
                Expression secondary = profile.FindExpressionById(SecondaryId(characterIndex)).Value;
                var activeProvider = new StubActiveExpressionProvider { Active = primary };
                var suppression = new ExpressionSuppressionState(profile);
                for (int i = 0; i < PhonemeIds.Length; i++)
                {
                    suppression.SetFactorForTesting(TargetMouthId(primary.Id, PhonemeIds[i]), 0.5f);
                }

                var weightSource = new FakePhonemeWeightSource();
                var provider = new ULipSyncProvider(
                    weightSource,
                    CreatePhonemeSnapshots(characterIndex),
                    BlendShapeCount);
                ApplyRatios(weightSource, CreateRatios());

                var bindings = new List<(int, int, IInputSource)>(PhonemeIds.Length);
                for (int i = 0; i < PhonemeIds.Length; i++)
                {
                    var source = new LipSyncPhonemeOverlayInputSource(
                        InputSourceId.Parse(LipSyncPhonemeOverlayInputSource.ComposeId("lipsync" + characterIndex, PhonemeIds[i])),
                        PhonemeIds[i],
                        provider,
                        BlendShapeCount,
                        DefaultMouthId(PhonemeIds[i]),
                        CreateOverrideShapes(characterIndex, i),
                        activeProvider);
                    source.SetExpressionSuppression(suppression);
                    bindings.Add((0, i, source));
                }

                return new CharacterPipeline(profile, activeProvider, primary, secondary, bindings, provider);
            }

            public void Dispose()
            {
                _provider.Dispose();
                _registry.Dispose();
            }
        }

        private sealed class StubActiveExpressionProvider : IActiveExpressionProvider
        {
            public Expression? Active;

            public Expression? TryGetTopActiveExpression(string layerName)
            {
                return Active;
            }
        }
    }
}
