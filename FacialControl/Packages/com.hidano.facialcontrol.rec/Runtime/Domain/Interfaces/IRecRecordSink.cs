using System;

namespace Hidano.FacialControl.Rec.Domain.Interfaces
{
    /// <summary>
    /// 組み立て済みの <c>.fcrec</c> v2 のレコードを受け取って書き出す口（HID-581）。<c>RecStreamWriter</c> が実装する。
    /// </summary>
    /// <remarks>
    /// 呼び出しはメインスレッドから。<see cref="AppendRecords"/> は毎フレーム呼ばれるので、実装はヒープ確保をしないこと
    /// （渡された span は呼び出し中だけ有効。残すなら複製する）。Header と Footer は実装が書く。
    /// </remarks>
    public interface IRecRecordSink
    {
        /// <summary>書き出しを始める。<paramref name="maxRecordBytes"/> は 1 回の <see cref="AppendRecords"/> の大きさの見込み。</summary>
        void Open(int maxRecordBytes);

        /// <summary>レコード（種類 + 長さ + 本体の並び）を <paramref name="recordCount"/> 個まとめて追記する。</summary>
        void AppendRecords(ReadOnlySpan<byte> records, int recordCount);

        /// <summary>Footer を書いて終える。</summary>
        /// <param name="frameCount">録画したフレーム数。</param>
        /// <param name="durationSeconds">全フレームの dt の合計（秒）。</param>
        /// <param name="wallClockSeconds">実時刻での録画の長さ（秒。メタデータ）。</param>
        void Complete(long frameCount, double durationSeconds, double wallClockSeconds);
    }
}
