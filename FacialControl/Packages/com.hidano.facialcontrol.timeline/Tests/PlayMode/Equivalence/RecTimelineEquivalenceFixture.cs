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
        /// <para>録画を始めたフレームの出力を時刻 0、以後のフレーム k の出力を、そのフレームまでの dt の和の時刻とする。
        /// 入力はフレーム k の Update の後（LateUpdate の前）に、時刻がフレーム k の時刻以下のものを流す。</para>
        /// <para>録画の前に基準の入力を流して 60 フレーム待つ（<see cref="RecLiveRunOptions.SettleFrames"/>）。</para>
        /// </remarks>
        public IEnumerator CaptureLiveRecording(RecEquivalenceFrameStepMode stepMode, EquivalenceFrameTrace trace, Action<string> onRecorded)
        {
            return CaptureLiveRecording(stepMode, trace, onRecorded, null);
        }

        /// <summary>
        /// <see cref="CaptureLiveRecording(RecEquivalenceFrameStepMode, EquivalenceFrameTrace, Action{string})"/> に、時間の進め方
        /// （timeScale・maximumDeltaTime）、録画前に待つフレーム数、毎フレームの追加の操作（<see cref="RecLiveRunOptions"/>）を付ける。
        /// </summary>
        /// <remarks>
        /// <para>録画は HID-581 の記録点で、<see cref="RecCharacterBinding.StartRecording"/> を呼んだフレームの LateUpdate がフレーム 0 になる。
        /// トレースのフレーム k は録画のフレーム k の出力で、時刻は録画のフレーム 1..k の dt の和（フレーム 0 は 0）。</para>
        /// <para>timeScale・maximumDeltaTime は、最初の録画フレームの dt を決める直前に設定し、録画を止めた後で元に戻す。
        /// <see cref="CaptureRecPlayback(RecEquivalenceFrameStepMode, EquivalenceFrameTrace, string, RecLiveRunOptions)"/> も同じ位置で設定するので、
        /// 同じ刻みなら再生の各フレームの dt が録画と同じになる。</para>
        /// </remarks>
        public IEnumerator CaptureLiveRecording(
            RecEquivalenceFrameStepMode stepMode,
            EquivalenceFrameTrace trace,
            Action<string> onRecorded,
            RecLiveRunOptions options)
        {
            options ??= RecLiveRunOptions.Default;
            EquivalenceCharacter character = Spawn(withRecBinding: true, withTimeline: false);
            Time.captureDeltaTime = 1f / 60f;
            yield return null;
            yield return null;

            var driver = new RecEquivalenceLiveInputDriver(character.Controller, Scenario.Timeline);
            driver.ApplyBaseline();
            for (int i = 0; i < options.SettleFrames; i++)
            {
                yield return null;
            }

            float previousTimeScale = Time.timeScale;
            float previousMaximumDeltaTime = Time.maximumDeltaTime;
            try
            {
                options.ApplyTimeSettings();
                var step = new RecEquivalenceFrameStep(stepMode);
                Time.captureDeltaTime = step.NextDelta();
                yield return null;
                yield return null;

                RecCharacterBinding binding = character.RecBinding;
                if (!binding.StartRecording(LiveRecordingName))
                {
                    throw new InvalidOperationException("fixture: ライブ録画の開始に失敗しました。");
                }

                int maxFrames = MaxFrames(options);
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

                    // このフレーム（frame + 1 番目の録画フレーム）の時刻まで進め、その時刻までの入力をこのフレームの LateUpdate の前に流す。
                    elapsed += Time.deltaTime;
                    driver.ApplyUntil(elapsed);
                    options.OnLiveFrame?.Invoke(new RecLiveFrameContext(frame + 1, elapsed, character.Controller, ProfileAsset));
                    stopping = elapsed >= Scenario.DurationSeconds;
                }

                // 最後のフレームの LateUpdate が出したサンプルまで記録してから止める（記録の長さ = 最後のフレームの時刻）。
                binding.StopRecording();
            }
            finally
            {
                Time.timeScale = previousTimeScale;
                Time.maximumDeltaTime = previousMaximumDeltaTime;
            }

            if (!driver.AppliedAll)
            {
                throw new InvalidOperationException("fixture: シナリオの入力を流しきれていません。");
            }

            string recordingPath = character.RecBinding.LastRecordingPath;
            if (string.IsNullOrEmpty(recordingPath) || !File.Exists(recordingPath))
            {
                throw new InvalidOperationException("fixture: ライブ録画のファイルがありません（" + recordingPath + "）。");
            }

            onRecorded?.Invoke(recordingPath);
            DestroyCharacter(character);
        }

        /// <summary>
        /// REC 再生のキャラクターで毎フレームの出力を記録する。
        /// </summary>
        /// <param name="recordingName">読み込むテイク名（既定はシナリオの .fcrec の <see cref="RecordingName"/>）。</param>
        public IEnumerator CaptureRecPlayback(RecEquivalenceFrameStepMode stepMode, EquivalenceFrameTrace trace, string recordingName = RecordingName)
        {
            return CaptureRecPlayback(stepMode, trace, recordingName, null);
        }

        /// <summary>
        /// REC 再生のキャラクターで毎フレームの出力を記録する（v2。HID-582）。
        /// </summary>
        /// <remarks>
        /// <para>再生は <see cref="RecCharacterBinding.StartPlayback()"/> を呼んだフレームの LateUpdate から始まり、そのフレームが録画のフレーム 0 を出す。
        /// トレースのフレーム k は再生の k 番目の LateUpdate の出力で、時刻は再生のフレーム 1..k の dt の和
        /// （<see cref="CaptureLiveRecording(RecEquivalenceFrameStepMode, EquivalenceFrameTrace, Action{string}, RecLiveRunOptions)"/> と同じ数え方）。</para>
        /// <para>最後の録画フレームを出したフレーム（<see cref="RecPlaybackState.Completed"/> になったフレーム）までを記録する。</para>
        /// </remarks>
        public IEnumerator CaptureRecPlayback(
            RecEquivalenceFrameStepMode stepMode,
            EquivalenceFrameTrace trace,
            string recordingName,
            RecLiveRunOptions options)
        {
            options ??= RecLiveRunOptions.Default;
            options.BeforePlayback?.Invoke(ProfileAsset);
            EquivalenceCharacter character = Spawn(withRecBinding: true, withTimeline: false);
            Time.captureDeltaTime = 1f / 60f;
            yield return null;

            float previousTimeScale = Time.timeScale;
            float previousMaximumDeltaTime = Time.maximumDeltaTime;
            try
            {
                options.ApplyTimeSettings();
                var step = new RecEquivalenceFrameStep(stepMode);
                Time.captureDeltaTime = step.NextDelta();
                yield return null;
                yield return null;

                RecCharacterBinding binding = character.RecBinding;
                if (!binding.LoadRecording(recordingName ?? RecordingName))
                {
                    throw new InvalidOperationException("fixture: REC の読み込みに失敗しました（" + recordingName + "）。");
                }

                binding.InterpolatePlayback = options.InterpolatePlayback;
                if (!binding.StartPlayback())
                {
                    throw new InvalidOperationException("fixture: REC 再生の開始に失敗しました。");
                }

                int maxFrames = MaxFrames(options);
                double elapsed = 0d;
                var values = new float[trace.Stride];
                for (int frame = 0; ; frame++)
                {
                    if (frame > maxFrames)
                    {
                        throw new InvalidOperationException($"fixture: REC 再生が {maxFrames} フレームで終わりません（state={binding.PlaybackState}）。");
                    }

                    Time.captureDeltaTime = step.NextDelta();

                    // コルーチンは全 Update の後に再開する。再開時点のメッシュは直前のフレームの LateUpdate が書いた値。
                    yield return null;
                    character.Read(values);
                    trace.AddFrame(elapsed, values);
                    if (binding.PlaybackState != RecPlaybackState.Playing)
                    {
                        break;
                    }

                    elapsed += Time.deltaTime;
                }

                binding.StopPlayback();
            }
            finally
            {
                Time.timeScale = previousTimeScale;
                Time.maximumDeltaTime = previousMaximumDeltaTime;
            }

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

        private int MaxFrames(RecLiveRunOptions options)
        {
            float timeScale = options != null && options.TimeScale > 0f ? options.TimeScale : 1f;
            return (int)Math.Ceiling(Scenario.DurationSeconds / (MinimumFrameSeconds * Math.Min(1f, timeScale))) + 30;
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
                RecEquivalenceSpec.FaceLayer,
                2,
                ExclusionMode.LastWins,
                RecEquivalenceSpec.ValueProviderSourceId,
                variant,
                variant.DeclaresUserWrittenSource ? RecEquivalenceSpec.UserWrittenSourceId : null));

            IReadOnlyList<RecEquivalenceSpec.ExpressionSpec> expressions = variant.AllExpressions;
            for (int i = 0; i < expressions.Count; i++)
            {
                profileAsset.Expressions.Add(CreateExpression(expressions[i]));
            }

            GazeChannel gaze = profileAsset.GazeChannels[0];
            gaze.leftEyeBonePath = RecEquivalenceSpec.LeftEyeName;
            gaze.rightEyeBonePath = RecEquivalenceSpec.RightEyeName;
            for (int i = 0; i < variant.GazeBiases.Count; i++)
            {
                gaze.expressionBiases.Add(new GazeExpressionBiasEntry
                {
                    expressionId = variant.GazeBiases[i].ExpressionId,
                    amount = variant.GazeBiases[i].Amount,
                });
            }

            List<AdapterBindingBase> bindings = TimelineE2EFixture.GetWritableAdapterBindings(profileAsset);
            bindings.Add(new FakeAnalogAdapterBinding { AnalogExpressionId = RecEquivalenceSpec.SquintExpressionId });
            bindings.Add(new FakeValueProviderAdapterBinding());
            bindings.Add(new FakeTriggerAdapterBinding());
            if (variant.DeclaresUserWrittenSource)
            {
                bindings.Add(new UserWrittenWaveAdapterBinding());
            }
        }

        /// <summary>
        /// レイヤーを作る。<paramref name="variant"/> が trigger を宣言するレイヤーでは、trigger 入力源を inputSources の先頭に置く。
        /// </summary>
        private static LayerDefinitionSerializable CreateLayer(
            string name,
            int priority,
            ExclusionMode exclusionMode,
            string ownSourceId,
            RecEquivalenceSpec.ProfileVariant variant,
            string extraSourceId = null)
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

            if (!string.IsNullOrEmpty(extraSourceId))
            {
                sources.Add(new InputSourceDeclarationSerializable { id = extraSourceId });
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
                suppressedExpressions = new List<string>(spec.SuppressedExpressions),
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

    /// <summary>ライブ録画と REC 再生の追加条件（HID-585）。同じインスタンスを録画と再生の両方に渡す。</summary>
    internal sealed class RecLiveRunOptions
    {
        public static readonly RecLiveRunOptions Default = new RecLiveRunOptions();

        /// <summary>録画と再生の間の <c>Time.timeScale</c>（既定 1）。</summary>
        public float TimeScale { get; set; } = 1f;

        /// <summary>録画と再生の間の <c>Time.maximumDeltaTime</c>（null なら変えない）。</summary>
        public float? MaximumDeltaTime { get; set; }

        /// <summary>基準の入力を流してから録画を始めるまでに待つフレーム数（1/60 秒刻み。既定 60）。小さくすると遷移の途中から録画する。</summary>
        public int SettleFrames { get; set; } = 60;

        /// <summary>ライブ録画の各フレームで、シナリオの入力を流した後（LateUpdate の前）に呼ぶ。</summary>
        public Action<RecLiveFrameContext> OnLiveFrame { get; set; }

        /// <summary>REC 再生のキャラクターを作る前に呼ぶ（録画の後に Profile を変える検証用）。</summary>
        public Action<FacialCharacterProfileSO> BeforePlayback { get; set; }

        /// <summary>REC 再生でフレームの間を補間するか（既定 false = 録画の値を保つ）。</summary>
        public bool InterpolatePlayback { get; set; }

        internal void ApplyTimeSettings()
        {
            Time.timeScale = TimeScale;
            if (MaximumDeltaTime.HasValue)
            {
                Time.maximumDeltaTime = MaximumDeltaTime.Value;
            }
        }
    }

    /// <summary>ライブ録画の 1 フレームの文脈（<see cref="RecLiveRunOptions.OnLiveFrame"/>）。</summary>
    internal readonly struct RecLiveFrameContext
    {
        public RecLiveFrameContext(int frame, double elapsedSeconds, FacialController controller, FacialCharacterProfileSO profile)
        {
            Frame = frame;
            ElapsedSeconds = elapsedSeconds;
            Controller = controller;
            Profile = profile;
        }

        /// <summary>録画のフレーム番号（1 以上。フレーム 0 は録画開始のフレーム）。</summary>
        public int Frame { get; }

        /// <summary>このフレームの時刻（録画のフレーム 1..Frame の dt の和）。</summary>
        public double ElapsedSeconds { get; }

        public FacialController Controller { get; }

        public FacialCharacterProfileSO Profile { get; }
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
