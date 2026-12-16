using System;
using System.Threading;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// メインスレッドから書き出しスレッドへ <c>.fcrec</c> v2 の組み立て済みレコード（byte 列）を渡す
    /// single-producer / single-consumer のセグメント式キュー。
    /// </summary>
    /// <remarks>
    /// 満杯でもレコードを捨てず、セグメントを足して伸ばす。取り出し終えたセグメントは再利用するので、
    /// 定常状態ではヒープ確保が起きない。
    /// </remarks>
    public sealed class RecEventChunkQueue
    {
        private readonly int _segmentCapacity;
        private readonly int _byteCapacityPerSegment;

        private Segment _producerSegment;
        private Segment _consumerSegment;
        private Segment _freeListHead;
        private int _growthCount;

        /// <param name="segmentCapacity">1 セグメントに積めるレコード数。</param>
        /// <param name="initialSegments">最初に確保しておくセグメント数。</param>
        /// <param name="byteCapacityPerSegment">1 セグメントに積めるバイト数。</param>
        public RecEventChunkQueue(int segmentCapacity, int initialSegments, int byteCapacityPerSegment)
        {
            if (segmentCapacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(segmentCapacity), "Segment capacity must be greater than zero.");
            }

            if (initialSegments <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(initialSegments), "Initial segment count must be greater than zero.");
            }

            if (byteCapacityPerSegment <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(byteCapacityPerSegment), "Byte capacity must be greater than zero.");
            }

            _segmentCapacity = segmentCapacity;
            _byteCapacityPerSegment = byteCapacityPerSegment;

            _producerSegment = new Segment(segmentCapacity, byteCapacityPerSegment);
            _consumerSegment = _producerSegment;

            for (int i = 1; i < initialSegments; i++)
            {
                PushFreeSegment(new Segment(segmentCapacity, byteCapacityPerSegment));
            }
        }

        public bool IsEmpty
        {
            get
            {
                Segment segment = _consumerSegment;
                if (segment.ReadCount < Volatile.Read(ref segment.PublishedCount))
                {
                    return false;
                }

                return Volatile.Read(ref segment.Next) == null;
            }
        }

        /// <summary>容量が足りずにセグメントを新しく確保した回数。</summary>
        public int GrowthCount => Volatile.Read(ref _growthCount);

        /// <summary>
        /// Producer-thread only. <c>.fcrec</c> v2 の組み立て済みレコード（byte 列）をそのまま積む（HID-581）。
        /// 捨てずに、足りなければセグメントを足す。<see cref="TryDequeueRecord"/> で取り出す。
        /// </summary>
        public void EnqueueRecord(ReadOnlySpan<byte> bytes)
        {
            Segment segment = _producerSegment;
            if (!segment.CanWrite(bytes.Length))
            {
                segment = MoveProducerToNextSegment(bytes.Length);
            }

            segment.Write(bytes);
            Volatile.Write(ref segment.PublishedCount, segment.WriteCount);
        }

        /// <summary>
        /// Consumer-thread only. <see cref="EnqueueRecord"/> で積んだレコードを取り出す。span は次の取り出しまで有効。
        /// </summary>
        public bool TryDequeueRecord(out ReadOnlySpan<byte> bytes)
        {
            Segment segment = _consumerSegment;

            while (true)
            {
                int publishedCount = Volatile.Read(ref segment.PublishedCount);
                if (segment.ReadCount < publishedCount)
                {
                    segment.Read(out bytes);
                    return true;
                }

                Segment next = Volatile.Read(ref segment.Next);
                if (next == null)
                {
                    bytes = default;
                    return false;
                }

                MoveConsumerToNextSegment(segment, next);
                segment = next;
            }
        }

        private Segment MoveProducerToNextSegment(int byteCount)
        {
            Segment next = PopFreeSegment();
            if (next != null && !next.CanWrite(byteCount))
            {
                PushFreeSegment(next);
                next = null;
            }

            if (next == null)
            {
                next = byteCount > _byteCapacityPerSegment
                    ? new Segment(1, byteCount)
                    : new Segment(_segmentCapacity, _byteCapacityPerSegment);
                Interlocked.Increment(ref _growthCount);
            }

            Volatile.Write(ref _producerSegment.Next, next);
            _producerSegment = next;
            return next;
        }

        private void MoveConsumerToNextSegment(Segment current, Segment next)
        {
            _consumerSegment = next;
            current.ResetForReuse();
            PushFreeSegment(current);
        }

        private Segment PopFreeSegment()
        {
            while (true)
            {
                Segment head = Volatile.Read(ref _freeListHead);
                if (head == null)
                {
                    return null;
                }

                Segment next = head.FreeNext;
                if (Interlocked.CompareExchange(ref _freeListHead, next, head) == head)
                {
                    head.FreeNext = null;
                    return head;
                }
            }
        }

        private void PushFreeSegment(Segment segment)
        {
            while (true)
            {
                Segment currentHead = Volatile.Read(ref _freeListHead);
                segment.FreeNext = currentHead;
                if (Interlocked.CompareExchange(ref _freeListHead, segment, currentHead) == currentHead)
                {
                    return;
                }
            }
        }

        private sealed class Segment
        {
            private readonly int[] _byteStarts;
            private readonly int[] _byteLengths;
            private readonly byte[] _byteValues;

            public Segment(int segmentCapacity, int byteCapacityPerSegment)
            {
                _byteStarts = new int[segmentCapacity];
                _byteLengths = new int[segmentCapacity];
                _byteValues = new byte[byteCapacityPerSegment];
            }

            public Segment Next;

            public Segment FreeNext;

            public int WriteCount;

            public int ReadCount;

            public int ByteWriteCount;

            public int PublishedCount;

            public bool CanWrite(int byteCount)
            {
                return WriteCount < _byteStarts.Length
                    && ByteWriteCount + byteCount <= _byteValues.Length;
            }

            public void Write(ReadOnlySpan<byte> bytes)
            {
                int index = WriteCount;
                int byteStart = ByteWriteCount;

                if (!bytes.IsEmpty)
                {
                    bytes.CopyTo(_byteValues.AsSpan(byteStart, bytes.Length));
                }

                _byteStarts[index] = byteStart;
                _byteLengths[index] = bytes.Length;
                ByteWriteCount += bytes.Length;
                WriteCount = index + 1;
            }

            public void Read(out ReadOnlySpan<byte> bytes)
            {
                int index = ReadCount;
                int byteLength = _byteLengths[index];
                bytes = byteLength == 0
                    ? ReadOnlySpan<byte>.Empty
                    : new ReadOnlySpan<byte>(_byteValues, _byteStarts[index], byteLength);
                ReadCount = index + 1;
            }

            public void ResetForReuse()
            {
                Next = null;
                FreeNext = null;
                WriteCount = 0;
                ReadCount = 0;
                ByteWriteCount = 0;
                PublishedCount = 0;
            }
        }
    }
}
