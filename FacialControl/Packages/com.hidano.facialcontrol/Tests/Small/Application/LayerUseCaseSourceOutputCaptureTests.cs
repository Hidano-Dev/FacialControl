using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Testing;

namespace Hidano.FacialControl.Tests.EditMode.Application
{
    /// <summary>
    /// <see cref="LayerUseCase"/> の「入力源ごとの出力」の記録（HID-580）を確かめる。
    /// 記録はレイヤー合成の 1 か所で行うので、REC を知らない入力源も何も登録せずに記録される。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class LayerUseCaseSourceOutputCaptureTests : SizedTestFixture
    {
        private static readonly string[] BlendShapeNames = { "bs_smile", "bs_open", "bs_blink" };

        /// <summary>REC を参照しない、利用者が書いた想定の入力源。</summary>
        private sealed class UserWrittenSource : IInputSource
        {
            public float Value = 0.7f;

            public string Id => "user-written";
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount => BlendShapeNames.Length;
            public BitArray ContributeMask { get; } = new BitArray(new[] { false, true, false });

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                output[1] = Value;
                return true;
            }
        }

        private sealed class TestTriggerSource : ExpressionTriggerInputSourceBase
        {
            public TestTriggerSource(FacialProfile profile)
                : base(InputSourceId.Parse("trigger"), BlendShapeNames.Length, 8, ExclusionMode.LastWins, BlendShapeNames, profile)
            {
            }
        }

