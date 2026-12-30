using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>
    /// 往復検証のシナリオ一覧。どれもシード付きで決定的に生成し、時刻は 1/60・1/120 秒の格子から外す
    /// （<see cref="RecEquivalenceScenarioBuilder.OffGrid"/>）。
    /// </summary>
    /// <remarks>
    /// 必須のテストが回すのは <see cref="EnabledInMedium"/>（Live ⇔ Timeline）/ <see cref="EnabledInLive"/>（Live ⇔ REC 再生）に載せた名前だけ。
    /// 載っていないシナリオは全シナリオの現状調査（Large）で回し、差分レポートに出す。
    /// 既知の差を直す Issue は、自分の差に当たるシナリオをここに足し、必須のテストで一致させる。
    /// </remarks>
    public static class RecEquivalenceScenarios
    {
        /// <summary>Medium（録画中のライブ出力 ⇔ Export した Timeline の Play の全経路）の必須テストで回すシナリオ。</summary>
        public static readonly HashSet<string> EnabledInMedium = new HashSet<string>(StringComparer.Ordinal)
        {
            "analog-ramp",
            "gaze-dense",
            "gaze-sparse",
            "baseline-hold",
            // HID-318: Play の表情の値を REC 再生と同じ遷移計算（フレームの位相・再サンプルなし）で作る。
            "expr-switch-basic",
            "expr-interrupt",
            "expr-hold-fallback",
            "expr-zero-duration",
            "layer-weight",
            "baseline-trigger",
            "value-provider",
            "random-mix-1",
            "random-mix-2",
            "random-mix-3",
            // HID-297: Timeline が再生する表情の OverrideMask で他レイヤー（Analog 消費者・値提供型）を抑制する。
            "override-mask",
            // HID-299: 同じ trigger 入力源を 2 レイヤーが宣言しても、録画時の遷移は 1 倍速（Timeline と一致する）。
            "shared-trigger-two-layers",
            // HID-295: 表情のレイヤーは、アクティブな表情の BlendShape にだけ寄与する（下位レイヤーを 0 で上書きしない）。
            "lower-layer-through",
            // HID-296: 表情を出すレイヤー（録画時）と Export の振り分けが一致する。
            "expr-layer-declared",
            "expr-layer-undeclared",
            // HID-293: Blend のレイヤーで最大スタック深度を超えて押しても、排他モードと深度が録画時と同じ。
            "blend-stack-overflow",
            // HID-546: Timeline が再生する表情の抑止リストで、他の表情（Analog 消費者）を止める。
            "expression-suppression",
        };

        /// <summary>
        /// 録画中のライブ出力 ⇔ REC 再生 ⇔ Timeline 再生（HID-549）の必須テストで回すシナリオ。シナリオの入力を実際の入力源へ流して録画する。
        /// </summary>
        public static readonly HashSet<string> EnabledInLive = new HashSet<string>(StringComparer.Ordinal)
        {
            "analog-ramp",
            "gaze-dense",
            "gaze-sparse",
            "baseline-hold",
            "expr-switch-basic",
            "expr-interrupt",
            "expr-hold-fallback",
            "expr-zero-duration",
            "layer-weight",
            "baseline-trigger",
            "value-provider",
            "random-mix-1",
            "random-mix-2",
            "random-mix-3",
            "override-mask",
            "shared-trigger-two-layers",
            "lower-layer-through",
            "expr-layer-declared",
            "expr-layer-undeclared",
            "blend-stack-overflow",
            "expression-suppression",
        };

        private static readonly Func<RecEquivalenceScenario>[] Factories =
        {
            ExpressionSwitchBasic,
            ExpressionInterrupt,
            ExpressionHoldFallback,
            ExpressionZeroDuration,
            GazeDense,
            GazeSparse,
            AnalogRamp,
            ValueProviderRecords,
            LayerWeightOverExpression,
            BaselineTrigger,
            BaselineHold,
            () => RandomMix(1),
            () => RandomMix(2),
            () => RandomMix(3),
            // HID-297
            OverrideMaskSuppression,
            // HID-299
            SharedTriggerTwoLayers,
            // HID-295
            LowerLayerThrough,
            // HID-296
            ExpressionLayerDeclared,
            ExpressionLayerUndeclared,
            // HID-293
            BlendStackOverflow,
            // HID-546
            ExpressionSuppression,
        };

        /// <summary>全シナリオを生成する（呼ぶたびに新しいインスタンス）。</summary>
        public static IReadOnlyList<RecEquivalenceScenario> All()
        {
            var scenarios = new List<RecEquivalenceScenario>(Factories.Length);
            for (int i = 0; i < Factories.Length; i++)
            {
                scenarios.Add(Factories[i]());
            }

            return scenarios;
        }

        /// <summary>全シナリオの名前（テストケース名用）。</summary>
        public static IReadOnlyList<string> AllNames()
        {
            IReadOnlyList<RecEquivalenceScenario> scenarios = All();
            var names = new string[scenarios.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = scenarios[i].Name;
            }

            return names;
        }

        public static RecEquivalenceScenario Get(string name)
        {
            IReadOnlyList<RecEquivalenceScenario> scenarios = All();
            for (int i = 0; i < scenarios.Count; i++)
            {
                if (string.Equals(scenarios[i].Name, name, StringComparison.Ordinal))
                {
                    return scenarios[i];
                }
            }

            throw new ArgumentException("unknown scenario: " + name, nameof(name));
        }

        private static double T(double seconds)
        {
            return RecEquivalenceScenarioBuilder.OffGrid(seconds);
        }

        /// <summary>切り替え（off と on が同時）、短い隙間の後の on、遷移時間 0 の表情。</summary>
        private static RecEquivalenceScenario ExpressionSwitchBasic()
        {
            return new RecEquivalenceScenarioBuilder("expr-switch-basic", 0, 3.2d)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOff(T(1.00), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(1.00), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.60), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(1.65), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOff(T(2.30), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOn(T(2.50), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(2.90), RecEquivalenceSpec.CalmExpressionId)
                .Build();
        }

        /// <summary>遷移の途中で次の表情が来る（数フレームおきの押下・解放、スタックの戻り）。</summary>
        private static RecEquivalenceScenario ExpressionInterrupt()
        {
            return new RecEquivalenceScenarioBuilder("expr-interrupt", 0, 2.0d)
                .TriggerOn(T(0.10), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.22), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(0.27), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(0.33), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOff(T(0.33), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.38), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(0.41), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOn(T(0.47), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(0.52), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(0.70), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(0.72), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOff(T(1.30), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>押したまま別の表情を押して離す（下の表情への戻り）。</summary>
        private static RecEquivalenceScenario ExpressionHoldFallback()
        {
            return new RecEquivalenceScenarioBuilder("expr-hold-fallback", 0, 2.6d)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.80), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.30), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(1.50), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOff(T(1.70), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOff(T(2.00), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>遷移時間 0 の表情の素早い on/off と、遷移のある表情の組み合わせ。</summary>
        private static RecEquivalenceScenario ExpressionZeroDuration()
        {
            var builder = new RecEquivalenceScenarioBuilder("expr-zero-duration", 0, 2.0d);
            double t = 0.1d;
            for (int i = 0; i < 6; i++)
            {
                builder.TriggerOn(T(t), RecEquivalenceSpec.CalmExpressionId);
                builder.TriggerOff(T(t + 0.05d), RecEquivalenceSpec.CalmExpressionId);
                t += 0.09d;
            }

            return builder
                .TriggerOn(T(0.80), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(1.00), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(1.20), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(1.50), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>目線の速い往復（約 11 ms おきのサンプル）と端への振り切り。</summary>
        private static RecEquivalenceScenario GazeDense()
        {
            var builder = new RecEquivalenceScenarioBuilder("gaze-dense", 0, 2.0d);
            for (int i = 0; ; i++)
            {
                double t = T(0.05d + i * 0.011d);
                if (t > 1.9d)
                {
                    break;
                }

                float x = (float)Math.Sin(t * 9d);
                float y = (float)Math.Cos(t * 5d) * 0.8f;
                if (i % 23 == 0)
                {
                    x = i % 2 == 0 ? 1f : -1f;
                    y = i % 3 == 0 ? 1f : -1f;
                }

                builder.Gaze(t, x, y);
            }

            return builder.Build();
        }

        /// <summary>目線のまばらなサンプル（0.1 s おき。サンプルの間のフレームの扱いを見る）。</summary>
        private static RecEquivalenceScenario GazeSparse()
        {
            var random = new Random(41);
            var builder = new RecEquivalenceScenarioBuilder("gaze-sparse", 41, 2.0d);
            for (int i = 0; i < 18; i++)
            {
                builder.Gaze(T(0.05d + i * 0.1d), (float)(random.NextDouble() * 2d - 1d), (float)(random.NextDouble() * 2d - 1d));
            }

            return builder.Build();
        }

        /// <summary>Analog の上下（20 ms おき）と、まばらな跳び。</summary>
        private static RecEquivalenceScenario AnalogRamp()
        {
            var builder = new RecEquivalenceScenarioBuilder("analog-ramp", 0, 2.2d);
            for (int i = 0; i <= 50; i++)
            {
                double phase = i / 50d;
                builder.Analog(T(0.05d + i * 0.02d), (float)(phase <= 0.5d ? phase * 2d : (1d - phase) * 2d));
            }

            return builder
                .Analog(T(1.30), 0.9f)
                .Analog(T(1.55), 0.1f)
                .Analog(T(1.80), 1f)
                .Analog(T(2.00), 0f)
                .Build();
        }

        /// <summary>値提供型: 基準・値だけの更新・mask の変更・無効化・再有効化。</summary>
        private static RecEquivalenceScenario ValueProviderRecords()
        {
            // メッシュの index 5 / 6 / 7（Blink / JawOpen / EyeWide）。values は mask の立った順。
            const byte blinkJaw = 0b0110_0000;
            const byte jawEye = 0b1100_0000;
            return new RecEquivalenceScenarioBuilder("value-provider", 0, 2.0d)
                .ValueProviderBaseline(true, new[] { blinkJaw }, new[] { 0.2f, 0.4f })
                .ValueProvider(T(0.31), true, null, new[] { 0.5f, 0.1f })
                .ValueProvider(T(0.61), true, new[] { jawEye }, new[] { 0.7f, 0.9f })
                .ValueProvider(T(0.91), false, null, null)
                .ValueProvider(T(1.21), true, null, new[] { 0.3f, 0.6f })
                .ValueProvider(T(1.51), true, new[] { blinkJaw }, new[] { 1f, 0f })
                .ValueProvider(T(1.81), true, null, new[] { 0.25f, 0.75f })
                .Build();
        }

        /// <summary>表情を出したまま emotion レイヤーの weight を上下させる（発話ゲートと同じ形）。</summary>
        private static RecEquivalenceScenario LayerWeightOverExpression()
        {
            return new RecEquivalenceScenarioBuilder("layer-weight", 0, 2.0d)
                .TriggerOn(T(0.10), RecEquivalenceSpec.SmileExpressionId)
                .LayerWeight(T(0.55), 0.3f)
                .LayerWeight(T(0.80), 0f)
                .LayerWeight(T(1.05), 1f)
                .LayerWeight(T(1.30), 0.6f)
                .TriggerOff(T(1.60), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>録画開始時に押されていた表情（基準 kind 5）。</summary>
        private static RecEquivalenceScenario BaselineTrigger()
        {
            return new RecEquivalenceScenarioBuilder("baseline-trigger", 0, 2.0d)
                .BaselineTrigger(RecEquivalenceSpec.SmileExpressionId)
                .TriggerOff(T(0.60), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.90), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.40), RecEquivalenceSpec.AngryExpressionId)
                .Build();
        }

        /// <summary>
        /// 録画開始時に押されていた表情のスタック（基準 kind 5。上の表情を最後まで押したまま）と、録画開始時の目線
        /// （基準 kind 6。最初のサンプルまで保持）。遷移を含まないので、HID-318 の差（遷移の再サンプル）に左右されない。
        /// </summary>
        private static RecEquivalenceScenario BaselineHold()
        {
            return new RecEquivalenceScenarioBuilder("baseline-hold", 0, 1.5d)
                .BaselineTrigger(RecEquivalenceSpec.AngryExpressionId, RecEquivalenceSpec.SmileExpressionId)
                .BaselineGaze(0.6f, -0.4f)
                .Gaze(T(0.70), -0.3f, 0.5f)
                .Build();
        }

        /// <summary>
        /// OverrideMask で overlay / face を抑制する表情（shock）の on / off（HID-297）。overlay は Analog 消費者（Squint）、
        /// face は値提供型（Blink / JawOpen）が下で値を出し続け、shock がスタックにある間だけ消える。
        /// LastWins で smile を置き換える / smile へ戻る切り替えと、抑制中の値提供型の値の更新を含む。
        /// </summary>
        private static RecEquivalenceScenario OverrideMaskSuppression()
        {
            // メッシュの index 5 / 6（Blink / JawOpen）。values は mask の立った順。
            const byte blinkJaw = 0b0110_0000;
            return new RecEquivalenceScenarioBuilder("override-mask", 0, 2.4d)
                .ValueProviderBaseline(true, new[] { blinkJaw }, new[] { 0.4f, 0.7f })
                .Analog(T(0.05), 0.7f)
                .TriggerOn(T(0.10), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.50), RecEquivalenceSpec.ShockExpressionId)
                .ValueProvider(T(0.80), true, null, new[] { 0.2f, 0.9f })
                .TriggerOff(T(1.10), RecEquivalenceSpec.ShockExpressionId)
                .TriggerOn(T(1.40), RecEquivalenceSpec.ShockExpressionId)
                .Analog(T(1.55), 0.3f)
                .TriggerOff(T(1.70), RecEquivalenceSpec.ShockExpressionId)
                .TriggerOff(T(1.90), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>
        /// HID-546: angry（emotion の trigger の表情）の抑止リストに squint（overlay の Analog 消費者の表情）を入れた Profile で、
        /// smile を押したまま angry を on / off する。angry の遷移の途中での off（遷移中の適用度での抑止）と、抑止中の Analog の更新を含む。
        /// Timeline の Play では angry を state sink が持つので、その適用度が抑止に入らないと squint が止まらない。
        /// </summary>
        private static RecEquivalenceScenario ExpressionSuppression()
        {
            RecEquivalenceSpec.ExpressionSpec angry = FindExpression(RecEquivalenceSpec.AngryExpressionId);
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.LastWins,
                Array.Empty<RecEquivalenceSpec.ExpressionSpec>(),
                replacedExpressions: new[] { angry.WithSuppressedExpressions(RecEquivalenceSpec.SquintExpressionId) });
            return new RecEquivalenceScenarioBuilder("expression-suppression", 0, 2.2d)
                .WithProfile(profile)
                .Analog(T(0.05), 0.7f)
                .TriggerOn(T(0.10), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.40), RecEquivalenceSpec.AngryExpressionId)
                .Analog(T(0.70), 0.9f)
                .TriggerOff(T(0.95), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(1.25), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.32), RecEquivalenceSpec.AngryExpressionId)
                .Analog(T(1.50), 0.4f)
                .TriggerOff(T(1.80), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        private static RecEquivalenceSpec.ExpressionSpec FindExpression(string id)
        {
            foreach (RecEquivalenceSpec.ExpressionSpec spec in RecEquivalenceSpec.Expressions)
            {
                if (string.Equals(spec.Id, id, StringComparison.Ordinal))
                {
                    return spec;
                }
            }

            throw new ArgumentException("unknown expression: " + id, nameof(id));
        }

        /// <summary>
        /// HID-299: trigger 入力源を emotion と overlay の 2 レイヤーが宣言した Profile で、それぞれのレイヤーの表情を遷移の途中で切り替える。
        /// 録画時に入力源がレイヤーの数だけ Tick されると遷移が N 倍速になり、1 倍速で進む Timeline と一致しなくなる。
        /// </summary>
        /// <remarks>
        /// 2 レイヤーの表情を同時に出す区間は作らない。Timeline の上位レイヤーの値 sink が、表情の無い BlendShape まで 0 で上書きする
        /// 別の差（HID-295）に左右されないようにするため。
        /// </remarks>
        private static RecEquivalenceScenario SharedTriggerTwoLayers()
        {
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer, RecEquivalenceSpec.OverlayLayer },
                ExclusionMode.LastWins,
                Array.Empty<RecEquivalenceSpec.ExpressionSpec>());
            return new RecEquivalenceScenarioBuilder("shared-trigger-two-layers", 0, 2.0d)
                .WithProfile(profile)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.45), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(0.70), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(0.90), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(1.25), RecEquivalenceSpec.SquintExpressionId)
                .TriggerOff(T(1.30), RecEquivalenceSpec.SquintExpressionId)
                .TriggerOn(T(1.33), RecEquivalenceSpec.SquintExpressionId)
                .TriggerOff(T(1.60), RecEquivalenceSpec.SquintExpressionId)
                .TriggerOn(T(1.75), RecEquivalenceSpec.SurpriseExpressionId)
                .TriggerOff(T(1.90), RecEquivalenceSpec.SurpriseExpressionId)
                .Build();
        }

        /// <summary>HID-293: <see cref="BlendStackOverflow"/> で同時に押す emotion の表情の数（最大スタック深度 16 を 2 つ超える）。</summary>
        private const int BlendOverflowExpressionCount = 18;

        /// <summary>
        /// HID-293: emotion を Blend にし、遷移・BlendShape の違う小さな値の表情 18 個を順に押したまま重ねる（17・18 個目で blend-01・02 が落ちる）。
        /// 深度いっぱいのスタックへの smile の追加（blend-03 が落ちる）、落ちた表情の Off（blend-01・02。何もしない）、途中の表情の Off までを、
        /// 録画時（Profile のレイヤーの排他モード・深度 16）と Timeline（Play の遷移計算。Profile の排他モード・深度 16）で比べる。
        /// </summary>
        /// <remarks>先頭からの再生だけを比べる。REC のシーク（<c>RecTimelineSeek</c>）は畳み込みで深度を使わない（HID-547）。</remarks>
        private static RecEquivalenceScenario BlendStackOverflow()
        {
            string[] blendShapes = { "Smile", "Angry", "Surprise", "Calm" };
            TransitionCurveType[] curves = { TransitionCurveType.Linear, TransitionCurveType.EaseIn, TransitionCurveType.EaseOut };
            var extras = new RecEquivalenceSpec.ExpressionSpec[BlendOverflowExpressionCount];
            for (int i = 0; i < extras.Length; i++)
            {
                extras[i] = new RecEquivalenceSpec.ExpressionSpec(
                    BlendOverflowExpressionId(i),
                    RecEquivalenceSpec.EmotionLayer,
                    blendShapes[i % blendShapes.Length],
                    0.1f,
                    0.05f + (0.05f * (i % 3)),
                    curves[i % curves.Length]);
            }

            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.Blend,
                extras);
            var builder = new RecEquivalenceScenarioBuilder("blend-stack-overflow", 0, 2.2d).WithProfile(profile);
            for (int i = 0; i < extras.Length; i++)
            {
                builder.TriggerOn(T(0.10 + (0.05 * i)), BlendOverflowExpressionId(i));
            }

            return builder
                .TriggerOff(T(1.10), BlendOverflowExpressionId(0))
                .TriggerOn(T(1.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOff(T(1.35), BlendOverflowExpressionId(5))
                .TriggerOff(T(1.50), BlendOverflowExpressionId(1))
                .TriggerOff(T(1.65), BlendOverflowExpressionId(17))
                .TriggerOff(T(1.80), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        private static string BlendOverflowExpressionId(int index)
        {
            return "blend-" + (index + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>HID-296: face レイヤーの表情（<see cref="WinkExpressionId"/>。Surprise を 0.6）。</summary>
        private const string WinkExpressionId = "wink";

        private static readonly RecEquivalenceSpec.ExpressionSpec[] WinkExpressions =
        {
            new RecEquivalenceSpec.ExpressionSpec(
                WinkExpressionId, RecEquivalenceSpec.FaceLayer, "Surprise", 0.6f, 0.15f, TransitionCurveType.EaseOut),
        };

        /// <summary>
        /// HID-296: trigger 入力源を emotion と face が宣言し、Expression.Layer が face の表情を押す。録画時は face の子スタックに積まれ、
        /// Export も face のトラックへ置く。
        /// </summary>
        /// <remarks>2 レイヤーの表情を同時に出す区間は作らない（HID-295 の差に左右されないため。<see cref="SharedTriggerTwoLayers"/> と同じ）。</remarks>
        private static RecEquivalenceScenario ExpressionLayerDeclared()
        {
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer, RecEquivalenceSpec.FaceLayer },
                ExclusionMode.LastWins,
                WinkExpressions);
            return new RecEquivalenceScenarioBuilder("expr-layer-declared", 0, 2.0d)
                .WithProfile(profile)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOff(T(0.60), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.95), WinkExpressionId)
                .TriggerOff(T(1.03), WinkExpressionId)
                .TriggerOn(T(1.07), WinkExpressionId)
                .TriggerOff(T(1.40), WinkExpressionId)
                .TriggerOn(T(1.65), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.85), RecEquivalenceSpec.AngryExpressionId)
                .Build();
        }

        /// <summary>
        /// HID-296: trigger 入力源を emotion だけが宣言し、Expression.Layer が face の表情を押す。録画時は宣言している emotion の
        /// 子スタックに積まれ（HID-418 の決定。警告付き）、emotion の表情と LastWins で切り替わる。Export も emotion のトラックへ置く。
        /// </summary>
        private static RecEquivalenceScenario ExpressionLayerUndeclared()
        {
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.LastWins,
                WinkExpressions);
            return new RecEquivalenceScenarioBuilder("expr-layer-undeclared", 0, 2.0d)
                .WithProfile(profile)
                .TriggerOn(T(0.20), RecEquivalenceSpec.SmileExpressionId)
                .TriggerOn(T(0.55), WinkExpressionId)
                .TriggerOff(T(0.90), WinkExpressionId)
                .TriggerOn(T(1.10), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOn(T(1.20), WinkExpressionId)
                .TriggerOff(T(1.30), RecEquivalenceSpec.AngryExpressionId)
                .TriggerOff(T(1.45), WinkExpressionId)
                .TriggerOff(T(1.60), RecEquivalenceSpec.SmileExpressionId)
                .Build();
        }

        /// <summary>
        /// emotion レイヤーを最上位にして、下位レイヤー（overlay の Squint、face の値提供型）を出し続ける（HID-295）。
        /// 表情の無い区間と、表情に含まれない BlendShape（Squint など）では、下位レイヤーの値が見えたままでなければならない。
        /// </summary>
        private static RecEquivalenceScenario LowerLayerThrough()
        {
            var profile = new RecEquivalenceSpec.ProfileVariant(
                new[] { RecEquivalenceSpec.EmotionLayer },
                ExclusionMode.LastWins,
                Array.Empty<RecEquivalenceSpec.ExpressionSpec>(),
                emotionLayerPriority: 3);

            // メッシュの index 5 / 6（Blink / JawOpen）。values は mask の立った順。
            const byte blinkJaw = 0b0110_0000;
            return new RecEquivalenceScenarioBuilder("lower-layer-through", 0, 2.8d)
                .WithProfile(profile)
                .Tag(RecEquivalenceTags.ContributeMask)
                .ValueProviderBaseline(true, new[] { blinkJaw }, new[] { 0.3f, 0.6f })
                .Analog(T(0.05), 0.6f)
                .TriggerOn(T(0.30), RecEquivalenceSpec.SmileExpressionId)
                .Analog(T(0.70), 0.9f)
                .TriggerOff(T(0.90), RecEquivalenceSpec.SmileExpressionId)
                .ValueProvider(T(1.10), true, null, new[] { 0.8f, 0.2f })
                .TriggerOn(T(1.40), RecEquivalenceSpec.AngryExpressionId)
                .Analog(T(1.50), 0.4f)
                .TriggerOn(T(1.70), RecEquivalenceSpec.CalmExpressionId)
                .TriggerOff(T(1.90), RecEquivalenceSpec.CalmExpressionId)
                .Analog(T(2.10), 0.8f)
                .TriggerOff(T(2.20), RecEquivalenceSpec.AngryExpressionId)
                .Build();
        }

        /// <summary>表情・目線・Analog・レイヤー weight を乱数で混ぜた 3 秒の記録。</summary>
        private static RecEquivalenceScenario RandomMix(int seed)
        {
            const double duration = 3d;
            var random = new Random(seed);
            var builder = new RecEquivalenceScenarioBuilder("random-mix-" + seed, seed, duration);
            var held = new List<string>();
            string[] expressions = RecEquivalenceSpec.TriggerExpressionIds;

            double t = 0.05d;
            while (true)
            {
                t += 0.01d + random.NextDouble() * 0.2d;
                if (t > duration - 0.4d)
                {
                    break;
                }

                double time = T(t);
                int action = random.Next(10);
                if (action < 5)
                {
                    bool release = held.Count > 0 && (held.Count >= 3 || random.Next(2) == 0);
                    if (release)
                    {
                        string expressionId = held[random.Next(held.Count)];
                        held.Remove(expressionId);
                        builder.TriggerOff(time, expressionId);
                    }
                    else
                    {
                        string expressionId = expressions[random.Next(expressions.Length)];
                        if (!held.Contains(expressionId))
                        {
                            held.Add(expressionId);
                            builder.TriggerOn(time, expressionId);
                        }
                    }
                }
                else if (action < 7)
                {
                    builder.Gaze(time, (float)(random.NextDouble() * 2d - 1d), (float)(random.NextDouble() * 2d - 1d));
                }
                else if (action < 9)
                {
                    builder.Analog(time, (float)random.NextDouble());
                }
                else
                {
                    builder.LayerWeight(time, (float)Math.Round(random.NextDouble(), 2));
                }
            }

            double releaseTime = duration - 0.35d;
            for (int i = 0; i < held.Count; i++)
            {
                builder.TriggerOff(T(releaseTime + i * 0.02d), held[i]);
            }

            return builder.Build();
        }
    }
}
