using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// 入力源ごとの出力の記録（HID-580）を 1 フレームずつ受け取る口。REC の記録側が実装する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 呼び出しはすべてメインスレッドから同期で行う。<see cref="OnFrameCaptured"/> に渡す
    /// <see cref="SourceOutputFrame"/> は使い回すバッファで、次のフレームで上書きされる。残す値は呼び出し中に複製すること。
    /// <see cref="OnFrameCaptured"/> は毎フレーム呼ばれるので、実装はヒープ確保をしないこと。
    /// </para>
    /// <para>
    /// 記録はフレーム境界で始まる: 開始後の最初のフレーム（<see cref="SourceOutputFrame.FrameIndex"/> が 0）から届く。
    /// レイアウトが変わったフレーム（<see cref="SourceOutputFrame.LayoutVersion"/> が変わる）では、
    /// スロットや目線の id 表を読み直すこと。
    /// </para>
    /// </remarks>
    public interface ISourceOutputFrameSink
    {
        /// <summary>
        /// 記録を始めたときに 1 回呼ぶ。<paramref name="snapshot"/> は下流の再計算が読む設定（記録の開始時の値）。
        /// <paramref name="frame"/> はこの記録で使い回すバッファ（まだフレームは入っていない）。
        /// </summary>
        void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame);

        /// <summary>1 フレームぶんの記録が揃ったときに呼ぶ（合成と目線の適用の後）。</summary>
        void OnFrameCaptured(SourceOutputFrame frame);

        /// <summary>記録を止めたとき（明示の停止、または FacialController の再初期化・無効化・破棄）に 1 回呼ぶ。</summary>
        void OnCaptureStopped();
    }
}