        private static FacialProfile BuildProfile()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("mouth", 1, ExclusionMode.Blend),
            };
            var expressions = new[]
            {
                new Expression("smile", "smile", "emotion", 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_smile", 1f) },
                    overrideMask: (LayerOverrideMask)(1 << 1),
                    suppressedExpressionIds: new[] { "blink" }),
                new Expression("blink", "blink", "emotion", 0f, TransitionCurve.Linear,
                    new[] { new BlendShapeMapping("bs_blink", 1f) }),
            };
            return new FacialProfile("1.0", layers, expressions,
                baseExpression: new[] { new BlendShapeSnapshot(string.Empty, "bs_open", 0.2f) });
        }

        [Test]
        public void UpdateWeights_Capturing_UserWrittenSourceIsRecordedWithoutRegistration()
        {
            var profile = BuildProfile();
            var user = new UserWrittenSource();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (1, user) }, new[] { "mine" });

            SourceOutputFrame frame = useCase.StartSourceOutputCapture();
            useCase.UpdateWeights(0.016f);

            Assert.IsNotNull(frame);
            Assert.IsTrue(frame.IsSlotPresent(1, 1), "slot 0 は系1。利用者の入力源は slot 1 に入る");
            Assert.AreEqual("mine", frame.GetSlotId(1, 1));
            Assert.IsTrue(frame.IsSlotValid(1, 1));
            Assert.AreEqual(0.7f, frame.GetSlotValues(1, 1)[1]);
            CollectionAssert.AreEqual(new[] { false, true, false }, frame.GetSlotContributeMask(1, 1).ToArray());
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsFrameIndexAndDeltaTime()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();

            useCase.UpdateWeights(0.02f);
            Assert.AreEqual(0L, frame.FrameIndex);
            Assert.AreEqual(0.02f, frame.DeltaTime);

            useCase.UpdateWeights(0.05f);
            Assert.AreEqual(1L, frame.FrameIndex);
            Assert.AreEqual(0.05f, frame.DeltaTime);
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsSystem1SlotAndActivatedSet()
        {
            var profile = BuildProfile();
            var expressionUseCase = new ExpressionUseCase(profile);
            var useCase = new LayerUseCase(profile, expressionUseCase, BlendShapeNames);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();

            expressionUseCase.Activate(profile.Expressions.Span[0]);
            useCase.UpdateWeights(0.016f);

            int smile = frame.FindExpressionHandle("smile");
            Assert.IsTrue(frame.IsSlotPresent(0, 0), "系1（slot 0）も同じ記録点で捕まる");
            Assert.IsTrue(frame.IsSlotValid(0, 0));
            Assert.AreEqual(1f, frame.GetSlotValues(0, 0)[0]);
            Assert.AreEqual(1, frame.GetSlotActiveExpressionCount(0, 0));
            Assert.AreEqual(smile, frame.GetSlotActiveExpressionHandle(0, 0, 0));
            Assert.AreEqual(1, frame.System1ActivatedCount);
            Assert.AreEqual(smile, frame.GetSystem1ActivatedHandle(0));
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsLayerWeightsAndParticipation()
        {
            var profile = BuildProfile();
            var user = new UserWrittenSource();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (1, user) });
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();

            useCase.SetLayerWeight("mouth", 0.25f);
            useCase.UpdateWeights(0.016f);

            Assert.AreEqual(1f, frame.GetLayerWeight(0));
            Assert.AreEqual(0.25f, frame.GetLayerWeight(1));
            Assert.IsFalse(frame.GetLayerParticipates(0), "一度も表情が入っていないレイヤーは合成に参加しない");
            Assert.IsTrue(frame.GetLayerParticipates(1), "入力源を持つレイヤーは参加する");
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsTriggerSourceActiveSetAndWeights()
        {
            var profile = BuildProfile();
            var trigger = new TestTriggerSource(profile);
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (0, trigger) });
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();

            trigger.TriggerOn("smile");
            useCase.UpdateWeights(0.016f);

            int smile = frame.FindExpressionHandle("smile");
            Assert.IsTrue(frame.IsSlotPresent(0, 1));
            Assert.AreEqual(1, frame.GetSlotActiveExpressionCount(0, 1));
            Assert.AreEqual(smile, frame.GetSlotActiveExpressionHandle(0, 1, 0));
            Assert.IsTrue(frame.SlotHasExpressionWeights(0, 1));
            Assert.IsTrue(frame.TryGetSlotExpressionWeight(0, 1, smile, out float weight));
            Assert.AreEqual(1f, weight, 1e-6f);
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsSuppressionOnlyStateSources()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            var state = new TestTriggerSource(profile);
            useCase.RegisterSuppressionStateSource(state);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();

            state.TriggerOn("smile");
            state.Tick(1f);
            useCase.UpdateWeights(0.016f);

            Assert.AreEqual(1, frame.StateSourceCount);
            Assert.AreEqual(1, frame.GetStateSourceActiveExpressionCount(0));
            Assert.AreEqual(frame.FindExpressionHandle("smile"), frame.GetStateSourceActiveExpressionHandle(0, 0));
            Assert.IsTrue(frame.TryGetStateSourceExpressionWeight(0, frame.FindExpressionHandle("smile"), out float w));
            Assert.AreEqual(1f, w, 1e-6f);
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_LateBoundSourceBeyondCapacity_GrowsFrameAndRecordsIt()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();
            Assert.AreEqual(1, frame.SlotsPerLayer);

            useCase.BindLateInputSource(1, "late", new UserWrittenSource());
            useCase.UpdateWeights(0.016f);

            Assert.GreaterOrEqual(frame.SlotsPerLayer, 2);
            Assert.IsTrue(frame.IsSlotPresent(1, 1));
            Assert.AreEqual("late", frame.GetSlotId(1, 1));
            useCase.Dispose();
        }

        [Test]
        public void StopSourceOutputCapture_AfterStop_FrameIsNoLongerUpdated()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();
            useCase.UpdateWeights(0.016f);

            useCase.StopSourceOutputCapture();
            useCase.UpdateWeights(0.016f);

            Assert.AreEqual(0L, frame.FrameIndex);
            Assert.IsNull(useCase.SourceOutputCaptureFrame);
            useCase.Dispose();
        }

        [Test]
        public void SetProfile_WhileCapturing_RelayoutsSameFrame()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            SourceOutputFrame frame = useCase.StartSourceOutputCapture();
            useCase.UpdateWeights(0.016f);
            int version = frame.LayoutVersion;

            var other = new FacialProfile("1.0",
                new[] { new LayerDefinition("only", 0, ExclusionMode.LastWins) },
                new[] { new Expression("x", "x", "only") });
            useCase.SetProfile(other, new[] { "a" });
            useCase.UpdateWeights(0.016f);

            Assert.AreSame(frame, useCase.SourceOutputCaptureFrame);
            Assert.AreNotEqual(version, frame.LayoutVersion);
            Assert.AreEqual(1, frame.LayerCount);
            Assert.AreEqual(1, frame.BlendShapeCount);
            Assert.AreEqual(0, frame.FindExpressionHandle("x"));
            Assert.AreEqual(1L, frame.FrameIndex);
            useCase.Dispose();
        }

        [Test]
        public void CreateDownstreamConfigSnapshot_CopiesSettingsReadByDownstream()
        {
            var profile = BuildProfile();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames);
            var gaze = new[]
            {
                new GazeChannelConfigSnapshot("gaze", lookUpAngle: 10f, lookDownAngle: 8f, outerYawAngle: 15f, innerYawAngle: 18f,
                    new[] { new GazeBiasConfigSnapshot("blink", 0.3f) }),
            };

            DownstreamConfigSnapshot snapshot = useCase.CreateDownstreamConfigSnapshot(gaze);

            CollectionAssert.AreEqual(BlendShapeNames, snapshot.BlendShapeNames);
            CollectionAssert.AreEqual(new[] { 0f, 0.2f, 0f }, snapshot.BaseValues);
            Assert.AreEqual(2, snapshot.Layers.Count);
            Assert.AreEqual("mouth", snapshot.Layers[1].Name);
            Assert.AreEqual(1, snapshot.Layers[1].Priority);
            Assert.AreEqual(ExclusionMode.Blend, snapshot.Layers[1].ExclusionMode);
            Assert.AreEqual(2, snapshot.Expressions.Count);
            Assert.AreEqual("smile", snapshot.Expressions[0].Id);
            Assert.AreEqual("emotion", snapshot.Expressions[0].Layer);
            Assert.AreEqual((LayerOverrideMask)(1 << 1), snapshot.Expressions[0].OverrideMask);
            CollectionAssert.AreEqual(new[] { "blink" }, snapshot.Expressions[0].SuppressedExpressionIds);
            Assert.AreEqual(1, snapshot.GazeChannels.Count);
            Assert.AreEqual(10f, snapshot.GazeChannels[0].LookUpAngle);
            Assert.AreEqual("blink", snapshot.GazeChannels[0].Biases[0].ExpressionId);
            Assert.AreEqual(0.3f, snapshot.GazeChannels[0].Biases[0].Amount);
            useCase.Dispose();
        }

        [Test]
        public void CreateDownstreamConfigSnapshot_SourceArraysChangedLater_SnapshotKeepsCopies()
        {
            var profile = BuildProfile();
            var names = (string[])BlendShapeNames.Clone();
            var useCase = new LayerUseCase(profile, new ExpressionUseCase(profile), names);
            var biases = new[] { new GazeBiasConfigSnapshot("blink", 0.3f) };
            var gaze = new[] { new GazeChannelConfigSnapshot("gaze", 1f, 2f, 3f, 4f, biases) };

            DownstreamConfigSnapshot snapshot = useCase.CreateDownstreamConfigSnapshot(gaze);
            names[0] = "changed";
            biases[0] = new GazeBiasConfigSnapshot("other", 1f);
            gaze[0] = null;

            Assert.AreEqual("bs_smile", snapshot.BlendShapeNames[0]);
            Assert.AreEqual("blink", snapshot.GazeChannels[0].Biases[0].ExpressionId);
            useCase.Dispose();
        }

        [Test]
        public void UpdateWeights_CapturingSteadyState_DoesNotAllocate()
        {
            var profile = BuildProfile();
            var trigger = new TestTriggerSource(profile);
            var expressionUseCase = new ExpressionUseCase(profile);
            var useCase = new LayerUseCase(profile, expressionUseCase, BlendShapeNames,
                new List<(int, IInputSource)> { (0, trigger), (1, new UserWrittenSource()) });
            useCase.RegisterSuppressionStateSource(new TestTriggerSource(profile));
            useCase.StartSourceOutputCapture();
            trigger.TriggerOn("smile");
            expressionUseCase.Activate(profile.Expressions.Span[1]);

            long allocated = Hidano.FacialControl.Tests.Shared.ManagedAllocationProbe.MeasureAllocatedBytes(
                () => useCase.UpdateWeights(0.016f), iterations: 120, warmupIterations: 4);

            Assert.AreEqual(0L, allocated, "記録中の毎フレーム処理はヒープ確保をしない");
            useCase.Dispose();
        }

        /// <summary>
        /// 下流（レイヤー合成と、その先で表情の適用度・active な表情を読む処理）が入力源から読む付随情報の一覧。
        /// 値と validity（<see cref="IInputSource.TryWriteValues"/>）のほかに、記録はこれらを残す（HID-584）。
        /// </summary>
        private static readonly string[] SideInformationReadByDownstream =
        {
            nameof(IInputSource.Type),
            nameof(IInputSource.ContributeMask),
            nameof(IBlendCoverageSource.ProvidesBlendCoverage),
            nameof(IBlendCoverageSource.WriteBlendCoverage),
            nameof(IExpressionWeightSource.TryGetExpressionWeight),
            nameof(ISuppressionAwareExpressionWeightSource.TryGetSuppressedExpressionWeight),
            nameof(IActiveExpressionIdSource.ActiveExpressionIds),
        };

        /// <summary>入力源の本体（Tick・値と validity・形と id）。付随情報には数えない。</summary>
        private static readonly string[] SourceCoreMembers =
        {
            nameof(IInputSource.Id),
            nameof(IInputSource.BlendShapeCount),
            nameof(IInputSource.Tick),
            nameof(IInputSource.TryWriteValues),
        };

        /// <summary>読まれたメンバーの名前を残す、付随情報をすべて出す入力源。</summary>
        private sealed class SideInformationSpySource : IInputSource, IBlendCoverageSource,
            ISuppressionAwareExpressionWeightSource, IActiveExpressionIdSource
        {
            private readonly BitArray _mask = new BitArray(new[] { true, true, false });
            private readonly string[] _active = { "smile" };

            public readonly HashSet<string> Read = new HashSet<string>(StringComparer.Ordinal);

            public string Id { get { Read.Add(nameof(Id)); return "spy"; } }
            public InputSourceType Type { get { Read.Add(nameof(Type)); return InputSourceType.ExpressionTrigger; } }
            public int BlendShapeCount { get { Read.Add(nameof(BlendShapeCount)); return BlendShapeNames.Length; } }
            public BitArray ContributeMask { get { Read.Add(nameof(ContributeMask)); return _mask; } }
            public bool ProvidesBlendCoverage { get { Read.Add(nameof(ProvidesBlendCoverage)); return true; } }
            public IReadOnlyList<string> ActiveExpressionIds { get { Read.Add(nameof(ActiveExpressionIds)); return _active; } }

            public void Tick(float deltaTime) => Read.Add(nameof(Tick));

            public bool TryWriteValues(Span<float> output)
            {
                Read.Add(nameof(TryWriteValues));
                output[0] = 0.5f;
                output[1] = 0.25f;
                return true;
            }

            public void WriteBlendCoverage(Span<float> coverage)
            {
                Read.Add(nameof(WriteBlendCoverage));
                coverage.Fill(0.5f);
            }

            public bool TryGetExpressionWeight(string expressionId, out float weight)
            {
                Read.Add(nameof(TryGetExpressionWeight));
                weight = expressionId == "smile" ? 0.5f : 0f;
                return expressionId == "smile";
            }

            public bool TryGetSuppressedExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight)
            {
                Read.Add(nameof(TryGetSuppressedExpressionWeight));
                return TryGetExpressionWeight(expressionId, out weight);
            }
        }

        private static HashSet<string> SideInformationReadIn(SideInformationSpySource spy)
        {
            var side = new HashSet<string>(spy.Read, StringComparer.Ordinal);
            side.ExceptWith(SourceCoreMembers);
            return side;
        }

        [Test]
        public void UpdateWeights_Capturing_RecordsEverySideInformationThatLiveDownstreamReads()
        {
            var profile = BuildProfile();

            // ライブ: 記録なしで合成し、下流の問い合わせ（表情の適用度）も通す。
            var liveSpy = new SideInformationSpySource();
            var live = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (0, liveSpy) });
            live.UpdateWeights(0.016f);
            live.UpdateWeights(0.016f);
            live.TryGetExpressionWeight("smile", out _);
            live.Dispose();

            // 記録: 同じ入力源の付随情報を記録点がすべて読んで残す。
            var capturedSpy = new SideInformationSpySource();
            var capturing = new LayerUseCase(profile, new ExpressionUseCase(profile), BlendShapeNames,
                new List<(int, IInputSource)> { (0, capturedSpy) });
            SourceOutputFrame frame = capturing.StartSourceOutputCapture();
            capturing.UpdateWeights(0.016f);

            HashSet<string> liveSide = SideInformationReadIn(liveSpy);
            HashSet<string> capturedSide = SideInformationReadIn(capturedSpy);
            Assert.That(liveSide, Is.SubsetOf(SideInformationReadByDownstream),
                "下流が一覧に無い付随情報を入力源から読んでいる。一覧と記録（SourceOutputFrame）に足すこと");
            Assert.That(capturedSide, Is.EquivalentTo(SideInformationReadByDownstream),
                "記録点は一覧の付随情報をすべて読んで残す");

            int smile = frame.FindExpressionHandle("smile");
            Assert.IsTrue(frame.IsSlotValid(0, 1));
            Assert.AreEqual(InputSourceType.ExpressionTrigger, frame.GetSlotType(0, 1));
            CollectionAssert.AreEqual(new[] { true, true, false }, frame.GetSlotContributeMask(0, 1).ToArray());
            Assert.IsTrue(frame.SlotProvidesCoverage(0, 1));
            Assert.IsTrue(frame.TryGetSlotExpressionWeight(0, 1, smile, out float weight));
            Assert.AreEqual(0.5f, weight, 1e-6f);
            Assert.AreEqual(1, frame.GetSlotActiveExpressionCount(0, 1));
            Assert.AreEqual(smile, frame.GetSlotActiveExpressionHandle(0, 1, 0));
            capturing.Dispose();
        }
    }
}
