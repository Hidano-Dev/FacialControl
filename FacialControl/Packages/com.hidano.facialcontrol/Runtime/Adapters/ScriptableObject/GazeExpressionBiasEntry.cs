using System;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject
{
    /// <summary>
    /// 目線バイアスの 1 項目 (HID-532)。<see cref="expressionId"/> の Expression が効いている間、
    /// その適用度 (0..1) × <see cref="amount"/> だけ目線の入力 y (-1..1) を下げる。
    /// </summary>
    [Serializable]
    public sealed class GazeExpressionBiasEntry
    {
        /// <summary>適用度を読む Expression の id。</summary>
        public string expressionId = string.Empty;

        /// <summary>適用度 1 のときに目線の入力 y から引く量 (入力値の単位。1 で下方向の可動範囲いっぱい)。</summary>
        [Range(0f, 1f)] public float amount = 0.2f;

        /// <summary>同じ値を持つ新しいインスタンスを返す。</summary>
        public GazeExpressionBiasEntry Clone()
        {
            return (GazeExpressionBiasEntry)MemberwiseClone();
        }
    }
}
