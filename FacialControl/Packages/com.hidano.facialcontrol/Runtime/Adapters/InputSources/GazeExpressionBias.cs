using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.InputSources
{
    /// <summary>
    /// 目線バイアス (HID-532) の計算。目線の入力 y から「Expression の適用度 × バイアス量」の合計を引き、-1..1 に収める。
    /// </summary>
    /// <remarks>
    /// 目線ボーン (<see cref="Bone.GazeBonePoseProvider"/>)・OSC 送信用の目線 snapshot・Timeline の Editor プレビューが
    /// 同じ計算を使い、操作側と受信側で同じ見た目にする。OSC 受信側では Expression が動かないので適用度は 0 になり、
    /// 受け取った (バイアス込みの) 値がそのまま使われる。ヒープ確保をしないので毎フレーム呼んでよい。
    /// </remarks>
    public static class GazeExpressionBias
    {
        /// <summary>有効な項目 (Expression id が空でない) を 1 つ以上持つとき true。</summary>
        public static bool HasEntries(GazeChannel channel)
        {
            List<GazeExpressionBiasEntry> entries = channel != null ? channel.expressionBiases : null;
            if (entries == null)
            {
                return false;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                if (IsValid(entries[i]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// <paramref name="y"/> からバイアスを引いて -1..1 に収めた値を返す。
        /// 項目が無い・<paramref name="weights"/> が null のときは <paramref name="y"/> をそのまま返す。
        /// </summary>
        public static float ApplyToY(GazeChannel channel, IExpressionWeightSource weights, float y)
        {
            List<GazeExpressionBiasEntry> entries = channel != null ? channel.expressionBiases : null;
            if (entries == null || entries.Count == 0 || weights == null)
            {
                return y;
            }

            float bias = 0f;
            bool any = false;
            for (int i = 0; i < entries.Count; i++)
            {
                GazeExpressionBiasEntry entry = entries[i];
                if (!IsValid(entry) || !weights.TryGetExpressionWeight(entry.expressionId, out float weight))
                {
                    continue;
                }

                bias += Mathf.Clamp01(weight) * entry.amount;
                any = true;
            }

            return any ? Mathf.Clamp(y - bias, -1f, 1f) : y;
        }

        private static bool IsValid(GazeExpressionBiasEntry entry)
        {
            return entry != null && !string.IsNullOrEmpty(entry.expressionId);
        }
    }
}
