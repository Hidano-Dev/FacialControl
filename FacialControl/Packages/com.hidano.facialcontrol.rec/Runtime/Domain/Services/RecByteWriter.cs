using System;
using System.Buffers.Binary;
using System.Text;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 のレコードを組み立てる、伸長する byte バッファ（HID-581）。リトルエンディアン。
    /// </summary>
    /// <remarks>
    /// バッファは足りなくなったときだけ伸ばす（確保はそのときだけ）。録画の定常状態では伸びないよう、
    /// 呼び出し側がレイアウトを決めたときに <see cref="EnsureCapacity"/> で見込みの大きさを確保しておく。
    /// float は bit パターンのまま書く（NaN の payload も含めて往復で一致させるため）。
    /// </remarks>
    public sealed class RecByteWriter
    {
        private byte[] _buffer;
        private int _position;

        public RecByteWriter(int initialCapacity = 256)
        {
            _buffer = new byte[Math.Max(16, initialCapacity)];
        }

        /// <summary>書いたバイト数。</summary>
        public int Position => _position;

        /// <summary>今のバッファの大きさ。</summary>
        public int Capacity => _buffer.Length;

        /// <summary>書いた内容。次の書き込みまで有効。</summary>
        public ReadOnlySpan<byte> WrittenSpan => new ReadOnlySpan<byte>(_buffer, 0, _position);

        /// <summary>書いた内容を捨てる（バッファは保つ）。</summary>
        public void Clear()
        {
            _position = 0;
        }

        /// <summary><paramref name="position"/> より後に書いた内容を捨てる。</summary>
        public void Rewind(int position)
        {
            if ((uint)position > (uint)_position)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            _position = position;
        }

        /// <summary>バッファの大きさを少なくとも <paramref name="capacity"/> にする。</summary>
        public void EnsureCapacity(int capacity)
        {
            if (capacity <= _buffer.Length)
            {
                return;
            }

            int newCapacity = Math.Max(capacity, _buffer.Length * 2);
            Array.Resize(ref _buffer, newCapacity);
        }

        public void WriteByte(byte value)
        {
            Reserve(1)[0] = value;
        }

        public void WriteBool(bool value)
        {
            WriteByte(value ? (byte)1 : (byte)0);
        }

        public void WriteUInt16(ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(Reserve(2), value);
        }

        public void WriteInt32(int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), value);
        }

        public void WriteUInt32(uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);
        }

        public void WriteInt64(long value)
        {
            BinaryPrimitives.WriteInt64LittleEndian(Reserve(8), value);
        }

        public void WriteSingle(float value)
        {
            WriteInt32(BitConverter.SingleToInt32Bits(value));
        }

        public void WriteDouble(double value)
        {
            WriteInt64(BitConverter.DoubleToInt64Bits(value));
        }

        /// <summary>UTF-8 の文字列を「byte 数（int32。null は -1）+ 本体」で書く。</summary>
        public void WriteString(string value)
        {
            if (value == null)
            {
                WriteInt32(-1);
                return;
            }

            int lengthPosition = _position;
            WriteInt32(0);
            int maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
            EnsureCapacity(_position + maxBytes);
            int written = Encoding.UTF8.GetBytes(value, 0, value.Length, _buffer, _position);
            _position += written;
            BinaryPrimitives.WriteInt32LittleEndian(new Span<byte>(_buffer, lengthPosition, 4), written);
        }

        /// <summary>bool 列をビットに詰めて書く（index i が byte i/8 の bit i%8）。</summary>
        public void WriteBits(ReadOnlySpan<bool> bits)
        {
            int byteCount = (bits.Length + 7) / 8;
            Span<byte> destination = Reserve(byteCount);
            destination.Clear();
            for (int i = 0; i < bits.Length; i++)
            {
                if (bits[i])
                {
                    destination[i >> 3] |= (byte)(1 << (i & 7));
                }
            }
        }

        /// <summary>float 列を bit パターンのまま書く。</summary>
        public void WriteSingles(ReadOnlySpan<float> values)
        {
            Span<byte> destination = Reserve(values.Length * 4);
            for (int i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), BitConverter.SingleToInt32Bits(values[i]));
            }
        }

        /// <summary>レコードを始める（種類 1 byte + 長さ int32 の枠）。<see cref="EndRecord"/> に戻り値を渡す。</summary>
        public int BeginRecord(byte kind)
        {
            int start = _position;
            WriteByte(kind);
            WriteInt32(0);
            return start;
        }

        /// <summary><see cref="BeginRecord"/> で始めたレコードの長さを確定する。</summary>
        public void EndRecord(int recordStart)
        {
            int payloadLength = _position - recordStart - RecFrameFormat.RecordHeaderSize;
            BinaryPrimitives.WriteInt32LittleEndian(new Span<byte>(_buffer, recordStart + 1, 4), payloadLength);
        }

        /// <summary>書いた位置の 1 byte を書き換える。</summary>
        public void PatchByte(int position, byte value)
        {
            _buffer[position] = value;
        }

        /// <summary>書いた位置の uint16 を書き換える。</summary>
        public void PatchUInt16(int position, ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(new Span<byte>(_buffer, position, 2), value);
        }

        private Span<byte> Reserve(int count)
        {
            EnsureCapacity(_position + count);
            var span = new Span<byte>(_buffer, _position, count);
            _position += count;
            return span;
        }
    }
}
