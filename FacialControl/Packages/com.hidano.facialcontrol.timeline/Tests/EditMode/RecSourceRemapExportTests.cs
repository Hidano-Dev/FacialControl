using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Adapters.Scanning;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Domain.Services;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    /// <summary>
    /// 送信側（iFacialMocap + UDP リップシンク + キーボード）で録った REC v2 を、OSC 受信だけのキャラの Profile へ対応表で付け替えて Export する（HID-412）。
    /// </summary>
    [MediumTest]
    public sealed class RecSourceRemapExportTests : SizedTestFixture
    {
        private const string ReceiverId = "osc-receiver";

        private string _folderPath;
        private RecTimelineExportWindow _window;

        [SetUp]
        public void SetUp()
        {
            string folderName = "RecSourceRemapExportTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folderName);
            _folderPath = "Assets/" + folderName;
        }

        [TearDown]
        public void TearDown()
        {
            if (_window != null)
            {
                UnityEngine.Object.DestroyImmediate(_window);
                _window = null;
            }

            if (!string.IsNullOrEmpty(_folderPath) && AssetDatabase.IsValidFolder(_folderPath))
            {
                AssetDatabase.DeleteAsset(_folderPath);
            }

            _folderPath = null;
        }

        [Test]
        public void TryExportTimelineAsset_SenderRecWithRemapToReceiver_TracksTargetReceiverSourceAndLayer()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();

            bool success = RecToTimelineExporter.TryExportTimelineAsset(
                recordingPath,
                profile,
                _folderPath + "/Exported.playable",
                out RecToTimelineExporter.ExportResult result,
                sourceRemap: CreateReceiverRemap());

            Assert.That(success, Is.True);
            Assert.That(ValueTrackIds(result.Timeline), Is.EqualTo(new[] { ReceiverId }), "ifm だけを osc-receiver へ付け替え、ほかは除外");
            Assert.That(LayerWeightTrackNames(result.Timeline), Is.EqualTo(new[] { ReceiverId }));

            FacialValueTrack valueTrack = FindValueTrack(result.Timeline, ReceiverId);
            Assert.That(valueTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
            var clip = (FacialValueClip)First(valueTrack.GetClips()).asset;
            Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { "eyeBlinkLeft", "jawOpen" }), "BlendShape は名前で対応付く");

            TimelineDerivation derivation = TimelineChannelDeriver.Derive(
                TimelineAssetScanner.Scan(result.Timeline).Tracks, TimelineProfileSource.Resolve(profile));
            Assert.That(derivation.InvalidChannelSubIds, Is.Empty);
        }

        [Test]
        public void TryExportTimelineAsset_IdentityRemapOnReceiver_WarnsUnresolvedSourcesAndLayers()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            LogAssert.Expect(LogType.Warning, new Regex(@"\[RecToTimelineExporter\].*does not play back(.|\n)*'ifm'(.|\n)*'lipsync'"));

            bool success = RecToTimelineExporter.TryExportTimelineAsset(
                recordingPath,
                profile,
                _folderPath + "/Exported.playable",
                out RecToTimelineExporter.ExportResult result,
                sourceRemap: RecSourceRemap.Identity);

            Assert.That(success, Is.True, "未対応があっても書き出しは続ける（Console と Export ウィンドウで示す）");
            Assert.That(ValueTrackIds(result.Timeline), Does.Contain("ifm"));
        }

        [Test]
        public void TryExportTimelineAsset_RemapWithCollision_FailsWithoutCreatingAsset()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            string outputPath = _folderPath + "/Exported.playable";
            var remap = new RecSourceRemap(
                new[] { Pair("ifm", ReceiverId), Pair("udp-lipsync", ReceiverId) },
                null);
            LogAssert.Expect(LogType.Error, new Regex(@"\[RecToTimelineExporter\].*collisions"));

            bool success = RecToTimelineExporter.TryExportTimelineAsset(
                recordingPath,
                profile,
                outputPath,
                out RecToTimelineExporter.ExportResult result,
                sourceRemap: remap);

            Assert.That(success, Is.False);
            Assert.That(result.Success, Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<TimelineAsset>(outputPath), Is.Null);
        }

        [Test]
        public void ExportTo_WindowRemapChoices_ListsUnresolvedThenExportsToReceiver()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);

            _window.RefreshDetections();

            Assert.That(_window.RemapReport, Is.Not.Null);
            Assert.That(_window.RemapProblemText, Does.Contain("'ifm'").And.Contain("'udp-lipsync'").And.Contain("'keyboard'").And.Contain("'lipsync'"),
                "既定（そのまま）では対象 Profile に無い入力源・レイヤーを Export 前に示す");

            _window.SetRemapChoice(false, "ifm", ReceiverId);
            _window.SetRemapChoice(false, "udp-lipsync", null);
            _window.SetRemapChoice(false, "keyboard", null);
            _window.SetRemapChoice(false, RecFixtureWriter.GazeSourceId, null);
            _window.SetRemapChoice(true, "lipsync", ReceiverId);

            Assert.That(_window.RemapProblemText, Is.Empty);
            Assert.That(_window.ExportTo(_folderPath + "/Window.playable"), Is.True);
            var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(_folderPath + "/Window.playable");
            Assert.That(ValueTrackIds(timeline), Is.EqualTo(new[] { ReceiverId }));
            Assert.That(LayerWeightTrackNames(timeline), Is.EqualTo(new[] { ReceiverId }));
        }

        [Test]
        public void BuildSourceRemap_CustomGazeIdOutsideLayerDeclarations_IsKeptAndUnchecked()
        {
            // 目線は AdapterBinding が registry に直接登録するため（例: osc:gaze）、
            // レイヤーの inputSources に無い id へも付け替えられる。
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();

            _window.SetRemapChoice(false, RecFixtureWriter.GazeSourceId, "other:gaze");
            _window.RefreshDetections();

            Assert.That(_window.BuildSourceRemap().TryMapSource(RecFixtureWriter.GazeSourceId, out string target), Is.True);
            Assert.That(target, Is.EqualTo("other:gaze"), "読み込み直しても直接入力した対応先を残す");
            RecRemapSourceEntry entry = default;
            foreach (RecRemapSourceEntry candidate in _window.RemapReport.Sources)
            {
                if (candidate.RecordedId == RecFixtureWriter.GazeSourceId)
                {
                    entry = candidate;
                }
            }

            Assert.That(entry.Status, Is.EqualTo(RecRemapStatus.Unchecked));
        }

        [Test]
        public void ExportTo_RecChangedAfterLoading_RefusesUntilReloadAndThenResetsChoices()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();
            _window.SetRemapChoice(false, "ifm", null);

            // 別の内容の REC を同じパスへ書き直す（長さを変えて識別子を確実に変える）。
            WriteSenderRecording(durationSeconds: 2.0d);
            File.SetLastWriteTimeUtc(recordingPath, DateTime.UtcNow.AddMinutes(1));

            Assert.That(_window.ExportTo(_folderPath + "/Window.playable"), Is.False, "読み込み時と違う REC には選択を当てない");
            Assert.That(_window.StatusText, Does.Contain("Reload Sources"));

            _window.RefreshDetections();

            Assert.That(_window.BuildSourceRemap().IsIdentity, Is.True, "REC が変わったら前の REC の選択（除外を含む）を引き継がない");
        }

        [Test]
        public void RefreshDetections_ProfileChanged_ResetsChoices()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();
            _window.SetRemapChoice(false, "ifm", null);

            _window.SetInputs(recordingPath, null);
            _window.RefreshDetections();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();

            Assert.That(_window.BuildSourceRemap().IsIdentity, Is.True, "Profile を外した間の見えない選択を持ち越さない");
        }

        [Test]
        public void ExportTo_InvalidCustomSourceId_ShowsProblemAndRefusesExport()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();

            _window.SetRemapChoice(false, "ifm", "osc receiver!");

            Assert.That(_window.RemapReport.HasErrors, Is.True);
            Assert.That(_window.RemapProblemText, Does.Contain("'osc receiver!'"));
            Assert.That(_window.ExportTo(_folderPath + "/Window.playable"), Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<TimelineAsset>(_folderPath + "/Window.playable"), Is.Null);
        }

        [Test]
        public void ExportTo_ExcludedTriggerOutputSource_ListsItAsValueSourceAndExportsNoTrackForIt()
        {
            // v2 は表情トリガーの操作ではなく入力源の出力を記録するので、トリガーの入力源も値の入力源として並び、
            // 除外するとその値トラックを書き出さない（表情 Clip は作らない。HID-583）。
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();

            RecRemapSourceEntry keyboard = default;
            foreach (RecRemapSourceEntry entry in _window.RemapReport.Sources)
            {
                if (entry.RecordedId == "keyboard")
                {
                    keyboard = entry;
                }
            }

            Assert.That(keyboard.RecordedId, Is.EqualTo("keyboard"));
            Assert.That(keyboard.TriggerCount, Is.EqualTo(0), "操作は記録しない");

            _window.SetRemapChoice(false, "ifm", ReceiverId);
            _window.SetRemapChoice(false, "udp-lipsync", null);
            _window.SetRemapChoice(false, "keyboard", null);
            _window.SetRemapChoice(true, "lipsync", ReceiverId);

            Assert.That(_window.ExportTo(_folderPath + "/Window.playable"), Is.True);
            var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(_folderPath + "/Window.playable");
            Assert.That(ValueTrackIds(timeline), Does.Not.Contain("keyboard"));
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                Assert.That(track, Is.Not.InstanceOf<FacialExpressionTrack>());
            }
        }

        [Test]
        public void ExportTo_WindowRemapCollision_RefusesExport()
        {
            FacialCharacterProfileSO profile = CreateReceiverProfile();
            string recordingPath = WriteSenderRecording();
            _window = ScriptableObject.CreateInstance<RecTimelineExportWindow>();
            _window.EnsureBuilt();
            _window.SetInputs(recordingPath, profile);
            _window.RefreshDetections();

            _window.SetRemapChoice(false, "ifm", ReceiverId);
            _window.SetRemapChoice(false, "udp-lipsync", ReceiverId);

            Assert.That(_window.RemapReport.HasCollisions, Is.True);
            Assert.That(_window.ExportTo(_folderPath + "/Window.playable"), Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<TimelineAsset>(_folderPath + "/Window.playable"), Is.Null);
        }

        private static RecSourceRemap CreateReceiverRemap()
        {
            return new RecSourceRemap(
                new[] { Pair("ifm", ReceiverId), Pair("udp-lipsync", null), Pair("keyboard", null), Pair(RecFixtureWriter.GazeSourceId, null) },
                new[] { Pair("lipsync", ReceiverId) });
        }

        /// <summary>OSC 受信だけのキャラ: レイヤーも入力源も <c>osc-receiver</c> だけ（目線は binding の gaze 宣言）。</summary>
        private FacialCharacterProfileSO CreateReceiverProfile()
        {
            var profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            profile.SchemaVersion = "1.0.0";
            var layer = new LayerDefinitionSerializable
            {
                name = ReceiverId,
                priority = 0,
                exclusionMode = ExclusionMode.Blend,
            };
            layer.inputSources.Add(new InputSourceDeclarationSerializable { id = ReceiverId });
            profile.Layers.Add(layer);
            profile.Expressions.Add(new ExpressionSerializable
            {
                id = "smile",
                name = "Smile",
                layer = ReceiverId,
                transitionDuration = 0.1f,
                blendShapeValues = new List<BlendShapeMappingSerializable>
                {
                    new BlendShapeMappingSerializable { name = "jawOpen", value = 1f },
                },
            });
            RecFixtureWriter.AddAdapterBinding(profile, new FakeAnalogAdapterBinding());
            AssetDatabase.CreateAsset(profile, _folderPath + "/ReceiverProfile.asset");
            return profile;
        }

        /// <summary>
        /// 送信側の REC v2: レイヤー lipsync に値提供型 ifm（eyeBlinkLeft / jawOpen）・udp-lipsync（jawOpen）・
        /// 表情トリガー keyboard の出力（0.1〜0.6 秒 jawOpen = 1）、目線 channel gaze、レイヤー lipsync の weight（0.3 秒から 0）。
        /// </summary>
        private string WriteSenderRecording(string fileName = "sender.fcrec", double durationSeconds = 1.0d)
        {
            const float dt = 1f / 64f;
            var names = new[] { "eyeBlinkLeft", "jawOpen" };
            var snapshot = new DownstreamConfigSnapshot(
                names,
                new float[names.Length],
                new[] { new LayerConfigSnapshot("lipsync", 0, ExclusionMode.Blend) },
                new[] { new ExpressionConfigSnapshot("smile", "lipsync", LayerOverrideMask.None, null) },
                new[] { new GazeChannelConfigSnapshot(RecFixtureWriter.GazeChannelId, 15f, 12f, 30f, 25f, null) });

            byte[] bytes = RecFixtureWriter.Build(snapshot, "Armature/Head/LeftEye", "Armature/Head/RightEye", visit =>
            {
                var frame = new SourceOutputFrame(1, 3, names.Length, new[] { "smile" });
                frame.SetGazeLayout(new[] { RecFixtureWriter.GazeChannelId, RecFixtureWriter.GazeChannelId }, new[] { true, false });
                int frameCount = (int)Math.Round(durationSeconds / dt);
                double time = 0d;
                for (int n = 0; n < frameCount; n++)
                {
                    frame.BeginRestoredFrame(n, dt);
                    frame.SetLayerState(0, time >= 0.3d ? 0f : 1f, true);
                    bool late = time >= 0.5d;
                    frame.RestoreSlot(0, 0, "ifm", InputSourceType.ValueProvider, true,
                        late ? new[] { 0.6f, 0.7f } : new[] { 0.1f, 0.2f }, new[] { true, true }, false, default);
                    frame.RestoreSlot(0, 1, "udp-lipsync", InputSourceType.ValueProvider, true,
                        new[] { 0f, 0.3f }, new[] { false, true }, false, default);
                    bool on = time >= 0.1d && time < 0.6d;
                    frame.RestoreSlot(0, 2, "keyboard", InputSourceType.ExpressionTrigger, true,
                        new[] { 0f, on ? 1f : 0f }, new[] { false, on }, false, default);
                    frame.CaptureGaze(0, true, 0.1f, 0.2f);
                    frame.CaptureGaze(1, true, 0.1f, 0.2f);
                    visit(frame);
                    time += dt;
                }
            });

            string path = _folderPath + "/" + fileName;
            File.WriteAllBytes(path, bytes);
            return Path.GetFullPath(path);
        }

        private static string[] ValueTrackIds(TimelineAsset timeline)
        {
            var ids = new List<string>();
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialValueTrack valueTrack)
                {
                    ids.Add(valueTrack.ChannelSubId);
                }
            }

            ids.Sort(StringComparer.Ordinal);
            return ids.ToArray();
        }

        private static string[] LayerWeightTrackNames(TimelineAsset timeline)
        {
            var names = new List<string>();
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialLayerWeightTrack weightTrack)
                {
                    names.Add(weightTrack.LayerName);
                }
            }

            names.Sort(StringComparer.Ordinal);
            return names.ToArray();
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

            Assert.Fail($"No value track '{channelSubId}'.");
            return null;
        }

        private static TimelineClip First(IEnumerable<TimelineClip> clips)
        {
            foreach (TimelineClip clip in clips)
            {
                return clip;
            }

            Assert.Fail("Track has no clip.");
            return null;
        }

        private static KeyValuePair<string, string> Pair(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }
    }
}
