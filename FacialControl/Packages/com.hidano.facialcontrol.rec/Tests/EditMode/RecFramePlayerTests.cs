using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    /// <summary>
    /// <see cref="RecFramePlayer"/>（<c>.fcrec</c> v2 を再生の経過時間に合わせて 1 フレームずつ渡す。HID-582）を確かめる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class RecFramePlayerTests : SizedTestFixture
    {
        private static float DeltaTimeOf(int frame)
        {
            return 1f / 60f + (frame % 4) * 0.003f;
        }

        private static RecFrameRecording BuildRecording(int frameCount, Func<int, float> deltaTime, double startOffsetSeconds = 0d)
        {
            var frames = new List<SourceOutputFrame>();
            for (int i = 0; i < frameCount; i++)
            {
                SourceOutputFrame frame = RecFrameTestData.CreateFrame();
                RecFrameTestData.Fill(frame, i, deltaTime(i), 500 + i);
                frames.Add(frame);
            }

            byte[] bytes = RecFrameTestData.BuildFile(frames, startOffsetSeconds: startOffsetSeconds);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            return recording;
        }

        [Test]
        public void AdvanceFrame_SameDeltaTimesAsRecording_ShowsEachRecordedFrameInOrder()
        {
            RecFrameRecording recording = BuildRecording(30, DeltaTimeOf);
            var player = new RecFramePlayer(recording);

            for (int i = 0; i < 30; i++)
            {
                SourceOutputFrame frame = player.AdvanceFrame(DeltaTimeOf(i));
                Assert.That(frame, Is.Not.Null);
                Assert.That(frame.FrameIndex, Is.EqualTo(i), $"再生の {i} フレーム目は記録の {i} フレーム目");
            }

            Assert.That(player.IsCompleted, Is.True, "最後のフレームを表示した時点で完了する");
        }

        // dt が 0 のフレーム（timeScale = 0 の区間など）を含む dt の列。フレーム 1〜3 は同じ時刻に始まる。
        private static float DeltaTimeWithZeroFrames(int frame)
        {
            return frame == 2 || frame == 3 || frame == 6 ? 0f : 0.1f;
        }

        [Test]
        public void AdvanceFrame_ZeroDeltaTimeFramesWithSameDeltaTimes_ShowsEachRecordedFrameInOrder()
        {
            // 記録時と同じ dt の列で再生すれば、dt が 0 のフレームも 1 フレームずつ記録の同じフレームに当たる（HID-586）。
            RecFrameRecording recording = BuildRecording(9, DeltaTimeWithZeroFrames);
            var player = new RecFramePlayer(recording);

            for (int i = 0; i < 9; i++)
            {
                Assert.That(player.AdvanceFrame(DeltaTimeWithZeroFrames(i)).FrameIndex, Is.EqualTo(i), $"再生の {i} フレーム目は記録の {i} フレーム目");
            }

            Assert.That(player.IsCompleted, Is.True);
        }

        [Test]
        public void AdvanceFrame_ZeroDeltaTimeAtTheStart_ShowsFrameZeroThenFrameOne()
        {
            RecFrameRecording recording = BuildRecording(3, i => i == 1 ? 0f : 0.1f);
            var player = new RecFramePlayer(recording);

            Assert.That(player.AdvanceFrame(0f).FrameIndex, Is.EqualTo(0), "最初の呼び出しはフレーム 0（同じ時刻のフレーム 1 へ飛ばない）");
            Assert.That(player.AdvanceFrame(0f).FrameIndex, Is.EqualTo(1));
            Assert.That(player.AdvanceFrame(0f).FrameIndex, Is.EqualTo(1), "次のフレームは dt が正なので、再生の時刻が進むまで保つ");
            Assert.That(player.AdvanceFrame(0.1f).FrameIndex, Is.EqualTo(2));
        }

        [Test]
        public void AdvanceFrame_PlaybackTimePassesZeroDeltaTimeFrames_ShowsTheLastFrameAtThatTime()
        {
            // 再生の時刻が同じ時刻に始まるフレームの群を越えたら、群の最後（Timeline と同じ S_k ≤ t の最大の k）を出す。
            RecFrameRecording recording = BuildRecording(9, DeltaTimeWithZeroFrames);
            var player = new RecFramePlayer(recording);

            Assert.That(player.AdvanceFrame(0.1f).FrameIndex, Is.EqualTo(0));
            Assert.That(player.AdvanceFrame(0.15f).FrameIndex, Is.EqualTo(3), "0.15 秒はフレーム 1〜3 の始まり（0.1 秒）と 4 の始まりの間");
        }

        [Test]
        public void AdvanceFrame_FirstCall_ShowsFrameZeroEvenWithTinyDeltaTime()
        {
            RecFrameRecording recording = BuildRecording(5, _ => 0.1f);
            var player = new RecFramePlayer(recording);

            Assert.That(player.AdvanceFrame(0.0001f).FrameIndex, Is.EqualTo(0));
            Assert.That(player.AdvanceFrame(0.0001f).FrameIndex, Is.EqualTo(0), "既定は記録のフレームの値で保つ");
            Assert.That(player.AdvanceFrame(0.1f).FrameIndex, Is.EqualTo(1), "フレーム 0 の時刻を過ぎたら次へ進む");
        }

        [Test]
        public void AdvanceFrame_LargeDeltaTime_SkipsToTheFrameCoveringThePlaybackTime()
        {
            RecFrameRecording recording = BuildRecording(10, _ => 0.1f);
            var player = new RecFramePlayer(recording);

            Assert.That(player.AdvanceFrame(0.35f).FrameIndex, Is.EqualTo(0), "最初の呼び出しは再生の開始位置（dt を足さない）");
            Assert.That(player.AdvanceFrame(0.35f).FrameIndex, Is.EqualTo(3), "0.35 秒はフレーム 3 の始まり（0.3 秒）から 4 の始まりの間");
        }

        [Test]
        public void AdvanceFrame_PastTheEnd_FiresCompletedOnceAndKeepsTheLastFrame()
        {
            RecFrameRecording recording = BuildRecording(3, _ => 0.1f);
            var player = new RecFramePlayer(recording);
            int completed = 0;
            player.Completed += () => completed++;

            player.AdvanceFrame(0.1f);
            player.AdvanceFrame(0.1f);
            Assert.That(completed, Is.EqualTo(0));
            SourceOutputFrame last = player.AdvanceFrame(0.1f);
            SourceOutputFrame held = player.AdvanceFrame(1f);

            Assert.That(completed, Is.EqualTo(1));
            Assert.That(player.IsCompleted, Is.True);
            Assert.That(last.FrameIndex, Is.EqualTo(2));
            Assert.That(held.FrameIndex, Is.EqualTo(2), "完了後も停止まで最後のフレームを返す");
        }

        [Test]
        public void Constructor_StartOffset_StartsFromTheFrameAtTheOffset()
        {
            RecFrameRecording recording = BuildRecording(10, _ => 0.1f);
            var player = new RecFramePlayer(recording, startOffsetSeconds: 0.55d);

            Assert.That(player.AdvanceFrame(0.01f).FrameIndex, Is.EqualTo(5), "0.55 秒はフレーム 5 の始まり（0.5 秒）から 6 の始まりの間");
            Assert.That(player.ElapsedSeconds, Is.EqualTo(0.55d).Within(1e-6), "最初の呼び出しは開始位置そのもの（dt を足さない）");
        }

        [Test]
        public void Constructor_StartOffsetBeyondTheEnd_CompletesOnTheFirstFrameWithTheLastFrame()
        {
            RecFrameRecording recording = BuildRecording(4, _ => 0.1f);
            var player = new RecFramePlayer(recording, startOffsetSeconds: 3600d);
            bool completed = false;
            player.Completed += () => completed = true;

            SourceOutputFrame frame = player.AdvanceFrame(0.016f);

            Assert.That(frame.FrameIndex, Is.EqualTo(3));
            Assert.That(completed, Is.True);
        }

        [Test]
        public void Constructor_InvalidStartOffset_Throws()
        {
            RecFrameRecording recording = BuildRecording(2, _ => 0.1f);

            Assert.Throws<ArgumentOutOfRangeException>(() => new RecFramePlayer(recording, -1d));
            Assert.Throws<ArgumentOutOfRangeException>(() => new RecFramePlayer(recording, double.NaN));
        }

        [Test]
        public void AdvanceFrame_EmptyRecording_ReturnsNullAndCompletes()
        {
            byte[] bytes = RecFrameTestData.BuildFile(Array.Empty<SourceOutputFrame>());
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            var player = new RecFramePlayer(recording);

            Assert.That(player.AdvanceFrame(0.016f), Is.Null);
            Assert.That(player.IsCompleted, Is.True);
        }

        [Test]
        public void AdvanceFrame_Interpolate_BlendsBetweenThePreviousAndTheShownFrame()
        {
            var frames = new List<SourceOutputFrame>();
            for (int i = 0; i < 2; i++)
            {
                SourceOutputFrame frame = RecFrameTestData.CreateFrame(layerCount: 1, slotsPerLayer: 1, blendShapeCount: 1, gazeCount: 0);
                frame.BeginRestoredFrame(i, 0.1f);
                frame.RestoreSlot(0, 0, "u", Hidano.FacialControl.Domain.Models.InputSourceType.ValueProvider, true,
                    new[] { i == 0 ? 0f : 1f }, new[] { true }, false, default);
                frame.SetLayerState(0, 1f, true);
                frames.Add(frame);
            }

            byte[] bytes = RecFrameTestData.BuildFile(frames);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            var player = new RecFramePlayer(recording, interpolate: true);

            Assert.That(player.AdvanceFrame(0.1f).GetSlotValues(0, 0)[0], Is.EqualTo(0f), "最初のフレームは補間しない");
            Assert.That(player.AdvanceFrame(0.025f).GetSlotValues(0, 0)[0], Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(player.AdvanceFrame(0.025f).GetSlotValues(0, 0)[0], Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(player.AdvanceFrame(0.1f).GetSlotValues(0, 0)[0], Is.EqualTo(1f), "最後のフレームの時刻を過ぎたら記録の値そのもの");
        }

        [Test]
        public void OnReplayStopped_RaisesStoppedOnce()
        {
            RecFrameRecording recording = BuildRecording(2, _ => 0.1f);
            var player = new RecFramePlayer(recording);
            int stopped = 0;
            player.Stopped += () => stopped++;

            player.OnReplayStopped();
            player.OnReplayStopped();

            Assert.That(player.IsStopped, Is.True);
            Assert.That(stopped, Is.EqualTo(1));
        }
    }
}
