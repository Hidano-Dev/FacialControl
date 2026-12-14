using System;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Timeline.Adapters;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Adapters.Scanning;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.TestTools;
using UnityEngine.Timeline;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    [MediumTest]
    public sealed class RecToTimelineExportWorkflowTests : SizedTestFixture
    {
        [Test]
        public void TryExportTimelineAsset_NewAsset_CreatesTimelineAndBakeWithoutTouchingSceneObjects()
        {
            ExportFixture fixture = ExportFixture.Create();
            var host = new GameObject("RecTimelineExportHost");
            var director = host.AddComponent<PlayableDirector>();
            var receiver = host.AddComponent<FacialTimelineReceiver>();

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                Assert.That(result.Success, Is.True);
                Assert.That(result.Timeline, Is.Not.Null);
                Assert.That(result.BakeAsset, Is.Not.Null);
                Assert.That(AssetDatabase.LoadAssetAtPath<TimelineAsset>(fixture.TimelinePath), Is.Not.Null);

                // Export は TimelineAsset 1 つで完結し、シーン上の Director / Receiver に副作用を持たない（Req 10.5）。
                Assert.That(director.playableAsset, Is.Null);
                Assert.That(receiver.BakeAsset, Is.Null);
                foreach (TrackAsset track in result.Timeline.GetOutputTracks())
                {
                    Assert.That(director.GetGenericBinding(track), Is.Null);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_PutsAllFacialTracksUnderOneCharacterTrack()
        {
            // HID-408: 書き出しは Facial Character トラック 1 本の子にまとめる（ユーザーは親に FacialController を Bind するだけ）。
            ExportFixture fixture = ExportFixture.Create();
            try
            {
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result), Is.True);

                var characters = FacialCharacterTrackBinding.CollectCharacterTracks(result.Timeline);
                Assert.That(characters, Has.Count.EqualTo(1));
                Assert.That(characters[0].parent, Is.SameAs(result.Timeline), "親トラックは root に置く");
                Assert.That(FacialCharacterTrackBinding.CollectTracksOutsideCharacter(result.Timeline), Is.Empty,
                    "親トラックの外に Facial トラックを置かない");
                Assert.That(TimelineAssetScanner.Scan(result.Timeline).HasFacialTracks, Is.True, "fixture: Facial トラックが書き出される");
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ReexportIntoSameAsset_KeepsCharacterTrackAndDirectorBinding()
        {
            // 上書き Export は親トラックを作り直さず子だけ入れ替える。作り直すと Director の FacialController の Bind が外れ、
            // 自動 Bind は無いので再生されなくなる（HID-408 レビュー指摘 1）。
            ExportFixture fixture = ExportFixture.Create();
            Func<string, string, string, string, bool> originalDialog = RecToTimelineExporter.ConfirmOverwriteDialog;
            var host = new GameObject("RecTimelineReexportHost");
            try
            {
                host.AddComponent<Animator>();
                var controller = host.AddComponent<Hidano.FacialControl.Adapters.Playable.FacialController>();
                var director = host.AddComponent<PlayableDirector>();
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult first), Is.True);
                FacialCharacterTrack firstCharacter = FacialCharacterTrackBinding.CollectCharacterTracks(first.Timeline)[0];
                int firstChildCount = ToArray(firstCharacter.GetChildTracks()).Length;
                director.playableAsset = first.Timeline;
                director.SetGenericBinding(firstCharacter, controller);

                RecToTimelineExporter.ConfirmOverwriteDialog = (title, message, ok, cancel) => true;
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult second, first.Timeline), Is.True);

                var characters = FacialCharacterTrackBinding.CollectCharacterTracks(second.Timeline);
                Assert.That(characters, Has.Count.EqualTo(1), "上書き Export で親トラックが増えない");
                Assert.That(characters[0], Is.SameAs(firstCharacter), "親トラックは作り直さない");
                Assert.That(director.GetGenericBinding(characters[0]), Is.SameAs(controller), "Director の Bind が残る");
                Assert.That(ToArray(characters[0].GetChildTracks()), Has.Length.EqualTo(firstChildCount), "子トラックは入れ替わり、重複しない");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                RecToTimelineExporter.ConfirmOverwriteDialog = originalDialog;
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ReexportWithMutedCharacterTrack_CreatesUnmutedParent()
        {
            // ミュート中の親（Group 配下でミュートされた親を含む）を再利用すると子トラックが鳴らない。再利用せず作り直す。
            ExportFixture fixture = ExportFixture.Create();
            Func<string, string, string, string, bool> originalDialog = RecToTimelineExporter.ConfirmOverwriteDialog;
            try
            {
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult first), Is.True);
                FacialCharacterTrackBinding.CollectCharacterTracks(first.Timeline)[0].muted = true;

                RecToTimelineExporter.ConfirmOverwriteDialog = (title, message, ok, cancel) => true;
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult second, first.Timeline), Is.True);

                var characters = FacialCharacterTrackBinding.CollectCharacterTracks(second.Timeline);
                Assert.That(characters, Has.Count.EqualTo(1), "ミュート中の親は消して 1 本にする");
                Assert.That(characters[0].mutedInHierarchy, Is.False, "書き出し先の親はミュートされていない");
                Assert.That(ToArray(characters[0].GetChildTracks()), Is.Not.Empty);
            }
            finally
            {
                RecToTimelineExporter.ConfirmOverwriteDialog = originalDialog;
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ReexportWithTwoCharacterTracks_KeepsFirstWithBindingAndRemovesOthers()
        {
            ExportFixture fixture = ExportFixture.Create();
            Func<string, string, string, string, bool> originalDialog = RecToTimelineExporter.ConfirmOverwriteDialog;
            var host = new GameObject("RecTimelineReexportHost");
            try
            {
                host.AddComponent<Animator>();
                var controller = host.AddComponent<Hidano.FacialControl.Adapters.Playable.FacialController>();
                var director = host.AddComponent<PlayableDirector>();
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult first), Is.True);
                FacialCharacterTrack firstCharacter = FacialCharacterTrackBinding.CollectCharacterTracks(first.Timeline)[0];
                first.Timeline.CreateTrack<FacialCharacterTrack>(null, "Second Character");
                director.playableAsset = first.Timeline;
                director.SetGenericBinding(firstCharacter, controller);

                RecToTimelineExporter.ConfirmOverwriteDialog = (title, message, ok, cancel) => true;
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult second, first.Timeline), Is.True);

                var characters = FacialCharacterTrackBinding.CollectCharacterTracks(second.Timeline);
                Assert.That(characters, Has.Count.EqualTo(1), "2 本目の親は消す（MultipleCharacterTracks を残さない）");
                Assert.That(characters[0], Is.SameAs(firstCharacter));
                Assert.That(director.GetGenericBinding(characters[0]), Is.SameAs(controller), "再利用した親の Bind は残る");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                RecToTimelineExporter.ConfirmOverwriteDialog = originalDialog;
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ReturnsDetectionsAndChannelSubIdsAreValidForPlayback()
        {
            ExportFixture fixture = ExportFixture.Create();

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                Assert.That(result.ChannelDetections, Has.Count.EqualTo(2), "入力源の値（analog expression）と目線");
                Assert.That(result.ChannelDetections[0].SourceId, Is.EqualTo(RecFixtureWriter.AnalogSlotId));
                Assert.That(result.ChannelDetections[0].Kind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
                Assert.That(result.ChannelDetections[0].Reason, Is.EqualTo(ChannelDetectionReason.ValueProviderNamed));
                Assert.That(result.ChannelDetections[1].SourceId, Is.EqualTo(RecFixtureWriter.GazeSourceId));
                Assert.That(result.ChannelDetections[1].Kind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(result.ChannelDetections[1].Reason, Is.EqualTo(ChannelDetectionReason.GazeProviderDeclaration));

                FacialProfile profile = TimelineProfileSource.Resolve(fixture.Profile);
                var derivation = Hidano.FacialControl.Timeline.Domain.Services.TimelineChannelDeriver.Derive(
                    TimelineAssetScanner.Scan(result.Timeline).Tracks, profile);
                Assert.That(derivation.InvalidChannelSubIds, Is.Empty, "Export した ChannelSubId を再生側が不正扱いしない");
                Assert.That(derivation.Channels, Has.Count.EqualTo(2));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_RecWithGazeEyeBonePaths_StoresRecordedPathsOnGazeTrack()
        {
            ExportFixture fixture = ExportFixture.Create();

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                FacialValueTrack gazeTrack = FindValueTrack(result.Timeline, RecFixtureWriter.GazeSourceId);
                Assert.That(gazeTrack, Is.Not.Null);
                Assert.That(gazeTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(gazeTrack.LeftEyeBonePath, Is.EqualTo(LeftEyeBonePath));
                Assert.That(gazeTrack.RightEyeBonePath, Is.EqualTo(RightEyeBonePath));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_RecWithoutGazeEyeBonePaths_ExportsGazeTrackWithoutPaths()
        {
            // Play と Edit プレビューは目線ボーンを目線メニューのジョイント名で解決し、記録したパスを要らないため、
            // 目線パスの無い REC からも Gaze トラックを書き出す（HID-292）。
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { LeftEyeBonePath = null, RightEyeBonePath = null });

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                FacialValueTrack gazeTrack = FindValueTrack(result.Timeline, RecFixtureWriter.GazeSourceId);
                Assert.That(gazeTrack, Is.Not.Null, "目線のトラックも書き出す");
                Assert.That(gazeTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(gazeTrack.LeftEyeBonePath, Is.Empty);
                Assert.That(gazeTrack.RightEyeBonePath, Is.Empty);
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_V2Recording_ExportsNoExpressionTracks()
        {
            // v2 は操作（トリガー）を記録しないので、表情単位の Clip は作らない（HID-576 / HID-583）。
            // 表情トリガーの出力は入力源の値トラックになる。
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { IncludeTrigger = true });

            try
            {
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult result), Is.True);

                foreach (TrackAsset track in result.Timeline.GetOutputTracks())
                {
                    Assert.That(track, Is.Not.InstanceOf<FacialExpressionTrack>(), $"track '{track.name}'");
                }

                FacialValueTrack trigger = FindValueTrack(result.Timeline, RecFixtureWriter.TriggerSourceId);
                Assert.That(trigger, Is.Not.Null, "表情トリガーの出力は値トラックになる");
                Assert.That(trigger.ChannelKind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        private static FacialValueTrack FindValueTrack(TimelineAsset timeline, string channelSubId)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialValueTrack valueTrack && valueTrack.ChannelSubId == channelSubId)
                {
                    return valueTrack;
                }
            }

            return null;
        }

        [Test]
        public void TryExportTimelineAsset_ExistingAsset_CancelledOverwriteLeavesTimelineUntouched()
        {
            ExportFixture fixture = ExportFixture.Create();
            TimelineAsset existingTimeline = CreateExistingTimeline(fixture.TimelinePath);
            Func<string, string, string, string, bool> originalDialog = RecToTimelineExporter.ConfirmOverwriteDialog;

            try
            {
                bool dialogShown = false;
                RecToTimelineExporter.ConfirmOverwriteDialog = (title, message, ok, cancel) =>
                {
                    dialogShown = true;
                    return false;
                };

                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.False);
                Assert.That(result.Cancelled, Is.True);
                Assert.That(dialogShown, Is.True);
                Assert.That(ToArray(existingTimeline.GetOutputTracks()), Has.Length.EqualTo(1));
            }
            finally
            {
                RecToTimelineExporter.ConfirmOverwriteDialog = originalDialog;
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_WhenRecLoadFails_DoesNotModifyExistingTimeline()
        {
            ExportFixture fixture = ExportFixture.Create();
            TimelineAsset existingTimeline = CreateExistingTimeline(fixture.TimelinePath);
            string missingRecPath = Path.Combine(Path.GetDirectoryName(fixture.RecordingAbsolutePath) ?? string.Empty, "missing.fcrec");

            try
            {
                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("REC load failed"));

                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    missingRecPath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.False);
                Assert.That(result.Success, Is.False);
                Assert.That(result.Cancelled, Is.False);
                Assert.That(ToArray(existingTimeline.GetOutputTracks()), Has.Length.EqualTo(1));
                Assert.That(FindBakeAsset(fixture.TimelinePath), Is.Null);
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_V1Recording_FailsWithReasonAndDoesNotCreateAsset()
        {
            // 旧形式（v1）は読まない（HID-576 の決定）。理由の分かるエラーを出して書き出さない。
            ExportFixture fixture = ExportFixture.Create();
            string v1Path = Path.Combine(Path.GetDirectoryName(fixture.RecordingAbsolutePath) ?? string.Empty, "v1.fcrec");
            File.WriteAllBytes(v1Path, RecBinaryFormat.Serialize(
                new RecTimeline(RecBaselineState.Empty, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(), 1d,
                    Array.Empty<IReadOnlyList<float>>()),
                123L));

            try
            {
                LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("REC load failed"));

                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    v1Path, fixture.Profile, fixture.TimelinePath, out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.False);
                Assert.That(result.Cancelled, Is.False);
                Assert.That(AssetDatabase.LoadAssetAtPath<TimelineAsset>(fixture.TimelinePath), Is.Null);
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_AllFacialTracks_ShareBakeAndLocatorFindsIt()
        {
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { IncludeValueProvider = true, IncludeLayerWeights = true });

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                TimelineAsset exported = AssetDatabase.LoadAssetAtPath<TimelineAsset>(fixture.TimelinePath);
                var facialTracks = new List<TrackAsset>();
                foreach (TrackAsset track in exported.GetOutputTracks())
                {
                    if (track is IFacialTimelineBakeHolder)
                    {
                        facialTracks.Add(track);
                    }
                }

                Assert.That(facialTracks.Count, Is.EqualTo(3), "前提: 入力源の値 2 本・目線（レイヤー weight トラックは Bake を持たない）");
                for (int i = 0; i < facialTracks.Count; i++)
                {
                    Assert.That(
                        ((IFacialTimelineBakeHolder)facialTracks[i]).Bake,
                        Is.SameAs(result.BakeAsset),
                        $"track '{facialTracks[i].name}'");
                }

                BakeLocateResult located = FacialTimelineBakeLocator.Locate(exported, null);
                Assert.That(located.Status, Is.EqualTo(BakeLocateStatus.Found));
                Assert.That(located.Bake, Is.SameAs(result.BakeAsset));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_BakeSubAsset_IsHiddenInHierarchy()
        {
            ExportFixture fixture = ExportFixture.Create();

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out _);

                Assert.That(success, Is.True);
                FacialTimelineBakeAsset bake = FindBakeAsset(fixture.TimelinePath);
                Assert.That(bake, Is.Not.Null);
                Assert.That(bake.hideFlags & HideFlags.HideInHierarchy, Is.EqualTo(HideFlags.HideInHierarchy));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ProfileJsonDiffersFromSo_BakesWithJsonProfile()
        {
            using (ProfileJsonTestFixture json = ProfileJsonTestFixture.Create("RecToTimelineExportWorkflowJsonTests", "smile"))
            {
                json.WriteProfileJsonWithExtraLayer(
                    new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    "overlay",
                    "wink",
                    "smile");
                string recordingPath = json.FolderPath + "/wink.fcrec";
                RecFixtureWriter.Write(recordingPath, new RecFixtureWriter.Recording());
                AssetDatabase.Refresh();

                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    Path.GetFullPath(recordingPath),
                    json.ProfileAsset,
                    json.FolderPath + "/Exported.playable",
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                Assert.That(
                    result.BakeAsset.ProfileContentHashHex,
                    Is.EqualTo(json.ContentHash(json.ProfileAsset.LoadProfile())),
                    "Bake は SO ではなく JSON の Profile で作る");
            }
        }

        [Test]
        public void TryExportTimelineAsset_RecWithLayerWeights_ExportsHeldLayerWeightTrackWithoutWarning()
        {
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { IncludeLayerWeights = true });

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                var weightTracks = new List<FacialLayerWeightTrack>();
                foreach (TrackAsset track in result.Timeline.GetOutputTracks())
                {
                    if (track is FacialLayerWeightTrack weightTrack)
                    {
                        weightTracks.Add(weightTrack);
                    }
                }

                Assert.That(weightTracks, Has.Count.EqualTo(1), "weight が 1 のままのレイヤーはトラックにしない");
                Assert.That(weightTracks[0].LayerName, Is.EqualTo(RecFixtureWriter.LayerWeightLayer));
                TimelineClip clip = ToArray(weightTracks[0].GetClips())[0];
                AnimationCurve curve = ((FacialLayerWeightClip)clip.asset).Weight;
                Assert.That(curve.Evaluate((float)(0.40d - clip.start)), Is.EqualTo(1f));
                Assert.That(curve.Evaluate((float)(0.50d - clip.start)), Is.EqualTo(0f), "0.41 秒以降の録画フレームの値を保持");
                Assert.That(curve.Evaluate((float)(0.70d - clip.start)), Is.EqualTo(1f));
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_ValueProviderRecording_ExportsValueProviderTrackWithRecordedNames()
        {
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            try
            {
                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                ChannelDetection detection = default;
                foreach (ChannelDetection candidate in result.ChannelDetections)
                {
                    if (candidate.SourceId == RecFixtureWriter.ValueProviderSourceId)
                    {
                        detection = candidate;
                    }
                }

                Assert.That(detection.Kind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
                Assert.That(detection.Reason, Is.EqualTo(ChannelDetectionReason.ValueProviderNamed));
                Assert.That(detection.AxisCount, Is.EqualTo(3), "Blink / JawOpen / EyeWide が寄与した");

                FacialValueTrack track = FindValueTrack(result.Timeline, RecFixtureWriter.ValueProviderSourceId);
                Assert.That(track, Is.Not.Null);
                var clip = (FacialValueClip)ToArray(track.GetClips())[0].asset;
                Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { "Blink", "JawOpen", "EyeWide" }));
                Assert.That(clip.BlendShapeIndices, Is.EqualTo(new[] { 2, 3, 4 }));

                var derivation = Hidano.FacialControl.Timeline.Domain.Services.TimelineChannelDeriver.Derive(
                    TimelineAssetScanner.Scan(result.Timeline).Tracks, TimelineProfileSource.Resolve(fixture.Profile));
                Assert.That(derivation.InvalidChannelSubIds, Is.Empty);
                var channel = derivation.Channels[0];
                foreach (var candidate in derivation.Channels)
                {
                    if (candidate.ChannelSubId == RecFixtureWriter.ValueProviderSourceId)
                    {
                        channel = candidate;
                    }
                }

                Assert.That(channel.Kind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
                Assert.That(channel.BlendShapeBindings.Count, Is.EqualTo(3));
                Assert.That(channel.BlendShapeBindings[1].Name, Is.EqualTo("JawOpen"));
                Assert.That(channel.BlendShapeBindings[1].RecordedIndex, Is.EqualTo(3));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_RecordingWithoutNames_StoresByIndexWithWarning()
        {
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording
            {
                IncludeValueProvider = true,
                IncludeAnalogSlot = false,
                BlendShapeNames = null,
            });

            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("stored by recorded index"));

                bool success = RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult result);

                Assert.That(success, Is.True);
                FacialValueTrack track = FindValueTrack(result.Timeline, RecFixtureWriter.ValueProviderSourceId);
                Assert.That(track, Is.Not.Null);
                var clip = (FacialValueClip)ToArray(track.GetClips())[0].asset;
                Assert.That(clip.BlendShapeIndices, Is.EqualTo(new[] { 2, 3, 4 }));
                Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { string.Empty, string.Empty, string.Empty }));
            }
            finally
            {
                fixture.Dispose();
            }
        }

        [Test]
        public void TryExportTimelineAsset_InterpolateOption_WritesLinearCurvesInsteadOfSteps()
        {
            ExportFixture fixture = ExportFixture.Create(new RecFixtureWriter.Recording { IncludeValueProvider = true });

            try
            {
                Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                    fixture.RecordingAbsolutePath,
                    fixture.Profile,
                    fixture.TimelinePath,
                    out RecToTimelineExporter.ExportResult held), Is.True);
                AnimationCurve heldCurve = ((FacialValueClip)ToArray(FindValueTrack(held.Timeline, RecFixtureWriter.ValueProviderSourceId).GetClips())[0].asset).Axes[0];
                Assert.That(float.IsPositiveInfinity(heldCurve.keys[0].outTangent), Is.True, "既定は値の保持（階段）");

                Func<string, string, string, string, bool> originalDialog = RecToTimelineExporter.ConfirmOverwriteDialog;
                RecToTimelineExporter.ConfirmOverwriteDialog = (title, message, ok, cancel) => true;
                try
                {
                    Assert.That(RecToTimelineExporter.TryExportTimelineAsset(
                        fixture.RecordingAbsolutePath,
                        fixture.Profile,
                        fixture.TimelinePath,
                        out RecToTimelineExporter.ExportResult interpolated,
                        held.Timeline,
                        options: new RecTimelineExportOptions { InterpolateBetweenFrames = true }), Is.True);
                    AnimationCurve curve = ((FacialValueClip)ToArray(FindValueTrack(interpolated.Timeline, RecFixtureWriter.ValueProviderSourceId).GetClips())[0].asset).Axes[0];
                    foreach (Keyframe key in curve.keys)
                    {
                        Assert.That(float.IsInfinity(key.inTangent) || float.IsInfinity(key.outTangent), Is.False, "補間では接線が有限");
                    }
                }
                finally
                {
                    RecToTimelineExporter.ConfirmOverwriteDialog = originalDialog;
                }
            }
            finally
            {
                fixture.Dispose();
            }
        }

        private static TimelineAsset CreateExistingTimeline(string timelinePath)
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            AssetDatabase.CreateAsset(timeline, timelinePath);

            FacialExpressionTrack track = timeline.CreateTrack<FacialExpressionTrack>(null, "Existing");
            TimelineClip clip = track.CreateClip<FacialExpressionClip>();
            clip.start = 0d;
            clip.duration = 1d;
            ((FacialExpressionClip)clip.asset).ExpressionId = "existing";

            EditorUtility.SetDirty(timeline);
            AssetDatabase.SaveAssetIfDirty(timeline);
            AssetDatabase.Refresh();
            return timeline;
        }

        private static FacialTimelineBakeAsset FindBakeAsset(string timelinePath)
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(timelinePath);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is FacialTimelineBakeAsset bakeAsset)
                {
                    return bakeAsset;
                }
            }

            return null;
        }

        private static T[] ToArray<T>(IEnumerable<T> items)
        {
            var list = new List<T>();
            foreach (T item in items)
            {
                list.Add(item);
            }

            return list.ToArray();
        }

        private const string LeftEyeBonePath = "Armature/Hips/Spine/Head/LeftEye";
        private const string RightEyeBonePath = "Armature/Hips/Spine/Head/RightEye";

        private sealed class ExportFixture : IDisposable
        {
            private readonly string _folderPath;

            private ExportFixture(
                string folderPath,
                FacialCharacterProfileSO profile,
                string timelinePath,
                string recordingAbsolutePath)
            {
                _folderPath = folderPath;
                Profile = profile;
                TimelinePath = timelinePath;
                RecordingAbsolutePath = recordingAbsolutePath;
            }

            public FacialCharacterProfileSO Profile { get; }

            public string TimelinePath { get; }

            public string RecordingAbsolutePath { get; }

            /// <param name="recording">記録内容（null なら既定。目線ボーンのパスは null でなければこのテストのパスにする）。</param>
            public static ExportFixture Create(RecFixtureWriter.Recording recording = null)
            {
                if (recording == null)
                {
                    recording = new RecFixtureWriter.Recording();
                }

                if (recording.LeftEyeBonePath != null)
                {
                    recording.LeftEyeBonePath = LeftEyeBonePath;
                    recording.RightEyeBonePath = RightEyeBonePath;
                }

                string folderName = "RecToTimelineExportWorkflowTests_" + Guid.NewGuid().ToString("N");
                string folderPath = "Assets/" + folderName;
                AssetDatabase.CreateFolder("Assets", folderName);

                string profilePath = folderPath + "/Profile.asset";
                string timelinePath = folderPath + "/ExportedTimeline.playable";
                string recordingPath = folderPath + "/recording.fcrec";

                var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
                profile.SchemaVersion = "1.0.0";
                profile.Layers.Add(new LayerDefinitionSerializable
                {
                    name = "emotion",
                    priority = 0,
                    exclusionMode = ExclusionMode.LastWins,
                    inputSources = new List<InputSourceDeclarationSerializable>
                    {
                        new InputSourceDeclarationSerializable { id = RecFixtureWriter.AnalogSlotId },
                        new InputSourceDeclarationSerializable { id = RecFixtureWriter.TriggerSourceId },
                    },
                });
                profile.Layers.Add(new LayerDefinitionSerializable
                {
                    name = "face",
                    priority = 1,
                    exclusionMode = ExclusionMode.LastWins,
                    inputSources = new List<InputSourceDeclarationSerializable>
                    {
                        new InputSourceDeclarationSerializable { id = RecFixtureWriter.ValueProviderSourceId },
                    },
                });
                profile.Expressions.Add(new ExpressionSerializable
                {
                    id = "smile",
                    name = "Smile",
                    layer = "emotion",
                    transitionDuration = 0.1f,
                    blendShapeValues = new List<BlendShapeMappingSerializable>
                    {
                        new BlendShapeMappingSerializable
                        {
                            name = "Smile",
                            value = 1f,
                        },
                    },
                });

                // 目線の入力源 id の slug（osc）は binding の gaze 宣言から決まる。
                RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
                AssetDatabase.CreateAsset(profile, profilePath);

                RecFixtureWriter.Write(recordingPath, recording);
                AssetDatabase.Refresh();

                return new ExportFixture(
                    folderPath,
                    profile,
                    timelinePath,
                    Path.GetFullPath(recordingPath));
            }

            public void Dispose()
            {
                AssetDatabase.DeleteAsset(_folderPath);
                AssetDatabase.Refresh();
            }
        }
    }
}
