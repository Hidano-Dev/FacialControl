using System;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 の録画（<see cref="RecFrameRecording"/>）を、再生の経過時間に合わせて 1 フレームずつ渡す（HID-582）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 時間軸の規則は <see cref="RecFrameTiming"/>（Timeline への書き出しと共通）。録画のフレーム k は
    /// <c>S_k = 開始オフセット + Σ_{j=1..k} dt_j</c> に始まる。再生の時刻 t は、再生を始めた位置に、2 回目以降の
    /// <see cref="AdvanceFrame"/> に渡した dt を足したもの（最初の呼び出しは開始位置そのもの。Timeline の再生と同じく
    /// 最初のフレームを時刻 0 から数える）。t に対して <c>S_k ≤ t</c> となる最大の k を表示する（既定は値をそのフレームの値で保つ）。
    /// 記録時と同じ dt の列で再生すれば、再生の各フレームが記録の同じフレームに当たる。dt が 0 のフレーム（同じ時刻に
    /// 始まるフレーム）は、再生の時刻がその時刻ちょうどの間は dt が 0 の呼び出し 1 回につき 1 つずつ進み、時刻を越えたら群の最後へ進む。
    /// </para>
    /// <para>
    /// <see cref="Interpolate"/> を true にすると、表示するフレーム k と次のフレーム k+1 の間を再生の時刻で線形補間する
    /// （連続の値だけ。離散の情報はフレーム k のもの）。
    /// </para>
    /// <para>
    /// 最後のフレームを表示すると <see cref="IsCompleted"/> が true になり、<see cref="Completed"/> を 1 回だけ呼ぶ。
    /// その後も最後のフレームを返し続ける（停止までライブの出力は止めたまま）。
    /// </para>
    /// <para>
    /// メインスレッド専用。<see cref="AdvanceFrame"/> は、記録のレイアウトの変わり目以外ではヒープ確保をしない。
    /// </para>
    /// </remarks>
    public sealed class RecFramePlayer : ISourceOutputFrameSource
    {
        private readonly RecFrameRecording _recording;
        private readonly RecFrameCursor _cursor;
        private readonly double _recordingOffsetSeconds;

        private double _playbackTime;
        // 表示しているフレームの始まりの時刻（RecFrameTiming の S_k）。
        private double _shownStartTime;
        private bool _started;
        // 補間のためにカーソルを表示しているフレームの 1 つ先へ進めているか（そのとき表示しているフレームは _shown に写してある）。
        private bool _cursorAhead;
        private SourceOutputFrame _shown;
        private SourceOutputFrame _interpolated;

        /// <summary>
        /// 再生を用意する。
        /// </summary>
        /// <param name="recording">再生する録画。</param>
        /// <param name="startOffsetSeconds">再生を始める位置（録画の先頭からの秒。0 以上の有限値）。</param>
        /// <param name="interpolate">フレームの間を補間するか（既定は false = 記録のフレームの値で保つ）。</param>
        public RecFramePlayer(RecFrameRecording recording, double startOffsetSeconds = 0d, bool interpolate = false)
        {
            _recording = recording ?? throw new ArgumentNullException(nameof(recording));
            if (double.IsNaN(startOffsetSeconds) || double.IsInfinity(startOffsetSeconds) || startOffsetSeconds < 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(startOffsetSeconds), "startOffsetSeconds must be a finite, non-negative number.");
            }

            _cursor = recording.CreateCursor();
            _recordingOffsetSeconds = RecFrameTiming.ResolveStartOffset(recording);
            _playbackTime = startOffsetSeconds;
            Interpolate = interpolate;
        }

        /// <summary>再生している録画。</summary>
        public RecFrameRecording Recording => _recording;

        /// <summary>フレームの間を補間するか。</summary>
        public bool Interpolate { get; set; }

        /// <summary>再生の経過時間（秒。開始位置を含む）。</summary>
        public double ElapsedSeconds => _playbackTime;

        /// <summary>録画の長さ（秒。録画の開始オフセットを含む）。</summary>
        public double LengthSeconds => _recordingOffsetSeconds + _recording.DurationSeconds;

        /// <summary>表示しているフレームの番号（まだ表示していなければ -1）。</summary>
        public long CurrentFrameIndex => _cursorAhead ? _cursor.FrameIndex - 1 : _cursor.FrameIndex;

        /// <summary>最後のフレームの時刻を過ぎたか。</summary>
        public bool IsCompleted { get; private set; }

        /// <summary>停止の通知を受けたか。</summary>
        public bool IsStopped { get; private set; }

        /// <summary>最後のフレームの時刻を過ぎたときに 1 回だけ呼ぶ。</summary>
        public event Action Completed;

        /// <summary>停止の通知（<see cref="ISourceOutputFrameSource.OnReplayStopped"/>）を受けたときに 1 回だけ呼ぶ。</summary>
        public event Action Stopped;

        /// <inheritdoc />
        public SourceOutputFrame AdvanceFrame(float deltaTime)
        {
            if (IsStopped)
            {
                return ShownFrame;
            }

            // dt が 0 の呼び出し（記録の dt が 0 のフレームに当たる）で、同じ時刻に始まるフレームへ 1 つだけ進めるか。
            bool zeroDeltaStep = false;
            if (!_started)
            {
                // 最初の呼び出しは再生を始めた位置そのもの（dt を足さない）。
                _started = true;
                if (!_cursor.MoveNext())
                {
                    Complete();
                    return null;
                }

                _shownStartTime = _recordingOffsetSeconds;
            }
            else if (deltaTime > 0f)
            {
                _playbackTime += deltaTime;
            }
            else
            {
                zeroDeltaStep = true;
            }

            // 次のフレームの始まり S_{k+1} が再生の時刻以下なら進む。
            // dt が 0 のフレーム（timeScale = 0 の区間など。始まりが表示しているフレームと同じ）は、再生の時刻がその時刻を
            // 越えていれば群の最後まで進む（Timeline と同じ S_k ≤ t の最大の k）。越えていなければ dt が 0 の呼び出し 1 回に
            // つき 1 つだけ進む。記録時と同じ dt の列で再生すれば、dt が 0 のフレームも記録の同じフレームに当たる（HID-586）。
            while (TryGetNextFrameStart(out double nextStart, out float nextDeltaTime) && nextStart <= _playbackTime)
            {
                if (nextDeltaTime <= 0f && nextStart >= _playbackTime)
                {
                    if (!zeroDeltaStep)
                    {
                        break;
                    }

                    zeroDeltaStep = false;
                }

                if (_cursorAhead)
                {
                    _cursorAhead = false;
                }
                else
                {
                    _cursor.MoveNext();
                }

                _shownStartTime = nextStart;
            }

            bool showingLast = !_cursorAhead && _cursor.FrameIndex >= _recording.FrameCount - 1;
            if (showingLast)
            {
                Complete();
            }

            if (!Interpolate || showingLast || _playbackTime <= _shownStartTime)
            {
                return ShownFrame;
            }

            // フレーム k と k+1 の間を補間する。カーソルを k+1 へ進め、k は _shown に写しておく。
            if (!_cursorAhead)
            {
                _shown ??= new SourceOutputFrame(0, 0, 0, null);
                _shown.CopyFrom(_cursor.Frame);
                _cursor.MoveNext();
                _cursorAhead = true;
            }

            SourceOutputFrame next = _cursor.Frame;
            float span = next.DeltaTime;
            float u = span > 0f ? (float)((_playbackTime - _shownStartTime) / span) : 1f;

            // 離散の情報はフレーム k のもの: k+1 から k へ (1 − u) で戻す形で補間する（連続の値は k + (k+1 − k)·u）。
            _interpolated ??= new SourceOutputFrame(0, 0, 0, null);
            _interpolated.LerpFrom(next, _shown, 1f - u);
            return _interpolated;
        }

        private SourceOutputFrame ShownFrame => _cursorAhead ? _shown : _cursor.Frame;

        private bool TryGetNextFrameStart(out double nextStart, out float nextDeltaTime)
        {
            if (_cursorAhead)
            {
                nextDeltaTime = _cursor.Frame.DeltaTime;
                nextStart = RecFrameTiming.NextFrameStart(_shownStartTime, nextDeltaTime);
                return true;
            }

            if (_cursor.TryPeekNextDeltaTime(out nextDeltaTime))
            {
                nextStart = RecFrameTiming.NextFrameStart(_shownStartTime, nextDeltaTime);
                return true;
            }

            nextStart = 0d;
            return false;
        }

        /// <inheritdoc />
        public void OnReplayStopped()
        {
            if (IsStopped)
            {
                return;
            }

            IsStopped = true;
            Stopped?.Invoke();
        }

        private void Complete()
        {
            if (IsCompleted)
            {
                return;
            }

            IsCompleted = true;
            Completed?.Invoke();
        }
    }
}
