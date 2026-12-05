using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Domain.Interfaces;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Integration
{
    /// <summary>
    /// PlayMode 統合テスト: 実 <see cref="UnityTimeProvider"/> 下での OSC staleness タイムアウト動作を検証する。
    /// </summary>
    /// <remarks>
    /// 観測完了条件: 実 <see cref="UnityTimeProvider"/> 下で <c>stalenessSeconds = 1.0</c> の OSC 入力が
    /// 1 秒超過した時点で <see cref="OscInputSource.TryWriteValues"/> が false を返すこと。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class OscInputSourceStalenessTests : SizedTestFixture
    {
        [UnityTest]
        public IEnumerator OscInputSource_WithUnityTimeProvider_ExceedsOneSecond_ReturnsFalse()
        {
            using var buffer = new OscDoubleBuffer(2);
            ITimeProvider timeProvider = new UnityTimeProvider();
            var source = new OscInputSource(buffer, stalenessSeconds: 1.0f, timeProvider: timeProvider);

            buffer.Write(0, 0.5f);
            buffer.Write(1, 0.25f);
            buffer.Swap();

            var output = new float[2];
            double observedAt = timeProvider.UnscaledTimeSeconds;

            // 受信直後は WriteTick の差分で _lastDataTime が更新され有効。
            Assert.IsTrue(source.TryWriteValues(output),
                "受信直後は stalenessSeconds=1.0 の閾値内で IsValid=true を返すこと。");
            Assert.AreEqual(0.5f, output[0], 1e-5f);
            Assert.AreEqual(0.25f, output[1], 1e-5f);

            // 実時間で 1 秒超 (閾値 + マージン) 待機し、新規 OSC 受信は行わない。
            yield return new WaitForSecondsRealtime(1.2f);

            double elapsed = timeProvider.UnscaledTimeSeconds - observedAt;
            Assert.Greater(elapsed, 1.0,
                $"前提: 実時間で 1 秒超 (観測値 {elapsed:F3}s) が経過していること。");

            // output を sentinel で汚しておき、false 時に変更されないことも確認する。
            output[0] = 99f;
            output[1] = 99f;
            bool wrote = source.TryWriteValues(output);

            Assert.IsFalse(wrote,
                "実 UnityTimeProvider 下で staleness 1 秒を超過したら IsValid=false を返すこと 。");
            Assert.AreEqual(99f, output[0], 1e-5f,
                "false を返した場合は output を変更しないこと (IInputSource 契約)。");
            Assert.AreEqual(99f, output[1], 1e-5f);
        }
    }
}
