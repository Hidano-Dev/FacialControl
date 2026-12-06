using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.Playback;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [SmallTest]
    public sealed class RecBaselineCaptureTests : SizedTestFixture
    {
        [Test]
        public void Capture_SparseValueProvider_PacksValuesInMaskOrder()
        {
            var registry = new InputSourceRegistry();
            var mask = new BitArray(10);
            mask[0] = true;
            mask[3] = true;
            mask[8] = true;
            var values = new[] { 10f, 20f, 30f, 40f, 50f, 60f, 70f, 80f, 90f, 100f };
            registry.Register(AdapterSlug.Parse("input"), "osc", new SparseValueProvider("input:osc", mask, values));

            RecBaselineState baseline = RecBaselineCapture.Capture(registry, null, 10);

            Assert.That(baseline.TryGetValueProviderEntry("input:osc", out RecBaselineState.ValueProviderEntry entry), Is.True);
            Assert.That(entry.IsValid, Is.True);
            Assert.That(entry.MaskBytes, Is.EqualTo(new byte[] { 0x09, 0x01 }));
            Assert.That(entry.Values, Is.EqualTo(new[] { 10f, 40f, 90f }));
        }

        [Test]
        public void Capture_SparseValueProvider_IsAcceptedByPlaybackSourceAsBaseline()
        {
            var registry = new InputSourceRegistry();
            var mask = new BitArray(4);
            mask[1] = true;
            registry.Register(AdapterSlug.Parse("input"), "osc", new SparseValueProvider("input:osc", mask, new[] { 0f, 0.5f, 0f, 0f }));
            RecBaselineState baseline = RecBaselineCapture.Capture(registry, null, 4);
            baseline.TryGetValueProviderEntry("input:osc", out RecBaselineState.ValueProviderEntry entry);

            var playback = new RecPlaybackValueProviderSource("input:osc", 4, null);
            var maskBytes = new List<byte>(entry.MaskBytes).ToArray();
            var packedValues = new List<float>(entry.Values).ToArray();

            Assert.That(playback.ApplyState(entry.IsValid, maskBytes, packedValues), Is.True);
            Span<float> output = stackalloc float[4];
            Assert.That(playback.TryWriteValues(output), Is.True);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 0f, 0.5f, 0f, 0f }));
        }

        [Test]
        public void Capture_CoverageSource_AppendsCoverageAndPlaybackRestoresIt()
        {
            // 下から寄せるソース（HID-544）は、基準でも値の後ろに補間率を続ける。再生ソースはそれを補間率として戻す。
            var registry = new InputSourceRegistry();
            var mask = new BitArray(4);
            mask[1] = true;
            mask[2] = true;
            registry.Register(AdapterSlug.Parse("input-system"), "overlay",
                new CoverageValueProvider("input-system:overlay", mask, new[] { 0f, 0.1f, 0.2f, 0f }, new[] { 0f, 0.25f, 0.5f, 0f }));

            RecBaselineState baseline = RecBaselineCapture.Capture(registry, null, 4);
            baseline.TryGetValueProviderEntry("input-system:overlay", out RecBaselineState.ValueProviderEntry entry);

            Assert.That(entry.Values, Is.EqualTo(new[] { 0.1f, 0.2f, 0.25f, 0.5f }));
            Assert.That(entry.HasCoverage, Is.True);

            var playback = new RecPlaybackValueProviderSource("input-system:overlay", 4, null);
            Assert.That(playback.ApplyState(entry.IsValid, new List<byte>(entry.MaskBytes).ToArray(), new List<float>(entry.Values).ToArray()), Is.True);
            Span<float> coverage = stackalloc float[4];
            playback.WriteBlendCoverage(coverage);
            Assert.That(coverage.ToArray(), Is.EqualTo(new[] { 0f, 0.25f, 0.5f, 0f }));
        }

        [Test]
        public void Capture_ValueProviderWithMismatchedBlendShapeCount_IsSkippedWithWarning()
        {
            var registry = new InputSourceRegistry();
            registry.Register(AdapterSlug.Parse("input"), "osc", new SparseValueProvider("input:osc", new BitArray(2, true), new[] { 1f, 2f }));

            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("BlendShapeCount"));
            RecBaselineState baseline = RecBaselineCapture.Capture(registry, null, 4);

            Assert.That(baseline.ValueProviderEntries, Is.Empty);
        }

        [Test]
        public void SelectHostBlendShapeNames_NamesMatchControllerCount_ReturnsNames()
        {
            var names = new[] { "ex_agosage", "browInnerUp", "jawOpen" };

            IReadOnlyList<string> selected = RecBaselineCapture.SelectHostBlendShapeNames(names, 3);

            Assert.That(selected, Is.EqualTo(names));
        }

        [Test]
        public void SelectHostBlendShapeNames_CountDiffersFromController_ReturnsNullWithWarning()
        {
            // 1 つでも数が違えば index と名前の対応が保証できない（名前を推測しない）。
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Warning, new System.Text.RegularExpressions.Regex("BlendShape names"));

            IReadOnlyList<string> selected = RecBaselineCapture.SelectHostBlendShapeNames(new[] { "a", "b", "c" }, 2);

            Assert.That(selected, Is.Null);
        }

        [Test]
        public void SelectHostBlendShapeNames_NoBlendShapes_ReturnsNullWithoutWarning()
        {
            Assert.That(RecBaselineCapture.SelectHostBlendShapeNames(Array.Empty<string>(), 0), Is.Null);
            UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Capture_WithWeightGate_IncludesAllLayers()
        {
            var registry = new InputSourceRegistry();
            var gate = new FakeWeightGate();
            gate.LayerWeights.Add(new LayerWeightEntry("emotion", 0.25f));

            RecBaselineState baseline = RecBaselineCapture.Capture(registry, null, gate, 0);

            Assert.That(baseline.LayerWeightEntries, Is.EqualTo(new[] { new LayerWeightEntry("emotion", 0.25f) }));
        }

        [Test]
        public void Capture_NullWeightGate_HasEmptyWeightEntries()
        {
            var baseline = RecBaselineCapture.Capture(new InputSourceRegistry(), null, (IWeightInjectionGate)null, 0);

            Assert.That(baseline.LayerWeightEntries, Is.Empty);
        }

        private sealed class FakeWeightGate : IWeightInjectionGate
        {
            public readonly List<LayerWeightEntry> LayerWeights = new List<LayerWeightEntry>();
            public bool IsLiveWeightSuspended => false;
            public bool LayerNamesAreUnique => true;
            public bool SuspendLiveWeights() => true;
            public bool ResumeLiveWeights() => true;
            public void ResetWeightsToDeclared() { }
            public bool TrySetBaselineLayerWeight(string layerName, float weight) => true;
            public bool TryInjectLayerWeight(string layerName, float weight) => true;
            public void CollectLayerWeights(List<LayerWeightEntry> buffer) => buffer.AddRange(LayerWeights);
        }

        private sealed class CoverageValueProvider : ValueProviderInputSourceBase, IBlendCoverageSource
        {
            private readonly BitArray _mask;
            private readonly float[] _values;
            private readonly float[] _coverage;

            public CoverageValueProvider(string id, BitArray mask, float[] values, float[] coverage)
                : base(InputSourceId.Parse(id), values.Length)
            {
                _mask = mask;
                _values = values;
                _coverage = coverage;
            }

            public override BitArray ContributeMask => _mask;

            public bool ProvidesBlendCoverage => true;

            public override bool TryWriteValues(Span<float> output)
            {
                _values.AsSpan().CopyTo(output);
                return true;
            }

            public void WriteBlendCoverage(Span<float> coverage)
            {
                _coverage.AsSpan().CopyTo(coverage);
            }
        }

        private sealed class SparseValueProvider : ValueProviderInputSourceBase
        {
            private readonly BitArray _mask;
            private readonly float[] _values;

            public SparseValueProvider(string id, BitArray mask, float[] values)
                : base(InputSourceId.Parse(id), values.Length)
            {
                _mask = mask;
                _values = values;
            }

            public override BitArray ContributeMask => _mask;

            public override bool TryWriteValues(Span<float> output)
            {
                _values.AsSpan().CopyTo(output);
                return true;
            }
        }
    }
}
