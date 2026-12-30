#if UNITY_EDITOR
using System;
using System.Collections;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// 録画した表情の抑止リスト（HID-531）が、REC 再生（正解）と、Export した Timeline の Edit プレビューで効くことを確かめる（HID-546）。
    /// Play（Director 再生）の一致は往復検証の <c>expression-suppression</c> シナリオ（<see cref="RecTimelineEquivalenceTests"/>）で見る。
    /// </summary>
    /// <remarks>
    /// <c>expression-suppression</c> シナリオでは、angry（squint を抑止）を [0.4, 0.95) と [1.25, 1.32) に押す。
    /// その外では overlay の Analog 消費者（Squint）が値を出す。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class TimelineExpressionSuppressionTests : SizedTestFixture
    {
        private const string Scenario = "expression-suppression";

        /// <summary>renderer の BlendShape weight（0..100）の許容誤差。</summary>
        private const float Tolerance = 0.01f;

        /// <summary>smile だけが出ている時刻（angry の前）。</summary>
        private const double BeforeAngrySeconds = 0.35d;

        /// <summary>angry がスタックにあり、遷移も終わっている時刻（抑止中の Analog の更新後）。</summary>
        private const double DuringAngrySeconds = 0.85d;

        /// <summary>angry が外れ、遷移も終わった後の時刻。</summary>
        private const double AfterAngrySeconds = 1.2d;

        private static readonly int AngryIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Angry");
        private static readonly int SquintIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Squint");

        private RecTimelineEquivalenceFixture _fixture;
        private EquivalenceCharacter _character;
        private TimelinePreviewCompositor _compositor;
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
            _compositor?.Dispose();
            _compositor = null;
            _character?.Dispose();
            _character = null;
            _fixture?.Dispose();
            _fixture = null;
        }

        /// <summary>
        /// 前提の固定: REC 再生では、angry が出ている間だけ squint が止まる
        /// （往復検証の一致が、抑止の無い出力どうしの一致にならないこと）。
        /// </summary>
        [UnityTest]
        public IEnumerator CaptureRecPlayback_AngryOnStack_SuppressesSquint()
        {
            _fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(RecEquivalenceScenarios.Get(Scenario));
            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, live, null);
            var trace = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureRecPlayback(
                RecEquivalenceFrameStepMode.Fixed60, trace, RecTimelineEquivalenceFixture.LiveRecordingName);

            float[] before = ReadFrameAt(trace, BeforeAngrySeconds);
            Assert.That(before[SquintIndex], Is.GreaterThan(1f), "angry の前は overlay の Squint が出る");

            float[] during = ReadFrameAt(trace, DuringAngrySeconds);
            Assert.That(during[AngryIndex], Is.GreaterThan(1f), "angry が出る");
            Assert.That(during[SquintIndex], Is.EqualTo(0f).Within(Tolerance), "angry の間は squint が止まる");

            float[] after = ReadFrameAt(trace, AfterAngrySeconds);
            Assert.That(after[SquintIndex], Is.GreaterThan(1f), "angry が外れると squint が戻る");
        }

        /// <summary>
        /// Edit プレビュー（Compositor）でも、録画で angry が出ていた区間は squint が止まり、その外では戻る。
        /// </summary>
        [UnityTest]
        public IEnumerator Evaluate_AngryActiveInRecording_SuppressesSquint()
        {
            _fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(RecEquivalenceScenarios.Get(Scenario));
            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            string recordingPath = null;
            yield return _fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, live, p => recordingPath = p);
            _fixture.ExportRecording(recordingPath);

            _character = EquivalenceCharacter.Create(_fixture.ProfileAsset, _fixture.Timeline, withRecBinding: false, withTimelineReceiver: false);
            yield return null;

            TimelineProfileSource.InvalidateCache(_fixture.ProfileAsset);
            _compositor = new TimelinePreviewCompositor(
                _character.Controller,
                _fixture.ProfileAsset,
                TimelineProfileSource.Resolve(_fixture.ProfileAsset),
                null,
                _fixture.Timeline);
            Assert.That(_compositor.CanRender, Is.True, "前提: Export 直後の Timeline は Bake を解決できる");

            float[] before = EvaluatePreview(BeforeAngrySeconds);
            Assert.That(before[SquintIndex], Is.GreaterThan(1f), "angry の前は overlay の Squint が出る");

            float[] during = EvaluatePreview(DuringAngrySeconds);
            Assert.That(during[AngryIndex], Is.GreaterThan(1f), "angry が出る");
            Assert.That(during[SquintIndex], Is.EqualTo(0f).Within(Tolerance), "angry の間は squint が止まる");

            float[] after = EvaluatePreview(AfterAngrySeconds);
            Assert.That(after[SquintIndex], Is.GreaterThan(1f), "angry が外れると squint が戻る");
        }

        private float[] EvaluatePreview(double time)
        {
            _compositor.Evaluate(time);
            var weights = new float[RecEquivalenceSpec.MeshBlendShapes.Length];
            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] = _character.Renderer.GetBlendShapeWeight(i);
            }

            return weights;
        }

        /// <summary><paramref name="time"/> 以上の最初のフレームの BlendShape 値。</summary>
        private static float[] ReadFrameAt(EquivalenceFrameTrace trace, double time)
        {
            for (int frame = 0; frame < trace.FrameCount; frame++)
            {
                if (trace.GetTime(frame) >= time)
                {
                    var values = new float[RecEquivalenceSpec.MeshBlendShapes.Length];
                    for (int i = 0; i < values.Length; i++)
                    {
                        values[i] = trace.GetValue(frame, i);
                    }

                    return values;
                }
            }

            Assert.Fail($"前提: t={time} のフレームが記録にある");
            return null;
        }
    }
}
#endif
