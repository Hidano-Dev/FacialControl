using System;
using Hidano.FacialControl.Adapters.Bone;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Adapters.Bone
{
    /// <summary>
    /// <see cref="GazeBonePoseProvider"/> が目線の入力（目ごとの xy と validity。バイアスを掛ける前）を記録すること（HID-580）。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class GazeBonePoseProviderCaptureTests : SizedTestFixture
    {
        private GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            _root = null;
        }

        [Test]
        public void Apply_Capturing_RecordsRawInputPerEyeBeforeBias()
        {
            var source = new SettableGazeSource { X = 0.4f, Y = 0.1f };
            var channel = CreateChannel();
            channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "blink", amount = 0.5f });
            var frame = new SourceOutputFrame(1, 1, 1, new[] { "blink" });

            using (var provider = CreateProvider(channel, source, new FullWeight()))
            {
                provider.SetSourceOutputCapture(frame);
                frame.BeginFrame(0.016f);
                provider.Apply();
            }

            Assert.AreEqual(2, frame.GazeCount);
            Assert.AreEqual(channel.id, frame.GetGazeChannelId(0));
            Assert.IsTrue(frame.IsGazeLeftEye(0));
            Assert.IsFalse(frame.IsGazeLeftEye(1));
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(frame.IsGazePresent(i));
                Assert.IsTrue(frame.IsGazeValid(i));
                Assert.AreEqual(0.4f, frame.GetGazeX(i));
                Assert.AreEqual(0.1f, frame.GetGazeY(i), "バイアスを掛ける前の y を記録する");
            }
        }

        [Test]
        public void Apply_SourceInvalid_RecordsInvalidity()
        {
            var source = new SettableGazeSource { X = 0.4f, Y = 0.1f, Valid = false };
            var frame = new SourceOutputFrame(1, 1, 1, Array.Empty<string>());

            using (var provider = CreateProvider(CreateChannel(), source, null))
            {
                provider.SetSourceOutputCapture(frame);
                frame.BeginFrame(0.016f);
                provider.Apply();
            }

            Assert.IsTrue(frame.IsGazePresent(0));
            Assert.IsFalse(frame.IsGazeValid(0), "無効化も記録する（HID-578）");
            Assert.AreEqual(0f, frame.GetGazeX(0));
        }

        [Test]
        public void Apply_CaptureCleared_StopsRecording()
        {
            var source = new SettableGazeSource { X = 0.4f, Y = 0.1f };
            var frame = new SourceOutputFrame(1, 1, 1, Array.Empty<string>());

            using (var provider = CreateProvider(CreateChannel(), source, null))
            {
                provider.SetSourceOutputCapture(frame);
                provider.SetSourceOutputCapture(null);
                frame.BeginFrame(0.016f);
                provider.Apply();
            }

            Assert.IsFalse(frame.IsGazePresent(0));
        }

        private GazeBonePoseProvider CreateProvider(GazeChannel channel, IAnalogInputSource source, IExpressionWeightSource weights)
        {
            _root = new GameObject("GazeBonePoseProviderCaptureTestsRoot");
            new GameObject("LeftEye").transform.SetParent(_root.transform, false);
            new GameObject("RightEye").transform.SetParent(_root.transform, false);
            return new GazeBonePoseProvider(
                new GazeEyeBoneResolver(_root.transform, null, null, null),
                new[] { new GazeBoneBinding(channel, source, source) },
                weights);
        }

        private static GazeChannel CreateChannel()
        {
            return new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "LeftEye",
                rightEyeBonePath = "RightEye",
            };
        }

        private sealed class FullWeight : IExpressionWeightSource
        {
            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                weight = 1f;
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
