#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.Json.Dto;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Adapters.Playable;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Timeline.Adapters;
using Hidano.FacialControl.Timeline.Tracks;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Tests.PlayMode
{
    /// <summary>
    /// 往復検証（Medium）の fixture。シナリオの .fcrec を書き、Profile SO をアセット化して REC Export まで行い、
    /// REC 再生のキャラクターと Timeline 再生のキャラクターで毎フレームの出力を記録する。
    /// </summary>
    /// <remarks>
    /// <para>生成物は <c>Assets/RecEquivalence_{guid}/</c> と、REC 再生が読む StreamingAssets のサイドカー
    /// （<c>StreamingAssets/FacialControl/{Profile 名}/</c>）に置き、<see cref="Dispose"/> で消す。</para>
    /// <para>どちらのキャラクターも同じ Profile SO・同じメッシュ・同じ目ボーンで作る。REC 再生側には Director / Receiver を置かず、
    /// Timeline 側には <see cref="RecCharacterBinding"/> を置かない。</para>
    /// </remarks>
    internal sealed class RecTimelineEquivalenceFixture : IDisposable
    {
        public const string RecordingName = "equivalence";

        /// <summary>1 フレームの dt の下限（フレーム数の上限の見積もりに使う）。</summary>
        private const double MinimumFrameSeconds = 1d / 144d;

        private readonly string _folderPath;
        private readonly string _sidecarCharacterFolder;
        private readonly List<EquivalenceCharacter> _characters = new List<EquivalenceCharacter>();

        private RecTimelineEquivalenceFixture(
            string folderPath,
            string sidecarCharacterFolder,
            RecEquivalenceScenario scenario,
            FacialCharacterProfileSO profileAsset,
            TimelineAsset timeline)
        {
            _folderPath = folderPath;
            _sidecarCharacterFolder = sidecarCharacterFolder;
            Scenario = scenario;
            ProfileAsset = profileAsset;
            Timeline = timeline;
        }

        public RecEquivalenceScenario Scenario { get; }

        public FacialCharacterProfileSO ProfileAsset { get; }

        /// <summary>REC Export した TimelineAsset。ライブ録画の fixture では <see cref="ExportRecording"/> までは null。</summary>
        public TimelineAsset Timeline { get; private set; }

        public static IReadOnlyList<EquivalenceChannel> Channels()
        {
            var channels = new List<EquivalenceChannel>();
            for (int i = 0; i < RecEquivalenceSpec.MeshBlendShapes.Length; i++)
            {
                channels.Add(new EquivalenceChannel(RecEquivalenceSpec.MeshBlendShapes[i], EquivalenceChannelKind.BlendShape));
            }

            channels.Add(new EquivalenceChannel(RecEquivalenceSpec.LeftEyeName, EquivalenceChannelKind.BoneRotation));
            channels.Add(new EquivalenceChannel(RecEquivalenceSpec.RightEyeName, EquivalenceChannelKind.BoneRotation));
            return channels;
        }

        public static RecTimelineEquivalenceFixture Create(RecEquivalenceScenario scenario)
        {
            if (scenario == null)
            {
                throw new ArgumentNullException(nameof(scenario));
            }

            string guid = Guid.NewGuid().ToString("N");
            string folderName = "RecEquivalence_" + guid;
            AssetDatabase.CreateFolder("Assets", folderName);
            string folderPath = "Assets/" + folderName;

            var profileAsset = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            profileAsset.name = "RecEquivalenceProfile_" + guid;
            ConfigureProfile(profileAsset, scenario.Profile);
            AssetDatabase.CreateAsset(profileAsset, folderPath + "/" + profileAsset.name + ".asset");

            string recordingPath = Path.GetFullPath(folderPath + "/recording.fcrec");
            RecFixtureWriter.Write(recordingPath, scenario.Timeline);

            if (!RecSidecarPath.TryBuildRecordingFilePath(profileAsset.CharacterAssetName, RecordingName, out string sidecarPath, out string error))
            {
                AssetDatabase.DeleteAsset(folderPath);
                throw new InvalidOperationException("fixture: REC のサイドカーのパスを作れません: " + error);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(sidecarPath));
            File.Copy(recordingPath, sidecarPath, true);
            string sidecarCharacterFolder = Path.GetDirectoryName(Path.GetDirectoryName(sidecarPath));
            AssetDatabase.Refresh();

            if (!RecToTimelineExporter.TryExportTimelineAsset(
                    recordingPath,
                    profileAsset,
                    folderPath + "/Exported.playable",
                    out RecToTimelineExporter.ExportResult result))
            {
                DeleteSidecar(sidecarCharacterFolder);
                AssetDatabase.DeleteAsset(folderPath);
                throw new InvalidOperationException("fixture: REC Export に失敗しました。");
            }

            return new RecTimelineEquivalenceFixture(folderPath, sidecarCharacterFolder, scenario, profileAsset, result.Timeline);
        }

        /// <summary>
        /// ライブ録画（HID-549）用の fixture を作る。Profile SO だけをアセット化し、.fcrec と TimelineAsset は作らない
        /// （<see cref="CaptureLiveRecording"/> で録画し、<see cref="ExportRecording"/> で Export する）。
        /// </summary>
        public static RecTimelineEquivalenceFixture CreateForLiveRecording(RecEquivalenceScenario scenario)
        {
            if (scenario == null)
            {
                throw new ArgumentNullException(nameof(scenario));
            }

            string guid = Guid.NewGuid().ToString("N");
            string folderName = "RecEquivalence_" + guid;
            AssetDatabase.CreateFolder("Assets", folderName);
            string folderPath = "Assets/" + folderName;

            var profileAsset = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            profileAsset.name = "RecEquivalenceProfile_" + guid;
            ConfigureProfile(profileAsset, scenario.Profile);
            AssetDatabase.CreateAsset(profileAsset, folderPath + "/" + profileAsset.name + ".asset");

            if (!RecSidecarPath.TryBuildRecordingFilePath(profileAsset.CharacterAssetName, LiveRecordingName, out string sidecarPath, out string error))
            {
                AssetDatabase.DeleteAsset(folderPath);
                throw new InvalidOperationException("fixture: REC のサイドカーのパスを作れません: " + error);
            }

            string sidecarCharacterFolder = Path.GetDirectoryName(Path.GetDirectoryName(sidecarPath));
            return new RecTimelineEquivalenceFixture(folderPath, sidecarCharacterFolder, scenario, profileAsset, null);
        }

        /// <summary>ライブ録画のテイク名。</summary>
        public const string LiveRecordingName = "live";

        /// <summary>ライブ録画の前に、基準の入力（押したままの表情など）の遷移を収めるフレーム数（1/60 秒刻み）。</summary>
        private const int LiveSettleFrames = 60;

        /// <summary>
        /// ライブ録画の記録クロックを、フレームの時刻よりこの秒数だけ手前にする。録画した出来事はフレームの間（直前のフレームの後）に
        /// 起きた扱いになり、REC 再生は同じフレームで注入し、Timeline の Clip の境界はフレームの時刻ちょうどに乗らない
        /// （シナリオの <see cref="RecEquivalenceScenarioBuilder.OffGrid"/> と同じ理由）。
        /// </summary>
        private const double LiveClockLeadSeconds = 0.0004d;

        /// <summary>
        /// <paramref name="recordingPath"/> の .fcrec を REC Export し、<see cref="Timeline"/> にする。
        /// </summary>
        public void ExportRecording(string recordingPath)
        {
            if (Timeline != null)
            {
                throw new InvalidOperationException("fixture: Timeline は Export 済みです。");
            }

            AssetDatabase.Refresh();
            if (!RecToTimelineExporter.TryExportTimelineAsset(
                    recordingPath,
                    ProfileAsset,
                    _folderPath + "/Exported.playable",
                    out RecToTimelineExporter.ExportResult result))
            {
                throw new InvalidOperationException("fixture: REC Export に失敗しました（" + recordingPath + "）。");
            }

            Timeline = result.Timeline;
        }

        /// <summary>
        /// 実際の入力源（Profile SO の Fake binding が registry に登録した trigger / Analog / 目線 / 値提供型と、レイヤー weight）へ
        /// シナリオの入力を流しながら <see cref="RecCharacterBinding"/> で録画し、録画中の毎フレームの出力（ライブ出力）を記録する。
        /// 録画したテイクの名前は <see cref="LiveRecordingName"/> で、保存先のパスを返す。
        /// </summary>
        /// <remarks>
        /// <para>フレームの刻みと記録・出力の時刻は <see cref="CaptureRecPlayback"/> と同じに組む: 録画を始めたフレームの出力を時刻 0、
        /// 以後のフレーム k の出力を、そのフレームまでの dt の和（REC 再生の経過時間と同じ足し方）の時刻とする。
        /// 入力はフレーム k の Update の後（LateUpdate の前）に、時刻がフレーム k の時刻以下のものを流す。REC 再生がフレーム k の Update で
        /// 注入するのと同じフレームに効く。</para>
        /// <para>記録クロックはフレームの時刻を <see cref="LiveClockLeadSeconds"/> だけ手前にした値（実時間の Stopwatch は使わない）。</para>
        /// <para>録画の前に基準の入力を流して <see cref="LiveSettleFrames"/> フレーム待つ（録画開始時に遷移の途中だと、REC の基準で
        /// 再現できない状態から始まるため）。</para>
        /// </remarks>
        public IEnumerator CaptureLiveRecording(RecEquivalenceFrameStepMode stepMode, EquivalenceFrameTrace trace, Action<string> onRecorded)
        {
            EquivalenceCharacter character = Spawn(withRecBinding: true, withTimeline: false);
            Time.captureDeltaTime = 1f / 60f;
            yield return null;
            yield return null;

            var driver = new RecEquivalenceLiveInputDriver(character.Controller, Scenario.Timeline);
            driver.ApplyBaseline();
            for (int i = 0; i < LiveSettleFrames; i++)
            {
                yield return null;
            }

            var step = new RecEquivalenceFrameStep(stepMode);
            Time.captureDeltaTime = step.NextDelta();
            yield return null;
            yield return null;

            RecCharacterBinding binding = character.RecBinding;
            var clock = new LiveFrameClock(LiveClockLeadSeconds);
            binding.RecordingClock = clock;
            if (!binding.StartRecording(LiveRecordingName))
            {
                throw new InvalidOperationException("fixture: ライブ録画の開始に失敗しました。");
            }

            int maxFrames = MaxFrames();
            double elapsed = 0d;
            bool stopping = false;
            var values = new float[trace.Stride];
            for (int frame = 0; ; frame++)
            {
                if (frame > maxFrames)
                {
                    throw new InvalidOperationException($"fixture: ライブ録画が {maxFrames} フレームで終わりません。");
                }

                Time.captureDeltaTime = step.NextDelta();

                // 再開時点のメッシュは直前のフレームの LateUpdate が書いた値で、その時刻は直前のフレームまでの dt の和。
                yield return null;
                character.Read(values);
                trace.AddFrame(elapsed, values);
                if (stopping)
                {
                    break;
                }

                // REC 再生の経過時間（RecPlaybackScheduler.ElapsedSeconds += deltaTime）と同じ足し方で、このフレームの時刻を進める。
                elapsed += Time.deltaTime;
                clock.SetFrameTime(elapsed);
                driver.ApplyUntil(elapsed);
                stopping = elapsed >= Scenario.DurationSeconds;
            }

            // 最後のフレームの LateUpdate が出したサンプルまで記録してから止める（記録の長さ = 最後のフレームの時刻）。
            binding.StopRecording();
            if (!driver.AppliedAll)
            {
                throw new InvalidOperationException("fixture: シナリオの入力を流しきれていません。");
            }

            string recordingPath = binding.LastRecordingPath;
            if (string.IsNullOrEmpty(recordingPath) || !File.Exists(recordingPath))
            {
                throw new InvalidOperationException("fixture: ライブ録画のファイルがありません（" + recordingPath + "）。");
            }

            onRecorded?.Invoke(recordingPath);
            DestroyCharacter(character);
        }

        /// <summary>
        /// REC 再生のキャラクターで毎フレームの出力を記録する。フレーム k の値は、そのフレームの LateUpdate が書いた値で、
        /// 時刻は同じフレームの Update で REC 再生が進めた経過時間。
        /// </summary>
        /// <param name="recordingName">読み込むテイク名（既定はシナリオの .fcrec の <see cref="RecordingName"/>）。</param>
        public IEnumerator CaptureRecPlayback(RecEquivalenceFrameStepMode stepMode, EquivalenceFrameTrace trace, string recordingName = RecordingName)
        {
            EquivalenceCharacter character = Spawn(withRecBinding: true, withTimeline: false);
            var step = new RecEquivalenceFrameStep(stepMode);
            Time.captureDeltaTime = step.NextDelta();
            yield return null;
            yield return null;

            RecCharacterBinding binding = character.RecBinding;
            if (!binding.LoadRecording(recordingName))
            {
                throw new InvalidOperationException("fixture: REC の読み込みに失敗しました（" + recordingName + "）。");
            }

            if (!binding.StartPlayback())
            {
                throw new InvalidOperationException("fixture: REC 再生の開始に失敗しました。");
            }

            int maxFrames = MaxFrames();
            double pendingTime = binding.ElapsedSeconds;
            bool completed = false;
            var values = new float[trace.Stride];
            for (int frame = 0; ; frame++)
            {
                if (frame > maxFrames)
                {
                    throw new InvalidOperationException($"fixture: REC 再生が {maxFrames} フレームで終わりません（state={binding.PlaybackState}）。");
                }

                Time.captureDeltaTime = step.NextDelta();

                // コルーチンは全 Update の後に再開する。再開時点のメッシュは直前のフレームの LateUpdate が書いた値で、
                // その時刻は直前のフレームで読んだ経過時間（pendingTime）。
                yield return null;
                character.Read(values);
                trace.AddFrame(pendingTime, values);
                if (completed)
                {
                    break;
                }

                pendingTime = binding.ElapsedSeconds;
                completed = binding.PlaybackState == RecPlaybackState.Completed;
            }

            binding.StopPlayback();
            DestroyCharacter(character);
        }

        /// <summary>
        /// Timeline 再生のキャラクターで、<paramref name="times"/> の各時刻に Director を評価して出力を記録する。
        /// <paramref name="frameShift"/> を 1 にすると、各フレームで 1 フレーム先の時刻を評価する（わざと壊した入力の検証用）。
        /// </summary>
        public IEnumerator CaptureTimeline(IReadOnlyList<double> times, EquivalenceFrameTrace trace, int frameShift = 0)
        {
            EquivalenceCharacter character = Spawn(withRecBinding: false, withTimeline: true);
            Time.captureDeltaTime = 1f / 60f;
            yield return null;
            Time.captureDeltaTime = FrameDelta(times, 0);
            yield return null;

            var values = new float[trace.Stride];
            for (int frame = 0; frame < times.Count; frame++)
            {
                double time = times[frame];
                double evaluated = times[Math.Min(times.Count - 1, frame + frameShift)];

                PlayableDirector director = character.Director;
                if (!director.playableGraph.IsValid() || director.state != PlayState.Playing)
                {
                    director.Play();
                }

                director.time = evaluated;
                director.Evaluate();

                // 次のフレーム（次の時刻を評価するフレーム）の dt を、そのフレームが始まる前に決める。Manual の Evaluate は、Director の
                // 時刻の進みがそのフレームの dt と合うときだけ 1 フレームの前進として遷移を進める（FacialTrackMixerBehaviour.IsLinearAdvance）。
                Time.captureDeltaTime = FrameDelta(times, frame + 1);

                // Evaluate で入った値を、このフレームの LateUpdate が書く。再開時点で読む。
                yield return null;
                character.Read(values);
                trace.AddFrame(time, values);
            }

            character.Director.Stop();
            yield return null;
            DestroyCharacter(character);
        }

        /// <summary>Timeline のトラックと Clip（レポートの手がかり）。</summary>
        public IReadOnlyList<string> DescribeTimeline()
        {
            var lines = new List<string>();
            if (Timeline == null)
            {
                return lines;
            }

            foreach (TrackAsset track in Timeline.GetOutputTracks())
            {
                foreach (TimelineClip clip in track.GetClips())
                {
                    string label = clip.asset is FacialExpressionClip expressionClip
                        ? expressionClip.ExpressionId
                        : clip.asset != null ? clip.asset.GetType().Name : "(null)";
                    lines.Add($"{track.name}: [{clip.start:0.00000}, {clip.end:0.00000}] {label}");
                }
            }

            return lines;
        }

        public void Dispose()
        {
            for (int i = _characters.Count - 1; i >= 0; i--)
            {
                _characters[i].Dispose();
            }

            _characters.Clear();

            string profileJsonPath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(ProfileAsset != null ? ProfileAsset.name : null);
            string profileJsonFolder = string.IsNullOrEmpty(profileJsonPath) ? null : Path.GetDirectoryName(profileJsonPath);
            if (ProfileAsset != null)
            {
                TimelineProfileSource.InvalidateCache(ProfileAsset);
            }

            AssetDatabase.DeleteAsset(_folderPath);
            if (Directory.Exists(_folderPath))
            {
                Directory.Delete(_folderPath, true);
            }

            if (File.Exists(_folderPath + ".meta"))
            {
                File.Delete(_folderPath + ".meta");
            }

            DeleteSidecar(_sidecarCharacterFolder);
            if (!string.IsNullOrEmpty(profileJsonFolder) && profileJsonFolder != _sidecarCharacterFolder)
            {
                DeleteSidecar(profileJsonFolder);
            }

            AssetDatabase.Refresh();
        }

        /// <summary><paramref name="times"/> の <paramref name="frame"/> 番目を評価するフレームの dt（範囲外や 0 以下は 1/60 秒）。</summary>
        private static float FrameDelta(IReadOnlyList<double> times, int frame)
        {
            if (frame <= 0 || frame >= times.Count)
            {
                return frame == 0 && times.Count > 0 && times[0] > 0d ? (float)times[0] : 1f / 60f;
            }

            float delta = (float)(times[frame] - times[frame - 1]);
            return delta > 0f ? delta : 1f / 60f;
        }

        private int MaxFrames()
        {
            return (int)Math.Ceiling(Scenario.DurationSeconds / MinimumFrameSeconds) + 30;
        }

        private EquivalenceCharacter Spawn(bool withRecBinding, bool withTimeline)
        {
            var character = EquivalenceCharacter.Create(ProfileAsset, Timeline, withRecBinding, withTimeline);
            _characters.Add(character);
            return character;
        }

        private void DestroyCharacter(EquivalenceCharacter character)
        {
            _characters.Remove(character);
            character.Dispose();
        }

        private static void DeleteSidecar(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            if (File.Exists(folder + ".meta"))
            {
                File.Delete(folder + ".meta");
            }
        }

        private static void ConfigureProfile(FacialCharacterProfileSO profileAsset, RecEquivalenceSpec.ProfileVariant variant)
        {
            profileAsset.Layers.Add(CreateLayer(
                RecEquivalenceSpec.EmotionLayer, variant.EmotionLayerPriority, variant.EmotionExclusionMode, null, variant));
            profileAsset.Layers.Add(CreateLayer(
                RecEquivalenceSpec.OverlayLayer, 1, ExclusionMode.LastWins, RecEquivalenceSpec.AnalogExpressionSourceId, variant));
            profileAsset.Layers.Add(CreateLayer(
                RecEquivalenceSpec.FaceLayer, 2, ExclusionMode.LastWins, RecEquivalenceSpec.ValueProviderSourceId, variant));

            IReadOnlyList<RecEquivalenceSpec.ExpressionSpec> expressions = variant.AllExpressions;
            for (int i = 0; i < expressions.Count; i++)
            {
                profileAsset.Expressions.Add(CreateExpression(expressions[i]));
            }

            GazeChannel gaze = profileAsset.GazeChannels[0];
            gaze.leftEyeBonePath = RecEquivalenceSpec.LeftEyeName;
            gaze.rightEyeBonePath = RecEquivalenceSpec.RightEyeName;

            List<AdapterBindingBase> bindings = TimelineE2EFixture.GetWritableAdapterBindings(profileAsset);
            bindings.Add(new FakeAnalogAdapterBinding { AnalogExpressionId = RecEquivalenceSpec.SquintExpressionId });
            bindings.Add(new FakeValueProviderAdapterBinding());
            bindings.Add(new FakeTriggerAdapterBinding());
        }

        /// <summary>
        /// レイヤーを作る。<paramref name="variant"/> が trigger を宣言するレイヤーでは、trigger 入力源を inputSources の先頭に置く。
        /// </summary>
        private static LayerDefinitionSerializable CreateLayer(
            string name,
            int priority,
            ExclusionMode exclusionMode,
            string ownSourceId,
            RecEquivalenceSpec.ProfileVariant variant)
        {
            var sources = new List<InputSourceDeclarationSerializable>();
            if (variant.DeclaresTrigger(name))
            {
                sources.Add(new InputSourceDeclarationSerializable { id = RecEquivalenceSpec.TriggerSourceId });
            }

            if (!string.IsNullOrEmpty(ownSourceId))
            {
                sources.Add(new InputSourceDeclarationSerializable { id = ownSourceId });
            }

            return new LayerDefinitionSerializable
            {
                name = name,
                priority = priority,
                exclusionMode = exclusionMode,
                inputSources = sources,
            };
        }

        /// <summary>
        /// Expression を AnimationClip サンプリング済みの形（cachedSnapshot）で作る（<see cref="TimelineE2EFixture"/> と同じ理由）。
        /// </summary>
        private static ExpressionSerializable CreateExpression(RecEquivalenceSpec.ExpressionSpec spec)
        {
            string preset = RecEquivalenceSpec.CurvePresetName(spec.Curve);
            return new ExpressionSerializable
            {
                id = spec.Id,
                name = spec.Id,
                layer = spec.Layer,
                transitionDuration = spec.TransitionDuration,
                transitionCurve = new TransitionCurveSerializable { type = spec.Curve },
                layerOverrideMask = new List<string>(spec.OverrideLayers),
                cachedSnapshot = new ExpressionSnapshotDto
                {
                    transitionDuration = spec.TransitionDuration,
                    transitionCurvePreset = preset,
                    blendShapes = new List<BlendShapeSnapshotDto>
                    {
                        new BlendShapeSnapshotDto { rendererPath = string.Empty, name = spec.BlendShape, value = spec.Value },
                    },
                },
            };
        }
    }

    /// <summary>往復検証のキャラクター（BlendShape 付きメッシュ + 左右の目ボーン + FacialController）。</summary>
    internal sealed class EquivalenceCharacter : IDisposable
    {
        private readonly GameObject _root;
        private readonly Mesh _mesh;

        private EquivalenceCharacter(
            GameObject root,
            Mesh mesh,
            SkinnedMeshRenderer renderer,
            Transform leftEye,
            Transform rightEye,
            FacialController controller,
            RecCharacterBinding recBinding,
            PlayableDirector director)
        {
            _root = root;
            _mesh = mesh;
            Renderer = renderer;
            LeftEye = leftEye;
            RightEye = rightEye;
            Controller = controller;
            RecBinding = recBinding;
            Director = director;
        }

        public SkinnedMeshRenderer Renderer { get; }

        public Transform LeftEye { get; }

        public Transform RightEye { get; }

        public FacialController Controller { get; }

        public RecCharacterBinding RecBinding { get; }

        public PlayableDirector Director { get; }

        /// <remarks>
        /// Timeline 再生のキャラクターは Facial Character トラックに controller を Bind する（Receiver は Mixer が自動で置く。HID-408）。
        /// REC 再生のキャラクターにも Director を置くが、Bind しないので再生はしない。
        /// </remarks>
        public static EquivalenceCharacter Create(
            FacialCharacterProfileSO profileAsset,
            TimelineAsset timeline,
            bool withRecBinding,
            bool withTimelineReceiver)
        {
            var root = new GameObject("RecEquivalenceCharacter");
            root.SetActive(false);
            root.AddComponent<Animator>();

            var face = new GameObject("Face");
            face.transform.SetParent(root.transform, false);
            var renderer = face.AddComponent<SkinnedMeshRenderer>();
            Mesh mesh = CreateMesh();
            renderer.sharedMesh = mesh;

            Transform leftEye = CreateChild(root.transform, RecEquivalenceSpec.LeftEyeName, new Vector3(-0.03f, 0f, 0f));
            Transform rightEye = CreateChild(root.transform, RecEquivalenceSpec.RightEyeName, new Vector3(0.03f, 0f, 0f));

            var controller = root.AddComponent<FacialController>();
            controller.CharacterSO = profileAsset;

            RecCharacterBinding recBinding = null;
            if (withRecBinding)
            {
                recBinding = root.AddComponent<RecCharacterBinding>();
                recBinding.FacialController = controller;
            }

            var director = root.AddComponent<PlayableDirector>();
            director.playOnAwake = false;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.extrapolationMode = DirectorWrapMode.Hold;
            director.playableAsset = timeline;
            if (withTimelineReceiver && timeline != null)
            {
                foreach (FacialCharacterTrack characterTrack in FacialCharacterTrackBinding.CollectCharacterTracks(timeline))
                {
                    director.SetGenericBinding(characterTrack, controller);
                }
            }

            root.SetActive(true);
            return new EquivalenceCharacter(root, mesh, renderer, leftEye, rightEye, controller, recBinding, director);
        }

        /// <summary>全 BlendShape の weight と左右の目ボーンの localRotation（x, y, z, w）をチャンネル順に書く。</summary>
        public void Read(float[] values)
        {
            int index = 0;
            for (int i = 0; i < RecEquivalenceSpec.MeshBlendShapes.Length; i++)
            {
                values[index++] = Renderer.GetBlendShapeWeight(i);
            }

            index = WriteRotation(values, index, LeftEye.localRotation);
            WriteRotation(values, index, RightEye.localRotation);
        }

        public void Dispose()
        {
            if (_root != null)
            {
                UnityEngine.Object.DestroyImmediate(_root);
            }

            if (_mesh != null)
            {
                UnityEngine.Object.DestroyImmediate(_mesh);
            }
        }

        private static int WriteRotation(float[] values, int index, Quaternion rotation)
        {
            values[index++] = rotation.x;
            values[index++] = rotation.y;
            values[index++] = rotation.z;
            values[index++] = rotation.w;
            return index;
        }

        private static Mesh CreateMesh()
        {
            var mesh = new Mesh
            {
                name = "RecEquivalence_Mesh",
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2 },
            };
            for (int i = 0; i < RecEquivalenceSpec.MeshBlendShapes.Length; i++)
            {
                mesh.AddBlendShapeFrame(RecEquivalenceSpec.MeshBlendShapes[i], 100f, new Vector3[3], null, null);
            }

            return mesh;
        }

        private static Transform CreateChild(Transform parent, string name, Vector3 localPosition)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            child.localPosition = localPosition;
            child.localRotation = Quaternion.identity;
            return child;
        }
    }
}
#endif
