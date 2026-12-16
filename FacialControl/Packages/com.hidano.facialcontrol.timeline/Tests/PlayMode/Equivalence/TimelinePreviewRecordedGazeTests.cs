#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;
using GazeChannel = Hidano.FacialControl.Adapters.ScriptableObject.GazeChannel;
using RecSourceRemap = Hidano.FacialControl.Timeline.Domain.Models.RecSourceRemap;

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

        /// <summary>
        /// 対応表で目線を別の channel（look）へ付け替え、Profile で目ボーンを動かすのが付け替え先の channel だけ（角度も変えた）のとき、
        /// Play（<c>TimelineRecordedFrameBuilder</c> → <c>GazeBonePoseProvider</c>）と Edit プレビューが同じ目の回転になり、
        /// 録画中のライブ出力とも一致する（目線の channel id と録画時の目線の設定も付け替え先にする）。
        /// </summary>
        [UnityTest]
        public IEnumerator GazeRemappedToAnotherChannel_PlayAndEditPreviewMatchLive()
        {
            const string targetChannel = "look";
            Assert.That(GazeSourceIdConvention.TryParse(RecEquivalenceSpec.GazeSourceId, out string slug, out _, out _), Is.True);
            var remap = new RecSourceRemap(
                new[] { new KeyValuePair<string, string>(RecEquivalenceSpec.GazeSourceId, slug + ":" + targetChannel) },
                null);

            var run = new RecTimelineEquivalenceRun();
            yield return run.Execute(
                RecEquivalenceScenarios.Get(Scenario),
                RecEquivalenceFrameStepMode.Fixed60,
                fixture => _fixture = fixture,
                fixture =>
                {
                    // Export の後で角度とバイアスを変え、目ボーンを動かす目線を付け替え先の channel（look）だけにする。
                    // 既定の channel（gaze）は Profile の先頭に必ず残るので、目ボーンを外して（どのボーンにも解決しない名前にして）残す。
                    RecLiveEquivalenceTests.MutateProfile(fixture.ProfileAsset);
                    var channels = (List<GazeChannel>)fixture.ProfileAsset.GazeChannels;
                    GazeChannel look = channels[0].Clone();
                    look.id = targetChannel;
                    channels[0].leftEyeBonePath = "NoSuchLeftEyeJoint";
                    channels[0].rightEyeBonePath = "NoSuchRightEyeJoint";
                    channels.Add(look);
                    TimelineProfileSource.InvalidateCache(fixture.ProfileAsset);
                },
                remap);

            Assert.That(HasGazeTrackForChannel(_fixture.Timeline, targetChannel), Is.True, "前提: 目線のトラックを付け替え先の channel にした");
            EquivalenceFrameTrace live = run.Live;
            float maxLiveAngleFromFirst = 0f;
            Quaternion first = Read(live, 0, LeftEyeChannel);
            for (int frame = 0; frame < live.FrameCount; frame++)
            {
                maxLiveAngleFromFirst = Mathf.Max(maxLiveAngleFromFirst, Quaternion.Angle(first, Read(live, frame, LeftEyeChannel)));
            }

            Assert.That(maxLiveAngleFromFirst, Is.GreaterThan(1f), "前提: 録画中に目線が動いている");

            // Play: 録画中のライブ出力と一致する（目の回転を含む）。
            Assert.That(run.Report.Result.IsMatch, Is.True, "Play: " + run.Report.ToSummary());

            // Edit プレビュー: 録画中のライブ出力と同じ目の回転になる。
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
            for (int frame = 0; frame < live.FrameCount; frame++)
            {
                double time = live.GetTime(frame);
                _compositor.Evaluate(time);
                _compositor.EvaluateGaze(time, _fixture.ProfileAsset.GazeChannels, resolver, _gazeBuffer);
                float diff = Mathf.Max(
                    Quaternion.Angle(Read(live, frame, LeftEyeChannel), _character.LeftEye.localRotation),
                    Quaternion.Angle(Read(live, frame, RightEyeChannel), _character.RightEye.localRotation));
                if (diff > maxDiff)
                {
                    maxDiff = diff;
                    maxDiffFrame = frame;
                }
            }

            Assert.That(maxDiff, Is.LessThanOrEqualTo(ToleranceDegrees),
                $"Edit プレビューの目の回転が録画中のライブと違う（frame {maxDiffFrame}、{maxDiff} 度）");
        }

        private static bool HasGazeTrackForChannel(TimelineAsset timeline, string channelId)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialValueTrack value && value.ChannelKind == FacialValueChannelKind.Gaze
                    && GazeSourceIdConvention.TryParse(value.ChannelSubId, out _, out string channel, out _)
                    && channel == channelId)
                {
                    return true;
                }
            }

            return false;
        }

        private static Quaternion Read(EquivalenceFrameTrace trace, int frame, int channel)
        {
            trace.GetRotation(frame, channel, out float x, out float y, out float z, out float w);
            return new Quaternion(x, y, z, w);
        }
    }
}
#endif
