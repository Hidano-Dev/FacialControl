using System.Net;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// UDP データグラム送信の抽象。OSC bundle 等のワイヤ送出をソケット実装から切り離す。
    /// 本番実装は <see cref="UdpDatagramSender"/>（<c>System.Net.Sockets.UdpClient</c>）、
    /// テストは osc の Tests/EditMode/Testing の <c>FakeDatagramSender</c> でパケットをメモリに記録する。
    /// </summary>
    public interface IDatagramSender
    {
        /// <summary>
        /// <paramref name="buffer"/> の先頭 <paramref name="length"/> バイトを <paramref name="endpoint"/> へ送信する。
        /// <see cref="OscSender"/> は送信スレッド（<see cref="OscSendWorker"/>）から呼ぶので、メインスレッド以外から
        /// 呼ばれてよい実装にする。OS の送信を待ってブロックしてもよい（メインスレッドは待たない。HID-421）。
        /// </summary>
        void Send(byte[] buffer, int length, IPEndPoint endpoint);
    }
}
