using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.OSC
{
    public enum OscReceiveState : byte
    {
        Stopped,
        Running,
        Stopping,
        Faulted
    }

    public struct OscReceiveThreadHooks
    {
        public Action OnThreadStarted;
        public Action OnThreadStopping;
        public Action OnDatagramCommitted;
    }

    /// <summary>
    /// UDP データグラムを固定長リングのスロットへ受け取るループ。
    /// </summary>
    /// <remarks>
    /// ソケットと受信スレッドは <see cref="OscUdpPortHub"/> がポートごとに 1 つだけ持つ（HID-420）。同じポートを受ける
    /// ループが複数あれば、受けたデータグラムを全員のリングへ写し、各ループの対応表（<see cref="TableProvider"/>）で解決する。
    /// <see cref="ThreadHooks"/> は共有の受信スレッドから呼ばれる（<c>OnThreadStopping</c> だけは <see cref="Stop"/> を呼んだスレッドから）。
    /// </remarks>
    public sealed class OscUdpReceiveLoop : IDisposable
    {
        private readonly OscDatagramRing _ring;
        private readonly OscReceiveDiagnostics _diagnostics;
        private readonly object _stateLock = new object();
        // 共有の受信スレッドからの書き込みと Stop を排他する。Stop が抜けた後は、このループのリングにもフックにも触れない。
        private readonly object _deliverLock = new object();
        private OscUdpSharedPort _sharedPort;
        private OscReceiveThreadHooks _threadHooks;
        private int _stopRequested;
        private int _isRunning;
        private int _faulted;
        private int _state;
        private int _boundPort = -1;
        private int _captureRemoteEndPoints;
        private int _threadStartedNotified;
        private Exception _pendingFault;

        public OscUdpReceiveLoop(OscDatagramRing ring, OscReceiveDiagnostics diagnostics)
        {
            _ring = ring ?? throw new ArgumentNullException(nameof(ring));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public OscReceiveThreadHooks ThreadHooks
        {
            get { return _threadHooks; }
            set
            {
                lock (_stateLock)
                {
                    if (_sharedPort != null) throw new InvalidOperationException("ThreadHooks must be set before Start.");
                    _threadHooks = value;
                }
            }
        }

        /// <summary>受信スレッドが使用する不変テーブルのスナップショット取得。</summary>
        public Func<OscAddressKeyTable> TableProvider { get; set; }

        public bool IsRunning => Volatile.Read(ref _isRunning) != 0;
        public bool Faulted => Volatile.Read(ref _faulted) != 0;
        public OscReceiveState State => (OscReceiveState)Volatile.Read(ref _state);
        public int BoundPort => Volatile.Read(ref _boundPort);

        /// <summary>
        /// true の間、受信したデータグラムの送信元をリングに記録する（<see cref="Socket.ReceiveFrom(byte[], int, int, SocketFlags, ref EndPoint)"/>
        /// は送信元ごとに確保するので、必要な間だけ有効にする）。同じポートの購読者の誰かが true なら、共有ソケットは送信元を取る。
        /// </summary>
        public bool CaptureRemoteEndPoints
        {
            get => Volatile.Read(ref _captureRemoteEndPoints) != 0;
            set => Volatile.Write(ref _captureRemoteEndPoints, value ? 1 : 0);
        }

        /// <summary>
        /// 受信ソケットから <paramref name="remote"/> へデータグラムを送る（送り返した相手の返信がこのポートに届く）。
        /// 受信中でない、または送れなかったら false。
        /// </summary>
        public bool TrySendTo(byte[] buffer, int length, EndPoint remote)
        {
            OscUdpSharedPort shared = Volatile.Read(ref _sharedPort);
            return shared != null && IsRunning && shared.TrySendTo(buffer, length, remote);
        }

        /// <summary>
        /// 受信スレッドで発生した例外をメインスレッドへ引き渡す（一度取り出すと消える）。
        /// 受信スレッドは Unity API（<c>Debug.Log*</c>）を呼ばず、ここに記録するだけにとどめる（Req 10.7）。
        /// </summary>
        public bool TryTakeFault(out Exception fault)
        {
            fault = Interlocked.Exchange(ref _pendingFault, null);
            return fault != null;
        }

        private void RecordFault(Exception fault)
        {
            // 最初の例外を優先して保持する。
            Interlocked.CompareExchange(ref _pendingFault, fault, null);
        }

        public void Start(int port, in OscReceiveOptions options)
        {
            lock (_stateLock)
            {
                if (IsRunning) return;
                if (_sharedPort != null)
                {
                    // 受信スレッドの例外で止まったまま Stop されていない。購読を外してから開き直す。
                    OscUdpPortHub.Release(_sharedPort, this);
                    _sharedPort = null;
                }

                Volatile.Write(ref _stopRequested, 0);
                Volatile.Write(ref _faulted, 0);
                Volatile.Write(ref _threadStartedNotified, 0);
                Volatile.Write(ref _state, (int)OscReceiveState.Stopped);
                Volatile.Write(ref _boundPort, port);

                // 購読した瞬間から共有スレッドが配り始めるので、Running にしてから加える。
                Volatile.Write(ref _isRunning, 1);
                Volatile.Write(ref _state, (int)OscReceiveState.Running);
                OscUdpSharedPort shared = OscUdpPortHub.Acquire(port, options, this, out Exception error);
                if (shared == null)
                {
                    Volatile.Write(ref _faulted, 1);
                    Volatile.Write(ref _isRunning, 0);
                    Volatile.Write(ref _state, (int)OscReceiveState.Faulted);
                    Debug.LogError("[OscReceiver] UDP bind failed on port " + port + ": " + error?.Message);
                    return;
                }

                Volatile.Write(ref _sharedPort, shared);
            }
        }

        public void Stop()
        {
            OscUdpSharedPort shared;
            lock (_stateLock)
            {
                shared = _sharedPort;
                if (shared == null) return;
                lock (_deliverLock)
                {
                    Volatile.Write(ref _stopRequested, 1);
                }
                Volatile.Write(ref _sharedPort, null);
            }

            OscUdpPortHub.Release(shared, this);

            if (Volatile.Read(ref _threadStartedNotified) != 0)
            {
                try { _threadHooks.OnThreadStopping?.Invoke(); }
                catch (Exception ex) { RecordFault(ex); }
            }

            Volatile.Write(ref _isRunning, 0);
            try { _ring.Clear(); }
            catch (Exception ex) { RecordFault(ex); }
            lock (_stateLock)
            {
                if (State != OscReceiveState.Faulted)
                    Volatile.Write(ref _state, (int)OscReceiveState.Stopped);
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>共有の受信スレッドが、受信を待つ前に呼ぶ。最初の 1 回だけ <c>OnThreadStarted</c> を呼ぶ。</summary>
        internal void NotifyThreadStarted()
        {
            if (Volatile.Read(ref _threadStartedNotified) != 0) return;
            lock (_deliverLock)
            {
                if (Volatile.Read(ref _stopRequested) != 0 || Volatile.Read(ref _threadStartedNotified) != 0) return;
                Volatile.Write(ref _threadStartedNotified, 1);
                _threadHooks.OnThreadStarted?.Invoke();
            }
        }

        /// <summary>共有の受信スレッドが、受けたデータグラムをこのループのリングへ写す。</summary>
        internal void DeliverFromSharedPort(byte[] datagram, int length, EndPoint remote)
        {
            lock (_deliverLock)
            {
                if (Volatile.Read(ref _stopRequested) != 0 || Volatile.Read(ref _faulted) != 0) return;
                if (Volatile.Read(ref _threadStartedNotified) == 0)
                {
                    Volatile.Write(ref _threadStartedNotified, 1);
                    _threadHooks.OnThreadStarted?.Invoke();
                }

                if (length > _ring.SlotBytes)
                {
                    _diagnostics.IncrementOversizedDatagrams();
                    return;
                }

                int slot;
                // 予約が埋まっているのはメインスレッドの CommitExternal の最中だけ。すぐ空くので待つ。
                while (!_ring.TryReserveSlot(out slot))
                {
                    Thread.Yield();
                }

                bool committed = false;
                try
                {
                    ArraySegment<byte> segment = _ring.GetSlotSegment(slot);
                    System.Buffer.BlockCopy(datagram, 0, segment.Array, segment.Offset, length);
                    if (remote != null && Volatile.Read(ref _captureRemoteEndPoints) != 0)
                    {
                        _ring.SetRemoteEndPoint(slot, remote);
                    }

                    OscAddressKeyTable table = TableProvider != null ? TableProvider() : null;
                    if (table == null)
                    {
                        _ring.Commit(slot, length, 0, 0);
                    }
                    else
                    {
                        // 失敗したら ParseAndCommit 自身がスロットを戻す。
                        committed = true;
                        _ring.ParseAndCommit(slot, length, table);
                    }
                    committed = true;
                }
                catch
                {
                    if (!committed) _ring.Abort(slot);
                    throw;
                }

                _diagnostics.IncrementReceivedDatagrams();
                _threadHooks.OnDatagramCommitted?.Invoke();
            }
        }

        internal void ReportOversizedFromSharedPort()
        {
            if (Volatile.Read(ref _stopRequested) != 0) return;
            _diagnostics.IncrementOversizedDatagrams();
        }

        /// <summary>共有の受信スレッドで起きた例外を記録し、このループを止まった状態にする（Stop で後始末する）。</summary>
        internal void ReportFaultFromSharedPort(Exception fault)
        {
            lock (_deliverLock)
            {
                if (Volatile.Read(ref _stopRequested) != 0) return;
                Volatile.Write(ref _faulted, 1);
                Volatile.Write(ref _isRunning, 0);
                Volatile.Write(ref _state, (int)OscReceiveState.Faulted);
                RecordFault(fault);
            }
        }
    }
}
