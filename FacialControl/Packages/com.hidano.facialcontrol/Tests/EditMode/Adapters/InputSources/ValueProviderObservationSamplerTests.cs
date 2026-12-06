using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;

namespace Hidano.FacialControl.Tests.EditMode.Adapters.InputSources
{
    [TestFixture]
    [SmallTest]
    public sealed class ValueProviderObservationSamplerTests : SizedTestFixture
    {
        [Test]
        public void Sample_ValueBitsUseExactComparison()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeValueProvider("osc:face", 2);

            sampler.OnSourceValuesObserved(0, 0, source, InputSourceId.Parse("osc:face"), true,
                new float[] { 0f, 1f });
            sampler.OnSourceValuesObserved(0, 0, source, InputSourceId.Parse("osc:face"), true,
                new float[] { -0f, 1f });

            Assert.That(observer.Samples.Count, Is.EqualTo(2));
            Assert.That(observer.Samples[1].ValuesChanged, Is.True);
        }

        [Test]
        public void Sample_MaskChangeForcesValueChange()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeValueProvider("osc:face", 2);

            sampler.OnSourceValuesObserved(0, 0, source, InputSourceId.Parse("osc:face"), true,
                new float[] { 0.2f, 0.4f });
            source.Mask[1] = false;
            sampler.OnSourceValuesObserved(0, 0, source, InputSourceId.Parse("osc:face"), true,
                new float[] { 0.2f, 0.4f });

