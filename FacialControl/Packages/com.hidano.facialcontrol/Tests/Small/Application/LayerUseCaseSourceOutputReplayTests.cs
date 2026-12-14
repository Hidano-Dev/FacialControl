using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Tests.EditMode.Application
{
    /// <summary>
    /// 記録した「入力源ごとの出力」の再生（HID-582）を確かめる。
    /// 下流（レイヤー内の和と clamp・OverrideMask・レイヤー間の合成・抑止）は記録の開始時の設定で、ライブと同じ計算で作り直す。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class LayerUseCaseSourceOutputReplayTests : SizedTestFixture
    {
        private static readonly string[] BlendShapeNames = { "bs_smile", "bs_open", "bs_blink", "bs_angry" };
        private const int BsSmile = 0;
        private const int BsOpen = 1;
        private const int BsBlink = 2;

        /// <summary>REC を参照しない、利用者が書いた想定の入力源（値・validity・Expression の適用度を外から変えられる）。</summary>
        private sealed class UserWrittenSource : IInputSource, IExpressionWeightSource
        {
            private readonly int _index;
            public float Value;
            public bool Valid = true;
            public string WeightExpressionId;
            public float ExpressionWeight;

            public UserWrittenSource(int index)
            {
                _index = index;
                var mask = new BitArray(BlendShapeNames.Length);
                mask[index] = true;
                ContributeMask = mask;
            }

            public string Id => "user-written";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => BlendShapeNames.Length;
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                if (!Valid)
                {
                    return false;
                }

                output[_index] = Value;
                return true;
            }

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = 0f;
                if (WeightExpressionId == null || !string.Equals(expressionId, WeightExpressionId, StringComparison.Ordinal))
                {
                    return false;
                }

                weight = ExpressionWeight;
                return true;
            }
        }

        /// <summary>補間率を出す入力源（Overlay の差し替え先を模す）。</summary>
        private sealed class CoverageSource : IInputSource, IBlendCoverageSource
        {
            public float Value;
            public float Coverage;
            public bool Valid = true;

            public string Id => "coverage";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => BlendShapeNames.Length;
            public BitArray ContributeMask { get; } = new BitArray(new[] { false, true, false, false });
            public bool ProvidesBlendCoverage => true;

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                if (!Valid)
                {
                    return false;
                }

                output[BsOpen] = Value;
                return true;
            }

            public void WriteBlendCoverage(Span<float> coverage)
            {
                coverage[BsOpen] = Coverage;
            }
        }

        private sealed class TestTriggerSource : ExpressionTriggerInputSourceBase
        {
            public TestTriggerSource(string id, FacialProfile profile)
                : base(InputSourceId.Parse(id), BlendShapeNames.Length, 8, ExclusionMode.LastWins, BlendShapeNames, profile)
            {
            }
        }

        private static FacialProfile BuildProfile()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("mouth", 1, ExclusionMode.Blend),
                new LayerDefinition("eye", 2, ExclusionMode.Blend),
            };
            var expressions = new[]
            {
                new Expression("smile", "smile", "emotion", 0.1f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_smile", 1f) },
                    overrideMask: (LayerOverrideMask)(1 << 1),
                    suppressedExpressionIds: new[] { "blink" }),
                new Expression("angry", "angry", "emotion", 0.05f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_angry", 1f), new BlendShapeMapping("bs_open", 0.3f) }),
                new Expression("blink", "blink", "eye", 0.08f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_blink", 1f) }),
            };
            return new FacialProfile("1.0", layers, expressions,
                baseExpression: new[] { new BlendShapeSnapshot(string.Empty, "bs_open", 0.2f) });
        }

        private sealed class Rig : IDisposable
        {
            public readonly FacialProfile Profile;
            public readonly ExpressionUseCase Expressions;
            public readonly TestTriggerSource Emotion;
            public readonly TestTriggerSource Eye;
            public readonly UserWrittenSource User;
            public readonly CoverageSource Coverage;
            public readonly LayerUseCase UseCase;

            public Rig()
            {
                Profile = BuildProfile();
                Expressions = new ExpressionUseCase(Profile);
                Emotion = new TestTriggerSource("emotion-trigger", Profile);
                Eye = new TestTriggerSource("eye-trigger", Profile);
                User = new UserWrittenSource(BsSmile);
                Coverage = new CoverageSource();
                UseCase = new LayerUseCase(Profile, Expressions, BlendShapeNames,
                    new List<(int, IInputSource)> { (0, Emotion), (1, Coverage), (1, User), (2, Eye) },
                    new[] { "emotion-trigger", "coverage", "mine", "eye-trigger" });
            }

            public void Dispose()
            {
                UseCase.Dispose();
            }
        }

        // 記録中の 1 フレームの操作（表情・値・validity・weight を変える）。
        private static void Drive(Rig rig, int frame)
        {
            switch (frame)
            {
                case 1:
                    rig.Emotion.TriggerOn("smile");
                    rig.User.Value = 0.4f;
                    rig.User.WeightExpressionId = "smile";
                    rig.User.ExpressionWeight = 0.3f;
                    break;
                case 3:
                    rig.Eye.TriggerOn("blink");
                    rig.Coverage.Value = 0.9f;
                    rig.Coverage.Coverage = 0.5f;
                    break;
                case 5:
                    rig.Expressions.Activate(rig.Profile.Expressions.Span[1]);
                    rig.UseCase.SetLayerWeight("mouth", 0.6f);
                    break;
                case 8:
                    rig.User.Valid = false;
                    rig.Coverage.Valid = false;
                    break;
                case 10:
                    rig.Emotion.TriggerOff("smile");
                    rig.User.Valid = true;
                    rig.User.Value = 0.8f;
                    rig.User.ExpressionWeight = 0.9f;
                    break;
                case 13:
                    rig.Expressions.Deactivate(rig.Profile.Expressions.Span[1]);
                    rig.Coverage.Valid = true;
                    rig.UseCase.SetLayerWeight("eye", 0.25f);
                    break;
                case 16:
                    rig.Eye.TriggerOff("blink");
                    rig.User.Valid = false;
                    break;
            }
        }

        private static float DeltaTimeOf(int frame)
        {
            return frame % 3 == 0 ? 0.033f : 0.016f;
        }

        private static void AssertBitEqual(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string message)
        {
            Assert.AreEqual(expected.Length, actual.Length, message);
            for (int k = 0; k < expected.Length; k++)
            {
                Assert.AreEqual(
                    BitConverter.SingleToInt32Bits(expected[k]),
                    BitConverter.SingleToInt32Bits(actual[k]),
                    $"{message}: index {k} expected {expected[k]} but was {actual[k]}");
            }
        }

        [Test]
        public void Apply_RecordedFrames_OutputAndExpressionWeightsMatchLiveBitExactly()
        {
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            var replay = new SourceOutputReplayPipeline(snapshot, BlendShapeNames, snapshot.BaseValues);

            for (int f = 0; f < 24; f++)
            {
                Drive(rig, f);
                rig.UseCase.UpdateWeights(DeltaTimeOf(f));
                replay.Apply(frame);

                AssertBitEqual(rig.UseCase.BlendedOutputSpan, replay.Output, $"frame {f}");
                foreach (string id in new[] { "smile", "angry", "blink", "unknown" })
                {
                    bool liveFound = rig.UseCase.TryGetExpressionWeight(id, out float liveWeight);
                    bool replayFound = replay.TryGetExpressionWeight(id, out float replayWeight);
                    Assert.AreEqual(liveFound, replayFound, $"frame {f} {id} found");
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(liveWeight), BitConverter.SingleToInt32Bits(replayWeight),
                        $"frame {f} {id}: live {liveWeight} replay {replayWeight}");
                }
            }
        }

        [Test]
        public void ApplyRecordedFrame_OtherUseCaseWithChangedProfile_UsesSnapshotSettingsAndMapsByName()
        {
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();

            // 再生側は別の Profile（優先度・OverrideMask・抑止リストが違う）で、BlendShape の並びも違い、記録に無い BlendShape もある。
            var otherNames = new[] { "bs_extra", "bs_angry", "bs_blink", "bs_open", "bs_smile" };
            var otherProfile = new FacialProfile("1.0",
                new[]
                {
                    new LayerDefinition("eye", 0, ExclusionMode.LastWins),
                    new LayerDefinition("emotion", 5, ExclusionMode.Blend),
                },
                new[] { new Expression("smile", "smile", "emotion") },
                baseExpression: new[] { new BlendShapeSnapshot(string.Empty, "bs_extra", 0.7f) });
            var player = new LayerUseCase(otherProfile, new ExpressionUseCase(otherProfile), otherNames);
            player.StartSourceOutputReplay(snapshot);

            for (int f = 0; f < 20; f++)
            {
                Drive(rig, f);
                rig.UseCase.UpdateWeights(DeltaTimeOf(f));
                player.UpdateWeights(DeltaTimeOf(f));
                player.ApplyRecordedFrame(frame);

                ReadOnlySpan<float> live = rig.UseCase.BlendedOutputSpan;
                ReadOnlySpan<float> replayed = player.BlendedOutputSpan;
                Assert.AreEqual(0.7f, replayed[0], "記録に無い BlendShape は今のベース値のまま");
                for (int i = 1; i < otherNames.Length; i++)
                {
                    int liveIndex = Array.IndexOf(BlendShapeNames, otherNames[i]);
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(live[liveIndex]), BitConverter.SingleToInt32Bits(replayed[i]),
                        $"frame {f} {otherNames[i]}");
                }
            }

            player.Dispose();
        }

        [Test]
        public void ApplyRecordedFrame_SourceInvalidatedWhileRecording_ReplaysTheInvalidation()
        {
            // HID-578: 記録中に入力源が無効になったことも再生される（値を保ち続けない）。
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            var replay = new SourceOutputReplayPipeline(snapshot, BlendShapeNames, snapshot.BaseValues);
            rig.User.Value = 0.6f;

            rig.UseCase.UpdateWeights(0.016f);
            replay.Apply(frame);
            Assert.AreEqual(0.6f, replay.Output[BsSmile], 1e-6f, "fixture: 有効な間は値が出る");

            rig.User.Valid = false;
            rig.UseCase.UpdateWeights(0.016f);
            replay.Apply(frame);

            Assert.IsFalse(frame.IsSlotValid(1, 2), "fixture: 無効化が記録されている");
            Assert.AreEqual(0f, replay.Output[BsSmile], "無効化したフレームは値が消える");
            AssertBitEqual(rig.UseCase.BlendedOutputSpan, replay.Output, "invalidated frame");
        }

        [Test]
        public void TryGetExpressionWeight_WhileReplaying_ReadsRecordedAnalogWeightAndAppliesRecordedSuppression()
        {
            // HID-579: 再生中も、アナログ入力源の Expression の適用度が読め、抑止（と目線バイアス）がそれで動く。
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            rig.User.WeightExpressionId = "smile";
            rig.User.ExpressionWeight = 0.4f;
            rig.Eye.TriggerOn("blink");
            for (int i = 0; i < 4; i++)
            {
                rig.UseCase.UpdateWeights(0.05f);
            }

            // 再生側には入力源が 1 本も無い（値は記録からしか来ない）。
            var otherProfile = BuildProfile();
            var player = new LayerUseCase(otherProfile, new ExpressionUseCase(otherProfile), BlendShapeNames);
            player.StartSourceOutputReplay(snapshot);
            player.ApplyRecordedFrame(frame);

            Assert.IsTrue(player.TryGetExpressionWeight("smile", out float smile));
            Assert.AreEqual(0.4f, smile, 1e-6f, "アナログ入力源の適用度を記録から読む");
            Assert.IsTrue(player.TryGetExpressionWeight("blink", out float blink));
            Assert.AreEqual(1f * (1f - 0.4f), blink, 1e-5f, "smile の適用度で blink が止められる");
            Assert.AreEqual(0.6f, player.BlendedOutputSpan[BsBlink], 1e-5f, "抑止が出力にも効く");
            player.Dispose();
        }

        [Test]
        public void StopSourceOutputReplay_AfterReplay_ReturnsToLiveOutput()
        {
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            rig.User.Value = 0.6f;
            rig.UseCase.UpdateWeights(0.016f);
            var recorded = new SourceOutputFrame(0, 0, 0, null);
            recorded.CopyFrom(frame);
            rig.UseCase.StopSourceOutputCapture();

            rig.UseCase.StartSourceOutputReplay(snapshot);
            rig.User.Value = 0.1f;
            rig.UseCase.UpdateWeights(0.016f);
            rig.UseCase.ApplyRecordedFrame(recorded);
            Assert.IsTrue(rig.UseCase.IsReplayingSourceOutput);
            Assert.AreEqual(0.6f, rig.UseCase.BlendedOutputSpan[BsSmile], 1e-6f, "再生中は記録の値");
            Assert.AreEqual(0.1f, rig.UseCase.LiveBlendedOutputSpan[BsSmile], 1e-6f, "ライブの入力源は回り続ける");

            rig.UseCase.StopSourceOutputReplay();

            Assert.IsFalse(rig.UseCase.IsReplayingSourceOutput);
            Assert.AreEqual(0.1f, rig.UseCase.BlendedOutputSpan[BsSmile], 1e-6f, "停止するとライブの出力に戻る");
        }

        [Test]
        public void StartSourceOutputReplay_BeforeFirstFrame_OutputsCurrentBaseValues()
        {
            using var rig = new Rig();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            rig.User.Value = 0.6f;
            rig.UseCase.UpdateWeights(0.016f);

            rig.UseCase.StartSourceOutputReplay(snapshot);

            CollectionAssert.AreEqual(new[] { 0f, 0.2f, 0f, 0f }, rig.UseCase.BlendedOutputSpan.ToArray());
        }

        [Test]
        public void ApplyRecordedFrame_SteadyState_DoesNotAllocate()
        {
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            for (int f = 0; f < 6; f++)
            {
                Drive(rig, f);
                rig.UseCase.UpdateWeights(DeltaTimeOf(f));
            }

            var otherProfile = BuildProfile();
            var player = new LayerUseCase(otherProfile, new ExpressionUseCase(otherProfile), BlendShapeNames);
            player.StartSourceOutputReplay(snapshot);

            long allocated = Hidano.FacialControl.Tests.Shared.ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    player.UpdateWeights(0.016f);
                    player.ApplyRecordedFrame(frame);
                    player.TryGetExpressionWeight("smile", out _);
                    player.TryGetExpressionWeight("blink", out _);
                },
                iterations: 120,
                warmupIterations: 4);

            Assert.AreEqual(0L, allocated, "再生の毎フレーム処理はヒープ確保をしない");
            player.Dispose();
        }
    }
}
