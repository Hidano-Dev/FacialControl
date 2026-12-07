using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Domain.Services;
using Hidano.FacialControl.Timeline.Tracks;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    [SmallTest]
    public sealed class TimelineBakeServiceTests : SizedTestFixture
    {
        [Test]
        public void Bake_WhenClipBoundariesAreOffGrid_ContainsKeysAtExactEventTimes()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                FacialExpressionTrack track = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.25d);

                var bake = Editor.TimelineBakeService.Bake(timeline, profile);
                BlendShapeCurve curve = FindCurve(bake, track.name, "Smile");

                Assert.That(ContainsKeyAtTime(curve.Curve, 0.025f), Is.True);
                Assert.That(ContainsKeyAtTime(curve.Curve, 0.275f), Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void Bake_WithLinearTransition_MatchesLiveTransitionAtArbitrarySampleTimes()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                const float transitionDuration = 0.25f;
                FacialProfile profile = CreateProfile(transitionDuration);
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                BlendShapeCurve curve = FindCurve(bake, "Expressions", "Smile");

                float[] sampleTimes =
                {
                    0.025f,
                    0.0833333f,
                    0.1500000f,
                    0.2416667f,
                    0.3000000f,
                    0.4416667f,
                    0.5250000f,
                    0.6083333f,
                    0.7083333f,
                    0.7750000f,
                };

                for (int i = 0; i < sampleTimes.Length; i++)
                {
                    float time = sampleTimes[i];
                    float expected = SimulateLiveLinearValue(profile, time, transitionDuration);
                    float actual = curve.Curve.Evaluate(time);
                    Assert.That(actual, Is.EqualTo(expected).Within(0.0001f), $"t={time}");
                }
            }
            finally
            {
                if (bake != null)
                {
                    UnityEngine.Object.DestroyImmediate(bake);
                }

                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void Bake_ContributeMask_CoversOnlyActiveExpressionBlendShapesWhileActive()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                var profile = new FacialProfile(
                    schemaVersion: "1.0.0",
                    layers: new[] { new LayerDefinition("Expressions", 0, ExclusionMode.LastWins) },
                    expressions: new[]
                    {
                        new Expression("smile", "Smile", "Expressions", 0.1f, TransitionCurve.Linear, new[] { new BlendShapeMapping("Smile", 1f) }),
                        new Expression("frown", "Frown", "Expressions", 0.1f, TransitionCurve.Linear, new[] { new BlendShapeMapping("Frown", 1f) }),
                    });
                CreateExpressionTrack(timeline, start: 0.2d, duration: 0.4d);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                BlendShapeCurve smile = FindCurve(bake, "Expressions", "Smile");
                BlendShapeCurve frown = FindCurve(bake, "Expressions", "Frown");

                // 録画時の trigger 入力源と同じく、表情の無い区間はどの BlendShape にも寄与しない（下位レイヤーを 0 で上書きしない。HID-295）。
                Assert.That(smile.ContributesAt(0.1f), Is.False, "表情の前");
                Assert.That(smile.ContributesAt(0.3f), Is.True, "smile の間");
                Assert.That(frown.ContributesAt(0.3f), Is.False, "アクティブな表情に含まれない BlendShape");
                Assert.That(smile.ContributesAt(0.62f), Is.True, "抜けの遷移の間は寄与する");
                Assert.That(smile.ContributesAt(0.9f), Is.False, "表情が抜けて遷移も終わった後");
                Assert.That(frown.ContributesAt(0.9f), Is.False);
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_ContributeMask_FirstEventInsideFirstSample_DoesNotContributeBeforeIt()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.1f);
                CreateExpressionTrack(timeline, start: 0.01d, duration: 0.3d);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                BlendShapeCurve smile = FindCurve(bake, "Expressions", "Smile");

                Assert.That(smile.ContributesAt(0f), Is.False, "t=0");
                Assert.That(smile.ContributesAt(0.005f), Is.False, "最初のイベントの前");
                Assert.That(smile.ContributesAt(0.05f), Is.True, "最初のイベントの後");
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_StartsActiveClipAtTimelineStart_IsFullyActiveFromZeroAndTransitionsOutAtEnd()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                FacialExpressionTrack track = CreateExpressionTrack(timeline, start: 0d, duration: 0.50d);
                SetStartsActive(track, true);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                AnimationCurve curve = FindCurve(bake, "Expressions", "Smile").Curve;

                // REC 再生が録画開始時のスタックを遷移なしで反映するのと同じく、t=0 から重み 1。
                Assert.That(curve.Evaluate(0f), Is.EqualTo(1f).Within(0.0001f), "t=0");
                Assert.That(curve.Evaluate(0.0083333f), Is.EqualTo(1f).Within(0.0001f), "最初のフレーム");
                Assert.That(curve.Evaluate(0.30f), Is.EqualTo(1f).Within(0.0001f), "Clip の途中");
                // 空スタックへの解放は既定の解放時間（Expression.DefaultTransitionDuration = 1/15 s）で抜ける（REC 再生と同じ基底の挙動）。
                Assert.That(curve.Evaluate(0.5f + 1f / 30f), Is.EqualTo(0.5f).Within(0.001f), "Clip の終端からは通常どおり遷移で抜ける");
                Assert.That(curve.Evaluate(0.80f), Is.EqualTo(0f).Within(0.0001f));
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_StartsActiveClipAfterOtherTimeZeroEvent_StillAppliedWithoutTransition()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                var profile = new FacialProfile(
                    schemaVersion: "1.0.0",
                    layers: new[] { new LayerDefinition("Expressions", 0, ExclusionMode.LastWins) },
                    expressions: new[]
                    {
                        new Expression("smile", "Smile", "Expressions", 0.25f, TransitionCurve.Linear,
                            new[] { new BlendShapeMapping("Smile", 1f) }),
                        new Expression("angry", "Angry", "Expressions", 0.25f, TransitionCurve.Linear,
                            new[] { new BlendShapeMapping("Angry", 1f) }),
                    });

                // ルートの t=0 の通常の Clip（angry）が、子 Lane の StartsActive の Clip（smile）より先に集められる並び。
                FacialExpressionTrack root = timeline.CreateTrack<FacialExpressionTrack>(null, "Expressions");
                TimelineClip angryClip = root.CreateClip<FacialExpressionClip>();
                angryClip.start = 0d;
                angryClip.duration = 1.0d;
                ((FacialExpressionClip)angryClip.asset).ExpressionId = "angry";

                var lane = timeline.CreateTrack<FacialExpressionTrack>(root, "Expressions Lane 1");
                TimelineClip smileClip = lane.CreateClip<FacialExpressionClip>();
                smileClip.start = 0d;
                smileClip.duration = 1.0d;
                var smileAsset = (FacialExpressionClip)smileClip.asset;
                smileAsset.ExpressionId = "smile";
                smileAsset.StartsActive = true;

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                AnimationCurve smile = FindCurve(bake, "Expressions", "Smile").Curve;
                AnimationCurve angry = FindCurve(bake, "Expressions", "Angry").Curve;

                Assert.That(smile.Evaluate(0f), Is.EqualTo(1f).Within(0.0001f), "StartsActive のスタックは t=0 の他のイベントより先に反映する");
                Assert.That(angry.Evaluate(0f), Is.EqualTo(0f).Within(0.0001f));
                Assert.That(angry.Evaluate(0.125f), Is.EqualTo(0.5f).Within(0.0001f), "通常の Clip は反映したスタックの上から遷移する");
                Assert.That(smile.Evaluate(0.125f), Is.EqualTo(0.5f).Within(0.0001f));
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_StartsActiveClipNotAtTimelineStart_TransitionsInAsUsual()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                FacialExpressionTrack track = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                SetStartsActive(track, true);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                AnimationCurve curve = FindCurve(bake, "Expressions", "Smile").Curve;

                Assert.That(curve.Evaluate(0.025f), Is.EqualTo(0f).Within(0.0001f), "先頭以外から始まる Clip では無視する");
                Assert.That(curve.Evaluate(0.15f), Is.EqualTo(0.5f).Within(0.0001f));
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_ClipAtTimelineStartWithoutStartsActive_TransitionsInFromZero()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;
            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                CreateExpressionTrack(timeline, start: 0d, duration: 0.50d);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                AnimationCurve curve = FindCurve(bake, "Expressions", "Smile").Curve;

                Assert.That(curve.Evaluate(0f), Is.EqualTo(0f).Within(0.0001f), "既定は従来どおり 0 から遷移する");
                Assert.That(curve.Evaluate(0.125f), Is.EqualTo(0.5f).Within(0.0001f));
            }
            finally
            {
                DestroyAll(bake, timeline);
            }
        }

        [Test]
        public void Bake_IncludesStateEventsAndMergedValueChannels()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;

            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                FacialExpressionTrack expressionTrack = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                expressionTrack.name = "Expressions";

                FacialValueTrack analogTrack = timeline.CreateTrack<FacialValueTrack>(null, "Analog");
                analogTrack.ChannelSubId = "analog-main";
                analogTrack.ChannelKind = FacialValueChannelKind.Analog;
                TimelineClip analogClip = analogTrack.CreateClip<FacialValueClip>();
                analogClip.start = 0.10d;
                analogClip.duration = 0.30d;
                ((FacialValueClip)analogClip.asset).Axes = new[]
                {
                    AnimationCurve.Linear(0f, 0f, 0.30f, 0.6f),
                    AnimationCurve.Linear(0f, 1f, 0.30f, -1f),
                };

                FacialValueTrack gazeTrack = timeline.CreateTrack<FacialValueTrack>(null, "Gaze");
                gazeTrack.ChannelSubId = "gaze-main";
                gazeTrack.ChannelKind = FacialValueChannelKind.Gaze;
                TimelineClip gazeClip = gazeTrack.CreateClip<FacialValueClip>();
                gazeClip.start = 0.20d;
                gazeClip.duration = 0.25d;
                ((FacialValueClip)gazeClip.asset).Axes = new[]
                {
                    AnimationCurve.Linear(0f, -1f, 0.25f, 1f),
                    AnimationCurve.Linear(0f, 1f, 0.25f, -1f),
                };

                bake = Editor.TimelineBakeService.Bake(timeline, profile);

                Assert.That(bake.StateEvents, Has.Length.EqualTo(2));
                Assert.That(bake.StateEvents[0].TimeSeconds, Is.EqualTo(0.025d).Within(1e-9d));
                Assert.That(bake.StateEvents[0].ExpressionId, Is.EqualTo("smile"));
                Assert.That(bake.StateEvents[1].TimeSeconds, Is.EqualTo(0.525d).Within(1e-9d));
                Assert.That(bake.StateEvents[1].Kind, Is.EqualTo(TimelineStateEvent.KindOff));

                Assert.That(bake.ValueBakes, Has.Length.EqualTo(2));

                ValueChannelBake analogBake = FindValueBake(bake, "analog-main");
                Assert.That(analogBake.IsGaze, Is.False);
                Assert.That(analogBake.Axes, Has.Length.EqualTo(2));
                Assert.That(analogBake.Axes[0].Evaluate(0.05f), Is.EqualTo(0f).Within(0.0001f));
                Assert.That(analogBake.Axes[0].Evaluate(0.25f), Is.EqualTo(0.3f).Within(0.02f));
                Assert.That(analogBake.Axes[0].Evaluate(0.45f), Is.EqualTo(0f).Within(0.0001f));

                ValueChannelBake gazeBake = FindValueBake(bake, "gaze-main");
                Assert.That(gazeBake.IsGaze, Is.True);
                Assert.That(gazeBake.Axes, Has.Length.EqualTo(2));
                Assert.That(gazeBake.Axes[0].Evaluate(0.20f), Is.EqualTo(-1f).Within(0.0001f));
                Assert.That(gazeBake.Axes[0].Evaluate(0.325f), Is.EqualTo(0f).Within(0.02f));
                Assert.That(gazeBake.Axes[0].Evaluate(0.46f), Is.EqualTo(0f).Within(0.0001f));
            }
            finally
            {
                if (bake != null)
                {
                    UnityEngine.Object.DestroyImmediate(bake);
                }

                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void Bake_SameInputTwice_ProducesDeterministicBakeData()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset firstBake = null;
            FacialTimelineBakeAsset secondBake = null;

            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                FacialValueTrack analogTrack = timeline.CreateTrack<FacialValueTrack>(null, "Analog");
                analogTrack.ChannelSubId = "analog-main";
                analogTrack.ChannelKind = FacialValueChannelKind.Analog;
                TimelineClip analogClip = analogTrack.CreateClip<FacialValueClip>();
                analogClip.start = 0.10d;
                analogClip.duration = 0.20d;
                ((FacialValueClip)analogClip.asset).Axes = new[]
                {
                    AnimationCurve.Linear(0f, 0f, 0.20f, 1f),
                };

                firstBake = Editor.TimelineBakeService.Bake(timeline, profile);
                secondBake = Editor.TimelineBakeService.Bake(timeline, profile);

                Assert.That(secondBake.SourceHashHex, Is.EqualTo(firstBake.SourceHashHex));
                Assert.That(secondBake.StateEvents, Has.Length.EqualTo(firstBake.StateEvents.Length));
                Assert.That(secondBake.ValueBakes, Has.Length.EqualTo(firstBake.ValueBakes.Length));

                BlendShapeCurve firstCurve = FindCurve(firstBake, "Expressions", "Smile");
                BlendShapeCurve secondCurve = FindCurve(secondBake, "Expressions", "Smile");
                Assert.That(secondCurve.Curve.keys, Is.EqualTo(firstCurve.Curve.keys));

                ValueChannelBake firstValueBake = FindValueBake(firstBake, "analog-main");
                ValueChannelBake secondValueBake = FindValueBake(secondBake, "analog-main");
                Assert.That(secondValueBake.Axes[0].keys, Is.EqualTo(firstValueBake.Axes[0].keys));
            }
            finally
            {
                if (firstBake != null)
                {
                    UnityEngine.Object.DestroyImmediate(firstBake);
                }

                if (secondBake != null)
                {
                    UnityEngine.Object.DestroyImmediate(secondBake);
                }

                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void IsStale_WhenValueTrackChanges_ReturnsTrue()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;

            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                FacialValueTrack valueTrack = timeline.CreateTrack<FacialValueTrack>(null, "Analog");
                valueTrack.ChannelSubId = "analog-main";
                valueTrack.ChannelKind = FacialValueChannelKind.Analog;
                TimelineClip clip = valueTrack.CreateClip<FacialValueClip>();
                clip.start = 0.0d;
                clip.duration = 0.25d;
                ((FacialValueClip)clip.asset).Axes = new[]
                {
                    AnimationCurve.Linear(0f, 0f, 0.25f, 0.5f),
                };

                bake = Editor.TimelineBakeService.Bake(timeline, profile);
                Assert.That(Editor.TimelineBakeService.IsStale(timeline, profile, bake), Is.EqualTo(Editor.BakeStaleReason.None));

                ((FacialValueClip)clip.asset).Axes = new[]
                {
                    AnimationCurve.Linear(0f, 0f, 0.25f, 0.75f),
                };

                Assert.That(Editor.TimelineBakeService.IsStale(timeline, profile, bake), Is.EqualTo(Editor.BakeStaleReason.TimelineChanged));
            }
            finally
            {
                if (bake != null)
                {
                    UnityEngine.Object.DestroyImmediate(bake);
                }

                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void Bake_WritesProfileContentHashHexMatchingRecalculationFromSameProfile()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialTimelineBakeAsset bake = null;

            try
            {
                FacialProfile profile = CreateProfile(transitionDuration: 0.25f);
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                bake = Editor.TimelineBakeService.Bake(timeline, profile);

                Assert.That(bake.ProfileContentHashHex, Is.Not.Empty);
                Assert.That(
                    bake.ProfileContentHashHex,
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHashHex(profile, Array.Empty<GazeChannel>())));
                Assert.That(
                    bake.SourceHashHex,
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeHashHex(timeline, profile, Array.Empty<GazeChannel>(), bake.SampleRate)));
            }
            finally
            {
                if (bake != null)
                {
                    UnityEngine.Object.DestroyImmediate(bake);
                }

                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void Bake_FromProfileAsset_WritesHashesIncludingGazeChannelsAndIsNotStale()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            FacialTimelineBakeAsset bake = null;

            try
            {
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                GazeChannel[] gazeChannels = CopyGazeChannels(profileAsset);

                bake = Editor.TimelineBakeService.Bake(timeline, profileAsset);

                FacialProfile profile = profileAsset.BuildFallbackProfile();
                Assert.That(bake.ProfileContentHashHex, Is.Not.Empty);
                Assert.That(
                    bake.ProfileContentHashHex,
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHashHex(profile, gazeChannels)));
                Assert.That(
                    bake.SourceHashHex,
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeHashHex(timeline, profile, gazeChannels, bake.SampleRate)));
                Assert.That(Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake), Is.EqualTo(Editor.BakeStaleReason.None));

                profileAsset.GazeChannels[0].leftEyeBonePath = "Head/LeftEye.changed";

                Assert.That(Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake), Is.EqualTo(Editor.BakeStaleReason.ProfileChanged));
            }
            finally
            {
                if (bake != null)
                {
                    UnityEngine.Object.DestroyImmediate(bake);
                }

                UnityEngine.Object.DestroyImmediate(profileAsset);
                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void UpdateBakeAsset_CopiesProfileContentHashHex()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            var target = ScriptableObject.CreateInstance<FacialTimelineBakeAsset>();

            try
            {
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                Editor.TimelineBakeService.UpdateBakeAsset(timeline, profileAsset, target);

                Assert.That(
                    target.ProfileContentHashHex,
                    Is.EqualTo(FacialTimelineHashCalculator.ComputeProfileContentHashHex(
                        profileAsset.BuildFallbackProfile(),
                        CopyGazeChannels(profileAsset))));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(profileAsset);
                UnityEngine.Object.DestroyImmediate(timeline);
            }
        }

        [Test]
        public void UpdateBakeAsset_WritesTargetBakeReferenceToAllFacialTracks()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            var target = ScriptableObject.CreateInstance<FacialTimelineBakeAsset>();

            try
            {
                FacialExpressionTrack root = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                FacialExpressionTrack child = timeline.CreateTrack<FacialExpressionTrack>(root, "Expressions Lane 1");
                FacialValueTrack value = timeline.CreateTrack<FacialValueTrack>(null, "Analog");

                Editor.TimelineBakeService.UpdateBakeAsset(timeline, profileAsset, target);

                Assert.That(root.Bake, Is.SameAs(target));
                Assert.That(child.Bake, Is.SameAs(target));
                Assert.That(value.Bake, Is.SameAs(target));
                Assert.That(FacialTimelineBakeLocator.Locate(timeline, null).Status, Is.EqualTo(BakeLocateStatus.Found));
            }
            finally
            {
                DestroyAll(target, profileAsset, timeline);
            }
        }

        [Test]
        public void IsStale_ProfileAssetChangedOnly_ReturnsProfileChanged()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            FacialTimelineBakeAsset bake = null;

            try
            {
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                bake = Editor.TimelineBakeService.Bake(timeline, profileAsset);

                profileAsset.Expressions[0].transitionDuration = 0.4f;

                Assert.That(
                    Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake),
                    Is.EqualTo(Editor.BakeStaleReason.ProfileChanged));
            }
            finally
            {
                DestroyAll(bake, profileAsset, timeline);
            }
        }

        [Test]
        public void IsStale_TimelineChangedOnly_ReturnsTimelineChanged()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            FacialTimelineBakeAsset bake = null;

            try
            {
                FacialExpressionTrack track = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                bake = Editor.TimelineBakeService.Bake(timeline, profileAsset);

                foreach (TimelineClip clip in track.GetClips())
                {
                    clip.start = 0.2d;
                }

                Assert.That(
                    Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake),
                    Is.EqualTo(Editor.BakeStaleReason.TimelineChanged));
            }
            finally
            {
                DestroyAll(bake, profileAsset, timeline);
            }
        }

        [Test]
        public void IsStale_ProfileAndTimelineBothChanged_ReturnsProfileChangedFirst()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            FacialTimelineBakeAsset bake = null;

            try
            {
                FacialExpressionTrack track = CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                bake = Editor.TimelineBakeService.Bake(timeline, profileAsset);

                profileAsset.Expressions[0].transitionDuration = 0.4f;
                foreach (TimelineClip clip in track.GetClips())
                {
                    clip.start = 0.2d;
                }

                Assert.That(
                    Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake),
                    Is.EqualTo(Editor.BakeStaleReason.ProfileChanged));
            }
            finally
            {
                DestroyAll(bake, profileAsset, timeline);
            }
        }

        [Test]
        public void IsStale_BakeWithoutProfileContentHash_ReturnsProfileChanged()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();
            FacialTimelineBakeAsset bake = null;

            try
            {
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);
                bake = Editor.TimelineBakeService.Bake(timeline, profileAsset);
                bake.ProfileContentHashHex = string.Empty;

                Assert.That(
                    Editor.TimelineBakeService.IsStale(timeline, profileAsset, bake),
                    Is.EqualTo(Editor.BakeStaleReason.ProfileChanged));
            }
            finally
            {
                DestroyAll(bake, profileAsset, timeline);
            }
        }

        [Test]
        public void IsStale_NullBake_ReturnsProfileChanged()
        {
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            FacialCharacterProfileSO profileAsset = CreateProfileAsset();

            try
            {
                CreateExpressionTrack(timeline, start: 0.025d, duration: 0.50d);

                Assert.That(
                    Editor.TimelineBakeService.IsStale(timeline, profileAsset, null),
                    Is.EqualTo(Editor.BakeStaleReason.ProfileChanged));
            }
            finally
            {
                DestroyAll(null, profileAsset, timeline);
            }
        }

        private static void DestroyAll(params UnityEngine.Object[] objects)
        {
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(objects[i]);
                }
            }
        }

        private static FacialCharacterProfileSO CreateProfileAsset()
        {
            var profileAsset = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            profileAsset.SchemaVersion = "1.0.0";
            profileAsset.Layers.Add(new LayerDefinitionSerializable
            {
                name = "Expressions",
                priority = 0,
                exclusionMode = ExclusionMode.LastWins,
            });
            profileAsset.Expressions.Add(new ExpressionSerializable
            {
                id = "smile",
                name = "Smile",
                layer = "Expressions",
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
            return profileAsset;
        }

        private static GazeChannel[] CopyGazeChannels(FacialCharacterProfileSO profileAsset)
        {
            var copy = new GazeChannel[profileAsset.GazeChannels.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = profileAsset.GazeChannels[i];
            }

            return copy;
        }

        private static float SimulateLiveLinearValue(FacialProfile profile, float time, float transitionDuration)
        {
            string[] blendShapeNames = { "Smile" };
            var source = new TestExpressionSource(
                InputSourceId.Parse("timeline:test"),
                blendShapeNames,
                profile,
                maxStackDepth: 4,
                exclusionMode: ExclusionMode.LastWins);

            if (time >= 0.025f)
            {
                source.TriggerOn("smile");
                source.Tick(Mathf.Min(time - 0.025f, transitionDuration));
            }

            if (time >= 0.525f)
            {
                source.TriggerOff("smile");
                source.Tick(Mathf.Min(time - 0.525f, transitionDuration));
            }
            else if (time > 0.275f)
            {
                source.Tick(time - 0.275f);
            }

            Span<float> values = stackalloc float[1];
            return source.TryWriteValues(values) ? values[0] : 0f;
        }

        private static FacialProfile CreateProfile(float transitionDuration)
        {
            return new FacialProfile(
                schemaVersion: "1.0.0",
                layers: new[]
                {
                    new LayerDefinition("Expressions", 0, ExclusionMode.LastWins),
                },
                expressions: new[]
                {
                    new Expression(
                        id: "smile",
                        name: "Smile",
                        layer: "Expressions",
                        transitionDuration: transitionDuration,
                        transitionCurve: TransitionCurve.Linear,
                        blendShapeValues: new[]
                        {
                            new BlendShapeMapping("Smile", 1f),
                        }),
                });
        }

        private static FacialExpressionTrack CreateExpressionTrack(TimelineAsset timeline, double start, double duration)
        {
            FacialExpressionTrack track = timeline.CreateTrack<FacialExpressionTrack>(null, "Expressions");
            TimelineClip clip = track.CreateClip<FacialExpressionClip>();
            clip.start = start;
            clip.duration = duration;
            ((FacialExpressionClip)clip.asset).ExpressionId = "smile";
            return track;
        }

        private static void SetStartsActive(FacialExpressionTrack track, bool startsActive)
        {
            foreach (TimelineClip clip in track.GetClips())
            {
                ((FacialExpressionClip)clip.asset).StartsActive = startsActive;
            }
        }

        private static BlendShapeCurve FindCurve(FacialTimelineBakeAsset bake, string layerName, string blendShapeName)
        {
            Assert.That(bake, Is.Not.Null);
            Assert.That(bake.ExpressionBakes, Is.Not.Null);

            for (int bakeIndex = 0; bakeIndex < bake.ExpressionBakes.Length; bakeIndex++)
            {
                ExpressionSourceBake expressionBake = bake.ExpressionBakes[bakeIndex];
                if (!string.Equals(expressionBake.LayerName, layerName, StringComparison.Ordinal))
                {
                    continue;
                }

                BlendShapeCurve[] curves = expressionBake.Curves ?? Array.Empty<BlendShapeCurve>();
                for (int curveIndex = 0; curveIndex < curves.Length; curveIndex++)
                {
                    if (string.Equals(curves[curveIndex].BlendShapeName, blendShapeName, StringComparison.Ordinal))
                    {
                        return curves[curveIndex];
                    }
                }
            }

            Assert.Fail($"Curve not found. layer={layerName}, blendShape={blendShapeName}");
            return null;
        }

        private static ValueChannelBake FindValueBake(FacialTimelineBakeAsset bake, string sub)
        {
            Assert.That(bake, Is.Not.Null);
            Assert.That(bake.ValueBakes, Is.Not.Null);

            for (int i = 0; i < bake.ValueBakes.Length; i++)
            {
                if (string.Equals(bake.ValueBakes[i].Sub, sub, StringComparison.Ordinal))
                {
                    return bake.ValueBakes[i];
                }
            }

            Assert.Fail($"Value bake not found. sub={sub}");
            return null;
        }

        private static bool ContainsKeyAtTime(AnimationCurve curve, float time)
        {
            Keyframe[] keys = curve.keys;
            for (int i = 0; i < keys.Length; i++)
            {
                if (Mathf.Abs(keys[i].time - time) <= 0.0001f)
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class TestExpressionSource : ExpressionTriggerInputSourceBase
        {
            public TestExpressionSource(
                InputSourceId id,
                IReadOnlyList<string> blendShapeNames,
                FacialProfile profile,
                int maxStackDepth,
                ExclusionMode exclusionMode)
                : base(
                    id,
                    blendShapeCount: blendShapeNames.Count,
                    maxStackDepth: maxStackDepth,
                    exclusionMode: exclusionMode,
                    blendShapeNames: blendShapeNames,
                    profile: profile)
            {
            }
        }
    }
}
