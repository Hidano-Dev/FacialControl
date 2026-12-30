using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// プロセス内の OSC 受信ソケットをポートごとに 1 つへまとめる登録簿（HID-420）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 同じポートを受ける <see cref="OscUdpReceiveLoop"/> が複数あっても、ソケットと受信スレッドは 1 つだけ作り、
    /// 受け取ったデータグラムを購読しているループ全員のリングへ配る。これで、同じポートを複数のキャラクターで
    /// 受けられる（ユニキャストでも全員に届く。OS に任せた SO_REUSEADDR の共有では、ユニキャストは
    /// 1 つのソケットにしか届かない）。各ループは自分の対応表で解決するので、BlendShape の対応はキャラクターごとに決まる。
    /// </para>
    /// <para>
    /// 別プロセスや、この登録簿を通さないソケットとの共有は、これまでどおり OS の振る舞いに従う。
    /// </para>
    /// </remarks>
    internal static class OscUdpPortHub
    {
        private static readonly object s_lock = new object();
        private static readonly Dictionary<int, OscUdpSharedPort> s_ports = new Dictionary<int, OscUdpSharedPort>();

        /// <summary>
        /// <paramref name="port"/> の共有ソケットに <paramref name="subscriber"/> を加える。まだ無ければ bind して受信を始める。
        /// bind できなければ null を返し、<paramref name="error"/> に理由を入れる。
        /// </summary>
        public static OscUdpSharedPort Acquire(int port, in OscReceiveOptions options, OscUdpReceiveLoop subscriber,
            out Exception error)
        {
            if (subscriber == null) throw new ArgumentNullException(nameof(subscriber));
            lock (s_lock)
            {
                if (s_ports.TryGetValue(port, out OscUdpSharedPort shared) && shared.TrySubscribe(subscriber))
                {
                    shared.EnsureReceiveBufferSize(options.SocketReceiveBufferBytes);
                    error = null;
                    return shared;
                }

                // 無い、または受信スレッドが終わりかけている（終わった後の購読は誰にも配られない）。開き直す。
                shared = OscUdpSharedPort.TryOpen(port, options, out error);
                if (shared == null)
                {
                    return null;
                }
                s_ports[port] = shared;
                // 最初の購読者を登録してから受信スレッドを起動する。先に起動すると、購読者の
                // CaptureRemoteEndPoints を見ないまま Receive で待ち、最初のデータグラムの送信元を取りこぼす。
                shared.TrySubscribe(subscriber);
                shared.StartThread();
                return shared;
            }
        }

        /// <summary>
        /// <paramref name="subscriber"/> を外す。最後の購読者だったらソケットを閉じ、受信スレッドの終了を待つ。
        /// </summary>
        public static void Release(OscUdpSharedPort shared, OscUdpReceiveLoop subscriber)
        {
            if (shared == null) return;
            bool close;
            lock (s_lock)
            {
                close = shared.Unsubscribe(subscriber) == 0;
                if (close && s_ports.TryGetValue(shared.Port, out OscUdpSharedPort current) && current == shared)
                {
                    s_ports.Remove(shared.Port);
                }
            }

            if (close)
            {
                shared.Close();
            }
        }

        /// <summary>このプロセスの登録簿が <paramref name="port"/> を受信中なら true。</summary>
        public static bool IsPortOpen(int port)
        {
            lock (s_lock)
            {
                return s_ports.TryGetValue(port, out OscUdpSharedPort shared) && shared.IsAlive;
            }
        }
    }

    /// <summary>1 つのポートのソケットと受信スレッド。受けたデータグラムを購読者へ配る。</summary>
    internal sealed class OscUdpSharedPort
    {
        // UDP の最大ペイロード（65,507 バイト）が必ず収まる大きさ。リングのスロットより大きいものは購読者ごとに oversized として数える。
        private const int ScratchBytes = 65536;

        // Windows の SIO_UDP_CONNRESET。対応表要求の宛先が閉じていても、次の受信を ConnectionReset で失敗させない。
        private const int SioUdpConnReset = -1744830452;
        private static readonly EndPoint s_anyEndPoint = new IPEndPoint(IPAddress.IPv6Any, 0);

        private readonly int _port;
        private readonly byte[] _scratch = new byte[ScratchBytes];
        private readonly object _subscribersLock = new object();
        private OscUdpReceiveLoop[] _subscribers = Array.Empty<OscUdpReceiveLoop>();
        private Socket _socket;
        private Thread _thread;
        private int _stopRequested;
        // 受信スレッドが終わる（終わった）。_subscribersLock の中で立て、立った後は購読を受け付けない。
        private int _dead;

        private OscUdpSharedPort(int port, Socket socket)
        {
            _port = port;
            _socket = socket;
        }

        public int Port => _port;

        /// <summary>ソケットが開いていて、受信スレッドが動いているなら true。</summary>
        public bool IsAlive => Volatile.Read(ref _stopRequested) == 0 && Volatile.Read(ref _dead) == 0;

        public static OscUdpSharedPort TryOpen(int port, in OscReceiveOptions options, out Exception error)
        {
            Socket socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.IPv6Only, false);
                if (options.SocketReceiveBufferBytes != 0)
                    socket.ReceiveBufferSize = options.SocketReceiveBufferBytes;
                socket.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                DisableConnectionResetReporting(socket);

                error = null;
                return new OscUdpSharedPort(port, socket);
            }
            catch (Exception ex)
            {
                try { socket?.Close(); }
                catch (SocketException) { }
                error = ex;
                return null;
            }
        }

        /// <summary>受信スレッドを起動する。<see cref="TryOpen"/> の後、最初の購読者を加えてから 1 回だけ呼ぶ。</summary>
        public void StartThread()
        {
            _thread = new Thread(ReceiveThreadMain)
            {
                IsBackground = true,
                Name = "FacialControl.OscReceive:" + _port
            };
            _thread.Start();
        }

        /// <summary>後から加わった購読者がより大きい受信バッファを求めたら広げる（狭めはしない）。</summary>
        public void EnsureReceiveBufferSize(int bytes)
        {
            Socket socket = Volatile.Read(ref _socket);
            if (socket == null || bytes <= 0) return;
            try
            {
                if (socket.ReceiveBufferSize < bytes)
                    socket.ReceiveBufferSize = bytes;
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        /// <summary>購読者を加える。受信スレッドが終わっている（終わりかけている）なら加えずに false を返す。</summary>
        public bool TrySubscribe(OscUdpReceiveLoop subscriber)
        {
            lock (_subscribersLock)
            {
                if (Volatile.Read(ref _dead) != 0 || Volatile.Read(ref _stopRequested) != 0) return false;
                OscUdpReceiveLoop[] current = _subscribers;
                if (Array.IndexOf(current, subscriber) >= 0) return true;
                var next = new OscUdpReceiveLoop[current.Length + 1];
                Array.Copy(current, next, current.Length);
                next[current.Length] = subscriber;
                Volatile.Write(ref _subscribers, next);
                return true;
            }
        }

        /// <summary>購読者を外し、残りの数を返す。</summary>
        public int Unsubscribe(OscUdpReceiveLoop subscriber)
        {
            lock (_subscribersLock)
            {
                OscUdpReceiveLoop[] current = _subscribers;
                int index = Array.IndexOf(current, subscriber);
                if (index < 0) return current.Length;
                var next = new OscUdpReceiveLoop[current.Length - 1];
                Array.Copy(current, 0, next, 0, index);
                Array.Copy(current, index + 1, next, index, current.Length - index - 1);
                Volatile.Write(ref _subscribers, next);
                return next.Length;
            }
        }

        /// <summary>
        /// 受信ソケットから <paramref name="remote"/> へデータグラムを送る（送り返した相手の返信がこのポートに届く）。
        /// </summary>
        public bool TrySendTo(byte[] buffer, int length, EndPoint remote)
        {
            if (buffer == null || remote == null) return false;
            Socket socket = Volatile.Read(ref _socket);
            if (socket == null) return false;
            try
            {
                socket.SendTo(buffer, 0, length, SocketFlags.None, remote);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        public void Close()
        {
            Volatile.Write(ref _stopRequested, 1);
            CloseSocket();
            Thread thread = _thread;
            if (thread != null && thread != Thread.CurrentThread)
                thread.Join(500);
        }

        private void ReceiveThreadMain()
        {
            Socket socket = Volatile.Read(ref _socket);
            Exception fault = null;
            try
            {
                while (Volatile.Read(ref _stopRequested) == 0)
                {
                    OscUdpReceiveLoop[] subscribers = Volatile.Read(ref _subscribers);
                    bool capture = false;
                    for (int i = 0; i < subscribers.Length; i++)
                    {
                        try
                        {
                            subscribers[i].NotifyThreadStarted();
                        }
                        catch (Exception ex)
                        {
                            // フックの例外で、同じポートの他の購読者を止めない。
                            subscribers[i].ReportFaultFromSharedPort(ex);
                        }
                        capture |= subscribers[i].CaptureRemoteEndPoints;
                    }

                    int length;
                    EndPoint remote = null;
                    try
                    {
                        // Span<byte> オーバーロードは Unity Mono で呼び出しごとに一時配列を確保するため、byte[] オーバーロードで受ける。
                        if (capture)
                        {
                            remote = s_anyEndPoint;
                            length = socket.ReceiveFrom(_scratch, 0, _scratch.Length, SocketFlags.None, ref remote);
                        }
                        else
                        {
                            length = socket.Receive(_scratch, 0, _scratch.Length, SocketFlags.None);
                        }
                    }
                    catch (SocketException ex) when (IsExpectedStop(ex))
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        if (Volatile.Read(ref _stopRequested) != 0) break;
                        throw;
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.MessageSize)
                    {
                        subscribers = Volatile.Read(ref _subscribers);
                        for (int i = 0; i < subscribers.Length; i++) subscribers[i].ReportOversizedFromSharedPort();
                        continue;
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        // 送った対応表要求の宛先が閉じていた（ICMP port unreachable）。受信は続ける。
                        continue;
                    }

                    if (Volatile.Read(ref _stopRequested) != 0) break;

                    // 受信待ちの間に加わった・外れた購読者を反映する。
                    subscribers = Volatile.Read(ref _subscribers);
                    for (int i = 0; i < subscribers.Length; i++)
                    {
                        OscUdpReceiveLoop subscriber = subscribers[i];
                        try
                        {
                            subscriber.DeliverFromSharedPort(_scratch, length, remote);
                        }
                        catch (Exception ex)
                        {
                            // 1 つの購読者の失敗で、同じポートの他の購読者を止めない。
                            subscriber.ReportFaultFromSharedPort(ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                fault = ex;
            }
            finally
            {
                OscUdpReceiveLoop[] orphaned;
                lock (_subscribersLock)
                {
                    Volatile.Write(ref _dead, 1);
                    orphaned = _subscribers;
                }
                CloseSocket();

                // 止められていないのに終わった（例外、または外からソケットを中断された）。残った購読者を止まった状態にして、
                // 次の StartReceiving で開き直せるようにする。
                if (Volatile.Read(ref _stopRequested) == 0)
                {
                    Exception reported = fault ?? new InvalidOperationException(
                        "OSC receive socket on port " + _port + " stopped unexpectedly.");
                    for (int i = 0; i < orphaned.Length; i++) orphaned[i].ReportFaultFromSharedPort(reported);
                }
            }
        }

        private static bool IsExpectedStop(SocketException ex)
        {
            return ex.SocketErrorCode == SocketError.Interrupted ||
                   ex.SocketErrorCode == SocketError.OperationAborted ||
                   ex.SocketErrorCode == SocketError.NotSocket;
        }

        private static void DisableConnectionResetReporting(Socket socket)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }

            try
            {
                socket.IOControl(SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (SocketException)
            {
            }
            catch (NotSupportedException)
            {
            }
        }

        private void CloseSocket()
        {
            Socket socket = Interlocked.Exchange(ref _socket, null);
            if (socket == null) return;
            try { socket.Close(); }
            catch (SocketException) { }
        }
    }
}
