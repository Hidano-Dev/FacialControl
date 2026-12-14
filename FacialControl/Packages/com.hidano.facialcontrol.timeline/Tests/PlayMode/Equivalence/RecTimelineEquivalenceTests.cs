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
    /// REC → Timeline 往復検証の必須テスト（Medium）。同じ .fcrec を REC 再生で流した毎フレームの出力（正解）と、
    /// REC Export した TimelineAsset を再生した毎フレームの出力を、全 BlendShape と左右の目ボーンで比べる。
    /// </summary>
    /// <remarks>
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
        /// <see cref="RecEquivalenceScenarios.EnabledInMedium"/> の全シナリオ × 全フレームの刻みで、Timeline の出力が REC 再生と全フレーム一致する。
        /// </summary>
        /// <remarks>
        /// Unity Test Framework は <c>[UnityTest]</c> と <c>[TestCaseSource]</c> の併用に対応しない（IEnumerator を返す通常のテストとして
        /// 組まれて失敗する）ため、1 テストの中でシナリオを順に回し、不一致をまとめて報告する。
        /// </remarks>
        [Ignore("HID-585 で v2 の再生（HID-582）と Export（HID-583）で作り直す")]
        [UnityTest]
        public IEnumerator EnabledScenarios_TimelineMatchesRecPlaybackEveryFrame()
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
                    yield return run.Execute(RecEquivalenceScenarios.Get(names[i]), mode, f => _fixture = f);
                    compared++;

                    EquivalenceReport report = run.Report;
                    if (!report.Result.IsMatch)
                    {
                        string path = EquivalenceReportWriter.Write(directory, report);
                        failures.Add(report.ToSummary() + "差分レポート: " + path);
                    }

                    // シナリオごとに生成物を消す（Assets と StreamingAssets を溜めない）。
                    _fixture?.Dispose();
                    _fixture = null;
                }
            }

            if (failures.Count > 0)
            {
                Assert.Fail(failures.Count + " / " + compared + " 件が REC 再生と一致しない:\n\n" + string.Join("\n\n", failures));
            }

            // 有効なシナリオが 0 件なら比較せずに成功する。
            TestContext.WriteLine("compared " + compared + " case(s)");
        }

        /// <summary>同じシナリオの REC 再生を 2 回記録すると、全フレームが一致する（正解側が決定的であること）。</summary>
        [Ignore("HID-585 で v2 の再生（HID-582）と Export（HID-583）で作り直す")]
        [UnityTest]
        public IEnumerator Harness_RecPlaybackTwice_IsDeterministic()
        {
            _fixture = RecTimelineEquivalenceFixture.Create(RecEquivalenceScenarios.Get(HarnessScenario));
            var first = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            var second = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());

            yield return _fixture.CaptureRecPlayback(RecEquivalenceFrameStepMode.Fixed60, first);
            yield return _fixture.CaptureRecPlayback(RecEquivalenceFrameStepMode.Fixed60, second);

            EquivalenceResult result = EquivalenceComparer.Compare(first, second);
            Assert.That(result.IsMatch, Is.True, Summarize("REC 再生が決定的でない", result));
            Assert.That(first.FrameCount, Is.GreaterThan(100), "前提: 記録の長さ分のフレームを記録している");
        }

        /// <summary>
        /// 同じ Timeline を 2 回記録すると一致し、1 フレーム先の時刻を評価した記録とは不一致になる
        /// （わざと壊した入力を比較が正しく不一致と判定すること）。
        /// </summary>
        [UnityTest]
        [Ignore("HID-585 で v2 の再生（HID-582）と Export（HID-583）で作り直す")]
        public IEnumerator Harness_TimelineShiftedByOneFrame_IsReportedAsMismatch()
        {
            _fixture = RecTimelineEquivalenceFixture.Create(RecEquivalenceScenarios.Get(HarnessScenario));
            var times = new List<double>();
            for (int frame = 0; frame / 60d <= _fixture.Scenario.DurationSeconds; frame++)
            {
                times.Add(frame / 60d);
            }

            var first = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            var second = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            var shifted = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureTimeline(times, first);
            yield return _fixture.CaptureTimeline(times, second);
            yield return _fixture.CaptureTimeline(times, shifted, frameShift: 1);

            EquivalenceResult same = EquivalenceComparer.Compare(first, second);
            Assert.That(same.IsMatch, Is.True, Summarize("Timeline 再生が決定的でない", same));

            EquivalenceResult broken = EquivalenceComparer.Compare(first, shifted);
            Assert.That(broken.StructureError, Is.Null);
            Assert.That(broken.IsMatch, Is.False, "1 フレームずらした Timeline を不一致と判定できない");
            Assert.That(broken.FirstMismatch.HasValue, Is.True);

            var report = new EquivalenceReport("Medium", _fixture.Scenario, RecEquivalenceFrameStepMode.Fixed60, broken, _fixture.DescribeTimeline());
            StringAssert.Contains("最初の不一致: frame " + broken.FirstMismatch.Value.Frame, report.ToSummary());
            StringAssert.Contains("\"match\": false", report.ToJson());
        }

        internal static IEnumerable<RecEquivalenceFrameStepMode> StepModes()
        {
            yield return RecEquivalenceFrameStepMode.Fixed60;
            yield return RecEquivalenceFrameStepMode.Fixed120;
            yield return RecEquivalenceFrameStepMode.Jitter;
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

    /// <summary>1 シナリオ × 1 フレームの刻みの往復検証を実行する（必須テストと現状調査で共用）。</summary>
    internal sealed class RecTimelineEquivalenceRun
    {
        public const string Tier = "Medium";

        public EquivalenceReport Report { get; private set; }

        /// <param name="onFixtureCreated">作った fixture を呼び出し側の後片付けに渡す。</param>
        public IEnumerator Execute(
            RecEquivalenceScenario scenario,
            RecEquivalenceFrameStepMode mode,
            System.Action<RecTimelineEquivalenceFixture> onFixtureCreated)
        {
            RecTimelineEquivalenceFixture fixture = RecTimelineEquivalenceFixture.Create(scenario);
            onFixtureCreated?.Invoke(fixture);

            var expected = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return fixture.CaptureRecPlayback(mode, expected);

            var times = new double[expected.FrameCount];
            for (int i = 0; i < times.Length; i++)
            {
                times[i] = expected.GetTime(i);
            }

            var actual = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return fixture.CaptureTimeline(times, actual);

            EquivalenceResult result = EquivalenceComparer.Compare(expected, actual);
            Report = new EquivalenceReport(Tier, scenario, mode, result, fixture.DescribeTimeline());
        }
    }
}
#endif
