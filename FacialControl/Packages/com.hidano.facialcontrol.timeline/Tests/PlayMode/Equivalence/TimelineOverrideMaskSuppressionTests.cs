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
    /// 録画した表情の OverrideMask（他レイヤーの抑制）が、REC 再生（正解）と、Export した Timeline の Edit プレビューで効くことを確かめる（HID-297）。
    /// Play（Director 再生）の一致は往復検証の <c>override-mask</c> シナリオ（<see cref="RecTimelineEquivalenceTests"/>）で見る。
    /// </summary>
    /// <remarks>
    /// <c>override-mask</c> シナリオでは、shock（overlay / face を抑制）がスタックにあるのは [0.5, 1.1) と [1.4, 1.7)。
    /// その外では overlay の Analog 消費者（Squint）と face の値提供型（Blink / JawOpen）が値を出す。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class TimelineOverrideMaskSuppressionTests : SizedTestFixture
    {
        private const string Scenario = "override-mask";

        /// <summary>renderer の BlendShape weight（0..100）の許容誤差。</summary>
        private const float Tolerance = 0.01f;

        /// <summary>smile だけが出ている時刻（遷移完了後・shock の前）。</summary>
        private const double BeforeShockSeconds = 0.45d;

        /// <summary>shock がスタックにあり、遷移も終わっている時刻（値提供型の更新後）。</summary>
        private const double DuringShockSeconds = 0.95d;

        /// <summary>shock が外れて smile に戻った後の時刻。</summary>
        private const double AfterShockSeconds = 1.3d;

        private static readonly int SurpriseIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Surprise");
        private static readonly int SquintIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Squint");
        private static readonly int BlinkIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "Blink");
        private static readonly int JawOpenIndex = Array.IndexOf(RecEquivalenceSpec.MeshBlendShapes, "JawOpen");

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
        /// 前提の固定: REC 再生では、shock がスタックにある間だけ overlay と face が抑制される
        /// （往復検証の一致が、抑制の無い出力どうしの一致にならないこと）。
        /// </summary>
        /// <remarks>正解の REC は、シナリオの入力を実際の入力源へ流しながら録画したテイク（v2。HID-581 / HID-582）。</remarks>
        [UnityTest]
        public IEnumerator CaptureRecPlayback_ShockOnStack_SuppressesOverlayAndFaceLayers()
        {
            _fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(RecEquivalenceScenarios.Get(Scenario));
            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, live, null);
            var trace = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            yield return _fixture.CaptureRecPlayback(
                RecEquivalenceFrameStepMode.Fixed60, trace, RecTimelineEquivalenceFixture.LiveRecordingName);

            float[] before = ReadFrameAt(trace, BeforeShockSeconds);
            Assert.That(before[SquintIndex], Is.GreaterThan(1f), "shock の前は overlay の Squint が出る");
            Assert.That(before[BlinkIndex], Is.EqualTo(40f).Within(Tolerance), "shock の前は face の Blink が出る");

            float[] during = ReadFrameAt(trace, DuringShockSeconds);
            Assert.That(during[SurpriseIndex], Is.EqualTo(60f).Within(Tolerance), "shock の Surprise が出る");
            Assert.That(during[SquintIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は overlay が抑制される");
            Assert.That(during[BlinkIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は face が抑制される");
            Assert.That(during[JawOpenIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は face が抑制される");

            float[] after = ReadFrameAt(trace, AfterShockSeconds);
            Assert.That(after[BlinkIndex], Is.EqualTo(20f).Within(Tolerance), "shock が外れると face が戻る（抑制中に更新した値）");
        }

        /// <summary>
        /// Edit プレビュー（Compositor）でも、録画で shock がスタックにあった区間は overlay と face が抑制され、その外では戻る
        /// （ライブ録画を v2 で Export した Timeline。HID-583）。
        /// </summary>
        [UnityTest]
        public IEnumerator Evaluate_ShockActiveInRecording_SuppressesOverlayAndFaceLayers()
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

            float[] before = EvaluatePreview(BeforeShockSeconds);
            Assert.That(before[SquintIndex], Is.GreaterThan(1f), "shock の前は overlay の Squint が出る");
            Assert.That(before[BlinkIndex], Is.EqualTo(40f).Within(Tolerance), "shock の前は face の Blink が出る");

            float[] during = EvaluatePreview(DuringShockSeconds);
            Assert.That(during[SurpriseIndex], Is.GreaterThan(1f), "shock の Surprise が出る");
            Assert.That(during[SquintIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は overlay が抑制される");
            Assert.That(during[BlinkIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は face が抑制される");
            Assert.That(during[JawOpenIndex], Is.EqualTo(0f).Within(Tolerance), "shock の間は face が抑制される");

            float[] after = EvaluatePreview(AfterShockSeconds);
            Assert.That(after[BlinkIndex], Is.EqualTo(20f).Within(Tolerance), "shock が外れると face が戻る");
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
