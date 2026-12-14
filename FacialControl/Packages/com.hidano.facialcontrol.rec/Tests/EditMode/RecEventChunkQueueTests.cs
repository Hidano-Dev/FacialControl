using System;
using System.Threading;
using Hidano.FacialControl.Rec.Domain.Services;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [SmallTest]
    public class RecEventChunkQueueTests : SizedTestFixture
    {
        [Test]
        public void TryDequeueRecord_ReturnsRecordsInFifoOrderAcrossSegments()
        {
            var queue = new RecEventChunkQueue(segmentCapacity: 2, initialSegments: 2, byteCapacityPerSegment: 8);

            queue.EnqueueRecord(new byte[] { 1, 2 });
            queue.EnqueueRecord(ReadOnlySpan<byte>.Empty);
            queue.EnqueueRecord(new byte[] { 3, 4, 5 });

            Assert.That(queue.TryDequeueRecord(out ReadOnlySpan<byte> first), Is.True);
            Assert.That(first.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(queue.TryDequeueRecord(out ReadOnlySpan<byte> second), Is.True);
            Assert.That(second.Length, Is.Zero);
            Assert.That(queue.TryDequeueRecord(out ReadOnlySpan<byte> third), Is.True);
            Assert.That(third.ToArray(), Is.EqualTo(new byte[] { 3, 4, 5 }));
            Assert.That(queue.IsEmpty, Is.True);
            Assert.That(queue.TryDequeueRecord(out _), Is.False);
        }

        [Test]
        public void EnqueueRecord_WhenQueueSaturates_GrowsWithoutDroppingRecords()
        {
            var queue = new RecEventChunkQueue(segmentCapacity: 1, initialSegments: 1, byteCapacityPerSegment: 4);

            for (byte i = 0; i < 4; i++)
            {
                queue.EnqueueRecord(new[] { i });
            }

            Assert.That(queue.GrowthCount, Is.EqualTo(3));

            for (byte i = 0; i < 4; i++)
            {
                Assert.That(queue.TryDequeueRecord(out ReadOnlySpan<byte> record), Is.True);
                Assert.That(record.ToArray(), Is.EqualTo(new[] { i }));
            }

            Assert.That(queue.IsEmpty, Is.True);
        }

        [Test]
        public void EnqueueRecord_WhenSingleRecordExceedsSegmentCapacity_UsesDedicatedSegment()
        {
            var queue = new RecEventChunkQueue(segmentCapacity: 4, initialSegments: 1, byteCapacityPerSegment: 2);

            queue.EnqueueRecord(new byte[] { 9, 8, 7, 6 });

            Assert.That(queue.GrowthCount, Is.EqualTo(1));
            Assert.That(queue.TryDequeueRecord(out ReadOnlySpan<byte> record), Is.True);
            Assert.That(record.ToArray(), Is.EqualTo(new byte[] { 9, 8, 7, 6 }));
        }

        [Test]
        public void EnqueueRecord_WhenRecordsFitConfiguredCapacity_DoesNotGrow()
        {
            var queue = new RecEventChunkQueue(segmentCapacity: 2, initialSegments: 1, byteCapacityPerSegment: 4);

            queue.EnqueueRecord(new byte[] { 1, 2 });
            queue.EnqueueRecord(new byte[] { 3, 4 });

            Assert.That(queue.GrowthCount, Is.Zero);
        }

        [Test]
        public void ProducerConsumerThreads_PreserveAllRecords()
        {
            const int recordCount = 512;
            var queue = new RecEventChunkQueue(segmentCapacity: 8, initialSegments: 2, byteCapacityPerSegment: 32);
            var consumed = new byte[recordCount][];
            var producerStarted = new ManualResetEventSlim(false);
            Exception producerException = null;
            Exception consumerException = null;

            var producer = new Thread(() =>
            {
                try
                {
                    producerStarted.Set();
                    for (int i = 0; i < recordCount; i++)
                    {
                        Span<byte> record = stackalloc byte[1 + (i % 3)];
                        for (int b = 0; b < record.Length; b++)
                        {
                            record[b] = (byte)(i + b);
                        }

                        queue.EnqueueRecord(record);
                    }
                }
                catch (Exception ex)
                {
                    producerException = ex;
                }
            });

            var consumer = new Thread(() =>
            {
                try
                {
                    producerStarted.Wait();
                    int index = 0;
                    while (index < recordCount)
                    {
                        if (!queue.TryDequeueRecord(out ReadOnlySpan<byte> record))
                        {
                            Thread.Yield();
                            continue;
                        }

                        consumed[index] = record.ToArray();
                        index++;
                    }
                }
                catch (Exception ex)
                {
                    consumerException = ex;
                }
            });

            producer.Start();
            consumer.Start();
            producer.Join();
            consumer.Join();

            Assert.That(producerException, Is.Null);
            Assert.That(consumerException, Is.Null);
            Assert.That(queue.IsEmpty, Is.True);

            for (int i = 0; i < recordCount; i++)
            {
                Assert.That(consumed[i].Length, Is.EqualTo(1 + (i % 3)), $"record {i}");
                for (int b = 0; b < consumed[i].Length; b++)
                {
                    Assert.That(consumed[i][b], Is.EqualTo((byte)(i + b)), $"record {i} byte {b}");
                }
            }
        }
    }
}
