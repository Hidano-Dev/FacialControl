#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Tests.Shared;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// 録画中のライブ出力 ⇔ REC 再生 ⇔ Timeline 再生の等価性検証（HID-549。Medium）。
    /// シナリオの入力を実際の入力源（Profile SO の Fake binding が registry に登録した trigger / Analog / 目線 / 値提供型と、
    /// レイヤー weight）へ流しながら <c>RecCharacterBinding</c> で録画し、録画中の毎フレームの出力を正解にして、
    /// 同じテイクの REC 再生と、そのテイクを REC Export した Timeline の再生を全 BlendShape と左右の目ボーンで比べる。
    /// </summary>
    /// <remarks>
    /// <para><see cref="RecTimelineEquivalenceTests"/> は REC 再生を正解にして Timeline と比べるだけで、録画中のライブ出力と
    /// REC 再生の間の差は見つけられない。このテストはその手前（録画 → .fcrec → REC 再生）も含めて比べる。</para>
    /// <para>回すのは <see cref="RecEquivalenceScenarios.EnabledInLive"/> に載せたシナリオだけ。不一致のときは差分レポートを
    /// <c>test-results/rec-timeline-equivalence/</c> に書く（Tier は <c>Live-REC</c> / <c>Live-Timeline</c>）。</para>
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class RecLiveEquivalenceTests : SizedTestFixture
    {
        public const string LiveRecTier = "Live-REC";
        public const string LiveTimelineTier = "Live-Timeline";

        private RecTimelineEquivalenceFixture _fixture;
        private float _previousCaptureDeltaTime;

        [SetUp]
        public void SetUp()
        {
            _previousCaptureDeltaTime = Time.captureDeltaTime;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _previousCaptureDeltaTime;
            _fixture?.Dispose();
            _fixture = null;
        }

        /// <summary>
        /// <see cref="RecEquivalenceScenarios.EnabledInLive"/> の全シナリオ × 全フレームの刻みで、REC 再生と Timeline 再生の出力が
        /// 録画中のライブ出力と全フレーム一致する。
        /// </summary>
        /// <remarks><see cref="RecTimelineEquivalenceTests"/> と同じ理由で、1 テストの中でシナリオを順に回し、不一致をまとめて報告する。</remarks>
        [Ignore("HID-585 で v2 の再生（HID-582）と Export（HID-583）で作り直す")]
        [UnityTest]
        public IEnumerator EnabledScenarios_RecPlaybackAndTimelineMatchLiveOutputEveryFrame()
        {
            string directory = EquivalenceReportWriter.ResolveDirectory(UnityEngine.Application.dataPath);
            var failures = new List<string>();
            int compared = 0;
            IReadOnlyList<string> names = RecEquivalenceScenarios.AllNames();
            for (int i = 0; i < names.Count; i++)
            {
                if (!RecEquivalenceScenarios.EnabledInLive.Contains(names[i]))
                {
                    continue;
                }

                foreach (RecEquivalenceFrameStepMode mode in RecTimelineEquivalenceTests.StepModes())
                {
                    var run = new RecLiveEquivalenceRun();
                    yield return run.Execute(RecEquivalenceScenarios.Get(names[i]), mode, f => _fixture = f);
                    compared++;

                    foreach (EquivalenceReport report in run.Reports)
                    {
                        if (!report.Result.IsMatch)
                        {
                            string path = EquivalenceReportWriter.Write(directory, report);
                            failures.Add(report.ToSummary() + "差分レポート: " + path);
                        }
                    }

                    _fixture?.Dispose();
                    _fixture = null;
                }
            }

            if (failures.Count > 0)
            {
                Assert.Fail(failures.Count + " 件が録画中のライブ出力と一致しない（" + compared + " ケース）:\n\n" + string.Join("\n\n", failures));
            }

            TestContext.WriteLine("compared " + compared + " case(s)");
        }

        /// <summary>
        /// 仕組みの検査: ライブ録画は表情・目線・Analog・値提供型・レイヤー weight のどれも出力に出す（比べる値が空でない）。
        /// また、ライブ出力を 1 フレームずらしたものは REC 再生と不一致と判定される。
        /// </summary>
        [Ignore("HID-585 で v2 の再生（HID-582）と Export（HID-583）で作り直す")]
        [UnityTest]
        public IEnumerator Harness_LiveOutputMovesAndOneFrameShiftIsReportedAsMismatch()
        {
            RecEquivalenceScenario scenario = RecEquivalenceScenarios.Get("override-mask");
            _fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(scenario);
            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            string recordingPath = null;
            yield return _fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, live, p => recordingPath = p);

            Assert.That(recordingPath, Is.Not.Null.And.Not.Empty);
            Assert.That(live.FrameCount, Is.GreaterThan(100), "前提: 記録の長さ分のフレームを記録している");
            int smile = System.Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Smile");
            int squint = System.Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Squint");
            int blink = System.Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Blink");
            Assert.That(MaxValue(live, smile), Is.GreaterThan(50f), "trigger の表情がライブ出力に出ていない");
            Assert.That(MaxValue(live, squint), Is.GreaterThan(10f), "Analog の表情がライブ出力に出ていない");
            Assert.That(MaxValue(live, blink), Is.GreaterThan(10f), "値提供型がライブ出力に出ていない");

            var rec = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureRecPlayback(RecEquivalenceFrameStepMode.Fixed60, rec, RecTimelineEquivalenceFixture.LiveRecordingName);

            EquivalenceResult same = EquivalenceComparer.Compare(live, rec);
            Assert.That(same.StructureError, Is.Null, "ライブ出力と REC 再生のフレーム数・時刻がそろっていない");

            EquivalenceResult broken = EquivalenceComparer.Compare(live.ShiftValues(1), rec);
            Assert.That(broken.StructureError, Is.Null);
            Assert.That(broken.IsMatch, Is.False, "1 フレームずらしたライブ出力を不一致と判定できない");
        }

        private static float MaxValue(EquivalenceFrameTrace trace, int channel)
        {
            float max = 0f;
            for (int frame = 0; frame < trace.FrameCount; frame++)
            {
                max = Mathf.Max(max, (float)trace.GetValue(frame, channel));
            }

            return max;
        }
    }

    /// <summary>1 シナリオ × 1 フレームの刻みのライブ等価性検証（ライブ録画 → REC 再生 → Export → Timeline 再生）を実行する。</summary>
    internal sealed class RecLiveEquivalenceRun
    {
        private readonly List<EquivalenceReport> _reports = new List<EquivalenceReport>();

        /// <summary>ライブ ⇔ REC 再生、ライブ ⇔ Timeline 再生の順の 2 件。</summary>
        public IReadOnlyList<EquivalenceReport> Reports => _reports;

        /// <param name="onFixtureCreated">作った fixture を呼び出し側の後片付けに渡す。</param>
        public IEnumerator Execute(
            RecEquivalenceScenario scenario,
            RecEquivalenceFrameStepMode mode,
            System.Action<RecTimelineEquivalenceFixture> onFixtureCreated)
        {
            RecTimelineEquivalenceFixture fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(scenario);
            onFixtureCreated?.Invoke(fixture);

            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            string recordingPath = null;
            yield return fixture.CaptureLiveRecording(mode, live, p => recordingPath = p);

            var rec = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return fixture.CaptureRecPlayback(mode, rec, RecTimelineEquivalenceFixture.LiveRecordingName);

            fixture.ExportRecording(recordingPath);
            var times = new double[live.FrameCount];
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = live.GetTime(i);
            }

            var timeline = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return fixture.CaptureTimeline(times, timeline);

            IReadOnlyList<string> context = fixture.DescribeTimeline();
            _reports.Add(new EquivalenceReport(
                RecLiveEquivalenceTests.LiveRecTier, scenario, mode, EquivalenceComparer.Compare(live, rec), context, "Live", "REC"));
            _reports.Add(new EquivalenceReport(
                RecLiveEquivalenceTests.LiveTimelineTier, scenario, mode, EquivalenceComparer.Compare(live, timeline), context, "Live", "Timeline"));
        }
    }
}
#endif
