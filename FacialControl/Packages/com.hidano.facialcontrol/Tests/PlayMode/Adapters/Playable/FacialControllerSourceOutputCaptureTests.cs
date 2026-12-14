using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Adapters.Playable
{
    /// <summary>
    /// <see cref="FacialController"/> の入力源ごとの出力の記録（HID-580）の開始・毎フレームの受け渡し・停止を確かめる。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class FacialControllerSourceOutputCaptureTests : SizedTestFixture
    {
        private static readonly Action<FacialController> InvokeLateUpdate = CreateLateUpdateDelegate();

        private GameObject _host;
        private Mesh _mesh;

        [TearDown]
        public void TearDown()
        {
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            if (_mesh != null) UnityEngine.Object.DestroyImmediate(_mesh);
            _host = null;
            _mesh = null;
        }

        [Test]
        public void TryStartSourceOutputCapture_NotInitialized_ReturnsFalse()
        {
            var controller = CreateController();

            Assert.IsFalse(controller.TryStartSourceOutputCapture(new RecordingSink()));
            Assert.IsFalse(controller.IsCapturingSourceOutput);
        }

        [Test]
        public void TryStartSourceOutputCapture_Initialized_SinkReceivesSnapshotThenFramesFromZero()
        {
            var controller = CreateController();
            FacialProfile profile = CreateProfile();
            controller.InitializeWithProfile(profile);
            var sink = new RecordingSink();

            Assert.IsTrue(controller.TryStartSourceOutputCapture(sink));
            Assert.AreEqual(1, sink.StartedCount);
            Assert.IsNotNull(sink.Snapshot);
            Assert.AreEqual("emotion", sink.Snapshot.Layers[0].Name);
            Assert.AreEqual("expr-happy", sink.Snapshot.Expressions[0].Id);
            Assert.AreEqual(0, sink.FrameIndices.Count, "フレーム境界で始まる（開始の呼び出しではフレームを渡さない）");

            controller.Activate(profile.Expressions.Span[0]);
            InvokeLateUpdate(controller);
            InvokeLateUpdate(controller);
            InvokeLateUpdate(controller);

            CollectionAssert.AreEqual(new long[] { 0, 1, 2 }, sink.FrameIndices);
            Assert.AreSame(sink.StartedFrame, sink.LastFrame);
            Assert.IsTrue(sink.LastFrame.IsSlotPresent(0, 0), "系1 のスロットが記録されている");
            Assert.Greater(sink.LastFrame.GetSlotValues(0, 0)[0], 0f);
            Assert.AreEqual(1f, sink.LastFrame.GetLayerWeight(0));
        }

        [Test]
        public void TryStartSourceOutputCapture_AlreadyCapturing_ReturnsFalse()
        {
            var controller = CreateController();
            controller.InitializeWithProfile(CreateProfile());
            Assert.IsTrue(controller.TryStartSourceOutputCapture(new RecordingSink()));

            Assert.IsFalse(controller.TryStartSourceOutputCapture(new RecordingSink()));
        }

        [Test]
        public void StopSourceOutputCapture_AfterStop_NotifiesOnceAndDeliversNoMoreFrames()
        {
            var controller = CreateController();
            controller.InitializeWithProfile(CreateProfile());
            var sink = new RecordingSink();
            controller.TryStartSourceOutputCapture(sink);
            InvokeLateUpdate(controller);

            controller.StopSourceOutputCapture();
            controller.StopSourceOutputCapture();
            InvokeLateUpdate(controller);

            Assert.AreEqual(1, sink.StoppedCount);
            Assert.AreEqual(1, sink.FrameIndices.Count);
            Assert.IsFalse(controller.IsCapturingSourceOutput);
        }

        [Test]
        public void InitializeWithProfile_WhileCapturing_StopsCapture()
        {
            var controller = CreateController();
            controller.InitializeWithProfile(CreateProfile());
            var sink = new RecordingSink();
            controller.TryStartSourceOutputCapture(sink);

            controller.InitializeWithProfile(CreateProfile());

            Assert.AreEqual(1, sink.StoppedCount);
            Assert.IsFalse(controller.IsCapturingSourceOutput);
        }

        [Test]
        public void SetLayerWeight_WhileCapturing_RecordsFrameLayerWeight()
        {
            var controller = CreateController();
            controller.InitializeWithProfile(CreateProfile());
            var sink = new RecordingSink();
            controller.TryStartSourceOutputCapture(sink);

            controller.SetLayerWeight("emotion", 0.3f);
            InvokeLateUpdate(controller);

            Assert.AreEqual(0.3f, sink.LastFrame.GetLayerWeight(0), 1e-6f);
        }

        private FacialController CreateController()
        {
            _host = new GameObject("FacialControllerSourceOutputCaptureTestsHost");
            _host.AddComponent<Animator>();
            var meshObject = new GameObject("FaceMesh");
            meshObject.transform.SetParent(_host.transform, false);
            var renderer = meshObject.AddComponent<SkinnedMeshRenderer>();
            _mesh = new Mesh();
            _mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            _mesh.triangles = new[] { 0, 1, 2 };
            _mesh.AddBlendShapeFrame("smile", 100f, new Vector3[3], null, null);
            renderer.sharedMesh = _mesh;
            return _host.AddComponent<FacialController>();
        }

        private static FacialProfile CreateProfile()
        {
            return new FacialProfile(
                "1.0.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[]
                {
                    new Expression("expr-happy", "Happy", "emotion", 0.05f, TransitionCurve.Linear,
                        new[] { new BlendShapeMapping("smile", 1.0f) }),
                });
        }

        private sealed class RecordingSink : ISourceOutputFrameSink
        {
            public int StartedCount;
            public int StoppedCount;
            public DownstreamConfigSnapshot Snapshot;
            public SourceOutputFrame StartedFrame;
            public SourceOutputFrame LastFrame;
            public readonly List<long> FrameIndices = new List<long>();

            public void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame)
            {
                StartedCount++;
                Snapshot = snapshot;
                StartedFrame = frame;
            }

            public void OnFrameCaptured(SourceOutputFrame frame)
            {
                LastFrame = frame;
                FrameIndices.Add(frame.FrameIndex);
            }

            public void OnCaptureStopped()
            {
                StoppedCount++;
            }
        }

        private static Action<FacialController> CreateLateUpdateDelegate()
        {
            MethodInfo lateUpdate = typeof(FacialController).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            return (Action<FacialController>)Delegate.CreateDelegate(typeof(Action<FacialController>), lateUpdate);
        }
    }
}
