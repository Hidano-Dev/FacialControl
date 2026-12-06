using System;
using System.Collections.Generic;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using Hidano.FacialControl.LipSync.Tests.Shared;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.PlayMode.Integration
{
    /// <summary>
    /// 表情ごとの口形の差し替え（<see cref="Expression.PhonemeOverrides"/>）と抑止リスト（<see cref="Expression.SuppressedExpressionIds"/>）が、
    /// 実経路（<see cref="ExpressionUseCase"/> のアクティブ表情 + <see cref="LayerUseCase"/> の抑止係数と Aggregator の加重和）で
    /// <see cref="LipSyncPhonemeOverlayInputSource"/> の出力へ正しく作用することを検証する。
    /// </summary>
    /// <remarks>
    /// 差し替えのセマンティクスは「音素の口形の置き換え」であり、静的なオーバーレイ出力ではない。
    /// 駆動 weight（音素 weight × 音量）は既定の口形と同じ値を使い回すため、無音時は差し替え中でも出力されない
    /// （「表情中ずっと 100% 出力」の禁止）。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class PhonemeOverlayPreemptionTests : SizedTestFixture
    {
        private const float Tolerance = 0.0001f;
        private const string EmotionLayer = "emotion";
        private const string LipSyncLayer = "lipsync";
        private const string PhonemeA = "A";
        private const string MouthA = "Mouth_A";
        private const string MouthI = "Mouth_I";
        private const string DefaultMouthA = "mouth_a";
        private const string SmileMouthA = "mouth_a_smile";
        private const float LipSyncDefaultValue = 0.85f;
        private const float OverrideValue = 0.6f;

        private static readonly string[] BlendShapeNames = { MouthA, MouthI };

        [Test]
        public void UpdateWeights_TriggerExpressionActiveFullDrive_SubstitutesShape()
        {
            using Harness harness = CreateHarness();
            harness.Activate("smile");
            harness.WeightSource.SetFrame(1f, (PhonemeA, 1f));

            harness.LayerUseCase.UpdateWeights(0f);

            // 差し替え中は既定の口形 (0.85) の代わりに差し替え先の口形が同じ駆動 weight (1×1) で出る。加算されない。
            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(OverrideValue).Within(Tolerance),
                "差し替え中は差し替え先の口形が既定の口形を置き換えるべき（加算されてはならない）。");
            Assert.That(harness.LayerUseCase.BlendedOutputSpan[1], Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void UpdateWeights_TriggerExpressionActive_ReusesPhonemeDriveWeight()
        {
            using Harness harness = CreateHarness();
            harness.Activate("smile");
            harness.WeightSource.SetFrame(1f, (PhonemeA, 0.5f));

            harness.LayerUseCase.UpdateWeights(0f);

            // 駆動 weight は「既定の口形に流れてきた値」（phonemeWeight × volume）を使い回す。
            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(OverrideValue * 0.5f).Within(Tolerance),
                "差し替え先の口形は既定の口形と同じ駆動 weight（phonemeWeight×volume）でスケールされるべき。");
        }

        [Test]
        public void UpdateWeights_TriggerExpressionActiveAndSilent_ProducesNoOutput()
        {
            using Harness harness = CreateHarness();
            harness.Activate("smile");
            harness.WeightSource.SetFrame(0f, (PhonemeA, 1f));

            harness.LayerUseCase.UpdateWeights(0f);

            // 差し替えは静的オーバーレイではない。無音（volume=0）なら口は閉じたまま。
            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(0f).Within(Tolerance),
                "無音フレームでは差し替え中でも出力されないべき（表情中ずっと 100% 出力の禁止）。");
        }

        [Test]
        public void UpdateWeights_NoTriggerExpressionActive_PreservesDefaultShape()
        {
            using Harness harness = CreateHarness();
            harness.WeightSource.SetFrame(1f, (PhonemeA, 1f));

            harness.LayerUseCase.UpdateWeights(0f);

            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(LipSyncDefaultValue).Within(Tolerance),
                "差し替えを持つ表情がアクティブでなければ、既定の口形がそのまま出るべき。");
        }

        [Test]
        public void UpdateWeights_ExpressionSuppressingDefaultMouthShapeActive_BlocksLipSyncOutput()
        {
            using Harness harness = CreateHarness();
            harness.Activate("smile_closed_mouth");
            harness.WeightSource.SetFrame(1f, (PhonemeA, 1f));

            harness.LayerUseCase.UpdateWeights(0f);

            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(0f).Within(Tolerance),
                "口形 Expression を抑止リストに持つ表情が適用度 1 でアクティブな間、その音素のリップシンク出力は止まるべき。");
        }

        [Test]
        public void UpdateWeights_SuppressorDeactivated_RestoresDefaultShape()
        {
            using Harness harness = CreateHarness();
            harness.Activate("smile_closed_mouth");
            harness.WeightSource.SetFrame(1f, (PhonemeA, 1f));
            harness.LayerUseCase.UpdateWeights(0f);

            harness.Deactivate("smile_closed_mouth");
            harness.LayerUseCase.UpdateWeights(0f);

            Assert.That(harness.LayerUseCase.BlendedOutputSpan[0], Is.EqualTo(LipSyncDefaultValue).Within(Tolerance));
        }

        private static Harness CreateHarness()
        {
            FacialProfile profile = BuildProfile();
            var weightSource = new FakePhonemeWeightSource();
            var expressionUseCase = new ExpressionUseCase(profile);

            var provider = new ULipSyncProvider(
                weightSource,
                new[] { new PhonemeSnapshot(PhonemeA, new[] { LipSyncDefaultValue, 0f }) },
                BlendShapeNames.Length);

            // binding が Profile の smile.PhonemeOverrides (A → mouth_a_smile) から組む差し替え表と同じもの。
            var overrides = new[]
            {
                new PhonemeOverrideShape("smile", EmotionLayer, SmileMouthA, new[] { OverrideValue, 0f }),
            };

            var lipSyncSource = new LipSyncPhonemeOverlayInputSource(
                InputSourceId.Parse(LipSyncPhonemeOverlayInputSource.ComposeId(ULipSyncAdapterBinding.DefaultSlug, PhonemeA)),
                PhonemeA,
                provider,
                BlendShapeNames.Length,
                DefaultMouthA,
                overrides,
                expressionUseCase);

            var additional = new List<(int layerIdx, IInputSource source)>
            {
                (1, lipSyncSource),
            };
            var layerUseCase = new LayerUseCase(profile, expressionUseCase, BlendShapeNames, additional);

            return new Harness(profile, provider, expressionUseCase, layerUseCase, weightSource);
        }

        private static FacialProfile BuildProfile()
        {
            var smile = new Expression(
                id: "smile",
                name: "Smile",
                layer: EmotionLayer,
                phonemeOverrides: new[] { new PhonemeOverride(PhonemeA, SmileMouthA) });
            var smileClosedMouth = new Expression(
                id: "smile_closed_mouth",
                name: "Smile (closed mouth)",
                layer: EmotionLayer,
                suppressedExpressionIds: new[] { DefaultMouthA });
            var mouthA = new Expression(
                id: DefaultMouthA,
                name: "A",
                layer: LipSyncLayer,
                blendShapeValues: new[] { new BlendShapeMapping(MouthA, LipSyncDefaultValue) });
            var mouthASmile = new Expression(
                id: SmileMouthA,
                name: "A (smile)",
                layer: LipSyncLayer,
                blendShapeValues: new[] { new BlendShapeMapping(MouthA, OverrideValue) });

            return new FacialProfile(
                "1.0",
                new[]
                {
                    new LayerDefinition(EmotionLayer, 0, ExclusionMode.LastWins),
                    new LayerDefinition(LipSyncLayer, 1, ExclusionMode.Blend),
                },
                expressions: new[] { smile, smileClosedMouth, mouthA, mouthASmile },
                rendererPaths: null,
                layerInputSources: new[]
                {
                    Array.Empty<InputSourceDeclaration>(),
                    new[]
                    {
                        new InputSourceDeclaration(
                            LipSyncPhonemeOverlayInputSource.ComposeId(ULipSyncAdapterBinding.DefaultSlug, PhonemeA),
                            null),
                    },
                });
        }

        private sealed class Harness : IDisposable
        {
            private readonly FacialProfile _profile;

            public Harness(
                FacialProfile profile,
                ULipSyncProvider provider,
                ExpressionUseCase expressionUseCase,
                LayerUseCase layerUseCase,
                FakePhonemeWeightSource weightSource)
            {
                _profile = profile;
                Provider = provider;
                ExpressionUseCase = expressionUseCase;
                LayerUseCase = layerUseCase;
                WeightSource = weightSource;
            }

            public ULipSyncProvider Provider { get; }

            public ExpressionUseCase ExpressionUseCase { get; }

            public LayerUseCase LayerUseCase { get; }

            public FakePhonemeWeightSource WeightSource { get; }

            public void Activate(string expressionId)
            {
                ExpressionUseCase.Activate(_profile.FindExpressionById(expressionId).Value);
            }

            public void Deactivate(string expressionId)
            {
                ExpressionUseCase.Deactivate(_profile.FindExpressionById(expressionId).Value);
            }

            public void Dispose()
            {
                LayerUseCase.Dispose();
                Provider.Dispose();
            }
        }
    }
}
