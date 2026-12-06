using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using Hidano.FacialControl.LipSync.Tests.Shared;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.PlayMode.Integration
{
    /// <summary>
    /// 表情ごとの口形の差し替え（<see cref="Expression.PhonemeOverrides"/> を解決した <see cref="PhonemeOverrideShape"/>）と
    /// 口形 Expression の抑止を、<see cref="LipSyncPhonemeOverlayInputSource"/> 単体で検証する。
    /// 差し替えは口形の置き換えであり、駆動 weight（音素 weight × 音量）は既定の口形と同じ値を使い回す。
    /// レイヤー集約まで含めた実経路の検証は <see cref="PhonemeOverlayPreemptionTests"/> が担う。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class PhonemeOverlayIntegrationTests : SizedTestFixture
    {
        private const string EmotionLayer = "emotion";
        private const string EyeLayer = "eye";
        private const string MouthA = "Mouth_A";
        private const string MouthI = "Mouth_I";
        private const string DefaultMouthA = "mouth_a";
        private const string DefaultMouthI = "mouth_i";
        private const string SmileMouthA = "mouth_a_smile";
        private const string AngryMouthA = "mouth_a_angry";
        private const string WinkMouthA = "mouth_a_wink";
        private const float Tolerance = 1e-5f;

        private static readonly string[] BlendShapeNames =
        {
            MouthA,
            MouthI,
        };

        private static readonly Expression Smile = new Expression("smile", "Smile", EmotionLayer);
        private static readonly Expression Angry = new Expression("angry", "Angry", EmotionLayer);
        private static readonly Expression Neutral = new Expression("neutral", "Neutral", EmotionLayer);
        private static readonly Expression Wink = new Expression("wink", "Wink", EyeLayer);

        private readonly StubActiveExpressionProvider _activeProvider = new StubActiveExpressionProvider();

        [Test]
        public void TryWriteValues_TriggerExpressionActive_UsesOverrideShape()
        {
            using FrameRig rig = CreateRig();
            _activeProvider.Set(EmotionLayer, Smile);
            rig.SetLipSyncFrame(1f, ("A", 1f));

            Assert.That(rig.DefaultWouldWrite("A"), Is.True);
            Assert.That(rig.DefaultOutput[0], Is.EqualTo(0.35f).Within(Tolerance));

            bool wrote = rig.TryResolve("A");

            // 差し替え先の口形が既定の口形を置き換え、同じ駆動 weight (1×1) で出力される。
            Assert.That(wrote, Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.82f).Within(Tolerance));
            Assert.That(rig.Output[1], Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_TriggerExpressionActive_ScalesOverrideShapeByDriveWeight()
        {
            using FrameRig rig = CreateRig();
            _activeProvider.Set(EmotionLayer, Smile);
            rig.SetLipSyncFrame(0.5f, ("A", 0.5f));

            bool wrote = rig.TryResolve("A");

            // 駆動 weight は「既定の口形に流れてきた値」（0.5×0.5）を使い回す。
            Assert.That(wrote, Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.82f * 0.25f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_TriggerExpressionActiveAndSilent_ProducesNoOutput()
        {
            using FrameRig rig = CreateRig();
            _activeProvider.Set(EmotionLayer, Smile);
            rig.SetLipSyncFrame(0f, ("A", 1f));

            // 差し替えは静的オーバーレイではない。無音フレームでは差し替え中でも出力しない。
            Assert.That(rig.TryResolve("A"), Is.False);
        }

        [Test]
        public void TryWriteValues_NoActiveExpressionOrExpressionWithoutOverride_UsesDefaultShape()
        {
            using FrameRig rig = CreateRig();
            rig.SetLipSyncFrame(1f, ("A", 1f));

            _activeProvider.Set(EmotionLayer, null);
            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.35f).Within(Tolerance));

            _activeProvider.Set(EmotionLayer, Neutral);
            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.35f).Within(Tolerance));
            Assert.That(rig.Output[1], Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_SwitchBetweenTwoTriggerExpressions_ReflectsNewShapeImmediately()
        {
            using FrameRig rig = CreateRig();
            rig.SetLipSyncFrame(1f, ("A", 1f));

            _activeProvider.Set(EmotionLayer, Smile);
            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.82f).Within(Tolerance));

            _activeProvider.Set(EmotionLayer, Angry);
            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.2f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_OverrideOnOtherPhoneme_DoesNotChangeThisPhoneme()
        {
            using FrameRig rig = CreateRig();
            _activeProvider.Set(EmotionLayer, Smile);
            rig.SetLipSyncFrame(1f, ("I", 1f));

            Assert.That(rig.TryResolve("I"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0f).Within(Tolerance));
            Assert.That(rig.Output[1], Is.EqualTo(0.5f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_TriggersActiveOnTwoLayers_FirstListedLayerWins()
        {
            // binding は差し替えを持つ表情のレイヤーの priority が高い順に並べて渡す。先に並んだ方が勝つ。
            using FrameRig rig = CreateRig(winkFirst: true);
            _activeProvider.Set(EmotionLayer, Smile);
            _activeProvider.Set(EyeLayer, Wink);
            rig.SetLipSyncFrame(1f, ("A", 1f));

            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.5f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_DefaultShapeExpressionHalfSuppressed_HalvesOutput()
        {
            using FrameRig rig = CreateRig();
            rig.Suppression.SetFactorForTesting(DefaultMouthA, 0.5f);
            rig.SetLipSyncFrame(1f, ("A", 1f));

            Assert.That(rig.TryResolve("A"), Is.True);
            Assert.That(rig.Output[0], Is.EqualTo(0.35f * 0.5f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_DefaultShapeExpressionFullySuppressed_ProducesNoOutput()
        {
            using FrameRig rig = CreateRig();
            rig.Suppression.SetFactorForTesting(DefaultMouthA, 1f);
            rig.SetLipSyncFrame(1f, ("A", 1f));

            Assert.That(rig.TryResolve("A"), Is.False);
            Assert.That(rig.Output[0], Is.EqualTo(0f).Within(Tolerance));
        }

        [Test]
        public void TryWriteValues_OverrideTargetSuppressed_SuppressesOverrideShapeOnly()
        {
            // 抑止は「いま使っている口形の Expression」で判定する。差し替え中は差し替え先を見る。
            using FrameRig rig = CreateRig();
            _activeProvider.Set(EmotionLayer, Smile);
            rig.SetLipSyncFrame(1f, ("A", 1f));

            rig.Suppression.SetFactorForTesting(DefaultMouthA, 1f);
            Assert.That(rig.TryResolve("A"), Is.True, "既定の口形が抑止されていても、差し替え先は出る。");
            Assert.That(rig.Output[0], Is.EqualTo(0.82f).Within(Tolerance));

            rig.Suppression.SetFactorForTesting(SmileMouthA, 1f);
            Assert.That(rig.TryResolve("A"), Is.False, "差し替え先が抑止されていれば出ない。");
        }

        private FrameRig CreateRig(bool winkFirst = false)
        {
            var smileShape = new PhonemeOverrideShape(Smile.Id, EmotionLayer, SmileMouthA, new[] { 0.82f, 0f });
            var angryShape = new PhonemeOverrideShape(Angry.Id, EmotionLayer, AngryMouthA, new[] { 0.2f, 0f });
            var winkShape = new PhonemeOverrideShape(Wink.Id, EyeLayer, WinkMouthA, new[] { 0.5f, 0f });
            IReadOnlyList<PhonemeOverrideShape> overridesForA = winkFirst
                ? new[] { winkShape, smileShape, angryShape }
                : new[] { smileShape, angryShape };

            var overrides = new Dictionary<string, IReadOnlyList<PhonemeOverrideShape>>(StringComparer.Ordinal)
            {
                { "A", overridesForA },
                { "I", Array.Empty<PhonemeOverrideShape>() },
            };
            var defaults = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "A", DefaultMouthA },
                { "I", DefaultMouthI },
            };

            return new FrameRig(BuildProfile(), _activeProvider, defaults, overrides);
        }

        /// <summary>抑止係数の対象になる口形 Expression だけを持つ Profile。</summary>
        private static FacialProfile BuildProfile()
        {
            return new FacialProfile(
                schemaVersion: "1.0",
                layers: new[]
                {
                    new LayerDefinition(EmotionLayer, 0, ExclusionMode.LastWins),
                    new LayerDefinition(EyeLayer, 1, ExclusionMode.LastWins),
                    new LayerDefinition("lipsync", 2, ExclusionMode.Blend),
                },
                expressions: new[]
                {
                    Smile,
                    Angry,
                    Neutral,
                    Wink,
                    new Expression(DefaultMouthA, "A", "lipsync"),
                    new Expression(DefaultMouthI, "I", "lipsync"),
                    new Expression(SmileMouthA, "A (smile)", "lipsync"),
                    new Expression(AngryMouthA, "A (angry)", "lipsync"),
                    new Expression(WinkMouthA, "A (wink)", "lipsync"),
                });
        }

        private sealed class FrameRig : IDisposable
        {
            private readonly StubActiveExpressionProvider _activeProvider;
            private readonly FakePhonemeWeightSource _weightSource;
            private readonly ULipSyncProvider _provider;
            private readonly IReadOnlyDictionary<string, string> _defaultExpressionIds;
            private readonly IReadOnlyDictionary<string, IReadOnlyList<PhonemeOverrideShape>> _overrides;
            private readonly Dictionary<string, LipSyncPhonemeOverlayInputSource> _resolvingSources =
                new Dictionary<string, LipSyncPhonemeOverlayInputSource>(StringComparer.Ordinal);
            private readonly Dictionary<string, LipSyncPhonemeOverlayInputSource> _plainSources =
                new Dictionary<string, LipSyncPhonemeOverlayInputSource>(StringComparer.Ordinal);

            public FrameRig(
                FacialProfile profile,
                StubActiveExpressionProvider activeProvider,
                IReadOnlyDictionary<string, string> defaultExpressionIds,
                IReadOnlyDictionary<string, IReadOnlyList<PhonemeOverrideShape>> overrides)
            {
                _activeProvider = activeProvider;
                _defaultExpressionIds = defaultExpressionIds;
                _overrides = overrides;
                _weightSource = new FakePhonemeWeightSource();
                _provider = new ULipSyncProvider(
                    _weightSource,
                    new[]
                    {
                        new PhonemeSnapshot("A", new[] { 0.35f, 0f }),
                        new PhonemeSnapshot("I", new[] { 0f, 0.5f }),
                    },
                    BlendShapeNames.Length);
                Suppression = new ExpressionSuppressionState(profile);
                Output = new float[BlendShapeNames.Length];
                DefaultOutput = new float[BlendShapeNames.Length];
            }

            public ExpressionSuppressionState Suppression { get; }

            public float[] Output { get; }

            public float[] DefaultOutput { get; }

            public void SetLipSyncFrame(float volume, params (string PhonemeId, float Weight)[] weights)
            {
                // uLipSync 委譲後の確定 weight/volume を直接与える。
                _weightSource.CurrentVolume = volume;
                for (int i = 0; i < weights.Length; i++)
                {
                    _weightSource.SetPhonemeWeight(weights[i].PhonemeId, weights[i].Weight);
                }
            }

            /// <summary>
            /// 差し替えと抑止を解決する本番構成の <see cref="LipSyncPhonemeOverlayInputSource"/> で音素を評価する。
            /// </summary>
            public bool TryResolve(string phonemeId)
            {
                Array.Clear(Output, 0, Output.Length);
                return GetResolvingSource(phonemeId).TryWriteValues(Output);
            }

            /// <summary>
            /// 差し替えも抑止も持たない source で音素を評価する（「差し替えが無ければ何が出ていたか」の対比用）。
            /// </summary>
            public bool DefaultWouldWrite(string phonemeId)
            {
                Array.Clear(DefaultOutput, 0, DefaultOutput.Length);
                return GetPlainSource(phonemeId).TryWriteValues(DefaultOutput);
            }

            public void Dispose()
            {
                _provider.Dispose();
            }

            private LipSyncPhonemeOverlayInputSource GetResolvingSource(string phonemeId)
            {
                if (_resolvingSources.TryGetValue(phonemeId, out LipSyncPhonemeOverlayInputSource source))
                {
                    return source;
                }

                source = new LipSyncPhonemeOverlayInputSource(
                    InputSourceId.Parse(LipSyncPhonemeOverlayInputSource.ComposeId(ULipSyncAdapterBinding.DefaultSlug, phonemeId)),
                    phonemeId,
                    _provider,
                    BlendShapeNames.Length,
                    _defaultExpressionIds[phonemeId],
                    _overrides[phonemeId],
                    _activeProvider);
                source.SetExpressionSuppression(Suppression);
                _resolvingSources.Add(phonemeId, source);
                return source;
            }

            private LipSyncPhonemeOverlayInputSource GetPlainSource(string phonemeId)
            {
                if (_plainSources.TryGetValue(phonemeId, out LipSyncPhonemeOverlayInputSource source))
                {
                    return source;
                }

                source = new LipSyncPhonemeOverlayInputSource(
                    InputSourceId.Parse(LipSyncPhonemeOverlayInputSource.ComposeId(ULipSyncAdapterBinding.DefaultSlug, phonemeId)),
                    phonemeId,
                    _provider,
                    BlendShapeNames.Length);
                _plainSources.Add(phonemeId, source);
                return source;
            }
        }

        private sealed class StubActiveExpressionProvider : IActiveExpressionProvider
        {
            private readonly Dictionary<string, Expression?> _activeByLayer =
                new Dictionary<string, Expression?>(StringComparer.Ordinal);

            public void Set(string layerName, Expression? expression)
            {
                _activeByLayer[layerName] = expression;
            }

            public Expression? TryGetTopActiveExpression(string layerName)
            {
                return layerName != null && _activeByLayer.TryGetValue(layerName, out Expression? active)
                    ? active
                    : null;
            }
        }
    }
}
