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
    /// トリガー型入力源をレイヤー別スタックで合成する（HID-418）ことを <see cref="LayerUseCase"/> 経由で確かめる。
    /// 同じ入力源を emotion / eye の 2 レイヤーが宣言した Profile で、smile（Layer=emotion）→ eyeclose（Layer=eye）の順に
    /// on にすると、ライブ・REC 再生の注入・REC のシークのどれでも「笑ったまま目を閉じる」になる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class LayerUseCasePerLayerTriggerStackTests : SizedTestFixture
    {
        private const string Emotion = "emotion";
        private const string Eye = "eye";
        private const int MouthSmile = 0;
        private const int EyeClose = 1;
        private const int MouthOpen = 2;

        private static readonly string[] BlendShapeNames = { "mouth_smile", "eye_close", "mouth_open" };

        private sealed class TriggerSource : ExpressionTriggerInputSourceBase
        {
            public TriggerSource(FacialProfile profile, ExclusionMode exclusionMode = ExclusionMode.LastWins, int maxStackDepth = 16)
                : base(InputSourceId.Parse("input"), BlendShapeNames.Length, maxStackDepth, exclusionMode, BlendShapeNames, profile)
            {
            }
        }

        /// <summary>
        /// 改修前の接続（入力源そのものを各レイヤーのスロットへ登録する）を再現するための素通しラッパー。
        /// トリガー型ではないので LayerUseCase は子スタックへ差し替えない。
        /// </summary>
        private sealed class LegacySharedSlot : IInputSource
        {
            private readonly IInputSource _inner;

            public LegacySharedSlot(IInputSource inner) => _inner = inner;

            public string Id => _inner.Id;
            public InputSourceType Type => _inner.Type;
            public int BlendShapeCount => _inner.BlendShapeCount;
            public BitArray ContributeMask => _inner.ContributeMask;
            public void Tick(float deltaTime) => _inner.Tick(deltaTime);
            public bool TryWriteValues(Span<float> output) => _inner.TryWriteValues(output);
        }

        private static FacialProfile BuildProfile(
            float smileDuration = 0f,
            ExclusionMode emotionMode = ExclusionMode.LastWins)
        {
            var layers = new[]
            {
                new LayerDefinition(Emotion, 0, emotionMode),
                new LayerDefinition(Eye, 1, ExclusionMode.LastWins),
            };
            var expressions = new[]
            {
                new Expression("smile", "smile", Emotion, smileDuration, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("mouth_smile", 1f) }),
                new Expression("open", "open", Emotion, 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("mouth_open", 0.5f) }),
                new Expression("eyeclose", "eyeclose", Eye, 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("eye_close", 1f) }),
            };
            return new FacialProfile("1.0", layers, expressions);
        }

        private static LayerUseCase CreateUseCase(FacialProfile profile, IInputSource emotionSlot, IInputSource eyeSlot)
        {
            var additional = new List<(int layerIdx, IInputSource source)>();
            if (emotionSlot != null) additional.Add((0, emotionSlot));
            if (eyeSlot != null) additional.Add((1, eyeSlot));
            return new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames, additional);
        }

        [Test]
        public void UpdateWeights_SameTriggerOnTwoLayers_SmileThenEyeClose_KeepsSmile()
        {
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);

            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f, "笑ったまま");
            Assert.AreEqual(1f, output[EyeClose], 1e-4f, "目を閉じる");
        }

        [Test]
        public void TryGetExpressionWeight_SameTriggerOnTwoLayers_ReturnsEachExpressionWeight()
        {
            // HID-530: レイヤーに登録された入力源から Expression の適用度を集める。
            var profile = BuildProfile(smileDuration: 0.2f);
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);

            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.1f);

            Assert.IsTrue(useCase.TryGetExpressionWeight("smile", out float smile));
            Assert.AreEqual(0.5f, smile, 1e-4f, "smile は遷移の半分");
            Assert.IsTrue(useCase.TryGetExpressionWeight("eyeclose", out float eyeClose));
            Assert.AreEqual(1f, eyeClose, 1e-4f, "遷移時間 0 の eyeclose は即 1");
            Assert.IsTrue(useCase.TryGetExpressionWeight("open", out float open));
            Assert.AreEqual(0f, open, 1e-4f);
        }

        [Test]
        public void TryGetExpressionWeight_NoSourceHandlesExpression_ReturnsFalse()
        {
            var profile = BuildProfile();
            using var useCase = CreateUseCase(profile, null, null);

            Assert.IsFalse(useCase.TryGetExpressionWeight("smile", out float weight));
            Assert.AreEqual(0f, weight);
        }

        [Test]
        public void UpdateWeights_SameTriggerOnTwoLayers_LegacySharedSlot_LosesSmile()
        {
            // 改修前の形（共有スタック）では LastWins の末尾 eyeclose だけが両レイヤーへ出て、笑いが消えていた。
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            var shared = new LegacySharedSlot(source);
            using var useCase = CreateUseCase(profile, shared, shared);

            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(0f, output[MouthSmile], 1e-4f);
            Assert.AreEqual(1f, output[EyeClose], 1e-4f);
        }

        [Test]
        public void UpdateWeights_ResetToStack_SmileThenEyeClose_KeepsSmile()
        {
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);

            // スタックを即時に確立する（Timeline の表情トラックが使う）。
            source.ResetToExpressionStack(new[] { "smile", "eyeclose" });
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f);
            Assert.AreEqual(1f, output[EyeClose], 1e-4f);
        }

        [Test]
        public void UpdateWeights_SameTriggerOnTwoLayers_TransitionAdvancesOncePerFrame()
        {
            // HID-299: 改修前は同じ入力源が 2 スロットで Tick され、遷移が 2 倍速で進んだ。
            var profile = BuildProfile(smileDuration: 1f);
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);

            source.TriggerOn("smile");
            useCase.UpdateWeights(0.5f);

            Assert.AreEqual(0.5f, useCase.GetBlendedOutput()[MouthSmile], 1e-3f);
        }

        [Test]
        public void UpdateWeights_LegacySharedSlotOnTwoLayers_TransitionAdvancesTwice()
        {
            // HID-299 の疑いがコード上で起きていたことの記録（改修前の形）。
            var profile = BuildProfile(smileDuration: 1f);
            var source = new TriggerSource(profile);
            var shared = new LegacySharedSlot(source);
            using var useCase = CreateUseCase(profile, shared, shared);

            source.TriggerOn("smile");
            useCase.UpdateWeights(0.5f);

            Assert.AreEqual(1f, useCase.GetBlendedOutput()[MouthSmile], 1e-3f);
        }

        [Test]
        public void UpdateWeights_BlendLayer_UsesLayerExclusionModeInsteadOfSourceMode()
        {
            // 入力源（InputSystem）は LastWins 固定で作られるが、合成はレイヤーの ExclusionMode に従う。
            var profile = BuildProfile(emotionMode: ExclusionMode.Blend);
            var source = new TriggerSource(profile, ExclusionMode.LastWins);
            using var useCase = CreateUseCase(profile, source, null);

            source.TriggerOn("smile");
            source.TriggerOn("open");
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f);
            Assert.AreEqual(0.5f, output[MouthOpen], 1e-4f);
        }

        [Test]
        public void UpdateWeights_ExpressionLayerNotDeclared_OutputsOnDeclaredLayer()
        {
            // 未決 1（2026-11-03 決定）: Layer=eye の表情を emotion だけが宣言する入力源で on にしたら、従来どおり emotion に出す。
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, null);

            UnityEngine.TestTools.LogAssert.Expect(
                UnityEngine.LogType.Warning,
                new System.Text.RegularExpressions.Regex("Expression 'eyeclose' のレイヤー 'eye'"));
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);

            Assert.AreEqual(1f, useCase.GetBlendedOutput()[EyeClose], 1e-4f);
        }

        [Test]
        public void UpdateWeights_SingleDeclaringLayer_MatchesLegacySharedSlot()
        {
            // 宣言レイヤーが 1 つで Expression.Layer も一致する Profile（同梱サンプルの形）は、改修前と同じ出力になる。
            var profile = BuildProfile(smileDuration: 0.3f);
            var source = new TriggerSource(profile);
            var legacySource = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, null);
            using var legacy = CreateUseCase(profile, new LegacySharedSlot(legacySource), null);

            var script = new (string op, string id)[]
            {
                ("on", "smile"), ("on", "open"), ("off", "open"), ("on", "open"), ("off", "smile"), ("off", "open"),
            };
            for (int step = 0; step < script.Length; step++)
            {
                if (script[step].op == "on")
                {
                    source.TriggerOn(script[step].id);
                    legacySource.TriggerOn(script[step].id);
                }
                else
                {
                    source.TriggerOff(script[step].id);
                    legacySource.TriggerOff(script[step].id);
                }

                for (int frame = 0; frame < 10; frame++)
                {
                    useCase.UpdateWeights(0.05f);
                    legacy.UpdateWeights(0.05f);
                    CollectionAssert.AreEqual(legacy.GetBlendedOutput(), useCase.GetBlendedOutput(), $"step {step} frame {frame}");
                }
            }
        }

        [Test]
        public void UnbindLateInputSource_ReleasesLayerStack_EyeExpressionFallsBackToRemainingLayer()
        {
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, null);
            useCase.BindLateInputSource(1, "input", source);

            source.TriggerOn("eyeclose");
            CollectionAssert.AreEqual(new[] { "eyeclose" }, source.GetActiveExpressionIds(Eye));
            CollectionAssert.IsEmpty(source.GetActiveExpressionIds(Emotion));

            useCase.UnbindLateInputSource(1, "input");
            source.TriggerOff("eyeclose");
            UnityEngine.TestTools.LogAssert.Expect(
                UnityEngine.LogType.Warning,
                new System.Text.RegularExpressions.Regex("Expression 'eyeclose' のレイヤー 'eye'"));
            source.TriggerOn("eyeclose");

            CollectionAssert.AreEqual(new[] { "eyeclose" }, source.GetActiveExpressionIds(Emotion));
        }

        [Test]
        public void BindLateInputSource_SameIdAsSystemOne_DoesNotReplaceSystemOne()
        {
            // 系1 のスロット 0 の id も "input"。同じ id の入力源を後付けしても系1 を置き換えず、別のスロットに入る（HID-586）。
            var profile = BuildProfile();
            var expressions = new ExpressionUseCase(profile);
            var source = new TriggerSource(profile);
            using var useCase = new LayerUseCase(profile, expressions, BlendShapeNames, new List<(int, IInputSource)>());

            useCase.BindLateInputSource(0, "input", source);
            expressions.Activate(profile.FindExpressionById("smile").Value);
            source.TriggerOn("open");
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f, "系1 の smile が残る");
            Assert.AreEqual(0.5f, output[MouthOpen], 1e-4f, "後付けした入力源の open も出る");
            Assert.IsTrue(useCase.IsLateInputSourceBound(0, "input"));

            useCase.UnbindLateInputSource(0, "input");
            useCase.UpdateWeights(0.016f);

            output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f, "外しても系1 は残る");
            Assert.AreEqual(0f, output[MouthOpen], 1e-4f);
            Assert.IsFalse(useCase.IsLateInputSourceBound(0, "input"), "系1 は後付けの入力源として数えない");
        }

        [Test]
        public void BindLateInputSource_SameSourceRebound_KeepsLayerStackState()
        {
            var profile = BuildProfile(smileDuration: 1f);
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, null, null);
            useCase.BindLateInputSource(0, "input", source);
            source.TriggerOn("smile");
            useCase.UpdateWeights(0.5f);

            // registry の再登録通知などで同じ入力源が同じスロットへ再バインドされても、遷移は途中から続く。
            useCase.BindLateInputSource(0, "input", source);
            useCase.UpdateWeights(0.25f);

            Assert.AreEqual(0.75f, useCase.GetBlendedOutput()[MouthSmile], 1e-3f);
            CollectionAssert.AreEqual(new[] { "smile" }, source.GetActiveExpressionIds(Emotion));
        }

        [Test]
        public void SetProfile_SameProfile_KeepsActiveExpressionsOnEveryLayer()
        {
            // 深さ 1 で emotion / eye に 1 つずつ積んだ状態で作り直しても、一時的な切断で表情を失わない。
            var profile = BuildProfile();
            var source = new TriggerSource(profile, maxStackDepth: 1);
            using var useCase = CreateUseCase(profile, source, source);
            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");

            useCase.SetProfile(profile, BlendShapeNames);
            useCase.UpdateWeights(0.016f);

            CollectionAssert.AreEqual(new[] { "smile", "eyeclose" }, source.ActiveExpressionIds);
            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f);
            Assert.AreEqual(1f, output[EyeClose], 1e-4f);
        }

        [Test]
        public void SetProfile_LayerExclusionModeChanged_ReusedLayerStackFollowsNewMode()
        {
            var lastWins = BuildProfile();
            var source = new TriggerSource(lastWins);
            using var useCase = CreateUseCase(lastWins, source, null);
            source.TriggerOn("smile");
            source.TriggerOn("open");
            useCase.UpdateWeights(0.016f);
            Assert.AreEqual(0f, useCase.GetBlendedOutput()[MouthSmile], 1e-4f, "LastWins では末尾の open だけ");

            useCase.SetProfile(BuildProfile(emotionMode: ExclusionMode.Blend), BlendShapeNames);
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(1f, output[MouthSmile], 1e-4f, "Blend に変えたら smile も出る");
            Assert.AreEqual(0.5f, output[MouthOpen], 1e-4f);
        }

        [Test]
        public void Dispose_ReleasesLayerStacks()
        {
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            var useCase = CreateUseCase(profile, source, source);
            source.TriggerOn("smile");
            Assert.AreNotSame(source.ActiveExpressionIds, source.GetActiveExpressionIds(Emotion));

            useCase.Dispose();

            Assert.AreSame(source.ActiveExpressionIds, source.GetActiveExpressionIds(Emotion));
        }

        // ================================================================
        // 抑止リスト (HID-531): eyeclose が smile を止める
        // ================================================================

        private static FacialProfile BuildSuppressingProfile(float eyeCloseDuration = 0f)
        {
            var layers = new[]
            {
                new LayerDefinition(Emotion, 0, ExclusionMode.LastWins),
                new LayerDefinition(Eye, 1, ExclusionMode.LastWins),
            };
            var expressions = new[]
            {
                new Expression("smile", "smile", Emotion, 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("mouth_smile", 1f) }),
                new Expression("eyeclose", "eyeclose", Eye, eyeCloseDuration, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("eye_close", 1f) },
                    suppressedExpressionIds: new[] { "smile" }),
            };
            return new FacialProfile("1.0", layers, expressions);
        }

        [Test]
        public void UpdateWeights_SuppressorOnOtherLayer_StopsSuppressedTriggerOutput()
        {
            var profile = BuildSuppressingProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);

            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);

            float[] output = useCase.GetBlendedOutput();
            Assert.AreEqual(0f, output[MouthSmile], 1e-4f, "別レイヤーの eyeclose が smile を止める");
            Assert.AreEqual(1f, output[EyeClose], 1e-4f);
            Assert.IsTrue(useCase.TryGetExpressionWeight("smile", out float smile));
            Assert.AreEqual(0f, smile, 1e-4f, "外から見える適用度も止められたぶんを差し引く");
        }

        [Test]
        public void UpdateWeights_SuppressorReleased_SuppressedTriggerReturns()
        {
            var profile = BuildSuppressingProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);
            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);
            useCase.UpdateWeights(0.016f);

            source.TriggerOff("eyeclose");
            useCase.UpdateWeights(0.016f);
            useCase.UpdateWeights(0.016f);
            float midway = useCase.GetBlendedOutput()[MouthSmile];
            for (int frame = 0; frame < 30; frame++)
            {
                useCase.UpdateWeights(0.016f);
            }

            Assert.That(midway, Is.GreaterThan(0f).And.LessThan(1f), "eyeclose のフェードアウトに合わせて smile が戻ってくる");
            Assert.AreEqual(1f, useCase.GetBlendedOutput()[MouthSmile], 1e-4f);
        }

        [Test]
        public void UpdateWeights_SuppressorFadingIn_StopsSuppressedByCurrentFrameWeight()
        {
            // HID-550: 抑止元が遷移で入っていくフレームごとに、止められる側は同じフレームの抑止元の適用度ぶん止まる。
            // 1 フレーム前の適用度で止めると、押した直後のフレームで両方が出て合計が 1 を超える。
            var profile = BuildSuppressingProfile(eyeCloseDuration: 0.1f);
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);
            source.TriggerOn("smile");
            useCase.UpdateWeights(0.016f);

            source.TriggerOn("eyeclose");
            for (int frame = 0; frame < 6; frame++)
            {
                useCase.UpdateWeights(0.02f);
                useCase.TryGetExpressionWeight("eyeclose", out float eyeClose);
                float[] output = useCase.GetBlendedOutput();
                Assert.AreEqual(eyeClose, output[EyeClose], 1e-4f, $"frame {frame}: Sanity");
                Assert.AreEqual(1f - eyeClose, output[MouthSmile], 1e-4f, $"frame {frame}: smile = 1 - eyeclose");
            }
        }

        [Test]
        public void UpdateWeights_SuppressorFadingOut_ReleasesSuppressedByCurrentFrameWeight()
        {
            var profile = BuildSuppressingProfile(eyeCloseDuration: 0.1f);
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);
            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");
            for (int frame = 0; frame < 10; frame++)
            {
                useCase.UpdateWeights(0.02f);
            }
            Assert.AreEqual(0f, useCase.GetBlendedOutput()[MouthSmile], 1e-4f, "Sanity: eyeclose が smile を止め切っている");

            source.TriggerOff("eyeclose");
            float previousEyeClose = 1f;
            for (int frame = 0; frame < 20; frame++)
            {
                useCase.UpdateWeights(0.02f);
                useCase.TryGetExpressionWeight("eyeclose", out float eyeClose);
                float[] output = useCase.GetBlendedOutput();
                Assert.AreEqual(1f - eyeClose, output[MouthSmile], 1e-4f, $"frame {frame}: smile = 1 - eyeclose");
                Assert.That(eyeClose, Is.LessThanOrEqualTo(previousEyeClose), $"frame {frame}: Sanity: eyeclose は抜けていく");
                previousEyeClose = eyeClose;
            }
        }

        [Test]
        public void UpdateWeights_SuppressedActivatedExpressionSuppressesOther_KeepsChainedSuppression()
        {
            // HID-550 レビュー: 系1 の b が a に止められていても、b が止める c は止まったまま
            // （抑止係数は抑止を差し引かない適用度で決める。Tick 後の再計算でも系1 の b を適用度 1 と読む）。
            var layers = new[]
            {
                new LayerDefinition(Emotion, 0, ExclusionMode.LastWins),
                new LayerDefinition(Eye, 1, ExclusionMode.LastWins),
                new LayerDefinition("mouth", 2, ExclusionMode.LastWins),
            };
            var expressions = new[]
            {
                new Expression("b", "b", Emotion, 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("mouth_smile", 1f) },
                    suppressedExpressionIds: new[] { "c" }),
                new Expression("a", "a", Eye, 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("eye_close", 1f) },
                    suppressedExpressionIds: new[] { "b" }),
                new Expression("c", "c", "mouth", 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("mouth_open", 1f) }),
            };
            var profile = new FacialProfile("1.0", layers, expressions);
            var expressionUseCase = new ExpressionUseCase(profile);
            var source = new TriggerSource(profile);
            using var useCase = new LayerUseCase(profile, expressionUseCase, BlendShapeNames,
                new List<(int layerIdx, IInputSource source)> { (1, source), (2, source) });

            expressionUseCase.Activate(profile.FindExpressionById("b").Value);
            source.TriggerOn("c");
            source.TriggerOn("a");
            for (int frame = 0; frame < 5; frame++)
            {
                useCase.UpdateWeights(0.016f);
                Assert.AreEqual(0f, useCase.GetBlendedOutput()[MouthOpen], 1e-4f, $"frame {frame}: c は b に止められたまま");
            }
        }

        [Test]
        public void UpdateWeights_SuppressorFromTrigger_StopsActivatedExpression()
        {
            // 系1（FacialController.Activate）で出している表情も、どの入力の抑止元でも止まる。
            var profile = BuildSuppressingProfile();
            var expressionUseCase = new ExpressionUseCase(profile);
            var source = new TriggerSource(profile);
            using var useCase = new LayerUseCase(profile, expressionUseCase, BlendShapeNames,
                new List<(int layerIdx, IInputSource source)> { (1, source) });

            expressionUseCase.Activate(profile.FindExpressionById("smile").Value);
            useCase.UpdateWeights(0.016f);
            Assert.AreEqual(1f, useCase.GetBlendedOutput()[MouthSmile], 1e-4f, "Sanity: Activate した smile が出る");

            source.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);
            useCase.UpdateWeights(0.016f);

            Assert.AreEqual(0f, useCase.GetBlendedOutput()[MouthSmile], 1e-4f);
        }

        /// <summary>
        /// Overlay 行の smile を smile_alt に差し替え中の入力源（HID-544）を模す。生の適用度は常に 1、
        /// 抑止を受け取る読み口では差し替え元 smile の抑止を差し引く。
        /// </summary>
        private sealed class ReplacingWeightSource : IInputSource, ISuppressionAwareExpressionWeightSource
        {
            public string Id => "overlay";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => BlendShapeNames.Length;
            public BitArray ContributeMask { get; } = new BitArray(BlendShapeNames.Length, false);
            public void Tick(float deltaTime) { }
            public bool TryWriteValues(Span<float> output) => false;

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = expressionId == "smile_alt" ? 1f : 0f;
                return expressionId == "smile_alt";
            }

            public bool TryGetSuppressedExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight)
            {
                bool found = TryGetExpressionWeight(expressionId, out weight);
                if (found && suppression != null)
                {
                    weight *= 1f - suppression.GetFactor("smile");
                }
                return found;
            }
        }

        [Test]
        public void TryGetExpressionWeight_ReplacementOriginSuppressed_PublishesSuppressedWeight()
        {
            // 差し替え元 smile が eyeclose に止められたら、差し替え先 smile_alt の公開適用度（目線バイアス等が読む）も 0。
            var profile = BuildSuppressingProfile();
            var trigger = new TriggerSource(profile);
            var overlay = new ReplacingWeightSource();
            using var useCase = CreateUseCase(profile, overlay, trigger);

            trigger.TriggerOn("eyeclose");
            useCase.UpdateWeights(0.016f);
            useCase.UpdateWeights(0.016f);

            Assert.IsTrue(useCase.TryGetExpressionWeight("smile_alt", out float weight));
            Assert.AreEqual(0f, weight, 1e-4f);
        }

        [Test]
        public void Layer2ActiveExpressionProvider_ReadsLayerStack()
        {
            var profile = BuildProfile();
            var source = new TriggerSource(profile);
            using var useCase = CreateUseCase(profile, source, source);
            var provider = new Layer2ActiveExpressionProvider(profile);
            provider.SetSources(new[]
            {
                (Emotion, (ExpressionTriggerInputSourceBase)source),
                (Eye, (ExpressionTriggerInputSourceBase)source),
            });

            source.TriggerOn("smile");
            source.TriggerOn("eyeclose");

            Assert.AreEqual("smile", provider.TryGetTopActiveExpression(Emotion)?.Id);
            Assert.AreEqual("eyeclose", provider.TryGetTopActiveExpression(Eye)?.Id);
        }
    }
}
