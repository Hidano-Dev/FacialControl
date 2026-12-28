using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    /// <summary>
    /// REC v2（入力源ごとの出力）→ TimelineAsset の組み立て（HID-583）。
    /// </summary>
    [SmallTest]
    public sealed class RecToTimelineExporterTests : SizedTestFixture
    {
        private const float Dt = 1f / 64f;

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_created[i]);
                }
            }

            _created.Clear();
        }

        // ================================================================
        // 入力源の値
        // ================================================================

        [Test]
        public void CreateTimelineAsset_ValueSlot_CreatesValueProviderTrackUnderCharacterTrack()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording());

            FacialValueTrack track = FindValueTrack(timeline, RecFixtureWriter.AnalogSlotId);
            Assert.That(track, Is.Not.Null);
            Assert.That(track.ChannelKind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
            Assert.That(track.LayerName, Is.Empty, "入力源 id が 1 レイヤーだけならレイヤーを問わない");
            Assert.That(track.parent, Is.InstanceOf<FacialCharacterTrack>(), "Facial Character トラックの子に置く");

            TimelineClip clip = SingleClip(track);
            Assert.That(clip.start, Is.EqualTo(0d), "Clip は録画の先頭から");
            Assert.That(clip.duration, Is.EqualTo(2d).Within(1e-6), "録画の長さ（dt の合計）まで");

            var valueClip = (FacialValueClip)clip.asset;
            Assert.That(valueClip.BlendShapeNames, Is.EqualTo(new[] { "Squint" }), "寄与した BlendShape だけを軸にする");
            Assert.That(valueClip.BlendShapeIndices, Is.EqualTo(new[] { RecFixtureWriter.SquintIndex }));
            Assert.That(valueClip.Axes[0].Evaluate(0.5f), Is.EqualTo(0.5f));
            Assert.That(valueClip.Contributes[0].Evaluate(0.5f), Is.EqualTo(1f));
            Assert.That(valueClip.Validity.Evaluate(0.05f), Is.EqualTo(0f), "記録される前は無効");
            Assert.That(valueClip.Validity.Evaluate(0.5f), Is.EqualTo(1f));
            Assert.That(valueClip.Coverages, Is.Empty, "補間率を出さない入力源は補間率のカーブを持たない");
        }

        [Test]
        public void CreateTimelineAsset_RecordingLongerThanTakeLimit_ThrowsExportLimitException()
        {
            // HID-414: 6 時間を超える REC（上限より前の REC・壊れた Footer）は、書き出しの入口で止める。
            var recording = new RecFixtureWriter.Recording
            {
                FrameDeltaSeconds = 3600f,
                DurationSeconds = 7d * 3600d,
                IncludeAnalogSlot = false,
                IncludeGaze = false,
            };

            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            Assert.That(recorded.DurationSeconds, Is.GreaterThan(Hidano.FacialControl.Rec.Domain.Services.RecFrameLimits.MaxTakeDurationSeconds));

            var exception = Assert.Throws<Hidano.FacialControl.Rec.Domain.Services.RecExportLimitException>(
                () => RecToTimelineExporter.CreateTimelineAsset(recorded, CreateProfile()));
            Assert.That(exception.Message, Does.Contain("export limit"));
        }

        [Test]
        public void CreateTimelineAsset_StartOffsetPushesRecordingPastTakeLimit_ThrowsExportLimitException()
        {
            // Timeline 上の長さ（開始オフセット + dt の合計）で数える。
            var recording = new RecFixtureWriter.Recording
            {
                FrameDeltaSeconds = 3600f,
                DurationSeconds = 5d * 3600d,
                StartOffsetSeconds = 2d * 3600d,
                IncludeAnalogSlot = false,
                IncludeGaze = false,
            };

            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            Assert.Throws<Hidano.FacialControl.Rec.Domain.Services.RecExportLimitException>(
                () => RecToTimelineExporter.CreateTimelineAsset(recorded, CreateProfile()));
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderSlot_HoldsEachRecordedFrameUntilTheNext()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, RecFixtureWriter.ValueProviderSourceId)).asset;
            Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { "Blink", "JawOpen", "EyeWide" }));

            // 0.31 秒の変化は、0.31 秒以降の最初の録画フレーム（20/64 = 0.3125 秒）から現れ、次の変化まで保持する。
            Assert.That(clip.Axes[0].Evaluate(0.3120f), Is.EqualTo(0.2f), "変化の前の録画フレームの値");
            Assert.That(clip.Axes[0].Evaluate(0.3125f), Is.EqualTo(0.5f));
            Assert.That(clip.Axes[0].Evaluate(0.3125f + Dt * 0.5f), Is.EqualTo(0.5f), "フレームの間も直前の値のまま（補間しない）");
            Assert.That(clip.Axes[1].Evaluate(0.5f), Is.EqualTo(0.1f));

            // 0.61 秒に mask が Blink から EyeWide へ移る。
            Assert.That(clip.Contributes[0].Evaluate(0.7f), Is.EqualTo(0f));
            Assert.That(clip.Contributes[2].Evaluate(0.7f), Is.EqualTo(1f));
            Assert.That(clip.Axes[2].Evaluate(0.7f), Is.EqualTo(0.9f));

            // 0.91〜1.21 秒は無効。
            Assert.That(clip.Validity.Evaluate(1.0f), Is.EqualTo(0f));
            Assert.That(clip.Validity.Evaluate(1.3f), Is.EqualTo(1f));

            foreach (Keyframe key in clip.Axes[0].keys)
            {
                Assert.That(float.IsPositiveInfinity(key.outTangent), Is.True, "既定は階段");
            }
        }

        [Test]
        public void CreateTimelineAsset_InterpolateOption_BlendsBetweenRecordedFrames()
        {
            TimelineAsset timeline = Export(
                new RecFixtureWriter.Recording { IncludeValueProvider = true },
                options: new RecTimelineExportOptions { InterpolateBetweenFrames = true });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, RecFixtureWriter.ValueProviderSourceId)).asset;
            float before = 0.3125f - Dt;
            Assert.That(clip.Axes[0].Evaluate(before), Is.EqualTo(0.2f).Within(1e-5f), "変化の直前のフレームは録画の値");
            Assert.That(clip.Axes[0].Evaluate(before + Dt * 0.5f), Is.EqualTo(0.35f).Within(1e-4f), "フレームの間は線形に補間");
            Assert.That(clip.Axes[0].Evaluate(0.15f), Is.EqualTo(0.2f).Within(1e-5f), "一定の区間は平ら");
        }

        [Test]
        public void CreateTimelineAsset_SlotAbsentInSomeFrames_IsInvalidWhileAbsent()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    if (time < 0.5d || time >= 1.0d)
                    {
                        RestoreSlot(frame, 0, 0, "user:custom", RecFixtureWriter.SmileIndex, 0.7f);
                    }
                },
            });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, "user:custom")).asset;
            Assert.That(clip.Validity.Evaluate(0.25f), Is.EqualTo(1f));
            Assert.That(clip.Validity.Evaluate(0.75f), Is.EqualTo(0f), "記録されていないフレームは無効");
            Assert.That(clip.Validity.Evaluate(1.25f), Is.EqualTo(1f));
            Assert.That(clip.Axes[0].Evaluate(0.75f), Is.EqualTo(0.7f), "値は直前の記録のまま（validity で止める）");
        }

        [Test]
        public void CreateTimelineAsset_SlotWithCoverage_ExportsRecordedCoverage()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording
            {
                IncludeAnalogSlot = false,
                IncludeGaze = false,
                CustomizeFrame = (frame, time) =>
                {
                    var values = new float[frame.BlendShapeCount];
                    var mask = new bool[frame.BlendShapeCount];
                    var coverage = new float[frame.BlendShapeCount];
                    values[0] = 1f;
                    mask[0] = true;
                    coverage[0] = time < 1d ? 0.25f : 0.75f;
                    frame.RestoreSlot(0, 0, "lipsync:a", InputSourceType.ValueProvider, true, values, mask, true, coverage);
                },
            });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, "lipsync:a")).asset;
            Assert.That(clip.Coverages, Has.Length.EqualTo(1));
            Assert.That(clip.Coverages[0].Evaluate(0.5f), Is.EqualTo(0.25f));
            Assert.That(clip.Coverages[0].Evaluate(1.5f), Is.EqualTo(0.75f));
        }

        [Test]
        public void CreateTimelineAsset_SameSourceIdWithSameOutputOnTwoLayers_ExportsOneTrack()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording
            {
                CustomizeFrame = (frame, time) =>
                {
                    if (time >= 0.1d)
                    {
                        RestoreSlot(frame, 1, 0, RecFixtureWriter.AnalogSlotId, RecFixtureWriter.SquintIndex, 0.5f);
                    }
                },
            });

            List<FacialValueTrack> tracks = FindValueTracks(timeline, RecFixtureWriter.AnalogSlotId);
            Assert.That(tracks, Has.Count.EqualTo(1), "Timeline の乗っ取りは入力源 id 単位なので 1 本にまとめる");
            Assert.That(tracks[0].LayerName, Is.Empty);
        }

        [Test]
        public void CreateTimelineAsset_SameSourceIdWithDifferentOutputOnTwoLayers_SplitsByLayerAndWarns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("recorded different outputs on different layers"));

            TimelineAsset timeline = Export(new RecFixtureWriter.Recording
            {
                CustomizeFrame = (frame, time) =>
                {
                    if (time >= 0.1d)
                    {
                        RestoreSlot(frame, 1, 0, RecFixtureWriter.AnalogSlotId, RecFixtureWriter.SquintIndex, 0.9f);
                    }
                },
            });

            List<FacialValueTrack> tracks = FindValueTracks(timeline, RecFixtureWriter.AnalogSlotId);
            Assert.That(tracks, Has.Count.EqualTo(2));
            Assert.That(tracks[0].LayerName, Is.EqualTo("emotion"));
            Assert.That(tracks[1].LayerName, Is.EqualTo("overlay"));
            Assert.That(((FacialValueClip)SingleClip(tracks[1]).asset).Axes[0].Evaluate(0.5f), Is.EqualTo(0.9f));
        }

        [Test]
        public void CreateTimelineAsset_TriggerOutput_BecomesValueTrackAndNoExpressionTrack()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording { IncludeTrigger = true });

            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                Assert.That(track, Is.Not.InstanceOf<FacialExpressionTrack>(), "操作は記録しないので表情単位の Clip は作らない");
            }

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, RecFixtureWriter.TriggerSourceId)).asset;
            Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { "Smile" }));
            Assert.That(clip.Axes[0].Evaluate(0.1f), Is.EqualTo(0f));
            Assert.That(clip.Axes[0].Evaluate(0.5f), Is.EqualTo(1f));
            Assert.That(clip.Axes[0].Evaluate(0.9f), Is.EqualTo(0f));
        }

        [Test]
        public void CreateTimelineAsset_NamesNotRecorded_StoresByIndexAndWarns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("stored by recorded index"));

            TimelineAsset timeline = Export(new RecFixtureWriter.Recording { BlendShapeNames = null });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, RecFixtureWriter.AnalogSlotId)).asset;
            Assert.That(clip.BlendShapeIndices, Is.EqualTo(new[] { RecFixtureWriter.SquintIndex }));
            Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { string.Empty }));
        }

        // ================================================================
        // 目線
        // ================================================================

        [Test]
        public void CreateTimelineAsset_GazeSameOnBothEyes_ExportsOneSharedGazeTrackWithDeclaredSlug()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording());

            FacialValueTrack track = FindValueTrack(timeline, RecFixtureWriter.GazeSourceId);
            Assert.That(track, Is.Not.Null, "slug は Profile の binding の gaze 宣言（osc）から決める");
            Assert.That(track.ChannelKind, Is.EqualTo(FacialValueChannelKind.Gaze));
            Assert.That(track.LeftEyeBonePath, Is.EqualTo(RecFixtureWriter.DefaultLeftEyeBonePath));
            Assert.That(track.RightEyeBonePath, Is.EqualTo(RecFixtureWriter.DefaultRightEyeBonePath));

            var clip = (FacialValueClip)SingleClip(track).asset;
            Assert.That(clip.Axes, Has.Length.EqualTo(2));
            Assert.That(clip.Axes[0].Evaluate(0.05f), Is.EqualTo(0f), "記録される前は 0（入力の無い目と同じ）");
            Assert.That(clip.Axes[0].Evaluate(0.5f), Is.EqualTo(0.5f));
            Assert.That(clip.Axes[1].Evaluate(0.5f), Is.EqualTo(0.25f));
        }

        [Test]
        public void CreateTimelineAsset_GazeDiffersBetweenEyes_ExportsLeftAndRightTracks()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording { RightGazeOverride = (-0.5f, 0.1f) });

            FacialValueTrack left = FindValueTrack(timeline, RecFixtureWriter.GazeSourceId + ".left");
            FacialValueTrack right = FindValueTrack(timeline, RecFixtureWriter.GazeSourceId + ".right");
            Assert.That(left, Is.Not.Null);
            Assert.That(right, Is.Not.Null);
            Assert.That(FindValueTrack(timeline, RecFixtureWriter.GazeSourceId), Is.Null);
            Assert.That(((FacialValueClip)SingleClip(right).asset).Axes[0].Evaluate(0.5f), Is.EqualTo(-0.5f));
        }

        [Test]
        public void CreateTimelineAsset_InvalidGazeFrames_ExportZero()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording
            {
                CustomizeFrame = (frame, time) =>
                {
                    if (time >= 1d)
                    {
                        frame.CaptureGaze(0, false, 0.9f, 0.9f);
                        frame.CaptureGaze(1, false, 0.9f, 0.9f);
                    }
                },
            });

            var clip = (FacialValueClip)SingleClip(FindValueTrack(timeline, RecFixtureWriter.GazeSourceId)).asset;
            Assert.That(clip.Axes[0].Evaluate(1.5f), Is.EqualTo(0f), "無効な目線は 0（ライブでも回転は 0 と同じ）");
        }

        [Test]
        public void CreateTimelineAsset_NoBindingDeclaresGazeChannel_UsesPlaceholderSlugAndWarns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("No adapter binding of the profile declares gaze channel"));

            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            _created.Add(profile);
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording(), profile);

            Assert.That(FindValueTrack(timeline, "rec:gaze"), Is.Not.Null);
        }

        // ================================================================
        // レイヤー weight
        // ================================================================

        [Test]
        public void CreateTimelineAsset_LayerWeights_ExportsOnlyLayersThatLeaveDeclaredWeight()
        {
            TimelineAsset timeline = Export(new RecFixtureWriter.Recording { IncludeLayerWeights = true });

            var weightTracks = new List<FacialLayerWeightTrack>();
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialLayerWeightTrack weightTrack)
                {
                    weightTracks.Add(weightTrack);
                }
            }

            Assert.That(weightTracks, Has.Count.EqualTo(1));
            Assert.That(weightTracks[0].LayerName, Is.EqualTo(RecFixtureWriter.LayerWeightLayer));
            TimelineClip clip = SingleClip(weightTracks[0]);
            AnimationCurve curve = ((FacialLayerWeightClip)clip.asset).Weight;
            Assert.That(curve.Evaluate((float)(0.5d - clip.start)), Is.EqualTo(0f));
            Assert.That(curve.Evaluate((float)(0.7d - clip.start)), Is.EqualTo(1f));
        }

        // ================================================================
        // 対応表
        // ================================================================

        [Test]
        public void CreateTimelineAsset_SourceRemap_RenamesAndExcludesSourcesAndLayers()
        {
            var remap = new RecSourceRemap(
                new[]
                {
                    new KeyValuePair<string, string>(RecFixtureWriter.AnalogSlotId, "user:analog"),
                    new KeyValuePair<string, string>(RecFixtureWriter.ValueProviderSourceId, null),
                    new KeyValuePair<string, string>(RecFixtureWriter.GazeSourceId, "eyes:gaze"),
                },
                new[] { new KeyValuePair<string, string>(RecFixtureWriter.LayerWeightLayer, "mood") });

            TimelineAsset timeline = Export(
                new RecFixtureWriter.Recording { IncludeValueProvider = true, IncludeLayerWeights = true },
                remap: remap);

            Assert.That(FindValueTrack(timeline, "user:analog"), Is.Not.Null);
            Assert.That(FindValueTrack(timeline, RecFixtureWriter.AnalogSlotId), Is.Null);
            Assert.That(FindValueTrack(timeline, RecFixtureWriter.ValueProviderSourceId), Is.Null, "除外した入力源は書き出さない");
            Assert.That(FindValueTrack(timeline, "eyes:gaze"), Is.Not.Null, "目線は channel の共通 id で付け替える");

            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialLayerWeightTrack weightTrack)
                {
                    Assert.That(weightTrack.LayerName, Is.EqualTo("mood"));
                }
            }
        }

        // ================================================================
        // 検出結果・対応表の集計
        // ================================================================

        [Test]
        public void DetectChannels_ReturnsValueAndGazeTracksSortedById()
        {
            RecFrameRecording recording = RecFixtureWriter.CreateRecording(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            IReadOnlyList<ChannelDetection> detections = RecToTimelineExporter.DetectChannels(recording, CreateProfile());

            Assert.That(detections, Has.Count.EqualTo(3));
            Assert.That(detections[0].SourceId, Is.EqualTo(RecFixtureWriter.ValueProviderSourceId));
            Assert.That(detections[0].AxisCount, Is.EqualTo(3));
            Assert.That(detections[1].SourceId, Is.EqualTo(RecFixtureWriter.AnalogSlotId));
            Assert.That(detections[2].SourceId, Is.EqualTo(RecFixtureWriter.GazeSourceId));
            Assert.That(detections[2].Kind, Is.EqualTo(FacialValueChannelKind.Gaze));
            Assert.That(detections[2].AxisCount, Is.EqualTo(2));
        }

        [Test]
        public void RecSourceRemapResolver_CollectRecording_ListsSlotAndGazeSourcesAndLayers()
        {
            RecFrameRecording recording = RecFixtureWriter.CreateRecording(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            RecRemapRecording collected = RecSourceRemapResolver.CollectRecording(recording, CreateProfile());

            var ids = new List<string>();
            for (int i = 0; i < collected.Sources.Count; i++)
            {
                ids.Add(collected.Sources[i].Id);
            }

            Assert.That(ids, Is.EqualTo(new[] { RecFixtureWriter.ValueProviderSourceId, RecFixtureWriter.AnalogSlotId, RecFixtureWriter.GazeSourceId }));
            Assert.That(collected.Sources[0].Usage, Is.EqualTo(Hidano.FacialControl.Timeline.Domain.Services.RecRecordedSourceUsage.ValueProvider));
            Assert.That(collected.Sources[2].Usage, Is.EqualTo(Hidano.FacialControl.Timeline.Domain.Services.RecRecordedSourceUsage.Analog));
            Assert.That(collected.LayerNames, Is.EqualTo(new[] { "emotion", "face", "overlay" }));
        }

        // ================================================================
        // ヘルパー
        // ================================================================

        private TimelineAsset Export(
            RecFixtureWriter.Recording recording,
            FacialCharacterProfileSO profile = null,
            RecSourceRemap remap = null,
            RecTimelineExportOptions options = null)
        {
            RecFrameRecording recorded = RecFixtureWriter.CreateRecording(recording);
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(recorded, profile ?? CreateProfile(), remap, options);
            _created.Add(timeline);
            return timeline;
        }

        private FacialCharacterProfileSO CreateProfile()
        {
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            _created.Add(profile);
            return profile;
        }

        private static void RestoreSlot(SourceOutputFrame frame, int layer, int slot, string id, int blendShapeIndex, float value)
        {
            var values = new float[frame.BlendShapeCount];
            var mask = new bool[frame.BlendShapeCount];
            values[blendShapeIndex] = value;
            mask[blendShapeIndex] = true;
            frame.RestoreSlot(layer, slot, id, InputSourceType.ValueProvider, true, values, mask, false, default);
        }

        private static FacialValueTrack FindValueTrack(TimelineAsset timeline, string channelSubId)
        {
            List<FacialValueTrack> tracks = FindValueTracks(timeline, channelSubId);
            return tracks.Count > 0 ? tracks[0] : null;
        }

        private static List<FacialValueTrack> FindValueTracks(TimelineAsset timeline, string channelSubId)
        {
            var tracks = new List<FacialValueTrack>();
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialValueTrack valueTrack && valueTrack.ChannelSubId == channelSubId)
                {
                    tracks.Add(valueTrack);
                }
            }

            return tracks;
        }

        private static TimelineClip SingleClip(TrackAsset track)
        {
            var clips = new List<TimelineClip>(track.GetClips());
            Assert.That(clips, Has.Count.EqualTo(1));
            return clips[0];
        }
    }

    /// <summary>REC のフレームの値をカーブにする規則（値の保持 / 補間。HID-583）。</summary>
    [SmallTest]
    public sealed class RecCurveAccumulatorTests : SizedTestFixture
    {
        [Test]
        public void Build_Hold_KeepsOnlyChangesWithStepTangents()
        {
            var accumulator = new RecCurveAccumulator(interpolate: false);
            accumulator.Add(0f, 1f);
            accumulator.Add(0.1f, 1f);
            accumulator.Add(0.2f, 2f);
            accumulator.Add(0.3f, 2f);

            AnimationCurve curve = accumulator.Build();

            Assert.That(curve.length, Is.EqualTo(2), "値が変わったフレームだけキーにする");
            Assert.That(curve.Evaluate(0.15f), Is.EqualTo(1f), "次の変化まで直前の値を保持");
            Assert.That(curve.Evaluate(0.25f), Is.EqualTo(2f));
            Assert.That(float.IsPositiveInfinity(curve.keys[0].outTangent), Is.True);
        }

        [Test]
        public void Build_Interpolate_AddsKeyBeforeChangeAndBlendsLinearly()
        {
            var accumulator = new RecCurveAccumulator(interpolate: true);
            accumulator.Add(0f, 1f);
            accumulator.Add(0.1f, 1f);
            accumulator.Add(0.2f, 3f);
            accumulator.Add(0.3f, 3f);

            AnimationCurve curve = accumulator.Build();

            Assert.That(curve.length, Is.EqualTo(4), "一定の区間の終わりと記録の終わりにもキーを置く");
            Assert.That(curve.Evaluate(0.05f), Is.EqualTo(1f).Within(1e-5f), "一定の区間は平ら");
            Assert.That(curve.Evaluate(0.15f), Is.EqualTo(2f).Within(1e-4f), "変化したフレームの間は線形");
            Assert.That(curve.Evaluate(0.25f), Is.EqualTo(3f).Within(1e-5f));
        }

        [Test]
        public void Add_SameTime_LaterValueWins()
        {
            var accumulator = new RecCurveAccumulator(interpolate: false);
            accumulator.Add(0f, 0f);
            accumulator.Add(0.1f, 1f);
            accumulator.Add(0.1f, 2f);

            AnimationCurve curve = accumulator.Build();

            Assert.That(curve.length, Is.EqualTo(2));
            Assert.That(curve.Evaluate(0.2f), Is.EqualTo(2f));
        }

        [Test]
        public void Add_ComparesBits_NegativeZeroIsAChange()
        {
            var accumulator = new RecCurveAccumulator(interpolate: false);
            accumulator.Add(0f, 0f);
            accumulator.Add(0.1f, -0f);

            Assert.That(accumulator.Build().length, Is.EqualTo(2));
        }

        [Test]
        public void HasSameKeys_SameSamples_True_DifferentSamples_False()
        {
            var a = new RecCurveAccumulator(interpolate: false);
            var b = new RecCurveAccumulator(interpolate: false);
            var c = new RecCurveAccumulator(interpolate: false);
            foreach (RecCurveAccumulator accumulator in new[] { a, b, c })
            {
                accumulator.Add(0f, 0f);
                accumulator.Add(0.1f, 1f);
            }

            c.Add(0.2f, 2f);

            Assert.That(a.HasSameKeys(b), Is.True);
            Assert.That(a.HasSameKeys(c), Is.False);
        }
    }
}
