using System;
using System.Collections;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// レイヤー優先度に基づくウェイトブレンドを行う静的サービス。
    /// 全メソッドは GC フリーで動作する（事前確保済み配列の再利用を前提）。
    /// <para>
    /// <see cref="LayerOverrideMask"/> による他レイヤー抑制は <c>LayerUseCase</c> が
    /// 最終ブレンド前に対象レイヤーを除外する形で適用する（本クラスは OverrideMask を関知しない）。
    /// </para>
    /// </summary>
    public static class LayerBlender
    {
        /// <summary>
        /// レイヤーブレンドの入力データ。
        /// 各レイヤーの優先度、ウェイト、BlendShape 値を保持する。
        /// </summary>
        public readonly struct LayerInput
        {
            /// <summary>
            /// レイヤー優先度（値が大きいほど優先）
            /// </summary>
            public int Priority { get; }

            /// <summary>
            /// レイヤーウェイト（0〜1、範囲外は自動クランプ）
            /// </summary>
            public float Weight { get; }

            /// <summary>
            /// レイヤーの BlendShape ウェイト値
            /// </summary>
            public ReadOnlyMemory<float> BlendShapeValues { get; }

            /// <summary>
            /// レイヤーが上書きする BlendShape index 集合。null のときは全 index を対象とする。
            /// </summary>
            public BitArray ContributeMask { get; }

            /// <summary>
            /// BlendShape ごとの補間率（0..1。HID-544）。空なら全 index が補間率 1（置き換え）。
            /// 補間率 <c>a</c> の index は <c>下 + (値 − 下 × a) × weight</c> で合成する
            /// （値は「目標値 × a」で渡す。<see cref="Hidano.FacialControl.Domain.Interfaces.IBlendCoverageSource"/>）。
            /// </summary>
            public ReadOnlyMemory<float> BlendCoverage { get; }

            public LayerInput(int priority, float weight, float[] blendShapeValues)
                : this(priority, weight, blendShapeValues, contributeMask: null)
            {
            }

            public LayerInput(int priority, float weight, float[] blendShapeValues, BitArray contributeMask)
                : this(priority, weight, blendShapeValues, contributeMask, blendCoverage: null)
            {
            }

            public LayerInput(
                int priority,
                float weight,
                float[] blendShapeValues,
                BitArray contributeMask,
                float[] blendCoverage)
            {
                Priority = priority;
                Weight = weight;
                BlendShapeValues = blendShapeValues ?? Array.Empty<float>();
                ContributeMask = contributeMask;
                BlendCoverage = blendCoverage ?? Array.Empty<float>();
            }
        }

        /// <summary>
        /// レイヤー優先度に基づく BlendShape ウェイトブレンドを計算する。
        /// 低優先度から順に適用し、高優先度のレイヤーが weight に応じて上書きする。
        /// weight=1.0 で完全上書き、weight=0.0 で下位レイヤー値が維持される。
        /// </summary>
        /// <param name="layers">ブレンド対象のレイヤー入力配列</param>
        /// <param name="output">出力先 BlendShape ウェイト配列</param>
        public static void Blend(ReadOnlySpan<LayerInput> layers, Span<float> output)
        {
            if (layers.Length == 0 || output.Length == 0)
                return;

            // 優先度順にソートするためインデックス配列を使用
            // スタック上で処理（小規模レイヤー数を想定）
            Span<int> indices = layers.Length <= 16
                ? stackalloc int[layers.Length]
                : new int[layers.Length];

            for (int i = 0; i < layers.Length; i++)
                indices[i] = i;

            // 優先度昇順でソート（挿入ソート: レイヤー数が少ないため効率的）
            for (int i = 1; i < indices.Length; i++)
            {
                int key = indices[i];
                int j = i - 1;
                while (j >= 0 && layers[indices[j]].Priority > layers[key].Priority)
                {
                    indices[j + 1] = indices[j];
                    j--;
                }
                indices[j + 1] = key;
            }

            // 安定ソート: 同一優先度では元の入力順を維持（挿入ソートなので自然に安定）

            // 最低優先度のレイヤーで初期化。
            // mask=null かつ補間率なしの場合は output 全体を上書きし、それ以外は BlendOver で mask=true index
            // （mask=null なら全 index）を下の値から重ねる。mask=false index は呼出側 output の前値
            // （= BaseExpression の値や前フレーム値）を保持する。
            int firstIdx = indices[0];
            float firstWeight = Clamp01(layers[firstIdx].Weight);
            var firstValues = layers[firstIdx].BlendShapeValues.Span;
            var firstMask = layers[firstIdx].ContributeMask;
            int blendLength = Math.Min(output.Length, firstValues.Length);

            if (firstMask == null && layers[firstIdx].BlendCoverage.Length == 0)
            {
                for (int i = 0; i < blendLength; i++)
                {
                    output[i] = Clamp01(firstValues[i] * firstWeight);
                }
            }
            else
            {
                BlendOver(output, firstValues, firstMask, layers[firstIdx].BlendCoverage.Span, firstWeight);
            }

            // 残りのレイヤーを優先度順に上書きブレンド
            for (int layerIdx = 1; layerIdx < indices.Length; layerIdx++)
            {
                int idx = indices[layerIdx];
                BlendOver(
                    output,
                    layers[idx].BlendShapeValues.Span,
                    layers[idx].ContributeMask,
                    layers[idx].BlendCoverage.Span,
                    Clamp01(layers[idx].Weight));
            }
        }

        // 1 レイヤーを output に重ねる。mask が null なら全 index が対象。
        // 補間率が無い index は lerp(下, 値, weight)、補間率 a の index は 下 + (値 − 下 × a) × weight（HID-544）。
        private static void BlendOver(
            Span<float> output,
            ReadOnlySpan<float> values,
            BitArray mask,
            ReadOnlySpan<float> coverage,
            float weight)
        {
            int len = Math.Min(output.Length, values.Length);
            bool hasCoverage = coverage.Length > 0;
            for (int i = 0; i < len; i++)
            {
                if (mask != null && !mask[i])
                {
                    continue;
                }

                float lower = output[i];
                float covered = hasCoverage && i < coverage.Length ? lower * coverage[i] : lower;
                output[i] = Clamp01(lower + (values[i] - covered) * weight);
            }
        }

        /// <summary>
        /// レイヤーブレンド: 配列ベースのオーバーロード。
        /// </summary>
        public static void Blend(LayerInput[] layers, float[] output)
        {
            Blend(
                new ReadOnlySpan<LayerInput>(layers),
                new Span<float>(output));
        }

        private static float Clamp01(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }
    }
}
