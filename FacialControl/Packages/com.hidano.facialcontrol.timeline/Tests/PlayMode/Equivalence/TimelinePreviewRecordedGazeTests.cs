#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// 録画由来の Timeline の Edit プレビュー（と同じ計算を使う AnimationClip 書き出し）が、目線の角度とバイアスを
    /// 録画時の設定（<c>FacialCharacterTrack.RecordedDownstream</c>）で計算すること（HID-583）。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class TimelinePreviewRecordedGazeTests : SizedTestFixture
    {
        private const string Scenario = "random-mix-1";

        /// <summary>目の回転の許容誤差（度）。値はカーブを通るので少し緩める。</summary>
        private const float ToleranceDegrees = 0.05f;

        private static readonly int LeftEyeChannel = RecEquivalenceSpec.MeshBlendShapes.Length;
        private static readonly int RightEyeChannel = RecEquivalenceSpec.MeshBlendShapes.Length + 1;

        private readonly List<FacialTimelinePreviewEyeTarget> _gazeBuffer = new List<FacialTimelinePreviewEyeTarget>();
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

        [UnityTest]
        public IEnumerator EvaluateGaze_ProfileGazeChangedAfterExport_FollowsRecordingSnapshot()
        {
            _fixture = RecTimelineEquivalenceFixture.CreateForLiveRecording(RecEquivalenceScenarios.Get(Scenario));
            var live = new EquivalenceFrameTrace(RecTimelineEquivalenceFixture.Channels());
            string recordingPath = null;
            yield return _fixture.CaptureLiveRecording(RecEquivalenceFrameStepMode.Fixed60, live, p => recordingPath = p);
            _fixture.ExportRecording(recordingPath);

            // Export の後で目線の角度とバイアス（ほかの下流の設定も）を変える。
            RecLiveEquivalenceTests.MutateProfile(_fixture.ProfileAsset);
            TimelineProfileSource.InvalidateCache(_fixture.ProfileAsset);

            _character = EquivalenceCharacter.Create(_fixture.ProfileAsset, _fixture.Timeline, withRecBinding: false, withTimelineReceiver: false);
            yield return null;

            _compositor = new TimelinePreviewCompositor(
                _character.Controller,
                _fixture.ProfileAsset,
                TimelineProfileSource.Resolve(_fixture.ProfileAsset),
                null,
                _fixture.Timeline);
            Assert.That(_compositor.CanRender, Is.True, "前提: Export 直後の Timeline は Bake を解決できる");
            GazeEyeBoneResolver resolver = GazeEyeBoneResolver.FromAnimator(_character.Controller.GetComponent<Animator>());

            float maxDiff = 0f;
            int maxDiffFrame = -1;
            float maxLiveAngleFromFirst = 0f;
            Quaternion first = Read(live, 0, LeftEyeChannel);
            for (int frame = 0; frame < live.FrameCount; frame++)
            {
                double time = live.GetTime(frame);
                _compositor.Evaluate(time);
                _compositor.EvaluateGaze(time, _fixture.ProfileAsset.GazeChannels, resolver, _gazeBuffer);

                Quaternion expectedLeft = Read(live, frame, LeftEyeChannel);
                Quaternion expectedRight = Read(live, frame, RightEyeChannel);
                maxLiveAngleFromFirst = Mathf.Max(maxLiveAngleFromFirst, Quaternion.Angle(first, expectedLeft));
                float diff = Mathf.Max(
                    Quaternion.Angle(expectedLeft, _character.LeftEye.localRotation),
                    Quaternion.Angle(expectedRight, _character.RightEye.localRotation));
                if (diff > maxDiff)
                {
                    maxDiff = diff;
                    maxDiffFrame = frame;
                }
            }

            Assert.That(maxLiveAngleFromFirst, Is.GreaterThan(1f), "前提: 録画中に目線が動いている");
            Assert.That(maxDiff, Is.LessThanOrEqualTo(ToleranceDegrees),
                $"Edit プレビューの目の回転が録画中のライブと違う（frame {maxDiffFrame}、{maxDiff} 度）");
        }

        private static Quaternion Read(EquivalenceFrameTrace trace, int frame, int channel)
        {
            trace.GetRotation(frame, channel, out float x, out float y, out float z, out float w);
            return new Quaternion(x, y, z, w);
        }
    }
}
#endif
