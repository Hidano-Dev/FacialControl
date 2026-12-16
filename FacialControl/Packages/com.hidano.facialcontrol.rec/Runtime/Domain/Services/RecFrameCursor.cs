using System;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <see cref="RecFrameRecording"/> を先頭から 1 フレームずつ <see cref="SourceOutputFrame"/> へ復元するカーソル（HID-581）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="MoveNext"/> のたびに次のフレームへ進め、<see cref="Frame"/> をそのフレームの内容にする。中身は録画中に
    /// <see cref="Hidano.FacialControl.Domain.Interfaces.ISourceOutputFrameSink.OnFrameCaptured"/> へ渡ったものと同じ
    /// （記録されたスロット・目線のエントリについて、ビット単位で一致する）。<see cref="Frame"/> の
    /// <see cref="SourceOutputFrame.FrameIndex"/> と <see cref="SourceOutputFrame.DeltaTime"/> は記録の値になる。
    /// </para>
    /// <para>
    /// <see cref="Frame"/> は使い回すバッファで、レイアウトが変わったフレームでは作り直す（<see cref="FrameLayoutChanged"/> が true）。
    /// 再生（HID-582）は <see cref="Frame"/> を Aggregator へ流し、下流は <see cref="RecFrameRecording.Snapshot"/> で計算し直す。
    /// </para>
    /// <para>
    /// メインスレッド専用。<see cref="MoveNext"/> はレイアウトの変わり目と状態入力源の数が増えたとき以外は確保しない。
    /// </para>
    /// </remarks>
    public sealed class RecFrameCursor
    {
        private readonly RecFrameRecording _recording;
        private readonly RecFrameState _state = new RecFrameState();
        private RecFrameLayout _appliedLayout;
        private int _recordPosition;

        public RecFrameCursor(RecFrameRecording recording)
        {
            _recording = recording ?? throw new ArgumentNullException(nameof(recording));
            FrameIndex = -1;
        }

        /// <summary>読んでいる録画。</summary>
        public RecFrameRecording Recording => _recording;

        /// <summary>今のフレームの内容。最初の <see cref="MoveNext"/> までは null。</summary>
        public SourceOutputFrame Frame { get; private set; }

        /// <summary>今のフレームの番号（最初の <see cref="MoveNext"/> の前は -1）。</summary>
        public long FrameIndex { get; private set; }

        /// <summary>直前の <see cref="MoveNext"/> でレイアウトが変わったか（<see cref="Frame"/> を作り直したか）。</summary>
        public bool FrameLayoutChanged { get; private set; }

        /// <summary>
        /// 直前の <see cref="MoveNext"/> でレコード（Layout・Frame）を 1 つ以上適用したか。false なら <see cref="Frame"/> の中身は
        /// 前のフレームと同じで、<see cref="SourceOutputFrame.FrameIndex"/> だけが進んでいる（変化の無いフレームは書かれない）。
        /// Export はこれで変化の無いフレームの処理を飛ばす。
        /// </summary>
        public bool FrameChanged { get; private set; }

        /// <summary>
        /// 変化の無いフレーム（<see cref="FrameChanged"/> が false）でも <see cref="Frame"/> を書き直すか（既定 true）。
        /// </summary>
        /// <remarks>
        /// false にすると、変化の無いフレームでは <see cref="Frame"/> に触れない（中身と <see cref="SourceOutputFrame.DeltaTime"/> は
        /// 前のフレームと同じで、<see cref="SourceOutputFrame.FrameIndex"/> だけが古いまま。番号は <see cref="FrameIndex"/> で読む）。
        /// Export は変化の無いフレームを読まないので false にし、フレームごとの書き直し（Layout の全要素）を省く。
        /// 再生は <see cref="Frame"/> を下流へ渡すので既定のままにする。
        /// </remarks>
        public bool WriteUnchangedFrames { get; set; } = true;

        /// <summary>今のフレームに効いているレイアウト。</summary>
        public RecFrameLayout Layout => _appliedLayout;

        /// <summary>次のフレームへ進む。最後のフレームの後なら false（<see cref="Frame"/> は最後のフレームのまま）。</summary>
        public bool MoveNext()
        {
            long next = FrameIndex + 1;
            FrameLayoutChanged = false;
            FrameChanged = false;
            if (next >= _recording.FrameCount)
            {
                return false;
            }

            RecFrameRecording.Record[] records = _recording.Records;
            ReadOnlySpan<byte> data = _recording.Data;
            while (_recordPosition < records.Length && records[_recordPosition].FrameIndex == next)
            {
                RecFrameRecording.Record record = records[_recordPosition];
                if (record.Kind == RecFrameFormat.LayoutRecordKind)
                {
                    ApplyLayout(record.Layout);
                }
                else
                {
                    _state.ApplyFrameRecord(data.Slice(record.PayloadOffset, record.PayloadLength), record.PayloadOffset, _recording.Strings);
                }

                _recordPosition++;
                FrameChanged = true;
            }

            FrameIndex = next;
            if (FrameChanged || WriteUnchangedFrames)
            {
                _state.WriteTo(Frame, next);
            }

            return true;
        }

        /// <summary>
        /// 次のフレームの dt を、進めずに読む（ヒープ確保をしない）。次のフレームが無ければ false。
        /// 書かれなかったフレーム（変化なし）は直前のフレームの dt で進んでいる。
        /// </summary>
        public bool TryPeekNextDeltaTime(out float deltaTime)
        {
            long next = FrameIndex + 1;
            if (next >= _recording.FrameCount)
            {
                deltaTime = 0f;
                return false;
            }

            RecFrameRecording.Record[] records = _recording.Records;
            for (int i = _recordPosition; i < records.Length && records[i].FrameIndex == next; i++)
            {
                if (records[i].Kind == RecFrameFormat.FrameRecordKind)
                {
                    ReadOnlySpan<byte> payload = _recording.Data.Slice(records[i].PayloadOffset, records[i].PayloadLength);
                    RecFrameState.ReadFrameHeader(payload, out long _, out deltaTime);
                    return true;
                }
            }

            deltaTime = Frame != null ? Frame.DeltaTime : 0f;
            return true;
        }

        /// <summary>先頭のフレームの前に戻す。</summary>
        public void Reset()
        {
            _recordPosition = 0;
            FrameIndex = -1;
            FrameLayoutChanged = false;
            FrameChanged = false;
        }

        /// <summary>
        /// <paramref name="frameIndex"/> のフレームへ移る（必要なら先頭から読み直す）。範囲外なら false で、位置は変えない。
        /// </summary>
        public bool SeekTo(long frameIndex)
        {
            if (frameIndex < 0 || frameIndex >= _recording.FrameCount)
            {
                return false;
            }

            if (frameIndex < FrameIndex)
            {
                Reset();
            }

            bool layoutChanged = false;
            bool changed = false;
            while (FrameIndex < frameIndex)
            {
                MoveNext();
                layoutChanged |= FrameLayoutChanged;
                changed |= FrameChanged;
            }

            FrameLayoutChanged = layoutChanged;
            FrameChanged = changed;
            return true;
        }

        // Layout ごとに再生のフレームを作り直し、復元の状態は容量を使い回して広げる。先頭から 1 回通すときの確保の累計は、
        // 読み込み（RecFrameFormat.TryRead）が Layout ごとに読み込み全体の上限へ数え済み（HID-581）。
        private void ApplyLayout(RecFrameLayout layout)
        {
            if (!ReferenceEquals(_appliedLayout, layout))
            {
                if (Frame == null)
                {
                    Frame = new SourceOutputFrame(layout.LayerCount, layout.SlotsPerLayer, layout.BlendShapeCount, layout.ExpressionIds);
                }
                else
                {
                    Frame.Relayout(layout.LayerCount, layout.SlotsPerLayer, layout.BlendShapeCount, layout.ExpressionIds);
                }

                Frame.SetGazeLayout(layout.GazeChannelIds, layout.GazeIsLeftEye);
                _appliedLayout = layout;
                FrameLayoutChanged = true;
            }

            _state.Reset(
                layout.LayerCount,
                layout.SlotsPerLayer,
                layout.BlendShapeCount,
                layout.ExpressionIds.Count,
                layout.GazeChannelIds.Count);
        }
    }
}
