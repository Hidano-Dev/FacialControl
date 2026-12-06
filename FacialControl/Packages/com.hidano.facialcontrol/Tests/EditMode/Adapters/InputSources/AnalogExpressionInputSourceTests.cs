using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Tests.EditMode.Adapters.InputSources
{
    /// <summary>
    /// <see cref="AnalogExpressionInputSource"/> の契約テスト。
    /// 構築時に解決した analog source を、<see cref="IRegistryAttachableAnalogConsumer"/> 経由で接続した
    /// registry の Register / Replace / Unregister 通知に追従して差し替えることを検証する。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class AnalogExpressionInputSourceTests : SizedTestFixture
    {
        private const string SlugText = "pad";
        private const string SourceId = "lt";
        private const string ExpressionId = "smile";
        private const float OriginalValue = 0.2f;

        private static readonly string[] BlendShapeNames = { "MouthSmile", "CheekPuff", "JawOpen" };

        private FakeScalarSource _original;
        private FakeRegistry _registry;
        private AdapterSlug _slug;

        [SetUp]
        public void SetUp()
        {
            _original = new FakeScalarSource(SourceId, OriginalValue);
            _registry = new FakeRegistry();
            _slug = AdapterSlug.Parse(SlugText);
        }

        #region 契約型

        [Test]
        public void Type_ImplementsRegistryAttachableAnalogConsumer()
        {
            Assert.That(
                typeof(IRegistryAttachableAnalogConsumer).IsAssignableFrom(typeof(AnalogExpressionInputSource)),
                Is.True,
                "AnalogExpressionInputSource は IRegistryAttachableAnalogConsumer を実装する必要がある。");
        }

        #endregion

        #region Attach 前

        [Test]
        public void TryWriteValues_WithoutAttach_UsesConstructedSource()
        {
            AnalogExpressionInputSource sut = Build();

            Assert.That(sut.IsRegistryAttached, Is.False);
            AssertOutput(sut, OriginalValue);
        }

        #endregion

        #region Replace 追従

        [Test]
        public void AttachRegistry_ThenReplaceWithAnalogSource_WritesReplacedSourceValue()
        {
            AnalogExpressionInputSource sut = Build();
            bool[] maskBefore = SnapshotMask(sut);

            sut.AttachRegistry(_registry, _slug);
            _registry.Replace(_slug, SourceId, new FakeScalarSource("timeline-lt", 0.8f));

            Assert.That(sut.IsRegistryAttached, Is.True);
            AssertOutput(sut, 0.8f);
            CollectionAssert.AreEqual(maskBefore, SnapshotMask(sut), "ContributeMask は差し替えで変わらない。");
        }

        [Test]
        public void AttachRegistry_ThenUnregister_RestoresConstructedSource()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);
            _registry.Replace(_slug, SourceId, new FakeScalarSource("timeline-lt", 0.8f));
            AssertOutput(sut, 0.8f);

            _registry.Unregister(_slug, SourceId);

            AssertOutput(sut, OriginalValue);
        }

        [Test]
        public void AttachRegistry_ThenReplaceWithNonAnalogSource_IgnoresNotification()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);

            _registry.Replace(_slug, SourceId, new FakeNonAnalogSource("plain"));

            AssertOutput(sut, OriginalValue);
        }

        [Test]
        public void AttachRegistry_OtherIdReplaced_DoesNotAffectConsumer()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);

            _registry.Replace(_slug, "rt", new FakeScalarSource("timeline-rt", 0.9f));
            _registry.Replace(AdapterSlug.Parse("other"), SourceId, new FakeScalarSource("other-lt", 0.9f));

            AssertOutput(sut, OriginalValue);
        }

        #endregion

        #region 冪等 / Detach

        [Test]
        public void AttachRegistry_CalledTwiceWithSameRegistry_DoesNotSubscribeAgain()
        {
            AnalogExpressionInputSource sut = Build();

            sut.AttachRegistry(_registry, _slug);
            int afterFirst = _registry.SubscribeCount;
            sut.AttachRegistry(_registry, _slug);

            Assert.That(afterFirst, Is.EqualTo(1), "解決済み binding 1 件につき購読は 1 回。");
            Assert.That(_registry.SubscribeCount, Is.EqualTo(afterFirst), "同じ registry への 2 回目の Attach は no-op。");
            Assert.That(sut.IsRegistryAttached, Is.True);
        }

        [Test]
        public void AttachRegistry_DifferentRegistry_FollowsOnlyNewRegistry()
        {
            AnalogExpressionInputSource sut = Build();
            var second = new FakeRegistry();
            sut.AttachRegistry(_registry, _slug);

            sut.AttachRegistry(second, _slug);
            _registry.Replace(_slug, SourceId, new FakeScalarSource("old-registry", 0.7f));
            AssertOutput(sut, OriginalValue);

            second.Replace(_slug, SourceId, new FakeScalarSource("new-registry", 0.6f));
            AssertOutput(sut, 0.6f);
        }

        [Test]
        public void DetachRegistry_AfterReplace_RestoresConstructedSourceAndIgnoresLaterNotifications()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);
            _registry.Replace(_slug, SourceId, new FakeScalarSource("timeline-lt", 0.8f));
            AssertOutput(sut, 0.8f);

            sut.DetachRegistry();

            Assert.That(sut.IsRegistryAttached, Is.False);
            AssertOutput(sut, OriginalValue);

            _registry.Replace(_slug, SourceId, new FakeScalarSource("timeline-lt-2", 0.9f));
            AssertOutput(sut, OriginalValue);
        }

        [Test]
        public void DetachRegistry_WithoutAttach_IsNoOp()
        {
            AnalogExpressionInputSource sut = Build();

            Assert.DoesNotThrow(() => sut.DetachRegistry());
            Assert.That(sut.IsRegistryAttached, Is.False);
            AssertOutput(sut, OriginalValue);
        }

        [Test]
        public void AttachRegistry_AfterDetach_SubscribesAgainAndFollowsReplace()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);
            sut.DetachRegistry();

            sut.AttachRegistry(_registry, _slug);
            _registry.Replace(_slug, SourceId, new FakeScalarSource("timeline-lt", 0.5f));

            Assert.That(_registry.SubscribeCount, Is.EqualTo(2));
            AssertOutput(sut, 0.5f);
        }

        [Test]
        public void AttachRegistry_NullRegistry_Throws()
        {
            AnalogExpressionInputSource sut = Build();

            Assert.Throws<ArgumentNullException>(() => sut.AttachRegistry(null, _slug));
        }

        #endregion

        #region ヘルパー / フェイク

        #region 応答カーブ (HID-427)

        [Test]
        public void TryWriteValues_WithResponseCurve_WritesCurveEvaluatedValue()
        {
            // 入力 0.2 を 0.2^2 = 0.04 に落とすカーブ (半押しでは表情をあまり出さない)。
            var curve = new UnityEngine.AnimationCurve(
                new UnityEngine.Keyframe(0f, 0f, 0f, 0f),
                new UnityEngine.Keyframe(1f, 1f, 2f, 2f));
            AnalogExpressionInputSource sut = Build(curve);

            AssertOutput(sut, curve.Evaluate(OriginalValue));
            Assert.That(curve.Evaluate(OriginalValue), Is.LessThan(OriginalValue), "前提: カーブで値が下がる");
        }

        [Test]
        public void TryWriteValues_NullOrEmptyResponseCurve_WritesRawValue()
        {
            AssertOutput(Build(null), OriginalValue);
            AssertOutput(Build(new UnityEngine.AnimationCurve()), OriginalValue);
        }

        [Test]
        public void TryWriteValues_CurveMapsInputToZero_DoesNotContribute()
        {
            var flat = UnityEngine.AnimationCurve.Constant(0f, 1f, 0f);
            AnalogExpressionInputSource sut = Build(flat);
            Span<float> output = stackalloc float[BlendShapeNames.Length];

            Assert.That(sut.TryWriteValues(output), Is.False, "カーブ適用後が 0 以下なら寄与しない");
        }

        [Test]
        public void TryWriteValues_AfterReplace_AppliesCurveToReplacedSource()
        {
            // REC / Timeline の乗っ取りは入力値を差し替えるだけで、カーブは消費者側で掛かる。
            var curve = new UnityEngine.AnimationCurve(
                new UnityEngine.Keyframe(0f, 0f, 0f, 0f),
                new UnityEngine.Keyframe(1f, 1f, 2f, 2f));
            AnalogExpressionInputSource sut = Build(curve);
            sut.AttachRegistry(_registry, _slug);

            _registry.Replace(_slug, SourceId, new FakeScalarSource("rec-lt", 0.5f));

            AssertOutput(sut, curve.Evaluate(0.5f));
        }

        [TestCase(-0.5f, -0.5f)]
        [TestCase(0.3f, 0.3f)]
        public void AnalogResponseCurve_NullCurve_ReturnsInput(float input, float expected)
        {
            Assert.That(AnalogResponseCurve.Evaluate(null, input), Is.EqualTo(expected));
        }

        #endregion

        #region Expression の適用度 (HID-530)

        [Test]
        public void Type_ImplementsExpressionWeightSource()
        {
            Assert.That(typeof(IExpressionWeightSource).IsAssignableFrom(typeof(AnalogExpressionInputSource)), Is.True);
        }

        [Test]
        public void TryGetExpressionWeight_BoundExpression_ReturnsCurveTimesScale()
        {
            var curve = new UnityEngine.AnimationCurve(
                new UnityEngine.Keyframe(0f, 0f, 0f, 0f),
                new UnityEngine.Keyframe(1f, 1f, 2f, 2f));
            AnalogExpressionInputSource sut = Build(new AnalogExpressionBinding(SourceId, 0, ExpressionId, 0.5f, curve));

            bool found = sut.TryGetExpressionWeight(ExpressionId, out float weight);

            Assert.That(found, Is.True);
            Assert.That(weight, Is.EqualTo(curve.Evaluate(OriginalValue) * 0.5f).Within(1e-6f));
        }

        [Test]
        public void TryGetExpressionWeight_UnboundExpression_ReturnsFalseWithZero()
        {
            AnalogExpressionInputSource sut = Build();

            Assert.That(sut.TryGetExpressionWeight("angry", out float weight), Is.False);
            Assert.That(weight, Is.EqualTo(0f));
            Assert.That(sut.TryGetExpressionWeight(null, out _), Is.False);
        }

        [Test]
        public void TryGetExpressionWeight_ScaleAboveOne_ClampsToOne()
        {
            _original.Value = 0.8f;
            AnalogExpressionInputSource sut = Build(new AnalogExpressionBinding(SourceId, 0, ExpressionId, 2f));

            sut.TryGetExpressionWeight(ExpressionId, out float weight);

            Assert.That(weight, Is.EqualTo(1f).Within(1e-6f));
        }

        [Test]
        public void TryGetExpressionWeight_AfterReplace_ReadsReplacedSource()
        {
            AnalogExpressionInputSource sut = Build();
            sut.AttachRegistry(_registry, _slug);

            _registry.Replace(_slug, SourceId, new FakeScalarSource("rec-lt", 0.7f));

            sut.TryGetExpressionWeight(ExpressionId, out float weight);
            Assert.That(weight, Is.EqualTo(0.7f).Within(1e-6f), "REC / Timeline が差し替えた入力の適用度を返す");
        }

        [Test]
        public void TryGetExpressionWeight_NegativeInput_ReturnsZero()
        {
            _original.Value = -0.4f;
            AnalogExpressionInputSource sut = Build();

            Assert.That(sut.TryGetExpressionWeight(ExpressionId, out float weight), Is.True);
            Assert.That(weight, Is.EqualTo(0f));
        }

        #endregion

        #region 抑止リスト (HID-531)

        [Test]
        public void TryWriteValues_Suppressed_ScalesOutputByOneMinusFactor()
        {
            AnalogExpressionInputSource sut = Build();
            var suppression = CreateSuppression();
            suppression.SetFactorForTesting(ExpressionId, 0.25f);

            sut.SetExpressionSuppression(suppression);

            AssertOutput(sut, OriginalValue * 0.75f);
        }

        [Test]
        public void TryWriteValues_FullySuppressed_WritesNothing()
        {
            AnalogExpressionInputSource sut = Build();
            var suppression = CreateSuppression();
            suppression.SetFactorForTesting(ExpressionId, 1f);
            sut.SetExpressionSuppression(suppression);

            Span<float> output = stackalloc float[BlendShapeNames.Length];
            output.Clear();
            sut.TryWriteValues(output);

            Assert.That(output[0], Is.EqualTo(0f).Within(1e-6f));
            Assert.That(output[1], Is.EqualTo(0f).Within(1e-6f));
        }

        [Test]
        public void TryGetExpressionWeight_Suppressed_StillReturnsRawWeight()
        {
            // 抑止の連鎖を 1 フレーム遅れで読むため、入力源が返す適用度は抑止前の値のまま。
            AnalogExpressionInputSource sut = Build();
            var suppression = CreateSuppression();
            suppression.SetFactorForTesting(ExpressionId, 1f);
            sut.SetExpressionSuppression(suppression);

            sut.TryGetExpressionWeight(ExpressionId, out float weight);

            Assert.That(weight, Is.EqualTo(OriginalValue).Within(1e-6f));
        }

        private static Hidano.FacialControl.Domain.Services.ExpressionSuppressionState CreateSuppression()
        {
            var profile = new FacialProfile(
                "1.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[] { new Expression(id: ExpressionId, name: "Smile", layer: "emotion") });
            return new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
        }

        #endregion

        #region 下から寄せるモード (HID-544)

        [Test]
        public void ProvidesBlendCoverage_DefaultMode_IsFalse()
        {
            AnalogExpressionInputSource sut = Build();

            Assert.That(sut.ProvidesBlendCoverage, Is.False, "Analog 行（置き換え）は補間率を出さない。");
        }

        [Test]
        public void WriteBlendCoverage_BlendFromLower_WritesScalarOnExpressionBlendShapes()
        {
            AnalogExpressionInputSource sut = Build(
                new AnalogExpressionBinding(SourceId, 0, ExpressionId, 1f), blendFromLower: true);

            Assert.That(sut.ProvidesBlendCoverage, Is.True);
            AssertOutput(sut, OriginalValue);
            float[] coverage = new float[BlendShapeNames.Length];
            sut.WriteBlendCoverage(coverage);

            Assert.That(coverage, Is.EqualTo(new[] { OriginalValue, OriginalValue, 0f }).Within(1e-6f),
                "Expression の BlendShape（値 0 のキーも含む）にトリガー値の補間率を書き、それ以外は 0。");
        }

        [Test]
        public void WriteBlendCoverage_BlendFromLowerAndSuppressed_UsesSuppressedScalar()
        {
            AnalogExpressionInputSource sut = Build(
                new AnalogExpressionBinding(SourceId, 0, ExpressionId, 1f), blendFromLower: true);
            var suppression = CreateSuppression();
            suppression.SetFactorForTesting(ExpressionId, 0.25f);
            sut.SetExpressionSuppression(suppression);

            AssertOutput(sut, OriginalValue * 0.75f);
            float[] coverage = new float[BlendShapeNames.Length];
            sut.WriteBlendCoverage(coverage);

            Assert.That(coverage[0], Is.EqualTo(OriginalValue * 0.75f).Within(1e-6f));
        }

        #endregion

        #region 表情ごとの Overlay の差し替え (HID-544)

        // BlendShape: MouthSmile(0) / CheekPuff(1) / JawOpen(2)。
        // smile = MouthSmile 1 / CheekPuff 0.5、smile_alt = JawOpen 1。
        // jitome（emotion レイヤー、遷移 0.1 秒）がアクティブな間は smile を smile_alt に差し替える。

        [Test]
        public void TryWriteValues_TriggerExpressionActiveFromStart_UsesReplacementShape()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            active.Set("emotion", profile.FindExpressionById("jitome"));

            sut.Tick(0f);
            float[] output = Write(sut);
            float[] coverage = Coverage(sut);

            Assert.That(output, Is.EqualTo(new[] { 0f, 0f, OriginalValue }).Within(1e-6f), "smile_alt の形 × 入力値。");
            Assert.That(coverage, Is.EqualTo(new[] { 0f, 0f, OriginalValue }).Within(1e-6f),
                "差し替え先の BlendShape にだけ補間率を付け、元の smile の BlendShape は下の値のまま。");
        }

        [Test]
        public void TryWriteValues_TriggerExpressionBecomesActive_CrossfadesOverTriggerTransitionDuration()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            sut.Tick(0f);
            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue, OriginalValue * 0.5f, 0f }).Within(1e-6f), "最初は既定の smile。");

            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0.05f);

            // jitome の遷移時間 0.1 秒の半分: smile と smile_alt を半分ずつ。
            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue * 0.5f, OriginalValue * 0.25f, OriginalValue * 0.5f }).Within(1e-5f));
            Assert.That(Coverage(sut), Is.EqualTo(new[] { OriginalValue * 0.5f, OriginalValue * 0.5f, OriginalValue * 0.5f }).Within(1e-5f));

            sut.Tick(0.05f);
            Assert.That(Write(sut), Is.EqualTo(new[] { 0f, 0f, OriginalValue }).Within(1e-5f));
        }

        [Test]
        public void TryWriteValues_TriggerExpressionEnds_CrossfadesBackToDefaultShape()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f);

            active.Set("emotion", null);
            sut.Tick(0.1f);

            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue, OriginalValue * 0.5f, 0f }).Within(1e-5f),
                "差し替えを持つ表情が終われば、その表情の遷移時間で既定の形に戻る。");
        }

        [Test]
        public void TryWriteValues_Replaced_SuppressionOfOverlayExpressionStillApplies()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting(ExpressionId, 1f);
            sut.SetExpressionSuppression(suppression);

            sut.Tick(0f);

            Assert.That(sut.TryWriteValues(new float[BlendShapeNames.Length]), Is.False,
                "Overlay 行の Expression（smile）を止める抑止は、差し替え中も効く。");
        }

        [Test]
        public void TryWriteValues_ReturningFromSuppressedReplacement_DoesNotLeakSuppressedShape()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting("smile_alt", 1f);
            sut.SetExpressionSuppression(suppression);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f);

            active.Set("emotion", null);
            sut.Tick(0.05f);

            // 遷移元（抑止中の smile_alt）の寄与は止め、遷移先（既定の smile）だけを進行率ぶん出す。
            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue * 0.5f, OriginalValue * 0.25f, 0f }).Within(1e-5f));
            Assert.That(Coverage(sut), Is.EqualTo(new[] { OriginalValue * 0.5f, OriginalValue * 0.5f, 0f }).Within(1e-5f));
        }

        [Test]
        public void TryGetExpressionWeight_CrossfadeInterrupted_KeepsEachShapeShare()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            sut.Tick(0f);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0.05f); // smile 0.5 / smile_alt 0.5

            active.Set("emotion", null);
            sut.Tick(0f); // 割り込んで既定へ戻り始めた直後

            sut.TryGetExpressionWeight("smile_alt", out float alt);
            sut.TryGetExpressionWeight(ExpressionId, out float smile);
            Assert.That(alt, Is.EqualTo(OriginalValue * 0.5f).Within(1e-5f), "割り込みの瞬間に寄与率が跳ねない。");
            Assert.That(smile, Is.EqualTo(OriginalValue * 0.5f).Within(1e-5f));
        }

        [Test]
        public void TryWriteValues_CrossfadeInterrupted_SuppressesRemainingReplacementShape()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting("smile_alt", 1f);
            sut.SetExpressionSuppression(suppression);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f);
            active.Set("emotion", null);
            sut.Tick(0.05f); // smile 0.5 / smile_alt 0.5

            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f); // 割り込んで再び差し替え先へ向かい始めた直後

            // 残っている smile_alt の寄与は抑止で止まり、smile の寄与だけが出る。
            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue * 0.5f, OriginalValue * 0.25f, 0f }).Within(1e-5f));
        }

        [Test]
        public void TryWriteValues_ReplacementSuppressed_WritesNothingWhileReplaced()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting("smile_alt", 1f);
            sut.SetExpressionSuppression(suppression);
            active.Set("emotion", profile.FindExpressionById("jitome"));

            sut.Tick(0f);

            Assert.That(sut.TryWriteValues(new float[BlendShapeNames.Length]), Is.False,
                "差し替え先が抑止されていれば、差し替え中は何も出さない。");
        }

        [Test]
        public void TryGetSuppressedExpressionWeight_ReplacementOriginSuppressed_ReturnsZeroForReplacement()
        {
            // Overlay の A（smile）を B（smile_alt）に差し替え中に A が止められたら、B の公開適用度（目線バイアス等）も 0。
            // 抑止係数の計算に使う生の適用度（TryGetExpressionWeight）は変えない。
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting(ExpressionId, 1f);
            sut.SetExpressionSuppression(suppression);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f);

            Assert.That(sut.TryGetSuppressedExpressionWeight("smile_alt", suppression, out float suppressed), Is.True);
            Assert.That(suppressed, Is.EqualTo(0f).Within(1e-6f));
            Assert.That(sut.TryGetExpressionWeight("smile_alt", out float raw), Is.True);
            Assert.That(raw, Is.GreaterThan(0f), "生の適用度は抑止を差し引かない。");
        }

        [Test]
        public void TryGetSuppressedExpressionWeight_OwnExpression_DoesNotApplyOwnSuppression()
        {
            // 自分自身の抑止は呼び出し側（LayerUseCase）が掛けるので、ここでは差し引かない（二重に掛けない）。
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            var suppression = new Hidano.FacialControl.Domain.Services.ExpressionSuppressionState(profile);
            suppression.SetFactorForTesting(ExpressionId, 0.5f);
            sut.SetExpressionSuppression(suppression);
            sut.Tick(0f);

            Assert.That(sut.TryGetSuppressedExpressionWeight(ExpressionId, suppression, out float suppressed), Is.True);
            sut.TryGetExpressionWeight(ExpressionId, out float raw);
            Assert.That(suppressed, Is.EqualTo(raw).Within(1e-6f));
        }

        [Test]
        public void TryWriteValues_AnalogMode_IgnoresOverlayOverrides()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile, blendFromLower: false);
            active.Set("emotion", profile.FindExpressionById("jitome"));

            sut.Tick(0f);

            Assert.That(Write(sut), Is.EqualTo(new[] { OriginalValue, OriginalValue * 0.5f, 0f }).Within(1e-6f),
                "Overlay の差し替えは Overlay 行（下から寄せるモード）だけに効く。");
        }

        [Test]
        public void TryGetExpressionWeight_DuringCrossfade_SplitsWeightByCrossfadeProgress()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            sut.Tick(0f);

            Assert.That(sut.TryGetExpressionWeight("smile_alt", out float altBefore), Is.True);
            Assert.That(altBefore, Is.EqualTo(0f).Within(1e-6f), "差し替え前の差し替え先は 0。");
            Assert.That(sut.TryGetExpressionWeight(ExpressionId, out float smileBefore), Is.True);
            Assert.That(smileBefore, Is.EqualTo(OriginalValue).Within(1e-6f));

            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0.05f);

            // 目線バイアス等が形と同じ速さで動くよう、クロスフェードの進行率で分ける。
            Assert.That(sut.TryGetExpressionWeight("smile_alt", out float altMid), Is.True);
            Assert.That(altMid, Is.EqualTo(OriginalValue * 0.5f).Within(1e-5f));
            Assert.That(sut.TryGetExpressionWeight(ExpressionId, out float smileMid), Is.True);
            Assert.That(smileMid, Is.EqualTo(OriginalValue * 0.5f).Within(1e-5f));

            sut.Tick(0.05f);
            sut.TryGetExpressionWeight("smile_alt", out float altAfter);
            Assert.That(altAfter, Is.EqualTo(OriginalValue).Within(1e-5f));
        }

        [Test]
        public void TryGetExpressionWeight_ReturningToDefault_ReplacementFadesOutGradually()
        {
            var active = new FakeActiveExpressionProvider();
            AnalogExpressionInputSource sut = BuildWithOverride(active, out FacialProfile profile);
            active.Set("emotion", profile.FindExpressionById("jitome"));
            sut.Tick(0f);

            active.Set("emotion", null);
            sut.Tick(0.05f);

            sut.TryGetExpressionWeight("smile_alt", out float altMid);
            Assert.That(altMid, Is.EqualTo(OriginalValue * 0.5f).Within(1e-5f),
                "戻りの遷移中は、差し替え先の形が残っているぶんだけ適用度を残す。");
        }

        [Test]
        public void ContributeMask_WithOverride_CoversDefaultAndReplacementBlendShapes()
        {
            AnalogExpressionInputSource sut = BuildWithOverride(new FakeActiveExpressionProvider(), out _);

            Assert.That(SnapshotMask(sut), Is.EqualTo(new[] { true, true, true }));
        }

        private AnalogExpressionInputSource BuildWithOverride(
            IActiveExpressionProvider active,
            out FacialProfile profile,
            bool blendFromLower = true)
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("overlay", 1, ExclusionMode.Blend),
            };
            var expressions = new[]
            {
                new Expression(ExpressionId, "Smile", "overlay",
                    blendShapeValues: new[]
                    {
                        new BlendShapeMapping("MouthSmile", 1f),
                        new BlendShapeMapping("CheekPuff", 0.5f),
                    }),
                new Expression("smile_alt", "SmileAlt", "overlay",
                    blendShapeValues: new[] { new BlendShapeMapping("JawOpen", 1f) }),
                new Expression("jitome", "Jitome", "emotion", 0.1f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("CheekPuff", 0.2f) },
                    overlayOverrides: new[] { new OverlayOverride(ExpressionId, "smile_alt") }),
            };
            profile = new FacialProfile("1.0", layers, expressions);

            var sources = new Dictionary<string, IAnalogInputSource>(StringComparer.Ordinal)
            {
                { SourceId, _original },
            };

            return new AnalogExpressionInputSource(
                InputSourceId.Parse("overlay.overlay"),
                BlendShapeNames.Length,
                BlendShapeNames,
                profile,
                sources,
                new[] { new AnalogExpressionBinding(SourceId, 0, ExpressionId, 1f) },
                blendFromLower,
                active);
        }

        private static float[] Write(AnalogExpressionInputSource sut)
        {
            var output = new float[BlendShapeNames.Length];
            Assert.That(sut.TryWriteValues(output), Is.True);
            return output;
        }

        private static float[] Coverage(AnalogExpressionInputSource sut)
        {
            var coverage = new float[BlendShapeNames.Length];
            sut.WriteBlendCoverage(coverage);
            return coverage;
        }

        /// <summary>レイヤーごとのアクティブな表情を外から決める <see cref="IActiveExpressionProvider"/> フェイク。</summary>
        private sealed class FakeActiveExpressionProvider : IActiveExpressionProvider
        {
            private readonly Dictionary<string, Expression?> _byLayer = new Dictionary<string, Expression?>(StringComparer.Ordinal);

            public void Set(string layer, Expression? expression)
            {
                _byLayer[layer] = expression;
            }

            public Expression? TryGetTopActiveExpression(string layerName)
            {
                return layerName != null && _byLayer.TryGetValue(layerName, out var e) ? e : null;
            }
        }

        #endregion

        private AnalogExpressionInputSource Build(UnityEngine.AnimationCurve responseCurve)
        {
            return Build(new AnalogExpressionBinding(SourceId, 0, ExpressionId, 1f, responseCurve));
        }

        private AnalogExpressionInputSource Build()
        {
            return Build(new AnalogExpressionBinding(SourceId, 0, ExpressionId, 1f));
        }

        private AnalogExpressionInputSource Build(AnalogExpressionBinding binding, bool blendFromLower = false)
        {
            var layers = new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) };
            var smile = new Expression(
                id: ExpressionId,
                name: "Smile",
                layer: "emotion",
                blendShapeValues: new[]
                {
                    new BlendShapeMapping("MouthSmile", 1f),
                    new BlendShapeMapping("CheekPuff", 0.5f),
                });
            var profile = new FacialProfile("1.0", layers, new[] { smile });

            var sources = new Dictionary<string, IAnalogInputSource>(StringComparer.Ordinal)
            {
                { SourceId, _original },
            };
            var bindings = new[] { binding };

            return new AnalogExpressionInputSource(
                InputSourceId.Parse(AnalogExpressionInputSource.ReservedId),
                BlendShapeNames.Length,
                BlendShapeNames,
                profile,
                sources,
                bindings,
                blendFromLower);
        }

        private static void AssertOutput(AnalogExpressionInputSource sut, float scalar)
        {
            Span<float> output = stackalloc float[BlendShapeNames.Length];
            output.Clear();

            bool wrote = sut.TryWriteValues(output);

            Assert.That(wrote, Is.True);
            Assert.That(output[0], Is.EqualTo(scalar * 1f).Within(1e-6f), "MouthSmile = scalar x 1.0");
            Assert.That(output[1], Is.EqualTo(scalar * 0.5f).Within(1e-6f), "CheekPuff = scalar x 0.5");
            Assert.That(output[2], Is.EqualTo(0f).Within(1e-6f), "JawOpen は Expression に含まれない。");
        }

        private static bool[] SnapshotMask(AnalogExpressionInputSource sut)
        {
            var mask = new bool[sut.ContributeMask.Length];
            sut.ContributeMask.CopyTo(mask, 0);
            return mask;
        }

        /// <summary>
        /// 値を外から差し替えられる 1 軸フェイク。registry に登録できるよう
        /// <see cref="IInputSource"/> と <see cref="IAnalogInputSource"/> の両方を実装する（InputSystem の wrapper と同形）。
        /// </summary>
        private sealed class FakeScalarSource : IInputSource, IAnalogInputSource
        {
            public FakeScalarSource(string id, float value)
            {
                Id = id;
                Value = value;
            }

            public string Id { get; }
            public float Value { get; set; }
            public bool IsValid => true;
            public int AxisCount => 1;
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => 0;
            public BitArray ContributeMask { get; } = new BitArray(0);
            public void Tick(float deltaTime) { }
            public bool TryWriteValues(Span<float> output) => false;

            public bool TryReadScalar(out float value)
            {
                value = Value;
                return true;
            }

            public bool TryReadVector2(out float x, out float y)
            {
                x = Value;
                y = 0f;
                return false;
            }

            public bool TryReadAxes(Span<float> output)
            {
                if (output.Length >= 1) output[0] = Value;
                return output.Length >= 1;
            }
        }

        /// <summary><see cref="IAnalogInputSource"/> ではない <see cref="IInputSource"/>。</summary>
        private sealed class FakeNonAnalogSource : IInputSource
        {
            public FakeNonAnalogSource(string id)
            {
                Id = id;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => 0;
            public BitArray ContributeMask { get; } = new BitArray(0);
            public void Tick(float deltaTime) { }
            public bool TryWriteValues(Span<float> output) => false;
        }

        /// <summary>
        /// Subscribe 回数を記録し、Register / Replace / Unregister で購読者へ同期通知する最小 registry。
        /// 実 <see cref="InputSourceRegistry"/> と同じ通知契約（Register / Replace は新 source、Unregister は null）。
        /// </summary>
        private sealed class FakeRegistry : IInputSourceRegistry
        {
            private readonly Dictionary<string, IInputSource> _entries =
                new Dictionary<string, IInputSource>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<Action<IInputSource>>> _handlers =
                new Dictionary<string, List<Action<IInputSource>>>(StringComparer.Ordinal);
            private readonly List<string> _ids = new List<string>();

            public int SubscribeCount { get; private set; }

            public IReadOnlyList<string> RegisteredIds => _ids;

            public void Register(AdapterSlug slug, IInputSource source) => Set(slug.Value, source);

            public void Replace(AdapterSlug slug, IInputSource source) => Set(slug.Value, source);

            public void Register(AdapterSlug slug, string sub, IInputSource source) => Set(slug.Value + ":" + sub, source);

            public void Replace(AdapterSlug slug, string sub, IInputSource source) => Set(slug.Value + ":" + sub, source);

            public void Unregister(AdapterSlug slug) => Remove(slug.Value);

            public void Unregister(AdapterSlug slug, string sub) => Remove(slug.Value + ":" + sub);

            public bool TryResolve(string layerInputSourceId, out IInputSource source)
            {
                if (string.IsNullOrEmpty(layerInputSourceId))
                {
                    source = null;
                    return false;
                }

                return _entries.TryGetValue(layerInputSourceId, out source);
            }

            public void Subscribe(string id, Action<IInputSource> handler)
            {
                if (string.IsNullOrEmpty(id) || handler == null)
                {
                    return;
                }

                SubscribeCount++;
                if (!_handlers.TryGetValue(id, out List<Action<IInputSource>> list))
                {
                    list = new List<Action<IInputSource>>();
                    _handlers[id] = list;
                }

                list.Add(handler);
            }

            private void Set(string key, IInputSource source)
            {
                if (source == null) throw new ArgumentNullException(nameof(source));
                if (!_entries.ContainsKey(key)) _ids.Add(key);
                _entries[key] = source;
                Notify(key, source);
            }

            private void Remove(string key)
            {
                if (!_entries.Remove(key)) return;
                _ids.Remove(key);
                Notify(key, null);
            }

            private void Notify(string key, IInputSource source)
            {
                if (!_handlers.TryGetValue(key, out List<Action<IInputSource>> list)) return;
                for (int i = 0; i < list.Count; i++)
                {
                    list[i](source);
                }
            }
        }

        #endregion
    }
}
