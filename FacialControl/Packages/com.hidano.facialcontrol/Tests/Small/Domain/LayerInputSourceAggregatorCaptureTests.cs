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
    /// <see cref="LayerInputSourceAggregator"/> の記録点（HID-580）: <c>TryWriteValues</c> の直後に、
    /// 全スロットの出力と付随情報が <see cref="SourceOutputFrame"/> に入ることを確かめる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class LayerInputSourceAggregatorCaptureTests : SizedTestFixture
    {
        private const int BlendShapeCount = 3;

        /// <summary>REC を知らない、利用者が書いた想定の最小の入力源。</summary>
        private sealed class UserWrittenSource : IInputSource
        {
            public float Value = 0.4f;
            public bool Valid = true;

            public string Id => "user-source";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => LayerInputSourceAggregatorCaptureTests.BlendShapeCount;
            public BitArray ContributeMask { get; } = new BitArray(new[] { true, true, false });

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                if (!Valid) return false;
                output[0] = Value;
                output[1] = Value * 0.5f;
                return true;
            }
        }

        private sealed class CoverageSource : IInputSource, IBlendCoverageSource
        {
            public int CoverageCalls;

            public string Id => "coverage";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => LayerInputSourceAggregatorCaptureTests.BlendShapeCount;
            public BitArray ContributeMask { get; } = new BitArray(LayerInputSourceAggregatorCaptureTests.BlendShapeCount, true);
            public bool ProvidesBlendCoverage => true;

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                output.Fill(0.3f);
                return true;
            }

            public void WriteBlendCoverage(Span<float> coverage)
            {
                CoverageCalls++;
                coverage.Fill(0.6f);
            }
        }

        private static FacialProfile BuildProfile()
        {
            return new FacialProfile("1.0",
                new[]
                {
                    new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                    new LayerDefinition("mouth", 1, ExclusionMode.Blend),
                },
                new[] { new Expression("smile", "smile", "emotion") });
        }

        [Test]
        public void Aggregate_WithCaptureFrame_RecordsUserWrittenSourceWithoutRegistration()
        {
            var user = new UserWrittenSource();
            var bindings = new List<(int, int, IInputSource)> { (1, 0, user) };
            using var registry = new LayerInputSourceRegistry(BuildProfile(), BlendShapeCount, bindings, new[] { "my-source" });
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);
            var frame = new SourceOutputFrame(registry.LayerCount, registry.MaxSourcesPerLayer, BlendShapeCount, new[] { "smile" });
            aggregator.SetSourceOutputCapture(frame, suppression: null);

            frame.BeginFrame(0.016f);
            aggregator.Aggregate(0.016f, new LayerBlender.LayerInput[2]);

            Assert.IsTrue(frame.IsSlotPresent(1, 0));
            Assert.AreEqual("my-source", frame.GetSlotId(1, 0), "スロットの同定キー（宣言 id）で記録する");
            Assert.IsTrue(frame.IsSlotValid(1, 0));
            CollectionAssert.AreEqual(new[] { 0.4f, 0.2f, 0f }, frame.GetSlotValues(1, 0).ToArray());
            CollectionAssert.AreEqual(new[] { true, true, false }, frame.GetSlotContributeMask(1, 0).ToArray());
        }

        [Test]
        public void Aggregate_SourceTurnsInvalid_RecordsInvalidityWithZeroValues()
        {
            var user = new UserWrittenSource();
            var bindings = new List<(int, int, IInputSource)> { (0, 0, user) };
            using var registry = new LayerInputSourceRegistry(BuildProfile(), BlendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);
            var frame = new SourceOutputFrame(registry.LayerCount, registry.MaxSourcesPerLayer, BlendShapeCount, new[] { "smile" });
            aggregator.SetSourceOutputCapture(frame, null);
            var output = new LayerBlender.LayerInput[2];

            frame.BeginFrame(0.016f);
            aggregator.Aggregate(0.016f, output);
            user.Valid = false;
            frame.BeginFrame(0.016f);
            aggregator.Aggregate(0.016f, output);

            Assert.IsTrue(frame.IsSlotPresent(0, 0));
            Assert.IsFalse(frame.IsSlotValid(0, 0), "無効化（validity）も記録する（HID-578）");
            CollectionAssert.AreEqual(new[] { 0f, 0f, 0f }, frame.GetSlotValues(0, 0).ToArray());
        }

        [Test]
        public void Aggregate_CoverageSource_RecordsCoverageAndReadsItOncePerFrame()
        {
            var coverage = new CoverageSource();
            var bindings = new List<(int, int, IInputSource)> { (0, 0, coverage) };
            using var registry = new LayerInputSourceRegistry(BuildProfile(), BlendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);
            var frame = new SourceOutputFrame(registry.LayerCount, registry.MaxSourcesPerLayer, BlendShapeCount, new[] { "smile" });
            aggregator.SetSourceOutputCapture(frame, null);
            var output = new LayerBlender.LayerInput[2];

            frame.BeginFrame(0.016f);
            aggregator.Aggregate(0.016f, output);

            Assert.AreEqual(1, coverage.CoverageCalls, "記録しても補間率の読み出しは 1 回");
            Assert.IsTrue(frame.SlotProvidesCoverage(0, 0));
            CollectionAssert.AreEqual(new[] { 0.6f, 0.6f, 0.6f }, frame.GetSlotCoverage(0, 0).ToArray());
            Assert.AreEqual(0.6f, output[0].BlendCoverage.Span[0], 1e-6f, "合成の補間率は記録した値と同じ");
        }

        [Test]
        public void Aggregate_CaptureDisabled_LeavesFrameUntouched()
        {
            var user = new UserWrittenSource();
            var bindings = new List<(int, int, IInputSource)> { (0, 0, user) };
            using var registry = new LayerInputSourceRegistry(BuildProfile(), BlendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);
            var frame = new SourceOutputFrame(registry.LayerCount, registry.MaxSourcesPerLayer, BlendShapeCount, new[] { "smile" });
            aggregator.SetSourceOutputCapture(frame, null);
            aggregator.SetSourceOutputCapture(null, null);

            frame.BeginFrame(0.016f);
            aggregator.Aggregate(0.016f, new LayerBlender.LayerInput[2]);

            Assert.IsFalse(frame.IsSlotPresent(0, 0));
        }
    }
}
