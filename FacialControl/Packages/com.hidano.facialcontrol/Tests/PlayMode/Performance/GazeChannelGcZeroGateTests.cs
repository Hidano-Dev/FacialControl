using System;
using System.Collections;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;
using UnityEngine;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Performance
{
    /// <summary>
    /// 目線の snapshot / ボーン適用の毎フレーム経路が GC 確保しないことを固定する。
    /// </summary>
    /// <remarks>
    /// 計測は「GC Allocated In Frame」の <c>CurrentValue</c> 差分（<see cref="ManagedAllocationProbe"/>）。
    /// 旧実装の <c>GC.Alloc</c> マーカーの <c>LastValue</c> は完了済みフレームの値しか返さず、
    /// 同期 [Test] の窓内の確保を検出できなかった（HID-577）。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public sealed class GazeChannelGcZeroGateTests : SizedTestFixture
    {
        private const int WarmupFrames = 8;
        private const int MeasurementFrames = 100;
        private static object s_allocationSink;
        private GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            _root = null;
        }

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
        public void GazeSnapshotAndBoneApply_100Frames_AreGcZero()
        {
            _root = new GameObject("GazeChannelGcZeroGateTestsRoot");
            var left = new GameObject("LeftEye").transform;
            left.SetParent(_root.transform, false);
            var right = new GameObject("RightEye").transform;
            right.SetParent(_root.transform, false);
            var source = new FixedGazeSource(0.35f, -0.2f);
            var channel = new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "LeftEye",
                rightEyeBonePath = "RightEye"
            };

            using (var provider = new GazeBonePoseProvider(
                new GazeEyeBoneResolver(_root.transform, null, null, null),
                new[] { new GazeBoneBinding(channel, source, source) }))
            {
                for (int i = 0; i < WarmupFrames; i++) provider.Apply();
                Assert.That(Quaternion.Angle(Quaternion.identity, left.localRotation), Is.GreaterThan(0.1f));
                Assert.That(Quaternion.Angle(Quaternion.identity, right.localRotation), Is.GreaterThan(0.1f));

                long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                    provider.Apply, iterations: MeasurementFrames, warmupIterations: 1);
                Assert.That(allocated, Is.EqualTo(0L),
                    "gaze snapshot/bone apply steady-state path must allocate zero GC bytes");
            }
        }

        [Test]
        public void GazeBoneApplyWithExpressionBias_100Frames_AreGcZero()
        {
            _root = new GameObject("GazeChannelGcZeroGateTestsRoot");
            var left = new GameObject("LeftEye").transform;
            left.SetParent(_root.transform, false);
            var right = new GameObject("RightEye").transform;
            right.SetParent(_root.transform, false);
            var source = new FixedGazeSource(0.35f, 0f);
            var channel = new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "LeftEye",
                rightEyeBonePath = "RightEye"
            };
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "blink", amount = 0.3f });
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "smile", amount = 0.1f });

            using (var provider = new GazeBonePoseProvider(
                new GazeEyeBoneResolver(_root.transform, null, null, null),
                new[] { new GazeBoneBinding(channel, source, source) },
                new FixedWeights()))
            {
                for (int i = 0; i < WarmupFrames; i++) provider.Apply();

                long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                    provider.Apply, iterations: MeasurementFrames, warmupIterations: 1);
                Assert.That(allocated, Is.EqualTo(0L),
                    "gaze bias on the bone apply path must allocate zero GC bytes");
            }
        }

        private sealed class FixedWeights : IExpressionWeightSource
        {
            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = 0.5f;
                return true;
            }
        }

        private sealed class FixedGazeSource : IAnalogInputSource
        {
            private readonly float _x;
            private readonly float _y;
            public FixedGazeSource(float x, float y) { Id = "test:gaze"; _x = x; _y = y; }
            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public bool IsValid => true;
            public int AxisCount => 2;
            public void Tick(float deltaTime) { }
            public bool TryReadScalar(out float value) { value = _x; return true; }
            public bool TryReadVector2(out float x, out float y) { x = _x; y = _y; return true; }
            public bool TryReadAxes(Span<float> output)
            {
                if (output.Length > 0) output[0] = _x;
                if (output.Length > 1) output[1] = _y;
                return output.Length >= 2;
            }
        }
    }
}
