namespace Hidano.FacialControl.Adapters.Json.Dto
{
    /// <summary>
    /// <c>expressions[].phonemeOverrides[]</c> の 1 エントリ（HID-533）。
    /// 「この表情の間は音素 <see cref="phoneme"/> の口形を Expression <see cref="expression"/> にする」を表す。
    /// Domain 側の対応値型は <see cref="Hidano.FacialControl.Domain.Models.PhonemeOverride"/>。
    /// </summary>
    [System.Serializable]
    public sealed class PhonemeOverrideDto
    {
        /// <summary>音素の id（uLipSync の <c>A</c> / <c>I</c> / <c>U</c> / <c>E</c> / <c>O</c> 等。大文字小文字を区別しない）。</summary>
        public string phoneme;

        /// <summary>差し替え先の口形を持つ Expression の id。</summary>
        public string expression;
    }
}
