using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Domain.Services;
using Hidano.FacialControl.Timeline.Playables;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.Timeline;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    [SmallTest]
    public sealed class RecToTimelineExporterTests : SizedTestFixture
    {
        [Test]
        public void RecEventSequenceAdapter_ValueProviderConvertedAndExpressionKindsCounted_ExistingEventsPreserved()
        {
            var timeline = new RecTimeline(
                RecBaselineState.Empty,
                new[]
                {
                    RecEvent.CreateTriggerOn(0.10d, 0, 0),
                    RecEvent.CreateValueProviderSample(0.20d, 1, RecValueProviderFlags.None, 0, 0),
                    RecEvent.CreateExpressionActivate(0.30d, 0, 1),
                    RecEvent.CreateAnalogSample(0.40d, 1, 2),
                    RecEvent.CreateExpressionDeactivate(0.50d, 0, 1),
                    RecEvent.CreateTriggerOff(0.60d, 0, 0),
                },
                new[] { "input:trigger", "value:provider" },
                new[] { "smile", "blink" },
                1.0d,
                new IReadOnlyList<float>[]
                {
                    Array.Empty<float>(),
                    Array.Empty<float>(),
                    Array.Empty<float>(),
                    new[] { 0.25f, -0.25f },
                    Array.Empty<float>(),
                    Array.Empty<float>(),
                });

            var sequence = new RecEventSequenceAdapter(timeline);

            Assert.That(sequence.Count, Is.EqualTo(4));
            Assert.That(sequence[0].Kind, Is.EqualTo(RecordedEventKind.TriggerOn));
            Assert.That(sequence[1].Kind, Is.EqualTo(RecordedEventKind.ValueProviderSample), "kind 7 は値提供型の記録として残す");
            Assert.That(sequence[1].SourceId, Is.EqualTo("value:provider"));
            Assert.That(sequence[1].IsValid, Is.False);
            Assert.That(sequence[2].Kind, Is.EqualTo(RecordedEventKind.AnalogValue));
            Assert.That(sequence[2].SourceId, Is.EqualTo("value:provider"));
            Assert.That(sequence[3].Kind, Is.EqualTo(RecordedEventKind.TriggerOff));
            Assert.That(sequence[3].ExpressionId, Is.EqualTo("smile"));
            Assert.That(sequence.SkippedExpressionEventCount, Is.EqualTo(2), "kind 9 / 10 は読み捨てて件数を数える");
        }

        [Test]
        public void RecEventSequenceAdapter_ValueProviderBaselineAndSamples_ConvertsWithMaskValuesAndValidity()
        {
            var baseline = new RecBaselineState(
                null,
                null,
                new[] { new RecBaselineState.ValueProviderEntry("ifm", true, new byte[] { 0b0000_0011 }, new[] { 0.1f, 0.2f }) },
                null);
            var timeline = new RecTimeline(
                baseline,
                new[]
                {
                    RecEvent.CreateValueProviderSample(
                        0.5d, 0, RecValueProviderFlags.IsValid | RecValueProviderFlags.HasValues, 2, 0),
                    RecEvent.CreateValueProviderSample(
                        0.6d, 0, RecValueProviderFlags.IsValid | RecValueProviderFlags.HasMask | RecValueProviderFlags.HasValues, 1, 1),
                    RecEvent.CreateValueProviderSample(0.7d, 0, RecValueProviderFlags.None, 0, 0),
                },
                new[] { "ifm" },
                Array.Empty<string>(),
                1.0d,
                new IReadOnlyList<float>[] { new[] { 0.3f, 0.4f }, new[] { 0.9f }, Array.Empty<float>() },
                new IReadOnlyList<byte>[] { Array.Empty<byte>(), new byte[] { 0b0000_0100 }, Array.Empty<byte>() });

            var sequence = new RecEventSequenceAdapter(timeline);

            Assert.That(sequence.Count, Is.EqualTo(4), "基準 1 件 + 時刻付き 3 件");
            Assert.That(sequence[0].TimeSeconds, Is.EqualTo(0d), "基準（kind 8）は t=0 の状態");
            Assert.That(sequence[0].IsValid, Is.True);
            Assert.That(sequence[0].MaskBytes, Is.EqualTo(new byte[] { 0b0000_0011 }));
            Assert.That(sequence[0].Axes, Is.EqualTo(new[] { 0.1f, 0.2f }));
            Assert.That(sequence[1].TimeSeconds, Is.EqualTo(0.5d));
            Assert.That(sequence[1].MaskBytes, Is.Empty, "mask を載せないレコードは空（従来の mask を使う）");
            Assert.That(sequence[1].Axes, Is.EqualTo(new[] { 0.3f, 0.4f }));
            Assert.That(sequence[2].MaskBytes, Is.EqualTo(new byte[] { 0b0000_0100 }));
            Assert.That(sequence[2].Axes, Is.EqualTo(new[] { 0.9f }));
            Assert.That(sequence[3].IsValid, Is.False);
            Assert.That(sequence[3].Axes, Is.Empty);
        }

        // ================================================================
        // 録画開始時の基準（kind 5 / 6）と trigger の入力源（HID-298）
        // ================================================================

        [Test]
        public void RecEventSequenceAdapter_BaselineTriggersAndAnalogs_PlacedAtTimeZeroBeforeRecords()
        {
            var sequence = new RecEventSequenceAdapter(CreateBaselineRecording());

            Assert.That(sequence.Count, Is.EqualTo(7), "基準の trigger 2 件 + 基準の Analog 1 件 + 時刻付き 4 件");
            AssertBaselineTriggerOn(sequence[0], "smile");
            AssertBaselineTriggerOn(sequence[1], "angry");
            Assert.That(sequence[2].Kind, Is.EqualTo(RecordedEventKind.AnalogValue));
            Assert.That(sequence[2].TimeSeconds, Is.EqualTo(0d), "基準（kind 6）は t=0 のサンプル");
            Assert.That(sequence[2].SourceId, Is.EqualTo("analog:lt"));
            Assert.That(sequence[2].Axes, Is.EqualTo(new[] { 0.4f }));
            Assert.That(sequence[3].Kind, Is.EqualTo(RecordedEventKind.TriggerOff));
            Assert.That(sequence[3].ExpressionId, Is.EqualTo("angry"));
            Assert.That(sequence[3].SourceId, Is.EqualTo("input:trigger"), "TriggerOn / Off の入力源を捨てない");
            Assert.That(sequence[3].IsBaseline, Is.False);
        }

        [Test]
        public void CreateTimelineAsset_BaselineTriggerStack_ExportsStartsActiveClipsAtZeroInStackOrder()
        {
            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    new RecEventSequenceAdapter(CreateBaselineRecording()), CreateProfile());

                var rootTrack = FindTrack<FacialExpressionTrack>(timeline, "emotion");
                Assert.That(rootTrack, Is.Not.Null);
                TimelineClip[] rootClips = ToArray(rootTrack.GetClips());
                Assert.That(rootClips, Has.Length.EqualTo(2));
                AssertClip(rootClips[0], "smile", 0d, 0.80d);
                Assert.That(((FacialExpressionClip)rootClips[0].asset).StartsActive, Is.True, "録画開始時に押されていた表情は先頭から遷移なしで有効");
                AssertClip(rootClips[1], "smile", 1.20d, 2.0d);
                Assert.That(((FacialExpressionClip)rootClips[1].asset).StartsActive, Is.False, "録画中に押した表情は通常どおり遷移する");

                TrackAsset[] childTracks = ToArray(rootTrack.GetChildTracks());
                Assert.That(childTracks, Has.Length.EqualTo(1));
                TimelineClip[] childClips = ToArray(childTracks[0].GetClips());
                Assert.That(childClips, Has.Length.EqualTo(1));
                AssertClip(childClips[0], "angry", 0d, 0.30d);
                Assert.That(((FacialExpressionClip)childClips[0].asset).StartsActive, Is.True);

                // 先に終わる angry（スタックの上）が下の smile より前に集められると、Bake で復元するスタックの順が逆になる。
                TimelineStateEvent[] events = TimelineStateEventCollector.Collect(rootTrack);
                Assert.That(events[0].ExpressionId, Is.EqualTo("smile"));
                Assert.That(events[0].StartsActive, Is.True);
                Assert.That(events[1].ExpressionId, Is.EqualTo("angry"));
                Assert.That(events[1].StartsActive, Is.True);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_BaselineAnalog_HoldsBaselineValueUntilFirstSample()
        {
            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    new RecEventSequenceAdapter(CreateBaselineRecording()), CreateProfile());

                var track = FindTrack<FacialValueTrack>(timeline, "analog:lt");
                Assert.That(track, Is.Not.Null);
                TimelineClip clip = ToArray(track.GetClips())[0];
                Assert.That(clip.start, Is.EqualTo(0d));
                AnimationCurve curve = ((FacialValueClip)clip.asset).Axes[0];
                AssertCurve(curve, (0f, 0.4f), (0.49f, 0.4f), (0.5f, 0.9f), (1.5f, 0.9f));
                Assert.That(curve.keys[0].time, Is.EqualTo(0f));
                Assert.That(curve.keys[0].value, Is.EqualTo(0.4f).Within(1e-6f), "基準の値が 0 のキーを置き換える（最初のサンプルまで 0 にしない）");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_TriggersFromMultipleSourcesOnSameLayer_WarnsOnceThatStacksAreMerged()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "smile", sourceId: "pad:a"),
                    new RecordedEvent(0.20d, RecordedEventKind.TriggerOn, expressionId: "angry", sourceId: "pad:b"),
                    new RecordedEvent(0.30d, RecordedEventKind.TriggerOff, expressionId: "angry", sourceId: "pad:b"),
                    new RecordedEvent(0.40d, RecordedEventKind.TriggerOn, expressionId: "angry", sourceId: "pad:b"),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(
                    LogType.Warning,
                    new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\].*multiple input sources: emotion \(pad:a, pad:b\)"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        // ================================================================
        // 表情を置くレイヤー = 録画時に表情が出たレイヤー（HID-296）
        // ================================================================

        [Test]
        public void CreateTimelineAsset_ExpressionLayerDeclaresSource_ExportsToExpressionLayer()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "pad:a"),
                    new RecordedEvent(0.40d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "pad:a"),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateTwoLayerProfile(new[] { "pad:a" }, new[] { "pad:a" }));

                Assert.That(FindTrack<FacialExpressionTrack>(timeline, "emotion"), Is.Null, "宣言している別レイヤーへは複製しない");
                TimelineClip[] clips = ToArray(FindTrack<FacialExpressionTrack>(timeline, "face").GetClips());
                Assert.That(clips, Has.Length.EqualTo(1));
                AssertClip(clips[0], "wink", 0.10d, 0.40d);
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ExpressionLayerDoesNotDeclareSource_ExportsToDeclaringLayerWithWarning()
        {
            // 録画時は Expression.Layer（face）に子スタックが無く、入力源を宣言している emotion の子スタックへ積まれる（HID-418）。
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "smile", sourceId: "pad:a"),
                    new RecordedEvent(0.20d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "pad:a"),
                    new RecordedEvent(0.40d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "pad:a"),
                    new RecordedEvent(0.50d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "pad:a"),
                    new RecordedEvent(0.60d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "pad:a"),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(
                    LogType.Warning,
                    new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\] Expression 'wink' is exported to the layers that declare input source 'pad:a' \(emotion\)"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateTwoLayerProfile(new[] { "pad:a" }, Array.Empty<string>()));

                LogAssert.NoUnexpectedReceived();
                Assert.That(FindTrack<FacialExpressionTrack>(timeline, "face"), Is.Null);
                var emotion = FindTrack<FacialExpressionTrack>(timeline, "emotion");
                var ids = new List<string>();
                CollectExpressionIds(emotion, ids);
                Assert.That(ids, Is.EquivalentTo(new[] { "smile", "wink", "wink" }), "wink も emotion のスタックで smile と切り替わる");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ExpressionMissingButSourceDeclaredOnTwoLayers_ExportsToEachDeclaringLayer()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "ghost", sourceId: "pad:a"),
                    new RecordedEvent(0.30d, RecordedEventKind.TriggerOff, expressionId: "ghost", sourceId: "pad:a"),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(
                    LogType.Warning,
                    new System.Text.RegularExpressions.Regex(@"Expression 'ghost' is exported to the layers that declare input source 'pad:a' \(emotion, face\) because it is missing from the profile"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateTwoLayerProfile(new[] { "pad:a" }, new[] { "pad:a" }));

                LogAssert.NoUnexpectedReceived();
                AssertClip(ToArray(FindTrack<FacialExpressionTrack>(timeline, "emotion").GetClips())[0], "ghost", 0.10d, 0.30d);
                AssertClip(ToArray(FindTrack<FacialExpressionTrack>(timeline, "face").GetClips())[0], "ghost", 0.10d, 0.30d);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_SourceDeclaredNowhere_KeepsExpressionLayer()
        {
            // 記録の入力源 id を宣言しているレイヤーが無いときは録画時の振り分けが分からないので、従来どおり Expression.Layer。
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "other:x"),
                    new RecordedEvent(0.30d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "other:x"),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateTwoLayerProfile(new[] { "pad:a" }, Array.Empty<string>()));

                LogAssert.NoUnexpectedReceived();
                Assert.That(FindTrack<FacialExpressionTrack>(timeline, "emotion"), Is.Null);
                AssertClip(ToArray(FindTrack<FacialExpressionTrack>(timeline, "face").GetClips())[0], "wink", 0.10d, 0.30d);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_SameExpressionFromTwoSourcesOnDifferentLayers_PairsOffWithSameSource()
        {
            // key:b は emotion だけ、pad:a は face だけが宣言する。key:b の wink は emotion、pad:a の wink は face に出る。
            // 押した期間が重なっても、Off は同じ入力源の On と組にする（録画時は入力源ごとに別のスタック）。
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "key:b"),
                    new RecordedEvent(0.20d, RecordedEventKind.TriggerOn, expressionId: "wink", sourceId: "pad:a"),
                    new RecordedEvent(0.30d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "key:b"),
                    new RecordedEvent(0.50d, RecordedEventKind.TriggerOff, expressionId: "wink", sourceId: "pad:a"),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(
                    LogType.Warning,
                    new System.Text.RegularExpressions.Regex(@"Expression 'wink' is exported to the layers that declare input source 'key:b' \(emotion\)"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateTwoLayerProfile(new[] { "key:b" }, new[] { "pad:a" }));

                LogAssert.NoUnexpectedReceived();
                AssertClip(ToArray(FindTrack<FacialExpressionTrack>(timeline, "emotion").GetClips())[0], "wink", 0.10d, 0.30d);
                AssertClip(ToArray(FindTrack<FacialExpressionTrack>(timeline, "face").GetClips())[0], "wink", 0.20d, 0.50d);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        /// <summary>emotion（smile）と face（wink）の 2 レイヤー。各レイヤーの inputSources に宣言する id を渡す。</summary>
        private static FacialProfile CreateTwoLayerProfile(string[] emotionSources, string[] faceSources)
        {
            return new FacialProfile(
                "1.0.0",
                layers: new[]
                {
                    new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                    new LayerDefinition("face", 1, ExclusionMode.LastWins),
                },
                expressions: new[]
                {
                    new Expression("smile", "Smile", "emotion"),
                    new Expression("wink", "Wink", "face"),
                },
                layerInputSources: new[] { ToDeclarations(emotionSources), ToDeclarations(faceSources) });
        }

        private static InputSourceDeclaration[] ToDeclarations(string[] ids)
        {
            var declarations = new InputSourceDeclaration[ids.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                declarations[i] = new InputSourceDeclaration(ids[i], null);
            }

            return declarations;
        }

        private static void CollectExpressionIds(TrackAsset track, List<string> ids)
        {
            foreach (TimelineClip clip in track.GetClips())
            {
                ids.Add(((FacialExpressionClip)clip.asset).ExpressionId);
            }

            foreach (TrackAsset child in track.GetChildTracks())
            {
                CollectExpressionIds(child, ids);
            }
        }

        /// <summary>
        /// 録画開始時に smile → angry のスタック（angry が上）と lt = 0.4 があり、angry を 0.3 s、smile を 0.8 s で離し、
        /// 1.2 s に smile を押し直す記録。
        /// </summary>
        [Test]
        public void CreateTimelineAsset_ExpressionHeldToRecordingEnd_ExportsEndsActiveClipAndHeldOff()
        {
            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    new RecEventSequenceAdapter(CreateBaselineRecording()), CreateProfile());

                var rootTrack = FindTrack<FacialExpressionTrack>(timeline, "emotion");
                TimelineClip[] rootClips = ToArray(rootTrack.GetClips());
                Assert.That(((FacialExpressionClip)rootClips[0].asset).EndsActive, Is.False, "記録の途中（0.80 s）で離した表情");
                AssertClip(rootClips[1], "smile", 1.20d, 2.0d);
                Assert.That(((FacialExpressionClip)rootClips[1].asset).EndsActive, Is.True, "記録の終わりまで押していた表情は、終わりで離さない");

                TimelineStateEvent[] events = TimelineStateEventCollector.Collect(rootTrack);
                TimelineStateEvent last = events[events.Length - 1];
                Assert.That(last.IsOff, Is.True);
                Assert.That(last.TimeSeconds, Is.EqualTo(2.0d).Within(1e-9d));
                Assert.That(last.IsHeldToEnd, Is.True, "Play では発火しない Off");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        private static RecTimeline CreateBaselineRecording()
        {
            var baseline = new RecBaselineState(
                new[] { new RecBaselineState.TriggerEntry("input:trigger", new[] { "smile", "angry" }) },
                new[] { new RecBaselineState.AnalogEntry("analog:lt", new[] { 0.4f }) });
            return new RecTimeline(
                baseline,
                new[]
                {
                    RecEvent.CreateTriggerOff(0.30d, 0, 1),
                    RecEvent.CreateAnalogSample(0.50d, 1, 1),
                    RecEvent.CreateTriggerOff(0.80d, 0, 0),
                    RecEvent.CreateTriggerOn(1.20d, 0, 0),
                },
                new[] { "input:trigger", "analog:lt" },
                new[] { "smile", "angry" },
                2.0d,
                new IReadOnlyList<float>[]
                {
                    Array.Empty<float>(),
                    new[] { 0.9f },
                    Array.Empty<float>(),
                    Array.Empty<float>(),
                });
        }

        private static void AssertBaselineTriggerOn(RecordedEvent evt, string expressionId)
        {
            Assert.That(evt.Kind, Is.EqualTo(RecordedEventKind.TriggerOn));
            Assert.That(evt.TimeSeconds, Is.EqualTo(0d), "基準（kind 5）は t=0 の TriggerOn");
            Assert.That(evt.ExpressionId, Is.EqualTo(expressionId));
            Assert.That(evt.SourceId, Is.EqualTo("input:trigger"));
            Assert.That(evt.IsBaseline, Is.True);
        }

        // ================================================================
        // 値提供型トラック
        // ================================================================

        [Test]
        public void CreateTimelineAsset_ValueProvider_BuildsStepCurvesFromBaselineWithMaskAndValidity()
        {
            var sequence = new FakeRecordedEventSequence(
                2.0d,
                new[]
                {
                    // 基準: index 0 / 1 が寄与、有効。
                    RecordedEvent.CreateValueProviderSample(0d, "ifm", true, new byte[] { 0b0000_0011 }, new[] { 0.1f, 0.2f }),
                    // 値だけ更新。
                    RecordedEvent.CreateValueProviderSample(0.5d, "ifm", true, null, new[] { 0.3f, 0.4f }),
                    // mask を index 2 だけに変更（index 0 / 1 の値は 0 にクリア）。
                    RecordedEvent.CreateValueProviderSample(1.0d, "ifm", true, new byte[] { 0b0000_0100 }, new[] { 0.9f }),
                    // 無効化（mask / 値は保持）。
                    RecordedEvent.CreateValueProviderSample(1.5d, "ifm", false, null, null),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                var track = FindTrack<FacialValueTrack>(timeline, "ifm");
                Assert.That(track, Is.Not.Null);
                Assert.That(track.ChannelKind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
                Assert.That(track.ChannelSubId, Is.EqualTo("ifm"));

                TimelineClip clip = ToArray(track.GetClips())[0];
                Assert.That(clip.start, Is.EqualTo(0d), "基準があれば t=0 から");
                Assert.That(clip.end, Is.EqualTo(2.0d).Within(1e-9d));

                var valueClip = (FacialValueClip)clip.asset;
                Assert.That(valueClip.BlendShapeIndices, Is.EqualTo(new[] { 0, 1, 2 }), "寄与したことのある index だけを軸にする");
                Assert.That(valueClip.BlendShapeNames, Is.EqualTo(new[] { string.Empty, string.Empty, string.Empty }), "名前列なしは index 保存");

                AssertCurve(valueClip.Axes[0], (0.25f, 0.1f), (0.75f, 0.3f), (1.25f, 0f));
                AssertCurve(valueClip.Axes[2], (0.25f, 0f), (1.0f, 0.9f), (1.75f, 0.9f));
                AssertCurve(valueClip.Contributes[0], (0.99f, 1f), (1.0f, 0f));
                AssertCurve(valueClip.Contributes[2], (0.99f, 0f), (1.0f, 1f));
                AssertCurve(valueClip.Validity, (1.49f, 1f), (1.5f, 0f));
                Assert.That(float.IsPositiveInfinity(valueClip.Axes[0].keys[0].outTangent), Is.True, "REC 再生と同じく次のサンプルまで値を保持する（階段）");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderWithCoverage_BuildsCoverageCurves()
        {
            // 下から寄せるソース（HID-544）の記録は値の後ろに補間率を持つ。Clip にも補間率カーブを残す。
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    RecordedEvent.CreateValueProviderSample(0d, "overlay", true, new byte[] { 0b0000_0011 },
                        new[] { 0.1f, 0.2f, 0.25f, 0.5f }),
                    RecordedEvent.CreateValueProviderSample(0.5d, "overlay", true, null,
                        new[] { 0.1f, 0.2f, 1f, 0.75f }),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                var track = FindTrack<FacialValueTrack>(timeline, "overlay");
                var valueClip = (FacialValueClip)ToArray(track.GetClips())[0].asset;
                Assert.That(valueClip.Coverages.Length, Is.EqualTo(2));
                AssertCurve(valueClip.Coverages[0], (0.25f, 0.25f), (0.5f, 1f));
                AssertCurve(valueClip.Coverages[1], (0.25f, 0.5f), (0.5f, 0.75f));
                AssertCurve(valueClip.Axes[0], (0.25f, 0.1f), (0.75f, 0.1f));
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderWithoutCoverage_LeavesCoveragesEmpty()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    RecordedEvent.CreateValueProviderSample(0d, "ifm", true, new byte[] { 0b0000_0001 }, new[] { 0.1f }),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                var valueClip = (FacialValueClip)ToArray(FindTrack<FacialValueTrack>(timeline, "ifm").GetClips())[0].asset;
                Assert.That(valueClip.Coverages, Is.Empty, "補間率を持たない記録は従来どおり（ハッシュも変えない）");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderWithoutBaseline_StartsAtFirstRecordAndSkipsSourcesWithoutMask()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    RecordedEvent.CreateValueProviderSample(0.2d, "udp", false, null, null),
                    RecordedEvent.CreateValueProviderSample(0.3d, "lipsync", true, new byte[] { 0b0000_0001 }, new[] { 0.5f }),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                Assert.That(FindTrack<FacialValueTrack>(timeline, "udp"), Is.Null, "寄与 BlendShape の無い source はトラックにしない");
                var track = FindTrack<FacialValueTrack>(timeline, "lipsync");
                Assert.That(track, Is.Not.Null);
                Assert.That(ToArray(track.GetClips())[0].start, Is.EqualTo(0.3d).Within(1e-9d), "基準が無ければ最初のレコードから");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderWithMatchingReferenceNames_StoresNames()
        {
            var sequence = ValueProviderSequence(new byte[] { 0b0000_0101 }, new[] { 0.4f, 0.6f });
            string[] referenceNames = { "eyeBlinkLeft", "eyeBlinkRight", "jawOpen" };

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateProfile(), referenceBlendShapeNames: referenceNames);

                var clip = (FacialValueClip)ToArray(FindTrack<FacialValueTrack>(timeline, "ifm").GetClips())[0].asset;
                Assert.That(clip.BlendShapeIndices, Is.EqualTo(new[] { 0, 2 }));
                Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { "eyeBlinkLeft", "jawOpen" }));
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_ValueProviderWithMismatchedReferenceNames_FallsBackToIndexAndWarns()
        {
            // mask は 2 バイト（BlendShape 9〜16 個）なのに参照名は 3 個 → 別モデルとみなして index 保存。
            var sequence = ValueProviderSequence(new byte[] { 0b0000_0001, 0b0000_0001 }, new[] { 0.4f, 0.6f });
            string[] referenceNames = { "eyeBlinkLeft", "eyeBlinkRight", "jawOpen" };

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\].*BlendShape names.*'ifm'"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence, CreateProfile(), referenceBlendShapeNames: referenceNames);

                var clip = (FacialValueClip)ToArray(FindTrack<FacialValueTrack>(timeline, "ifm").GetClips())[0].asset;
                Assert.That(clip.BlendShapeIndices, Is.EqualTo(new[] { 0, 8 }));
                Assert.That(clip.BlendShapeNames, Is.EqualTo(new[] { string.Empty, string.Empty }));
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void DetectChannels_ValueProviderSource_IsListedWithBlendShapeCountAndReason()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.1d, RecordedEventKind.AnalogValue, sourceId: "ifm:head", axes: new[] { 0.1f, 0.2f, 0.3f }),
                    RecordedEvent.CreateValueProviderSample(0.1d, "ifm", true, new byte[] { 0b0000_0111 }, new[] { 0.1f, 0.2f, 0.3f }),
                    RecordedEvent.CreateValueProviderSample(0.2d, "udp", true, new byte[] { 0b0000_0001 }, new[] { 0.5f }),
                });

            IReadOnlyList<ChannelDetection> detections = Editor.RecToTimelineExporter.DetectChannels(sequence, profileAsset: null);

            Assert.That(detections, Has.Count.EqualTo(3));
            Assert.That(detections[0].SourceId, Is.EqualTo("ifm"), "source id 昇順");
            Assert.That(detections[0].Kind, Is.EqualTo(FacialValueChannelKind.ValueProvider));
            Assert.That(detections[0].AxisCount, Is.EqualTo(3), "寄与した BlendShape の数");
            Assert.That(detections[0].Reason, Is.EqualTo(ChannelDetectionReason.ValueProviderIndexed));
            Assert.That(detections[1].SourceId, Is.EqualTo("ifm:head"));
            Assert.That(detections[1].Kind, Is.EqualTo(FacialValueChannelKind.Analog));
            Assert.That(detections[2].SourceId, Is.EqualTo("udp"));
            Assert.That(RecTimelineExportWindow.KindLabel(detections[0]), Is.EqualTo("ValueProvider（3 個の BlendShape）"));
            Assert.That(RecTimelineExportWindow.KindLabel(detections[1]), Is.EqualTo("Analog（3 軸）"));
            Assert.That(RecTimelineExportWindow.ReasonLabel(detections[0].Reason), Does.Contain("値提供型"));
            Assert.That(RecTimelineExportWindow.ReasonLabel(ChannelDetectionReason.ValueProviderNamed), Does.Contain("名前"));
        }

        private static FakeRecordedEventSequence ValueProviderSequence(byte[] mask, float[] values)
        {
            return new FakeRecordedEventSequence(
                1.0d,
                new[] { RecordedEvent.CreateValueProviderSample(0d, "ifm", true, mask, values) });
        }

        private static void AssertCurve(AnimationCurve curve, params (float time, float value)[] samples)
        {
            Assert.That(curve, Is.Not.Null);
            for (int i = 0; i < samples.Length; i++)
            {
                Assert.That(curve.Evaluate(samples[i].time), Is.EqualTo(samples[i].value).Within(1e-6f), $"t={samples[i].time}");
            }
        }

        [Test]
        public void RecEventSequenceAdapter_LayerWeightKinds_CollectsLayerWeightsOutsideEventSequence()
        {
            // レイヤー weight（基準 + kind 12）はイベント列に入れず、レイヤー weight トラック用に集める（HID-182）。
            var baseline = new RecBaselineState(
                null, null, null, null,
                new[] { new LayerWeightEntry("emotion", 1f) });
            var timeline = new RecTimeline(
                baseline,
                new[]
                {
                    RecEvent.CreateTriggerOn(0.10d, 0, 0),
                    RecEvent.CreateLayerWeightSample(0.20d, 0),
                    RecEvent.CreateAnalogSample(0.30d, 1, 2),
                    RecEvent.CreateTriggerOff(0.60d, 0, 0),
                },
                new[] { "input:trigger", "analog:mouth" },
                new[] { "smile" },
                new[] { "emotion" },
                1.0d,
                new IReadOnlyList<float>[]
                {
                    Array.Empty<float>(),
                    new[] { 0.5f },
                    new[] { 0.25f, -0.25f },
                    Array.Empty<float>(),
                });

            var sequence = new RecEventSequenceAdapter(timeline);

            Assert.That(sequence.Count, Is.EqualTo(3));
            Assert.That(sequence[0].Kind, Is.EqualTo(RecordedEventKind.TriggerOn));
            Assert.That(sequence[1].Kind, Is.EqualTo(RecordedEventKind.AnalogValue));
            Assert.That(sequence[1].SourceId, Is.EqualTo("analog:mouth"));
            Assert.That(sequence[2].Kind, Is.EqualTo(RecordedEventKind.TriggerOff));

            IReadOnlyList<RecordedLayerWeightSample> layerWeights = sequence.LayerWeightSamples;
            Assert.That(layerWeights.Count, Is.EqualTo(2));
            Assert.That(layerWeights[0].TimeSeconds, Is.EqualTo(0d), "基準は t=0 の状態");
            Assert.That(layerWeights[0].LayerName, Is.EqualTo("emotion"));
            Assert.That(layerWeights[0].Weight, Is.EqualTo(1f));
            Assert.That(layerWeights[1].TimeSeconds, Is.EqualTo(0.20d));
            Assert.That(layerWeights[1].LayerName, Is.EqualTo("emotion"));
            Assert.That(layerWeights[1].Weight, Is.EqualTo(0.5f));
        }

        // ================================================================
        // レイヤー weight トラック（HID-182）
        // ================================================================

        [Test]
        public void CreateTimelineAsset_LayerWeightRecords_BuildsStepCurveTrackPerChangedLayer()
        {
            var baseline = new RecBaselineState(
                null, null, null, null,
                new[] { new LayerWeightEntry("emotion", 1f), new LayerWeightEntry("lipsync", 0f) });
            var recTimeline = new RecTimeline(
                baseline,
                new[]
                {
                    RecEvent.CreateLayerWeightSample(0.25d, 1),
                    RecEvent.CreateLayerWeightSample(0.50d, 1),
                    RecEvent.CreateLayerWeightSample(0.75d, 1),
                    RecEvent.CreateLayerWeightSample(0.75d, 1),
                },
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "emotion", "lipsync" },
                2.0d,
                new IReadOnlyList<float>[] { new[] { 0.5f }, new[] { 1f }, new[] { 0.4f }, new[] { 0f } });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(new RecEventSequenceAdapter(recTimeline), CreateProfile());

                FacialLayerWeightTrack[] weightTracks = FindLayerWeightTracks(timeline);
                Assert.That(weightTracks, Has.Length.EqualTo(1), "宣言値 1 のまま変わらないレイヤー（emotion）はトラックにしない");
                FacialLayerWeightTrack track = weightTracks[0];
                Assert.That(track.LayerName, Is.EqualTo("lipsync"));
                Assert.That(track.name, Is.EqualTo("lipsync (weight)"));

                TimelineClip clip = ToArray(track.GetClips())[0];
                Assert.That(clip.start, Is.EqualTo(0d), "基準があれば t=0 から");
                Assert.That(clip.end, Is.EqualTo(2.0d).Within(1e-9d));

                AnimationCurve curve = ((FacialLayerWeightClip)clip.asset).Weight;
                AssertCurve(curve, (0.1f, 0f), (0.3f, 0.5f), (0.6f, 1f), (1.5f, 0f));
                Assert.That(float.IsPositiveInfinity(curve.keys[0].outTangent), Is.True, "REC 再生と同じく次のサンプルまで値を保持する（階段）");
                Assert.That(curve.keys[curve.length - 1].time, Is.EqualTo(0.75f).Within(1e-6f), "同時刻のサンプルは後勝ちで 1 キーにまとめる");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_LayerWeightWithoutBaseline_StartsAtFirstSample()
        {
            var recTimeline = new RecTimeline(
                RecBaselineState.Empty,
                new[] { RecEvent.CreateLayerWeightSample(0.4d, 0) },
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "lipsync" },
                1.0d,
                new IReadOnlyList<float>[] { new[] { 0.3f } });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(new RecEventSequenceAdapter(recTimeline), CreateProfile());

                FacialLayerWeightTrack[] weightTracks = FindLayerWeightTracks(timeline);
                Assert.That(weightTracks, Has.Length.EqualTo(1));
                TimelineClip clip = ToArray(weightTracks[0].GetClips())[0];
                Assert.That(clip.start, Is.EqualTo(0.4d).Within(1e-9d), "基準が無ければ最初のサンプルから（それより前は宣言値 1）");
                AssertCurve(((FacialLayerWeightClip)clip.asset).Weight, (0f, 0.3f), (0.5f, 0.3f));
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_NonAdapterSequence_CreatesNoLayerWeightTrack()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[] { new RecordedEvent(0.1d, RecordedEventKind.TriggerOn, expressionId: "smile") });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                Assert.That(FindLayerWeightTracks(timeline), Is.Empty);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void LayerWeightMixer_Evaluate_UsesLastCoveringClipAndDeclaredWeightOutsideClips()
        {
            var clips = new[]
            {
                new FacialLayerWeightMixerBehaviour.ClipSample(0.5d, 1.5d, AnimationCurve.Constant(0f, 1f, 0.25f)),
                new FacialLayerWeightMixerBehaviour.ClipSample(1.0d, 2.0d, AnimationCurve.Constant(0f, 1f, 0.75f)),
            };

            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 0.2d), Is.EqualTo(1f), "Clip 外は宣言値 1");
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 0.7d), Is.EqualTo(0.25f));
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 1.2d), Is.EqualTo(0.75f), "重なりは後ろの Clip");
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 2.0d), Is.EqualTo(1f), "終端は含まない");
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 2.0d, 2.0d), Is.EqualTo(0.75f), "Hold の終端まで届く Clip は終端も最後の値");
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(clips, 1.5d, 2.0d), Is.EqualTo(0.75f));
            Assert.That(FacialLayerWeightMixerBehaviour.Evaluate(null, 0d), Is.EqualTo(1f));
        }

        [Test]
        public void ValueMixer_TryGetClipTime_ClipReachingHoldEnd_IncludesEndAndHoldsLastValue()
        {
            // HID-317: REC 再生は記録の終わりでも最後の値を保持する。Hold の Timeline の終端まで届く Clip は終端ちょうども含める。
            Assert.That(FacialValueMixerBehaviour.TryGetClipTime(0.5d, 2.0d, 2.0d, 2.0d, out float atEnd), Is.True);
            Assert.That(atEnd, Is.EqualTo(1.5f).Within(1e-6f));
            Assert.That(
                FacialValueMixerBehaviour.TryGetClipTime(0.5d, 2.0d - 1e-9d, 2.0d, 2.0d, out float nearEnd),
                Is.True,
                "start + duration の誤差で終端がわずかに手前でも終端まで届く Clip とみなす");
            Assert.That(nearEnd, Is.EqualTo(1.5f).Within(1e-6f), "Clip 内時刻は Clip の終端で止める");

            Assert.That(FacialValueMixerBehaviour.TryGetClipTime(0.5d, 1.5d, 1.5d, 2.0d, out _), Is.False, "終端まで届かない Clip は終端を含まない");
            Assert.That(FacialValueMixerBehaviour.TryGetClipTime(0.5d, 2.0d, 2.0d, double.PositiveInfinity, out _), Is.False, "終端で留まらない Timeline は終端を含まない");
            Assert.That(FacialValueMixerBehaviour.TryGetClipTime(0.5d, 2.0d, 0.4d, 2.0d, out _), Is.False, "開始より前は含まない");
            Assert.That(FacialValueMixerBehaviour.TryGetClipTime(0.5d, 2.0d, 0.5d, 2.0d, out float atStart), Is.True);
            Assert.That(atStart, Is.EqualTo(0f));
        }

        private static FacialLayerWeightTrack[] FindLayerWeightTracks(TimelineAsset timeline)
        {
            var tracks = new List<FacialLayerWeightTrack>();
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is FacialLayerWeightTrack weightTrack)
                {
                    tracks.Add(weightTrack);
                }
            }

            return tracks.ToArray();
        }

        [Test]
        public void CreateTimelineAsset_BuildsExpressionLanes_ClosesDanglingOnAtDuration_AndWarnsForMissingExpressions()
        {
            var sequence = new FakeRecordedEventSequence(
                2.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.TriggerOn, expressionId: "smile"),
                    new RecordedEvent(0.20d, RecordedEventKind.TriggerOn, expressionId: "angry"),
                    new RecordedEvent(0.40d, RecordedEventKind.TriggerOff, expressionId: "angry"),
                    new RecordedEvent(0.60d, RecordedEventKind.TriggerOn, expressionId: "missing"),
                    new RecordedEvent(0.70d, RecordedEventKind.TriggerOff, expressionId: "missing"),
                    new RecordedEvent(0.80d, RecordedEventKind.TriggerOff, expressionId: "smile"),
                    new RecordedEvent(1.20d, RecordedEventKind.TriggerOn, expressionId: "smile"),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\].*'missing'"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                var rootTrack = FindTrack<FacialExpressionTrack>(timeline, "emotion");
                Assert.That(rootTrack, Is.Not.Null);

                TimelineClip[] rootClips = ToArray(rootTrack.GetClips());
                Assert.That(rootClips, Has.Length.EqualTo(2));
                AssertClip(rootClips[0], "smile", 0.10d, 0.80d);
                AssertClip(rootClips[1], "smile", 1.20d, 2.0d);

                TrackAsset[] childTracks = ToArray(rootTrack.GetChildTracks());
                Assert.That(childTracks, Has.Length.EqualTo(1));

                TimelineClip[] childClips = ToArray(childTracks[0].GetClips());
                Assert.That(childClips, Has.Length.EqualTo(2));
                AssertClip(childClips[0], "angry", 0.20d, 0.40d);
                AssertClip(childClips[1], "missing", 0.60d, 0.70d);
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_BuildsAnalogAndGazeTracks_PreservesMultiAxis_AndFallsBackMismatchedGazeToAnalog()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0.10d, RecordedEventKind.AnalogValue, sourceId: "analog:mouth", axes: new[] { 0.25f, -0.5f, 0.75f }),
                    new RecordedEvent(0.20d, RecordedEventKind.AnalogValue, sourceId: "live:gaze", axes: new[] { -1f, 1f }),
                    new RecordedEvent(0.30d, RecordedEventKind.AnalogValue, sourceId: "live:gaze-bad", axes: new[] { 0.1f, 0.2f, 0.3f }),
                    new RecordedEvent(0.50d, RecordedEventKind.AnalogValue, sourceId: "analog:mouth", axes: new[] { 0.5f, -0.25f, 0.0f }),
                    new RecordedEvent(0.60d, RecordedEventKind.AnalogValue, sourceId: "live:gaze", axes: new[] { 0.5f, -0.5f }),
                });

            TimelineAsset timeline = null;
            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\].*'live:gaze-bad'"));

                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence,
                    CreateProfile(),
                    new HashSet<string>(StringComparer.Ordinal)
                    {
                        "live:gaze",
                        "live:gaze-bad",
                    });

                var analogTrack = FindTrack<FacialValueTrack>(timeline, "analog:mouth");
                Assert.That(analogTrack, Is.Not.Null);
                Assert.That(analogTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.Analog));
                Assert.That(analogTrack.ChannelSubId, Is.EqualTo("analog:mouth"));

                var analogClip = (FacialValueClip)ToArray(analogTrack.GetClips())[0].asset;
                Assert.That(analogClip.Axes, Has.Length.EqualTo(3));
                Assert.That(analogClip.Axes[0].keys[1].time, Is.EqualTo(0.10f).Within(1e-6f), "サンプルは記録時刻（Clip は t=0 から）");
                Assert.That(analogClip.Axes[2].keys[2].value, Is.EqualTo(0f).Within(1e-6f));

                var gazeTrack = FindTrack<FacialValueTrack>(timeline, "live:gaze");
                Assert.That(gazeTrack, Is.Not.Null);
                Assert.That(gazeTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.Gaze));
                var gazeClip = (FacialValueClip)ToArray(gazeTrack.GetClips())[0].asset;
                Assert.That(gazeClip.Axes, Has.Length.EqualTo(2));
                Assert.That(gazeClip.Axes[0].keys[2].value, Is.EqualTo(0.5f).Within(1e-6f));

                var badGazeTrack = FindTrack<FacialValueTrack>(timeline, "live:gaze-bad");
                Assert.That(badGazeTrack, Is.Not.Null);
                Assert.That(badGazeTrack.ChannelKind, Is.EqualTo(FacialValueChannelKind.Analog));
                var badGazeClip = (FacialValueClip)ToArray(badGazeTrack.GetClips())[0].asset;
                Assert.That(badGazeClip.Axes, Has.Length.EqualTo(3));
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_AnalogAndGazeSamples_HoldEachSampleUntilNextAndZeroBeforeFirst()
        {
            // HID-317: REC 再生は再生開始時に 0 を入れ、各サンプルを次のサンプルまで保持する（階段）。
            var sequence = new FakeRecordedEventSequence(
                2.0d,
                new[]
                {
                    new RecordedEvent(0.25d, RecordedEventKind.AnalogValue, sourceId: "analog:lt", axes: new[] { 0.2f }),
                    new RecordedEvent(0.30d, RecordedEventKind.AnalogValue, sourceId: "live:gaze", axes: new[] { -1f, 1f }),
                    new RecordedEvent(0.75d, RecordedEventKind.AnalogValue, sourceId: "analog:lt", axes: new[] { 0.8f }),
                    new RecordedEvent(0.90d, RecordedEventKind.AnalogValue, sourceId: "live:gaze", axes: new[] { 0.5f, -0.5f }),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(
                    sequence,
                    CreateProfile(),
                    new HashSet<string>(StringComparer.Ordinal) { "live:gaze" });

                TimelineClip analogTimelineClip = ToArray(FindTrack<FacialValueTrack>(timeline, "analog:lt").GetClips())[0];
                Assert.That(analogTimelineClip.start, Is.EqualTo(0d), "最初のサンプルより前も REC 再生と同じ 0 を出す");
                Assert.That(analogTimelineClip.end, Is.EqualTo(2.0d).Within(1e-9d));
                var analogClip = (FacialValueClip)analogTimelineClip.asset;
                AssertCurve(analogClip.Axes[0], (0f, 0f), (0.24f, 0f), (0.25f, 0.2f), (0.5f, 0.2f), (0.74f, 0.2f), (0.75f, 0.8f), (2.0f, 0.8f));

                TimelineClip gazeTimelineClip = ToArray(FindTrack<FacialValueTrack>(timeline, "live:gaze").GetClips())[0];
                Assert.That(gazeTimelineClip.start, Is.EqualTo(0d));
                var gazeClip = (FacialValueClip)gazeTimelineClip.asset;
                AssertCurve(gazeClip.Axes[0], (0.29f, 0f), (0.3f, -1f), (0.6f, -1f), (0.89f, -1f), (0.9f, 0.5f), (2.0f, 0.5f));
                AssertCurve(gazeClip.Axes[1], (0.29f, 0f), (0.3f, 1f), (0.6f, 1f), (0.9f, -0.5f));
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        [Test]
        public void CreateTimelineAsset_AnalogSampleAtTimeZero_ReplacesInitialZeroKey()
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[]
                {
                    new RecordedEvent(0d, RecordedEventKind.AnalogValue, sourceId: "analog:lt", axes: new[] { 0.6f }),
                    new RecordedEvent(0.5d, RecordedEventKind.AnalogValue, sourceId: "analog:lt", axes: new[] { 0.6f }),
                    new RecordedEvent(0.7d, RecordedEventKind.AnalogValue, sourceId: "analog:lt", axes: new[] { 0.1f }),
                });

            TimelineAsset timeline = null;
            try
            {
                timeline = Editor.RecToTimelineExporter.CreateTimelineAsset(sequence, CreateProfile());

                var clip = (FacialValueClip)ToArray(FindTrack<FacialValueTrack>(timeline, "analog:lt").GetClips())[0].asset;
                Keyframe[] keys = clip.Axes[0].keys;
                Assert.That(keys, Has.Length.EqualTo(2), "t=0 のサンプルは初期値のキーを置き換え、値の変わらないキーは省く");
                Assert.That(keys[0].time, Is.EqualTo(0f));
                Assert.That(keys[0].value, Is.EqualTo(0.6f).Within(1e-6f));
                Assert.That(keys[1].time, Is.EqualTo(0.7f).Within(1e-6f));
                Assert.That(float.IsPositiveInfinity(keys[0].outTangent), Is.True, "REC 再生と同じく次のサンプルまで値を保持する（階段）");
            }
            finally
            {
                if (timeline != null)
                {
                    UnityEngine.Object.DestroyImmediate(timeline);
                }
            }
        }

        // ================================================================
        // チャネル検出（種別と理由）
        // ================================================================

        [Test]
        public void DetectChannels_ConventionIdOfProfileGazeChannel_IsGazeWithConventionReason()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                ChannelDetection detection = DetectSingle(profile, "osc:gaze", 2);

                Assert.That(detection.Kind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(detection.Reason, Is.EqualTo(ChannelDetectionReason.ConventionGazeChannel));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void DetectChannels_BindingGazeDeclaration_IsGazeWithProviderReason()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                profile.WritableAdapterBindings.Add(new GazeDeclaringBinding("vmc", "look"));
                profile.WritableAdapterBindings.Add(new GazeDeclaringBinding("ifm", null));

                ChannelDetection declared = DetectSingle(profile, "vmc:look", 2);
                ChannelDetection wildcard = DetectSingle(profile, "ifm:eyes", 2);
                ChannelDetection otherChannel = DetectSingle(profile, "vmc:other", 2);

                Assert.That(declared.Kind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(declared.Reason, Is.EqualTo(ChannelDetectionReason.GazeProviderDeclaration));
                Assert.That(wildcard.Kind, Is.EqualTo(FacialValueChannelKind.Gaze), "ワイルドカード宣言は slug 一致で Gaze");
                Assert.That(wildcard.Reason, Is.EqualTo(ChannelDetectionReason.GazeProviderDeclaration));
                Assert.That(otherChannel.Kind, Is.EqualTo(FacialValueChannelKind.Analog), "宣言に無いチャネルは Gaze にしない");
                Assert.That(otherChannel.Reason, Is.EqualTo(ChannelDetectionReason.DefaultAnalog));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void DetectChannels_GazeCandidateWithNonTwoAxisSamples_IsAnalogWithNonTwoAxisReason()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[RecToTimelineExporter\].*'osc:gaze'"));

                ChannelDetection detection = DetectSingle(profile, "osc:gaze", 3);

                Assert.That(detection.Kind, Is.EqualTo(FacialValueChannelKind.Analog));
                Assert.That(detection.Reason, Is.EqualTo(ChannelDetectionReason.NonTwoAxisSamples));
                Assert.That(detection.AxisCount, Is.EqualTo(3));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void DetectChannels_UnrelatedSource_IsDefaultAnalog()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                ChannelDetection detection = DetectSingle(profile, "osc:lt", 1);

                Assert.That(detection.SourceId, Is.EqualTo("osc:lt"));
                Assert.That(detection.Kind, Is.EqualTo(FacialValueChannelKind.Analog));
                Assert.That(detection.Reason, Is.EqualTo(ChannelDetectionReason.DefaultAnalog));
                Assert.That(detection.AxisCount, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void DetectChannels_KindOverride_UsesOverrideWithOverriddenReason()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                var sequence = new FakeRecordedEventSequence(
                    1.0d,
                    new[] { new RecordedEvent(0.1d, RecordedEventKind.AnalogValue, sourceId: "osc:lt", axes: new[] { 0.1f, 0.2f }) });
                var overrides = new Dictionary<string, FacialValueChannelKind>(StringComparer.Ordinal)
                {
                    ["osc:lt"] = FacialValueChannelKind.Gaze,
                };

                IReadOnlyList<ChannelDetection> detections = Editor.RecToTimelineExporter.DetectChannels(sequence, profile, overrides);

                Assert.That(detections, Has.Count.EqualTo(1));
                Assert.That(detections[0].Kind, Is.EqualTo(FacialValueChannelKind.Gaze));
                Assert.That(detections[0].Reason, Is.EqualTo(ChannelDetectionReason.Overridden));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void DetectChannels_TriggerOnlySource_IsNotListedAndOrderIsBySourceId()
        {
            DetectionProfileSO profile = CreateDetectionProfile();
            try
            {
                var sequence = new FakeRecordedEventSequence(
                    1.0d,
                    new[]
                    {
                        new RecordedEvent(0.1d, RecordedEventKind.TriggerOn, expressionId: "smile", sourceId: "input:trigger"),
                        new RecordedEvent(0.2d, RecordedEventKind.AnalogValue, sourceId: "osc:lt", axes: new[] { 0.5f }),
                        new RecordedEvent(0.3d, RecordedEventKind.AnalogValue, sourceId: "osc:gaze", axes: new[] { 0.1f, 0.2f }),
                        new RecordedEvent(0.4d, RecordedEventKind.TriggerOff, expressionId: "smile", sourceId: "input:trigger"),
                    });

                IReadOnlyList<ChannelDetection> detections = Editor.RecToTimelineExporter.DetectChannels(sequence, profile);

                Assert.That(detections, Has.Count.EqualTo(2), "Analog イベントを持たないトリガー専用 source は含めない");
                Assert.That(detections[0].SourceId, Is.EqualTo("osc:gaze"));
                Assert.That(detections[1].SourceId, Is.EqualTo("osc:lt"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        private static ChannelDetection DetectSingle(FacialCharacterProfileSO profile, string sourceId, int axisCount)
        {
            var sequence = new FakeRecordedEventSequence(
                1.0d,
                new[] { new RecordedEvent(0.1d, RecordedEventKind.AnalogValue, sourceId: sourceId, axes: new float[axisCount]) });
            IReadOnlyList<ChannelDetection> detections = Editor.RecToTimelineExporter.DetectChannels(sequence, profile);
            Assert.That(detections, Has.Count.EqualTo(1));
            return detections[0];
        }

        private static DetectionProfileSO CreateDetectionProfile()
        {
            var profile = ScriptableObject.CreateInstance<DetectionProfileSO>();
            Assert.That(profile.GazeChannels[0].id, Is.EqualTo("gaze"), "前提: 既定の Gaze チャネル");
            return profile;
        }

        private sealed class DetectionProfileSO : FacialCharacterProfileSO
        {
            public List<GazeChannel> WritableGazeChannels
            {
                get
                {
                    _ = GazeChannels;
                    return _gazeChannels;
                }
            }

            public List<AdapterBindingBase> WritableAdapterBindings => _adapterBindings;
        }

        private sealed class GazeDeclaringBinding : AdapterBindingBase, IGazeSourceProvider
        {
            private readonly string _channelId;

            public GazeDeclaringBinding(string slug, string channelId)
            {
                Slug = slug;
                _channelId = channelId;
            }

            public IEnumerable<GazeSourceDeclaration> GetGazeSourceDeclarations()
            {
                yield return new GazeSourceDeclaration(_channelId, providesLeftRightPair: false);
            }
        }

        private static FacialProfile CreateProfile()
        {
            return new FacialProfile(
                "1.0.0",
                layers: new[]
                {
                    new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                },
                expressions: new[]
                {
                    new Expression("smile", "Smile", "emotion"),
                    new Expression("angry", "Angry", "emotion"),
                });
        }

        private static T FindTrack<T>(TimelineAsset timeline, string name) where T : TrackAsset
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                if (track is T typed && string.Equals(track.name, name, StringComparison.Ordinal))
                {
                    return typed;
                }
            }

            return null;
        }

        private static void AssertClip(TimelineClip clip, string expressionId, double start, double end)
        {
            Assert.That(clip.start, Is.EqualTo(start).Within(1e-9d));
            Assert.That(clip.end, Is.EqualTo(end).Within(1e-9d));
            Assert.That(((FacialExpressionClip)clip.asset).ExpressionId, Is.EqualTo(expressionId));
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

        private sealed class FakeRecordedEventSequence : IRecordedEventSequence
        {
            private readonly RecordedEvent[] _events;

            public FakeRecordedEventSequence(double durationSeconds, RecordedEvent[] events)
            {
                DurationSeconds = durationSeconds;
                _events = events ?? Array.Empty<RecordedEvent>();
            }

            public double DurationSeconds { get; }

            public int Count => _events.Length;

            public RecordedEvent this[int index] => _events[index];
        }
    }
}
