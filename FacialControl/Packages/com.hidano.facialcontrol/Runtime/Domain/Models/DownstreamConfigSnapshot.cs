using System;
using System.Collections.Generic;

namespace Hidano.FacialControl.Domain.Models
{
    /// <summary>
    /// 入力源の出力から先（合成・clamp・レイヤー間の合成・OverrideMask・抑止・目線のボーン）を計算し直すときに読む設定を、
    /// 記録の開始時に固めたもの（HID-580）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// REC の再生は、記録した入力源ごとの出力から下流をライブと同じコードで計算し直す（HID-576 の案 A-2）。
    /// そのとき今の Profile や Inspector の値を読むと、録画中の表情と変わる（HID-576 の 2/3 の L1〜L4）。
    /// そこで下流が読む設定を、記録の開始時にこの型へ複製して固める。
    /// </para>
    /// <para>
    /// <see cref="Expressions"/> の index は <see cref="Services.SourceOutputFrame"/> の Expression のハンドルと同じ。
    /// 作成後は変わらない（渡された配列は複製する）。
    /// </para>
    /// </remarks>
    public sealed class DownstreamConfigSnapshot
    {
        /// <summary>スナップショットを作る。各配列は複製する。</summary>
        public DownstreamConfigSnapshot(
            IReadOnlyList<string> blendShapeNames,
            IReadOnlyList<float> baseValues,
            IReadOnlyList<LayerConfigSnapshot> layers,
            IReadOnlyList<ExpressionConfigSnapshot> expressions,
            IReadOnlyList<GazeChannelConfigSnapshot> gazeChannels)
        {
            BlendShapeNames = Copy(blendShapeNames);
            BaseValues = Copy(baseValues);
            Layers = Copy(layers);
            Expressions = Copy(expressions);
            GazeChannels = CopyNonNull(gazeChannels);
        }

        /// <summary>BlendShape 名（合成の出力の並び）。</summary>
        public IReadOnlyList<string> BlendShapeNames { get; }

        /// <summary>ベース表情を BlendShape index 順に解決した出力の初期値（0..1）。</summary>
        public IReadOnlyList<float> BaseValues { get; }

        /// <summary>レイヤー（Profile の宣言順。index がレイヤー index）。</summary>
        public IReadOnlyList<LayerConfigSnapshot> Layers { get; }

        /// <summary>Expression（index が <see cref="Services.SourceOutputFrame"/> のハンドル）。</summary>
        public IReadOnlyList<ExpressionConfigSnapshot> Expressions { get; }

        /// <summary>目線の channel の設定。</summary>
        public IReadOnlyList<GazeChannelConfigSnapshot> GazeChannels { get; }

        private static T[] Copy<T>(IReadOnlyList<T> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<T>();
            }

            var copy = new T[source.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = source[i];
            }
            return copy;
        }

        private static T[] CopyNonNull<T>(IReadOnlyList<T> source) where T : class
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<T>();
            }

            var copy = new List<T>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null)
                {
                    copy.Add(source[i]);
                }
            }
            return copy.ToArray();
        }
    }

    /// <summary>レイヤーの設定（優先度と合成方法）。</summary>
    public readonly struct LayerConfigSnapshot
    {
        public LayerConfigSnapshot(string name, int priority, ExclusionMode exclusionMode)
        {
            Name = name ?? string.Empty;
            Priority = priority;
            ExclusionMode = exclusionMode;
        }

        /// <summary>レイヤー名。</summary>
        public string Name { get; }

        /// <summary>レイヤー間の合成の優先度。</summary>
        public int Priority { get; }

        /// <summary>レイヤー内の排他モード。</summary>
        public ExclusionMode ExclusionMode { get; }
    }

    /// <summary>Expression の、下流が読む設定（所属レイヤー・OverrideMask・抑止リスト）。</summary>
    public sealed class ExpressionConfigSnapshot
    {
        public ExpressionConfigSnapshot(string id, string layer, LayerOverrideMask overrideMask, IReadOnlyList<string> suppressedExpressionIds)
        {
            Id = id ?? string.Empty;
            Layer = layer ?? string.Empty;
            OverrideMask = overrideMask;
            if (suppressedExpressionIds == null || suppressedExpressionIds.Count == 0)
            {
                SuppressedExpressionIds = Array.Empty<string>();
            }
            else
            {
                var copy = new string[suppressedExpressionIds.Count];
                for (int i = 0; i < copy.Length; i++)
                {
                    copy[i] = suppressedExpressionIds[i];
                }
                SuppressedExpressionIds = copy;
            }
        }

        /// <summary>Expression の id。</summary>
        public string Id { get; }

        /// <summary>実効の所属レイヤー（<see cref="FacialProfile.GetEffectiveLayer"/>）。</summary>
        public string Layer { get; }

        /// <summary>他レイヤーを抑制する OverrideMask（bit 位置はレイヤーの宣言順）。</summary>
        public LayerOverrideMask OverrideMask { get; }

        /// <summary>この Expression が止める Expression の id（抑止リスト。HID-531）。</summary>
        public IReadOnlyList<string> SuppressedExpressionIds { get; }
    }

    /// <summary>目線の channel の設定（角度範囲とバイアス）。</summary>
    public sealed class GazeChannelConfigSnapshot
    {
        public GazeChannelConfigSnapshot(
            string channelId,
            float lookUpAngle,
            float lookDownAngle,
            float outerYawAngle,
            float innerYawAngle,
            IReadOnlyList<GazeBiasConfigSnapshot> biases)
        {
            ChannelId = channelId ?? string.Empty;
            LookUpAngle = lookUpAngle;
            LookDownAngle = lookDownAngle;
            OuterYawAngle = outerYawAngle;
            InnerYawAngle = innerYawAngle;
            if (biases == null || biases.Count == 0)
            {
                Biases = Array.Empty<GazeBiasConfigSnapshot>();
            }
            else
            {
                var copy = new GazeBiasConfigSnapshot[biases.Count];
                for (int i = 0; i < copy.Length; i++)
                {
                    copy[i] = biases[i];
                }
                Biases = copy;
            }
        }

        /// <summary>channel id。</summary>
        public string ChannelId { get; }

        /// <summary>上方向の最大角（度）。</summary>
        public float LookUpAngle { get; }

        /// <summary>下方向の最大角（度）。</summary>
        public float LookDownAngle { get; }

        /// <summary>外側方向の最大角（度）。</summary>
        public float OuterYawAngle { get; }

        /// <summary>内側方向の最大角（度）。</summary>
        public float InnerYawAngle { get; }

        /// <summary>目線バイアス（HID-532）。</summary>
        public IReadOnlyList<GazeBiasConfigSnapshot> Biases { get; }
    }

    /// <summary>目線バイアスの 1 項目（Expression の適用度 × 量を y から引く）。</summary>
    public readonly struct GazeBiasConfigSnapshot
    {
        public GazeBiasConfigSnapshot(string expressionId, float amount)
        {
            ExpressionId = expressionId ?? string.Empty;
            Amount = amount;
        }

        /// <summary>バイアスを掛ける Expression の id。</summary>
        public string ExpressionId { get; }

        /// <summary>
        /// 適用度 1 のときに入力 y (-1..1) から引く量。Profile のバイアス量 (0..1) ではなく、それを入力 y の単位に直した値 (0..2)。
        /// </summary>
        public float Amount { get; }
    }
}
