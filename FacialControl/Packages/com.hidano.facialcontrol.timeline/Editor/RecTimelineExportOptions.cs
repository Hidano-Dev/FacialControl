namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>REC → Timeline / AnimationClip の書き出しの選択（HID-583）。</summary>
    public sealed class RecTimelineExportOptions
    {
        /// <summary>既定（値の保持）。</summary>
        public static RecTimelineExportOptions Default { get; } = new RecTimelineExportOptions();

        /// <summary>
        /// 録画したフレームの間を線形に補間するか。既定 false は値の保持（次の録画フレームまで直前の値のまま。HID-582 の既定と同じ）。
        /// true にすると録画と違うフレームレートで再生・サンプリングしたときに滑らかになるが、録画の値そのものではなくなる。
        /// </summary>
        public bool InterpolateBetweenFrames { get; set; }
    }
}
