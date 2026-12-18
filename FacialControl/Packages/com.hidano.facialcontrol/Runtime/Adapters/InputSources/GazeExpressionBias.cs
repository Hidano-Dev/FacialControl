using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.InputSources
{
    /// <summary>
    /// 目線バイアス (HID-532) の計算。目線の入力 y から「Expression の適用度 × バイアス量」の合計を引き、-1..1 に収める。
    /// </summary>
    /// <remarks>
    /// Profile のバイアス量 (<see cref="GazeExpressionBiasEntry.amount"/>。0..1) は、1 が入力 y の上下の幅いっぱい (2) にあたる
    /// (HID-600)。<see cref="ToInputAmount"/> で「入力 y から引く量」に直してから使う。記録の設定
    /// (<see cref="GazeBiasConfigSnapshot.Amount"/>) は直した後の量を持つので、そのまま引く。
    /// 目線ボーン (<see cref="Bone.GazeBonePoseProvider"/>)・OSC 送信用の目線 snapshot・Timeline の Editor プレビューが
    /// 同じ計算を使い、操作側と受信側で同じ見た目にする。OSC 受信側では Expression が動かないので適用度は 0 になり、
    /// 受け取った (バイアス込みの) 値がそのまま使われる。ヒープ確保をしないので毎フレーム呼んでよい。
    /// </remarks>
    public static class GazeExpressionBias
    {
        /// <summary>Profile のバイアス量 1 あたりの「入力 y から引く量」。入力 y の幅 (-1..1) と同じ 2。</summary>
        public const float InputAmountPerProfileAmount = 2f;

        /// <summary>
        /// Profile のバイアス量 (<see cref="GazeExpressionBiasEntry.amount"/>) を「入力 y から引く量」に直す。
        /// ライブの計算と記録の設定 (<see cref="GazeBiasConfigSnapshot.Amount"/>) の両方がこの値を使う。
        /// </summary>
        public static float ToInputAmount(float profileAmount)
        {
            return profileAmount * InputAmountPerProfileAmount;
        }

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

                bias += Mathf.Clamp01(weight) * ToInputAmount(entry.amount);
                any = true;
            }

            return any ? Mathf.Clamp(y - bias, -1f, 1f) : y;
        }

        /// <summary>
        /// 記録の開始時に固めた目線の設定（<see cref="GazeChannelConfigSnapshot"/>）のバイアスで、
        /// <see cref="ApplyToY(GazeChannel, IExpressionWeightSource, float)"/> と同じ計算をする（REC の再生。HID-582）。
        /// 記録の量は「入力 y から引く量」なので <see cref="ToInputAmount"/> を通さない。
        /// </summary>
        public static float ApplyToYFromSnapshot(GazeChannelConfigSnapshot channel, IExpressionWeightSource weights, float y)
        {
            IReadOnlyList<GazeBiasConfigSnapshot> entries = channel != null ? channel.Biases : null;
            if (entries == null || entries.Count == 0 || weights == null)
            {
                return y;
            }

            float bias = 0f;
            bool any = false;
            for (int i = 0; i < entries.Count; i++)
            {
                GazeBiasConfigSnapshot entry = entries[i];
                if (string.IsNullOrEmpty(entry.ExpressionId) || !weights.TryGetExpressionWeight(entry.ExpressionId, out float weight))
                {
                    continue;
                }

                bias += Mathf.Clamp01(weight) * entry.Amount;
                any = true;
            }

            return any ? Mathf.Clamp(y - bias, -1f, 1f) : y;
        }

        /// <summary>有効な項目 (Expression id が空でない) を 1 つ以上持つとき true（記録の設定版）。</summary>
        public static bool HasSnapshotEntries(GazeChannelConfigSnapshot channel)
        {
            IReadOnlyList<GazeBiasConfigSnapshot> entries = channel != null ? channel.Biases : null;
            if (entries == null)
            {
                return false;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                if (!string.IsNullOrEmpty(entries[i].ExpressionId))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsValid(GazeExpressionBiasEntry entry)
        {
            return entry != null && !string.IsNullOrEmpty(entry.expressionId);
        }
    }
}
