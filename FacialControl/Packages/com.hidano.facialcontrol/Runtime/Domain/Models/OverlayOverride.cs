using System;

namespace Hidano.FacialControl.Domain.Models
{
    /// <summary>
    /// 「この表情の間は、Overlay で重ねる Expression <see cref="OverlayExpressionId"/> を
    /// Expression <see cref="ExpressionId"/> に差し替える」という 1 件の対応（HID-544）。
    /// <see cref="Expression.OverlayOverrides"/> の要素。
    /// </summary>
    /// <remarks>
    /// 例: ジト目の表情に <c>blink → blink_jitome</c> があれば、ジト目がアクティブな間、
    /// InputSystem の Overlay 行で重ねる blink は blink_jitome の形で出す（重ねる強さは Overlay 行の入力値のまま）。
    /// Expression id は大文字小文字を区別する。
    /// </remarks>
    public readonly struct OverlayOverride : IEquatable<OverlayOverride>
    {
        /// <summary>差し替える、Overlay で重ねる Expression の id。</summary>
        public string OverlayExpressionId { get; }

        /// <summary>差し替え先の Expression の id。</summary>
        public string ExpressionId { get; }

        /// <summary>対応を作る。空の値は <see cref="Expression"/> の構築時に取り除かれる。</summary>
        /// <param name="overlayExpressionId">Overlay で重ねる Expression の id。</param>
        /// <param name="expressionId">差し替え先 Expression の id。</param>
        public OverlayOverride(string overlayExpressionId, string expressionId)
        {
            OverlayExpressionId = overlayExpressionId;
            ExpressionId = expressionId;
        }

        public bool Equals(OverlayOverride other)
        {
            return string.Equals(OverlayExpressionId, other.OverlayExpressionId, StringComparison.Ordinal)
                && string.Equals(ExpressionId, other.ExpressionId, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) => obj is OverlayOverride other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = OverlayExpressionId != null ? StringComparer.Ordinal.GetHashCode(OverlayExpressionId) : 0;
                return (h * 397) ^ (ExpressionId != null ? StringComparer.Ordinal.GetHashCode(ExpressionId) : 0);
            }
        }

        public override string ToString() => $"OverlayOverride({OverlayExpressionId} -> {ExpressionId})";
    }
}
