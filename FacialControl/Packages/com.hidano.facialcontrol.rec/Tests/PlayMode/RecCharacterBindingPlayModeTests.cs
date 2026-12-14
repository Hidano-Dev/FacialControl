using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Application.UseCases;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.Playback;
using Hidano.FacialControl.Rec.Adapters.FileSystem;
using Hidano.FacialControl.Rec.Adapters.Playable;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.PlayMode
{
    [TestFixture]
    [MediumTest]
    public class RecCharacterBindingPlayModeTests : SizedTestFixture
    {
        private const string TestAssetName = "RecCharacterBindingPlayModeTestsAsset";

        private GameObject _gameObject;
        private TestCharacterProfileSO _characterSo;

        [TearDown]
        public void TearDown()
        {
            Time.captureDeltaTime = _previousCaptureDeltaTime;

            if (_gameObject != null)
            {
                UnityEngine.Object.DestroyImmediate(_gameObject);
                _gameObject = null;
            }

            if (_characterSo != null)
            {
                UnityEngine.Object.DestroyImmediate(_characterSo);
                _characterSo = null;
            }

            DeleteGeneratedRecordingAssets();
        }

        [SetUp]
        public void SetUp()
        {
            // 記録と再生のフレームの dt をそろえる（batchmode の deltaTime は極小で不安定）。
            _previousCaptureDeltaTime = Time.captureDeltaTime;
            Time.captureDeltaTime = FrameDeltaTime;
        }

        private const float FrameDeltaTime = 1f / 60f;
        private const int MaxWaitFrames = 600;
        private float _previousCaptureDeltaTime;

        [UnityTest]
        public IEnumerator RecordingAndPlayback_EndToEnd_ReplaysRecordedOutputWithoutReplacingSources()
        {
            // v2 の再生（HID-582）は入力源を差し替えず、記録した入力源ごとの出力を合成の同じ点へ流す。
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding,
                out FakeInputSourceRegistry registry, out FakeValueProvider valueProvider, out _);

            valueProvider.Publish(0f, 0.25f);
            Assert.That(binding.StartRecording("session"), Is.True);
            yield return WaitFrames(3);
            valueProvider.Publish(0f, 0.75f);
            yield return WaitFrames(3);
            binding.StopRecording();
            Assert.That(RecFileReader.TryReadRecording(binding.LastRecordingPath, out RecFrameRecording recorded), Is.True);
            Assert.That(recorded.FrameCount, Is.GreaterThanOrEqualTo(4));

            valueProvider.Publish(0f, 0f);
            Assert.That(binding.LoadRecording(binding.LastRecordingName), Is.True);
            bool completed = false;
            binding.Completed += () => completed = true;
            Assert.That(binding.StartPlayback(), Is.True);
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Playing));
            yield return null;

            Assert.That(Output(controller)[1], Is.EqualTo(0.25f), "記録の先頭の出力を再生する（ライブは 0）");
            Assert.That(registry.TryResolve(valueProvider.Id, out IInputSource resolved), Is.True);
            Assert.That(resolved, Is.SameAs(valueProvider), "入力源は差し替えない");

            yield return WaitUntilCompleted(binding);
            Assert.That(completed, Is.True);
            yield return null;
            Assert.That(Output(controller)[1], Is.EqualTo(0.75f), "完了後も停止まで最後のフレームを保つ");

            binding.StopPlayback();
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Idle));
            yield return null;
            Assert.That(Output(controller)[1], Is.EqualTo(0f), "停止後はライブの出力に戻る");
        }

        [UnityTest]
        public IEnumerator RecordingAndPlayback_ReplaysValueProviderAndExpressionStateFromFrameZero()
        {
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding,
                out _, out FakeValueProvider valueProvider, out Expression smile);

            valueProvider.Publish(0f, 0.2f);
            controller.Activate(smile);
            yield return null;
            Assert.That(binding.StartRecording("full-coverage"), Is.True);
            yield return WaitFrames(3);
            valueProvider.Publish(0f, 0.75f);
            yield return WaitFrames(3);
            binding.StopRecording();

            controller.Deactivate(smile);
            valueProvider.Publish(0f, 0f);
            yield return null;
            Assert.That(binding.LoadRecording("full-coverage"), Is.True);
            Assert.That(binding.StartPlayback(), Is.True);
            yield return null;

            // 系1 で Activate した表情（slot 0）も、値提供型（slot 1）も、記録の先頭から再生する。
            float[] output = Output(controller);
            Assert.That(output[0], Is.EqualTo(1f), "系1 の表情の出力");
            Assert.That(output[1], Is.EqualTo(0.2f), "値提供型の出力");
            binding.StopPlayback();
        }

        [UnityTest]
        public IEnumerator RecordingAndPlayback_DuplicateLayerNames_RecordsAndReplaysByLayerIndex()
        {
            // v2 はレイヤーを index で記録・再生するので、重複したレイヤー名でも録画・再生できる。
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out _, out _);
            var duplicateProfile = new FacialProfile(
                "1.0.0",
                new[]
                {
                    new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                    new LayerDefinition("emotion", 1, ExclusionMode.Blend),
                },
                new[] { new Expression("smile", "Smile", "emotion") });
            var values = new FakeValueProvider("input:dup", 2);
            values.Publish(0f, 0.5f);
            GetLayerUseCase(controller).Dispose();
            var layerUseCase = new LayerUseCase(duplicateProfile, new ExpressionUseCase(duplicateProfile), ReplayBlendShapeNames,
                new[] { (layerIdx: 1, source: (IInputSource)values) });
            SetControllerPrivateField(controller, "_layerUseCase", layerUseCase);
            Assert.That(controller.WeightInjectionGate.LayerNamesAreUnique, Is.False);

            Assert.That(binding.StartRecording("duplicate"), Is.True);
            yield return WaitFrames(3);
            binding.StopRecording();
            values.Publish(0f, 0f);

            Assert.That(binding.LoadRecording("duplicate"), Is.True);
            Assert.That(binding.StartPlayback(), Is.True);
            yield return null;

            Assert.That(Output(controller)[1], Is.EqualTo(0.5f));
            binding.StopPlayback();
        }

        [UnityTest]
        public IEnumerator StartPlayback_ControllerCannotReplay_FailsWithoutChangingTheLiveOutput()
        {
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out FakeValueProvider valueProvider, out _);
            valueProvider.Publish(0f, 0.5f);
            Assert.That(binding.StartRecording("cannot-replay"), Is.True);
            yield return WaitFrames(2);
            binding.StopRecording();
            Assert.That(binding.LoadRecording("cannot-replay"), Is.True);

            // レイヤー合成（LayerUseCase）が無い状態。FacialController が再生を始められないので失敗し、何も残さない。
            GetLayerUseCase(controller).Dispose();
            SetControllerPrivateField(controller, "_layerUseCase", null);

            LogAssert.Expect(LogType.Warning, new Regex("could not start replaying"));
            Assert.That(binding.StartPlayback(), Is.False);
            yield return null;

            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Idle));
            Assert.That(controller.IsReplayingSourceOutput, Is.False);
        }

        [UnityTest]
        public IEnumerator StartPlayback_RecordedLayerWeight_ReplaysWithoutSuspendingLiveWeights()
        {
            // 旧方式はレイヤー weight を注入するためにライブの weight 書込みを止めた。v2 は記録の weight で下流を計算し直すので、
            // ライブの weight は止めず、再生の出力にだけ記録の weight が効く。
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out FakeValueProvider valueProvider, out _);
            valueProvider.Publish(0f, 0.8f);
            controller.SetLayerWeight("emotion", 0.5f);
            Assert.That(binding.StartRecording("weight"), Is.True);
            yield return WaitFrames(3);
            binding.StopRecording();
            controller.SetLayerWeight("emotion", 1f);
            yield return null;
            Assert.That(Output(controller)[1], Is.EqualTo(0.8f).Within(1e-6f), "fixture: ライブは weight 1");

            Assert.That(binding.LoadRecording("weight"), Is.True);
            Assert.That(binding.StartPlayback(), Is.True);
            yield return null;

            Assert.That(Output(controller)[1], Is.EqualTo(0.4f).Within(1e-6f), "記録した weight 0.5 で合成し直す");
            Assert.That(controller.WeightInjectionGate.IsLiveWeightSuspended, Is.False, "ライブの weight は止めない");

            binding.StopPlayback();
            yield return null;
            Assert.That(Output(controller)[1], Is.EqualTo(0.8f).Within(1e-6f), "停止後はライブの weight に戻る");
        }

        [UnityTest]
        public IEnumerator StartPlayback_AfterControllerRegistryIsReplaced_LeavesEveryRegistryUntouched()
        {
            // 旧方式は registry の入力源を注入体へ置き換えたので、再初期化で registry が替わると置換先を追う必要があった。
            // v2 は registry に触らないので、どちらの registry も同じ入力源のまま。
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding,
                out FakeInputSourceRegistry oldRegistry, out FakeValueProvider valueProvider, out _);
            valueProvider.Publish(0f, 0.3f);
            Assert.That(binding.StartRecording("reinit"), Is.True);
            yield return WaitFrames(2);
            binding.StopRecording();

            var newRegistry = new FakeInputSourceRegistry();
            var newValues = new FakeValueProvider("input:values", 2);
            newRegistry.AddSource(newValues);
            SetControllerPrivateField(controller, "_inputSourceRegistry", newRegistry);

            Assert.That(binding.LoadRecording("reinit"), Is.True);
            Assert.That(binding.StartPlayback(), Is.True);
            yield return null;

            Assert.That(Output(controller)[1], Is.EqualTo(0.3f));
            Assert.That(newRegistry.TryResolve(newValues.Id, out IInputSource currentNew), Is.True);
            Assert.That(currentNew, Is.SameAs(newValues));
            Assert.That(oldRegistry.TryResolve(valueProvider.Id, out IInputSource currentOld), Is.True);
            Assert.That(currentOld, Is.SameAs(valueProvider));

            binding.StopPlayback();
            Assert.That(newRegistry.TryResolve(newValues.Id, out IInputSource afterStop), Is.True);
            Assert.That(afterStop, Is.SameAs(newValues));
        }

        [UnityTest]
        public IEnumerator StartRecording_SameNameTwice_KeepsBothFilesUnderDistinctPaths()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            Assert.That(binding.StartRecording("same"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            string firstPath = binding.LastRecordingPath;
            byte[] firstBytes = File.ReadAllBytes(firstPath);

            Assert.That(binding.StartRecording("same"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            string secondPath = binding.LastRecordingPath;
            yield return null;

            Assert.That(secondPath, Is.Not.EqualTo(firstPath));
            Assert.That(binding.LastRecordingName, Is.EqualTo("same-2"));
            Assert.That(File.ReadAllBytes(firstPath), Is.EqualTo(firstBytes));
            Assert.That(RecFileReader.TryReadRecording(firstPath, out _), Is.True);
            Assert.That(RecFileReader.TryReadRecording(secondPath, out _), Is.True);
        }

        [UnityTest]
        public IEnumerator GetRecordingNames_AfterRecordingTakes_ListsSavedTakesThatCanBeLoaded()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            Assert.That(binding.StartRecording("listed-a"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();

            Assert.That(binding.StartRecording("listed-b"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            yield return null;

            IReadOnlyList<string> names = binding.GetRecordingNames();

            Assert.That(names, Does.Contain("listed-a"));
            Assert.That(names, Does.Contain("listed-b"));
            Assert.That(binding.GetRecordings().Count, Is.EqualTo(names.Count));
            Assert.That(binding.LoadRecording(names[0]), Is.True);
        }

        [UnityTest]
        public IEnumerator GetRecordingNames_WhileRecording_ExcludesTheTakeInProgress()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out _, out _, out _, out _);

            Assert.That(binding.StartRecording("in-progress"), Is.True);

            // 出力ファイルはライタースレッドが開くので、開くまで待つ。
            for (int frame = 0; frame < 300 && binding.CurrentRecordingPath == null; frame++)
            {
                yield return null;
            }

            Assert.That(binding.CurrentRecordingPath, Is.Not.Null);
            Assert.That(File.Exists(binding.CurrentRecordingPath), Is.True);
            Assert.That(binding.GetRecordingNames(), Does.Not.Contain("in-progress"));

            binding.StopRecording();

            Assert.That(binding.GetRecordingNames(), Does.Contain("in-progress"));
        }

        [UnityTest]
        public IEnumerator LoadRecording_WithoutName_LoadsTheTakeThatWasJustRecorded()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            Assert.That(binding.StartRecording("reload"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();

            Assert.That(binding.StartRecording("reload"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            yield return null;

            Assert.That(binding.LoadRecording(), Is.True);
            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));
        }

        [UnityTest]
        public IEnumerator StartRecording_WithInjectedClockAndStartOffset_WritesOffsetAndWallClockMetadata()
        {
            // v2（HID-581）の時刻はフレーム番号と dt。注入した時計は実時刻での録画の長さ（メタデータ）にだけ使う。
            SetupHarness(out _, out RecCharacterBinding binding, out _, out _, out _, out _);
            var clock = new ManualRecClock();
            binding.RecordingClock = clock;
            binding.RecordingStartOffsetSeconds = 10d;

            Assert.That(binding.StartRecording("offset"), Is.True);
            Assert.That(clock.ResetCallCount, Is.EqualTo(1));
            Assert.That(binding.ElapsedSeconds, Is.EqualTo(10d), "フレームを記録する前は開始オフセットのまま");
            yield return null;
            yield return null;

            Assert.That(binding.ElapsedSeconds, Is.GreaterThan(10d), "記録したフレームの dt が足される");
            clock.ElapsedSeconds = 1d;
            binding.StopRecording();

            Assert.That(RecFileReader.TryReadRecording(binding.LastRecordingPath, out RecFrameRecording recording), Is.True);
            Assert.That(recording.StartOffsetSeconds, Is.EqualTo(10d));
            Assert.That(recording.WallClockSeconds, Is.EqualTo(1d));
            Assert.That(recording.FrameCount, Is.GreaterThan(0));
            Assert.That(recording.HasFooter, Is.True);
        }

        [UnityTest]
        public IEnumerator StartRecording_WithoutInjectedClockOrOffset_RecordsFramesFromZero()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out _, out _, out _, out _);

            Assert.That(binding.RecordingClock, Is.Null);
            Assert.That(binding.RecordingStartOffsetSeconds, Is.EqualTo(0d));
            Assert.That(binding.StartRecording("default-clock"), Is.True);
            yield return null;
            yield return null;
            binding.StopRecording();

            Assert.That(RecFileReader.TryReadRecording(binding.LastRecordingPath, out RecFrameRecording recording), Is.True);
            Assert.That(recording.StartOffsetSeconds, Is.EqualTo(0d));
            Assert.That(recording.FrameCount, Is.GreaterThan(0));
            Assert.That(recording.WallClockSeconds, Is.LessThan(10d));
            RecFrameCursor cursor = recording.CreateCursor();
            Assert.That(cursor.MoveNext(), Is.True);
            Assert.That(cursor.FrameIndex, Is.EqualTo(0));
        }

        [Test]
        public void RecordingStartOffsetSeconds_InvalidValue_ThrowsAndKeepsPreviousValue()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out _, out _, out _, out _);
            binding.RecordingStartOffsetSeconds = 2d;

            Assert.Throws<ArgumentOutOfRangeException>(() => binding.RecordingStartOffsetSeconds = -1d);
            Assert.Throws<ArgumentOutOfRangeException>(() => binding.RecordingStartOffsetSeconds = double.NaN);
            Assert.That(binding.RecordingStartOffsetSeconds, Is.EqualTo(2d));
        }

        [UnityTest]
        public IEnumerator Record_WithRecordingNameSet_SavesUnderRecordingNameAndLoadPlaysIt()
        {
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out FakeValueProvider valueProvider, out _);

            valueProvider.Publish(0f, 0.6f);
            binding.RecordingName = "ugui-take";
            binding.Record();
            Assert.That(binding.IsRecording, Is.True);
            yield return WaitFrames(2);
            binding.StopRecording();
            valueProvider.Publish(0f, 0f);

            Assert.That(binding.LastRecordingName, Is.EqualTo("ugui-take"));

            binding.Load();
            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));

            binding.Play();
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Playing));
            yield return null;

            Assert.That(Output(controller)[1], Is.EqualTo(0.6f));
            binding.StopPlayback();
        }

        [UnityTest]
        public IEnumerator Record_WithExplicitName_TakesPrecedenceOverRecordingName()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            binding.RecordingName = "ignored";
            binding.Record("explicit");
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            yield return null;

            Assert.That(binding.LastRecordingName, Is.EqualTo("explicit"));

            binding.Load("explicit");
            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));
        }

        [UnityTest]
        public IEnumerator Load_AfterRecordingNameCollision_LoadsTheNumberedTakeJustRecorded()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            binding.RecordingName = "repeat";
            binding.Record();
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            binding.Record();
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            yield return null;

            Assert.That(binding.LastRecordingName, Is.EqualTo("repeat-2"));

            binding.Load();

            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));
        }

        [UnityTest]
        public IEnumerator Load_WhileRecording_StopsAndLoadsTheTakeInProgress()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            binding.RecordingName = "in-progress";
            binding.Record();
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            binding.Record();
            bus.PublishTriggerOn(triggerSource.Id, "smile");

            binding.Load();
            yield return null;

            Assert.That(binding.IsRecording, Is.False);
            Assert.That(binding.LastRecordingName, Is.EqualTo("in-progress-2"));
            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));
        }

        [UnityTest]
        public IEnumerator Load_UnknownName_DiscardsPreviouslyLoadedTakeSoPlayDoesNotReplayIt()
        {
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out FakeValueProvider valueProvider, out _);

            valueProvider.Publish(0f, 0.6f);
            binding.Record("loaded-before");
            yield return WaitFrames(2);
            binding.StopRecording();
            valueProvider.Publish(0f, 0.1f);
            binding.Load("loaded-before");
            Assert.That(binding.LoadedRecordingPath, Is.Not.Null);

            LogAssert.Expect(LogType.Error, new Regex("did not exist"));
            binding.Load("missing-take");
            LogAssert.Expect(LogType.Warning, new Regex("no recording has been loaded"));
            binding.Play();
            yield return null;

            Assert.That(binding.LoadedRecordingPath, Is.Null);
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Idle));
            Assert.That(controller.IsReplayingSourceOutput, Is.False);
            Assert.That(Output(controller)[1], Is.EqualTo(0.1f), "古いテイクを再生せず、ライブの出力のまま");
        }

        [UnityTest]
        public IEnumerator Load_WithEmptyRecordingName_LoadsTheTakeThatWasJustRecorded()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            binding.RecordingName = null;
            Assert.That(binding.RecordingName, Is.Empty);
            Assert.That(binding.StartRecording("latest"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            yield return null;

            binding.Load();

            Assert.That(binding.LoadedRecordingPath, Is.EqualTo(binding.LastRecordingPath));
        }

        [UnityTest]
        public IEnumerator StartRecording_WhenOutputFileCannotBeCreated_StopsRecordingAndKeepsPreviousTake()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out _);

            Assert.That(binding.StartRecording("kept"), Is.True);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            binding.StopRecording();
            string keptPath = binding.LastRecordingPath;

            // 出力ファイルと同名のディレクトリを置き、ライタースレッドでのオープンを失敗させる。
            Assert.That(RecSidecarPath.TryBuildRecordingFilePath(TestAssetName, "blocked", out string blockedPath, out _), Is.True);
            Directory.CreateDirectory(blockedPath);
            LogAssert.Expect(LogType.Error, new Regex("could not open"));
            LogAssert.Expect(LogType.Warning, new Regex("could not be created"));

            Assert.That(binding.StartRecording("blocked"), Is.True);
            float deadline = Time.realtimeSinceStartup + 5f;
            while (binding.IsRecording && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Assert.That(binding.IsRecording, Is.False);
            Assert.That(binding.LastRecordingPath, Is.EqualTo(keptPath));
            Assert.That(binding.LastRecordingName, Is.EqualTo("kept"));
        }

        [UnityTest]
        public IEnumerator OnDisable_WhileRecording_FinalizesTheRecordingFile()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out FakeAnalogSource analogSource);

            Assert.That(binding.StartRecording("disable-stop"), Is.True);
            analogSource.Publish(0.1f, -0.2f);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            bus.PublishAnalog(analogSource.Id, 0.1f, -0.2f);

            _gameObject.SetActive(false);
            yield return null;

            Assert.That(binding.IsRecording, Is.False);
            Assert.That(binding.LastRecordingPath, Is.Not.Null.And.Not.Empty);
            Assert.That(RecFileReader.TryReadRecording(binding.LastRecordingPath, out _), Is.True);
        }

        [UnityTest]
        public IEnumerator OnDestroy_WhileRecording_FinalizesTheRecordingFile()
        {
            SetupHarness(out _, out RecCharacterBinding binding, out FakeObservationBus bus, out _, out TestTriggerSource triggerSource, out FakeAnalogSource analogSource);

            Assert.That(binding.StartRecording("destroy-stop"), Is.True);
            analogSource.Publish(0.35f, -0.15f);
            bus.PublishTriggerOn(triggerSource.Id, "smile");
            bus.PublishAnalog(analogSource.Id, 0.35f, -0.15f);

            GameObject host = _gameObject;
            _gameObject = null;
            UnityEngine.Object.Destroy(host);
            yield return null;

            // 出力ファイルはライタースレッドが開くため、パスは録画を閉じた後に確定している。
            string recordingPath = binding.LastRecordingPath;
            Assert.That(recordingPath, Is.Not.Null.And.Not.Empty);
            Assert.That(RecFileReader.TryReadRecording(recordingPath, out _), Is.True);
        }

        [UnityTest]
        public IEnumerator StopPlayback_LiveSourcesKeepRunningDuringPlayback_ResumesWithTheCurrentLiveState()
        {
            // v2 はライブの入力源を差し替えず回し続け、出力だけを再生の値にする。停止すると、その間のライブの操作
            // （トリガーの ON/OFF・値の変化）を反映したライブの出力にそのまま戻る。
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding,
                out FakeInputSourceRegistry registry, out FakeValueProvider valueProvider, out _);
            TestTriggerSource trigger = new TestTriggerSource("input:trigger");
            registry.AddSource(trigger);

            valueProvider.Publish(0f, 0.25f);
            Assert.That(binding.StartRecording("stop-preserve"), Is.True);
            yield return WaitFrames(2);
            binding.StopRecording();

            Assert.That(binding.LoadRecording("stop-preserve"), Is.True);
            Assert.That(binding.StartPlayback(), Is.True);
            yield return null;

            trigger.TriggerOn("smile");
            valueProvider.Publish(0f, 0.9f);
            yield return null;
            Assert.That(Output(controller)[1], Is.EqualTo(0.25f), "再生中はライブの値に左右されない");
            Assert.That(GetLayerUseCase(controller).LiveBlendedOutputSpan[1], Is.EqualTo(0.9f), "ライブは回り続ける");

            binding.StopPlayback();

            Assert.That(trigger.ActiveExpressionIds, Is.EqualTo(new[] { "smile" }), "再生中のライブの操作は保たれる");
            Assert.That(registry.TryResolve(valueProvider.Id, out IInputSource current), Is.True);
            Assert.That(current, Is.SameAs(valueProvider));
            Assert.That(Output(controller)[1], Is.EqualTo(0.9f), "停止した時点でライブの出力に戻る");

            trigger.TriggerOff("smile");
            Assert.That(trigger.ActiveExpressionIds, Is.Empty);
        }

        [UnityTest]
        public IEnumerator StartPlayback_WithOffset_StartsAtTheFrameAtTheOffset()
        {
            SetupReplayHarness(out FacialController controller, out RecCharacterBinding binding, out _, out FakeValueProvider valueProvider, out _);

            valueProvider.Publish(0f, 0.25f);
            Assert.That(binding.StartRecording("seek"), Is.True);
            yield return WaitFrames(3);
            valueProvider.Publish(0f, 0.75f);
            yield return WaitFrames(3);
            binding.StopRecording();
            valueProvider.Publish(0f, 0f);
            Assert.That(binding.LoadRecording("seek"), Is.True);

            LogAssert.Expect(LogType.Warning, new Regex("startOffsetSeconds"));
            Assert.That(binding.StartPlayback(-1d), Is.False);
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Idle));

            // 録画長を超える開始位置: 最初のフレームで最後のフレームを出して完了する（停止まで保つ）。
            bool completed = false;
            binding.Completed += () => completed = true;
            Assert.That(binding.StartPlayback(3600d), Is.True);
            Assert.That(binding.ElapsedSeconds, Is.EqualTo(3600d), "再生はフレーム境界から始まる");
            yield return null;

            Assert.That(completed, Is.True);
            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Completed));
            Assert.That(binding.ElapsedSeconds, Is.GreaterThan(3600d));
            Assert.That(Output(controller)[1], Is.EqualTo(0.75f));

            binding.StopPlayback();

            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Idle));
        }

        [UnityTest]
        public IEnumerator AnalogInjector_EndInjection_WithoutOriginal_UnregistersInjectedSource()
        {
            SetupHarness(out _, out _, out _, out FakeInputSourceRegistry registry, out _, out _);

            var injector = new RecAnalogInjector(registry);
            RecBaselineState baseline = CreateAnalogOnlyBaseline("input:orphan", 0.4f, -0.2f);

            Assert.That(injector.TryBeginInjection(baseline), Is.True);
            yield return null;

            Assert.That(registry.TryResolve("input:orphan", out IInputSource injectedSource), Is.True);
            Assert.That(injectedSource, Is.InstanceOf<IInjectedInputSource>());

            injector.EndInjection();
            yield return null;

            Assert.That(registry.TryResolve("input:orphan", out _), Is.False);
        }

        [UnityTest]
        public IEnumerator AnalogInjector_TryBeginInjection_WhenAnotherInjectedSourceAlreadyOccupiesId_LogsWarningAndSkips()
        {
            SetupHarness(out _, out _, out _, out FakeInputSourceRegistry registry, out _, out _);

            var occupiedSource = new StubInjectedInputSource("input:occupied", replacedSource: null);
            registry.AddSource(occupiedSource);

            var injector = new RecAnalogInjector(registry);
            RecBaselineState baseline = CreateAnalogOnlyBaseline("input:occupied", 0.6f, -0.3f);

            LogAssert.Expect(
                LogType.Warning,
                new Regex("analog.*'input:occupied'"));

            Assert.That(injector.TryBeginInjection(baseline), Is.True);
            yield return null;

            Assert.That(registry.TryResolve("input:occupied", out IInputSource resolvedSource), Is.True);
            Assert.That(resolvedSource, Is.SameAs(occupiedSource));
        }

        [UnityTest]
        public IEnumerator AnalogInjector_EndInjection_WhenCurrentEntryWasReplaced_PreservesLaterOccupant()
        {
            SetupHarness(out _, out _, out _, out FakeInputSourceRegistry registry, out _, out _);

            var originalSource = new FakeAnalogSource("input:analog", 2);
            registry.AddSource(originalSource);

            var injectorA = new RecAnalogInjector(registry);
            RecBaselineState baseline = CreateAnalogOnlyBaseline("input:analog", 0.1f, -0.4f);

            Assert.That(injectorA.TryBeginInjection(baseline), Is.True);
            Assert.That(registry.TryResolve("input:analog", out IInputSource injectorASource), Is.True);
            Assert.That(injectorASource, Is.InstanceOf<IInjectedInputSource>());

            var injectorBSource = new StubInjectedInputSource("input:analog", originalSource);
            registry.Replace(AdapterSlug.Parse("input"), "analog", injectorBSource);

            LogAssert.Expect(
                LogType.Warning,
                new Regex("analog.*'input:analog'"));

            injectorA.EndInjection();
            yield return null;

            Assert.That(registry.TryResolve("input:analog", out IInputSource resolvedSource), Is.True);
            Assert.That(resolvedSource, Is.SameAs(injectorBSource));
        }

        private void SetupHarness(
            out FacialController controller,
            out RecCharacterBinding binding,
            out FakeObservationBus bus,
            out FakeInputSourceRegistry registry,
            out TestTriggerSource triggerSource,
            out FakeAnalogSource analogSource)
        {
            _gameObject = new GameObject("RecCharacterBindingPlayModeTestsHost");
            _gameObject.AddComponent<Animator>();

            controller = _gameObject.AddComponent<FacialController>();
            binding = _gameObject.AddComponent<RecCharacterBinding>();
            binding.FacialController = controller;

            _characterSo = ScriptableObject.CreateInstance<TestCharacterProfileSO>();
            _characterSo.name = TestAssetName;
            controller.CharacterSO = _characterSo;

            FacialProfile profile = CreateProfile();
            bus = new FakeObservationBus();
            registry = new FakeInputSourceRegistry();
            triggerSource = new TestTriggerSource("input:trigger");
            analogSource = new FakeAnalogSource("input:gaze", 2);
            registry.AddSource(triggerSource);
            registry.AddSource(analogSource);

            // 4 ポート注入は all-or-nothing の事前検査で系1（ExpressionActivationGate）と値提供型（BlendShapeCount > 0）
            // の準備も要求するため、初期化済みコントローラと同じ面を揃える。
            var expressionUseCase = new ExpressionUseCase(profile);
            expressionUseCase.SetActivationObserver(bus);
            // 5 ポート確立は weight gate（FacialController.WeightInjectionGate = LayerUseCase）の解決も要求する。
            var layerUseCase = new LayerUseCase(profile, expressionUseCase, new[] { "Smile" });

            SetControllerPrivateField(controller, "_isInitialized", true);
            SetControllerPrivateField(controller, "_currentProfile", (FacialProfile?)profile);
            SetControllerPrivateField(controller, "_blendShapeNames", new[] { "Smile" });
            SetControllerPrivateField(controller, "_expressionUseCase", expressionUseCase);
            SetControllerPrivateField(controller, "_layerUseCase", layerUseCase);
            SetControllerPrivateField(controller, "_inputObservationBus", bus);
            SetControllerPrivateField(controller, "_inputSourceRegistry", registry);
        }

        private void SetupFullCoverageHarness(
            out FacialController controller,
            out RecCharacterBinding binding,
            out FakeObservationBus bus,
            out FakeInputSourceRegistry registry,
            out FakeValueProvider valueProvider,
            out Expression expression)
        {
            _gameObject = new GameObject("RecCharacterBindingFullCoverageHost");
            _gameObject.AddComponent<Animator>();

            controller = _gameObject.AddComponent<FacialController>();
            binding = _gameObject.AddComponent<RecCharacterBinding>();
            binding.FacialController = controller;

            _characterSo = ScriptableObject.CreateInstance<TestCharacterProfileSO>();
            _characterSo.name = TestAssetName;
            controller.CharacterSO = _characterSo;

            var profile = new FacialProfile(
                "1.0.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[] { new Expression("smile", "Smile", "emotion") });
            expression = profile.FindExpressionById("smile").Value;
            bus = new FakeObservationBus();
            registry = new FakeInputSourceRegistry();
            valueProvider = new FakeValueProvider("input:values", 1);
            registry.AddSource(valueProvider);

            var expressionUseCase = new ExpressionUseCase(profile);
            expressionUseCase.SetActivationObserver(bus);
            var layerUseCase = new LayerUseCase(
                profile,
                expressionUseCase,
                new[] { "Smile" },
                new[] { (layerIdx: 0, source: (IInputSource)valueProvider) });

            SetControllerPrivateField(controller, "_isInitialized", true);
            SetControllerPrivateField(controller, "_currentProfile", (FacialProfile?)profile);
            SetControllerPrivateField(controller, "_blendShapeNames", new[] { "Smile" });
            SetControllerPrivateField(controller, "_expressionUseCase", expressionUseCase);
            SetControllerPrivateField(controller, "_layerUseCase", layerUseCase);
            SetControllerPrivateField(controller, "_inputObservationBus", bus);
            SetControllerPrivateField(controller, "_inputSourceRegistry", registry);
        }

        private static readonly string[] ReplayBlendShapeNames = { "Smile", "Open" };

        /// <summary>
        /// v2 の再生（HID-582）用のハーネス。レイヤー emotion に、系1 の表情 smile（Smile = 1）と
        /// 値提供型の入力源（Open に値を書く）をつなぐ。
        /// </summary>
        private void SetupReplayHarness(
            out FacialController controller,
            out RecCharacterBinding binding,
            out FakeInputSourceRegistry registry,
            out FakeValueProvider valueProvider,
            out Expression smile)
        {
            _gameObject = new GameObject("RecCharacterBindingReplayHost");
            _gameObject.AddComponent<Animator>();

            controller = _gameObject.AddComponent<FacialController>();
            binding = _gameObject.AddComponent<RecCharacterBinding>();
            binding.FacialController = controller;

            _characterSo = ScriptableObject.CreateInstance<TestCharacterProfileSO>();
            _characterSo.name = TestAssetName;
            controller.CharacterSO = _characterSo;

            var profile = new FacialProfile(
                "1.0.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[]
                {
                    new Expression("smile", "Smile", "emotion", 0f, TransitionCurve.Linear,
                        new[] { new BlendShapeMapping("Smile", 1f) }),
                });
            smile = profile.FindExpressionById("smile").Value;
            var bus = new FakeObservationBus();
            registry = new FakeInputSourceRegistry();
            valueProvider = new FakeValueProvider("input:values", ReplayBlendShapeNames.Length);
            registry.AddSource(valueProvider);

            var expressionUseCase = new ExpressionUseCase(profile);
            expressionUseCase.SetActivationObserver(bus);
            var layerUseCase = new LayerUseCase(
                profile,
                expressionUseCase,
                ReplayBlendShapeNames,
                new[] { (layerIdx: 0, source: (IInputSource)valueProvider) });

            SetControllerPrivateField(controller, "_isInitialized", true);
            SetControllerPrivateField(controller, "_currentProfile", (FacialProfile?)profile);
            SetControllerPrivateField(controller, "_blendShapeNames", ReplayBlendShapeNames);
            SetControllerPrivateField(controller, "_expressionUseCase", expressionUseCase);
            SetControllerPrivateField(controller, "_layerUseCase", layerUseCase);
            SetControllerPrivateField(controller, "_inputObservationBus", bus);
            SetControllerPrivateField(controller, "_inputSourceRegistry", registry);
        }

        /// <summary>FacialController が直近の LateUpdate で書き出した BlendShape 値（再生中は再生の値）。</summary>
        private static float[] Output(FacialController controller)
        {
            return GetLayerUseCase(controller).BlendedOutputSpan.ToArray();
        }

        private static IEnumerator WaitFrames(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                yield return null;
            }
        }

        private static IEnumerator WaitUntilCompleted(RecCharacterBinding binding)
        {
            for (int i = 0; i < MaxWaitFrames && binding.PlaybackState != RecPlaybackState.Completed; i++)
            {
                yield return null;
            }

            Assert.That(binding.PlaybackState, Is.EqualTo(RecPlaybackState.Completed), "timed out waiting for playback completion");
        }

        private static LayerUseCase GetLayerUseCase(FacialController controller)
        {
            FieldInfo field = typeof(FacialController).GetField("_layerUseCase", BindingFlags.Instance | BindingFlags.NonPublic);
            return (LayerUseCase)field.GetValue(controller);
        }

        private static void DeleteGeneratedRecordingAssets()
        {
            string recordingsDirectory = Path.Combine(
                UnityEngine.Application.streamingAssetsPath,
                FacialCharacterProfileSO.StreamingAssetsRootFolder,
                TestAssetName,
                RecSidecarPath.RecordingsFolderName);
            if (!Directory.Exists(recordingsDirectory))
            {
                return;
            }

            foreach (string filePath in Directory.GetFiles(recordingsDirectory))
            {
                File.Delete(filePath);

                string metaFilePath = filePath + ".meta";
                if (File.Exists(metaFilePath))
                {
                    File.Delete(metaFilePath);
                }
            }

            // オープン失敗を再現するために置いた「出力ファイルと同名のディレクトリ」も消す。
            foreach (string directoryPath in Directory.GetDirectories(recordingsDirectory))
            {
                Directory.Delete(directoryPath, true);
            }
        }

        private static FacialProfile CreateProfile()
        {
            return new FacialProfile(
                "1.0.0",
                new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                new[] { new Expression("smile", "Smile", "emotion") });
        }

        private static RecBaselineState CreateAnalogOnlyBaseline(string sourceId, params float[] axes)
        {
            return new RecBaselineState(
                Array.Empty<RecBaselineState.TriggerEntry>(),
                new[]
                {
                    new RecBaselineState.AnalogEntry(sourceId, axes),
                });
        }

        /// <summary>
        /// FacialController の初期化済み状態を公開 API だけで再現する手段（CharacterSO からの実初期化を
        /// 伴わない差し替え）が無いため、テスト準備としてのみ private フィールドを注入する。assert は公開 API の観測結果に限る。
        /// </summary>
        private static void SetControllerPrivateField(FacialController controller, string fieldName, object value)
        {
            FieldInfo field = typeof(FacialController).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Missing private field '{fieldName}'.");
            field.SetValue(controller, value);
        }

        private sealed class FakeObservationBus : Hidano.FacialControl.Domain.Adapters.IFacialInputObservationBus
        {
            private Hidano.FacialControl.Domain.Adapters.IFacialInputObserver _observer;

            public bool HasObservers => _observer != null;

            public void Subscribe(Hidano.FacialControl.Domain.Adapters.IFacialInputObserver observer)
            {
                _observer = observer;
            }

            public void Unsubscribe(Hidano.FacialControl.Domain.Adapters.IFacialInputObserver observer)
            {
                if (ReferenceEquals(_observer, observer))
                {
                    _observer = null;
                }
            }

            public void OnTriggerOn(string sourceId, string expressionId)
            {
                _observer?.OnTriggerOn(sourceId, expressionId);
            }

            public void OnTriggerOff(string sourceId, string expressionId)
            {
                _observer?.OnTriggerOff(sourceId, expressionId);
            }

            public void PublishAnalogSample(string sourceId, ReadOnlySpan<float> axes)
            {
                _observer?.OnAnalogSample(sourceId, axes);
            }

            public void PublishValueProviderSample(string sourceId, in ValueProviderSample sample)
            {
                _observer?.OnValueProviderSample(sourceId, in sample);
            }

            public void OnExpressionActivated(string sourceId, string expressionId)
            {
                _observer?.OnExpressionActivated(sourceId, expressionId);
            }

            public void OnExpressionDeactivated(string sourceId, string expressionId)
            {
                _observer?.OnExpressionDeactivated(sourceId, expressionId);
            }

            public void OnLayerWeightSample(string layerName, float weight) { _observer?.OnLayerWeightSample(layerName, weight); }

            public void PublishTriggerOn(string sourceId, string expressionId)
            {
                OnTriggerOn(sourceId, expressionId);
            }

            public void PublishAnalog(string sourceId, params float[] axes)
            {
                PublishAnalogSample(sourceId, axes);
            }
        }

        private sealed class FakeInputSourceRegistry : IInputSourceRegistry
        {
            private readonly Dictionary<string, IInputSource> _sources = new Dictionary<string, IInputSource>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<Action<IInputSource>>> _handlers = new Dictionary<string, List<Action<IInputSource>>>(StringComparer.Ordinal);
            private readonly List<string> _registeredIds = new List<string>();

            public IReadOnlyList<string> RegisteredIds => _registeredIds;

            public void AddSource(IInputSource source)
            {
                _sources[source.Id] = source;
                if (!_registeredIds.Contains(source.Id))
                {
                    _registeredIds.Add(source.Id);
                }
            }

            public void Register(AdapterSlug slug, IInputSource source)
            {
                Register(slug, string.Empty, source);
            }

            public void Replace(AdapterSlug slug, IInputSource source)
            {
                Replace(slug, string.Empty, source);
            }

            public void Register(AdapterSlug slug, string sub, IInputSource source)
            {
                Set(ComposeId(slug, sub), source);
            }

            public void Replace(AdapterSlug slug, string sub, IInputSource source)
            {
                Set(ComposeId(slug, sub), source);
            }

            public void Unregister(AdapterSlug slug)
            {
                Unregister(slug, string.Empty);
            }

            public void Unregister(AdapterSlug slug, string sub)
            {
                string id = ComposeId(slug, sub);
                _sources.Remove(id);
                _registeredIds.Remove(id);
                Publish(id, null);
            }

            public bool TryResolve(string layerInputSourceId, out IInputSource source)
            {
                return _sources.TryGetValue(layerInputSourceId, out source);
            }

            public void Subscribe(string id, Action<IInputSource> handler)
            {
                if (string.IsNullOrEmpty(id) || handler == null)
                {
                    return;
                }

                if (!_handlers.TryGetValue(id, out List<Action<IInputSource>> handlers))
                {
                    handlers = new List<Action<IInputSource>>();
                    _handlers.Add(id, handlers);
                }

                handlers.Add(handler);
            }

            private void Set(string id, IInputSource source)
            {
                _sources[id] = source;
                if (!_registeredIds.Contains(id))
                {
                    _registeredIds.Add(id);
                }

                Publish(id, source);
            }

            private void Publish(string id, IInputSource source)
            {
                if (!_handlers.TryGetValue(id, out List<Action<IInputSource>> handlers))
                {
                    return;
                }

                for (int i = 0; i < handlers.Count; i++)
                {
                    handlers[i]?.Invoke(source);
                }
            }

            private static string ComposeId(AdapterSlug slug, string sub)
            {
                return string.IsNullOrEmpty(sub)
                    ? slug.Value
                    : slug.Value + ":" + sub;
            }
        }

        private sealed class FakeAnalogSource : IInputSource, IAnalogInputSource
        {
            private readonly float[] _axes;

            public FakeAnalogSource(string id, int axisCount)
            {
                Id = id;
                Type = InputSourceType.ValueProvider;
                BlendShapeCount = 0;
                AxisCount = axisCount;
                _axes = new float[axisCount];
                IsValid = true;
            }

            public string Id { get; }

            public InputSourceType Type { get; }

            public int BlendShapeCount { get; }

            public BitArray ContributeMask { get; } = new BitArray(0);

            public bool IsValid { get; private set; }

            public int AxisCount { get; }

            public void Publish(params float[] axes)
            {
                for (int i = 0; i < _axes.Length; i++)
                {
                    _axes[i] = i < axes.Length ? axes[i] : 0f;
                }
            }

            public void Tick(float deltaTime)
            {
            }

            public bool TryWriteValues(Span<float> output)
            {
                return false;
            }

            public bool TryReadScalar(out float value)
            {
                if (!IsValid || _axes.Length == 0)
                {
                    value = 0f;
                    return false;
                }

                value = _axes[0];
                return true;
            }

            public bool TryReadVector2(out float x, out float y)
            {
                if (!IsValid || _axes.Length < 2)
                {
                    x = 0f;
                    y = 0f;
                    return false;
                }

                x = _axes[0];
                y = _axes[1];
                return true;
            }

            public bool TryReadAxes(Span<float> output)
            {
                if (!IsValid || output.Length < _axes.Length)
                {
                    return false;
                }

                _axes.AsSpan().CopyTo(output);
                return true;
            }
        }

        private sealed class FakeValueProvider : ValueProviderInputSourceBase
        {
            private readonly float[] _values;

            public FakeValueProvider(string id, int blendShapeCount)
                : base(InputSourceId.Parse(id), blendShapeCount)
            {
                _values = new float[blendShapeCount];
            }

            public void Publish(params float[] values)
            {
                for (int i = 0; i < _values.Length; i++)
                {
                    _values[i] = i < values.Length ? values[i] : 0f;
                }
            }

            public override bool TryWriteValues(Span<float> output)
            {
                if (output.Length < _values.Length)
                {
                    return false;
                }

                _values.AsSpan().CopyTo(output);
                return true;
            }
        }

        private sealed class StubInjectedInputSource : IInputSource, IInjectedInputSource
        {
            public StubInjectedInputSource(string id, IInputSource replacedSource)
            {
                Id = id;
                ReplacedSource = replacedSource;
            }

            public string Id { get; }

            public InputSourceType Type => InputSourceType.ValueProvider;

            public int BlendShapeCount => 0;

            public BitArray ContributeMask { get; } = new BitArray(0);

            public IInputSource ReplacedSource { get; }

            public void Tick(float deltaTime)
            {
            }

            public bool TryWriteValues(Span<float> output)
            {
                return false;
            }
        }

        private sealed class TestTriggerSource : ExpressionTriggerInputSourceBase
        {
            public TestTriggerSource(string id)
                : base(
                    InputSourceId.Parse(id),
                    0,
                    4,
                    ExclusionMode.LastWins,
                    Array.Empty<string>(),
                    CreateProfile())
            {
            }

            private static FacialProfile CreateProfile()
            {
                return new FacialProfile(
                    "1.0.0",
                    new[] { new LayerDefinition("emotion", 0, ExclusionMode.LastWins) },
                    new[] { new Expression("smile", "Smile", "emotion") });
            }
        }

        private sealed class TestCharacterProfileSO : FacialCharacterProfileSO
        {
            public override FacialProfile LoadProfile()
            {
                return CreateProfile();
            }
        }

        private sealed class ManualRecClock : IRecClock
        {
            public double ElapsedSeconds { get; set; }

            public int ResetCallCount { get; private set; }

            public void Reset()
            {
                ResetCallCount++;
                ElapsedSeconds = 0d;
            }
        }
    }
}
