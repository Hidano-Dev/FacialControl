using System;

namespace Hidano.FacialControl.Domain.Models
{
    /// <summary>
    /// 「この表情の間は、音素 <see cref="Phoneme"/> の口形を Expression <see cref="ExpressionId"/> に差し替える」
    /// という 1 件の対応（HID-533）。<see cref="Expression.PhonemeOverrides"/> の要素。
    /// </summary>
    /// <remarks>
    /// 音素名はリップシンク側の音素 id（uLipSync の <c>A</c> / <c>I</c> / <c>U</c> / <c>E</c> / <c>O</c> 等）で、
    /// 大文字小文字を区別しない（<see cref="PhonemeEquals"/>）。差し替えるのは口形だけで、
    /// 口を動かす強さ（音素 weight × 音量）はリップシンクの値をそのまま使う。
    /// </remarks>
    public readonly struct PhonemeOverride : IEquatable<PhonemeOverride>
    {
        /// <summary>差し替える音素の id（大文字小文字を区別しない）。</summary>
        public string Phoneme { get; }

        /// <summary>差し替え先の口形を持つ Expression の id。</summary>
        public string ExpressionId { get; }

        /// <summary>対応を作る。空の値は <see cref="Expression"/> の構築時に取り除かれる。</summary>
        /// <param name="phoneme">音素の id。</param>
        /// <param name="expressionId">差し替え先 Expression の id。</param>
        public PhonemeOverride(string phoneme, string expressionId)
        {
            Phoneme = phoneme;
            ExpressionId = expressionId;
        }

        /// <summary>音素 id が同じか（大文字小文字を区別しない）。</summary>
        public static bool PhonemeEquals(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public bool Equals(PhonemeOverride other)
        {
            return string.Equals(Phoneme, other.Phoneme, StringComparison.Ordinal)
                && string.Equals(ExpressionId, other.ExpressionId, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) => obj is PhonemeOverride other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Phoneme != null ? StringComparer.Ordinal.GetHashCode(Phoneme) : 0;
                return (h * 397) ^ (ExpressionId != null ? StringComparer.Ordinal.GetHashCode(ExpressionId) : 0);
            }
        }

        public override string ToString() => $"PhonemeOverride({Phoneme} -> {ExpressionId})";
    }
}
