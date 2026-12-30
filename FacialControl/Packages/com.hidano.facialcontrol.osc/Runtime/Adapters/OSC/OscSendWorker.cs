using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using Debug = UnityEngine.Debug;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// OSC の送信をメインスレッドから外す送信スレッド（HID-421）。
    /// メインスレッドは <see cref="BeginFrame"/> → <see cref="AddPacket"/> → <see cref="CommitFrame"/> で
    /// そのフレームのパケットを手元の置き場へ写して渡すだけで、OS の送信（<c>sendto</c>）を待たない。
    /// 送信スレッドは渡された最新のフレームを <see cref="IDatagramSender"/> で送り、続けて
    /// 送信のあいま（フレームを送った後、または一定時間フレームが来ないとき）の仕事（対応表要求への返信）をする。
    /// 送信が追いつかないうちに次のフレームが渡されたら、古いほうは送らずに捨てる（表情は最新値だけに意味がある）。
    /// 置き場は 3 つを参照の入れ替えで回すので、フレームの受け渡しでヒープを確保しない。
    /// 1 回の受け渡しが「そのフレームに送るものすべて」になる。同じワーカーへ 1 フレームに 2 回渡すと、
    /// 送信が追いつかない間は後のほうだけが送られる（呼び出し側は 1 フレームの送信内容を 1 回にまとめて渡す）。
    /// </summary>
    internal sealed class OscSendWorker : IDisposable
    {
        /// <summary>フレームが来ないときに、あいまの仕事をする間隔 [ms]。</summary>
        public const int DefaultIdleIntervalMilliseconds = 50;

        private const int StopJoinTimeoutMilliseconds = 1000;

        private readonly object _gate = new object();
        private readonly IDatagramSender _sender;
        private readonly Action _idleWork;
        private readonly OscSendDiagnostics _diagnostics;
        private readonly int _idleIntervalMilliseconds;
        private readonly string _name;
        private readonly Thread _thread;

        // _staging はメインスレッドだけが触る。_pending と _inFlight の入れ替えは _gate の中で行う。
        private OscSendBatch _staging = new OscSendBatch();
        private OscSendBatch _pending = new OscSendBatch();
        private OscSendBatch _inFlight = new OscSendBatch();
        private bool _hasPending;
        private bool _busy;
        private bool _stopping;
        private int _errorLogged;

        public OscSendWorker(
            IDatagramSender sender,
            Action idleWork,
            OscSendDiagnostics diagnostics,
            string name,
            int idleIntervalMilliseconds = DefaultIdleIntervalMilliseconds)
        {
            _sender = sender ?? throw new ArgumentNullException(nameof(sender));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _idleWork = idleWork;
            _name = string.IsNullOrEmpty(name) ? "OscSendWorker" : name;
            _idleIntervalMilliseconds = Math.Max(1, idleIntervalMilliseconds);
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = _name,
            };
            _thread.Start();
        }

        /// <summary>このワーカーが送信に使う <see cref="IDatagramSender"/>。</summary>
        public IDatagramSender Sender => _sender;

        /// <summary>メインスレッド: 1 フレーム分のパケットを書き始める。</summary>
        public void BeginFrame(IPEndPoint endpoint)
        {
            _staging.Reset(endpoint);
        }

        /// <summary>メインスレッド: パケット 1 つを置き場へ写す（呼び出し後は <paramref name="buffer"/> を書き換えてよい）。</summary>
        public void AddPacket(byte[] buffer, int length)
        {
            _staging.Add(buffer, length);
        }

        /// <summary>
        /// メインスレッド: 書いたフレームを送信スレッドへ渡す。送信を待たずに戻る。
        /// まだ送っていない前のフレームがあれば、それを捨てて置き換える。
        /// </summary>
        public void CommitFrame()
        {
            if (_staging.Count == 0)
            {
                return;
            }

            lock (_gate)
            {
                if (_stopping)
                {
                    return;
                }

                if (_hasPending)
                {
                    _diagnostics.IncrementDroppedFrames();
                }

                OscSendBatch committed = _staging;
                _staging = _pending;
                _pending = committed;
                _hasPending = true;
                _diagnostics.IncrementSubmittedFrames();
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>
        /// 渡したフレームを送り終え、送信スレッドが手すきになるまで待つ（テスト・終了処理用）。
        /// 時間内に手すきになれば true。
        /// </summary>
        public bool WaitForIdle(int timeoutMilliseconds)
        {
            long deadline = Stopwatch.GetTimestamp() + timeoutMilliseconds * Stopwatch.Frequency / 1000;
            lock (_gate)
            {
                while (_hasPending || _busy)
                {
                    if (_stopping)
                    {
                        return false;
                    }

                    long remainingTicks = deadline - Stopwatch.GetTimestamp();
                    if (remainingTicks <= 0)
                    {
                        return false;
                    }

                    int remainingMilliseconds = (int)Math.Max(1, remainingTicks * 1000 / Stopwatch.Frequency);
                    Monitor.Wait(_gate, remainingMilliseconds);
                }

                return true;
            }
        }

        /// <summary>
        /// 送信スレッドを止める。送信中のフレームは送り終えるのを待つ（長く詰まっていれば待つのをやめる）。
        /// 送信待ちのフレームは送らない。
        /// </summary>
        public void Stop()
        {
            lock (_gate)
            {
                if (_stopping)
                {
                    return;
                }

                _stopping = true;
                _hasPending = false;
                Monitor.PulseAll(_gate);
            }

            if (_thread != Thread.CurrentThread && !_thread.Join(StopJoinTimeoutMilliseconds))
            {
                Debug.LogWarning($"[{_name}] 送信スレッドが {StopJoinTimeoutMilliseconds}ms 以内に止まりませんでした。");
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private void Run()
        {
            while (true)
            {
                bool hasFrame;
                lock (_gate)
                {
                    if (!_hasPending && !_stopping)
                    {
                        Monitor.Wait(_gate, _idleIntervalMilliseconds);
                    }

                    if (_stopping)
                    {
                        _busy = false;
                        Monitor.PulseAll(_gate);
                        return;
                    }

                    hasFrame = _hasPending;
                    if (hasFrame)
                    {
                        // 返す置き場は、次にメインスレッドが書く置き場になる。今のフレームが収まる大きさに
                        // ここで広げておき、メインスレッドでは確保しない（大きさが変わったときだけ確保する）。
                        _inFlight.EnsureCapacityFor(_pending);
                        OscSendBatch taken = _pending;
                        _pending = _inFlight;
                        _inFlight = taken;
                        _hasPending = false;
                    }

                    _busy = true;
                }

                if (hasFrame)
                {
                    SendFrame(_inFlight);
                }

                RunIdleWork();

                lock (_gate)
                {
                    _busy = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        private void SendFrame(OscSendBatch batch)
        {
            long started = Stopwatch.GetTimestamp();
            IPEndPoint endpoint = batch.Endpoint;
            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    _sender.Send(batch.GetBuffer(i), batch.GetLength(i), endpoint);
                    _diagnostics.IncrementSentDatagrams();
                }
                catch (Exception ex)
                {
                    ReportError(ex);
                }
            }

            _diagnostics.RecordFrameSent(Stopwatch.GetTimestamp() - started);
        }

        private void RunIdleWork()
        {
            if (_idleWork == null)
            {
                return;
            }

            try
            {
                _idleWork();
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        }

        private void ReportError(Exception ex)
        {
            _diagnostics.IncrementSendErrors();

            // 送信先が止まっている間は毎フレーム失敗し得るので、ログは最初の 1 回だけにする（件数は診断値で見る）。
            if (Interlocked.Exchange(ref _errorLogged, 1) == 0)
            {
                Debug.LogWarning($"[{_name}] OSC の送信に失敗しました（以後の失敗は SendErrorCount に数えます）: {ex.Message}");
            }
        }
    }
}
