using System;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// <see cref="SourceOutputFrame"/> の記録からの復元 API（HID-581。REC の読み出しと HID-582 の再生が使う）を確かめる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class SourceOutputFrameRestoreTests : SizedTestFixture
    {
        private static readonly string[] ExpressionIds = { "smile", "angry", "blink" };

        private static SourceOutputFrame CreateFrame()
        {
            return new SourceOutputFrame(layerCount: 2, slotsPerLayer: 2, blendShapeCount: 3, ExpressionIds);
        }

        [Test]
        public void BeginRestoredFrame_SetsFrameIndexAndDeltaTime_AndClearsPresence()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.RestoreSlot(0, 0, "a", InputSourceType.ValueProvider, true, new[] { 1f }, new[] { true }, false, default);

            frame.BeginRestoredFrame(41, 0.02f);

            Assert.That(frame.FrameIndex, Is.EqualTo(41));
            Assert.That(frame.DeltaTime, Is.EqualTo(0.02f));
            Assert.That(frame.IsSlotPresent(0, 0), Is.False);
        }

        [Test]
        public void RestoreSlot_ShortSpans_FillsRestWithZero()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.BeginRestoredFrame(0, 0.1f);

            frame.RestoreSlot(1, 1, "osc", InputSourceType.ValueProvider, true,
                new[] { 0.5f, 0.25f }, new[] { true }, true, new[] { 0.75f });

            Assert.That(frame.IsSlotPresent(1, 1), Is.True);
            Assert.That(frame.GetSlotId(1, 1), Is.EqualTo("osc"));
            Assert.That(frame.GetSlotType(1, 1), Is.EqualTo(InputSourceType.ValueProvider));
            Assert.That(frame.IsSlotValid(1, 1), Is.True);
            Assert.That(frame.GetSlotValues(1, 1).ToArray(), Is.EqualTo(new[] { 0.5f, 0.25f, 0f }));
            Assert.That(frame.GetSlotContributeMask(1, 1).ToArray(), Is.EqualTo(new[] { true, false, false }));
            Assert.That(frame.SlotProvidesCoverage(1, 1), Is.True);
            Assert.That(frame.GetSlotCoverage(1, 1).ToArray(), Is.EqualTo(new[] { 0.75f, 0f, 0f }));
        }

        [Test]
        public void RestoreSlotExpressionWeights_HandledOnly_ReadBackThroughTryGet()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.BeginRestoredFrame(0, 0.1f);
            frame.RestoreSlot(0, 1, "input", InputSourceType.ExpressionTrigger, true, default, default, false, default);

            frame.RestoreSlotExpressionWeights(0, 1, true,
                new[] { false, true, false }, new[] { 0f, 0.6f, 0f }, new[] { 0f, 0.3f, 0f });

            Assert.That(frame.SlotHasExpressionWeights(0, 1), Is.True);
            Assert.That(frame.TryGetSlotExpressionWeight(0, 1, 0, out _), Is.False);
            Assert.That(frame.TryGetSlotExpressionWeight(0, 1, 1, out float weight), Is.True);
            Assert.That(weight, Is.EqualTo(0.6f));
            Assert.That(frame.TryGetSlotSuppressedExpressionWeight(0, 1, 1, out float suppressed), Is.True);
            Assert.That(suppressed, Is.EqualTo(0.3f));
        }

        [Test]
        public void RestoreSlotExpressionWeights_NoWeights_ClearsPreviousWeights()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.BeginRestoredFrame(0, 0.1f);
            frame.RestoreSlot(0, 0, "input", InputSourceType.ExpressionTrigger, true, default, default, false, default);
            frame.RestoreSlotExpressionWeights(0, 0, true, new[] { true, true, true }, new[] { 1f, 1f, 1f }, new[] { 1f, 1f, 1f });

            frame.RestoreSlotExpressionWeights(0, 0, false, default, default, default);

            Assert.That(frame.SlotHasExpressionWeights(0, 0), Is.False);
            Assert.That(frame.TryGetSlotExpressionWeight(0, 0, 0, out _), Is.False);
        }

        [Test]
        public void RestoreSlotActiveExpressions_OutOfRangeHandles_AreDropped()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.BeginRestoredFrame(0, 0.1f);
            frame.RestoreSlot(0, 0, "input", InputSourceType.ExpressionTrigger, true, default, default, false, default);

            frame.RestoreSlotActiveExpressions(0, 0, new[] { 2, 7, 0 });

            Assert.That(frame.GetSlotActiveExpressionCount(0, 0), Is.EqualTo(2));
            Assert.That(frame.GetSlotActiveExpressionHandle(0, 0, 0), Is.EqualTo(2));
            Assert.That(frame.GetSlotActiveExpressionHandle(0, 0, 1), Is.EqualTo(0));
        }

        [Test]
        public void RestoreSystem1Activated_ReadsBackHandles()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.BeginRestoredFrame(0, 0.1f);

            frame.RestoreSystem1Activated(new[] { 1, 2 });

            Assert.That(frame.System1ActivatedCount, Is.EqualTo(2));
            Assert.That(frame.GetSystem1ActivatedHandle(1), Is.EqualTo(2));
        }

        [Test]
        public void RestoreStateSource_ReadsBackWeightsAndActiveSet()
        {
            SourceOutputFrame frame = CreateFrame();
            frame.EnsureStateSourceCapacity(1);
            frame.BeginRestoredFrame(0, 0.1f);

            frame.RestoreStateSource(0, new[] { true, false, false }, new[] { 0.4f, 0f, 0f }, new[] { 0 });
            frame.SetStateSourceCount(1);

            Assert.That(frame.StateSourceCapacity, Is.EqualTo(1));
            Assert.That(frame.StateSourceCount, Is.EqualTo(1));
            Assert.That(frame.TryGetStateSourceExpressionWeight(0, 0, out float weight), Is.True);
            Assert.That(weight, Is.EqualTo(0.4f));
            Assert.That(frame.GetStateSourceActiveExpressionCount(0), Is.EqualTo(1));
            Assert.That(frame.GetStateSourceActiveExpressionHandle(0, 0), Is.EqualTo(0));
        }

        [Test]
        public void RestoreStateSource_BeyondCapacity_Throws()
        {
            SourceOutputFrame frame = CreateFrame();

            Assert.Throws<ArgumentOutOfRangeException>(
                () => frame.RestoreStateSource(0, default, default, default));
        }
    }
}
