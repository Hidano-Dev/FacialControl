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
    /// 録画のフレーム i は、記録の時刻 <c>T_i = 開始オフセット + Σ_{j≤i} dt_j</c>（dt は記録したフレームの dt）で終わる。
    /// 再生の時刻 t（<see cref="AdvanceFrame"/> に渡した dt の合計）に対して、<c>T_i ≥ t</c> となる最小の i を表示する
    /// （既定は値をそのフレームの値で保つ）。記録時と同じ dt の列で再生すれば、再生の各フレームが記録の同じフレームに
    /// 当たる（時刻は double で同じ順に足すので、ずれない）。最初の呼び出しでは必ずフレーム 0 以降を表示する。
    /// </para>
    /// <para>
    /// <see cref="Interpolate"/> を true にすると、表示するフレームと 1 つ前のフレームの間を再生の時刻で線形補間する
    /// （連続の値だけ。<see cref="SourceOutputFrame.LerpFrom"/>）。
    /// </para>
    /// <para>
    /// 最後のフレームの時刻を過ぎると <see cref="IsCompleted"/> が true になり、<see cref="Completed"/> を 1 回だけ呼ぶ。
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
        // 表示しているフレームの終わりの記録の時刻と、その 1 つ前のフレームの終わりの時刻（補間用）。
        private double _frameEndTime;
        private double _previousFrameEndTime;
        private bool _started;
        private bool _hasPrevious;
        private SourceOutputFrame _previous;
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
            double recordingOffset = recording.StartOffsetSeconds;
            _recordingOffsetSeconds = double.IsNaN(recordingOffset) || double.IsInfinity(recordingOffset) || recordingOffset < 0d
                ? 0d
                : recordingOffset;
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
        public long CurrentFrameIndex => _cursor.FrameIndex;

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
                return _cursor.Frame;
            }

            if (deltaTime > 0f)
            {
                _playbackTime += deltaTime;
            }

            if (!_started)
            {
                _started = true;
                _frameEndTime = _recordingOffsetSeconds;
                if (!MoveNextFrame())
                {
                    Complete();
                    return null;
                }
            }

            while (_frameEndTime < _playbackTime && MoveNextFrame())
            {
            }

            if (!IsCompleted && _cursor.FrameIndex >= _recording.FrameCount - 1 && _playbackTime >= _frameEndTime)
            {
                Complete();
            }

            SourceOutputFrame frame = _cursor.Frame;
            if (!Interpolate || !_hasPrevious || IsCompleted)
            {
                return frame;
            }

            double span = _frameEndTime - _previousFrameEndTime;
            float t = span > 0d ? (float)((_playbackTime - _previousFrameEndTime) / span) : 1f;
            if (!(t < 1f))
            {
                return frame;
            }

            _interpolated ??= new SourceOutputFrame(0, 0, 0, null);
            _interpolated.LerpFrom(_previous, frame, t);
            return _interpolated;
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

        private bool MoveNextFrame()
        {
            SourceOutputFrame current = _cursor.Frame;
            bool hadFrame = _cursor.FrameIndex >= 0 && current != null;
            if (Interpolate && hadFrame)
            {
                _previous ??= new SourceOutputFrame(0, 0, 0, null);
                _previous.CopyFrom(current);
            }

            double previousEnd = _frameEndTime;
            if (!_cursor.MoveNext())
            {
                return false;
            }

            _previousFrameEndTime = previousEnd;
            _hasPrevious = Interpolate && hadFrame;
            _frameEndTime += _cursor.Frame.DeltaTime;
            return true;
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
