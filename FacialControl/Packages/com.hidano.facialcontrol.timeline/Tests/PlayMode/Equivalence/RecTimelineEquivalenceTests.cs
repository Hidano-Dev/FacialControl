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
    /// 録画中のライブ出力 ⇔ REC Export した Timeline の Play の往復検証（Medium。HID-585）。シナリオの入力を実際の入力源へ流しながら
    /// 録画し（.fcrec v2）、そのテイクを Export した TimelineAsset を同じフレーム時刻で再生して、全 BlendShape と左右の目ボーンを
    /// 許容誤差つきで比べる。
    /// </summary>
    /// <remarks>
    /// <para>Timeline の Play は入力源ごとの出力の値トラックから記録と同じフレームを組み、録画時の下流の設定
    /// （<c>FacialCharacterTrack.RecordedDownstream</c>）で合成し直す（HID-583）。値はカーブを通るので許容誤差つきで比べる
    /// （REC 再生はビット単位。<see cref="RecLiveEquivalenceTests"/>）。</para>
    /// <para>回すのは <see cref="RecEquivalenceScenarios.EnabledInMedium"/> に載せたシナリオだけ。全シナリオの現状は
    /// <see cref="RecTimelineEquivalenceSurveyTests"/>（Large）で調べる。</para>
    /// <para>不一致のときは差分レポートを <c>test-results/rec-timeline-equivalence/</c> に書き、失敗メッセージの先頭に要約を出す。</para>
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class RecTimelineEquivalenceTests : SizedTestFixture
    {
        /// <summary>仕組み自体の検査に使うシナリオ（表情・目線・Analog・レイヤー weight を含む）。</summary>
        private const string HarnessScenario = "random-mix-1";

        private readonly List<RecTimelineEquivalenceFixture> _fixtures = new List<RecTimelineEquivalenceFixture>();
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
            DisposeFixtures();
        }

        /// <summary>
        /// <see cref="RecEquivalenceScenarios.EnabledInMedium"/> の全シナリオ × 全フレームの刻みで、Export した Timeline の Play の出力が
        /// 録画中のライブ出力と全フレーム一致する（許容誤差つき）。
        /// </summary>
        /// <remarks>
        /// Unity Test Framework は <c>[UnityTest]</c> と <c>[TestCaseSource]</c> の併用に対応しない（IEnumerator を返す通常のテストとして
        /// 組まれて失敗する）ため、1 テストの中でシナリオを順に回し、不一致をまとめて報告する。
        /// </remarks>
        [UnityTest]
        public IEnumerator EnabledScenarios_TimelineMatchesLiveEveryFrame()
        {
            string directory = EquivalenceReportWriter.ResolveDirectory(UnityEngine.Application.dataPath);
            var failures = new List<string>();
            int compared = 0;
            IReadOnlyList<string> names = RecEquivalenceScenarios.AllNames();
            for (int i = 0; i < names.Count; i++)
            {
                if (!RecEquivalenceScenarios.EnabledInMedium.Contains(names[i]))
                {
                    continue;
                }

                foreach (RecEquivalenceFrameStepMode mode in StepModes())
                {
                    var run = new RecTimelineEquivalenceRun();
                    yield return run.Execute(RecEquivalenceScenarios.Get(names[i]), mode, _fixtures.Add);
                    compared++;

                    EquivalenceReport report = run.Report;
                    if (!report.Result.IsMatch)
                    {
                        string path = EquivalenceReportWriter.Write(directory, report);
                        failures.Add(report.ToSummary() + "差分レポート: " + path);
                    }

                    // シナリオごとに生成物を消す（Assets と StreamingAssets を溜めない）。
                    DisposeFixtures();
                }
            }

            if (failures.Count > 0)
            {
                Assert.Fail(failures.Count + " / " + compared + " 件で Timeline の Play がライブ出力と一致しない:\n\n" + string.Join("\n\n", failures));
            }

            TestContext.WriteLine("compared " + compared + " case(s)");
        }

        /// <summary>
        /// 同じ Timeline を 2 回記録すると一致し、1 フレーム先の時刻を評価した記録とは不一致になる
        /// （わざと壊した入力を比較が正しく不一致と判定すること）。
        /// </summary>
        [UnityTest]
        public IEnumerator Harness_TimelineShiftedByOneFrame_IsReportedAsMismatch()
        {
            var run = new RecTimelineEquivalenceRun();
            yield return run.Execute(RecEquivalenceScenarios.Get(HarnessScenario), RecEquivalenceFrameStepMode.Fixed60, _fixtures.Add);
            RecTimelineEquivalenceFixture fixture = run.Fixture;
            Assert.That(run.Report.Result.IsMatch, Is.True, run.Report.ToSummary());

            IReadOnlyList<double> times = run.FrameTimes;
            var second = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            var shifted = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return fixture.CaptureTimeline(times, second);
            yield return fixture.CaptureTimeline(times, shifted, frameShift: 1);

            EquivalenceResult same = EquivalenceComparer.Compare(run.Timeline, second);
            Assert.That(same.IsMatch, Is.True, Summarize("Timeline 再生が決定的でない", same));

            EquivalenceResult broken = EquivalenceComparer.Compare(run.Timeline, shifted);
            Assert.That(broken.StructureError, Is.Null);
            Assert.That(broken.IsMatch, Is.False, "1 フレームずらした Timeline を不一致と判定できない");
            Assert.That(broken.FirstMismatch.HasValue, Is.True);

            var report = new EquivalenceReport(
                RecTimelineEquivalenceRun.Tier, fixture.Scenario, RecEquivalenceFrameStepMode.Fixed60, broken, fixture.DescribeTimeline(), "Timeline", "Timeline(+1)");
            StringAssert.Contains("最初の不一致: frame " + broken.FirstMismatch.Value.Frame, report.ToSummary());
            StringAssert.Contains("\"match\": false", report.ToJson());
        }

        /// <summary>
        /// Export の後で Profile（レイヤーの優先度と排他モード、Expression の値・遷移・OverrideMask・抑止、目線の角度とバイアス）を変えても、
        /// Timeline の Play は録画時の設定（<c>FacialCharacterTrack.RecordedDownstream</c>）で合成するので、録画中のライブ出力と一致する。
        /// </summary>
        [UnityTest]
        public IEnumerator ProfileChangedAfterExport_TimelinePlayFollowsRecordingSnapshot()
        {
            var run = new RecTimelineEquivalenceRun();
            yield return run.Execute(
                RecEquivalenceScenarios.Get("override-mask"),
                RecEquivalenceFrameStepMode.Jitter,
                _fixtures.Add,
                fixture =>
                {
                    // 変えた Profile がライブの出力を変えることは RecLiveEquivalenceTests.ProfileChangedAfterRecording_* で確かめている。
                    RecLiveEquivalenceTests.MutateProfile(fixture.ProfileAsset);
                    Hidano.FacialControl.Timeline.Editor.TimelineProfileSource.InvalidateCache(fixture.ProfileAsset);
                });

            Assert.That(run.Report.Result.IsMatch, Is.True, run.Report.ToSummary());
        }

        internal static IEnumerable<RecEquivalenceFrameStepMode> StepModes()
        {
            yield return RecEquivalenceFrameStepMode.Fixed60;
            yield return RecEquivalenceFrameStepMode.Fixed120;
            yield return RecEquivalenceFrameStepMode.Jitter;
        }

        private void DisposeFixtures()
        {
            for (int i = _fixtures.Count - 1; i >= 0; i--)
            {
                _fixtures[i]?.Dispose();
            }

            _fixtures.Clear();
        }

        private static string Summarize(string title, EquivalenceResult result)
        {
            if (result.StructureError != null)
            {
                return title + ": " + result.StructureError;
            }

            if (!result.FirstMismatch.HasValue)
            {
                return title;
            }

            EquivalenceMismatch first = result.FirstMismatch.Value;
            return $"{title}: frame {first.Frame} t={first.TimeSeconds:0.00000} {first.ChannelName} {first.Expected} / {first.Actual}";
        }
    }

    /// <summary>
    /// 1 シナリオ × 1 フレームの刻みの往復検証を実行する（必須テストと現状調査で共用）: ライブ録画 → v2 の Export → 同じフレーム時刻で Timeline を再生し、
    /// ライブ出力（期待）と Timeline の出力（実際）を許容誤差つきで比べる。
    /// </summary>
    internal sealed class RecTimelineEquivalenceRun
    {
        public const string Tier = "Live-Timeline";

        public RecTimelineEquivalenceFixture Fixture { get; private set; }

        /// <summary>録画中のライブ出力。</summary>
        public EquivalenceFrameTrace Live { get; private set; }

        /// <summary>Export した Timeline の Play の出力。</summary>
        public EquivalenceFrameTrace Timeline { get; private set; }

        /// <summary>ライブ出力の各フレームの時刻（Timeline を評価した時刻）。</summary>
        public IReadOnlyList<double> FrameTimes { get; private set; }

        public EquivalenceReport Report { get; private set; }

        /// <param name="onFixtureCreated">作った fixture を呼び出し側の後片付けに渡す。</param>
        /// <param name="afterExport">Export の後、Timeline を再生する前に呼ぶ（Profile を変える検証用。null なら何もしない）。</param>
        public IEnumerator Execute(
            RecEquivalenceScenario scenario,
            RecEquivalenceFrameStepMode mode,
            System.Action<RecTimelineEquivalenceFixture> onFixtureCreated,
            System.Action<RecTimelineEquivalenceFixture> afterExport = null,
            Hidano.FacialControl.Timeline.Domain.Models.RecSourceRemap sourceRemap = null)
        {
            Fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(scenario);
            onFixtureCreated?.Invoke(Fixture);

            Live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            string recordingPath = null;
            yield return Fixture.CaptureLiveRecording(mode, Live, p => recordingPath = p);
            Fixture.ExportRecording(recordingPath, sourceRemap);
            afterExport?.Invoke(Fixture);

            var times = new double[Live.FrameCount];
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = Live.GetTime(i);
            }

            FrameTimes = times;
            Timeline = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return Fixture.CaptureTimeline(times, Timeline);

            EquivalenceResult result = EquivalenceComparer.Compare(Live, Timeline);
            Report = new EquivalenceReport(Tier, scenario, mode, result, Fixture.DescribeTimeline(), "Live", "Timeline");
        }
    }
}
#endif