            Assert.That(observer.Samples.Count, Is.EqualTo(2));
            Assert.That(observer.Samples[1].MaskChanged, Is.True);
            Assert.That(observer.Samples[1].ValuesChanged, Is.True);
        }

        [Test]
        public void Sample_InvalidFramesAreCollapsedUntilValidityChanges()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeValueProvider("osc:face", 1);
            var id = InputSourceId.Parse("osc:face");

            sampler.OnSourceValuesObserved(0, 0, source, id, true, new float[] { 0.5f });
            sampler.OnSourceValuesObserved(0, 0, source, id, false, new float[] { 0f });
            sampler.OnSourceValuesObserved(0, 0, source, id, false, new float[] { 0f });
            sampler.OnSourceValuesObserved(0, 0, source, id, true, new float[] { 0.5f });

            Assert.That(observer.Samples.Count, Is.EqualTo(3));
            Assert.That(observer.Samples[1].IsValid, Is.False);
            Assert.That(observer.Samples[2].ValidityChanged, Is.True);
            // 無効 → 有効への復帰は値が前回と同じでも全量 publish する。無効中に録画を始めた基準は値を持たないため、
            // 有効性だけの差分では再生で有効化後もゼロのままになる。
            Assert.That(observer.Samples[2].ValuesChanged, Is.True);
            Assert.That(observer.Samples[2].MaskChanged, Is.True);
        }

        [Test]
        public void Sample_SameIdDifferentInstanceRepublishesFullState()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var id = InputSourceId.Parse("osc:face");

            sampler.OnSourceValuesObserved(0, 0, new FakeValueProvider("osc:face", 1), id, true,
                new float[] { 0.5f });
            sampler.OnSourceValuesObserved(0, 0, new FakeValueProvider("osc:face", 1), id, true,
                new float[] { 0.5f });

            Assert.That(observer.Samples.Count, Is.EqualTo(2));
            Assert.That(observer.Samples[1].ValidityChanged, Is.True);
            Assert.That(observer.Samples[1].ValuesChanged, Is.True);
            Assert.That(observer.Samples[1].MaskChanged, Is.True);
        }

        [Test]
        public void Sample_SameSourceBoundToTwoLayersPublishesOnceWhenStateIsSame()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeValueProvider("osc:face", 1);
            var id = InputSourceId.Parse("osc:face");

            sampler.OnSourceValuesObserved(0, 0, source, id, true, new float[] { 0.5f });
            sampler.OnSourceValuesObserved(1, 0, source, id, true, new float[] { 0.5f });

            Assert.That(observer.Samples.Count, Is.EqualTo(1));
        }

        [Test]
        public void Sample_SameInstanceObservedUnderTwoSlotIds_PublishesEachSlotIdSeparately()
        {
            // Aggregator が渡す sourceId はスロットの同定キー（レイヤー宣言の id = registry キー）。同じインスタンスが
            // 2 つのキーで宣言されていても、インスタンスで上書きせずスロットごとの ID で publish する。
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeValueProvider("osc", 1);

            sampler.OnSourceValuesObserved(0, 1, source, InputSourceId.Parse("oscA"), true, new float[] { 0.5f });
            sampler.OnSourceValuesObserved(0, 2, source, InputSourceId.Parse("oscB"), true, new float[] { 0.5f });

            Assert.That(observer.Ids, Is.EqualTo(new[] { "oscA", "oscB" }));
        }

        // ====================================================================
        // 補間率（HID-544）: 下から寄せるソースは補間率も publish する
        // ====================================================================

        [Test]
        public void Sample_CoverageSource_PublishesCoverage()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeCoverageProvider("input-system:overlay.overlay", 2) { Coverage = new[] { 0f, 0.25f } };

            sampler.OnSourceValuesObserved(0, 0, source, InputSourceId.Parse("input-system:overlay.overlay"), true,
                new float[] { 0f, 0f });

            Assert.That(observer.Coverages.Count, Is.EqualTo(1));
            Assert.That(observer.Coverages[0], Is.EqualTo(new[] { 0f, 0.25f }));
        }

        [Test]
        public void Sample_CoverageOnlyChange_PublishesAsValueChange()
        {
            // 値 0 のキーだけの Expression は、入力が変わっても値が 0 のまま補間率だけが変わる。
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);
            var source = new FakeCoverageProvider("input-system:overlay.overlay", 1) { Coverage = new[] { 0.25f } };
            var id = InputSourceId.Parse("input-system:overlay.overlay");

            sampler.OnSourceValuesObserved(0, 0, source, id, true, new float[] { 0f });
            source.Coverage = new[] { 0.5f };
            sampler.OnSourceValuesObserved(0, 0, source, id, true, new float[] { 0f });

            Assert.That(observer.Samples.Count, Is.EqualTo(2));
            Assert.That(observer.Samples[1].ValuesChanged, Is.True);
            Assert.That(observer.Coverages[1], Is.EqualTo(new[] { 0.5f }));
        }

        [Test]
        public void Sample_NonCoverageSource_PublishesEmptyCoverage()
        {
            var bus = new FacialInputObservationBus();
            var observer = new RecordingObserver();
            bus.Subscribe(observer);
            var sampler = new ValueProviderObservationSampler(bus);

            sampler.OnSourceValuesObserved(0, 0, new FakeValueProvider("osc:face", 1), InputSourceId.Parse("osc:face"), true,
                new float[] { 0.5f });

            Assert.That(observer.Coverages[0], Is.Empty);
        }

        private sealed class RecordingObserver : IFacialInputObserver
        {
            public List<ValueProviderSampleRecord> Samples { get; } = new List<ValueProviderSampleRecord>();

            public List<float[]> Coverages { get; } = new List<float[]>();

            public List<string> Ids { get; } = new List<string>();

            public void OnTriggerOn(string sourceId, string expressionId) { }
            public void OnTriggerOff(string sourceId, string expressionId) { }
            public void OnAnalogSample(string sourceId, ReadOnlySpan<float> axes) { }
            public void OnExpressionActivated(string sourceId, string expressionId) { }
            public void OnExpressionDeactivated(string sourceId, string expressionId) { }

            public void OnLayerWeightSample(string layerName, float weight) { }

            public void OnValueProviderSample(string sourceId, in ValueProviderSample sample)
            {
                Ids.Add(sourceId);
                Samples.Add(new ValueProviderSampleRecord(
                    sample.IsValid, sample.ValidityChanged, sample.ValuesChanged, sample.MaskChanged));
                Coverages.Add(sample.BlendCoverage.ToArray());
            }
        }

        private readonly struct ValueProviderSampleRecord
        {
            public ValueProviderSampleRecord(bool isValid, bool validityChanged, bool valuesChanged, bool maskChanged)
            {
                IsValid = isValid;
                ValidityChanged = validityChanged;
                ValuesChanged = valuesChanged;
                MaskChanged = maskChanged;
            }

            public bool IsValid { get; }
            public bool ValidityChanged { get; }
            public bool ValuesChanged { get; }
            public bool MaskChanged { get; }
        }

        private sealed class FakeValueProvider : ValueProviderInputSourceBase
        {
            public FakeValueProvider(string id, int count)
                : base(InputSourceId.Parse(id), count)
            {
                Mask = new BitArray(count, true);
            }

            public BitArray Mask { get; }
            public override BitArray ContributeMask => Mask;
            public override bool TryWriteValues(Span<float> output) => false;
        }

        private sealed class FakeCoverageProvider : ValueProviderInputSourceBase, Hidano.FacialControl.Domain.Interfaces.IBlendCoverageSource
        {
            private readonly BitArray _mask;

            public FakeCoverageProvider(string id, int count)
                : base(InputSourceId.Parse(id), count)
            {
                _mask = new BitArray(count, true);
            }

            public float[] Coverage { get; set; }
            public override BitArray ContributeMask => _mask;
            public override bool TryWriteValues(Span<float> output) => false;
            public bool ProvidesBlendCoverage => true;

            public void WriteBlendCoverage(Span<float> coverage)
            {
                Coverage.AsSpan().CopyTo(coverage);
            }
        }
    }
}
