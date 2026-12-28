using System;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Rec.Application.UseCases
{
    /// <summary>
    /// 1 回の録画を、入力源ごとの出力の記録点（HID-580）から <c>.fcrec</c> v2 のレコードにして書き出す（HID-581）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ISourceOutputFrameSink"/> として <c>FacialController.TryStartSourceOutputCapture</c> に渡す。
    /// 記録はフレーム境界で始まり（<see cref="OnCaptureStarted"/> の次の LateUpdate から）、フレーム境界で止まる
    /// （<see cref="OnCaptureStopped"/> / <see cref="StopRecording"/>）。
    /// </para>
    /// <para>
    /// 時刻はフレーム番号とそのフレームの dt で持つ。実時刻（<see cref="IRecClock"/>）は録画の長さのメタデータにだけ使う。
    /// </para>
    /// <para>
    /// <see cref="OnFrameCaptured"/> はヒープ確保をしない（レイアウトが変わったフレームを除く）。組み立てたレコードは
    /// <see cref="IRecRecordSink.AppendRecords"/> で書き出し側のキューへ複製される。
    /// </para>
    /// </remarks>
    public sealed class RecordingUseCase : ISourceOutputFrameSink, IDisposable
    {
        private readonly IRecRecordSink _sink;
        private readonly IRecClock _wallClock;
        private readonly double _startOffsetSeconds;
        private readonly string _leftEyeBonePath;
        private readonly string _rightEyeBonePath;
        private readonly double _takeRolloverSeconds;
        private readonly RecFrameEncoder _encoder = new RecFrameEncoder();

        private RecordingState _state = RecordingState.Idle;
        private long _frameCount;
        private double _durationSeconds;
        private bool _invalidClockWarned;
        private bool _disposed;

        /// <param name="sink">レコードの書き出し先。</param>
        /// <param name="wallClock">実時刻の時計（録画の長さのメタデータ用）。null なら記録しない（0）。</param>
        /// <param name="startOffsetSeconds">開始オフセット（秒、有限かつ 0 以上）。<see cref="ElapsedSeconds"/> に足し、ファイルにも残す。</param>
        /// <param name="leftEyeBonePath">左目のボーンのパス（メタデータ）。</param>
        /// <param name="rightEyeBonePath">右目のボーンのパス（メタデータ）。</param>
        /// <param name="takeRolloverSeconds">
        /// テイクを閉じる長さ（秒。開始オフセットを含む。<see cref="RecFrameLimits.MaxTakeRolloverSeconds"/> 以下）。<see cref="HasReachedTakeLimit"/> の閾値。
        /// 0 以下なら既定値（<see cref="DefaultTakeRolloverSeconds"/>）。
        /// </param>
        public RecordingUseCase(
            IRecRecordSink sink,
            IRecClock wallClock = null,
            double startOffsetSeconds = 0d,
            string leftEyeBonePath = null,
            string rightEyeBonePath = null,
            double takeRolloverSeconds = 0d)
        {
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            if (!IsValidStartOffset(startOffsetSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(startOffsetSeconds), "Start offset must be a finite, non-negative number of seconds.");
            }

            if (double.IsNaN(takeRolloverSeconds) || takeRolloverSeconds > RecFrameLimits.MaxTakeRolloverSeconds)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(takeRolloverSeconds),
                    $"Take rollover must not exceed {RecFrameLimits.MaxTakeRolloverSeconds} seconds.");
            }

            _wallClock = wallClock;
            _startOffsetSeconds = startOffsetSeconds;
            _takeRolloverSeconds = takeRolloverSeconds > 0d ? takeRolloverSeconds : DefaultTakeRolloverSeconds;
            _leftEyeBonePath = leftEyeBonePath;
            _rightEyeBonePath = rightEyeBonePath;
        }

        /// <summary>
        /// テイクを閉じる長さの既定値（<see cref="RecFrameLimits.MaxTakeRolloverSeconds"/> = 6 時間 − 1 秒。HID-414）。
        /// </summary>
        public const double DefaultTakeRolloverSeconds = RecFrameLimits.MaxTakeRolloverSeconds;

        /// <summary>開始オフセットは有限かつ 0 以上だけを許す。</summary>
        public static bool IsValidStartOffset(double offsetSeconds)
        {
            return !double.IsNaN(offsetSeconds) && !double.IsInfinity(offsetSeconds) && offsetSeconds >= 0d;
        }

        public double StartOffsetSeconds => _startOffsetSeconds;

        public RecordingState State => _state;

        public bool IsRecording => _state == RecordingState.Recording;

        /// <summary>録画中は開始オフセット + 記録したフレームの dt の合計（秒）。録画中でなければ 0。</summary>
        public double ElapsedSeconds => IsRecording ? _startOffsetSeconds + _durationSeconds : 0d;

        /// <summary>今の録画で記録したフレーム数。</summary>
        public long FrameCount => _frameCount;

        /// <summary>テイクを閉じる長さ（秒）。</summary>
        public double TakeRolloverSeconds => _takeRolloverSeconds;

        /// <summary>
        /// 録画中で、録画の長さ（<see cref="ElapsedSeconds"/> = 開始オフセット + dt の合計。書き出す Timeline の長さ）が
        /// <see cref="TakeRolloverSeconds"/> に達したか（HID-414）。true になったら、呼び出し側がフレームの境界でこのテイクを閉じ、
        /// 次のテイクで収録を続ける。開始オフセットだけで閾値に達している録画は、切り替えても縮まないので false のまま。
        /// </summary>
        public bool HasReachedTakeLimit => IsRecording && _startOffsetSeconds < _takeRolloverSeconds
            && _startOffsetSeconds + _durationSeconds >= _takeRolloverSeconds;

        /// <inheritdoc />
        public void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame)
        {
            if (_disposed)
            {
                return;
            }

            if (IsRecording)
            {
                Debug.LogWarning("Recording is already active. A second capture start was ignored.");
                return;
            }

            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            _encoder.Reset();
            _frameCount = 0;
            _durationSeconds = 0d;
            _invalidClockWarned = false;
            _wallClock?.Reset();

            // 録画の開始時だけ確保する（Session のレコードと書き出し側のキュー）。
            var sessionWriter = new RecByteWriter(1024);
            RecFrameFormat.WriteSessionRecord(sessionWriter, snapshot, _startOffsetSeconds, _leftEyeBonePath, _rightEyeBonePath);
            _sink.Open(RecFrameFormat.EstimateMaxFrameRecordSize(frame) + 1024);
            _sink.AppendRecords(sessionWriter.WrittenSpan, 1);
            _state = RecordingState.Recording;
        }

        /// <inheritdoc />
        public void OnFrameCaptured(SourceOutputFrame frame)
        {
            if (!IsRecording || frame == null)
            {
                return;
            }

            ReadOnlySpan<byte> records = _encoder.Encode(frame, out int recordCount);
            if (recordCount > 0)
            {
                _sink.AppendRecords(records, recordCount);
            }

            _durationSeconds += frame.DeltaTime;
            _frameCount = frame.FrameIndex + 1;
        }

        /// <inheritdoc />
        public void OnCaptureStopped()
        {
            Complete();
        }

        /// <summary>
        /// 録画を終えて Footer を書く。記録点の側（<c>FacialController.StopSourceOutputCapture</c>）を先に止めること。
        /// 録画中でなければ何もしない。
        /// </summary>
        public void StopRecording()
        {
            Complete();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Complete();
            _disposed = true;
        }

        private void Complete()
        {
            if (!IsRecording)
            {
                return;
            }

            _state = RecordingState.Idle;
            _sink.Complete(_frameCount, _durationSeconds, SampleWallClock());
        }

        private double SampleWallClock()
        {
            if (_wallClock == null)
            {
                return 0d;
            }

            double value;
            try
            {
                value = _wallClock.ElapsedSeconds;
            }
            catch (Exception ex)
            {
                WarnInvalidClockOnce($"threw {ex.GetType().Name}: {ex.Message}");
                return 0d;
            }

            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
            {
                WarnInvalidClockOnce($"returned {value}");
                return 0d;
            }

            return value;
        }

        private void WarnInvalidClockOnce(string detail)
        {
            if (_invalidClockWarned)
            {
                return;
            }

            _invalidClockWarned = true;
            Debug.LogWarning($"Recording wall clock {detail}. The wall-clock duration was recorded as 0.");
        }
    }
}
