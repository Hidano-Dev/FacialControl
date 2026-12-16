using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 録画のフレームを時間軸に置く規則（REC 再生の <see cref="RecFramePlayer"/> と、Timeline への書き出しが共通に使う）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// フレーム k の始まりの時刻は <c>S_k = 開始オフセット + Σ_{j=1..k} dt_j</c>（フレーム 0 は開始オフセット）。dt はそのフレームが
    /// 直前のフレームから進んだ時間なので、録画中のライブ出力のフレーム k は、録画を始めたフレームから S_k − オフセット 秒後に出ている。
    /// </para>
    /// <para>
    /// 時刻 t に出すのは <c>S_k ≤ t</c> となる最大の k（値の保持）。補間するときは、フレーム k と k+1 の間を
    /// <c>(t − S_k) / (S_{k+1} − S_k)</c> で線形補間する（離散の情報はフレーム k のもの）。最初のフレームの始まりより前は
    /// フレーム 0、最後のフレームの始まりより後は最後のフレームを出す。
    /// </para>
    /// <para>
    /// 時刻は double で、dt（float）を同じ順に足して求める（<see cref="Advance"/>）。同じ録画から計算した時刻は、どちらの経路でも一致する。
    /// </para>
    /// </remarks>
    public struct RecFrameTiming
    {
        private bool _started;

        /// <summary>フレーム 0 の始まりを <paramref name="startOffsetSeconds"/>（<see cref="ResolveStartOffset"/> 済み）にする。</summary>
        public RecFrameTiming(double startOffsetSeconds)
        {
            CurrentStartSeconds = startOffsetSeconds;
            _started = false;
        }

        /// <summary>最後に <see cref="Advance"/> へ渡したフレームの始まりの時刻（まだなら開始オフセット）。</summary>
        public double CurrentStartSeconds { get; private set; }

        /// <summary>
        /// 次のフレーム（dt が <paramref name="frameDeltaTime"/>）の始まりの時刻を返す。最初の呼び出しはフレーム 0 で、dt を足さない。
        /// </summary>
        public double Advance(float frameDeltaTime)
        {
            if (_started)
            {
                CurrentStartSeconds = NextFrameStart(CurrentStartSeconds, frameDeltaTime);
            }

            _started = true;
            return CurrentStartSeconds;
        }

        /// <summary>始まりが <paramref name="frameStartSeconds"/> のフレームの次のフレーム（dt が <paramref name="nextDeltaTime"/>）の始まり。</summary>
        public static double NextFrameStart(double frameStartSeconds, float nextDeltaTime)
        {
            return frameStartSeconds + nextDeltaTime;
        }

        /// <summary>録画の開始オフセット秒（NaN・無限・負は 0）。</summary>
        public static double ResolveStartOffset(RecFrameRecording recording)
        {
            double offset = recording.StartOffsetSeconds;
            return double.IsNaN(offset) || double.IsInfinity(offset) || offset < 0d ? 0d : offset;
        }
    }
}
