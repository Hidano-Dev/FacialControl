using System;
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
    /// 抑止だけに登録される状態入力源（<see cref="LayerUseCase.RegisterSuppressionStateSource"/>。Play の Timeline の state sink）の
    /// 表情が、抑止リスト（HID-531）の抑止元として効くことを確かめる（HID-546）。
    /// </summary>
    /// <remarks>
    /// 状態入力源はレイヤー入力源ではないので Aggregator には Tick されない。LayerUseCase が 1 フレームに 1 回 Tick し、
    /// その適用度を抑止の計算に入れる（Edit プレビューでレイヤーへ後付けした state sink と同じ進み方）。
    /// </remarks>
    [TestFixture]
    [SmallTest]
    public class LayerUseCaseSuppressionStateSourceTests : SizedTestFixture
    {
        private static readonly string[] BlendShapeNames = { "bs_angry", "bs_blink" };
        private const int BsBlink = 1;

        private sealed class TestTriggerSource : ExpressionTriggerInputSourceBase
        {
            public TestTriggerSource(string id, FacialProfile profile)
                : base(InputSourceId.Parse(id), BlendShapeNames.Length, 8, ExclusionMode.LastWins, BlendShapeNames, profile)
            {
            }
        }

        /// <summary>
        /// 適用度を外の出どころから返す状態入力源（Play の Timeline の state sink が、Director の時刻で計算する再生器の値を返すのを模す）。
        /// </summary>
        private sealed class ExternalWeightStateSource : ExpressionTriggerInputSourceBase, IExpressionWeightSource
        {
            public float AngryWeight;

            public ExternalWeightStateSource(FacialProfile profile)
                : base(InputSourceId.Parse("timeline-state"), BlendShapeNames.Length, 8, ExclusionMode.LastWins, BlendShapeNames, profile)
            {
            }

            bool IExpressionWeightSource.TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = expressionId == "angry" ? AngryWeight : 0f;
                return true;
            }
        }

        /// <summary>angry（emotion。遷移 0.2 秒）が blink（eye。遷移なし）を抑止する。</summary>
        private static FacialProfile BuildProfile()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("eye", 1, ExclusionMode.Blend),
            };
            var expressions = new[]
            {
                new Expression("angry", "angry", "emotion", 0.2f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_angry", 1f) },
                    suppressedExpressionIds: new[] { "blink" }),
                new Expression("blink", "blink", "eye", 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_blink", 1f) }),
            };
            return new FacialProfile("1.0", layers, expressions);
        }

        private sealed class Rig : IDisposable
        {
            public readonly FacialProfile Profile;
            public readonly TestTriggerSource Eye;
            public readonly TestTriggerSource State;
            public readonly LayerUseCase UseCase;

            public Rig()
            {
                Profile = BuildProfile();
                Eye = new TestTriggerSource("eye-trigger", Profile);
                State = new TestTriggerSource("timeline-state", Profile);
                UseCase = new LayerUseCase(Profile, new ExpressionUseCase(Profile), BlendShapeNames,
                    new List<(int, IInputSource)> { (1, Eye) }, new[] { "eye-trigger" });
                UseCase.RegisterSuppressionStateSource(State);
            }

            public void Dispose()
            {
                UseCase.Dispose();
            }
        }

        [Test]
        public void UpdateWeights_StateSourceExpressionHasSuppressionList_SuppressesLayerSourceExpression()
        {
            using var rig = new Rig();
            rig.Eye.TriggerOn("blink");
            rig.UseCase.UpdateWeights(0.05f);
            Assert.AreEqual(1f, rig.UseCase.BlendedOutputSpan[BsBlink], 1e-6f, "fixture: 抑止元が無い間は blink が出る");

            rig.State.TriggerOn("angry");
            for (int i = 0; i < 6; i++)
            {
                rig.UseCase.UpdateWeights(0.05f);
            }

            Assert.AreEqual(0f, rig.UseCase.BlendedOutputSpan[BsBlink], 1e-6f, "状態入力源の angry が遷移を終えると blink は止まる");
        }

        [Test]
        public void UpdateWeights_StateSourceInTransition_AdvancesOncePerFrameAndSuppressesByItsWeight()
        {
            using var rig = new Rig();
            rig.Eye.TriggerOn("blink");
            rig.State.TriggerOn("angry");

            rig.UseCase.UpdateWeights(0.05f);

            Assert.IsTrue(rig.State.TryGetExpressionWeight("angry", out float angry));
            Assert.AreEqual(0.25f, angry, 1e-5f, "状態入力源は 1 フレームに 1 回だけ進む（0.05 / 0.2）");
            Assert.AreEqual(0.75f, rig.UseCase.BlendedOutputSpan[BsBlink], 1e-5f, "このフレームの angry の適用度で blink を止める");
        }

        [Test]
        public void TryGetExpressionWeight_ExpressionOnlyInStateSource_ReturnsStateSourceWeight()
        {
            using var rig = new Rig();
            rig.State.TriggerOn("angry");
            for (int i = 0; i < 2; i++)
            {
                rig.UseCase.UpdateWeights(0.05f);
            }

            Assert.IsTrue(rig.UseCase.TryGetExpressionWeight("angry", out float weight));
            Assert.AreEqual(0.5f, weight, 1e-5f, "状態入力源にだけある表情の適用度も読める（目線バイアス等）");
        }

        [Test]
        public void UpdateWeights_StateSourceReturnsWeightAsInterface_SuppressesByThatWeight()
        {
            var profile = BuildProfile();
            var eye = new TestTriggerSource("eye-trigger", profile);
            var state = new ExternalWeightStateSource(profile) { AngryWeight = 0.4f };
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (1, eye) }, new[] { "eye-trigger" });
            useCase.RegisterSuppressionStateSource(state);
            eye.TriggerOn("blink");

            useCase.UpdateWeights(0.05f);

            Assert.AreEqual(0.6f, useCase.BlendedOutputSpan[BsBlink], 1e-5f,
                "状態入力源の適用度は IExpressionWeightSource として読む（スタックを Tick した値ではなく）");
            useCase.Dispose();
        }

        [Test]
        public void TryGetExpressionWeight_StateSourceWeightIsZero_ReturnsFalseWhenNoOtherSourceHandlesIt()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            useCase.RegisterSuppressionStateSource(new TestTriggerSource("timeline-state", profile));

            useCase.UpdateWeights(0.05f);

            Assert.IsFalse(useCase.TryGetExpressionWeight("angry", out float weight),
                "出ていない表情は、状態入力源があっても「扱う入力源なし」のまま");
            Assert.AreEqual(0f, weight);
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_StateSourceUnregistered_StopsSuppressing()
        {
            using var rig = new Rig();
            rig.Eye.TriggerOn("blink");
            rig.State.TriggerOn("angry");
            for (int i = 0; i < 6; i++)
            {
                rig.UseCase.UpdateWeights(0.05f);
            }

            rig.UseCase.UnregisterSuppressionStateSource(rig.State);
            rig.UseCase.UpdateWeights(0.05f);

            Assert.AreEqual(1f, rig.UseCase.BlendedOutputSpan[BsBlink], 1e-6f, "登録を外した状態入力源は抑止元にならない");
        }

        [Test]
        public void Apply_RecordedStateSourceSuppression_ReplayMatchesLiveBitExactly()
        {
            using var rig = new Rig();
            SourceOutputFrame frame = rig.UseCase.StartSourceOutputCapture();
            DownstreamConfigSnapshot snapshot = rig.UseCase.CreateDownstreamConfigSnapshot();
            var replay = new SourceOutputReplayPipeline(snapshot, BlendShapeNames, snapshot.BaseValues);
            rig.Eye.TriggerOn("blink");

            for (int f = 0; f < 16; f++)
            {
                if (f == 2)
                {
                    rig.State.TriggerOn("angry");
                }
                else if (f == 9)
                {
                    rig.State.TriggerOff("angry");
                }

                rig.UseCase.UpdateWeights(0.05f);
                replay.Apply(frame);

                ReadOnlySpan<float> live = rig.UseCase.BlendedOutputSpan;
                ReadOnlySpan<float> replayed = replay.Output;
                for (int k = 0; k < live.Length; k++)
                {
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(live[k]), BitConverter.SingleToInt32Bits(replayed[k]),
                        $"frame {f} index {k}: live {live[k]} replay {replayed[k]}");
                }

                foreach (string id in new[] { "angry", "blink" })
                {
                    bool liveFound = rig.UseCase.TryGetExpressionWeight(id, out float liveWeight);
                    bool replayFound = replay.TryGetExpressionWeight(id, out float replayWeight);
                    Assert.AreEqual(liveFound, replayFound, $"frame {f} {id} found");
                    Assert.AreEqual(BitConverter.SingleToInt32Bits(liveWeight), BitConverter.SingleToInt32Bits(replayWeight),
                        $"frame {f} {id}: live {liveWeight} replay {replayWeight}");
                }
            }
        }
    }
}
