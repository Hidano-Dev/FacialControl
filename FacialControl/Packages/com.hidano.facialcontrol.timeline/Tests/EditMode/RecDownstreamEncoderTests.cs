using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Adapters.Session;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    /// <summary>
    /// REC v2 から Export した Timeline が、録画の開始時の下流の設定と付随情報を持ち、
    /// Play のフレームの組み立て（<see cref="TimelineRecordedFrameBuilder"/>）で録画のフレームに戻ること（HID-583）。
    /// </summary>
    [SmallTest]
    public sealed class RecDownstreamEncoderTests : SizedTestFixture
    {
        private const float Dt = 1f / 64f;
        private const double ChangeSeconds = 0.5d;
        private const float RawWeight = 0.7f;
        private const float SuppressedWeight = 0.3f;

        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }

            _created.Clear();
        }

        [Test]
        public void CreateTimelineAsset_V2Recording_StoresRecordingSnapshotOnCharacterTrack()
        {
            FacialCharacterTrack character = ExportCharacterTrack(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            FacialRecordedDownstream data = character.RecordedDownstream;
            Assert.That(data.HasData, Is.True);
            DownstreamConfigSnapshot snapshot = data.GetSnapshot();
            Assert.That(snapshot.BlendShapeNames, Is.EqualTo(RecFixtureWriter.DefaultBlendShapeNames));
            Assert.That(snapshot.Layers.Count, Is.EqualTo(RecFixtureWriter.Layers.Length));
            Assert.That(snapshot.Layers[2].Name, Is.EqualTo("face"));
            Assert.That(snapshot.Layers[2].Priority, Is.EqualTo(2));
            Assert.That(snapshot.Expressions[0].Id, Is.EqualTo(RecFixtureWriter.TriggerExpressionId));
            Assert.That(snapshot.GazeChannels[0].ChannelId, Is.EqualTo(RecFixtureWriter.GazeChannelId));
            Assert.That(snapshot.GazeChannels[0].InnerYawAngle, Is.EqualTo(18f));
        }

        [Test]
        public void CreateTimelineAsset_V2Recording_MapsSlotsAndGazeToExportedTracks()
        {
            FacialCharacterTrack character = ExportCharacterTrack(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            FacialRecordedDownstream data = character.RecordedDownstream;
            int s = data.SlotsPerLayer;
            FacialRecordedDownstream.SlotEntry analog = data.Slots[RecFixtureWriter.EmotionLayerIndex * s];
            Assert.That(analog.recordedId, Is.EqualTo(RecFixtureWriter.AnalogSlotId));
            Assert.That(analog.type, Is.EqualTo(InputSourceType.ValueProvider));
            Assert.That(analog.trackChannelSubId, Is.EqualTo(RecFixtureWriter.AnalogSlotId));
            Assert.That(data.Slots[RecFixtureWriter.FaceLayerIndex * s].recordedId, Is.EqualTo(RecFixtureWriter.ValueProviderSourceId));

            Assert.That(data.GazeEntries.Count, Is.EqualTo(2), "左右の目");
            Assert.That(data.GazeEntries[0].trackChannelSubId, Is.EqualTo(RecFixtureWriter.GazeSourceId), "左右が同じなら共通のトラック");
            Assert.That(data.GazeEntries[1].trackChannelSubId, Is.EqualTo(RecFixtureWriter.GazeSourceId));
        }

        [Test]
        public void CreateTimelineAsset_SideInfoChangesOnce_StoresOnlyChangedRecords()
        {
            FacialCharacterTrack character = ExportCharacterTrack(CreateRecordingWithSideInfo());

            Assert.That(character.RecordedDownstream.RecordCount, Is.EqualTo(3), "最初のフレーム・analog のスロットが現れたフレーム（0.1 秒）・付随情報が変わったフレームだけ");
            Assert.That(character.RecordedDownstream.FindRecord(ChangeSeconds - Dt), Is.EqualTo(1), "変わる前のフレームは直前のレコードを保持");
            Assert.That(character.RecordedDownstream.FindRecord(ChangeSeconds), Is.EqualTo(2));
        }

        [Test]
        public void FrameBuilder_Build_RestoresTrackValuesAndRecordedSideInfo()
        {
            FacialCharacterTrack character = ExportCharacterTrack(CreateRecordingWithSideInfo());
            var builder = new TimelineRecordedFrameBuilder(character);

            SourceOutputFrame before = builder.Build(0.3d, Dt);
            Assert.That(before.SlotHasExpressionWeights(RecFixtureWriter.EmotionLayerIndex, 0), Is.False);
            Assert.That(before.System1ActivatedCount, Is.EqualTo(0));
            Assert.That(before.GetLayerParticipates(1), Is.True);

            SourceOutputFrame after = builder.Build(0.75d, Dt);
            int layer = RecFixtureWriter.EmotionLayerIndex;
            Assert.That(after.IsSlotValid(layer, 0), Is.True);
            Assert.That(after.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex], Is.EqualTo(0.5f), "値はトラックのカーブから");
            Assert.That(after.TryGetSlotExpressionWeight(layer, 0, 0, out float raw), Is.True);
            Assert.That(raw, Is.EqualTo(RawWeight));
            Assert.That(after.TryGetSlotSuppressedExpressionWeight(layer, 0, 0, out float suppressed), Is.True);
            Assert.That(suppressed, Is.EqualTo(SuppressedWeight));
            Assert.That(after.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(1));
            Assert.That(after.System1ActivatedCount, Is.EqualTo(1));
            Assert.That(after.GetLayerParticipates(1), Is.False, "レイヤーの合成への参加は録画のまま");
            Assert.That(after.GetLayerWeight(0), Is.EqualTo(1f));
            Assert.That(after.IsGazeValid(0), Is.True);
            Assert.That(after.GetGazeX(0), Is.EqualTo(0.5f));
            Assert.That(after.GetGazeY(1), Is.EqualTo(0.25f));
        }

        [Test]
        public void CreateTimelineAsset_SourceExcludedByRemap_DropsItsSideInfoFromRecordedDownstream()
        {
            // 対応表で除外した入力源（空文字に対応付け）は、値トラックだけでなく、下流の計算に残す付随情報
            // （Expression の適用度・active 集合）からも外す。外さないと、除外した入力源の active 表情の OverrideMask が Timeline で効き続ける。
            var remap = new RecSourceRemap(
                new[] { new KeyValuePair<string, string>(RecFixtureWriter.AnalogSlotId, string.Empty) },
                null);
            FacialCharacterTrack character = ExportCharacterTrack(CreateRecordingWithSideInfo(), remap);

            FacialRecordedDownstream data = character.RecordedDownstream;
            for (int i = 0; i < data.Slots.Count; i++)
            {
                Assert.That(data.Slots[i].recordedId, Is.Not.EqualTo(RecFixtureWriter.AnalogSlotId), "除外した入力源のスロットを残さない");
            }

            SourceOutputFrame after = new TimelineRecordedFrameBuilder(character).Build(0.75d, Dt);
            int layer = RecFixtureWriter.EmotionLayerIndex;
            for (int s = 0; s < after.SlotsPerLayer; s++)
            {
                if (!after.IsSlotPresent(layer, s))
                {
                    continue;
                }

                Assert.That(after.GetSlotId(layer, s), Is.Not.EqualTo(RecFixtureWriter.AnalogSlotId), "除外した入力源を present にしない");
                Assert.That(after.GetSlotActiveExpressionCount(layer, s), Is.EqualTo(0), "除外した入力源の active 集合を適用しない");
                Assert.That(after.SlotHasExpressionWeights(layer, s), Is.False, "除外した入力源の適用度を適用しない");
            }
        }

        [Test]
        public void CreateTimelineAsset_GazeRemappedToAnotherChannel_ReplaysTargetChannelWithRecordedSettings()
        {
            // 対応表で目線を別の channel（look）へ付け替えたら、Play のフレームの目線の channel id と、録画時の目線の設定（角度）も
            // 付け替え先の channel にする（Play は channel id で目ボーンの binding と照合し、Edit プレビューは付け替え先の channel で設定を引く）。
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(CreateRecordingWithSideInfo());
            string recordedSharedId = GazeSharedSourceId(ExportCharacterTrack(recorded));
            Assert.That(GazeSourceIdConvention.TryParse(recordedSharedId, out string slug, out string recordedChannel, out _), Is.True);
            Assert.That(recordedChannel, Is.EqualTo(RecFixtureWriter.GazeChannelId), "前提: 録画の目線の channel");

            var remap = new RecSourceRemap(
                new[] { new KeyValuePair<string, string>(recordedSharedId, slug + ":look") },
                null);
            FacialCharacterTrack character = ExportCharacterTrack(recorded, remap);

            FacialRecordedDownstream data = character.RecordedDownstream;
            Assert.That(data.GazeEntries.Count, Is.GreaterThan(0));
            for (int i = 0; i < data.GazeEntries.Count; i++)
            {
                Assert.That(data.GazeEntries[i].channelId, Is.EqualTo("look"), $"gaze entry {i}");
            }

            DownstreamConfigSnapshot snapshot = data.GetSnapshot();
            Assert.That(snapshot.GazeChannels.Count, Is.EqualTo(1));
            GazeChannelConfigSnapshot channel = snapshot.GazeChannels[0];
            Assert.That(channel.ChannelId, Is.EqualTo("look"));
            Assert.That(channel.LookUpAngle, Is.EqualTo(15f), "角度は録画時の設定のまま");
            Assert.That(channel.LookDownAngle, Is.EqualTo(9f));
            Assert.That(channel.OuterYawAngle, Is.EqualTo(15f));
            Assert.That(channel.InnerYawAngle, Is.EqualTo(18f));

            SourceOutputFrame after = new TimelineRecordedFrameBuilder(character).Build(0.75d, Dt);
            Assert.That(after.GazeCount, Is.GreaterThan(0));
            Assert.That(after.GetGazeChannelId(0), Is.EqualTo("look"));
            Assert.That(after.IsGazeValid(0), Is.True);
            Assert.That(after.GetGazeX(0), Is.EqualTo(0.5f), "値は付け替え先のトラックから");
        }

        /// <summary>Export した Timeline の目線のトラックの、channel の共通 id（slug:channel）。</summary>
        private static string GazeSharedSourceId(FacialCharacterTrack character)
        {
            foreach (TrackAsset track in character.timelineAsset.GetOutputTracks())
            {
                if (track is FacialValueTrack value && value.ChannelKind == FacialValueChannelKind.Gaze
                    && GazeSourceIdConvention.TryParse(value.ChannelSubId, out string slug, out string channelId, out _))
                {
                    return GazeSourceIdConvention.Compose(slug, channelId, GazeSide.Shared);
                }
            }

            Assert.Fail("前提: 目線のトラックがある");
            return null;
        }

        /// <summary>
        /// 開始オフセット付きの録画は、値・付随情報のキーも出力の長さも、REC 再生と同じくオフセットだけ後ろにずれる
        /// （フレーム n は オフセット + フレーム 1..n の dt の和。オフセットより前はフレーム 0 を出す）。
        /// </summary>
        [Test]
        public void CreateTimelineAsset_StartOffset_ShiftsKeysSideInfoAndLengthLikeRecPlayback()
        {
            const double offset = 10d;
            RecFixtureWriter.Recording recording = CreateRecordingWithSideInfo();
            recording.StartOffsetSeconds = offset;
            recording.IncludeLayerWeights = true;
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            FacialCharacterTrack character = ExportCharacterTrack(recorded);

            Assert.That(character.timelineAsset.duration, Is.EqualTo(new RecFramePlayer(recorded).LengthSeconds).Within(1e-4d),
                "出力の長さは REC 再生の長さ（オフセットを含む）と同じ");

            var builder = new TimelineRecordedFrameBuilder(character);
            int layer = RecFixtureWriter.EmotionLayerIndex;

            // 記録のフレーム n の時刻（オフセット + フレーム 1..n の dt の和）で、レイヤー weight が記録と一致する。
            int weightLayer = System.Array.IndexOf(RecFixtureWriter.Layers, RecFixtureWriter.LayerWeightLayer);
            RecFrameCursor cursor = recorded.CreateCursor();
            double time = offset;
            float firstWeight = float.NaN;
            for (int n = 0; cursor.MoveNext(); n++)
            {
                if (n > 0)
                {
                    time += cursor.Frame.DeltaTime;
                }
                else
                {
                    firstWeight = cursor.Frame.GetLayerWeight(weightLayer);
                }

                float expected = cursor.Frame.GetLayerWeight(weightLayer);
                Assert.That(builder.Build(time, Dt).GetLayerWeight(weightLayer), Is.EqualTo(expected).Within(1e-5f), $"frame {n} t={time}");
            }

            Assert.That(builder.Build(offset * 0.5d, Dt).GetLayerWeight(weightLayer), Is.EqualTo(firstWeight).Within(1e-5f),
                "オフセットより前は REC 再生と同じくフレーム 0 の weight");
            Assert.That(builder.Build(offset * 0.5d, Dt).IsSlotValid(layer, 0), Is.False, "オフセットより前はフレーム 0（analog はまだ無効）");
            Assert.That(builder.Build(offset + 0.05d, Dt).IsSlotValid(layer, 0), Is.False, "analog が現れる前");
            Assert.That(builder.Build(offset + 0.3d, Dt).SlotHasExpressionWeights(layer, 0), Is.False, "付随情報が変わる前");

            SourceOutputFrame after = builder.Build(offset + 0.75d, Dt);
            Assert.That(after.IsSlotValid(layer, 0), Is.True);
            Assert.That(after.TryGetSlotExpressionWeight(layer, 0, 0, out float raw), Is.True, "付随情報もオフセットだけ後ろ");
            Assert.That(raw, Is.EqualTo(RawWeight));
        }

        /// <summary>
        /// 録画中に目線の入力源が外れて目のエントリが消えたら、REC 再生ではその目は入力なし（rest）に戻る。
        /// 書き出した Timeline も、そのフレームから中立の値を出す（最後の値のまま残さない）。
        /// </summary>
        [Test]
        public void CreateTimelineAsset_GazeEntryRemovedMidRecording_TimelineGazeMatchesRecordedFrames()
        {
            const double removeAt = 1.0d;
            var recording = new RecFixtureWriter.Recording
            {
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    if (time >= removeAt && frame.GazeCount == 2)
                    {
                        // 左目の入力源を外した（記録先の目線のレイアウトが右目だけになる）。
                        frame.SetGazeLayout(new[] { RecFixtureWriter.GazeChannelId }, new[] { false });
                    }

                    for (int g = 0; g < frame.GazeCount; g++)
                    {
                        frame.CaptureGaze(g, true, 0.5f, 0.25f);
                    }
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            var builder = new TimelineRecordedFrameBuilder(ExportCharacterTrack(recorded));

            RecFrameCursor cursor = recorded.CreateCursor();
            double time = 0d;
            int compared = 0;
            bool sawRemoval = false;
            for (int n = 0; cursor.MoveNext(); n++)
            {
                SourceOutputFrame expected = cursor.Frame;
                if (n > 0)
                {
                    time += expected.DeltaTime;
                }

                (float X, float Y) expectedLeft = EffectiveGaze(expected, true);
                (float X, float Y) expectedRight = EffectiveGaze(expected, false);
                sawRemoval |= expected.GazeCount == 1;

                SourceOutputFrame built = builder.Build(time, expected.DeltaTime);
                Assert.That(EffectiveGaze(built, true), Is.EqualTo(expectedLeft), $"frame {n} t={time} 左目");
                Assert.That(EffectiveGaze(built, false), Is.EqualTo(expectedRight), $"frame {n} t={time} 右目");
                compared++;
            }

            Assert.That(sawRemoval, Is.True, "前提: 録画の途中で左目のエントリが消えている");
            Assert.That(compared, Is.GreaterThan(0));
        }

        /// <summary>
        /// 片目（左）だけを記録した目線は、左目用のトラックとして書き出す。Edit プレビュー・AnimationClip 出力の割り当て
        /// （<c>.left</c> / <c>.right</c> はその目、suffix なしは両目）で各目に入る値が、同じ時刻の REC 再生と一致する
        /// （右目は REC 再生でも入力なし）。
        /// </summary>
        [Test]
        public void Export_OneEyeGazeOnly_PreviewEyeSourcesMatchRecPlaybackAtSameTimes()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    if (frame.GazeCount != 1)
                    {
                        frame.SetGazeLayout(new[] { RecFixtureWriter.GazeChannelId }, new[] { true });
                    }

                    frame.CaptureGaze(0, true, 0.2f + (float)time * 0.1f, -0.3f);
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineAsset timeline = ExportCharacterTrack(recorded).timelineAsset;

            Assert.That(FindGazeTrack(timeline, RecFixtureWriter.GazeSourceId), Is.Null, "片目だけの目線を両目共通のトラックにしない");
            Assert.That(FindGazeTrack(timeline, RecFixtureWriter.GazeSourceId + ".left"), Is.Not.Null);

            foreach (double t in new[] { 0d, 0.3d, 0.5d + 1e-4d, 1.0d, 1.5d, 1.98d })
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t).AdvanceFrame(0f);
                foreach (bool left in new[] { true, false })
                {
                    (float X, float Y) rec = EffectiveGaze(expected, left);
                    (float X, float Y) preview = EvaluatePreviewEye(timeline, left, t);
                    Assert.That(preview.X, Is.EqualTo(rec.X).Within(1e-4f), $"t={t} {(left ? "左" : "右")}目 x");
                    Assert.That(preview.Y, Is.EqualTo(rec.Y).Within(1e-4f), $"t={t} {(left ? "左" : "右")}目 y");
                }
            }
        }

        /// <summary>
        /// 補間モードで、入力源がいったん不在になり同じ id で再登録されても、不在になる前の区間の値は REC 再生と同じく
        /// 不在の後の値へ補間されない（REC 再生は片方にスロットが無ければ補間しない）。
        /// </summary>
        [Test]
        public void Export_InterpolateSourceAbsentThenReRegistered_MatchesRecPlaybackAtSameTimes()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    bool present = time < 0.5d || time >= 1.0d;
                    if (!present)
                    {
                        return;
                    }

                    int bs = frame.BlendShapeCount;
                    var values = new float[bs];
                    var mask = new bool[bs];
                    values[RecFixtureWriter.SquintIndex] = time < 0.5d ? 0.2f : 0.8f;
                    mask[RecFixtureWriter.SquintIndex] = true;
                    frame.RestoreSlot(
                        RecFixtureWriter.EmotionLayerIndex, 0, RecFixtureWriter.AnalogSlotId, InputSourceType.ValueProvider, true, values, mask, false, default);
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(
                recorded, profile, null, new RecTimelineExportOptions { InterpolateBetweenFrames = true });
            _created.Add(timeline);
            var builder = new TimelineRecordedFrameBuilder(FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0]);

            int layer = RecFixtureWriter.EmotionLayerIndex;
            int compared = 0;
            for (double t = 0d; t < 1.99d; t += 0.0037d)
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate: true).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                bool expectedValid = expected.IsSlotPresent(layer, 0) && expected.IsSlotValid(layer, 0);
                Assert.That(actual.IsSlotValid(layer, 0), Is.EqualTo(expectedValid), $"t={t:F4} の有効");
                if (expectedValid)
                {
                    Assert.That(actual.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex],
                        Is.EqualTo(expected.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex]).Within(1e-4f), $"t={t:F4} の値");
                    compared++;
                }
            }

            Assert.That(compared, Is.GreaterThan(100));
        }

        /// <summary>Edit プレビュー・AnimationClip 出力の割り当てで、その目に入る目線の値（駆動するトラックが無ければ入力なし = 0）。</summary>
        private static (float X, float Y) EvaluatePreviewEye(TimelineAsset timeline, bool isLeftEye, double time)
        {
            FacialValueTrack track = FindGazeTrack(timeline, RecFixtureWriter.GazeSourceId + (isLeftEye ? ".left" : ".right"))
                ?? FindGazeTrack(timeline, RecFixtureWriter.GazeSourceId);
            if (track == null)
            {
                return (0f, 0f);
            }

            foreach (TimelineClip clip in track.GetClips())
            {
                if (time >= clip.start && time <= clip.end && clip.asset is FacialValueClip value)
                {
                    float local = (float)(time - clip.start);
                    return (value.Axes[0].Evaluate(local), value.Axes[1].Evaluate(local));
                }
            }

            return (0f, 0f);
        }

        private static FacialValueTrack FindGazeTrack(TimelineAsset timeline, string channelSubId)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialValueTrack value && value.ChannelSubId == channelSubId)
                {
                    return value;
                }
            }

            return null;
        }

        /// <summary>目線の入力として効く xy（エントリが無い・無効なら入力なし = 0）。</summary>
        private static (float X, float Y) EffectiveGaze(SourceOutputFrame frame, bool isLeftEye)
        {
            for (int g = 0; g < frame.GazeCount; g++)
            {
                if (frame.IsGazeLeftEye(g) == isLeftEye
                    && string.Equals(frame.GetGazeChannelId(g), RecFixtureWriter.GazeChannelId, System.StringComparison.Ordinal))
                {
                    return frame.IsGazePresent(g) && frame.IsGazeValid(g) ? (frame.GetGazeX(g), frame.GetGazeY(g)) : (0f, 0f);
                }
            }

            return (0f, 0f);
        }

        [Test]
        public void FrameBuilder_ValueTrackMuted_SlotIsInvalid()
        {
            FacialCharacterTrack character = ExportCharacterTrack(new RecFixtureWriter.Recording());
            foreach (TrackAsset child in character.GetChildTracks())
            {
                if (child is FacialValueTrack value && value.ChannelSubId == RecFixtureWriter.AnalogSlotId)
                {
                    value.muted = true;
                }
            }

            SourceOutputFrame frame = new TimelineRecordedFrameBuilder(character).Build(0.5d, Dt);

            Assert.That(frame.IsSlotValid(RecFixtureWriter.EmotionLayerIndex, 0), Is.False, "ミュートしたトラックの入力源は値を出さない");
        }

        /// <summary>
        /// 値トラックをミュートした入力源は、付随情報（適用度・active 集合）も再生しない（OverrideMask の抑止・目線バイアスに残さない）。
        /// ミュートしていない入力源の付随情報はそのまま。
        /// </summary>
        [Test]
        public void FrameBuilder_ValueTrackMuted_DropsItsSideInfo()
        {
            FacialCharacterTrack character = ExportCharacterTrack(CreateRecordingWithSideInfo());
            int layer = RecFixtureWriter.EmotionLayerIndex;
            SourceOutputFrame unmuted = new TimelineRecordedFrameBuilder(character).Build(0.75d, Dt);
            Assert.That(unmuted.SlotHasExpressionWeights(layer, 0), Is.True, "前提: ミュートしなければ付随情報がある");
            Assert.That(unmuted.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(1));

            foreach (TrackAsset child in character.GetChildTracks())
            {
                if (child is FacialValueTrack value && value.ChannelSubId == RecFixtureWriter.AnalogSlotId)
                {
                    value.muted = true;
                }
            }

            SourceOutputFrame muted = new TimelineRecordedFrameBuilder(character).Build(0.75d, Dt);

            Assert.That(muted.SlotHasExpressionWeights(layer, 0), Is.False, "ミュートした入力源の適用度を再生しない");
            Assert.That(muted.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(0), "ミュートした入力源の active 集合を再生しない");
            Assert.That(muted.System1ActivatedCount, Is.EqualTo(1), "入力源に属さない付随情報はそのまま");
        }

        /// <summary>
        /// 値クリップを短くした・削除した区間では、トラックが残っていても、その入力源の付随情報（適用度・active 集合）を当てない
        /// （値の無い区間に OverrideMask の抑止や目線バイアスを残さない）。クリップのある区間はそのまま。
        /// </summary>
        [Test]
        public void FrameBuilder_ValueClipShortenedOrDeleted_DropsSideInfoWhereNoClip()
        {
            FacialCharacterTrack character = ExportCharacterTrack(CreateRecordingWithSideInfo());
            int layer = RecFixtureWriter.EmotionLayerIndex;
            FacialValueTrack analog = null;
            foreach (TrackAsset child in character.GetChildTracks())
            {
                if (child is FacialValueTrack value && value.ChannelSubId == RecFixtureWriter.AnalogSlotId)
                {
                    analog = value;
                }
            }

            Assert.That(analog, Is.Not.Null);
            TimelineClip clip = null;
            foreach (TimelineClip c in analog.GetClips())
            {
                clip = c;
            }

            // クリップを 0.6 秒で終わらせる（付随情報が変わる 0.5 秒より後ろ）。
            clip.duration = 0.6d - clip.start;
            var shortened = new TimelineRecordedFrameBuilder(character);
            SourceOutputFrame inside = shortened.Build(0.55d, Dt);
            Assert.That(inside.SlotHasExpressionWeights(layer, 0), Is.True, "クリップのある区間は付随情報を当てる");
            Assert.That(inside.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(1));

            SourceOutputFrame outside = shortened.Build(0.75d, Dt);
            Assert.That(outside.SlotHasExpressionWeights(layer, 0), Is.False, "短くしたクリップの後ろでは適用度を当てない");
            Assert.That(outside.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(0), "短くしたクリップの後ろでは active 集合を当てない");
            Assert.That(outside.System1ActivatedCount, Is.EqualTo(1), "入力源に属さない付随情報はそのまま");

            analog.DeleteClip(clip);
            SourceOutputFrame deleted = new TimelineRecordedFrameBuilder(character).Build(0.55d, Dt);
            Assert.That(deleted.SlotHasExpressionWeights(layer, 0), Is.False, "クリップを削除したトラックの入力源は適用度を当てない");
            Assert.That(deleted.GetSlotActiveExpressionCount(layer, 0), Is.EqualTo(0));
        }

        /// <summary>
        /// 系1 の位置（録画のスロット 0）の入力源を対応表で除外しても、他のトリガーは Timeline の再生で系1 の位置（スロット 0）に詰まらない
        /// （REC 再生・Timeline の再生はスロット 0 を系1 として OverrideMask の対象から外すため、詰まるとそのトリガーの OverrideMask が効かない）。
        /// </summary>
        [Test]
        public void CreateTimelineAsset_System1SlotExcludedByRemap_TriggerDoesNotMoveIntoSlotZero()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeTrigger = true,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    if (time >= 0.2d && time < 0.8d)
                    {
                        frame.RestoreSlotActiveExpressions(RecFixtureWriter.EmotionLayerIndex, 1, new[] { 0 });
                    }
                },
            };
            var remap = new RecSourceRemap(
                new[] { new KeyValuePair<string, string>(RecFixtureWriter.AnalogSlotId, string.Empty) },
                null);
            FacialCharacterTrack character = ExportCharacterTrack(recording, remap);

            FacialRecordedDownstream data = character.RecordedDownstream;
            int triggerSlot = -1;
            for (int i = 0; i < data.Slots.Count; i++)
            {
                if (data.Slots[i].recordedId == RecFixtureWriter.TriggerSourceId)
                {
                    triggerSlot = i;
                }
            }

            Assert.That(triggerSlot, Is.GreaterThanOrEqualTo(0), "前提: トリガーの付随情報は残る");
            Assert.That(triggerSlot / data.SlotsPerLayer, Is.EqualTo(RecFixtureWriter.EmotionLayerIndex));
            Assert.That(triggerSlot % data.SlotsPerLayer, Is.Not.EqualTo(0), "系1 の位置（スロット 0）に詰めない");

            SourceOutputFrame frame = new TimelineRecordedFrameBuilder(character).Build(0.5d, Dt);
            Assert.That(frame.IsSlotPresent(RecFixtureWriter.EmotionLayerIndex, 0), Is.False, "除外した系1 のスロットは空けたまま");
            Assert.That(frame.GetSlotActiveExpressionCount(RecFixtureWriter.EmotionLayerIndex, triggerSlot % data.SlotsPerLayer), Is.EqualTo(1),
                "トリガーの active 集合は系1 以外のスロットで当たる（OverrideMask の対象）");
        }

        /// <summary>
        /// 可変フレームレートの記録で、Play が時刻 T_k（録画のフレーム 1..k の dt の和。フレーム 0 は 0 秒）に組み立てるフレームは、
        /// 録画のフレーム k（値トラックの値と付随情報の両方）。録画中のライブ出力のフレーム k はその時刻に出ている（HID-585）。
        /// </summary>
        [Test]
        public void FrameBuilder_VariableFrameDeltas_BuildsRecordedFrameKAtSumOfDeltasOneToK()
        {
            float[] deltas = { 0.05f, 0.0125f, 0.03f, 0.0071f, 0.0213f, 0.04f, 0.0167f };
            var recording = new RecFixtureWriter.Recording();
            byte[] bytes = RecFixtureWriter.Build(
                RecFixtureWriter.CreateSnapshot(recording),
                recording.LeftEyeBonePath,
                recording.RightEyeBonePath,
                visit =>
                {
                    int bs = recording.BlendShapeCount;
                    var frame = new SourceOutputFrame(RecFixtureWriter.Layers.Length, 2, bs, new[] { RecFixtureWriter.TriggerExpressionId });
                    frame.SetGazeLayout(new[] { RecFixtureWriter.GazeChannelId, RecFixtureWriter.GazeChannelId }, new[] { true, false });
                    var values = new float[bs];
                    var mask = new bool[bs];
                    for (int n = 0; n < deltas.Length; n++)
                    {
                        frame.BeginRestoredFrame(n, deltas[n]);
                        for (int l = 0; l < RecFixtureWriter.Layers.Length; l++)
                        {
                            frame.SetLayerState(l, 1f, true);
                        }

                        values[RecFixtureWriter.SquintIndex] = FrameValue(n);
                        mask[RecFixtureWriter.SquintIndex] = true;
                        frame.RestoreSlot(
                            RecFixtureWriter.EmotionLayerIndex, 0, RecFixtureWriter.AnalogSlotId, InputSourceType.ValueProvider, true, values, mask, false, default);
                        frame.RestoreSlotExpressionWeights(
                            RecFixtureWriter.EmotionLayerIndex, 0, true, new[] { true }, new[] { FrameValue(n) }, new[] { FrameValue(n) });
                        visit(frame);
                    }
                });
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recorded, out string error), Is.True, error);

            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(recorded, profile, null, null);
            _created.Add(timeline);
            var builder = new TimelineRecordedFrameBuilder(FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0]);

            double time = 0d;
            for (int k = 0; k < deltas.Length; k++)
            {
                if (k > 0)
                {
                    time += deltas[k];
                }

                SourceOutputFrame built = builder.Build(time, k > 0 ? deltas[k] : 0f);
                int layer = RecFixtureWriter.EmotionLayerIndex;
                Assert.That(built.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex], Is.EqualTo(FrameValue(k)), $"frame {k} t={time} の値");
                Assert.That(built.TryGetSlotExpressionWeight(layer, 0, 0, out float weight), Is.True, $"frame {k}");
                Assert.That(weight, Is.EqualTo(FrameValue(k)), $"frame {k} t={time} の付随情報");
            }
        }

        private static float FrameValue(int frame)
        {
            return 0.1f * (frame + 1);
        }

        /// <summary>
        /// dt が不均一で開始オフセット付きの録画で、REC 再生（<see cref="RecFramePlayer"/> の再生位置 t）と、書き出した Timeline の
        /// 時刻 t の評価が、フレーム境界の直前・直後・区間の中ほど・オフセットより前・終わりの後で一致する（保持・補間の両方）。
        /// 値・レイヤー weight・目線・付随情報（スロットと状態入力源の適用度）を両モードで比べる。
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void Export_NonUniformDeltas_TimelineMatchesRecPlaybackAtSameTimes(bool interpolate)
        {
            float[] deltas = { 0.05f, 0.0125f, 0.03f, 0.0071f, 0.0213f, 0.04f, 0.0167f };
            const double offset = 0.25d;
            var recording = new RecFixtureWriter.Recording();
            byte[] bytes = RecFixtureWriter.Build(
                RecFixtureWriter.CreateSnapshot(recording),
                recording.LeftEyeBonePath,
                recording.RightEyeBonePath,
                visit =>
                {
                    int bs = recording.BlendShapeCount;
                    var frame = new SourceOutputFrame(RecFixtureWriter.Layers.Length, 2, bs, new[] { RecFixtureWriter.TriggerExpressionId });
                    frame.SetGazeLayout(new[] { RecFixtureWriter.GazeChannelId, RecFixtureWriter.GazeChannelId }, new[] { true, false });
                    var values = new float[bs];
                    var mask = new bool[bs];
                    for (int n = 0; n < deltas.Length; n++)
                    {
                        frame.BeginRestoredFrame(n, deltas[n]);
                        for (int l = 0; l < RecFixtureWriter.Layers.Length; l++)
                        {
                            frame.SetLayerState(l, l == RecFixtureWriter.EmotionLayerIndex ? 1f - FrameValue(n) : 1f, true);
                        }

                        values[RecFixtureWriter.SquintIndex] = FrameValue(n);
                        mask[RecFixtureWriter.SquintIndex] = true;
                        frame.RestoreSlot(
                            RecFixtureWriter.EmotionLayerIndex, 0, RecFixtureWriter.AnalogSlotId, InputSourceType.ValueProvider, true, values, mask, false, default);
                        frame.RestoreSlotExpressionWeights(
                            RecFixtureWriter.EmotionLayerIndex, 0, true, new[] { true }, new[] { FrameValue(n) }, new[] { FrameValue(n) });
                        frame.EnsureStateSourceCapacity(1);
                        frame.RestoreStateSource(0, new[] { true }, new[] { 1f - FrameValue(n) }, default);
                        frame.SetStateSourceCount(1);
                        frame.CaptureGaze(0, true, FrameValue(n), -FrameValue(n));
                        frame.CaptureGaze(1, true, FrameValue(n), -FrameValue(n));
                        visit(frame);
                    }
                },
                offset);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recorded, out string error), Is.True, error);

            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(
                recorded, profile, null, new RecTimelineExportOptions { InterpolateBetweenFrames = interpolate });
            _created.Add(timeline);
            var builder = new TimelineRecordedFrameBuilder(FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0]);

            // 比べる時刻: 各フレームの始まり（オフセット + フレーム 1..k の dt の和）の直前・直後と、次の始まりとの中ほど。
            var times = new List<double> { 0d, offset * 0.5d };
            double start = offset;
            for (int k = 0; k < deltas.Length; k++)
            {
                if (k > 0)
                {
                    start += deltas[k];
                }

                times.Add(start - 1e-4d);
                times.Add(start + 1e-4d);
                if (k + 1 < deltas.Length)
                {
                    times.Add(start + (deltas[k + 1] * 0.5d));
                }
            }

            // 最後のフレームの始まりより後で、出力の終わり（REC 再生の長さ）の直前。
            times.Add(new RecFramePlayer(recorded).LengthSeconds - 1e-4d);

            int layer = RecFixtureWriter.EmotionLayerIndex;
            foreach (double t in times)
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                string at = $"t={t:F5}";

                Assert.That(actual.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex],
                    Is.EqualTo(expected.GetSlotValues(layer, 0)[RecFixtureWriter.SquintIndex]).Within(1e-4f), at + " の値");
                Assert.That(actual.GetLayerWeight(layer), Is.EqualTo(expected.GetLayerWeight(layer)).Within(1e-4f), at + " のレイヤー weight");
                (float X, float Y) expectedGaze = EffectiveGaze(expected, true);
                (float X, float Y) actualGaze = EffectiveGaze(actual, true);
                Assert.That(actualGaze.X, Is.EqualTo(expectedGaze.X).Within(1e-4f), at + " の目線 x");
                Assert.That(actualGaze.Y, Is.EqualTo(expectedGaze.Y).Within(1e-4f), at + " の目線 y");
                Assert.That(expected.TryGetSlotExpressionWeight(layer, 0, 0, out float expectedWeight), Is.True, at);
                Assert.That(actual.TryGetSlotExpressionWeight(layer, 0, 0, out float actualWeight), Is.True, at);
                Assert.That(actualWeight, Is.EqualTo(expectedWeight).Within(1e-4f), at + " の付随情報（適用度）");
                Assert.That(expected.TryGetSlotSuppressedExpressionWeight(layer, 0, 0, out float expectedSuppressed), Is.True, at);
                Assert.That(actual.TryGetSlotSuppressedExpressionWeight(layer, 0, 0, out float actualSuppressed), Is.True, at);
                Assert.That(actualSuppressed, Is.EqualTo(expectedSuppressed).Within(1e-4f), at + " の付随情報（抑止後の適用度）");
                Assert.That(expected.TryGetStateSourceExpressionWeight(0, 0, out float expectedState), Is.True, at);
                Assert.That(actual.TryGetStateSourceExpressionWeight(0, 0, out float actualState), Is.True, at);
                Assert.That(actualState, Is.EqualTo(expectedState).Within(1e-4f), at + " の付随情報（状態入力源の適用度）");
            }
        }

        /// <summary>
        /// 補間モードで、入力源 A（スロット 0、値 0.1）を外して後ろの B（スロット 1、値 0.3 → 0.5）がスロット 0 へ詰まっても、
        /// REC 再生と Timeline のどちらも A と B を混ぜず、B どうしを補間する（スロットを id で対応づける）。外す直前の区間を含む複数の時刻で比べる。
        /// </summary>
        [Test]
        public void Export_InterpolateSourceRemovedAndSlotsShift_MatchesRecPlaybackAtSameTimes()
        {
            const double removeAt = 0.5d;
            var recording = new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    int bs = frame.BlendShapeCount;
                    var values = new float[bs];
                    var mask = new bool[bs];
                    mask[RecFixtureWriter.SquintIndex] = true;
                    int slot = 0;
                    if (time < removeAt)
                    {
                        values[RecFixtureWriter.SquintIndex] = 0.1f;
                        frame.RestoreSlot(RecFixtureWriter.EmotionLayerIndex, slot++, RecFixtureWriter.AnalogSlotId,
                            InputSourceType.ValueProvider, true, values, mask, false, default);
                        frame.RestoreSlotExpressionWeights(RecFixtureWriter.EmotionLayerIndex, 0, true, new[] { true }, new[] { 0.1f }, new[] { 0.1f });
                    }

                    // B は A が外れたフレームで 0.3 → 0.5 に変わる（id で対応づければ B どうしで補間される）。
                    float b = time < removeAt ? 0.3f : 0.5f;
                    values[RecFixtureWriter.SquintIndex] = b;
                    frame.RestoreSlot(RecFixtureWriter.EmotionLayerIndex, slot, RecFixtureWriter.ValueProviderSourceId,
                        InputSourceType.ValueProvider, true, values, mask, false, default);
                    frame.RestoreSlotExpressionWeights(RecFixtureWriter.EmotionLayerIndex, slot, true, new[] { true }, new[] { b }, new[] { b });
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineRecordedFrameBuilder builder = CreateInterpolatedBuilder(recorded);

            int layer = RecFixtureWriter.EmotionLayerIndex;
            int compared = 0;
            for (double t = removeAt - 0.05d; t < removeAt + 0.05d; t += 0.0013d)
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate: true).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                foreach (string id in new[] { RecFixtureWriter.AnalogSlotId, RecFixtureWriter.ValueProviderSourceId })
                {
                    int e = FindValidSlot(expected, layer, id);
                    int a = FindValidSlot(actual, layer, id);
                    string at = $"t={t:F4} {id}";
                    Assert.That(a >= 0, Is.EqualTo(e >= 0), at + " の有効");
                    if (e < 0)
                    {
                        continue;
                    }

                    Assert.That(actual.GetSlotValues(layer, a)[RecFixtureWriter.SquintIndex],
                        Is.EqualTo(expected.GetSlotValues(layer, e)[RecFixtureWriter.SquintIndex]).Within(1e-4f), at + " の値");
                    Assert.That(expected.TryGetSlotExpressionWeight(layer, e, 0, out float expectedWeight), Is.True, at);
                    Assert.That(actual.TryGetSlotExpressionWeight(layer, a, 0, out float actualWeight), Is.True, at);
                    Assert.That(actualWeight, Is.EqualTo(expectedWeight).Within(1e-4f), at + " の適用度");
                    compared++;
                }
            }

            Assert.That(compared, Is.GreaterThan(50));
        }

        /// <summary>
        /// 補間モードで、目線が有効 → 無効 → 有効と変わっても、REC 再生と同じく両方が有効な区間だけ補間し、それ以外は
        /// 直前のフレームの値を保ってから切り替える。境界の前後を含む複数の時刻で比べる。
        /// </summary>
        [Test]
        public void Export_InterpolateGazeValidityChanges_MatchesRecPlaybackAtSameTimes()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    bool valid = time < 0.5d || time >= 1.0d;
                    float x = time < 0.5d ? 0.5f + (float)time * 0.2f : 0.8f;
                    frame.CaptureGaze(0, valid, x, -x);
                    frame.CaptureGaze(1, valid, x, -x);
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineRecordedFrameBuilder builder = CreateInterpolatedBuilder(recorded);

            for (double t = 0.4d; t < 1.1d; t += 0.0021d)
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate: true).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                (float X, float Y) rec = EffectiveGaze(expected, true);
                (float X, float Y) timeline = EffectiveGaze(actual, true);
                Assert.That(timeline.X, Is.EqualTo(rec.X).Within(1e-4f), $"t={t:F4} の目線 x");
                Assert.That(timeline.Y, Is.EqualTo(rec.Y).Within(1e-4f), $"t={t:F4} の目線 y");
            }
        }

        /// <summary>
        /// 補間モードで、録画の途中で目線の入力源（channel look）が増えて減り（目線のレイアウトが変わる）、その境目で既存の入力源の値・
        /// レイヤー weight・目線も変わっても、REC 再生と Timeline のどちらも id・レイヤー・channel と左右で対応づけて補間する（HID-586）。
        /// 境目の前後を含む複数の時刻で比べる。
        /// </summary>
        [Test]
        public void Export_InterpolateGazeSourceAddedAndRemoved_MatchesRecPlaybackAtSameTimes()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    bool look = time >= 0.5d && time < 1.0d;
                    if (look != (frame.GazeCount == 3))
                    {
                        frame.SetGazeLayout(
                            look
                                ? new[] { RecFixtureWriter.GazeChannelId, RecFixtureWriter.GazeChannelId, "look" }
                                : new[] { RecFixtureWriter.GazeChannelId, RecFixtureWriter.GazeChannelId },
                            look ? new[] { true, false, true } : new[] { true, false });
                    }

                    float x = StepAtLayoutChanges(time);
                    WriteAnalogSlot(frame, 0, RecFixtureWriter.AnalogSlotId, x);
                    frame.SetLayerState(RecFixtureWriter.EmotionLayerIndex, x, true);
                    frame.CaptureGaze(0, true, x, -x);
                    frame.CaptureGaze(1, true, x, -x);
                    if (look)
                    {
                        frame.CaptureGaze(2, true, 0.6f, 0.1f);
                    }
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineRecordedFrameBuilder builder = CreateInterpolatedBuilder(recorded);

            int compared = 0;
            foreach (double t in TimesAroundLayoutChanges())
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate: true).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                compared += AssertSameAtLayoutChange(expected, actual, t, RecFixtureWriter.AnalogSlotId);
                (float X, float Y) rec = EffectiveGaze(expected, true);
                (float X, float Y) timeline = EffectiveGaze(actual, true);
                Assert.That(timeline.X, Is.EqualTo(rec.X).Within(1e-4f), $"t={t:F4} の目線 x");
                Assert.That(timeline.Y, Is.EqualTo(rec.Y).Within(1e-4f), $"t={t:F4} の目線 y");
            }

            Assert.That(compared, Is.GreaterThan(50));
        }

        /// <summary>
        /// 補間モードで、入力源が増えてレイヤーごとのスロット数が 2 → 3 → 2 と変わり、その境目で既存の入力源の値・適用度・レイヤー weight も
        /// 変わっても、REC 再生と Timeline のどちらも id で対応づけて補間する（HID-586）。境目の前後を含む複数の時刻で比べる。
        /// </summary>
        [Test]
        public void Export_InterpolateSlotsPerLayerChanges_MatchesRecPlaybackAtSameTimes()
        {
            var recording = new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    int wanted = time >= 0.5d && time < 1.0d ? 3 : 2;
                    if (wanted != frame.SlotsPerLayer)
                    {
                        frame.Relayout(RecFixtureWriter.Layers.Length, wanted, frame.BlendShapeCount, new[] { RecFixtureWriter.TriggerExpressionId });
                    }

                    float x = StepAtLayoutChanges(time);
                    for (int l = 0; l < RecFixtureWriter.Layers.Length; l++)
                    {
                        frame.SetLayerState(l, l == RecFixtureWriter.EmotionLayerIndex ? x : 1f, true);
                    }

                    WriteAnalogSlot(frame, 0, RecFixtureWriter.AnalogSlotId, x);
                    WriteAnalogSlot(frame, 1, RecFixtureWriter.ValueProviderSourceId, 1f - x);
                    if (wanted == 3)
                    {
                        WriteAnalogSlot(frame, 2, "osc:extra", 0.45f);
                    }
                },
            };
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineRecordedFrameBuilder builder = CreateInterpolatedBuilder(recorded);

            int compared = 0;
            foreach (double t in TimesAroundLayoutChanges())
            {
                SourceOutputFrame expected = new RecFramePlayer(recorded, t, interpolate: true).AdvanceFrame(0f);
                SourceOutputFrame actual = builder.Build(t, 0f);
                compared += AssertSameAtLayoutChange(expected, actual, t, RecFixtureWriter.AnalogSlotId);
                compared += AssertSameAtLayoutChange(expected, actual, t, RecFixtureWriter.ValueProviderSourceId);
                compared += AssertSameAtLayoutChange(expected, actual, t, "osc:extra");
            }

            Assert.That(compared, Is.GreaterThan(100));
        }

        // レイアウトが変わる 0.5 秒と 1.0 秒で段差を持つ値（境目で補間されれば中間の値になる）。
        private static float StepAtLayoutChanges(double time)
        {
            return time < 0.5d ? 0.2f : time < 1.0d ? 0.8f : 0.3f;
        }

        private static IEnumerable<double> TimesAroundLayoutChanges()
        {
            for (double t = 0.45d; t < 0.55d; t += 0.0013d)
            {
                yield return t;
            }

            for (double t = 0.95d; t < 1.05d; t += 0.0013d)
            {
                yield return t;
            }
        }

        // emotion レイヤーのスロット slot に、Squint = value の入力源 id を書き、適用度も value にする。
        private static void WriteAnalogSlot(SourceOutputFrame frame, int slot, string id, float value)
        {
            var values = new float[frame.BlendShapeCount];
            var mask = new bool[frame.BlendShapeCount];
            values[RecFixtureWriter.SquintIndex] = value;
            mask[RecFixtureWriter.SquintIndex] = true;
            frame.RestoreSlot(RecFixtureWriter.EmotionLayerIndex, slot, id, InputSourceType.ValueProvider, true, values, mask, false, default);
            frame.RestoreSlotExpressionWeights(RecFixtureWriter.EmotionLayerIndex, slot, true, new[] { true }, new[] { value }, new[] { value });
        }

        // 入力源 id の値・適用度と emotion レイヤーの weight を比べる。REC 再生に有効なスロットがあれば 1、無ければ 0 を返す。
        private static int AssertSameAtLayoutChange(SourceOutputFrame expected, SourceOutputFrame actual, double t, string id)
        {
            int layer = RecFixtureWriter.EmotionLayerIndex;
            string at = $"t={t:F4} {id}";
            Assert.That(actual.GetLayerWeight(layer), Is.EqualTo(expected.GetLayerWeight(layer)).Within(1e-4f), at + " のレイヤー weight");
            int e = FindValidSlot(expected, layer, id);
            int a = FindValidSlot(actual, layer, id);
            Assert.That(a >= 0, Is.EqualTo(e >= 0), at + " の有効");
            if (e < 0)
            {
                return 0;
            }

            Assert.That(actual.GetSlotValues(layer, a)[RecFixtureWriter.SquintIndex],
                Is.EqualTo(expected.GetSlotValues(layer, e)[RecFixtureWriter.SquintIndex]).Within(1e-4f), at + " の値");
            Assert.That(expected.TryGetSlotExpressionWeight(layer, e, 0, out float expectedWeight), Is.True, at);
            Assert.That(actual.TryGetSlotExpressionWeight(layer, a, 0, out float actualWeight), Is.True, at);
            Assert.That(actualWeight, Is.EqualTo(expectedWeight).Within(1e-4f), at + " の適用度");
            return 1;
        }

        private TimelineRecordedFrameBuilder CreateInterpolatedBuilder(RecFrameRecording recorded)
        {
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(
                recorded, profile, null, new RecTimelineExportOptions { InterpolateBetweenFrames = true });
            _created.Add(timeline);
            return new TimelineRecordedFrameBuilder(FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0]);
        }

        /// <summary>レイヤーの中で、id が <paramref name="id"/> の記録された有効なスロットの番号（無ければ -1）。</summary>
        private static int FindValidSlot(SourceOutputFrame frame, int layer, string id)
        {
            for (int s = 0; s < frame.SlotsPerLayer; s++)
            {
                if (frame.IsSlotPresent(layer, s) && frame.IsSlotValid(layer, s)
                    && string.Equals(frame.GetSlotId(layer, s), id, System.StringComparison.Ordinal))
                {
                    return s;
                }
            }

            return -1;
        }

        [Test]
        public void FacialRecordedDownstream_Default_HasNoData()
        {
            var data = new FacialRecordedDownstream();

            Assert.That(data.HasData, Is.False);
            Assert.That(data.GetSnapshot(), Is.Null);
            Assert.That(data.FindRecord(1d), Is.EqualTo(-1));
        }

        private static RecFixtureWriter.Recording CreateRecordingWithSideInfo()
        {
            return new RecFixtureWriter.Recording
            {
                CustomizeFrame = (frame, time) =>
                {
                    if (time < ChangeSeconds)
                    {
                        return;
                    }

                    frame.RestoreSlotExpressionWeights(
                        RecFixtureWriter.EmotionLayerIndex,
                        0,
                        true,
                        new[] { true },
                        new[] { RawWeight },
                        new[] { SuppressedWeight });
                    frame.RestoreSlotActiveExpressions(RecFixtureWriter.EmotionLayerIndex, 0, new[] { 0 });
                    frame.RestoreSystem1Activated(new[] { 0 });
                    frame.SetLayerState(1, 1f, false);
                },
            };
        }

        private FacialCharacterTrack ExportCharacterTrack(RecFixtureWriter.Recording recording, RecSourceRemap remap = null)
        {
            return ExportCharacterTrack(RecFixtureWriter.CreateRecording(recording), remap);
        }

        private FacialCharacterTrack ExportCharacterTrack(RecFrameRecording recorded, RecSourceRemap remap = null)
        {
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);

            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(recorded, profile, remap, null);
            _created.Add(timeline);
            return FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0];
        }
    }
}
