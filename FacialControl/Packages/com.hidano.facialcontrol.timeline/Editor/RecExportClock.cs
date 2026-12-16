using Hidano.FacialControl.Rec.Domain.Services;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// REC の Export で、カーブを貯める入れ物（<see cref="RecCurveAccumulator"/>）が共有する時計と確保の予算（HID-583）。
    /// </summary>
    /// <remarks>
    /// Export は変化の無いフレーム（<see cref="RecFrameCursor.FrameChanged"/> が false）の処理を飛ばし、値を足さない。
    /// 補間のカーブは「値が変わる直前のフレーム」にもキーが要るので、入れ物は値を足すときにこの時計から直前のフレームの時刻を読み、
    /// 飛ばしたフレームの間も直前の値が続いていたものとしてキーを置く（全フレームに値を足したときと同じカーブになる）。
    /// </remarks>
    internal sealed class RecExportClock
    {
        public RecExportClock(RecExportBudget budget)
        {
            Budget = budget ?? new RecExportBudget();
        }

        /// <summary>確保の予算（カーブのキーを置くたびに数える）。</summary>
        public RecExportBudget Budget { get; }

        /// <summary>今のフレームの時刻（秒）。</summary>
        public float FrameTime { get; private set; }

        /// <summary>直前のフレームの時刻（秒）。最初のフレームでは <see cref="FrameTime"/> と同じ。</summary>
        public float PreviousFrameTime { get; private set; }

        private bool _started;

        /// <summary>次のフレームへ進める（変化の無いフレームも、全フレームで呼ぶ）。</summary>
        public void Advance(float frameTime)
        {
            PreviousFrameTime = _started ? FrameTime : frameTime;
            FrameTime = frameTime;
            _started = true;
        }
    }
}
