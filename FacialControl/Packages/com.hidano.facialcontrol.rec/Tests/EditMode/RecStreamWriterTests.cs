using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.FileSystem;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [MediumTest]
    public class RecStreamWriterTests : SizedTestFixture
    {
        private string _tempDirectory;

        [SetUp]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "FacialControlRecStreamWriterTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tempDirectory) && Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, true);
            }
        }

        [Test]
        public void Complete_AfterRecording_WritesV2FileThatRestoresEveryFrame()
        {
            string filePath = Path.Combine(_tempDirectory, "recording.fcrec");
            List<string> expected;
            using (var writer = new RecStreamWriter(filePath, CreateFileStream, null))
            {
                expected = RecordFrames(writer, 60);
                Assert.That(writer.OutputFilePath, Is.EqualTo(filePath));
                Assert.That(writer.HasOutputFailed, Is.False);
            }

            Assert.That(RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording), Is.True);
            Assert.That(recording.FormatVersion, Is.EqualTo(RecFrameFormat.CurrentFormatVersion));
            Assert.That(recording.HasFooter, Is.True);
            Assert.That(recording.FrameCount, Is.EqualTo(60));
            AssertRestores(recording, expected);
        }

        [Test]
        public void AppendRecords_ManyLargeFrames_GrowsQueueWithoutDroppingRecords()
        {
            // 1 フレームの見込みより大きいレコードが続いても、捨てずにキューを足して全部書く。
            string filePath = Path.Combine(_tempDirectory, "large.fcrec");
            using var writer = new RecStreamWriter(filePath, CreateFileStream, null);
            var useCase = new RecordingUseCase(writer);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame(4, 8, 300, 2);
            var expected = new List<string>();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);
            for (int i = 0; i < 200; i++)
            {
                RecFrameTestData.Fill(frame, i, 0.01f, i);
                useCase.OnFrameCaptured(frame);
                expected.Add(RecFrameTestData.Dump(frame));
            }

            useCase.StopRecording();

            Assert.That(RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording), Is.True);
            Assert.That(recording.FrameCount, Is.EqualTo(200));
            AssertRestores(recording, expected);
        }

        [Test]
        public void TryReadRecording_Version1File_LogsClearError()
        {
            string filePath = Path.Combine(_tempDirectory, "legacy.fcrec");
            var legacy = new byte[RecFrameFormat.HeaderSize];
            RecFrameFormat.WriteHeader(legacy, 0L);
            legacy[4] = 1;
            File.WriteAllBytes(filePath, legacy);

            LogAssert.Expect(LogType.Error, new Regex("format version 1"));
            Assert.That(RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording), Is.False);
            Assert.That(recording, Is.Null);
        }

        [Test]
        public void TryReadRecording_TruncatedFile_RecoversAndWarns()
        {
            string filePath = Path.Combine(_tempDirectory, "truncated.fcrec");
            List<string> expected;
            using (var writer = new RecStreamWriter(filePath, CreateFileStream, null))
            {
                expected = RecordFrames(writer, 10);
            }

            // Footer と最後のフレームの一部を落とす（書き出し中のクラッシュ相当）。
            byte[] bytes = File.ReadAllBytes(filePath);
            Array.Resize(ref bytes, bytes.Length - RecFrameFormat.FooterRecordSize - 2);
            File.WriteAllBytes(filePath, bytes);

            LogAssert.Expect(LogType.Warning, new Regex("truncated"));
            Assert.That(RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording), Is.True);
            Assert.That(recording.RecoveredFromTruncatedTail, Is.True);
            Assert.That(recording.FrameCount, Is.LessThan(10));
            AssertRestores(recording, expected.GetRange(0, (int)recording.FrameCount));
        }

        [Test]
        public void Complete_WhenCalledTwice_IsQuietNoOp()
        {
            string filePath = Path.Combine(_tempDirectory, "noop.fcrec");
            using var writer = new RecStreamWriter(filePath, CreateFileStream, null);
            writer.Open(1024);

            writer.Complete(0, 0d, 0d);
            writer.Complete(0, 0d, 0d);

            Assert.That(File.Exists(filePath), Is.True);
        }

        [Test]
        public void Open_WhenFileAlreadyExists_WritesToSuffixedPathAndLeavesExistingFileUntouched()
        {
            string filePath = Path.Combine(_tempDirectory, "existing.fcrec");
            byte[] original = { 1, 2, 3, 4 };
            File.WriteAllBytes(filePath, original);

            using (var writer = new RecStreamWriter(filePath, CreateFileStream, null))
            {
                RecordFrames(writer, 3);

                Assert.That(writer.OutputFilePath, Is.EqualTo(Path.Combine(_tempDirectory, "existing-2.fcrec")));
                Assert.That(RecFileReader.TryReadRecording(writer.OutputFilePath, out RecFrameRecording recording), Is.True);
                Assert.That(recording.FrameCount, Is.EqualTo(3));
            }

            Assert.That(File.ReadAllBytes(filePath), Is.EqualTo(original));
        }

        [Test]
        public void Open_TwoWritersRacingForTheSamePath_KeepBothTakes()
        {
            string filePath = Path.Combine(_tempDirectory, "race.fcrec");
            using var bothResolved = new Barrier(2);
            int factoryCalls = 0;

            // 両ライターが同じパスを解決し終えてから CreateNew させ、衝突を必ず起こす。
            Func<string, Stream> factory = path =>
            {
                if (Interlocked.Increment(ref factoryCalls) <= 2)
                {
                    bothResolved.SignalAndWait(TimeSpan.FromSeconds(2d));
                }

                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            };

            using var first = new RecStreamWriter(filePath, factory, null);
            using var second = new RecStreamWriter(filePath, factory, null);
            first.Open(1024);
            second.Open(1024);
            first.Complete(0, 0d, 0d);
            second.Complete(0, 0d, 0d);

            Assert.That(first.HasOutputFailed, Is.False);
            Assert.That(second.HasOutputFailed, Is.False);
            Assert.That(
                new[] { first.OutputFilePath, second.OutputFilePath },
                Is.EquivalentTo(new[] { filePath, Path.Combine(_tempDirectory, "race-2.fcrec") }));
        }

        [Test]
        public void Open_WhenStreamCannotBeCreated_ReportsFailureAndDropsRecords()
        {
            string filePath = Path.Combine(_tempDirectory, "unavailable.fcrec");

            LogAssert.Expect(LogType.Error, new Regex("could not open"));

            using var writer = new RecStreamWriter(filePath, _ => throw new IOException("disk unavailable"), null);
            RecordFrames(writer, 3);

            Assert.That(writer.HasOutputFailed, Is.True);
            Assert.That(writer.OutputFilePath, Is.Null);
            Assert.That(File.Exists(filePath), Is.False);
        }

        [Test]
        public void Open_WhenOpeningTheStreamIsSlow_ReturnsWithoutWaitingForStorage()
        {
            string filePath = Path.Combine(_tempDirectory, "slow-open.fcrec");
            using var enteredOpen = new ManualResetEventSlim(false);
            using var releaseOpen = new ManualResetEventSlim(false);
            var stream = new MemoryStream();

            using var writer = new RecStreamWriter(
                filePath,
                _ =>
                {
                    enteredOpen.Set();
                    releaseOpen.Wait(TimeSpan.FromSeconds(10d));
                    return new NonClosingStream(stream);
                },
                null);
            var useCase = new RecordingUseCase(writer);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();

            var stopwatch = Stopwatch.StartNew();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);
            stopwatch.Stop();

            Assert.That(enteredOpen.Wait(TimeSpan.FromSeconds(2d)), Is.True, "The writer thread never started opening the stream.");
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(1000));
            Assert.That(writer.OutputFilePath, Is.Null);

            // オープン待ちの間に届いたレコードも取りこぼさずに書き出される。
            RecFrameTestData.Fill(frame, 0, 0.02f, 1);
            useCase.OnFrameCaptured(frame);
            string expected = RecFrameTestData.Dump(frame);
            releaseOpen.Set();
            useCase.StopRecording();

            Assert.That(writer.OutputFilePath, Is.EqualTo(filePath));
            Assert.That(writer.HasOutputFailed, Is.False);
            Assert.That(RecFrameFormat.TryRead(stream.ToArray(), out RecFrameRecording recording, out string error), Is.True, error);
            AssertRestores(recording, new[] { expected });
        }

        [Test]
        public void Complete_WhenWriterThreadIsBlocked_ReturnsAfterTimeout()
        {
            string filePath = Path.Combine(_tempDirectory, "slow-finalize.fcrec");
            using var enteredBlockedWrite = new ManualResetEventSlim(false);
            using var releaseBlockedWrite = new ManualResetEventSlim(false);
            var stream = new BlockingStream(enteredBlockedWrite, releaseBlockedWrite);

            using var writer = new RecStreamWriter(filePath, _ => stream, null);
            var useCase = new RecordingUseCase(writer);
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            Assert.That(enteredBlockedWrite.Wait(TimeSpan.FromSeconds(2d)), Is.True, "The writer thread never reached the blocked write.");

            LogAssert.Expect(LogType.Error, new Regex("timed out"));

            var stopwatch = Stopwatch.StartNew();
            useCase.StopRecording();
            stopwatch.Stop();

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(3000));

            releaseBlockedWrite.Set();
        }

        private static List<string> RecordFrames(RecStreamWriter writer, int frameCount)
        {
            var useCase = new RecordingUseCase(writer);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            var expected = new List<string>();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);
            for (int i = 0; i < frameCount; i++)
            {
                RecFrameTestData.Fill(frame, i, 0.02f, 40 + i);
                useCase.OnFrameCaptured(frame);
                expected.Add(RecFrameTestData.Dump(frame));
            }

            useCase.StopRecording();
            return expected;
        }

        private static void AssertRestores(RecFrameRecording recording, IReadOnlyList<string> expected)
        {
            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True, $"frame {i}");
                Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[i]), $"frame {i}");
            }

            Assert.That(cursor.MoveNext(), Is.False);
        }

        private static Stream CreateFileStream(string path)
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }

        private sealed class NonClosingStream : Stream
        {
            private readonly Stream _inner;

            public NonClosingStream(Stream inner)
            {
                _inner = inner;
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        }

        private sealed class BlockingStream : MemoryStream
        {
            private readonly ManualResetEventSlim _enteredBlockedWrite;
            private readonly ManualResetEventSlim _releaseBlockedWrite;
            private int _writeCount;

            public BlockingStream(ManualResetEventSlim enteredBlockedWrite, ManualResetEventSlim releaseBlockedWrite)
            {
                _enteredBlockedWrite = enteredBlockedWrite;
                _releaseBlockedWrite = releaseBlockedWrite;
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                // 1 回目は Header、2 回目は Session のレコード。
                int writeIndex = Interlocked.Increment(ref _writeCount);
                if (writeIndex == 2)
                {
                    _enteredBlockedWrite.Set();
                    _releaseBlockedWrite.Wait(TimeSpan.FromSeconds(10d));
                }

                base.Write(buffer, offset, count);
            }
        }
    }
}
