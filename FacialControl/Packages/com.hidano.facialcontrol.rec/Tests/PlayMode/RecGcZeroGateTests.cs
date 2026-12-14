using System;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.PlayMode
{
    /// <summary>
    /// REC の録画・再生・観測バスの毎フレーム経路が GC 確保しないことを固定する。
    /// </summary>
    /// <remarks>
    /// 計測は「GC Allocated In Frame」の <c>CurrentValue</c> 差分（<see cref="ManagedAllocationProbe"/>）。
    /// 旧実装の <c>GC.Alloc</c> マーカーの <c>LastValue</c> は完了済みフレームの値しか返さず、
    /// 同期 [Test] の窓内の確保を検出できなかった（HID-577）。
    /// 計測器が確保を検出できることは <see cref="AllocationProbe_DeliberateAllocationInWindow_IsDetected"/> で自己検証する。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class RecGcZeroGateTests : SizedTestFixture
    {
        private const int WarmupFrames = 8;
        private const int MeasurementFrames = 120;
        private const float DeltaTime = 1f / 60f;
        private const int LargeBlendShapeCount = 300;
        private static object s_allocationSink;

        [Test]
        public void AllocationProbe_DeliberateAllocationInWindow_IsDetected()
        {
            long large = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => s_allocationSink = new byte[256], iterations: MeasurementFrames, warmupIterations: 0);
            long small = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => s_allocationSink = new object(), iterations: 1, warmupIterations: 0);
            s_allocationSink = null;

            Assert.That(large, Is.GreaterThanOrEqualTo(256L * MeasurementFrames),
                "計測器が窓内の確保を検出できない（空振りの 0 ゲートになっている）。");
            Assert.That(small, Is.GreaterThan(0L), "1 オブジェクトの小さな確保も検出できること");
        }

        [Test]
        public void RecordingUseCase_WithStreamWriter_SteadyState_AfterWarmup_AllocatesZeroGC()
        {
            // 記録点から書き出しスレッドのファイル書き込みまで（HID-581）。計測器は全スレッドの確保を数えるので、
            // 書き出しスレッドの定常状態も 0 であることを含めて固定する。
            string directory = Path.Combine(Path.GetTempPath(), "FacialControlRecGcZeroGate", Guid.NewGuid().ToString("N"));
            string filePath = Path.Combine(directory, "gc.fcrec");
            try
            {
                using var writer = new RecStreamWriter(filePath, CreateFileStream, null);
                using var useCase = new RecordingUseCase(writer, new ManualRecClock());
                var buffers = new FrameBuffers(LargeBlendShapeCount);
                SourceOutputFrame frame = CreateSourceOutputFrame(LargeBlendShapeCount);
                useCase.OnCaptureStarted(CreateSnapshot(), frame);

                for (int i = 0; i < WarmupFrames; i++)
                {
                    CaptureChangingFrame(frame, buffers, i);
                    useCase.OnFrameCaptured(frame);
                }

                // ファイルのオープンと Session のレコードの書き出し（確保を伴う）を計測窓の外で済ませる。
                WaitUntil(() => writer.OutputFilePath != null && writer.IsDrained, "writer never drained the warmup records");

                int measured = 0;
                long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                    () =>
                    {
                        CaptureChangingFrame(frame, buffers, WarmupFrames + measured);
                        useCase.OnFrameCaptured(frame);
                        measured++;
                    },
                    iterations: MeasurementFrames,
                    warmupIterations: 1);

                // 書き出しスレッドが計測中のレコードを書き終えるまで待ってから、確保が 0 だったかを見る
                // （待つ間の確保は計測に入らないが、書き出しは計測窓と重なって走っている）。
                WaitUntil(() => writer.IsDrained, "writer never drained the measured records");

                Assert.That(writer.QueueGrowthCount, Is.EqualTo(0), "キューが足りずにセグメントを足した（確保した）");
                Assert.That(allocated, Is.EqualTo(0L),
                    "RecordingUseCase + RecStreamWriter steady-state path must not allocate GC.");

                useCase.StopRecording();
                Assert.That(writer.HasOutputFailed, Is.False);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, true);
                }
            }
        }

        [Test]
        public void RecordingUseCase_UnchangedFrames_AfterWarmup_AllocatesZeroGC()
        {
            var sink = new NullRecRecordSink();
            using var useCase = new RecordingUseCase(sink, new ManualRecClock());
            var buffers = new FrameBuffers(LargeBlendShapeCount);
            SourceOutputFrame frame = CreateSourceOutputFrame(LargeBlendShapeCount);
            useCase.OnCaptureStarted(CreateSnapshot(), frame);

            for (int i = 0; i < WarmupFrames; i++)
            {
                CaptureChangingFrame(frame, buffers, 0);
                useCase.OnFrameCaptured(frame);
            }

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    CaptureChangingFrame(frame, buffers, 0);
                    useCase.OnFrameCaptured(frame);
                },
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allocated, Is.EqualTo(0L),
                "RecordingUseCase must not allocate GC for unchanged frames.");

            useCase.StopRecording();
        }

        [Test]
        public void RecFrameCursor_MoveNext_SteadyState_AllocatesZeroGC()
        {
            // 記録したファイルをフレームごとに戻す読み出し（HID-582 の再生が毎フレーム呼ぶ）。
            var sink = new MemoryRecRecordSink();
            var useCase = new RecordingUseCase(sink, new ManualRecClock());
            var buffers = new FrameBuffers(LargeBlendShapeCount);
            SourceOutputFrame frame = CreateSourceOutputFrame(LargeBlendShapeCount);
            int frameCount = WarmupFrames + MeasurementFrames + 2;
            useCase.OnCaptureStarted(CreateSnapshot(), frame);
            for (int i = 0; i < frameCount; i++)
            {
                CaptureChangingFrame(frame, buffers, i);
                useCase.OnFrameCaptured(frame);
            }

            useCase.StopRecording();
            Assert.That(RecFrameFormat.TryRead(sink.ToFile(), out RecFrameRecording recording, out string error), Is.True, error);

            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < WarmupFrames; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True);
            }

            bool allMoved = true;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => allMoved &= cursor.MoveNext(),
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allMoved, Is.True);
            Assert.That(allocated, Is.EqualTo(0L), "RecFrameCursor.MoveNext steady state must not allocate GC.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RecFramePlayer_AdvanceFrame_SteadyState_AllocatesZeroGC(bool interpolate)
        {
            // v2 の再生（HID-582）が毎フレーム呼ぶ、記録のフレームの選択（と補間）。
            var sink = new MemoryRecRecordSink();
            var useCase = new RecordingUseCase(sink, new ManualRecClock());
            var buffers = new FrameBuffers(LargeBlendShapeCount);
            SourceOutputFrame frame = CreateSourceOutputFrame(LargeBlendShapeCount);
            int frameCount = (WarmupFrames + MeasurementFrames + 2) * 2;
            useCase.OnCaptureStarted(CreateSnapshot(), frame);
            for (int i = 0; i < frameCount; i++)
            {
                CaptureChangingFrame(frame, buffers, i);
                useCase.OnFrameCaptured(frame);
            }

            useCase.StopRecording();
            Assert.That(RecFrameFormat.TryRead(sink.ToFile(), out RecFrameRecording recording, out string error), Is.True, error);

            var player = new RecFramePlayer(recording, interpolate: interpolate);
            // 補間を通すため、記録の dt の半分ずつ進める。
            const float playbackDeltaTime = DeltaTime * 0.5f;
            for (int i = 0; i < WarmupFrames; i++)
            {
                Assert.That(player.AdvanceFrame(playbackDeltaTime), Is.Not.Null);
            }

            bool allFrames = true;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => allFrames &= player.AdvanceFrame(playbackDeltaTime) != null,
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allFrames, Is.True);
            Assert.That(player.IsCompleted, Is.False, "fixture: 計測中は記録の途中を再生している");
            Assert.That(allocated, Is.EqualTo(0L), "RecFramePlayer.AdvanceFrame steady state must not allocate GC.");
        }

        [Test]
        public void PlaybackUseCase_SteadyState_AfterWarmup_AllocatesZeroGC()
        {
            var triggerPort = new NullTriggerInjectionPort();
            var analogPort = new NullAnalogInjectionPort();
            var useCase = new PlaybackUseCase(triggerPort, analogPort);
            RecTimeline timeline = CreatePlaybackTimeline(WarmupFrames + MeasurementFrames + 1);

            useCase.Load(timeline, CreateProfile());
            Assert.That(useCase.StartPlayback(), Is.True);

            for (int i = 0; i < WarmupFrames; i++)
            {
                useCase.Tick(DeltaTime);
            }

            int measured = 0;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    useCase.Tick(DeltaTime);
                    measured++;
                },
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allocated, Is.EqualTo(0L),
                "PlaybackUseCase steady-state Tick path must not allocate GC.");
        }

        [Test]
        public void PlaybackUseCase_LargeValueProviderSteadyState_AfterWarmup_AllocatesZeroGC()
        {
            var triggerPort = new NullTriggerInjectionPort();
            var expressionPort = new NullExpressionInjectionPort();
            var analogPort = new NullAnalogInjectionPort();
            var valueProviderPort = new NullValueProviderInjectionPort();
            var useCase = new PlaybackUseCase(triggerPort, expressionPort, analogPort, valueProviderPort);
            RecTimeline timeline = CreateLargeValueProviderPlaybackTimeline(WarmupFrames + MeasurementFrames + 1);

            useCase.Load(timeline, CreateProfile());
            Assert.That(useCase.StartPlayback(), Is.True);

            for (int i = 0; i < WarmupFrames; i++)
            {
                useCase.Tick(DeltaTime);
            }

            int measured = 0;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    useCase.Tick(DeltaTime);
                    measured++;
                },
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allocated, Is.EqualTo(0L),
                "PlaybackUseCase large value-provider steady-state Tick path must not allocate GC.");
        }

        [Test]
        public void PlaybackUseCase_WeightSteadyState_AfterWarmup_AllocatesZeroGC()
        {
            var weightPort = new NullWeightInjectionPort();
            var triggerPort = new NullTriggerInjectionPort();
            var expressionPort = new NullExpressionInjectionPort();
            var analogPort = new NullAnalogInjectionPort();
            var valueProviderPort = new NullValueProviderInjectionPort();
            var useCase = new PlaybackUseCase(
                weightPort,
                triggerPort,
                expressionPort,
                analogPort,
                valueProviderPort);
            RecTimeline timeline = CreateWeightPlaybackTimeline(WarmupFrames + MeasurementFrames + 1);

            useCase.Load(timeline, CreateProfile());
            Assert.That(useCase.StartPlayback(), Is.True);

            for (int i = 0; i < WarmupFrames; i++)
            {
                useCase.Tick(DeltaTime);
            }

            int measured = 0;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    useCase.Tick(DeltaTime);
                    measured++;
                },
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allocated, Is.EqualTo(0L),
                "PlaybackUseCase weight steady-state Tick path must not allocate GC.");
        }

        [Test]
        public void FacialInputObservationBus_WithoutObservers_PublishHotPath_AllocatesZeroGC()
        {
            var bus = new FacialInputObservationBus();
            float[] axes = { 0.1f, -0.2f };

            for (int i = 0; i < WarmupFrames; i++)
            {
                bus.OnTriggerOn("input:trigger", "smile");
                bus.OnTriggerOff("input:trigger", "smile");
                bus.PublishAnalogSample("input:gaze", axes);
            }

            int measured = 0;
            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () =>
                {
                    bus.OnTriggerOn("input:trigger", "smile");
                    bus.OnTriggerOff("input:trigger", "smile");
                    bus.PublishAnalogSample("input:gaze", axes);
                    measured++;
                },
                iterations: MeasurementFrames,
                warmupIterations: 1);

            Assert.That(allocated, Is.EqualTo(0L),
                "FacialInputObservationBus publish hot path must stay zero-alloc when no observers are attached.");
        }

        private static readonly string[] ExpressionIds = { "smile", "angry", "blink" };
        private const int Layers = 3;
        private const int SlotsPerLayer = 4;

        private static SourceOutputFrame CreateSourceOutputFrame(int blendShapeCount)
        {
            var frame = new SourceOutputFrame(Layers, SlotsPerLayer, blendShapeCount, ExpressionIds);
            frame.SetGazeLayout(new[] { "gaze", "gaze" }, new[] { true, false });
            frame.EnsureStateSourceCapacity(1);
            return frame;
        }

        private static DownstreamConfigSnapshot CreateSnapshot()
        {
            return new DownstreamConfigSnapshot(
                null,
                null,
                new[]
                {
                    new LayerConfigSnapshot("emotion", 0, ExclusionMode.LastWins),
                    new LayerConfigSnapshot("lipsync", 1, ExclusionMode.Blend),
                    new LayerConfigSnapshot("eye", 2, ExclusionMode.Blend),
                },
                new[]
                {
                    new ExpressionConfigSnapshot("smile", "emotion", LayerOverrideMask.None, null),
                    new ExpressionConfigSnapshot("angry", "emotion", LayerOverrideMask.None, null),
                    new ExpressionConfigSnapshot("blink", "eye", LayerOverrideMask.None, null),
                },
                null);
        }

        /// <summary>記録点と同じく毎フレーム全スロットを埋める。値は <paramref name="step"/> ごとに変わる（確保しない）。</summary>
        private static void CaptureChangingFrame(SourceOutputFrame frame, FrameBuffers buffers, int step)
        {
            frame.BeginFrame(DeltaTime);
            for (int k = 0; k < buffers.Values.Length; k++)
            {
                buffers.Values[k] = ((k + step) % 100) / 100f;
                buffers.Mask[k] = ((k + step) & 3) != 0;
            }

            buffers.Handled[0] = true;
            buffers.Weights[0] = (step % 10) / 10f;
            buffers.Suppressed[0] = buffers.Weights[0];
            buffers.Active[0] = step % ExpressionIds.Length;

            for (int l = 0; l < Layers; l++)
            {
                frame.SetLayerState(l, 1f - (step % 7) / 10f, true);
                for (int s = 0; s < SlotsPerLayer; s++)
                {
                    frame.RestoreSlot(l, s, SlotIds[s], s == 0 ? InputSourceType.ExpressionTrigger : InputSourceType.ValueProvider,
                        true, buffers.Values, buffers.Mask, s == 1, buffers.Values);
                    frame.RestoreSlotExpressionWeights(l, s, s == 0, buffers.Handled, buffers.Weights, buffers.Suppressed);
                    frame.RestoreSlotActiveExpressions(l, s, s == 0 ? buffers.Active : ReadOnlySpan<int>.Empty);
                }
            }

            frame.RestoreSystem1Activated(buffers.Active);
            frame.RestoreStateSource(0, buffers.Handled, buffers.Weights, buffers.Active);
            frame.SetStateSourceCount(1);
            frame.CaptureGaze(0, true, (step % 20) / 20f, -0.25f);
            frame.CaptureGaze(1, true, -(step % 20) / 20f, -0.25f);
        }

        private static readonly string[] SlotIds = { "expression", "ifm", "lipsync", "osc" };

        private sealed class FrameBuffers
        {
            public readonly float[] Values;
            public readonly bool[] Mask;
            public readonly bool[] Handled = new bool[3];
            public readonly float[] Weights = new float[3];
            public readonly float[] Suppressed = new float[3];
            public readonly int[] Active = new int[1];

            public FrameBuffers(int blendShapeCount)
            {
                Values = new float[blendShapeCount];
                Mask = new bool[blendShapeCount];
            }
        }

        private static void WaitUntil(Func<bool> condition, string message)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (stopwatch.ElapsedMilliseconds > 5000)
                {
                    Assert.Fail(message);
                }

                System.Threading.Thread.Sleep(1);
            }
        }

        private static Stream CreateFileStream(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }

        private static RecTimeline CreatePlaybackTimeline(int frameCount)
        {
            var events = new RecEvent[frameCount];
            var analogAxes = new IReadOnlyList<float>[frameCount];
            for (int i = 0; i < frameCount; i++)
            {
                events[i] = RecEvent.CreateAnalogSample((i + 1) * DeltaTime, 0, 2);
                analogAxes[i] = new[] { 0.25f, -0.5f };
            }

            return new RecTimeline(
                RecBaselineState.Empty,
                events,
                new[] { "input:gaze" },
                Array.Empty<string>(),
                (frameCount + 1) * DeltaTime,
                analogAxes);
        }

        private static RecTimeline CreateLargeValueProviderPlaybackTimeline(int frameCount)
        {
            var events = new RecEvent[frameCount];
            var valuesByEvent = new IReadOnlyList<float>[frameCount];
            var masksByEvent = new IReadOnlyList<byte>[frameCount];
            byte[] mask = CreateMaskBytes();
            for (int i = 0; i < frameCount; i++)
            {
                events[i] = RecEvent.CreateValueProviderSample(
                    (i + 1) * DeltaTime,
                    0,
                    RecValueProviderFlags.IsValid
                        | RecValueProviderFlags.HasMask
                        | RecValueProviderFlags.HasValues,
                    LargeBlendShapeCount,
                    (ushort)mask.Length);
                valuesByEvent[i] = CreateLargeValues();
                masksByEvent[i] = mask;
            }

            return new RecTimeline(
                new RecBaselineState(
                    null,
                    null,
                    new[]
                    {
                        new RecBaselineState.ValueProviderEntry(
                            "input:vector",
                            true,
                            mask,
                            CreateLargeValues()),
                    },
                    null),
                events,
                new[] { "input:vector" },
                Array.Empty<string>(),
                (frameCount + 1) * DeltaTime,
                valuesByEvent,
                masksByEvent);
        }

        private static RecTimeline CreateWeightPlaybackTimeline(int frameCount)
        {
            // 1 フレームにつき 2 レイヤーの weight を変化させる。
            var events = new RecEvent[frameCount * 2];
            var weightsByEvent = new IReadOnlyList<float>[events.Length];
            for (int i = 0; i < frameCount; i++)
            {
                double timestamp = (i + 1) * DeltaTime;
                float weight = (i % 100) / 100f;
                int eventIndex = i * 2;
                events[eventIndex] = RecEvent.CreateLayerWeightSample(timestamp, 0);
                events[eventIndex + 1] = RecEvent.CreateLayerWeightSample(timestamp, 1);
                weightsByEvent[eventIndex] = new[] { weight };
                weightsByEvent[eventIndex + 1] = new[] { 1f - weight };
            }

            return new RecTimeline(
                new RecBaselineState(
                    null,
                    null,
                    null,
                    null,
                    new[] { new Hidano.FacialControl.Domain.Models.LayerWeightEntry("layer", 1f) }),
                events,
                new[] { "input:source" },
                Array.Empty<string>(),
                new[] { "layer", "layer2" },
                (frameCount + 1) * DeltaTime,
                weightsByEvent);
        }

        private static float[] CreateLargeValues()
        {
            var values = new float[LargeBlendShapeCount];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = i / (float)LargeBlendShapeCount;
            }

            return values;
        }

        private static byte[] CreateMaskBytes()
        {
            var mask = new byte[(LargeBlendShapeCount + 7) / 8];
            for (int i = 0; i < LargeBlendShapeCount; i++)
            {
                mask[i >> 3] |= (byte)(1 << (i & 7));
            }

            return mask;
        }

        private static Hidano.FacialControl.Domain.Models.FacialProfile CreateProfile()
        {
            return new Hidano.FacialControl.Domain.Models.FacialProfile(
                "1.0.0",
                Array.Empty<Hidano.FacialControl.Domain.Models.LayerDefinition>(),
                Array.Empty<Hidano.FacialControl.Domain.Models.Expression>());
        }

        private sealed class ManualRecClock : IRecClock
        {
            public double ElapsedSeconds { get; private set; }

            public void Reset()
            {
                ElapsedSeconds = 0d;
            }

            public void SetElapsedSeconds(double elapsedSeconds)
            {
                ElapsedSeconds = elapsedSeconds;
            }
        }

        private sealed class NullRecRecordSink : IRecRecordSink
        {
            public void Open(int maxRecordBytes)
            {
            }

            public void AppendRecords(ReadOnlySpan<byte> records, int recordCount)
            {
            }

            public void Complete(long frameCount, double durationSeconds, double wallClockSeconds)
            {
            }
        }

        private sealed class MemoryRecRecordSink : IRecRecordSink
        {
            private readonly List<byte> _bytes = new List<byte>();
            private uint _recordCount;
            private long _frameCount;
            private double _duration;

            public void Open(int maxRecordBytes)
            {
                _bytes.Clear();
                _recordCount = 0;
            }

            public void AppendRecords(ReadOnlySpan<byte> records, int recordCount)
            {
                _bytes.AddRange(records.ToArray());
                _recordCount += (uint)recordCount;
            }

            public void Complete(long frameCount, double durationSeconds, double wallClockSeconds)
            {
                _frameCount = frameCount;
                _duration = durationSeconds;
            }

            public byte[] ToFile()
            {
                var file = new List<byte>();
                var header = new byte[RecFrameFormat.HeaderSize];
                RecFrameFormat.WriteHeader(header, 0L);
                file.AddRange(header);
                file.AddRange(_bytes);
                var footer = new byte[RecFrameFormat.FooterRecordSize];
                RecFrameFormat.WriteFooterRecord(footer, _frameCount, _duration, 0d, _recordCount);
                file.AddRange(footer);
                return file.ToArray();
            }
        }

        private sealed class NullTriggerInjectionPort : ITriggerInjectionPort
        {
            public bool CanBeginInjection(out string reason)
            {
                reason = string.Empty;
                return true;
            }

            public bool TryBeginInjection(RecBaselineState baseline)
            {
                return true;
            }

            public void InjectTriggerOn(string sourceId, string expressionId)
            {
            }

            public void InjectTriggerOff(string sourceId, string expressionId)
            {
            }

            public void EndInjection()
            {
            }
        }

        private sealed class NullExpressionInjectionPort : IExpressionInjectionPort
        {
            public bool CanBeginInjection(out string reason)
            {
                reason = string.Empty;
                return true;
            }

            public bool TryBeginInjection(RecBaselineState baseline)
            {
                return true;
            }

            public void InjectActivate(string expressionId)
            {
            }

            public void InjectDeactivate(string expressionId)
            {
            }

            public void EndInjection()
            {
            }
        }

        private sealed class NullAnalogInjectionPort : IAnalogInjectionPort
        {
            public bool CanBeginInjection(out string reason)
            {
                reason = string.Empty;
                return true;
            }

            public bool TryBeginInjection(RecBaselineState baseline)
            {
                return true;
            }

            public void InjectAnalogSample(string sourceId, ReadOnlySpan<float> axes)
            {
            }

            public void EndInjection()
            {
            }
        }

        private sealed class NullWeightInjectionPort : IWeightInjectionPort
        {
            public bool CanBeginInjection(out string reason)
            {
                reason = string.Empty;
                return true;
            }

            public bool TryBeginInjection(RecBaselineState baseline)
            {
                return true;
            }

            public void InjectLayerWeight(string layerName, float weight)
            {
            }

            public void EndInjection()
            {
            }
        }

        private sealed class NullValueProviderInjectionPort : IValueProviderInjectionPort
        {
            public bool CanBeginInjection(out string reason)
            {
                reason = string.Empty;
                return true;
            }

            public bool TryBeginInjection(RecBaselineState baseline)
            {
                return true;
            }

            public void InjectValueProviderState(string sourceId, bool isValid, ReadOnlySpan<byte> maskBytes, ReadOnlySpan<float> values)
            {
            }

            public void EndInjection()
            {
            }
        }
    }
}
