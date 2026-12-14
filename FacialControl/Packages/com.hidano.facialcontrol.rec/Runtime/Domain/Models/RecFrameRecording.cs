using System;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;

namespace Hidano.FacialControl.Rec.Domain.Models
{
    /// <summary>
    /// 読み込んだ <c>.fcrec</c> v2（HID-581）。入力源ごとの出力をフレーム単位で持つ。
    /// </summary>
    /// <remarks>
    /// フレームの中身は <see cref="CreateCursor"/> で作るカーソルが、先頭から順に <see cref="Hidano.FacialControl.Domain.Services.SourceOutputFrame"/>
    /// へ復元する。読み込み時に全レコードを 1 回デコードして検証済みなので、カーソルは不正なデータに当たらない。
    /// </remarks>
    public sealed class RecFrameRecording
    {
        private readonly byte[] _data;
        private readonly Record[] _records;

        public RecFrameRecording(
            ushort formatVersion,
            long startedAtUnixMilliseconds,
            double startOffsetSeconds,
            string leftEyeBonePath,
            string rightEyeBonePath,
            DownstreamConfigSnapshot snapshot,
            long frameCount,
            double durationSeconds,
            double wallClockSeconds,
            bool hasFooter,
            bool recoveredFromTruncatedTail,
            byte[] data,
            Record[] records,
            RecStringTable strings)
        {
            FormatVersion = formatVersion;
            StartedAtUnixMilliseconds = startedAtUnixMilliseconds;
            StartOffsetSeconds = startOffsetSeconds;
            LeftEyeBonePath = leftEyeBonePath;
            RightEyeBonePath = rightEyeBonePath;
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            FrameCount = frameCount;
            DurationSeconds = durationSeconds;
            WallClockSeconds = wallClockSeconds;
            HasFooter = hasFooter;
            RecoveredFromTruncatedTail = recoveredFromTruncatedTail;
            _data = data ?? throw new ArgumentNullException(nameof(data));
            _records = records ?? throw new ArgumentNullException(nameof(records));
            Strings = strings ?? throw new ArgumentNullException(nameof(strings));
        }

        /// <summary>形式の版（2）。</summary>
        public ushort FormatVersion { get; }

        /// <summary>録画を始めた実時刻（Unix ミリ秒。メタデータ）。</summary>
        public long StartedAtUnixMilliseconds { get; }

        /// <summary>録画の開始オフセット秒（<c>RecCharacterBinding.RecordingStartOffsetSeconds</c>。メタデータ）。</summary>
        public double StartOffsetSeconds { get; }

        /// <summary>録画時に解決した左目のボーンのパス（Animator のルート相対。無ければ null）。</summary>
        public string LeftEyeBonePath { get; }

        /// <summary>録画時に解決した右目のボーンのパス（Animator のルート相対。無ければ null）。</summary>
        public string RightEyeBonePath { get; }

        /// <summary>記録開始時の、下流の再計算が読む設定（再生はこれを使い、今の Profile を読まない）。</summary>
        public DownstreamConfigSnapshot Snapshot { get; }

        /// <summary>フレーム数。Footer が無ければ最後の完全なフレームまで。</summary>
        public long FrameCount { get; }

        /// <summary>全フレームの dt の合計（秒）。</summary>
        public double DurationSeconds { get; }

        /// <summary>実時刻での録画の長さ（秒。メタデータ。Footer が無ければ 0）。</summary>
        public double WallClockSeconds { get; }

        /// <summary>Footer まで読めたか。</summary>
        public bool HasFooter { get; }

        /// <summary>Footer が無く、最後の完全なフレームまでで読むのをやめたか。</summary>
        public bool RecoveredFromTruncatedTail { get; }

        internal ReadOnlySpan<byte> Data => _data;

        internal Record[] Records => _records;

        internal RecStringTable Strings { get; }

        /// <summary>先頭のフレームの前にいるカーソルを作る。</summary>
        public RecFrameCursor CreateCursor()
        {
            return new RecFrameCursor(this);
        }

        /// <summary>Layout と Frame のレコードの位置（読み込み時に検証済み）。</summary>
        public readonly struct Record
        {
            public Record(byte kind, long frameIndex, int payloadOffset, int payloadLength, RecFrameLayout layout)
            {
                Kind = kind;
                FrameIndex = frameIndex;
                PayloadOffset = payloadOffset;
                PayloadLength = payloadLength;
                Layout = layout;
            }

            public byte Kind { get; }

            public long FrameIndex { get; }

            public int PayloadOffset { get; }

            public int PayloadLength { get; }

            public RecFrameLayout Layout { get; }
        }
    }
}
