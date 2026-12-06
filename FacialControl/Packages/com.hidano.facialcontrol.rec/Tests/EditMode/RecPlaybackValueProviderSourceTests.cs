using System;
using System.Collections;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.Playback;
using NUnit.Framework;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [SmallTest]
    public sealed class RecPlaybackValueProviderSourceTests : SizedTestFixture
    {
        [Test]
        public void ApplyState_MaskAndDenseValues_ScattersInMaskOrder()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 10, null);

            Assert.That(source.ApplyState(true, new byte[] { 0x85, 0x01 }, new[] { 0.1f, 0.2f, 0.3f, 0.4f }), Is.True);

            Span<float> output = stackalloc float[10];
            Assert.That(source.TryWriteValues(output), Is.True);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 0.1f, 0f, 0.2f, 0f, 0f, 0f, 0f, 0.3f, 0.4f, 0f }));
            Assert.That(source.ContributeMask[0], Is.True);
            Assert.That(source.ContributeMask[8], Is.True);
        }

        [Test]
        public void ApplyState_ValuesWithCoverage_ProvidesCoverageInMaskOrder()
        {
            // 値が set-bit 数の 2 倍なら後半は補間率（HID-544）。再生でも下から寄せる合成にする。
            var source = new RecPlaybackValueProviderSource("input-system:overlay.overlay", 4, null);

            Assert.That(source.ApplyState(true, new byte[] { 0x0A }, new[] { 0.1f, 0.2f, 0.25f, 0.5f }), Is.True);

            Span<float> output = stackalloc float[4];
            Assert.That(source.TryWriteValues(output), Is.True);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 0f, 0.1f, 0f, 0.2f }));
            Assert.That(source.ProvidesBlendCoverage, Is.True);
            Span<float> coverage = stackalloc float[4];
            source.WriteBlendCoverage(coverage);
            Assert.That(coverage.ToArray(), Is.EqualTo(new[] { 0f, 0.25f, 0f, 0.5f }));
        }

        [Test]
        public void ApplyState_ValuesWithoutCoverageAfterCoverage_StopsProvidingCoverage()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 2, null);
            source.ApplyState(true, new byte[] { 0x01 }, new[] { 0.1f, 0.25f });

            Assert.That(source.ApplyState(true, ReadOnlySpan<byte>.Empty, new[] { 0.3f }), Is.True);

            Assert.That(source.ProvidesBlendCoverage, Is.False);
        }

        [Test]
        public void ApplyState_ValidityOnlyAfterCoverage_KeepsCoverage()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 2, null);
            source.ApplyState(true, new byte[] { 0x01 }, new[] { 0.1f, 0.25f });

            Assert.That(source.ApplyState(false, ReadOnlySpan<byte>.Empty, ReadOnlySpan<float>.Empty), Is.True);

            Assert.That(source.ProvidesBlendCoverage, Is.True);
        }

        [Test]
        public void ApplyState_ValueCountMismatch_ReturnsFalseAndKeepsPreviousState()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 3, null);
            Assert.That(source.ApplyState(true, new byte[] { 0x05 }, new[] { 1f, 2f }), Is.True);

            Assert.That(source.ApplyState(true, new byte[] { 0x07 }, new[] { 9f }), Is.False);
            Span<float> output = stackalloc float[3];
            source.TryWriteValues(output);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 1f, 0f, 2f }));
        }

        [Test]
        public void ApplyState_ValuesOnly_KeepsMaskAndAppliesValuesInMaskOrder()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 4, null);
            Assert.That(source.ApplyState(true, new byte[] { 0x05 }, new[] { 1f, 2f }), Is.True);

            Assert.That(source.ApplyState(true, ReadOnlySpan<byte>.Empty, new[] { 3f, 4f }), Is.True);

            Span<float> output = stackalloc float[4];
            Assert.That(source.TryWriteValues(output), Is.True);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 3f, 0f, 4f, 0f }));
            Assert.That(source.ContributeMask[0], Is.True);
            Assert.That(source.ContributeMask[2], Is.True);
        }

        [Test]
        public void ApplyState_ValidityOnly_KeepsMaskAndValues()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 3, null);
            Assert.That(source.ApplyState(true, new byte[] { 0x05 }, new[] { 1f, 2f }), Is.True);

            Assert.That(source.ApplyState(false, ReadOnlySpan<byte>.Empty, ReadOnlySpan<float>.Empty), Is.True);
            Span<float> output = stackalloc float[3];
            Assert.That(source.TryWriteValues(output), Is.False);

            Assert.That(source.ApplyState(true, ReadOnlySpan<byte>.Empty, ReadOnlySpan<float>.Empty), Is.True);
            Assert.That(source.TryWriteValues(output), Is.True);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 1f, 0f, 2f }));
        }

        [Test]
        public void ApplyState_ValuesOnlyCountMismatch_ReturnsFalseAndKeepsPreviousState()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 3, null);
            Assert.That(source.ApplyState(true, new byte[] { 0x05 }, new[] { 1f, 2f }), Is.True);

            Assert.That(source.ApplyState(true, ReadOnlySpan<byte>.Empty, new[] { 9f }), Is.False);

            Span<float> output = stackalloc float[3];
            source.TryWriteValues(output);
            Assert.That(output.ToArray(), Is.EqualTo(new[] { 1f, 0f, 2f }));
        }

        [Test]
        public void ApplyState_MaskClearedToEmptyWithNoValues_ClearsContribution()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 3, null);
            Assert.That(source.ApplyState(true, new byte[] { 0x05 }, new[] { 1f, 2f }), Is.True);

            Assert.That(source.ApplyState(true, new byte[] { 0x00 }, ReadOnlySpan<float>.Empty), Is.True);

            Assert.That(source.ContributeMask[0], Is.False);
            Assert.That(source.ContributeMask[2], Is.False);
        }

        [Test]
        public void ApplyState_InvalidState_TryWriteReturnsFalse()
        {
            var source = new RecPlaybackValueProviderSource("input:values", 3, null);
            Assert.That(source.ApplyState(false, ReadOnlySpan<byte>.Empty, ReadOnlySpan<float>.Empty), Is.True);

            Span<float> output = stackalloc float[3];
            Assert.That(source.TryWriteValues(output), Is.False);
        }
    }
}
