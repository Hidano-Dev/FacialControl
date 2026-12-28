using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    /// <summary>
    /// 書き出しの入口の長さ・評価の数の上限（HID-414）。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class RecFrameLimitsTests : SizedTestFixture
    {
        [Test]
        public void MaxTakeDurationSeconds_IsSixHours()
        {
            Assert.That(RecFrameLimits.MaxTakeDurationSeconds, Is.EqualTo(21600d));
            Assert.That(RecFrameLimits.MaxExportSampleCount, Is.EqualTo(1296000L));
            Assert.That(RecFrameLimits.MaxTakeDurationSeconds, Is.LessThan(RecFrameLimits.MaxDurationSeconds), "再生はより長い REC も読める");
        }

        [TestCase(0d)]
        [TestCase(21600d)]
        public void RequireExportableDuration_WithinLimit_DoesNotThrow(double seconds)
        {
            Assert.DoesNotThrow(() => RecFrameLimits.RequireExportableDuration(seconds, "The REC"));
        }

        [TestCase(21600.001d)]
        [TestCase(1000000d)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NaN)]
        public void RequireExportableDuration_OverLimitOrNaN_ThrowsExportLimitException(double seconds)
        {
            var exception = Assert.Throws<RecExportLimitException>(() => RecFrameLimits.RequireExportableDuration(seconds, "The REC"));
            Assert.That(exception.Message, Does.Contain("The REC"));
        }

        [Test]
        public void RequireExportableSampleCount_SixHoursAt60Fps_DoesNotThrow()
        {
            // 0 秒も含めると 21600 × 60 + 1 個になるので、ちょうど上限の数になる長さで確かめる。
            double seconds = (RecFrameLimits.MaxExportSampleCount - 1) / 60d;
            Assert.DoesNotThrow(() => RecFrameLimits.RequireExportableSampleCount(seconds, 60d));
        }

        [Test]
        public void RequireExportableSampleCount_HighFrameRate_ThrowsExportLimitException()
        {
            var exception = Assert.Throws<RecExportLimitException>(() => RecFrameLimits.RequireExportableSampleCount(3600d, 1000d));
            Assert.That(exception.Message, Does.Contain("frame rate"));
        }

        [Test]
        public void RequireExportableSampleCount_OverDuration_ThrowsBeforeCountingSamples()
        {
            Assert.Throws<RecExportLimitException>(() => RecFrameLimits.RequireExportableSampleCount(1000000d, 1d));
        }

        [TestCase(0d)]
        [TestCase(double.NaN)]
        public void RequireExportableSampleCount_InvalidFrameRate_ThrowsExportLimitException(double frameRate)
        {
            Assert.Throws<RecExportLimitException>(() => RecFrameLimits.RequireExportableSampleCount(1d, frameRate));
        }
    }
}
