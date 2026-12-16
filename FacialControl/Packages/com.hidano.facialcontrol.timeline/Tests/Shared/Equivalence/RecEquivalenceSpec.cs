using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>
    /// REC → Timeline 往復検証で使うキャラクター構成（BlendShape・Expression・レイヤー・入力源 id）。
    /// シナリオ生成・Small 層の評価・PlayMode のキャラクター生成が同じ定義を参照する。
    /// </summary>
    public static class RecEquivalenceSpec
    {
        public const string EmotionLayer = "emotion";
        public const string OverlayLayer = "overlay";
        public const string FaceLayer = "face";

        /// <summary>trigger 入力源（<see cref="FakeTriggerAdapterBinding"/> が登録する。InputSystem の trigger sink の代役）。</summary>
        public const string TriggerSourceId = FakeTriggerAdapterBinding.DefaultSlug + ":" + FakeTriggerAdapterBinding.TriggerSub;

        /// <summary>1 軸の Analog 入力源（<see cref="FakeAnalogAdapterBinding"/> の <c>osc:lt</c>）。</summary>
        public const string AnalogSourceId = FakeAnalogAdapterBinding.DefaultSlug + ":" + FakeAnalogAdapterBinding.AnalogSub;

        /// <summary>2 軸の目線入力源（<see cref="FakeAnalogAdapterBinding"/> の <c>osc:gaze</c>）。</summary>
        public const string GazeSourceId = FakeAnalogAdapterBinding.DefaultSlug + ":" + FakeAnalogAdapterBinding.GazeSub;

        /// <summary>Analog 値を掛ける Expression（overlay レイヤー）の消費者の id。</summary>
        public const string AnalogExpressionSourceId = FakeAnalogAdapterBinding.DefaultSlug + ":analog";

        /// <summary>値提供型の入力源（<see cref="FakeValueProviderAdapterBinding"/>）。</summary>
        public const string ValueProviderSourceId = FakeValueProviderAdapterBinding.DefaultSlug;

        /// <summary>REC を参照しない自作の入力源（<see cref="UserWrittenWaveAdapterBinding"/>。face レイヤー）。</summary>
        public const string UserWrittenSourceId = UserWrittenWaveAdapterBinding.DefaultSlug;

        public const string SmileExpressionId = "smile";
        public const string AngryExpressionId = "angry";
        public const string SurpriseExpressionId = "surprise";

        /// <summary>遷移時間 0 の Expression。</summary>
        public const string CalmExpressionId = "calm";

        /// <summary>Analog で駆動する Expression（overlay レイヤー）。</summary>
        public const string SquintExpressionId = "squint";

        /// <summary>
        /// OverrideMask で overlay / face レイヤーを抑制する Expression（emotion レイヤー。HID-297）。
        /// BlendShape は Surprise を別の値で使う（メッシュの BlendShape の並びを変えないため）。
        /// <see cref="TriggerExpressionIds"/> には入れない（乱数シナリオの結果を変えないため）。
        /// </summary>
        public const string ShockExpressionId = "shock";

        public const string LeftEyeName = "LeftEye";
        public const string RightEyeName = "RightEye";

        /// <summary>メッシュの BlendShape（FacialController の index 順）。値提供型の index もこの並び。</summary>
        public static readonly string[] MeshBlendShapes =
        {
            "Smile",
            "Angry",
            "Surprise",
            "Calm",
            "Squint",
            "Blink",
            "JawOpen",
            "EyeWide",
        };

        /// <summary>Analog で駆動する Expression（<see cref="SquintExpressionId"/>）の BlendShape 値（lt = 1 のときの消費者の出力）。</summary>
        public const float AnalogExpressionValue = 0.8f;

        /// <summary>Analog の消費者（<see cref="AnalogExpressionSourceId"/>）の ContributeMask（Squint のビットだけ）。</summary>
        public static byte[] AnalogExpressionMaskBytes()
        {
            int index = Array.IndexOf(MeshBlendShapes, "Squint");
            var mask = new byte[(MeshBlendShapes.Length + 7) / 8];
            mask[index >> 3] |= (byte)(1 << (index & 7));
            return mask;
        }

        /// <summary>値提供型が書く BlendShape の index（Blink / JawOpen / EyeWide）。</summary>
        public static readonly int[] ValueProviderBlendShapeIndices = { 5, 6, 7 };

        /// <summary>emotion レイヤーで trigger から使う Expression。</summary>
        public static readonly string[] TriggerExpressionIds =
        {
            SmileExpressionId,
            AngryExpressionId,
            SurpriseExpressionId,
            CalmExpressionId,
        };

        /// <summary>Expression の定義（id / レイヤー / BlendShape / 値 / 遷移時間 / カーブ）。</summary>
        public static IReadOnlyList<ExpressionSpec> Expressions { get; } = new[]
        {
            new ExpressionSpec(SmileExpressionId, EmotionLayer, "Smile", 1f, 0.3f, TransitionCurveType.Linear),
            new ExpressionSpec(AngryExpressionId, EmotionLayer, "Angry", 1f, 0.2f, TransitionCurveType.EaseOut),
            new ExpressionSpec(SurpriseExpressionId, EmotionLayer, "Surprise", 1f, 0.12f, TransitionCurveType.EaseIn),
            new ExpressionSpec(CalmExpressionId, EmotionLayer, "Calm", 0.7f, 0f, TransitionCurveType.Linear),
            new ExpressionSpec(SquintExpressionId, OverlayLayer, "Squint", AnalogExpressionValue, 0.1f, TransitionCurveType.Linear),
            new ExpressionSpec(ShockExpressionId, EmotionLayer, "Surprise", 0.6f, 0.15f, TransitionCurveType.Linear, OverlayLayer, FaceLayer),
        };

        /// <summary>Profile のレイヤーの宣言順。OverrideMask の bit 位置に対応する。</summary>
        public static readonly string[] LayerOrder = { EmotionLayer, OverlayLayer, FaceLayer };

        /// <summary>Small 層（シーンを使わない遷移計算）で使う Domain の Profile。PlayMode の Profile SO と同じ内容。</summary>
        public static FacialProfile CreateDomainProfile()
        {
            return CreateDomainProfile(ProfileVariant.Standard);
        }

        /// <summary><paramref name="variant"/> の構成で、PlayMode の Profile SO と同じ内容の Domain の Profile を作る。</summary>
        public static FacialProfile CreateDomainProfile(ProfileVariant variant)
        {
            variant = variant ?? ProfileVariant.Standard;
            IReadOnlyList<ExpressionSpec> specs = variant.AllExpressions;
            var expressions = new Expression[specs.Count];
            for (int i = 0; i < expressions.Length; i++)
            {
                ExpressionSpec spec = specs[i];
                expressions[i] = new Expression(
                    id: spec.Id,
                    name: spec.Id,
                    layer: spec.Layer,
                    transitionDuration: spec.TransitionDuration,
                    transitionCurve: new TransitionCurve(spec.Curve),
                    blendShapeValues: new[] { new BlendShapeMapping(spec.BlendShape, spec.Value) },
                    overrideMask: OverrideMaskOf(spec));
            }

            return new FacialProfile(
                schemaVersion: "1.0.0",
                layers: new[]
                {
                    new LayerDefinition(EmotionLayer, variant.EmotionLayerPriority, variant.EmotionExclusionMode),
                    new LayerDefinition(OverlayLayer, 1, ExclusionMode.LastWins),
                    new LayerDefinition(FaceLayer, 2, ExclusionMode.LastWins),
                },
                expressions: expressions,
                layerInputSources: new[]
                {
                    CreateLayerDeclarations(variant, EmotionLayer, null),
                    CreateLayerDeclarations(variant, OverlayLayer, AnalogExpressionSourceId),
                    CreateLayerDeclarations(variant, FaceLayer, ValueProviderSourceId),
                });
        }

        /// <summary>
        /// レイヤーの inputSources（PlayMode の Profile SO と同じ並び: trigger の宣言が先、レイヤー自身の入力源が後）。
        /// Export は表情トリガーを置くレイヤーをこの宣言で決める（HID-296）。
        /// </summary>
        private static InputSourceDeclaration[] CreateLayerDeclarations(ProfileVariant variant, string layerName, string ownSourceId)
        {
            var declarations = new List<InputSourceDeclaration>(2);
            if (variant.DeclaresTrigger(layerName))
            {
                declarations.Add(new InputSourceDeclaration(TriggerSourceId, null));
            }

            if (ownSourceId != null)
            {
                declarations.Add(new InputSourceDeclaration(ownSourceId, null));
            }

            return declarations.ToArray();
        }

        private static LayerOverrideMask OverrideMaskOf(ExpressionSpec spec)
        {
            int mask = 0;
            for (int i = 0; i < spec.OverrideLayers.Length; i++)
            {
                int bit = Array.IndexOf(LayerOrder, spec.OverrideLayers[i]);
                if (bit >= 0)
                {
                    mask |= 1 << bit;
                }
            }

            return (LayerOverrideMask)mask;
        }

        /// <summary>
        /// シナリオごとの Profile の差分（trigger 入力源を宣言するレイヤー・emotion レイヤーの排他モード・追加の Expression）。
        /// 既定（<see cref="Standard"/>）は trigger を emotion だけが宣言し、emotion は LastWins、Expression は <see cref="Expressions"/> だけ。
        /// </summary>
        public sealed class ProfileVariant
        {
            public static readonly ProfileVariant Standard = new ProfileVariant(
                new[] { EmotionLayer },
                ExclusionMode.LastWins,
                Array.Empty<ExpressionSpec>());

            public ProfileVariant(
                IReadOnlyList<string> triggerLayers,
                ExclusionMode emotionExclusionMode,
                IReadOnlyList<ExpressionSpec> extraExpressions,
                int emotionLayerPriority = 0,
                IReadOnlyList<ExpressionSpec> replacedExpressions = null,
                IReadOnlyList<GazeBiasSpec> gazeBiases = null,
                bool declaresUserWrittenSource = false)
            {
                if (triggerLayers == null)
                {
                    throw new ArgumentNullException(nameof(triggerLayers));
                }

                var layers = new List<string>(triggerLayers.Count);
                for (int i = 0; i < triggerLayers.Count; i++)
                {
                    if (!IsKnownLayer(triggerLayers[i]) || layers.Contains(triggerLayers[i]))
                    {
                        throw new ArgumentException("unknown or duplicate trigger layer: " + triggerLayers[i], nameof(triggerLayers));
                    }

                    layers.Add(triggerLayers[i]);
                }

                var all = new List<ExpressionSpec>(Expressions);
                if (replacedExpressions != null)
                {
                    for (int i = 0; i < replacedExpressions.Count; i++)
                    {
                        ExpressionSpec replacement = replacedExpressions[i];
                        int index = all.FindIndex(existing => string.Equals(existing.Id, replacement.Id, StringComparison.Ordinal));
                        if (index < 0)
                        {
                            throw new ArgumentException("unknown replaced expression: " + replacement.Id, nameof(replacedExpressions));
                        }

                        all[index] = replacement;
                    }
                }

                var extras = new List<ExpressionSpec>();
                if (extraExpressions != null)
                {
                    for (int i = 0; i < extraExpressions.Count; i++)
                    {
                        ExpressionSpec spec = extraExpressions[i];
                        // メッシュに無い BlendShape は Medium で比べられず、Small と比べる BlendShape の集合もずれる。
                        if (Array.IndexOf(MeshBlendShapes, spec.BlendShape) < 0
                            || !IsKnownLayer(spec.Layer)
                            || all.Exists(existing => string.Equals(existing.Id, spec.Id, StringComparison.Ordinal)))
                        {
                            throw new ArgumentException("invalid extra expression: " + spec.Id, nameof(extraExpressions));
                        }

                        extras.Add(spec);
                        all.Add(spec);
                    }
                }

                TriggerLayers = layers.AsReadOnly();
                EmotionExclusionMode = emotionExclusionMode;
                EmotionLayerPriority = emotionLayerPriority;
                ExtraExpressions = extras.AsReadOnly();
                AllExpressions = all.AsReadOnly();
                GazeBiases = gazeBiases != null ? new List<GazeBiasSpec>(gazeBiases).AsReadOnly() : (IReadOnlyList<GazeBiasSpec>)Array.Empty<GazeBiasSpec>();
                DeclaresUserWrittenSource = declaresUserWrittenSource;
            }

            /// <summary>目線 channel の目線バイアス（HID-532。無ければ空）。</summary>
            public IReadOnlyList<GazeBiasSpec> GazeBiases { get; }

            /// <summary>
            /// face レイヤーが、REC を参照しない自作の入力源（<see cref="UserWrittenSourceId"/>）を宣言するか。
            /// 宣言すると、その入力源を登録する binding も Profile に載る。
            /// </summary>
            public bool DeclaresUserWrittenSource { get; }

            /// <summary>trigger 入力源（<see cref="TriggerSourceId"/>）を inputSources に宣言するレイヤー。</summary>
            public IReadOnlyList<string> TriggerLayers { get; }

            public ExclusionMode EmotionExclusionMode { get; }

            /// <summary>
            /// emotion レイヤーの優先度（既定 0 = 最下位）。overlay（1）/ face（2）より大きくすると、emotion が他のレイヤーの上に来る
            /// （表情の無い区間・表情に含まれない BlendShape で、下位レイヤーの値が見えるかを確かめるため。HID-295）。
            /// </summary>
            public int EmotionLayerPriority { get; }

            /// <summary><see cref="Expressions"/> に足す Expression。</summary>
            public IReadOnlyList<ExpressionSpec> ExtraExpressions { get; }

            /// <summary><see cref="Expressions"/> と <see cref="ExtraExpressions"/> を合わせた、Profile に載せる全 Expression。</summary>
            public IReadOnlyList<ExpressionSpec> AllExpressions { get; }

            private static bool IsKnownLayer(string layerName)
            {
                return string.Equals(layerName, EmotionLayer, StringComparison.Ordinal)
                    || string.Equals(layerName, OverlayLayer, StringComparison.Ordinal)
                    || string.Equals(layerName, FaceLayer, StringComparison.Ordinal);
            }

            public bool DeclaresTrigger(string layerName)
            {
                for (int i = 0; i < TriggerLayers.Count; i++)
                {
                    if (string.Equals(TriggerLayers[i], layerName, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public static string CurvePresetName(TransitionCurveType curve)
        {
            switch (curve)
            {
                case TransitionCurveType.EaseIn:
                    return "EaseIn";
                case TransitionCurveType.EaseOut:
                    return "EaseOut";
                case TransitionCurveType.EaseInOut:
                    return "EaseInOut";
                default:
                    return "Linear";
            }
        }

        /// <summary>目線バイアスの 1 項目（<c>GazeExpressionBiasEntry</c> と同じ内容）。</summary>
        public readonly struct GazeBiasSpec
        {
            public GazeBiasSpec(string expressionId, float amount)
            {
                ExpressionId = expressionId;
                Amount = amount;
            }

            public string ExpressionId { get; }

            public float Amount { get; }
        }

        public readonly struct ExpressionSpec
        {
            public ExpressionSpec(
                string id,
                string layer,
                string blendShape,
                float value,
                float transitionDuration,
                TransitionCurveType curve,
                params string[] overrideLayers)
            {
                Id = id;
                Layer = layer;
                BlendShape = blendShape;
                Value = value;
                TransitionDuration = transitionDuration;
                Curve = curve;
                _overrideLayers = overrideLayers;
                _suppressedExpressions = null;
            }

            private ExpressionSpec(ExpressionSpec source, string[] suppressedExpressions)
            {
                Id = source.Id;
                Layer = source.Layer;
                BlendShape = source.BlendShape;
                Value = source.Value;
                TransitionDuration = source.TransitionDuration;
                Curve = source.Curve;
                _overrideLayers = source._overrideLayers;
                _suppressedExpressions = suppressedExpressions;
            }

            private readonly string[] _overrideLayers;
            private readonly string[] _suppressedExpressions;

            /// <summary>この Expression が効いている間、適用度に応じて弱める Expression の id（抑止。HID-531。無ければ空）。</summary>
            public string[] SuppressedExpressions => _suppressedExpressions ?? Array.Empty<string>();

            /// <summary><see cref="SuppressedExpressions"/> だけを差し替えた複製を返す。</summary>
            public ExpressionSpec WithSuppressedExpressions(params string[] expressionIds)
            {
                return new ExpressionSpec(this, expressionIds ?? Array.Empty<string>());
            }

            public string Id { get; }

            public string Layer { get; }

            public string BlendShape { get; }

            /// <summary>BlendShape の値（0..1）。</summary>
            public float Value { get; }

            public float TransitionDuration { get; }

            public TransitionCurveType Curve { get; }

            /// <summary>OverrideMask で抑制するレイヤー名（無ければ空）。</summary>
            public string[] OverrideLayers => _overrideLayers ?? Array.Empty<string>();
        }
    }
}
