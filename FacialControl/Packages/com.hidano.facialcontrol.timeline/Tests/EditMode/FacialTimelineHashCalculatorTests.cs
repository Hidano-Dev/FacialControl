using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Services;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    [SmallTest]
    public sealed class FacialTimelineHashCalculatorTests : SizedTestFixture
    {
        [Test]
        public void ComputeHash_SameSource_ReturnsSameValue()
        {
            var profile = CreateProfile(0.10f);
            var timelineA = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var timelineB = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                ulong hashA = FacialTimelineHashCalculator.ComputeHash(timelineA, profile);
                ulong hashB = FacialTimelineHashCalculator.ComputeHash(timelineB, profile);

                Assert.That(hashA, Is.EqualTo(hashB));
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHashHex(timelineA, profile),
                    Is.EqualTo(hashA.ToString("x16")));
            }
            finally
            {
                Object.DestroyImmediate(timelineA);
                Object.DestroyImmediate(timelineB);
            }
        }

        [Test]
        public void ComputeHash_WhenValueClipCoveragesChange_ReturnsDifferentValue()
        {
            // 補間率カーブ（HID-544）は再生結果を変えるのでハッシュに入れる。空なら従来のハッシュのまま。
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var emptyCoverages = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var withCoverages = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            SetValueClipCoverages(emptyCoverages, System.Array.Empty<AnimationCurve>());
            SetValueClipCoverages(withCoverages, new[] { AnimationCurve.Constant(0f, 1f, 0.5f) });

            try
            {
                ulong originalHash = FacialTimelineHashCalculator.ComputeHash(original, profile);
                Assert.That(FacialTimelineHashCalculator.ComputeHash(emptyCoverages, profile), Is.EqualTo(originalHash));
                Assert.That(FacialTimelineHashCalculator.ComputeHash(withCoverages, profile), Is.Not.EqualTo(originalHash));
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(emptyCoverages);
                Object.DestroyImmediate(withCoverages);
            }
        }

        private static void SetValueClipCoverages(TimelineAsset timeline, AnimationCurve[] coverages)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                foreach (TimelineClip clip in track.GetClips())
                {
                    if (clip.asset is FacialValueClip valueClip)
                    {
                        valueClip.Coverages = coverages;
                    }
                }
            }
        }

        [Test]
        public void ComputeHash_WhenClipTimingChanges_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var moved = CreateTimeline("Expressions", 0.5d, 1.0d, 0.25f);

            try
            {
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(original, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(moved, profile)));
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(moved);
            }
        }

        [Test]
        public void ComputeHash_WhenStartsActiveChanges_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var startsActive = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                SetStartsActive(startsActive, true);

                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(original, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(startsActive, profile)),
                    "遷移なしで最初から有効にすると Bake の結果が変わるので、ハッシュも変わる");
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(startsActive);
            }
        }

        [Test]
        public void ComputeHash_WhenEndsActiveChanges_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var endsActive = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                SetEndsActive(endsActive, true);

                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(original, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(endsActive, profile)),
                    "終わりで離すかどうかは Bake に保存する状態イベントを変えるので、ハッシュも変わる");
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(endsActive);
            }
        }

        [Test]
        public void ComputeHash_WhenKeyframeChanges_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var changed = CreateTimeline("Expressions", 0.0d, 1.0d, 0.75f);

            try
            {
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(original, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(changed, profile)));
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(changed);
            }
        }

        [Test]
        public void ComputeHash_WhenProfileTransitionDurationChanges_ReturnsDifferentValue()
        {
            var timeline = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                ulong shortTransition = FacialTimelineHashCalculator.ComputeHash(timeline, CreateProfile(0.10f));
                ulong longTransition = FacialTimelineHashCalculator.ComputeHash(timeline, CreateProfile(0.40f));

                Assert.That(shortTransition, Is.Not.EqualTo(longTransition));
            }
            finally
            {
                Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void ComputeHash_WhenTrackOrderChanges_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var firstOrder = CreateTimelineWithTwoValueTracks("alpha", "beta");
            var secondOrder = CreateTimelineWithTwoValueTracks("beta", "alpha");

            try
            {
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(firstOrder, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(secondOrder, profile)));
            }
            finally
            {
                Object.DestroyImmediate(firstOrder);
                Object.DestroyImmediate(secondOrder);
            }
        }

        [Test]
        public void ComputeHash_WhenTrackIsRenamed_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var renamed = CreateTimeline("Expressions Renamed", 0.0d, 1.0d, 0.25f);

            try
            {
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(original, profile),
                    Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeHash(renamed, profile)));
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(renamed);
            }
        }

        [Test]
        public void ComputeProfileContentHash_SameInput_ReturnsSameValueAndHex()
        {
            ulong first = FacialTimelineHashCalculator.ComputeProfileContentHash(CreateProfile(0.10f), CreateGazeChannels("gaze"));
            ulong second = FacialTimelineHashCalculator.ComputeProfileContentHash(CreateProfile(0.10f), CreateGazeChannels("gaze"));

            Assert.That(first, Is.EqualTo(second));
            Assert.That(
                FacialTimelineHashCalculator.ComputeProfileContentHashHex(CreateProfile(0.10f), CreateGazeChannels("gaze")),
                Is.EqualTo(first.ToString("x16")));
        }

        [Test]
        public void ComputeProfileContentHash_WhenLayersChange_ReturnsDifferentValue()
        {
            var original = CreateProfile(0.10f, layerPriority: 0);
            var changed = CreateProfile(0.10f, layerPriority: 1);

            Assert.That(
                FacialTimelineHashCalculator.ComputeProfileContentHash(original, NoGaze),
                Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(changed, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_WhenLayerInputSourcesChange_ReturnsDifferentValue()
        {
            var original = CreateProfile(0.10f);
            var changedId = CreateProfile(0.10f, inputSourceId: "timeline:emotion");

            ulong originalHash = FacialTimelineHashCalculator.ComputeProfileContentHash(original, NoGaze);

            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(changedId, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_WhenGazeChannelsChange_ReturnsDifferentValue()
        {
            var profile = CreateProfile(0.10f);
            GazeChannel[] original = CreateGazeChannels("gaze");
            GazeChannel[] changedId = CreateGazeChannels("gaze-other");
            GazeChannel[] changedBone = CreateGazeChannels("gaze");
            changedBone[0].leftEyeBonePath = "Armature/Head/LeftEye";

            ulong originalHash = FacialTimelineHashCalculator.ComputeProfileContentHash(profile, original);

            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(profile, changedId)));
            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(profile, changedBone)));
            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(profile, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_WhenExpressionsChange_ReturnsDifferentValue()
        {
            var original = CreateProfile(0.10f);
            var changedTransition = CreateProfile(0.40f);
            var withExtraExpression = CreateProfile(0.10f, includeAngry: true);

            ulong originalHash = FacialTimelineHashCalculator.ComputeProfileContentHash(original, NoGaze);

            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(changedTransition, NoGaze)));
            Assert.That(originalHash, Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(withExtraExpression, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_ExpressionOrder_DoesNotAffectValue()
        {
            var smileFirst = CreateProfile(0.10f, includeAngry: true, angryFirst: false);
            var angryFirst = CreateProfile(0.10f, includeAngry: true, angryFirst: true);

            Assert.That(
                FacialTimelineHashCalculator.ComputeProfileContentHash(smileFirst, NoGaze),
                Is.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(angryFirst, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_WhenBaseExpressionChanges_ReturnsDifferentValue()
        {
            var original = CreateProfile(0.10f);
            var withBaseExpression = CreateProfile(
                0.10f,
                baseExpression: new[] { new BlendShapeSnapshot("Face", "Smile", 0.2f) });

            Assert.That(
                FacialTimelineHashCalculator.ComputeProfileContentHash(original, NoGaze),
                Is.Not.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHash(withBaseExpression, NoGaze)));
        }

        [Test]
        public void ComputeProfileContentHash_WhenPhonemeOverridesChange_ReturnsDifferentValue()
        {
            // HID-533: 音素ごとの口形の差し替えは Bake の結果を変えるのでハッシュに入れる。空のときは従来と同じ値のまま。
            ulong none = FacialTimelineHashCalculator.ComputeProfileContentHash(CreateProfile(0.10f, includeAngry: true), NoGaze);
            ulong empty = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smilePhonemeOverrides: new PhonemeOverride[0]), NoGaze);
            ulong overrideA = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smilePhonemeOverrides: new[] { new PhonemeOverride("A", "angry") }), NoGaze);
            ulong overrideI = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smilePhonemeOverrides: new[] { new PhonemeOverride("I", "angry") }), NoGaze);

            Assert.That(empty, Is.EqualTo(none));
            Assert.That(overrideA, Is.Not.EqualTo(none));
            Assert.That(overrideI, Is.Not.EqualTo(overrideA), "差し替える音素が変われば Bake の結果も変わる");
        }

        [Test]
        public void ComputeProfileContentHash_WhenOverlayOverridesChange_ReturnsDifferentValue()
        {
            // HID-544: Overlay の差し替えは Bake の結果を変えるのでハッシュに入れる。空のときは従来と同じ値のまま。
            ulong none = FacialTimelineHashCalculator.ComputeProfileContentHash(CreateProfile(0.10f, includeAngry: true), NoGaze);
            ulong empty = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smileOverlayOverrides: new OverlayOverride[0]), NoGaze);
            ulong toAngry = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smileOverlayOverrides: new[] { new OverlayOverride("blink", "angry") }), NoGaze);
            ulong otherOverlay = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smileOverlayOverrides: new[] { new OverlayOverride("wink", "angry") }), NoGaze);

            Assert.That(empty, Is.EqualTo(none));
            Assert.That(toAngry, Is.Not.EqualTo(none));
            Assert.That(otherOverlay, Is.Not.EqualTo(toAngry), "差し替える Overlay が変われば Bake の結果も変わる");
        }

        [Test]
        public void ComputeProfileContentHash_WhenSuppressedExpressionsChange_ReturnsDifferentValue()
        {
            // HID-531: 抑止リストは Bake の結果を変えるのでハッシュに入れる。空のときは従来と同じ値のまま。
            ulong none = FacialTimelineHashCalculator.ComputeProfileContentHash(CreateProfile(0.10f, includeAngry: true), NoGaze);
            ulong empty = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smileSuppresses: new string[0]), NoGaze);
            ulong suppressing = FacialTimelineHashCalculator.ComputeProfileContentHash(
                CreateProfile(0.10f, includeAngry: true, smileSuppresses: new[] { "angry" }), NoGaze);

            Assert.That(empty, Is.EqualTo(none));
            Assert.That(suppressing, Is.Not.EqualTo(none));
        }

        [Test]
        public void ComputeProfileContentHash_WhenOnlyTimelineChanges_IsUnchangedWhileSourceHashChanges()
        {
            var profile = CreateProfile(0.10f);
            GazeChannel[] gaze = CreateGazeChannels("gaze");
            var original = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);
            var moved = CreateTimeline("Expressions", 0.5d, 1.0d, 0.25f);

            try
            {
                ulong profileHashBefore = FacialTimelineHashCalculator.ComputeProfileContentHash(profile, gaze);
                ulong sourceHashBefore = FacialTimelineHashCalculator.ComputeHash(original, profile, gaze);
                ulong sourceHashAfter = FacialTimelineHashCalculator.ComputeHash(moved, profile, gaze);
                ulong profileHashAfter = FacialTimelineHashCalculator.ComputeProfileContentHash(profile, gaze);

                Assert.That(sourceHashAfter, Is.Not.EqualTo(sourceHashBefore));
                Assert.That(profileHashAfter, Is.EqualTo(profileHashBefore));
            }
            finally
            {
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(moved);
            }
        }

        [Test]
        public void ComputeHash_IncludesProfileContentHash_GazeChannelChangeChangesSourceHash()
        {
            var profile = CreateProfile(0.10f);
            var timeline = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                ulong withGaze = FacialTimelineHashCalculator.ComputeHash(timeline, profile, CreateGazeChannels("gaze"));
                ulong withOtherGaze = FacialTimelineHashCalculator.ComputeHash(timeline, profile, CreateGazeChannels("gaze-other"));

                Assert.That(withGaze, Is.Not.EqualTo(withOtherGaze));
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHashHex(timeline, profile, CreateGazeChannels("gaze")),
                    Is.EqualTo(withGaze.ToString("x16")));
            }
            finally
            {
                Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void ComputeHash_WithoutGazeChannels_EqualsEmptyGazeChannelOverload()
        {
            var profile = CreateProfile(0.10f);
            var timeline = CreateTimeline("Expressions", 0.0d, 1.0d, 0.25f);

            try
            {
                Assert.That(
                    FacialTimelineHashCalculator.ComputeHash(timeline, profile),
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeHash(timeline, profile, NoGaze)));
            }
            finally
            {
                Object.DestroyImmediate(timeline);
            }
        }

        private static readonly GazeChannel[] NoGaze = new GazeChannel[0];

        private static GazeChannel[] CreateGazeChannels(string channelId)
        {
            return new[]
            {
                new GazeChannel
                {
                    id = channelId,
                },
            };
        }

        private static TimelineAsset CreateTimeline(
            string trackName,
            double clipStart,
            double clipDuration,
            float curvePeak)
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var expressionTrack = timeline.CreateTrack<FacialExpressionTrack>(null, trackName);
            TimelineClip expressionClip = expressionTrack.CreateClip<FacialExpressionClip>();
            expressionClip.start = clipStart;
            expressionClip.duration = clipDuration;
            ((FacialExpressionClip)expressionClip.asset).ExpressionId = "smile";

            var valueTrack = timeline.CreateTrack<FacialValueTrack>(null, "Gaze");
            valueTrack.ChannelSubId = "gaze-main";
            valueTrack.ChannelKind = FacialValueChannelKind.Gaze;

            TimelineClip valueClip = valueTrack.CreateClip<FacialValueClip>();
            valueClip.start = clipStart;
            valueClip.duration = clipDuration;
            ((FacialValueClip)valueClip.asset).Axes = new[]
            {
                new AnimationCurve(
                    new Keyframe(0f, 0f),
                    new Keyframe(0.5f, curvePeak),
                    new Keyframe(1f, 0f)),
                AnimationCurve.Linear(0f, -1f, 1f, 1f),
            };

            return timeline;
        }

        private static void SetStartsActive(TimelineAsset timeline, bool startsActive)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                foreach (TimelineClip clip in track.GetClips())
                {
                    if (clip.asset is FacialExpressionClip expressionClip)
                    {
                        expressionClip.StartsActive = startsActive;
                    }
                }
            }
        }

        private static void SetEndsActive(TimelineAsset timeline, bool endsActive)
        {
            foreach (TrackAsset track in timeline.GetOutputTracks())
            {
                foreach (TimelineClip clip in track.GetClips())
                {
                    if (clip.asset is FacialExpressionClip expressionClip)
                    {
                        expressionClip.EndsActive = endsActive;
                    }
                }
            }
        }

        private static TimelineAsset CreateTimelineWithTwoValueTracks(string firstSubId, string secondSubId)
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            CreateValueTrack(timeline, "Track A", firstSubId, 0.25f);
            CreateValueTrack(timeline, "Track B", secondSubId, 0.75f);
            return timeline;
        }

        private static void CreateValueTrack(
            TimelineAsset timeline,
            string trackName,
            string subId,
            float peakValue)
        {
            var track = timeline.CreateTrack<FacialValueTrack>(null, trackName);
            track.ChannelSubId = subId;
            track.ChannelKind = FacialValueChannelKind.Analog;

            TimelineClip clip = track.CreateClip<FacialValueClip>();
            clip.start = 0.0d;
            clip.duration = 1.0d;
            ((FacialValueClip)clip.asset).Axes = new[]
            {
                new AnimationCurve(
                    new Keyframe(0f, 0f),
                    new Keyframe(0.5f, peakValue),
                    new Keyframe(1f, 1f)),
            };
        }

        private static FacialProfile CreateProfile(
            float transitionDuration,
            int layerPriority = 0,
            string inputSourceId = "osc:analog-expression",
            bool includeAngry = false,
            bool angryFirst = false,
            BlendShapeSnapshot[] baseExpression = null,
            string[] smileSuppresses = null,
            PhonemeOverride[] smilePhonemeOverrides = null,
            OverlayOverride[] smileOverlayOverrides = null)
        {
            var smile = new Expression(
                id: "smile",
                name: "Smile",
                layer: "emotion",
                transitionDuration: transitionDuration,
                transitionCurve: TransitionCurve.Linear,
                blendShapeValues: new[]
                {
                    new BlendShapeMapping("Smile", 1.0f, "Face"),
                    new BlendShapeMapping("Blink", 0.25f, "Face"),
                },
                phonemeOverrides: smilePhonemeOverrides,
                suppressedExpressionIds: smileSuppresses,
                overlayOverrides: smileOverlayOverrides);
            var angry = new Expression(
                id: "angry",
                name: "Angry",
                layer: "emotion",
                transitionDuration: 0.2f,
                transitionCurve: TransitionCurve.Linear,
                blendShapeValues: new[]
                {
                    new BlendShapeMapping("Angry", 1.0f, "Face"),
                });

            Expression[] expressions;
            if (!includeAngry)
            {
                expressions = new[] { smile };
            }
            else
            {
                expressions = angryFirst ? new[] { angry, smile } : new[] { smile, angry };
            }

            return new FacialProfile(
                schemaVersion: "1.0.0",
                layers: new[]
                {
                    new LayerDefinition("emotion", layerPriority, ExclusionMode.LastWins),
                },
                expressions: expressions,
                layerInputSources: new[]
                {
                    new[] { new InputSourceDeclaration(inputSourceId, null) },
                },
                baseExpression: baseExpression);
        }
    }
}
