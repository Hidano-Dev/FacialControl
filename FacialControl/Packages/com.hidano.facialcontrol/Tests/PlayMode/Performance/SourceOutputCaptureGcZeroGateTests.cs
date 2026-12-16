using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Performance
{
    /// <summary>
    /// 入力源ごとの出力の記録（HID-580）が、記録中の毎フレームでヒープ確保をしないことを固定する。
    /// </summary>
    /// <remarks>
    /// 計測は Memory カウンタ「GC Allocated In Frame」の <c>CurrentValue</c> 差分（<see cref="ManagedAllocationProbe"/>）で、
    /// 同期 [Test] の窓に閉じる。<c>GC.Alloc</c> マーカーの <c>LastValue</c> は完了済みフレームの値しか返さず、
    /// 同期テストの窓内の確保を検出できない（HID-577）。計測器が確保を検出できることは
    /// <see cref="AllocationProbe_DeliberateAllocationInWindow_IsDetected"/> で自己検証する。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class SourceOutputCaptureGcZeroGateTests : SizedTestFixture
    {
        private const int WarmupFrames = 8;
        private const int MeasurementFrames = 120;
        private const int LayerCount = 5;
        private const int SourcesPerLayer = 4;
        private const int BlendShapeCount = 200;

        private static readonly Action<FacialController> InvokeLateUpdate = CreateLateUpdateDelegate();
        private static object s_allocationSink;

        private GameObject _root;
        private Mesh _mesh;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_mesh != null) UnityEngine.Object.DestroyImmediate(_mesh);
            _root = null;
            _mesh = null;
        }

        [Test]
        public void AllocationProbe_DeliberateAllocationInWindow_IsDetected()
        {
            // 計測器の自己検証（positive control）: 窓内で意図的に確保すれば 0 にならないこと（小さな確保も含む）。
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
        public void AggregatorCapture_ManySlots_SteadyState_AllocatesZeroGC()
        {
            var profile = BuildProfile(LayerCount);
            var bindings = new List<(int, int, IInputSource)>();
            for (int l = 0; l < LayerCount; l++)
            {
                for (int s = 0; s < SourcesPerLayer; s++)
                {
                    bindings.Add((l, s, new UserWrittenSource(BlendShapeCount, 0.1f * (s + 1))));
                }
            }

            using var registry = new LayerInputSourceRegistry(profile, BlendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);
            var frame = new SourceOutputFrame(LayerCount, registry.MaxSourcesPerLayer, BlendShapeCount, ExpressionIds(profile));
            aggregator.SetSourceOutputCapture(frame, new ExpressionSuppressionState(profile));
            var output = new LayerBlender.LayerInput[LayerCount];

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(() =>
            {
                frame.BeginFrame(1f / 60f);
                aggregator.Aggregate(1f / 60f, output);
            }, iterations: MeasurementFrames, warmupIterations: WarmupFrames);

            Assert.That(frame.IsSlotPresent(LayerCount - 1, SourcesPerLayer - 1), Is.True, "fixture: 全スロットを記録している");
            Assert.That(allocated, Is.EqualTo(0L), "Aggregator の記録点は毎フレームのヒープ確保をしない");
        }

        [Test]
        public void FacialControllerCapture_SteadyState_WholeLateUpdate_AllocatesZeroGC()
        {
            FacialController controller = CreateController();
            FacialProfile profile = CreateControllerProfile();
            controller.InitializeWithProfile(profile);
            controller.Activate(profile.Expressions.Span[0]);
            var sink = new CopyingSink();
            Assert.That(controller.TryStartSourceOutputCapture(sink), Is.True);

            for (int i = 0; i < WarmupFrames; i++) InvokeLateUpdate(controller);

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => InvokeLateUpdate(controller), iterations: MeasurementFrames, warmupIterations: 0);

            Assert.That(sink.FrameCount, Is.EqualTo(WarmupFrames + MeasurementFrames), "fixture: 毎フレーム記録が届いている");
            Assert.That(sink.LastSlotValue, Is.GreaterThan(0f), "fixture: 表情の出力が記録に流れている");
            Assert.That(allocated, Is.EqualTo(0L), "記録中の LateUpdate 全体でヒープ確保をしない");
        }

        [Test]
        public void FacialControllerReplay_SteadyState_WholeLateUpdate_AllocatesZeroGCAndMatchesRecording()
        {
            // HID-582: 記録したフレームを再生する LateUpdate 全体も毎フレームのヒープ確保をしない。
            // 同じ dt で回すので、再生の出力は記録時のライブの出力とビット単位で一致する。
            FacialController controller = CreateController();
            FacialProfile profile = CreateControllerProfile();
            controller.InitializeWithProfile(profile);
            controller.Activate(profile.Expressions.Span[0]);
            var sink = new RecordingSink();
            Assert.That(controller.TryStartSourceOutputCapture(sink), Is.True);
            var liveOutputs = new List<float[]>();
            for (int i = 0; i < 12; i++)
            {
                if (i == 6)
                {
                    controller.Activate(profile.Expressions.Span[1]);
                }

                InvokeLateUpdate(controller);
                liveOutputs.Add(GetLayerUseCase(controller).BlendedOutputSpan.ToArray());
            }

            controller.StopSourceOutputCapture();
            controller.Deactivate(profile.Expressions.Span[0]);
            controller.Deactivate(profile.Expressions.Span[1]);

            var source = new LoopingFrameSource(sink.Frames);
            Assert.That(controller.TryStartSourceOutputReplay(sink.Snapshot, source), Is.True);
            Assert.That(controller.IsReplayingSourceOutput, Is.True);
            for (int i = 0; i < sink.Frames.Count; i++)
            {
                InvokeLateUpdate(controller);
                float[] replayed = GetLayerUseCase(controller).BlendedOutputSpan.ToArray();
                for (int k = 0; k < replayed.Length; k++)
                {
                    Assert.That(BitConverter.SingleToInt32Bits(replayed[k]), Is.EqualTo(BitConverter.SingleToInt32Bits(liveOutputs[i][k])),
                        $"frame {i} blend shape {k}: live {liveOutputs[i][k]} replay {replayed[k]}");
                }
            }

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => InvokeLateUpdate(controller), iterations: MeasurementFrames, warmupIterations: WarmupFrames);

            Assert.That(allocated, Is.EqualTo(0L), "再生中の LateUpdate 全体でヒープ確保をしない");

            controller.StopSourceOutputReplay();
            Assert.That(source.Stopped, Is.True);
            Assert.That(controller.IsReplayingSourceOutput, Is.False);
        }

        [Test]
        public void FacialControllerNotCapturing_SteadyState_WholeLateUpdate_AllocatesZeroGC()
        {
            FacialController controller = CreateController();
            FacialProfile profile = CreateControllerProfile();
            controller.InitializeWithProfile(profile);
            controller.Activate(profile.Expressions.Span[0]);

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => InvokeLateUpdate(controller), iterations: MeasurementFrames, warmupIterations: WarmupFrames);

            Assert.That(allocated, Is.EqualTo(0L), "REC 不使用時の LateUpdate もヒープ確保をしない");
        }

        [Test]
        public void GazeCapture_SteadyState_AllocatesZeroGC()
        {
            _root = new GameObject("SourceOutputCaptureGcZeroGateTestsGaze");
            new GameObject("LeftEye").transform.SetParent(_root.transform, false);
            new GameObject("RightEye").transform.SetParent(_root.transform, false);
            var channel = new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "LeftEye",
                rightEyeBonePath = "RightEye",
            };
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "blink", amount = 0.3f });
            var source = new FixedGazeSource();
            var frame = new SourceOutputFrame(1, 1, 1, new[] { "blink" });

            using var provider = new GazeBonePoseProvider(
                new GazeEyeBoneResolver(_root.transform, null, null, null),
                new[] { new GazeBoneBinding(channel, source, source) },
                new HalfWeight());
            provider.SetSourceOutputCapture(frame);

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(() =>
            {
                frame.BeginFrame(1f / 60f);
                provider.Apply();
            }, iterations: MeasurementFrames, warmupIterations: WarmupFrames);

            Assert.That(frame.IsGazeValid(0), Is.True, "fixture: 目線を記録している");
            Assert.That(allocated, Is.EqualTo(0L), "目線の記録は毎フレームのヒープ確保をしない");
        }

        private FacialController CreateController()
        {
            _root = new GameObject("SourceOutputCaptureGcZeroGateTestsHost");
            _root.AddComponent<Animator>();
            var meshObject = new GameObject("FaceMesh");
            meshObject.transform.SetParent(_root.transform, false);
            var renderer = meshObject.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh();
            _mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            _mesh.triangles = new[] { 0, 1, 2 };
            _mesh.AddBlendShapeFrame("smile", 100f, new Vector3[3], null, null);
            _mesh.AddBlendShapeFrame("blink", 100f, new Vector3[3], null, null);
            renderer.sharedMesh = _mesh;
            return _root.AddComponent<FacialController>();
        }

        private static FacialProfile CreateControllerProfile()
        {
            return new FacialProfile(
                "1.0.0",
                new[]
                {
                    new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                    new LayerDefinition("eye", 1, ExclusionMode.LastWins),
                },
                new[]
                {
                    new Expression("expr-happy", "Happy", "emotion", 0.05f, TransitionCurve.Linear,
                        new[] { new BlendShapeMapping("smile", 1.0f) },
                        suppressedExpressionIds: new[] { "expr-blink" }),
                    new Expression("expr-blink", "Blink", "eye", 0.05f, TransitionCurve.Linear,
                        new[] { new BlendShapeMapping("blink", 1.0f) }),
                });
        }

        private static FacialProfile BuildProfile(int layerCount)
        {
            var layers = new LayerDefinition[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                layers[i] = new LayerDefinition($"layer{i}", i, ExclusionMode.LastWins);
            }
            var expressions = new[]
            {
                new Expression("a", "a", "layer0"),
                new Expression("b", "b", "layer1"),
            };
            return new FacialProfile("1.0", layers, expressions);
        }

        private static string[] ExpressionIds(FacialProfile profile)
        {
            var span = profile.Expressions.Span;
            var ids = new string[span.Length];
            for (int i = 0; i < ids.Length; i++) ids[i] = span[i].Id;
            return ids;
        }

        /// <summary>REC を知らない、利用者が書いた想定の入力源。</summary>
        private sealed class UserWrittenSource : IInputSource
        {
            private readonly float _value;

            public UserWrittenSource(int blendShapeCount, float value)
            {
                BlendShapeCount = blendShapeCount;
                ContributeMask = new BitArray(blendShapeCount, true);
                _value = value;
            }

            public string Id => "user";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }
            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                output.Fill(_value);
                return true;
            }
        }

        /// <summary>REC の記録側を模した sink。記録を事前確保の配列へ写し、確保をしない。</summary>
        private sealed class CopyingSink : ISourceOutputFrameSink
        {
            private float[] _values = new float[16];
            public int FrameCount;
            public float LastSlotValue;

            public void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame) { }

            public void OnFrameCaptured(SourceOutputFrame frame)
            {
                FrameCount++;
                if (!frame.IsSlotPresent(0, 0))
                {
                    return;
                }

                ReadOnlySpan<float> values = frame.GetSlotValues(0, 0);
                values.CopyTo(_values);
                LastSlotValue = _values[0];
            }

            public void OnCaptureStopped() { }
        }

        /// <summary>記録を全フレーム複製して持つ sink（再生の検証用。確保は記録中だけ）。</summary>
        private sealed class RecordingSink : ISourceOutputFrameSink
        {
            public readonly List<SourceOutputFrame> Frames = new List<SourceOutputFrame>();
            public DownstreamConfigSnapshot Snapshot;

            public void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame)
            {
                Snapshot = snapshot;
            }

            public void OnFrameCaptured(SourceOutputFrame frame)
            {
                var copy = new SourceOutputFrame(0, 0, 0, null);
                copy.CopyFrom(frame);
                Frames.Add(copy);
            }

            public void OnCaptureStopped() { }
        }

        /// <summary>記録のフレームを順に（最後まで行ったら先頭から）返す再生の口。確保をしない。</summary>
        private sealed class LoopingFrameSource : ISourceOutputFrameSource
        {
            private readonly List<SourceOutputFrame> _frames;
            private int _next;
            public bool Stopped;

            public LoopingFrameSource(List<SourceOutputFrame> frames)
            {
                _frames = frames;
            }

            public SourceOutputFrame AdvanceFrame(float deltaTime)
            {
                SourceOutputFrame frame = _frames[_next];
                _next = (_next + 1) % _frames.Count;
                return frame;
            }

            public void OnReplayStopped()
            {
                Stopped = true;
            }
        }

        private static Hidano.FacialControl.Application.UseCases.LayerUseCase GetLayerUseCase(FacialController controller)
        {
            FieldInfo field = typeof(FacialController).GetField("_layerUseCase", BindingFlags.Instance | BindingFlags.NonPublic);
            return (Hidano.FacialControl.Application.UseCases.LayerUseCase)field.GetValue(controller);
        }

        private sealed class HalfWeight : IExpressionWeightSource
        {
            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = 0.5f;
                return true;
            }
        }

        private sealed class FixedGazeSource : IAnalogInputSource
        {
            public string Id => "test:gaze";
            public bool IsValid => true;
            public int AxisCount => 2;
            public void Tick(float deltaTime) { }
            public bool TryReadScalar(out float value) { value = 0.3f; return true; }
            public bool TryReadVector2(out float x, out float y) { x = 0.3f; y = -0.1f; return true; }
            public bool TryReadAxes(Span<float> output)
            {
                if (output.Length > 0) output[0] = 0.3f;
                if (output.Length > 1) output[1] = -0.1f;
                return true;
            }
        }

        private static Action<FacialController> CreateLateUpdateDelegate()
        {
            MethodInfo lateUpdate = typeof(FacialController).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            return (Action<FacialController>)Delegate.CreateDelegate(typeof(Action<FacialController>), lateUpdate);
        }
    }
}
