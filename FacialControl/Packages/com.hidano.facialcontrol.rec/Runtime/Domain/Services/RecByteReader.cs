using System;
using System.Buffers.Binary;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 のレコードを読む（HID-581）。<see cref="RecByteWriter"/> と対称。足りないと <see cref="RecFormatException"/>。
    /// </summary>
    public ref struct RecByteReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private readonly int _baseOffset;
        private int _position;

        /// <param name="data">読む範囲。</param>
        /// <param name="baseOffset">
        /// <paramref name="data"/> の先頭がファイル全体のどこか。文字列の表（<see cref="RecStringTable"/>）のキーに使う。
        /// </param>
        public RecByteReader(ReadOnlySpan<byte> data, int baseOffset)
        {
            _data = data;
            _baseOffset = baseOffset;
            _position = 0;
        }

        public int Position => _position;

        public int Remaining => _data.Length - _position;

        public byte ReadByte()
        {
            return Take(1)[0];
        }

        public bool ReadBool()
        {
            byte value = ReadByte();
            if (value > 1)
            {
                throw new RecFormatException($"bool の値 {value} は不正です。");
            }

            return value == 1;
        }

        public ushort ReadUInt16()
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        }

        public int ReadInt32()
        {
            return BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        }

        public uint ReadUInt32()
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        }

        public long ReadInt64()
        {
            return BinaryPrimitives.ReadInt64LittleEndian(Take(8));
        }

        public float ReadSingle()
        {
            return BitConverter.Int32BitsToSingle(ReadInt32());
        }

        public double ReadDouble()
        {
            return BitConverter.Int64BitsToDouble(ReadInt64());
        }

        /// <summary>
        /// 文字列を読む。<paramref name="strings"/> に同じ位置の文字列があればそれを返す（再生中に確保しないため）。
        /// </summary>
        public string ReadString(RecStringTable strings)
        {
            int byteCount = ReadInt32();
            if (byteCount == -1)
            {
                return null;
            }

            if (byteCount < 0)
            {
                throw new RecFormatException($"文字列の長さ {byteCount} は不正です。");
            }

            int absoluteOffset = _baseOffset + _position;
            ReadOnlySpan<byte> bytes = Take(byteCount);
            return strings.Resolve(absoluteOffset, bytes);
        }

        /// <summary>
        /// 文字列を読み、同じ内容の文字列があればそれを返す（<see cref="RecStringTable.Intern"/>。位置では引けるようにしない）。
        /// 読み込み時に配列へ入れて持つ Session と Layout の文字列に使う。
        /// </summary>
        public string ReadInternedString(RecStringTable strings)
        {
            int byteCount = ReadInt32();
            if (byteCount == -1)
            {
                return null;
            }

            if (byteCount < 0)
            {
                throw new RecFormatException($"文字列の長さ {byteCount} は不正です。");
            }

            return strings.Intern(Take(byteCount));
        }

        /// <summary>ビットに詰めた bool 列を読む。</summary>
        public void ReadBits(Span<bool> destination)
        {
            ReadOnlySpan<byte> bytes = Take((destination.Length + 7) / 8);
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] = (bytes[i >> 3] & (1 << (i & 7))) != 0;
            }
        }

        /// <summary>float 列を bit パターンのまま読む。</summary>
        public void ReadSingles(Span<float> destination)
        {
            ReadOnlySpan<byte> bytes = Take(destination.Length * 4);
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(i * 4, 4)));
            }
        }

        /// <summary>要素数を読む（0 以上 <paramref name="max"/> 以下でなければ不正）。</summary>
        public int ReadCount(int max)
        {
            int count = ReadInt32();
            if (count < 0 || count > max)
            {
                throw new RecFormatException($"要素数 {count} は不正です（上限 {max}）。");
            }

            return count;
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _data.Length - _position < count)
            {
                throw new RecFormatException("レコードの途中でデータが終わっています。");
            }

            ReadOnlySpan<byte> span = _data.Slice(_position, count);
            _position += count;
            return span;
        }
    }
}
