using System;
using System.Reflection;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Adapters.Playable
{
    /// <summary>
    /// <see cref="FacialController"/> の記録の再生（HID-582）で、目線を記録どおりに再生し、停止でライブに戻すこと。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class FacialControllerSourceOutputReplayGazeTests : SizedTestFixture
    {
        private static readonly Action<FacialController> InvokeLateUpdate = CreateLateUpdateDelegate();

        private GameObject _gameObject;
        private FacialControllerGazeChannelTests.GazeChannelProfileSO _profileAsset;
        private Mesh _mesh;

        [TearDown]
        public void TearDown()
        {
            if (_profileAsset != null) UnityEngine.Object.DestroyImmediate(_profileAsset);
            if (_gameObject != null) UnityEngine.Object.DestroyImmediate(_gameObject);
            if (_mesh != null) UnityEngine.Object.DestroyImmediate(_mesh);
            _profileAsset = null;
            _gameObject = null;
            _mesh = null;
        }

        [Test]
        public void TryStartSourceOutputReplay_NoLiveGazeSourceAndNoBias_ReplaysRecordedGaze()
        {
            // キャプチャ機器をつながずに保存済みテイクを再生する場合: 目線の入力源もバイアスも無いが、記録した目線で目を回す。
            FacialController controller = CreateController(withBias: false, out Transform leftEye);
            Quaternion rest = leftEye.localRotation;
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, new FixedFrameSource(frame)), Is.True);
            InvokeLateUpdate(controller);

            Assert.That(Quaternion.Angle(leftEye.localRotation, rest), Is.GreaterThan(1f), "記録した目線で目が回る");

            controller.StopSourceOutputReplay();
            Assert.That(Quaternion.Angle(leftEye.localRotation, rest), Is.LessThan(1e-4f), "停止すると目はライブ（入力なし）の向きに戻る");
        }

        [Test]
        public void TryStartSourceOutputCapture_GazeBias_SnapshotHoldsAmountInInputUnits()
        {
            // 記録の設定には「入力 y から引く量」を固める。Profile の amount 0.5 は y の 1.0 にあたる（HID-600）。
            FacialController controller = CreateController(withBias: true, out _);

            RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);

            // SO には既定のチャネルが最初から 1 本あるので、バイアスを持つチャネルを探す。
            GazeChannelConfigSnapshot biased = null;
            for (int i = 0; i < snapshot.GazeChannels.Count; i++)
            {
                if (snapshot.GazeChannels[i].Biases.Count > 0)
                {
                    biased = snapshot.GazeChannels[i];
                }
            }

            Assert.That(biased, Is.Not.Null, "fixture: バイアスを持つチャネルを記録した");
            Assert.That(biased.Biases.Count, Is.EqualTo(1));
            Assert.That(biased.Biases[0].ExpressionId, Is.EqualTo("smile"));
            Assert.That(biased.Biases[0].Amount, Is.EqualTo(1f));
        }

        [Test]
        public void AdvanceFrame_StopsReplayFromCompletedNotification_DoesNotPinGazeToRecordedFrame()
        {
            // 完了通知のハンドラーが AdvanceFrame の中で再生を止めた場合、戻ってきたフレームは適用しない。
            FacialController controller = CreateController(withBias: true, out Transform leftEye);
            InvokeLateUpdate(controller);
            Quaternion live = leftEye.localRotation;
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);
            var source = new FixedFrameSource(frame) { OnAdvance = () => controller.StopSourceOutputReplay() };

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, source), Is.True);
            InvokeLateUpdate(controller);
            InvokeLateUpdate(controller);

            Assert.That(controller.IsReplayingSourceOutput, Is.False);
            Assert.That(source.Stopped, Is.True);
            Assert.That(Quaternion.Angle(leftEye.localRotation, live), Is.LessThan(1e-4f), "止めた後は目線がライブに戻る");
        }

        [Test]
        public void TryStartSourceOutputReplay_PublishesRecordedGazeToOutputObservers()
        {
            // OSC 送信などの出力の購読者へ渡す目線の値も、再生中は記録の値にする（BlendShape と同じ。HID-586）。
            var observer = new GazeObserverBinding { Slug = "gaze-observer" };
            FacialController controller = CreateController(withBias: false, out _, observer);
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);
            InvokeLateUpdate(controller);
            Assert.That(observer.HasGaze, Is.False, "fixture: ライブには目線の入力もバイアスも無いので目線の値を送らない");

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, new FixedFrameSource(frame)), Is.True);
            InvokeLateUpdate(controller);

            Assert.That(observer.HasGaze, Is.True, "再生中は記録した目線の値を送る");
            Assert.That(observer.LastGaze.ChannelId, Is.EqualTo(GazeSourceIdConvention.DefaultChannelId));
            Assert.That(observer.LastGaze.X, Is.EqualTo(0.8f));
            Assert.That(observer.LastGaze.Y, Is.EqualTo(0.5f));

            controller.StopSourceOutputReplay();
            InvokeLateUpdate(controller);
            Assert.That(observer.HasGaze, Is.False, "停止するとライブの目線（入力なし）に戻る");
        }

        [Test]
        public void TryStartSourceOutputReplay_ChannelWithoutRecordedEntry_PublishesLiveGaze()
        {
            // 目線ボーンを解決できない channel は記録に目線のエントリが入らない。そのときはライブの入力源の値を送る（再生前と同じ）。
            var observer = new GazeObserverBinding { Slug = "gaze-observer" };
            var gaze = new GazeSourceBinding { Slug = "live-gaze", Source = new FixedGazeSource(0.3f, -0.2f) };
            FacialController controller = CreateController(withBias: false, out _, observer, gaze);
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);
            frame.SetGazeLayout(Array.Empty<string>(), Array.Empty<bool>());

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, new FixedFrameSource(frame)), Is.True);
            InvokeLateUpdate(controller);

            Assert.That(observer.HasGaze, Is.True, "記録にエントリの無い channel もライブの目線を送る");
            Assert.That(observer.LastGaze.X, Is.EqualTo(0.3f));
            Assert.That(observer.LastGaze.Y, Is.EqualTo(-0.2f));
        }

        [Test]
        public void TryStartSourceOutputReplay_OnlyRightEyeRecordedWithLiveLeftSource_PublishesLiveGazeLikeLive()
        {
            // 左目のボーンだけ解決できないと、記録には右目のエントリしか入らない。ライブは左目の入力を優先して送るので、
            // 右目の記録値を送るとライブと食い違う。左目を記録から再現できないので、ライブの入力源を読む。
            var observer = new GazeObserverBinding { Slug = "gaze-observer" };
            var gaze = new GazeSourceBinding { Slug = "live-gaze", Source = new FixedGazeSource(0.3f, -0.2f) };
            FacialController controller = CreateController(withBias: false, out _, observer, gaze);
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);
            frame.SetGazeLayout(new[] { GazeSourceIdConvention.DefaultChannelId }, new[] { false });
            frame.CaptureGaze(0, true, 0.9f, 0.9f);

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, new FixedFrameSource(frame)), Is.True);
            InvokeLateUpdate(controller);

            Assert.That(observer.HasGaze, Is.True);
            Assert.That(observer.LastGaze.X, Is.EqualTo(0.3f), "右目の記録値ではなく、左目のライブの入力");
            Assert.That(observer.LastGaze.Y, Is.EqualTo(-0.2f));
        }

        [Test]
        public void TryStartSourceOutputReplay_OnlyLeftEyeRecorded_PublishesRecordedLeftGaze()
        {
            // 左目の記録があれば、右目の記録が無くても左目の記録値を送る（ライブの規則でも左目が優先）。
            var observer = new GazeObserverBinding { Slug = "gaze-observer" };
            var gaze = new GazeSourceBinding { Slug = "live-gaze", Source = new FixedGazeSource(0.3f, -0.2f) };
            FacialController controller = CreateController(withBias: false, out _, observer, gaze);
            SourceOutputFrame frame = RecordFrameWithGaze(controller, out DownstreamConfigSnapshot snapshot);
            frame.SetGazeLayout(new[] { GazeSourceIdConvention.DefaultChannelId }, new[] { true });
            frame.CaptureGaze(0, true, 0.9f, 0.7f);

            Assert.That(controller.TryStartSourceOutputReplay(snapshot, new FixedFrameSource(frame)), Is.True);
            InvokeLateUpdate(controller);

            Assert.That(observer.HasGaze, Is.True);
            Assert.That(observer.LastGaze.X, Is.EqualTo(0.9f));
            Assert.That(observer.LastGaze.Y, Is.EqualTo(0.7f));
        }

        private static SourceOutputFrame RecordFrameWithGaze(FacialController controller, out DownstreamConfigSnapshot snapshot)
        {
            var sink = new LastFrameSink();
            Assert.That(controller.TryStartSourceOutputCapture(sink), Is.True);
            InvokeLateUpdate(controller);
            controller.StopSourceOutputCapture();
            Assert.That(sink.Frame, Is.Not.Null, "fixture: 1 フレーム記録した");
            Assert.That(sink.Snapshot.GazeChannels.Count, Is.GreaterThan(0), "fixture: 目線の設定を記録した");

            // 記録時には目線の入力源があった想定で、目線のエントリを足す。
            SourceOutputFrame frame = sink.Frame;
            frame.SetGazeLayout(
                new[] { GazeSourceIdConvention.DefaultChannelId, GazeSourceIdConvention.DefaultChannelId },
                new[] { true, false });
            frame.CaptureGaze(0, true, 0.8f, 0.5f);
            frame.CaptureGaze(1, true, 0.8f, 0.5f);
            snapshot = sink.Snapshot;
            return frame;
        }

        private FacialController CreateController(bool withBias, out Transform leftEye, params AdapterBindingBase[] bindings)
        {
            _gameObject = new GameObject("FacialControllerSourceOutputReplayGazeTests");
            _gameObject.AddComponent<Animator>();
            var meshObject = new GameObject("FaceMesh");
            meshObject.transform.SetParent(_gameObject.transform, false);
            _mesh = new Mesh();
            _mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            _mesh.triangles = new[] { 0, 1, 2 };
            _mesh.AddBlendShapeFrame("smile", 100f, new Vector3[3], null, null);
            meshObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = _mesh;
            leftEye = new GameObject("Eye_L").transform;
            leftEye.SetParent(_gameObject.transform, false);
            new GameObject("Eye_R").transform.SetParent(_gameObject.transform, false);

            var controller = _gameObject.AddComponent<FacialController>();
            _profileAsset = UnityEngine.ScriptableObject.CreateInstance<FacialControllerGazeChannelTests.GazeChannelProfileSO>();
            _profileAsset.ProfileToLoad = new FacialProfile(
                "1.0.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[] { new Expression("smile", "Smile", "emotion") });
            var channel = new GazeChannel
            {
                id = GazeSourceIdConvention.DefaultChannelId,
                leftEyeBonePath = "Eye_L",
                rightEyeBonePath = "Eye_R",
                outerYawAngle = 20f,
                innerYawAngle = 20f,
                lookUpAngle = 15f,
                lookDownAngle = 15f,
            };
            if (withBias)
            {
                channel.expressionBiases.Add(new GazeExpressionBiasEntry { expressionId = "smile", amount = 0.5f });
            }

            _profileAsset.WritableGazeChannels.Add(channel);
            _profileAsset.WritableAdapterBindings.AddRange(bindings);

            controller.CharacterSO = _profileAsset;
            controller.Initialize();
            Assert.That(controller.IsInitialized, Is.True, "fixture: 初期化できる");
            return controller;
        }

        private static Action<FacialController> CreateLateUpdateDelegate()
        {
            MethodInfo lateUpdate = typeof(FacialController).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
            return (Action<FacialController>)Delegate.CreateDelegate(typeof(Action<FacialController>), lateUpdate);
        }

        private sealed class LastFrameSink : ISourceOutputFrameSink
        {
            public DownstreamConfigSnapshot Snapshot;
            public SourceOutputFrame Frame;

            public void OnCaptureStarted(DownstreamConfigSnapshot snapshot, SourceOutputFrame frame)
            {
                Snapshot = snapshot;
            }

            public void OnFrameCaptured(SourceOutputFrame frame)
            {
                Frame = new SourceOutputFrame(0, 0, 0, null);
                Frame.CopyFrom(frame);
            }

            public void OnCaptureStopped() { }
        }

        // 出力の購読者（OSC 送信と同じ口）。最後に受け取った目線の値を覚える。
        [Serializable]
        private sealed class GazeObserverBinding : AdapterBindingBase, IFacialOutputObserver
        {
            [NonSerialized] public bool HasGaze;
            [NonSerialized] public GazeSnapshot LastGaze;

            private IFacialOutputBus _bus;

            public override void OnStart(in AdapterBuildContext ctx)
            {
                _bus = ctx.FacialOutputBus;
                _bus.Subscribe(this);
            }

            public void OnFacialOutputPublished(ReadOnlySpan<float> postBlendValues, ReadOnlySpan<GazeSnapshot> gazeSnapshots)
            {
                HasGaze = gazeSnapshots.Length > 0;
                LastGaze = HasGaze ? gazeSnapshots[0] : default;
            }

            public override void Dispose()
            {
                _bus?.Unsubscribe(this);
                _bus = null;
            }
        }

        // 既定 channel "gaze" 向けの共有入力源 {slug}:gaze を registry へ登録する（ライブの目線の入力源）。
        [Serializable]
        private sealed class GazeSourceBinding : AdapterBindingBase
        {
            [NonSerialized] public FixedGazeSource Source;

            public override void OnStart(in AdapterBuildContext ctx)
            {
                ctx.InputSourceRegistry.Register(
                    AdapterSlug.Parse(Slug),
                    GazeSourceIdConvention.ComposeSub(GazeSourceIdConvention.DefaultChannelId, GazeSide.Shared),
                    Source);
            }
        }

        private sealed class FixedGazeSource : IInputSource, IAnalogInputSource
        {
            private readonly float _x;
            private readonly float _y;

            public FixedGazeSource(float x, float y)
            {
                _x = x;
                _y = y;
            }

            public string Id => "test:gaze";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => 0;
            public System.Collections.BitArray ContributeMask { get; } = new System.Collections.BitArray(0);
            public bool IsValid => true;
            public int AxisCount => 2;
            public void Tick(float deltaTime) { }
            public bool TryWriteValues(Span<float> output) => false;
            public bool TryReadScalar(out float value) { value = _x; return true; }
            public bool TryReadVector2(out float x, out float y) { x = _x; y = _y; return true; }

            public bool TryReadAxes(Span<float> output)
            {
                if (output.Length > 0) output[0] = _x;
                if (output.Length > 1) output[1] = _y;
                return output.Length >= 2;
            }
        }

        private sealed class FixedFrameSource : ISourceOutputFrameSource
        {
            private readonly SourceOutputFrame _frame;
            public Action OnAdvance;
            public bool Stopped;

            public FixedFrameSource(SourceOutputFrame frame)
            {
                _frame = frame;
            }

            public SourceOutputFrame AdvanceFrame(float deltaTime)
            {
                OnAdvance?.Invoke();
                return _frame;
            }

            public void OnReplayStopped()
            {
                Stopped = true;
            }
        }
    }
}
