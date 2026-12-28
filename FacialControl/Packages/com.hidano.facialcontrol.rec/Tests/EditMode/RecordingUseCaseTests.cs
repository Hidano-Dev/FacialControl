using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    /// <summary>
    /// 入力源ごとの出力の記録点（HID-580）から <c>.fcrec</c> v2 を組み立てる <see cref="RecordingUseCase"/>（HID-581）。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class RecordingUseCaseTests : SizedTestFixture
    {
        [Test]
        public void Constructor_NullSink_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new RecordingUseCase(null));
        }

        [TestCase(-0.1d)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void Constructor_InvalidStartOffset_Throws(double offset)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new RecordingUseCase(new MemorySink(), null, offset));
        }

        [Test]
        public void OnCaptureStarted_OpensSinkAndWritesSessionRecord()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink, new StubClock(), 0.5d, "L", "R");

            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            Assert.That(useCase.IsRecording, Is.True);
            Assert.That(useCase.State, Is.EqualTo(RecordingState.Recording));
            Assert.That(sink.OpenCount, Is.EqualTo(1));
            Assert.That(sink.MaxRecordBytes, Is.GreaterThan(0));
            Assert.That(sink.RecordCount, Is.EqualTo(1));
            Assert.That(sink.Bytes[0], Is.EqualTo(RecFrameFormat.SessionRecordKind));
            Assert.That(useCase.ElapsedSeconds, Is.EqualTo(0.5d));
        }

        [Test]
        public void StopRecording_AfterFrames_WritesFileThatRestoresEveryFrame()
        {
            var sink = new MemorySink();
            var clock = new StubClock();
            var useCase = new RecordingUseCase(sink, clock, 0d, "Armature/Head/LeftEye", "Armature/Head/RightEye");
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            var expected = new List<string>();

            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);
            for (int i = 0; i < 25; i++)
            {
                RecFrameTestData.Fill(frame, i, 0.02f, i / 3);
                useCase.OnFrameCaptured(frame);
                expected.Add(RecFrameTestData.Dump(frame));
            }

            Assert.That(useCase.FrameCount, Is.EqualTo(25));
            Assert.That(useCase.ElapsedSeconds, Is.EqualTo(25d * 0.02f).Within(1e-6));

            clock.ElapsedSeconds = 0.75d;
            useCase.StopRecording();

            Assert.That(useCase.IsRecording, Is.False);
            Assert.That(useCase.ElapsedSeconds, Is.EqualTo(0d));
            Assert.That(sink.CompleteCount, Is.EqualTo(1));
            Assert.That(sink.CompletedFrameCount, Is.EqualTo(25));
            Assert.That(sink.CompletedWallClockSeconds, Is.EqualTo(0.75d));

            byte[] file = sink.ToFile();
            Assert.That(RecFrameFormat.TryRead(file, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.HasFooter, Is.True);
            Assert.That(recording.FrameCount, Is.EqualTo(25));
            Assert.That(recording.DurationSeconds, Is.EqualTo(25d * 0.02f).Within(1e-6));
            Assert.That(recording.WallClockSeconds, Is.EqualTo(0.75d));
            Assert.That(recording.LeftEyeBonePath, Is.EqualTo("Armature/Head/LeftEye"));
            Assert.That(recording.RightEyeBonePath, Is.EqualTo("Armature/Head/RightEye"));

            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True, $"frame {i}");
                Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[i]), $"frame {i}");
            }

            Assert.That(cursor.MoveNext(), Is.False);
        }

        [Test]
        public void TakeRolloverSeconds_Default_IsOneSecondBeforeTheTakeLimit()
        {
            var useCase = new RecordingUseCase(new MemorySink());

            Assert.That(useCase.TakeRolloverSeconds, Is.EqualTo(RecFrameLimits.MaxTakeDurationSeconds - RecFrameLimits.TakeRolloverMarginSeconds));
            Assert.That(useCase.HasReachedTakeLimit, Is.False, "録画していなければ false");
        }

        [TestCase(21600d)]
        [TestCase(21599.5d)]
        [TestCase(double.NaN)]
        public void Constructor_TakeRolloverOverTheTakeLimit_Throws(double rolloverSeconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new RecordingUseCase(new MemorySink(), null, 0d, null, null, rolloverSeconds));
        }

        [Test]
        public void HasReachedTakeLimit_BecomesTrueWhenOffsetPlusRecordedLengthReachesRollover()
        {
            var useCase = new RecordingUseCase(new MemorySink(), null, 0.05d, null, null, 0.15d);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);

            Assert.That(useCase.HasReachedTakeLimit, Is.False);

            RecFrameTestData.Fill(frame, 0, 0.0625f, 1);
            useCase.OnFrameCaptured(frame);
            Assert.That(useCase.HasReachedTakeLimit, Is.False);

            RecFrameTestData.Fill(frame, 1, 0.0625f, 2);
            useCase.OnFrameCaptured(frame);
            Assert.That(useCase.HasReachedTakeLimit, Is.True);

            useCase.StopRecording();
            Assert.That(useCase.HasReachedTakeLimit, Is.False, "止めたら false");
        }

        [Test]
        public void HasReachedTakeLimit_StartOffsetAlreadyAtRollover_StaysFalse()
        {
            // 開始オフセットだけで閾値に達していると、切り替えても長さが縮まないので切り替えない（毎フレームの切り替えを防ぐ）。
            var useCase = new RecordingUseCase(new MemorySink(), null, 1d, null, null, 0.5d);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);
            RecFrameTestData.Fill(frame, 0, 0.0625f, 1);
            useCase.OnFrameCaptured(frame);

            Assert.That(useCase.HasReachedTakeLimit, Is.False);
        }

        [Test]
        public void OnFrameCaptured_UnchangedFrame_AppendsNothing()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);

            RecFrameTestData.Fill(frame, 0, 0.02f, 5);
            useCase.OnFrameCaptured(frame);
            int appendsAfterFirst = sink.AppendCount;

            RecFrameTestData.Fill(frame, 1, 0.02f, 5);
            useCase.OnFrameCaptured(frame);

            Assert.That(sink.AppendCount, Is.EqualTo(appendsAfterFirst));
            Assert.That(useCase.FrameCount, Is.EqualTo(2));
        }

        [Test]
        public void OnCaptureStopped_CompletesOnce()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink);
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            useCase.OnCaptureStopped();
            useCase.StopRecording();
            useCase.Dispose();

            Assert.That(sink.CompleteCount, Is.EqualTo(1));
        }

        [Test]
        public void OnFrameCaptured_BeforeStart_IsIgnored()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            RecFrameTestData.Fill(frame, 0, 0.02f, 1);

            useCase.OnFrameCaptured(frame);

            Assert.That(sink.AppendCount, Is.EqualTo(0));
            Assert.That(useCase.FrameCount, Is.EqualTo(0));
        }

        [Test]
        public void OnCaptureStarted_WhileRecording_WarnsAndKeepsSession()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink);
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            LogAssert.Expect(LogType.Warning, new Regex("already active"));
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            Assert.That(sink.OpenCount, Is.EqualTo(1));
        }

        [Test]
        public void StopRecording_ClockThrows_RecordsZeroWallClockAndWarns()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink, new ThrowingClock());
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), RecFrameTestData.CreateFrame());

            LogAssert.Expect(LogType.Warning, new Regex("wall clock"));
            useCase.StopRecording();

            Assert.That(sink.CompletedWallClockSeconds, Is.EqualTo(0d));
        }

        [Test]
        public void OnFrameCaptured_LayoutChangedDuringRecording_RestoresBothLayouts()
        {
            var sink = new MemorySink();
            var useCase = new RecordingUseCase(sink);
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            useCase.OnCaptureStarted(RecFrameTestData.CreateSnapshot(), frame);

            RecFrameTestData.Fill(frame, 0, 0.02f, 1);
            useCase.OnFrameCaptured(frame);
            string first = RecFrameTestData.Dump(frame);
            frame.Relayout(1, 2, 3, new[] { "x" });
            RecFrameTestData.Fill(frame, 1, 0.02f, 2);
            useCase.OnFrameCaptured(frame);
            string second = RecFrameTestData.Dump(frame);
            useCase.StopRecording();

            Assert.That(RecFrameFormat.TryRead(sink.ToFile(), out RecFrameRecording recording, out string error), Is.True, error);
            RecFrameCursor cursor = recording.CreateCursor();
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(first));
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(cursor.FrameLayoutChanged, Is.True);
            Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(second));
        }

        /// <summary>レコードをメモリに貯めて、Header と Footer を付けたファイルにできる書き出し先。</summary>
        internal sealed class MemorySink : IRecRecordSink
        {
            public readonly List<byte> Bytes = new List<byte>();
            public int OpenCount;
            public int MaxRecordBytes;
            public int AppendCount;
            public uint RecordCount;
            public int CompleteCount;
            public long CompletedFrameCount;
            public double CompletedDurationSeconds;
            public double CompletedWallClockSeconds;

            public void Open(int maxRecordBytes)
            {
                OpenCount++;
                MaxRecordBytes = maxRecordBytes;
                Bytes.Clear();
                RecordCount = 0;
            }

            public void AppendRecords(ReadOnlySpan<byte> records, int recordCount)
            {
                AppendCount++;
                Bytes.AddRange(records.ToArray());
                RecordCount += (uint)recordCount;
            }

            public void Complete(long frameCount, double durationSeconds, double wallClockSeconds)
            {
                CompleteCount++;
                CompletedFrameCount = frameCount;
                CompletedDurationSeconds = durationSeconds;
                CompletedWallClockSeconds = wallClockSeconds;
            }

            public byte[] ToFile()
            {
                var file = new List<byte>();
                var header = new byte[RecFrameFormat.HeaderSize];
                RecFrameFormat.WriteHeader(header, 0L);
                file.AddRange(header);
                file.AddRange(Bytes);
                if (CompleteCount > 0)
                {
                    var footer = new byte[RecFrameFormat.FooterRecordSize];
                    RecFrameFormat.WriteFooterRecord(footer, CompletedFrameCount, CompletedDurationSeconds, CompletedWallClockSeconds, RecordCount);
                    file.AddRange(footer);
                }

                return file.ToArray();
            }
        }

        private sealed class StubClock : IRecClock
        {
            public double ElapsedSeconds { get; set; }

            public void Reset()
            {
                ElapsedSeconds = 0d;
            }
        }

        private sealed class ThrowingClock : IRecClock
        {
            public double ElapsedSeconds => throw new InvalidOperationException("clock broken");

            public void Reset()
            {
            }
        }
    }
}
