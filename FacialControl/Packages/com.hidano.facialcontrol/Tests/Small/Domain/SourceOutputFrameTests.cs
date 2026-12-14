using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// <see cref="SourceOutputFrame"/>（入力源ごとの出力を 1 フレームぶん持つ事前確保のバッファ。HID-580）の記録と読み出しを確かめる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class SourceOutputFrameTests : SizedTestFixture
    {
        private static readonly string[] ExpressionIds = { "smile", "angry", "blink" };

        private sealed class PlainSource : IInputSource
        {
            private readonly float[] _values;

            public PlainSource(int blendShapeCount, float[] values, bool[] mask)
            {
                BlendShapeCount = blendShapeCount;
                _values = values;
                ContributeMask = mask == null ? null : new BitArray(mask);
            }

            public string Id => "plain";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }
            public int CoverageCalls { get; private set; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                _values.AsSpan(0, Math.Min(output.Length, _values.Length)).CopyTo(output);
                return true;
            }
        }

        private sealed class RichSource : IInputSource, IBlendCoverageSource, ISuppressionAwareExpressionWeightSource, IActiveExpressionIdSource
        {
            public RichSource(int blendShapeCount)
            {
                BlendShapeCount = blendShapeCount;
                ContributeMask = new BitArray(blendShapeCount, true);
            }

            public string Id => "rich";
            public InputSourceType Type => InputSourceType.ExpressionTrigger;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }
            public bool ProvidesBlendCoverage => true;
            public int CoverageCalls { get; private set; }
            public readonly List<string> Active = new List<string>();

            public IReadOnlyList<string> ActiveExpressionIds => Active;

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                output.Fill(0.5f);
                return true;
            }

            public void WriteBlendCoverage(Span<float> coverage)
            {
                CoverageCalls++;
                for (int i = 0; i < coverage.Length; i++) coverage[i] = 0.25f * (i + 1);
            }

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = expressionId == "smile" ? 0.8f : 0f;
                return expressionId == "smile" || expressionId == "angry";
            }

            public bool TryGetSuppressedExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight)
            {
                bool handled = TryGetExpressionWeight(expressionId, out weight);
                weight *= 0.5f;
                return handled;
            }
        }

        private static ExpressionSuppressionState EmptySuppression()
        {
            var profile = new FacialProfile("1.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[] { new Expression("smile", "smile", "emotion") });
            return new ExpressionSuppressionState(profile);
        }

        [Test]
        public void Constructor_Layout_ExposesCountsAndExpressionHandles()
        {
            var frame = new SourceOutputFrame(layerCount: 2, slotsPerLayer: 3, blendShapeCount: 4, ExpressionIds);

            Assert.AreEqual(2, frame.LayerCount);
            Assert.AreEqual(3, frame.SlotsPerLayer);
            Assert.AreEqual(4, frame.BlendShapeCount);
            Assert.AreEqual(3, frame.ExpressionCount);
            Assert.AreEqual(1, frame.FindExpressionHandle("angry"));
            Assert.AreEqual(-1, frame.FindExpressionHandle("unknown"));
            Assert.AreEqual("blink", frame.GetExpressionId(2));
            Assert.AreEqual(-1L, frame.FrameIndex, "記録前はフレーム番号を持たない");
        }

        [Test]
        public void BeginFrame_Twice_NumbersFramesFromZeroAndKeepsDeltaTime()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);

            frame.BeginFrame(0.016f);
            Assert.AreEqual(0L, frame.FrameIndex);
            Assert.AreEqual(0.016f, frame.DeltaTime);

            frame.BeginFrame(0.033f);
            Assert.AreEqual(1L, frame.FrameIndex);
            Assert.AreEqual(0.033f, frame.DeltaTime);
        }

        [Test]
        public void CaptureSlot_ValidSource_RecordsValuesMaskAndValidity()
        {
            var frame = new SourceOutputFrame(2, 2, 3, ExpressionIds);
            var source = new PlainSource(3, new[] { 0.1f, 0.2f, 0.3f }, new[] { true, false, true });
            frame.BeginFrame(0.016f);

            frame.CaptureSlot(1, 1, "user:custom", source, isValid: true, new[] { 0.1f, 0.2f, 0.3f }, suppression: null);

            Assert.IsTrue(frame.IsSlotPresent(1, 1));
            Assert.IsFalse(frame.IsSlotPresent(0, 0));
            Assert.AreEqual("user:custom", frame.GetSlotId(1, 1));
            Assert.AreEqual(InputSourceType.ValueProvider, frame.GetSlotType(1, 1));
            Assert.IsTrue(frame.IsSlotValid(1, 1));
            CollectionAssert.AreEqual(new[] { 0.1f, 0.2f, 0.3f }, frame.GetSlotValues(1, 1).ToArray());
            CollectionAssert.AreEqual(new[] { true, false, true }, frame.GetSlotContributeMask(1, 1).ToArray());
            Assert.IsFalse(frame.SlotProvidesCoverage(1, 1));
            Assert.IsFalse(frame.SlotHasExpressionWeights(1, 1));
            Assert.AreEqual(0, frame.GetSlotActiveExpressionCount(1, 1));
        }

        [Test]
        public void CaptureSlot_InvalidSource_RecordsInvalidWithStructuralMask()
        {
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var source = new PlainSource(2, new[] { 0.9f, 0.9f }, new[] { false, true });
            frame.BeginFrame(0.016f);

            frame.CaptureSlot(0, 0, "x", source, isValid: false, new float[2], suppression: null);

            Assert.IsTrue(frame.IsSlotPresent(0, 0));
            Assert.IsFalse(frame.IsSlotValid(0, 0));
            CollectionAssert.AreEqual(new[] { 0f, 0f }, frame.GetSlotValues(0, 0).ToArray());
            CollectionAssert.AreEqual(new[] { false, true }, frame.GetSlotContributeMask(0, 0).ToArray(),
                "マスクは無効でも構造上の集合として記録する");
        }

        [Test]
        public void CaptureSlot_InvalidCoverageSource_RecordsThatItProvidesCoverageWithoutReadingIt()
        {
            // Aggregator は補間率を出す入力源が無効でも、そのレイヤーを補間率つきで合成する。再生（HID-582）で同じ判定をするため、
            // 補間率を出す入力源かどうかは validity と別に記録する。
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var source = new RichSource(2);
            frame.BeginFrame(0f);

            frame.CaptureSlot(0, 0, "rich", source, isValid: false, new float[2], null);

            Assert.IsTrue(frame.SlotProvidesCoverage(0, 0));
            CollectionAssert.AreEqual(new[] { 0f, 0f }, frame.GetSlotCoverage(0, 0).ToArray());
            Assert.AreEqual(0, source.CoverageCalls, "無効なら補間率は読まない");
        }

        [Test]
        public void CopyFrom_RecordedFrame_CopiesLayoutAndEveryRecord()
        {
            var source = new SourceOutputFrame(2, 2, 2, ExpressionIds);
            source.SetGazeLayout(new[] { "gaze" }, new[] { true });
            source.EnsureStateSourceCapacity(1);
            source.BeginRestoredFrame(7, 0.02f);
            source.RestoreSlot(1, 1, "user", InputSourceType.ValueProvider, true, new[] { 0.1f, 0.2f }, new[] { true, false }, true, new[] { 0.5f, 0f });
            source.RestoreSlotExpressionWeights(1, 1, true, new[] { true, false, true }, new[] { 0.3f, 0f, 0.6f }, new[] { 0.2f, 0f, 0.6f });
            source.RestoreSlotActiveExpressions(1, 1, new[] { 2, 0 });
            source.SetLayerState(1, 0.4f, true);
            source.RestoreSystem1Activated(new[] { 1 });
            source.RestoreStateSource(0, new[] { true, true, false }, new[] { 1f, 0.5f, 0f }, new[] { 1 });
            source.SetStateSourceCount(1);
            source.CaptureGaze(0, true, 0.25f, -0.5f);

            var copy = new SourceOutputFrame(0, 0, 0, null);
            copy.CopyFrom(source);

            Assert.AreEqual(7L, copy.FrameIndex);
            Assert.AreEqual(0.02f, copy.DeltaTime);
            Assert.AreEqual(2, copy.LayerCount);
            Assert.AreEqual(1, copy.FindExpressionHandle("angry"));
            Assert.IsTrue(copy.IsSlotPresent(1, 1));
            Assert.IsFalse(copy.IsSlotPresent(0, 0));
            Assert.AreEqual("user", copy.GetSlotId(1, 1));
            CollectionAssert.AreEqual(new[] { 0.1f, 0.2f }, copy.GetSlotValues(1, 1).ToArray());
            CollectionAssert.AreEqual(new[] { true, false }, copy.GetSlotContributeMask(1, 1).ToArray());
            Assert.IsTrue(copy.SlotProvidesCoverage(1, 1));
            Assert.IsTrue(copy.TryGetSlotSuppressedExpressionWeight(1, 1, 0, out float suppressed));
            Assert.AreEqual(0.2f, suppressed);
            Assert.AreEqual(2, copy.GetSlotActiveExpressionCount(1, 1));
            Assert.AreEqual(0.4f, copy.GetLayerWeight(1));
            Assert.IsTrue(copy.GetLayerParticipates(1));
            Assert.AreEqual(1, copy.GetSystem1ActivatedHandle(0));
            Assert.AreEqual(1, copy.StateSourceCount);
            Assert.IsTrue(copy.TryGetStateSourceExpressionWeight(0, 1, out float stateWeight));
            Assert.AreEqual(0.5f, stateWeight);
            Assert.AreEqual("gaze", copy.GetGazeChannelId(0));
            Assert.AreEqual(-0.5f, copy.GetGazeY(0));

            int version = copy.LayoutVersion;
            copy.CopyFrom(source);
            Assert.AreEqual(version, copy.LayoutVersion, "同じレイアウトなら作り直さない");
        }

        [Test]
        public void LerpFrom_TwoFrames_InterpolatesContinuousValuesAndTakesDiscreteFromTarget()
        {
            var from = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var to = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            from.SetGazeLayout(new[] { "gaze" }, new[] { true });
            to.SetGazeLayout(new[] { "gaze" }, new[] { true });
            from.BeginRestoredFrame(0, 0.1f);
            to.BeginRestoredFrame(1, 0.1f);
            from.RestoreSlot(0, 0, "u", InputSourceType.ValueProvider, true, new[] { 0f, 1f }, new[] { true, true }, false, default);
            to.RestoreSlot(0, 0, "u", InputSourceType.ValueProvider, false, new[] { 1f, 0f }, new[] { true, false }, false, default);
            from.SetLayerState(0, 0f, true);
            to.SetLayerState(0, 1f, false);
            from.CaptureGaze(0, true, 0f, 0f);
            to.CaptureGaze(0, true, 1f, -1f);

            var mixed = new SourceOutputFrame(0, 0, 0, null);
            mixed.LerpFrom(from, to, 0.25f);

            CollectionAssert.AreEqual(new[] { 0.25f, 0.75f }, mixed.GetSlotValues(0, 0).ToArray());
            Assert.IsFalse(mixed.IsSlotValid(0, 0), "validity は補間先のもの");
            CollectionAssert.AreEqual(new[] { true, false }, mixed.GetSlotContributeMask(0, 0).ToArray());
            Assert.AreEqual(0.25f, mixed.GetLayerWeight(0));
            Assert.IsFalse(mixed.GetLayerParticipates(0));
            Assert.AreEqual(0.25f, mixed.GetGazeX(0));
            Assert.AreEqual(-0.25f, mixed.GetGazeY(0));

            mixed.LerpFrom(from, to, 1f);
            CollectionAssert.AreEqual(new[] { 1f, 0f }, mixed.GetSlotValues(0, 0).ToArray(), "t = 1 なら補間先と同じ");
        }

        [Test]
        public void CaptureSlot_NullContributeMask_RecordsAllContributing()
        {
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var source = new PlainSource(2, new[] { 0.1f, 0.1f }, mask: null);
            frame.BeginFrame(0f);

            frame.CaptureSlot(0, 0, "x", source, true, new[] { 0.1f, 0.1f }, null);

            CollectionAssert.AreEqual(new[] { true, true }, frame.GetSlotContributeMask(0, 0).ToArray());
        }

        [Test]
        public void CaptureSlot_RichSource_RecordsCoverageWeightsAndActiveSet()
        {
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var source = new RichSource(2);
            source.Active.Add("angry");
            source.Active.Add("unknown");
            source.Active.Add("smile");
            frame.BeginFrame(0f);

            frame.CaptureSlot(0, 0, "rich", source, true, new[] { 0.5f, 0.5f }, EmptySuppression());

            Assert.IsTrue(frame.SlotProvidesCoverage(0, 0));
            CollectionAssert.AreEqual(new[] { 0.25f, 0.5f }, frame.GetSlotCoverage(0, 0).ToArray());
            Assert.AreEqual(1, source.CoverageCalls, "補間率は 1 フレーム 1 回だけ読む");

            Assert.IsTrue(frame.SlotHasExpressionWeights(0, 0));
            Assert.IsTrue(frame.TryGetSlotExpressionWeight(0, 0, frame.FindExpressionHandle("smile"), out float smile));
            Assert.AreEqual(0.8f, smile);
            Assert.IsTrue(frame.TryGetSlotExpressionWeight(0, 0, frame.FindExpressionHandle("angry"), out float angry));
            Assert.AreEqual(0f, angry);
            Assert.IsFalse(frame.TryGetSlotExpressionWeight(0, 0, frame.FindExpressionHandle("blink"), out _),
                "扱わない Expression は扱わないとして記録する");
            Assert.IsTrue(frame.TryGetSlotSuppressedExpressionWeight(0, 0, frame.FindExpressionHandle("smile"), out float suppressed));
            Assert.AreEqual(0.4f, suppressed, 1e-6f);

            Assert.AreEqual(2, frame.GetSlotActiveExpressionCount(0, 0), "Profile に無い id は記録しない");
            Assert.AreEqual(frame.FindExpressionHandle("angry"), frame.GetSlotActiveExpressionHandle(0, 0, 0));
            Assert.AreEqual(frame.FindExpressionHandle("smile"), frame.GetSlotActiveExpressionHandle(0, 0, 1), "順序（末尾が top）を保つ");
        }

        [Test]
        public void CaptureSlot_SuppressionAwareSourceWithoutSuppression_SuppressedWeightEqualsRaw()
        {
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            frame.BeginFrame(0f);

            frame.CaptureSlot(0, 0, "rich", new RichSource(2), true, new[] { 0.5f, 0.5f }, suppression: null);

            Assert.IsTrue(frame.TryGetSlotSuppressedExpressionWeight(0, 0, frame.FindExpressionHandle("smile"), out float w));
            Assert.AreEqual(0.8f, w);
        }

        [Test]
        public void BeginFrame_AfterCapture_ClearsPresenceOfAllRecords()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);
            frame.SetGazeLayout(new[] { "gaze" }, new[] { true });
            frame.EnsureStateSourceCapacity(1);
            frame.BeginFrame(0f);
            frame.CaptureSlot(0, 0, "x", new PlainSource(1, new[] { 1f }, new[] { true }), true, new[] { 1f }, null);
            frame.CaptureGaze(0, true, 0.1f, 0.2f);
            frame.SetStateSourceCount(1);

            frame.BeginFrame(0f);

            Assert.IsFalse(frame.IsSlotPresent(0, 0));
            Assert.IsFalse(frame.IsGazePresent(0));
            Assert.AreEqual(0, frame.StateSourceCount);
        }

        [Test]
        public void EnsureSlotsPerLayer_Grow_RelayoutsAndBumpsLayoutVersion()
        {
            var frame = new SourceOutputFrame(2, 1, 2, ExpressionIds);
            int version = frame.LayoutVersion;

            frame.EnsureSlotsPerLayer(1);
            Assert.AreEqual(version, frame.LayoutVersion, "容量が足りていれば作り直さない");

            frame.EnsureSlotsPerLayer(3);
            Assert.AreEqual(3, frame.SlotsPerLayer);
            Assert.AreNotEqual(version, frame.LayoutVersion);

            frame.BeginFrame(0f);
            frame.CaptureSlot(1, 2, "late", new PlainSource(2, new[] { 0.3f, 0.4f }, new[] { true, true }), true, new[] { 0.3f, 0.4f }, null);
            CollectionAssert.AreEqual(new[] { 0.3f, 0.4f }, frame.GetSlotValues(1, 2).ToArray());
        }

        [Test]
        public void Relayout_ChangesLayoutAndKeepsFrameCounter()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);
            frame.BeginFrame(0f);
            int version = frame.LayoutVersion;

            frame.Relayout(3, 2, 5, new[] { "a" });

            Assert.AreEqual(3, frame.LayerCount);
            Assert.AreEqual(2, frame.SlotsPerLayer);
            Assert.AreEqual(5, frame.BlendShapeCount);
            Assert.AreEqual(1, frame.ExpressionCount);
            Assert.AreEqual(0, frame.FindExpressionHandle("a"));
            Assert.AreNotEqual(version, frame.LayoutVersion);
            frame.BeginFrame(0f);
            Assert.AreEqual(1L, frame.FrameIndex, "作り直してもフレーム番号は続く");
        }

        [Test]
        public void LayerState_Set_IsReadBack()
        {
            var frame = new SourceOutputFrame(2, 1, 1, ExpressionIds);
            frame.BeginFrame(0f);

            frame.SetLayerState(1, weight: 0.4f, participates: true);

            Assert.AreEqual(0.4f, frame.GetLayerWeight(1));
            Assert.IsTrue(frame.GetLayerParticipates(1));
            Assert.IsFalse(frame.GetLayerParticipates(0));
        }

        [Test]
        public void CaptureSystem1Activated_RecordsHandlesInOrder()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);
            frame.BeginFrame(0f);
            var active = new List<Expression>
            {
                new Expression("blink", "blink", "emotion"),
                new Expression("smile", "smile", "emotion"),
            };

            frame.CaptureSystem1Activated(active);

            Assert.AreEqual(2, frame.System1ActivatedCount);
            Assert.AreEqual(2, frame.GetSystem1ActivatedHandle(0));
            Assert.AreEqual(0, frame.GetSystem1ActivatedHandle(1));
        }

        [Test]
        public void CaptureStateSource_RecordsActiveSetAndWeights()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);
            frame.EnsureStateSourceCapacity(2);
            frame.BeginFrame(0f);
            var source = new RichSource(1);
            source.Active.Add("smile");

            frame.CaptureStateSource(1, source, source);
            frame.SetStateSourceCount(2);

            Assert.AreEqual(2, frame.StateSourceCount);
            Assert.AreEqual(1, frame.GetStateSourceActiveExpressionCount(1));
            Assert.AreEqual(0, frame.GetStateSourceActiveExpressionHandle(1, 0));
            Assert.IsTrue(frame.TryGetStateSourceExpressionWeight(1, frame.FindExpressionHandle("smile"), out float w));
            Assert.AreEqual(0.8f, w);
        }

        [Test]
        public void Gaze_LayoutAndCapture_IsReadBack()
        {
            var frame = new SourceOutputFrame(1, 1, 1, ExpressionIds);
            frame.SetGazeLayout(new[] { "gaze", "gaze" }, new[] { true, false });
            frame.BeginFrame(0f);

            frame.CaptureGaze(1, isValid: true, x: 0.3f, y: -0.2f);
            frame.CaptureGaze(0, isValid: false, x: 0f, y: 0f);

            Assert.AreEqual(2, frame.GazeCount);
            Assert.AreEqual("gaze", frame.GetGazeChannelId(1));
            Assert.IsFalse(frame.IsGazeLeftEye(1));
            Assert.IsTrue(frame.IsGazePresent(1));
            Assert.IsTrue(frame.IsGazeValid(1));
            Assert.AreEqual(0.3f, frame.GetGazeX(1));
            Assert.AreEqual(-0.2f, frame.GetGazeY(1));
            Assert.IsTrue(frame.IsGazePresent(0));
            Assert.IsFalse(frame.IsGazeValid(0));
        }

        [Test]
        public void CaptureSlot_SteadyState_DoesNotAllocate()
        {
            var frame = new SourceOutputFrame(1, 1, 2, ExpressionIds);
            var source = new RichSource(2);
            source.Active.Add("smile");
            var values = new[] { 0.5f, 0.5f };
            var suppression = EmptySuppression();

            long allocated = Hidano.FacialControl.Tests.Shared.ManagedAllocationProbe.MeasureAllocatedBytes(() =>
            {
                frame.BeginFrame(0.016f);
                frame.CaptureSlot(0, 0, "rich", source, true, values, suppression);
            }, iterations: 200, warmupIterations: 2);

            Assert.AreEqual(0L, allocated, "記録は毎フレームのヒープ確保をしない");
        }
    }
}
