namespace Hidano.FacialControl.Adapters.Json.Dto
{
    /// <summary>
    /// <c>expressions[].overlayOverrides[]</c> の 1 エントリ（HID-544）。
    /// 「この表情の間は、Overlay で重ねる Expression <see cref="overlay"/> を Expression <see cref="expression"/> に差し替える」を表す。
    /// Domain 側の対応値型は <see cref="Hidano.FacialControl.Domain.Models.OverlayOverride"/>。
    /// </summary>
    [System.Serializable]
    public sealed class OverlayOverrideDto
    {
        /// <summary>差し替える、Overlay で重ねる Expression の id。</summary>
        public string overlay;

        /// <summary>差し替え先の Expression の id。</summary>
        public string expression;
    }
}
