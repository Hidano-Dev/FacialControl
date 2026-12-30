using System;
using System.Net;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// 1 フレーム分の送信パケット（宛先 1 つ）。<see cref="OscSendWorker"/> が 3 つを回して使う
    /// （メインスレッドが書く・送信待ち・送信スレッドが送る）。パケットの置き場は使い回し、
    /// これまでより大きいパケットや多いパケットが来たときだけ確保する。
    /// 同時に触るのは 1 スレッドだけ（受け渡しは <see cref="OscSendWorker"/> がロックの中で参照を入れ替えて行う）。
    /// </summary>
    internal sealed class OscSendBatch
    {
        private byte[][] _packets = Array.Empty<byte[]>();
        private int[] _lengths = Array.Empty<int>();

        public int Count { get; private set; }

        public IPEndPoint Endpoint { get; private set; }

        public void Reset(IPEndPoint endpoint)
        {
            Count = 0;
            Endpoint = endpoint;
        }

        public void Add(byte[] buffer, int length)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (length < 0 || length > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            if (Count == _packets.Length)
            {
                int capacity = Math.Max(4, _packets.Length * 2);
                Array.Resize(ref _packets, capacity);
                Array.Resize(ref _lengths, capacity);
            }

            byte[] slot = _packets[Count];
            if (slot == null || slot.Length < length)
            {
                slot = new byte[Math.Max(length, OscBundleBuilder.DefaultMaxPacketSize)];
                _packets[Count] = slot;
            }

            Buffer.BlockCopy(buffer, 0, slot, 0, length);
            _lengths[Count] = length;
            Count++;
        }

        /// <summary>
        /// <paramref name="other"/> の今のパケットを、確保せずに写せる大きさまで広げる。
        /// 送信スレッドが、次にメインスレッドへ返す置き場を先に広げておくのに使う（メインスレッドで確保しないため）。
        /// </summary>
        public void EnsureCapacityFor(OscSendBatch other)
        {
            if (other == null)
            {
                throw new ArgumentNullException(nameof(other));
            }

            int count = other.Count;
            if (_packets.Length < count)
            {
                Array.Resize(ref _packets, other._packets.Length);
                Array.Resize(ref _lengths, other._packets.Length);
            }

            for (int i = 0; i < count; i++)
            {
                int length = other._lengths[i];
                byte[] slot = _packets[i];
                if (slot == null || slot.Length < length)
                {
                    _packets[i] = new byte[Math.Max(length, OscBundleBuilder.DefaultMaxPacketSize)];
                }
            }
        }

        public byte[] GetBuffer(int index) => _packets[index];

        public int GetLength(int index) => _lengths[index];
    }
}
