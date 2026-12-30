using System.Diagnostics;
using System.Threading;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// 送信スレッド（<see cref="OscSendWorker"/>）の診断値。送信スレッドが書き、メインスレッドや Inspector が読む。
    /// OS の送信が詰まっていること（捨てたフレームが増える・送信 1 回の時間が長い）を Profiler なしで気づけるようにする（HID-421）。
    /// </summary>
    public sealed class OscSendDiagnostics
    {
        private long _submittedFrames;
        private long _sentFrames;
        private long _droppedFrames;
        private long _sentDatagrams;
        private long _sendErrors;
        private long _lastFrameSendTicks;
        private long _maxFrameSendTicks;

        /// <summary>メインスレッドが送信スレッドへ渡したフレームの数。</summary>
        public long SubmittedFrameCount => Interlocked.Read(ref _submittedFrames);

        /// <summary>送信スレッドが送り終えたフレームの数。</summary>
        public long SentFrameCount => Interlocked.Read(ref _sentFrames);

        /// <summary>
        /// 送信が追いつかず、送る前に新しいフレームで置き換えたフレームの数。
        /// 表情は最新値だけに意味があるので、古いフレームは送らずに捨てる。
        /// </summary>
        public long DroppedFrameCount => Interlocked.Read(ref _droppedFrames);

        /// <summary>送信したデータグラムの数（対応表要求への返信を含む）。</summary>
        public long SentDatagramCount => Interlocked.Read(ref _sentDatagrams);

        /// <summary>送信で例外が出た回数。</summary>
        public long SendErrorCount => Interlocked.Read(ref _sendErrors);

        /// <summary>直近のフレーム 1 つ（全パケット）を送るのにかかった時間 [ms]。</summary>
        public double LastFrameSendMilliseconds => TicksToMilliseconds(Interlocked.Read(ref _lastFrameSendTicks));

        /// <summary>これまでで最も長かったフレーム 1 つの送信時間 [ms]。</summary>
        public double MaxFrameSendMilliseconds => TicksToMilliseconds(Interlocked.Read(ref _maxFrameSendTicks));

        internal void IncrementSubmittedFrames() => Interlocked.Increment(ref _submittedFrames);

        internal void IncrementDroppedFrames() => Interlocked.Increment(ref _droppedFrames);

        internal void IncrementSentDatagrams() => Interlocked.Increment(ref _sentDatagrams);

        internal void IncrementSendErrors() => Interlocked.Increment(ref _sendErrors);

        internal void RecordFrameSent(long elapsedTicks)
        {
            Interlocked.Increment(ref _sentFrames);
            Interlocked.Exchange(ref _lastFrameSendTicks, elapsedTicks);

            long max;
            do
            {
                max = Interlocked.Read(ref _maxFrameSendTicks);
                if (elapsedTicks <= max)
                {
                    return;
                }
            } while (Interlocked.CompareExchange(ref _maxFrameSendTicks, elapsedTicks, max) != max);
        }

        private static double TicksToMilliseconds(long ticks)
        {
            return ticks * 1000.0 / Stopwatch.Frequency;
        }
    }
}
