using System;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Adapters.Bone
{
    /// <summary>
    /// <see cref="GazeBonePoseProvider"/> が、記録した目線の入力と記録の開始時の設定から目の回転を計算し直すこと（HID-582）。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class GazeBonePoseProviderReplayTests : SizedTestFixture
    {
        private GameObject _recordRoot;
        private GameObject _replayRoot;

        [TearDown]
        public void TearDown()
        {
            if (_recordRoot != null) UnityEngine.Object.DestroyImmediate(_recordRoot);
            if (_replayRoot != null) UnityEngine.Object.DestroyImmediate(_replayRoot);
            _recordRoot = null;
            _replayRoot = null;
        }

        [Test]
        public void Apply_Replaying_ReproducesRecordedRotationsWithSnapshotAnglesAndBias()
        {
            var recordSource = new SettableGazeSource { X = 0.4f, Y = 0.1f };
            GazeChannel recordChannel = CreateChannel(outer: 20f, inner: 15f, up: 10f, down: 12f);
            recordChannel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "blink", amount = 0.5f });
            var weights = new SettableWeight { Weight = 0.6f };
            var frame = new SourceOutputFrame(1, 1, 1, new[] { "blink" });
            var snapshot = new DownstreamConfigSnapshot(null, null, null, null, new[]
            {
                new GazeChannelConfigSnapshot(
                    recordChannel.id, 10f, 12f, 20f, 15f, new[] { new GazeBiasConfigSnapshot("blink", GazeExpressionBias.ToInputAmount(0.5f)) }),
            });

            // 再生側: 入力源の値も角度もバイアスも違うが、記録の xy と記録の開始時の設定で動く。
            var replaySource = new SettableGazeSource { X = -0.9f, Y = 0.9f };
            GazeChannel replayChannel = CreateChannel(outer: 40f, inner: 40f, up: 40f, down: 40f);

            using var recorder = CreateProvider(ref _recordRoot, "Record", recordChannel, recordSource, weights);
            using var player = CreateProvider(ref _replayRoot, "Replay", replayChannel, replaySource, weights);
            recorder.SetSourceOutputCapture(frame);
            player.SetReplay(frame, snapshot);
            Assert.That(player.IsReplaying, Is.True);

            float[][] inputs = { new[] { 0.4f, 0.1f }, new[] { -0.7f, -0.3f }, new[] { 0f, 0.9f } };
            foreach (float[] xy in inputs)
            {
                recordSource.X = xy[0];
                recordSource.Y = xy[1];
                frame.BeginFrame(0.016f);
                recorder.Apply();
                player.Apply();

                AssertSameRotation(_recordRoot.transform.Find("LeftEye"), _replayRoot.transform.Find("LeftEye"));
                AssertSameRotation(_recordRoot.transform.Find("RightEye"), _replayRoot.transform.Find("RightEye"));
            }
        }

        [Test]
        public void Apply_ReplayingInvalidatedInput_ReturnsToRestLikeLive()
        {
            // HID-578: 目線の入力の無効化も再生する（最後の値で保たない）。
            var recordSource = new SettableGazeSource { X = 0.4f, Y = 0.1f };
            var frame = new SourceOutputFrame(1, 1, 1, Array.Empty<string>());
            var snapshot = new DownstreamConfigSnapshot(null, null, null, null, new[]
            {
                new GazeChannelConfigSnapshot(GazeSourceIdConvention.DefaultChannelId, 10f, 10f, 10f, 10f, null),
            });
            var replaySource = new SettableGazeSource { X = 0.5f, Y = 0.5f };

            using var recorder = CreateProvider(ref _recordRoot, "Record", CreateChannel(10f, 10f, 10f, 10f), recordSource, null);
            using var player = CreateProvider(ref _replayRoot, "Replay", CreateChannel(10f, 10f, 10f, 10f), replaySource, null);
            recorder.SetSourceOutputCapture(frame);
            player.SetReplay(frame, snapshot);
            Transform eye = _replayRoot.transform.Find("LeftEye");
            Quaternion rest = eye.localRotation;

            frame.BeginFrame(0.016f);
            recorder.Apply();
            player.Apply();
            Assert.That(Quaternion.Angle(eye.localRotation, rest), Is.GreaterThan(0.1f), "fixture: 有効な間は目が動く");

            recordSource.Valid = false;
            frame.BeginFrame(0.016f);
            recorder.Apply();
            player.Apply();

            Assert.That(Quaternion.Angle(eye.localRotation, rest), Is.LessThan(1e-4f), "無効化したフレームは rest に戻る");
        }

        [Test]
        public void SetReplay_Null_ReturnsToLiveInput()
        {
            var frame = new SourceOutputFrame(1, 1, 1, Array.Empty<string>());
            var source = new SettableGazeSource { X = 0.5f, Y = 0f };
            using var player = CreateProvider(ref _replayRoot, "Replay", CreateChannel(10f, 10f, 10f, 10f), source, null);
            frame.SetGazeLayout(new[] { GazeSourceIdConvention.DefaultChannelId, GazeSourceIdConvention.DefaultChannelId }, new[] { true, false });
            frame.BeginFrame(0.016f);
            frame.CaptureGaze(0, false, 0f, 0f);
            frame.CaptureGaze(1, false, 0f, 0f);
            Transform eye = _replayRoot.transform.Find("LeftEye");
            Quaternion rest = eye.localRotation;

            player.SetReplay(frame, null);
            player.Apply();
            Assert.That(Quaternion.Angle(eye.localRotation, rest), Is.LessThan(1e-4f));

            player.SetReplay(null, null);
            player.Apply();

            Assert.That(player.IsReplaying, Is.False);
            Assert.That(Quaternion.Angle(eye.localRotation, rest), Is.GreaterThan(0.1f), "再生をやめると入力源を読む");
        }

        [Test]
        public void Apply_ReplayingSteadyState_AllocatesZeroGC()
        {
            var recordSource = new SettableGazeSource { X = 0.4f, Y = 0.1f };
            GazeChannel channel = CreateChannel(10f, 10f, 10f, 10f);
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "blink", amount = 0.3f });
            var frame = new SourceOutputFrame(1, 1, 1, new[] { "blink" });
            var snapshot = new DownstreamConfigSnapshot(null, null, null, null, new[]
            {
                new GazeChannelConfigSnapshot(
                    channel.id, 10f, 10f, 10f, 10f, new[] { new GazeBiasConfigSnapshot("blink", GazeExpressionBias.ToInputAmount(0.3f)) }),
            });
            var weights = new SettableWeight { Weight = 0.5f };

            using var recorder = CreateProvider(ref _recordRoot, "Record", channel, recordSource, weights);
            using var player = CreateProvider(ref _replayRoot, "Replay", CreateChannel(10f, 10f, 10f, 10f), recordSource, weights);
            recorder.SetSourceOutputCapture(frame);
            frame.BeginFrame(0.016f);
            recorder.Apply();
            player.SetReplay(frame, snapshot);

            long allocated = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => player.Apply(), iterations: 120, warmupIterations: 4);

            Assert.That(allocated, Is.EqualTo(0L), "目線の再生は毎フレームのヒープ確保をしない");
        }

        private static void AssertSameRotation(Transform expected, Transform actual)
        {
            Quaternion e = expected.localRotation;
            Quaternion a = actual.localRotation;
            Assert.That(a.x, Is.EqualTo(e.x));
            Assert.That(a.y, Is.EqualTo(e.y));
            Assert.That(a.z, Is.EqualTo(e.z));
            Assert.That(a.w, Is.EqualTo(e.w));
        }

        private static GazeBonePoseProvider CreateProvider(
            ref GameObject root,
            string name,
            GazeChannel channel,
            IAnalogInputSource source,
            IExpressionWeightSource weights)
        {
            root = new GameObject("GazeBonePoseProviderReplayTests" + name);
            new GameObject("LeftEye").transform.SetParent(root.transform, false);
            new GameObject("RightEye").transform.SetParent(root.transform, false);
            return new GazeBonePoseProvider(
                new GazeEyeBoneResolver(root.transform, null, null, null),
                new[] { new GazeBoneBinding(channel, source, source) },
                weights);
        }

        private static GazeChannel CreateChannel(float outer, float inner, float up, float down)
        {
            return new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "LeftEye",
                rightEyeBonePath = "RightEye",
                outerYawAngle = outer,
                innerYawAngle = inner,
                lookUpAngle = up,
                lookDownAngle = down,
            };
        }

        private sealed class SettableWeight : IExpressionWeightSource
        {
            public float Weight;

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = Weight;
                return true;
            }
        }

        private sealed class SettableGazeSource : IAnalogInputSource
        {
            public float X;
            public float Y;
            public bool Valid = true;

            public string Id => "test:gaze";
            public bool IsValid => Valid;
            public int AxisCount => 2;
            public void Tick(float deltaTime) { }
            public bool TryReadScalar(out float value) { value = X; return Valid; }
            public bool TryReadVector2(out float x, out float y) { x = X; y = Y; return Valid; }
            public bool TryReadAxes(Span<float> output)
            {
                if (!Valid) return false;
                if (output.Length > 0) output[0] = X;
                if (output.Length > 1) output[1] = Y;
                return true;
            }
        }
    }
}
