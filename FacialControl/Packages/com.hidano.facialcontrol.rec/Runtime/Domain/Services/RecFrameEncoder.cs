using System;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 録画中の <see cref="SourceOutputFrame"/> を、<c>.fcrec</c> v2 のレコード（Layout と Frame）に組み立てる（HID-581）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="SourceOutputFrame.LayoutVersion"/> が変わったフレーム（最初のフレームを含む）では、Layout のレコードを書いてから
    /// 差分の基準を既定値に戻し、そのフレームの Frame のレコードを必ず書く。それ以外のフレームは前のフレームとの差分だけを書き、
    /// 変化が無く dt も同じフレームは何も書かない。
    /// </para>
    /// <para>
    /// メインスレッド専用。バッファはレイアウトが変わったときに見込みの大きさで確保するので、定常状態では確保しない。
    /// </para>
    /// </remarks>
    public sealed class RecFrameEncoder
    {
        private readonly RecFrameState _state = new RecFrameState();
        private readonly RecByteWriter _writer;
        private bool _hasLayout;
        private int _layoutVersion;

        public RecFrameEncoder(int initialCapacity = 4096)
        {
            _writer = new RecByteWriter(initialCapacity);
        }

        /// <summary>次のフレームを最初のフレームとして扱う（Layout から書き直す）。</summary>
        public void Reset()
        {
            _hasLayout = false;
            _writer.Clear();
        }

        /// <summary>
        /// <paramref name="frame"/> をレコードにする。返す span は次の呼び出しまで有効。
        /// </summary>
        /// <param name="frame">録画中のフレーム。</param>
        /// <param name="recordCount">組み立てたレコードの数（0〜2）。</param>
        public ReadOnlySpan<byte> Encode(SourceOutputFrame frame, out int recordCount)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            _writer.Clear();
            recordCount = 0;
            bool force = false;
            if (!_hasLayout || frame.LayoutVersion != _layoutVersion)
            {
                _writer.EnsureCapacity(RecFrameFormat.EstimateMaxFrameRecordSize(frame) + 1024);
                RecFrameFormat.WriteLayoutRecord(_writer, frame);
                _state.Reset(frame.LayerCount, frame.SlotsPerLayer, frame.BlendShapeCount, frame.ExpressionCount, frame.GazeCount);
                _layoutVersion = frame.LayoutVersion;
                _hasLayout = true;
                recordCount++;
                force = true;
            }

            if (_state.WriteFrameRecord(frame, _writer, force))
            {
                recordCount++;
            }

            return _writer.WrittenSpan;
        }
    }
}
