#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Tests.Shared;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// 録画中のライブ出力 ⇔ REC 再生の決定性の検証（HID-585。Medium）。
    /// シナリオの入力を実際の入力源（Profile SO の Fake binding が registry に登録した trigger / Analog / 目線 / 値提供型と、
    /// レイヤー weight）へ流しながら <c>RecCharacterBinding</c> で録画し、録画中の毎フレームの出力を正解にして、
    /// 同じテイクの REC 再生を全 BlendShape と左右の目ボーンで比べる。
    /// </summary>
    /// <remarks>
    /// <para>REC は入力源ごとの出力を記録し、再生は同じ合成点へ流して下流を計算し直す（HID-576 の案 A-2。HID-580〜582）。
    /// 同じフレームの刻みで再生したとき、ライブと REC 再生は float のビット単位で一致しなければならない（許容誤差ゼロ）。</para>
    /// <para>不一致のときは差分レポートを <c>test-results/rec-timeline-equivalence/</c> に書く（Tier は <c>Live-REC</c>）。</para>
    /// <para>Live ⇔ Timeline（許容誤差つき）は、REC Export の v2 対応（HID-583）の後に作り直す。</para>
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class RecLiveEquivalenceTests : SizedTestFixture
    {
        public const string LiveRecTier = "Live-REC";
        public const string LiveTimelineTier = "Live-Timeline";
        public const string RecRecTier = "REC-REC";

        private static readonly int SmileIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Smile");
        private static readonly int SquintIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Squint");
        private static readonly int BlinkIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Blink");
        private static readonly int EyeWideIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "EyeWide");
        private static readonly int LeftEyeChannel = RecEquivalenceSpec.MeshBlendShapes.Length;

        private readonly List<RecTimelineEquivalenceFixture> _fixtures = new List<RecTimelineEquivalenceFixture>();
        private float _previousCaptureDeltaTime;
        private float _previousTimeScale;
        private float _previousMaximumDeltaTime;

        [SetUp]
        public void SetUp()
        {
            _previousCaptureDeltaTime = Time.captureDeltaTime;
            _previousTimeScale = Time.timeScale;
            _previousMaximumDeltaTime = Time.maximumDeltaTime;
        }

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _previousCaptureDeltaTime;
            Time.timeScale = _previousTimeScale;
            Time.maximumDeltaTime = _previousMaximumDeltaTime;
            DisposeFixtures();
        }

        /// <summary>
        /// <see cref="RecEquivalenceScenarios.EnabledInLive"/> の全シナリオ × 全フレームの刻み（60 / 120 fps 固定、可変）で、
        /// REC 再生の出力が録画中のライブ出力と全フレーム・ビット単位で一致する。
        /// </summary>
        /// <remarks>
        /// Unity Test Framework は <c>[UnityTest]</c> と <c>[TestCaseSource]</c> の併用に対応しないため、1 テストの中でシナリオを順に回し、
        /// 不一致をまとめて報告する。
        /// </remarks>
        [UnityTest]
        public IEnumerator EnabledScenarios_RecPlaybackMatchesLiveBitExactEveryFrame()
        {
            var failures = new List<string>();
            int compared = 0;
            IReadOnlyList<string> names = RecEquivalenceScenarios.AllNames();
            for (int i = 0; i < names.Count; i++)
            {
                if (!RecEquivalenceScenarios.EnabledInLive.Contains(names[i]))
                {
                    continue;
                }

                foreach (RecEquivalenceFrameStepMode mode in StepModes())
                {
                    var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get(names[i]), mode, null);
                    yield return run.Execute(AddFixture);
                    compared++;
                    CollectFailure(failures, run.Report);
                    DisposeFixtures();
                }
            }

            AssertNoFailures(failures, compared);
        }

        /// <summary>
        /// 仕組みの検査: ライブ録画は表情・Analog・値提供型のどれも出力に出す（比べる値が空でない）。
        /// また、REC 再生を 1 フレームずらしたものはビット単位の比較で不一致と判定される。
        /// </summary>
        [UnityTest]
        public IEnumerator Harness_LiveOutputMovesAndOneFrameShiftIsReportedAsMismatch()
        {
            var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get("override-mask"), RecEquivalenceFrameStepMode.Fixed60, null);
            yield return run.Execute(AddFixture);

            EquivalenceFrameTrace live = run.Live;
            Assert.That(live.FrameCount, Is.GreaterThan(100), "前提: 記録の長さ分のフレームを記録している");
            Assert.That(MaxValue(live, SmileIndex), Is.GreaterThan(50f), "trigger の表情がライブ出力に出ていない");
            Assert.That(MaxValue(live, SquintIndex), Is.GreaterThan(10f), "Analog の表情がライブ出力に出ていない");
            Assert.That(MaxValue(live, BlinkIndex), Is.GreaterThan(10f), "値提供型がライブ出力に出ていない");
            AssertBitExact(run.Report);

            EquivalenceResult broken = EquivalenceComparer.CompareBitExact(live, run.Rec.ShiftValues(1));
            Assert.That(broken.StructureError, Is.Null);
            Assert.That(broken.IsMatch, Is.False, "1 フレームずらした REC 再生を不一致と判定できない");
        }

        /// <summary>同じ録画を 2 回 REC 再生すると、2 回の出力が全フレーム・ビット単位で一致する。</summary>
        [UnityTest]
        public IEnumerator RecPlaybackTwice_SameRecording_IsBitExact()
        {
            var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get("random-mix-1"), RecEquivalenceFrameStepMode.Jitter, null);
            yield return run.Execute(AddFixture);
            AssertBitExact(run.Report);

            var second = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return run.Fixture.CaptureRecPlayback(
                RecEquivalenceFrameStepMode.Jitter, second, RecTimelineEquivalenceFixture.LiveRecordingName, null);

            EquivalenceResult result = EquivalenceComparer.CompareBitExact(run.Rec, second);
            AssertBitExact(new EquivalenceReport(
                RecRecTier, run.Scenario, RecEquivalenceFrameStepMode.Jitter, result, Array.Empty<string>(), "REC#1", "REC#2"));
            Assert.That(run.Rec.FrameCount, Is.GreaterThan(100), "前提: 記録の長さ分のフレームを記録している");
        }

        /// <summary>
        /// 補間のオプションを有効にしても、録画と同じ刻みで再生すれば各フレームが録画のフレームそのものに当たり、ビット単位で一致する
        /// （補間はフレームの間にだけ効く）。
        /// </summary>
        [UnityTest]
        public IEnumerator RecPlayback_InterpolationEnabledAtSameFrameRate_IsBitExact()
        {
            var options = new RecLiveRunOptions { InterpolatePlayback = true };
            var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get("random-mix-2"), RecEquivalenceFrameStepMode.Jitter, options);
            yield return run.Execute(AddFixture);
            AssertBitExact(run.Report);
        }

        /// <summary>
        /// timeScale ≠ 1、maximumDeltaTime を超えるヒッチ、可変フレームレートでも、録画と同じ条件で再生すれば全フレームがビット単位で一致する
        /// （記録の時刻はフレーム番号とそのフレームの dt で持つ。HID-581）。
        /// </summary>
        [UnityTest]
        public IEnumerator TimeVariations_RecPlaybackMatchesLiveBitExact()
        {
            var cases = new List<(string Scenario, RecEquivalenceFrameStepMode Mode, RecLiveRunOptions Options, string Label)>
            {
                ("random-mix-1", RecEquivalenceFrameStepMode.Fixed60, new RecLiveRunOptions { TimeScale = 0.5f }, "timeScale=0.5"),
                ("random-mix-3", RecEquivalenceFrameStepMode.Jitter, new RecLiveRunOptions { TimeScale = 1.7f }, "timeScale=1.7 jitter"),
                ("expr-interrupt", RecEquivalenceFrameStepMode.Fixed120, new RecLiveRunOptions { TimeScale = 0.25f }, "timeScale=0.25"),
                ("random-mix-2", RecEquivalenceFrameStepMode.Hitch, new RecLiveRunOptions { MaximumDeltaTime = 0.1f }, "hitch>maximumDeltaTime"),
                ("gaze-dense", RecEquivalenceFrameStepMode.Hitch, new RecLiveRunOptions { MaximumDeltaTime = 0.1f, TimeScale = 0.8f }, "hitch+timeScale"),
                ("analog-ramp", RecEquivalenceFrameStepMode.Jitter, null, "jitter"),
            };

            var failures = new List<string>();
            foreach (var testCase in cases)
            {
                var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get(testCase.Scenario), testCase.Mode, testCase.Options);
                yield return run.Execute(AddFixture);
                CollectFailure(failures, run.Report, testCase.Label);
                double gap = MaxFrameGap(run.Live);
                TestContext.WriteLine($"[{testCase.Label}] frames={run.Live.FrameCount} maxGap={gap:0.000000}");
                if (testCase.Options != null && testCase.Options.MaximumDeltaTime.HasValue
                    && gap <= testCase.Options.MaximumDeltaTime.Value)
                {
                    failures.Add($"[{testCase.Label}] 前提: maximumDeltaTime を超えるフレームが無い（maxGap={gap}）");
                }

                DisposeFixtures();
            }

            AssertNoFailures(failures, cases.Count);
        }

        /// <summary>
        /// HID-578: 録画の途中で Analog と目線の入力源が無効になると、ライブでは Analog の表情が消えて目線が rest に戻る。
        /// REC 再生でも validity を記録から戻すので、最後の値を保ち続けずに同じ出力になる（全フレーム・ビット単位）。
        /// </summary>
        [UnityTest]
        public IEnumerator AnalogSourceInvalidatedMidRecording_RecPlaybackMatchesLiveBitExact()
        {
            const double invalidFrom = 0.6d;
            const double invalidUntil = 0.95d;
            var options = new RecLiveRunOptions
            {
                OnLiveFrame = context =>
                {
                    bool valid = context.ElapsedSeconds < invalidFrom || context.ElapsedSeconds >= invalidUntil;
                    ResolveAnalog(context.Controller, RecEquivalenceSpec.AnalogSourceId).IsValid = valid;
                    ResolveAnalog(context.Controller, RecEquivalenceSpec.GazeSourceId).IsValid = valid;
                },
            };

            var run = new RecLiveRecordAndReplay(AnalogInvalidationScenario(), RecEquivalenceFrameStepMode.Jitter, options);
            yield return run.Execute(AddFixture);

            EquivalenceFrameTrace live = run.Live;
            float[] restEye = ReadRotation(live, FirstFrameAtOrAfter(live, 0d), LeftEyeChannel);
            float[] lookingEye = ReadRotation(live, FirstFrameAtOrAfter(live, 0.5d), LeftEyeChannel);
            int during = FirstFrameAtOrAfter(live, 0.8d);
            Assert.That(live.GetValue(FirstFrameAtOrAfter(live, 0.5d), SquintIndex), Is.GreaterThan(1f), "前提: 無効化の前は Analog の表情が出ている");
            Assert.That(lookingEye, Is.Not.EqualTo(restEye), "前提: 無効化の前は目線が rest から動いている");
            Assert.That(live.GetValue(during, SquintIndex), Is.EqualTo(0f), "前提: 無効化の間はライブで Analog の表情が消える");
            Assert.That(ReadRotation(live, during, LeftEyeChannel), Is.EqualTo(restEye), "前提: 無効化の間はライブで目線が rest に戻る");
            AssertBitExact(run.Report);
        }

        /// <summary>
        /// HID-579: Analog の表情（squint）が抑止元（smile を弱める）で、目線バイアスの元にもなる Profile で、
        /// REC 再生は記録した Analog の表情の適用度を読むので、抑止と目線バイアスがライブと同じに効く（全フレーム・ビット単位）。
        /// </summary>
        [UnityTest]
        public IEnumerator AnalogExpressionSuppressesAndBiasesGaze_RecPlaybackMatchesLiveBitExact()
        {
            var run = new RecLiveRecordAndReplay(AnalogSuppressionScenario(), RecEquivalenceFrameStepMode.Fixed60, null);
            yield return run.Execute(AddFixture);

            EquivalenceFrameTrace live = run.Live;
            int analogOff = FirstFrameAtOrAfter(live, 0.7d);
            int analogOn = FirstFrameAtOrAfter(live, 1.2d);
            Assert.That(live.GetValue(analogOff, SmileIndex), Is.GreaterThan(90f), "前提: Analog の表情が無い間は smile が出きっている");
            Assert.That(live.GetValue(analogOn, SmileIndex), Is.LessThan(live.GetValue(analogOff, SmileIndex) - 10f), "前提: Analog の表情が smile を抑止する");
            Assert.That(
                ReadRotation(live, analogOn, LeftEyeChannel),
                Is.Not.EqualTo(ReadRotation(live, analogOff, LeftEyeChannel)),
                "前提: Analog の表情の目線バイアスで、同じ目線の入力でも目の向きが変わる");
            AssertBitExact(run.Report);
        }

        /// <summary>
        /// REC を参照しない自作の <see cref="IInputSource"/>（<see cref="UserWrittenWaveInputSource"/>。dt を自分で積算し、ときどき無効になる）
        /// の出力は、REC に何も登録せずに記録され、REC 再生でライブと全フレーム・ビット単位で一致する。
        /// </summary>
        [UnityTest]
        public IEnumerator UserWrittenInputSource_RecordedWithoutRegistration_RecPlaybackMatchesLiveBitExact()
        {
            // 自作の入力源は外部入力が来ている間だけ値を出す。録画するキャラクターでだけ立てるので、REC 再生の値は記録から戻した値に限られる。
            var options = new RecLiveRunOptions
            {
                OnLiveFrame = context => ResolveUserWritten(context.Controller).Driven = true,
            };
            var run = new RecLiveRecordAndReplay(UserWrittenSourceScenario(), RecEquivalenceFrameStepMode.Jitter, options);
            yield return run.Execute(AddFixture);

            EquivalenceFrameTrace live = run.Live;
            Assert.That(MaxValue(live, EyeWideIndex), Is.GreaterThan(50f), "前提: 自作の入力源の値がライブ出力に出ている");
            Assert.That(MinValue(live, EyeWideIndex), Is.EqualTo(0f), "前提: 自作の入力源が無効の間は値が消える");
            AssertBitExact(run.Report);
        }

        /// <summary>
        /// 録画の後で Profile（レイヤーの優先度と排他モード、Expression の値・遷移・OverrideMask・抑止、目線の角度とバイアス）を変えても、
        /// REC 再生は記録開始時の設定で下流を計算し直すので、録画中のライブ出力とビット単位で一致する。
        /// 変えた Profile はライブの出力を実際に変える（比較が空振りしていない）。
        /// </summary>
        [UnityTest]
        public IEnumerator ProfileChangedAfterRecording_RecPlaybackFollowsRecordingStartSnapshot()
        {
            var options = new RecLiveRunOptions { BeforePlayback = MutateProfile };
            var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get("override-mask"), RecEquivalenceFrameStepMode.Fixed60, options);
            yield return run.Execute(AddFixture);
            AssertBitExact(run.Report);

            // 変えた Profile でもう一度ライブ録画すると、元のライブ出力と違う（Profile の変更が出力に効いている）。
            var mutatedLive = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return run.Fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, mutatedLive, null, null);
            Assert.That(
                EquivalenceComparer.CompareBitExact(run.Live, mutatedLive).IsMatch,
                Is.False,
                "前提: 変えた Profile はライブの出力を変える");
        }

        /// <summary>
        /// 録画中に Inspector で目線バイアスの量を変えると、ライブの出力はその時点から変わるが、REC 再生は記録開始時の設定
        /// （スナップショット）に従う。変える前のフレームはライブとビット単位で一致し、全体は「変えずに録画したライブ出力」とビット単位で一致する。
        /// </summary>
        [UnityTest]
        public IEnumerator GazeBiasEditedDuringRecording_RecPlaybackFollowsRecordingStartSnapshot()
        {
            const double editAt = 0.9d;
            bool edited = false;
            int editFrame = -1;
            var options = new RecLiveRunOptions
            {
                OnLiveFrame = context =>
                {
                    if (!edited && context.ElapsedSeconds >= editAt)
                    {
                        edited = true;
                        editFrame = context.Frame;
                        context.Profile.GazeChannels[0].expressionBiases[0].amount = 0.05f;
                    }
                },
            };

            var run = new RecLiveRecordAndReplay(AnalogSuppressionScenario(), RecEquivalenceFrameStepMode.Fixed60, options);
            yield return run.Execute(AddFixture);
            Assert.That(editFrame, Is.GreaterThan(0), "前提: 録画中にバイアスを変えた");

            EquivalenceResult whole = EquivalenceComparer.CompareBitExact(run.Live, run.Rec);
            Assert.That(whole.StructureError, Is.Null, whole.StructureError);
            Assert.That(whole.IsMatch, Is.False, "前提: 変えた後のライブ出力は、記録開始時の設定で計算し直した REC 再生と違う");
            Assert.That(whole.FirstMismatch.Value.Frame, Is.GreaterThanOrEqualTo(editFrame), "変える前のフレームはライブと一致する");

            // 同じ入力を、バイアスを変えずにライブ録画した出力が、REC 再生の正解。
            var reference = new RecLiveRecordAndReplay(AnalogSuppressionScenario(), RecEquivalenceFrameStepMode.Fixed60, null);
            yield return reference.Execute(AddFixture);
            AssertBitExact(reference.Report);
            EquivalenceResult snapshot = EquivalenceComparer.CompareBitExact(reference.Live, run.Rec);
            AssertBitExact(new EquivalenceReport(
                LiveRecTier, run.Scenario, RecEquivalenceFrameStepMode.Fixed60, snapshot, Array.Empty<string>(), "Live(変更なし)", "REC(録画中に変更)"));
        }

        /// <summary>
        /// 録画開始時に表情が遷移の途中（押した直後）でも、REC 再生は入力源ごとの出力を戻すので、最初のフレームから
        /// ライブとビット単位で一致する（遷移の途中の状態を基準から作り直さない）。
        /// </summary>
        [UnityTest]
        public IEnumerator RecordingStartedMidTransition_RecPlaybackMatchesLiveBitExact()
        {
            var options = new RecLiveRunOptions { SettleFrames = 4 };
            var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get("baseline-trigger"), RecEquivalenceFrameStepMode.Fixed120, options);
            yield return run.Execute(AddFixture);

            float first = run.Live.GetValue(0, SmileIndex);
            Assert.That(first, Is.GreaterThan(0f).And.LessThan(99f), "前提: 録画開始のフレームで smile が遷移の途中");
            AssertBitExact(run.Report);
        }

        /// <summary>
        /// Live ⇔ Timeline（許容誤差つき）。REC Export の v2 対応（HID-583）が入った後に、ライブ録画を Export した Timeline で作り直す。
        /// </summary>
        [Ignore("HID-585 第 2 段階: HID-583（v2 からの Export）の後で、ライブ録画を Export した Timeline と比べる形に作り直す")]
        [UnityTest]
        public IEnumerator EnabledScenarios_TimelineMatchesLiveWithinTolerance()
        {
            var failures = new List<string>();
            int compared = 0;
            IReadOnlyList<string> names = RecEquivalenceScenarios.AllNames();
            for (int i = 0; i < names.Count; i++)
            {
                if (!RecEquivalenceScenarios.EnabledInLive.Contains(names[i]))
                {
                    continue;
                }

                foreach (RecEquivalenceFrameStepMode mode in StepModes())
                {
                    var run = new RecLiveRecordAndReplay(RecEquivalenceScenarios.Get(names[i]), mode, null);
                    yield return run.Execute(AddFixture);
                    run.Fixture.ExportRecording(run.RecordingPath);
                    var times = new double[run.Live.FrameCount];
                    for (int f = 0; f < times.Length; f++)
                    {
                        times[f] = run.Live.GetTime(f);
                    }

                    var timeline = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
                    yield return run.Fixture.CaptureTimeline(times, timeline);
                    compared++;
                    CollectFailure(failures, new EquivalenceReport(
                        LiveTimelineTier, run.Scenario, mode, EquivalenceComparer.Compare(run.Live, timeline), run.Fixture.DescribeTimeline(), "Live", "Timeline"));
                    DisposeFixtures();
                }
            }

            AssertNoFailures(failures, compared);
        }

        internal static IEnumerable<RecEquivalenceFrameStepMode> StepModes()
        {
            yield return RecEquivalenceFrameStepMode.Fixed60;
            yield return RecEquivalenceFrameStepMode.Fixed120;
            yield return RecEquivalenceFrameStepMode.Jitter;
        }

        private static double T(double seconds)
        {
            return RecEquivalenceScenarioBuilder.OffGrid(seconds);
        }

        /// <summary>HID-578: Analog の上下と目線のサンプル（無効化の区間はテストが入力源の validity で作る）。</summary>
        private static RecEquivalenceScenario AnalogInvalidationScenario()
        {
            var builder = new RecEquivalenceScenarioBuilder("analog-invalidation", 0, 1.6d);
            for (int i = 0; i <= 70; i++)
            {
                double phase = i / 70d;
                builder.Analog(T(0.05d + i * 0.02d), (float)(0.2d + 0.8d * Math.Abs(Math.Sin(phase * 5d))));
            }

            for (int i = 0; i < 15; i++)
            {
                builder.Gaze(T(0.05d + i * 0.1d), (float)Math.Sin(i * 0.7d) * 0.8f, (float)Math.Cos(i * 0.9d) * 0.6f);
            }

            return builder.Build();
        }

        /// <summary>
        /// HID-579: squint（overlay の Analog の表情）が smile を抑止し、目線バイアス（量 0.6）の元になる Profile。
        /// smile を押したまま、Analog を 0 → 1 → 0 と変え、目線は一定にする。
        /// </summary>
        private static RecEquivalenceScenario AnalogSuppressionScenario()
        {
            RecEquivalenceSpec.ExpressionSpec squint = default;
            foreach (RecEquivalenceSpec.ExpressionSpec spec in RecEquivalenceSpec.Expressions)
            {
                if (spec.Id == RecEquivalenceSpec.SquintExpressionId)
                {
                    squint = spec;
                }
            }

            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.LastWins,
                Array.Empty<RecEquivalenceSpec.ExpressionSpec>(),
                replacedExpressions: new[] { squint.WithSuppressedExpressions(RecEquivalenceSpec.SmileExpressionId) },
                gazeBiases: new[] { new RecEquivalenceSpec.GazeBiasSpec(RecEquivalenceSpec.SquintExpressionId, 0.6f) });
            return new RecEquivalenceScenarioBuilder("analog-suppression-gaze-bias", 0, 1.8d)
                .WithProfile(profile)
                .Gaze(T(0.03), 0.2f, 0.3f)
                .Analog(T(0.05), 0f)
                .TriggerOn(T(0.10), RecEquivalenceSpec.SmileExpressionId)
                .Analog(T(0.80), 0.5f)
                .Analog(T(0.90), 1f)
                .Analog(T(1.40), 0.3f)
                .Analog(T(1.60), 0f)
                .Build();
        }

        /// <summary>自作の入力源を face レイヤーに宣言した Profile で、表情の切り替えを重ねる。</summary>
        private static RecEquivalenceScenario UserWrittenSourceScenario()
        {
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.LastWins,
                Array.Empty<RecEquivalenceSpec.ExpressionSpec>(),
                declaresUserWrittenSource: true);
            return new RecEquivalenceScenarioBuilder("user-written-source", 0, 2.2d)
                .WithProfile(profile)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.70), RecEquivalenceSpec.ShockExpressionId)
                .TriggerOff(T(1.10), RecEquivalenceSpec.ShockExpressionId)
                .TriggerOff(T(1.60), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>録画の後で Profile の下流の設定と上流の設定を変える。StreamingAssets の profile.json があれば消して SO を読ませる。</summary>
        private static void MutateProfile(FacialCharacterProfileSO profile)
        {
            for (int i = 0; i < profile.Layers.Count; i++)
            {
                profile.Layers[i].priority = profile.Layers.Count - 1 - i;
                profile.Layers[i].exclusionMode = ExclusionMode.Blend;
            }

            for (int i = 0; i < profile.Expressions.Count; i++)
            {
                var expression = profile.Expressions[i];
                expression.transitionDuration = 0f;
                expression.layerOverrideMask = new List<string>();
                expression.suppressedExpressions = new List<string> { RecEquivalenceSpec.AngryExpressionId };
                if (expression.cachedSnapshot != null)
                {
                    expression.cachedSnapshot.transitionDuration = 0f;
                    for (int b = 0; b < expression.cachedSnapshot.blendShapes.Count; b++)
                    {
                        expression.cachedSnapshot.blendShapes[b].value *= 0.5f;
                    }
                }
            }

            GazeChannel gaze = profile.GazeChannels[0];
            gaze.lookUpAngle *= 0.5f;
            gaze.lookDownAngle *= 2f;
            gaze.outerYawAngle *= 0.3f;
            gaze.innerYawAngle *= 1.5f;
            gaze.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = RecEquivalenceSpec.SmileExpressionId, amount = 0.7f });

            string json = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(profile.CharacterAssetName);
            if (!string.IsNullOrEmpty(json) && File.Exists(json))
            {
                File.Delete(json);
            }
        }

        private static FakeAnalogInputSource ResolveAnalog(Hidano.FacialControl.Adapters.Playable.FacialController controller, string sourceId)
        {
            IInputSourceRegistry registry = controller.InputSourceRegistry;
            if (registry == null || !registry.TryResolve(sourceId, out IInputSource source) || !(source is FakeAnalogInputSource analog))
            {
                throw new InvalidOperationException("Analog 入力源が登録されていません: " + sourceId);
            }

            return analog;
        }

        private static UserWrittenWaveInputSource ResolveUserWritten(Hidano.FacialControl.Adapters.Playable.FacialController controller)
        {
            IInputSourceRegistry registry = controller.InputSourceRegistry;
            if (registry == null
                || !registry.TryResolve(RecEquivalenceSpec.UserWrittenSourceId, out IInputSource source)
                || !(source is UserWrittenWaveInputSource user))
            {
                throw new InvalidOperationException("自作の入力源が登録されていません: " + RecEquivalenceSpec.UserWrittenSourceId);
            }

            return user;
        }

        private static double MaxFrameGap(EquivalenceFrameTrace trace)
        {
            double max = 0d;
            for (int frame = 1; frame < trace.FrameCount; frame++)
            {
                max = Math.Max(max, trace.GetTime(frame) - trace.GetTime(frame - 1));
            }

            return max;
        }

        private void AddFixture(RecTimelineEquivalenceFixture fixture)
        {
            _fixtures.Add(fixture);
        }

        private void DisposeFixtures()
        {
            for (int i = _fixtures.Count - 1; i >= 0; i--)
            {
                _fixtures[i].Dispose();
            }

            _fixtures.Clear();
        }

        private static void CollectFailure(List<string> failures, EquivalenceReport report, string label = null)
        {
            if (report.Result.IsMatch)
            {
                return;
            }

            string directory = EquivalenceReportWriter.ResolveDirectory(UnityEngine.Application.dataPath);
            string path = EquivalenceReportWriter.Write(directory, report);
            failures.Add((label != null ? "[" + label + "] " : string.Empty) + report.ToSummary() + "差分レポート: " + path);
        }

        private static void AssertNoFailures(List<string> failures, int compared)
        {
            if (failures.Count > 0)
            {
                Assert.Fail(failures.Count + " / " + compared + " 件で REC 再生がライブ出力とビット単位で一致しない:\n\n" + string.Join("\n\n", failures));
            }

            TestContext.WriteLine("compared " + compared + " case(s)");
        }

        private static void AssertBitExact(EquivalenceReport report)
        {
            var failures = new List<string>();
            CollectFailure(failures, report);
            AssertNoFailures(failures, 1);
        }

        private static int FirstFrameAtOrAfter(EquivalenceFrameTrace trace, double time)
        {
            for (int frame = 0; frame < trace.FrameCount; frame++)
            {
                if (trace.GetTime(frame) >= time)
                {
                    return frame;
                }
            }

            Assert.Fail($"前提: t={time} のフレームが記録にある");
            return -1;
        }

        private static float[] ReadRotation(EquivalenceFrameTrace trace, int frame, int channel)
        {
            trace.GetRotation(frame, channel, out float x, out float y, out float z, out float w);
            return new[] { x, y, z, w };
        }

        private static float MaxValue(EquivalenceFrameTrace trace, int channel)
        {
            float max = float.MinValue;
            for (int frame = 0; frame < trace.FrameCount; frame++)
            {
                max = Mathf.Max(max, trace.GetValue(frame, channel));
            }

            return max;
        }

        private static float MinValue(EquivalenceFrameTrace trace, int channel)
        {
            float min = float.MaxValue;
            for (int frame = 0; frame < trace.FrameCount; frame++)
            {
                min = Mathf.Min(min, trace.GetValue(frame, channel));
            }

            return min;
        }
    }

    /// <summary>1 シナリオのライブ録画と、そのテイクの REC 再生を実行し、ビット単位で比べる（HID-585）。</summary>
    internal sealed class RecLiveRecordAndReplay
    {
        private readonly RecEquivalenceFrameStepMode _mode;
        private readonly RecLiveRunOptions _options;

        public RecLiveRecordAndReplay(RecEquivalenceScenario scenario, RecEquivalenceFrameStepMode mode, RecLiveRunOptions options)
        {
            Scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
            _mode = mode;
            _options = options;
        }

        public RecEquivalenceScenario Scenario { get; }

        public RecTimelineEquivalenceFixture Fixture { get; private set; }

        /// <summary>録画中のライブ出力。</summary>
        public EquivalenceFrameTrace Live { get; private set; }

        /// <summary>REC 再生の出力。</summary>
        public EquivalenceFrameTrace Rec { get; private set; }

        public string RecordingPath { get; private set; }

        /// <summary>Live ⇔ REC 再生のビット単位の比較。</summary>
        public EquivalenceReport Report { get; private set; }

        /// <param name="onFixtureCreated">作った fixture を呼び出し側の後片付けに渡す。</param>
        public IEnumerator Execute(Action<RecTimelineEquivalenceFixture> onFixtureCreated)
        {
            Fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(Scenario);
            onFixtureCreated?.Invoke(Fixture);

            Live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return Fixture.CaptureLiveRecording(_mode, Live, p => RecordingPath = p, _options);

            Rec = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return Fixture.CaptureRecPlayback(_mode, Rec, RecTimelineEquivalenceFixture.LiveRecordingName, _options);

            Report = new EquivalenceReport(
                RecLiveEquivalenceTests.LiveRecTier,
                Scenario,
                _mode,
                EquivalenceComparer.CompareBitExact(Live, Rec),
                Array.Empty<string>(),
                "Live",
                "REC");
        }
    }
}
#endif
