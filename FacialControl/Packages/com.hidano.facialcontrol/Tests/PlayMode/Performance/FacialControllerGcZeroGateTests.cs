using System;
using System.Reflection;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Tests.Shared;
using NUnit.Framework;
using UnityEngine;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Performance
{
    /// <summary>
    /// FacialController の LateUpdate と Activate / Deactivate の毎フレーム経路が GC 確保しないことを固定する。
    /// </summary>
    /// <remarks>
    /// 計測は「GC Allocated In Frame」の <c>CurrentValue</c> 差分（<see cref="ManagedAllocationProbe"/>）。
    /// 旧実装の <c>GC.Alloc</c> マーカーの <c>LastValue</c> は完了済みフレームの値しか返さず、
    /// 同期 [Test] の窓内の確保を検出できなかった（HID-577）。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class FacialControllerGcZeroGateTests : SizedTestFixture
    {
        private const int WarmupFrames = 8;
        private const int MeasurementFrames = 120;
        private static object s_allocationSink;

        private static readonly Action<FacialController> InvokeLateUpdate = CreateLateUpdateDelegate();

        private GameObject _controllerGameObject;
        private Mesh _mesh;

        [TearDown]
        public void TearDown()
        {
            if (_mesh != null)
            {
                UnityEngine.Object.DestroyImmediate(_mesh);
                _mesh = null;
            }

            if (_controllerGameObject != null)
            {
                UnityEngine.Object.DestroyImmediate(_controllerGameObject);
                _controllerGameObject = null;
            }
        }

        [Test]
        public void LateUpdateSteadyState_AfterWarmup_WholeWeightUpdateCallTree_AllocatesZeroGC()
        {
            _controllerGameObject = CreateControllerHost();
            var controller = _controllerGameObject.AddComponent<FacialController>();
            FacialProfile profile = CreateProfileWithExpression();

            controller.InitializeWithProfile(profile);
            Assert.That(controller.IsInitialized, Is.True);

            controller.Activate(profile.Expressions.Span[0]);

            for (int i = 0; i < WarmupFrames; i++)
            {
                InvokeLateUpdate(controller);
            }

            var renderer = controller.GetComponentInChildren<SkinnedMeshRenderer>();
            Assert.That(renderer, Is.Not.Null);
            Assert.That(renderer.GetBlendShapeWeight(0), Is.GreaterThan(0f),
                "warmup 後に BlendShape 出力が実際に流れている必要がある");

            long gcAllocBytes = ManagedAllocationProbe.MeasureAllocatedBytes(
                () => InvokeLateUpdate(controller), iterations: MeasurementFrames, warmupIterations: 1);
            Assert.That(gcAllocBytes, Is.EqualTo(0L),
                "warmup 後の steady-state weight-update call tree 全体で GC 確保は 0 であるべき");
        }

        [Test]
        public void ActivateDeactivate_EveryFrame_AfterWarmup_AllocatesZeroGC()
        {
            _controllerGameObject = CreateControllerHost();
            var controller = _controllerGameObject.AddComponent<FacialController>();
            FacialProfile profile = CreateProfileWithExpression();

            controller.InitializeWithProfile(profile);
            Assert.That(controller.IsInitialized, Is.True);
            Expression expression = profile.Expressions.Span[0];

            int frame = 0;
            Action step = () =>
            {
                // 偶数フレームで Activate、奇数フレームで Deactivate。毎フレーム遷移の途中から新遷移が始まる。
                if ((frame++ & 1) == 0)
                {
                    controller.Activate(expression);
                }
                else
                {
                    controller.Deactivate(expression);
                }

                InvokeLateUpdate(controller);
            };

            for (int i = 0; i < WarmupFrames; i++)
            {
                step();
            }

            long gcAllocBytes = ManagedAllocationProbe.MeasureAllocatedBytes(
                step, iterations: MeasurementFrames, warmupIterations: 0);
            Assert.That(gcAllocBytes, Is.EqualTo(0L),
                "Activate / Deactivate を毎フレーム呼んでも GC 確保は 0 であるべき");
        }

        [Test]
        public void ActivateDeactivate_WithInputObserverSubscribed_AfterWarmup_AllocatesZeroGC()
        {
            _controllerGameObject = CreateControllerHost();
            var controller = _controllerGameObject.AddComponent<FacialController>();
            FacialProfile profile = CreateProfileWithExpression();

            controller.InitializeWithProfile(profile);
            controller.InputObservationBus.Subscribe(new ExpressionObservationSpy());
            Expression expression = profile.Expressions.Span[0];

            int frame = 0;
            Action step = () =>
            {
                if ((frame++ & 1) == 0)
                {
                    controller.Activate(expression);
                }
                else
                {
                    controller.Deactivate(expression);
                }

                controller.SetLayerWeight("emotion", (frame & 3) * 0.25f);
                InvokeLateUpdate(controller);
            };

            for (int i = 0; i < WarmupFrames; i++)
            {
                step();
            }

            long gcAllocBytes = ManagedAllocationProbe.MeasureAllocatedBytes(
                step, iterations: MeasurementFrames, warmupIterations: 0);
            Assert.That(gcAllocBytes, Is.EqualTo(0L),
                "observer 購読中（録画中相当）でも Activate / Deactivate / SetLayerWeight の経路は GC 確保 0 であるべき");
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
        public void Initialize_WiresExpressionObserverAndExposesActivationGate()
        {
            _controllerGameObject = CreateControllerHost();
            var controller = _controllerGameObject.AddComponent<FacialController>();
            var profile = CreateProfileWithExpression();
            var observer = new ExpressionObservationSpy();

            Assert.That(controller.ExpressionActivationGate, Is.Null,
                "未初期化時の系1遮断面は null であるべき");

            controller.InitializeWithProfile(profile);
            controller.InputObservationBus.Subscribe(observer);
            controller.Activate(profile.Expressions.Span[0]);

            Assert.That(controller.ExpressionActivationGate, Is.Not.Null,
                "初期化後は系1遮断面が公開されるべき");
            Assert.That(observer.ActivatedSourceId, Is.EqualTo("@expression"));
            Assert.That(observer.ActivatedExpressionId, Is.EqualTo("expr-happy"));
        }

        [Test]
        public void Initialize_ExposesWeightInjectionGateAndWiresWeightObserverOnObserverEdge()
        {
            _controllerGameObject = CreateControllerHost();
            var controller = _controllerGameObject.AddComponent<FacialController>();
            var profile = CreateProfileWithExpression();
            var observer = new ExpressionObservationSpy();

            Assert.That(controller.WeightInjectionGate, Is.Null,
                "未初期化時の weight gate は null であるべき");

            controller.InitializeWithProfile(profile);
            Assert.That(controller.WeightInjectionGate, Is.Not.Null,
                "初期化後は weight gate が公開されるべき");

            controller.InputObservationBus.Subscribe(observer);
            InvokeLateUpdate(controller);
            controller.SetLayerWeight("emotion", 0.5f);
            InvokeLateUpdate(controller);

            Assert.That(observer.LayerWeightSampleCount, Is.EqualTo(1));
            Assert.That(observer.LastLayerName, Is.EqualTo("emotion"));
            Assert.That(observer.LastLayerWeight, Is.EqualTo(0.5f));

            controller.InputObservationBus.Unsubscribe(observer);
            InvokeLateUpdate(controller);
            controller.SetLayerWeight("emotion", 0.75f);
            InvokeLateUpdate(controller);

            Assert.That(observer.LayerWeightSampleCount, Is.EqualTo(1),
                "observer 切断後は weight 通知を行わないべき");
        }

        private GameObject CreateControllerHost()
        {
            var root = new GameObject("FacialControllerGcZeroGateTestsHost");
            root.AddComponent<Animator>();

            var meshObject = new GameObject("FaceMesh");
            meshObject.transform.SetParent(root.transform, false);

            var renderer = meshObject.AddComponent<SkinnedMeshRenderer>();
            _mesh = CreateMeshWithBlendShape("smile");
            renderer.sharedMesh = _mesh;

            return root;
        }

        private static Mesh CreateMeshWithBlendShape(string blendShapeName)
        {
            var mesh = new Mesh();
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.AddBlendShapeFrame(blendShapeName, 100f, new Vector3[3], null, null);
            return mesh;
        }

        private static FacialProfile CreateProfileWithExpression()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins)
            };
            var expressions = new[]
            {
                new Expression(
                    "expr-happy",
                    "Happy",
                    "emotion",
                    0.05f,
                    TransitionCurve.Linear,
                    new[]
                    {
                        new BlendShapeMapping("smile", 1.0f)
                    })
            };

            return new FacialProfile("1.0.0", layers, expressions);
        }

        private sealed class ExpressionObservationSpy : IFacialInputObserver
        {
            public string ActivatedSourceId { get; private set; }
            public string ActivatedExpressionId { get; private set; }
            public int LayerWeightSampleCount { get; private set; }
            public string LastLayerName { get; private set; }
            public float LastLayerWeight { get; private set; }

            public void OnExpressionActivated(string sourceId, string expressionId)
            {
                ActivatedSourceId = sourceId;
                ActivatedExpressionId = expressionId;
            }

            public void OnExpressionDeactivated(string sourceId, string expressionId) { }
            public void OnTriggerOn(string sourceId, string expressionId) { }
            public void OnTriggerOff(string sourceId, string expressionId) { }
            public void OnAnalogSample(string sourceId, ReadOnlySpan<float> axes) { }
            public void OnValueProviderSample(string sourceId, in ValueProviderSample sample) { }
            public void OnLayerWeightSample(string layerName, float weight)
            {
                LayerWeightSampleCount++;
                LastLayerName = layerName;
                LastLayerWeight = weight;
            }
        }

        private static Action<FacialController> CreateLateUpdateDelegate()
        {
            MethodInfo lateUpdate = typeof(FacialController).GetMethod(
                "LateUpdate",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(lateUpdate, Is.Not.Null);

            return (Action<FacialController>)Delegate.CreateDelegate(
                typeof(Action<FacialController>),
                method: lateUpdate);
        }
    }
}
