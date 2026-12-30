using System;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Adapters.FileSystem;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Clips;
using Hidano.FacialControl.Timeline.Domain.Models;
using Hidano.FacialControl.Timeline.Domain.Services;
using Hidano.FacialControl.Timeline.Tracks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// REC（<c>.fcrec</c> v2。入力源ごとの出力。HID-581）を TimelineAsset に書き出す（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>トラックはすべて Facial Character トラックの子にする。</para>
    /// <list type="bullet">
    /// <item>入力源の値 → 値提供型の <see cref="FacialValueTrack"/>（ChannelSubId = 入力源 id）。同じ id がレイヤーごとに違う出力なら
    /// レイヤーごとに分け、<see cref="FacialValueTrack.LayerName"/> を入れる。</item>
    /// <item>レイヤー weight → <see cref="FacialLayerWeightTrack"/>（全フレーム宣言値 1 のレイヤーは作らない）。</item>
    /// <item>目線 → Gaze の <see cref="FacialValueTrack"/>（ChannelSubId = <c>slug:channel[.left|.right]</c>。目ボーンのパスは REC の記録）。</item>
    /// </list>
    /// <para>操作（トリガー）は v2 に記録しないので、表情単位の Clip は作らない（HID-576 の決定）。録画開始時の設定のスナップショット
    /// （抑止・OverrideMask・目線バイアスの計算の元）は、Timeline 再生で下流を計算し直す仕組み（後続）ができるまで書き出さない。</para>
    /// <para>旧形式（v1）の REC は読まない（<see cref="RecFileReader.TryReadRecording(string, out RecFrameRecording)"/> が理由を出して失敗する）。</para>
    /// </remarks>
    public static class RecToTimelineExporter
    {
        private const double MinimumClipDuration = 1d / 60d;
        private const string DefaultBakeAssetName = "FacialTimelineBake";
        private const string OverwriteDialogTitle = "Overwrite Timeline Export";

        // 値トラックは入力源 id がトラック名なので、レイヤー weight のトラックは区別できる名前にする。
        private const string LayerWeightTrackNameSuffix = " (weight)";

        /// <summary>書き出す親トラック（Facial Character）の名前。</summary>
        internal const string CharacterTrackName = "Facial Character";

        public static Func<string, string, string, string, bool> ConfirmOverwriteDialog =
            (title, message, ok, cancel) => EditorUtility.DisplayDialog(title, message, ok, cancel);

        /// <summary>読み込んだ REC から TimelineAsset（未保存）を作る。</summary>
        /// <param name="profileAsset">目線の入力源 id の slug を決めるのに使う Profile（null なら仮の slug）。</param>
        public static TimelineAsset CreateTimelineAsset(
            RecFrameRecording recording,
            FacialCharacterProfileSO profileAsset,
            RecSourceRemap sourceRemap = null,
            RecTimelineExportOptions options = null)
        {
            if (recording == null)
            {
                throw new ArgumentNullException(nameof(recording));
            }

            // 長さ（開始オフセット + dt の合計）が上限を超える REC は、Timeline を作る前に止める（HID-414）。
            RecFrameLimits.RequireExportableDuration(recording.StartOffsetSeconds + recording.DurationSeconds, "The REC");
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            PopulateTimeline(timeline, recording, profileAsset, sourceRemap, options);
            return timeline;
        }

        /// <summary>
        /// 呼び出し側が用意した <paramref name="timeline"/> に REC のトラックを作る。作りかけで例外が出ても、呼び出し側が自分の持つ
        /// <paramref name="timeline"/> を破棄できる（REC から直接 AnimationClip を書き出す経路。HID-409）。
        /// </summary>
        /// <returns>書き出した値トラックの検出結果（入力源 id 昇順）。</returns>
        public static IReadOnlyList<ChannelDetection> PopulateTimeline(
            TimelineAsset timeline,
            RecFrameRecording recording,
            FacialCharacterProfileSO profileAsset,
            RecSourceRemap sourceRemap = null,
            RecTimelineExportOptions options = null)
        {
            if (timeline == null)
            {
                throw new ArgumentNullException(nameof(timeline));
            }

            if (recording == null)
            {
                throw new ArgumentNullException(nameof(recording));
            }

            return ApplyPrepared(timeline, recording, Prepare(recording, profileAsset, sourceRemap, options));
        }

        /// <summary>
        /// トラックのデータと下流の情報を組み立てる（Timeline には触れない）。確保量の上限を超えれば <see cref="RecExportLimitException"/>。
        /// </summary>
        private static PreparedExport Prepare(
            RecFrameRecording recording,
            FacialCharacterProfileSO profileAsset,
            RecSourceRemap sourceRemap,
            RecTimelineExportOptions options)
        {
            RecFrameLimits.RequireExportableDuration(recording.StartOffsetSeconds + recording.DurationSeconds, "The REC");
            options ??= RecTimelineExportOptions.Default;
            RecFrameTrackBuilder.Result built = RecFrameTrackBuilder.Build(
                recording,
                sourceRemap,
                CreateGazeSlugResolver(profileAsset),
                options.InterpolateBetweenFrames);
            RecFrameLimits.RequireExportableDuration(built.DurationSeconds, "The REC's frames"); // Footer が実際より短い REC（HID-414）

            // Play で下流（合成・OverrideMask・抑止・目線のボーン）を録画時の設定で計算し直すための情報（HID-583）。
            // トラックを作る前に組み立てる（上限を超えたら Timeline を変えずに止める）。
            FacialRecordedDownstream downstream = RecDownstreamEncoder.Encode(recording, built, sourceRemap);
            return new PreparedExport(built, downstream);
        }

        private static IReadOnlyList<ChannelDetection> ApplyPrepared(TimelineAsset timeline, RecFrameRecording recording, PreparedExport prepared)
        {
            RecFrameTrackBuilder.Result built = prepared.Built;
            WarnBuildResult(built);

            // すべての Facial トラックはキャラ 1 体ぶんの親トラックの子にする（親に FacialController を Bind して再生する。HID-408）。
            FacialCharacterTrack character = ResolveCharacterTrack(timeline);
            double duration = Math.Max(MinimumClipDuration, built.DurationSeconds);
            CreateValueTracks(character, built.ValueTracks, duration);
            CreateGazeTracks(character, built.GazeTracks, duration, recording);
            CreateLayerWeightTracks(character, built.LayerWeightTracks, built.DurationSeconds);
            character.RecordedDownstream = prepared.Downstream;
            return CollectDetections(built);
        }

        private readonly struct PreparedExport
        {
            public PreparedExport(RecFrameTrackBuilder.Result built, FacialRecordedDownstream downstream)
            {
                Built = built;
                Downstream = downstream;
            }

            public RecFrameTrackBuilder.Result Built { get; }

            public FacialRecordedDownstream Downstream { get; }
        }

        /// <summary>
        /// REC を TimelineAsset として書き出す。出力は TimelineAsset 1 つ（Bake サブアセットと全 Facial トラックの Bake 参照を含む）で完結し、
        /// シーン上の PlayableDirector には触れない（Req 10.5）。再生するには、PlayableDirector に TimelineAsset をセットし、
        /// Facial Character トラックに FacialController を Bind する（HID-408）。
        /// </summary>
        /// <param name="sourceRemap">REC の入力源 id / レイヤー名を対象 Profile の id / 名前へ付け替える対応表（HID-412）。null なら付け替えない。</param>
        /// <param name="options">補間の有無など（null なら既定 = 値の保持）。</param>
        public static bool TryExportTimelineAsset(
            string recordingPath,
            FacialCharacterProfileSO profileAsset,
            string outputAssetPath,
            out ExportResult result,
            TimelineAsset existingTimeline = null,
            RecSourceRemap sourceRemap = null,
            RecTimelineExportOptions options = null)
        {
            result = null;

            if (profileAsset == null)
            {
                throw new ArgumentNullException(nameof(profileAsset));
            }

            if (string.IsNullOrWhiteSpace(outputAssetPath))
            {
                throw new ArgumentException("Output asset path must be non-empty.", nameof(outputAssetPath));
            }

            if (!RecFileReader.TryReadRecording(recordingPath, out RecFrameRecording recording))
            {
                result = ExportResult.CreateFailed(recordingPath, outputAssetPath);
                return false;
            }

            // 入力源・レイヤーを対象キャラの構成へ付け替える（HID-412）。対応先の重複・不正な id があれば書き出さない。
            FacialProfile profile = TimelineProfileSource.Resolve(profileAsset);
            if (!TryCheckSourceRemap(recording, profileAsset, profile, sourceRemap, recordingPath, out IReadOnlyList<string> _))
            {
                result = ExportResult.CreateFailed(recordingPath, outputAssetPath);
                return false;
            }

            string normalizedPath = NormalizeAssetPath(outputAssetPath);

            // 組み立てを先に済ませる。確保量の上限を超える REC は、アセットを作ったり既存の Timeline を消したりする前に止める。
            PreparedExport prepared;
            try
            {
                prepared = Prepare(recording, profileAsset, sourceRemap, options);
            }
            catch (RecExportLimitException exception)
            {
                Debug.LogError($"[RecToTimelineExporter] '{recordingPath}' was not exported: {exception.Message}");
                result = ExportResult.CreateFailed(recordingPath, normalizedPath);
                return false;
            }

            TimelineAsset targetTimeline = ResolveOrCreateTimelineAsset(
                normalizedPath,
                existingTimeline,
                out bool createdTimeline,
                out bool overwritingExistingAsset);

            if (targetTimeline == null)
            {
                result = ExportResult.CreateFailed(recordingPath, normalizedPath);
                return false;
            }

            if (overwritingExistingAsset)
            {
                string message = $"TimelineAsset '{normalizedPath}' already exists. Exported tracks will be replaced.";
                if (!ConfirmOverwriteDialog(OverwriteDialogTitle, message, "Overwrite", "Cancel"))
                {
                    result = ExportResult.CreateCancelled(recordingPath, normalizedPath);
                    return false;
                }
            }

            try
            {
                ClearTimeline(targetTimeline);
                IReadOnlyList<ChannelDetection> detections = ApplyPrepared(targetTimeline, recording, prepared);

                if (createdTimeline)
                {
                    AssetDatabase.CreateAsset(targetTimeline, normalizedPath);
                }

                FacialTimelineBakeAsset bakeAsset = FindBakeAsset(normalizedPath);
                bool createdBake = false;
                if (bakeAsset == null)
                {
                    bakeAsset = ScriptableObject.CreateInstance<FacialTimelineBakeAsset>();
                    bakeAsset.name = DefaultBakeAssetName;
                    AssetDatabase.AddObjectToAsset(bakeAsset, targetTimeline);
                    createdBake = true;
                }

                TimelineBakeService.UpdateBakeAsset(targetTimeline, profileAsset, bakeAsset);
                // UpdateBakeAsset でも適用済みだが、Export 直後の TimelineAsset だけで Runtime が Bake を解決できることを
                // Exporter の責務として明示する（冪等）。
                BakeReferenceWriter.Apply(targetTimeline, bakeAsset);
                EditorUtility.SetDirty(targetTimeline);
                EditorUtility.SetDirty(bakeAsset);

                AssetDatabase.SaveAssetIfDirty(bakeAsset);
                AssetDatabase.SaveAssetIfDirty(targetTimeline);
                AssetDatabase.ImportAsset(normalizedPath);

                result = ExportResult.Succeeded(
                    recordingPath, normalizedPath, targetTimeline, bakeAsset, createdTimeline, createdBake, detections);
                Selection.activeObject = targetTimeline;
                return true;
            }
            catch
            {
                if (createdTimeline && File.Exists(normalizedPath))
                {
                    AssetDatabase.DeleteAsset(normalizedPath);
                }

                throw;
            }
        }

        /// <summary>
        /// 対応表を当てた結果を確かめる。対応先の重複・不正な id があれば Error を出して false。対象 Profile で再生されない入力源・
        /// レイヤーは 1 回の Warning にまとめて示し、書き出しは続ける（無言で捨てない）。
        /// </summary>
        /// <param name="problems">未対応・衝突の一覧（<see cref="RecSourceRemapResolver.DescribeProblems"/>。対応表が null なら空）。</param>
        /// <remarks>REC から直接 AnimationClip を書き出す経路（HID-409）も同じ判定とログを使う。</remarks>
        internal static bool TryCheckSourceRemap(
            RecFrameRecording recording,
            FacialCharacterProfileSO profileAsset,
            FacialProfile profile,
            RecSourceRemap sourceRemap,
            string recordingPath,
            out IReadOnlyList<string> problems)
        {
            problems = Array.Empty<string>();

            // 対応表を渡さない呼び出し（従来の Export）は付け替えをしないので判定も警告もしない
            // （宣言の無い入力源は再生時の診断が示す）。
            if (sourceRemap == null)
            {
                return true;
            }

            RecRemapReport report = RecSourceRemapResolver.Analyze(
                RecSourceRemapResolver.CollectRecording(recording, profileAsset),
                RecSourceRemapResolver.CollectTarget(profile),
                sourceRemap);
            problems = RecSourceRemapResolver.DescribeProblems(report);
            if (report.HasErrors)
            {
                Debug.LogError(
                    $"[RecToTimelineExporter] '{recordingPath}' was not exported because the source / layer remap has collisions or invalid ids:\n" +
                    string.Join("\n", problems));
                return false;
            }

            if (problems.Count > 0)
            {
                string profileName = profileAsset != null ? profileAsset.name : string.Empty;
                Debug.LogWarning(
                    $"[RecToTimelineExporter] '{recordingPath}' has sources / layers that the profile '{profileName}' " +
                    "does not play back. Map them to the profile's input sources and layers in REC Export if needed:\n" +
                    string.Join("\n", problems));
            }

            return true;
        }

        /// <summary>
        /// REC の値トラックになるもの（入力源の値・目線）ごとに、種別と理由・軸数を返す（入力源 id 昇順）。Export と同じ組み立てを行う。
        /// </summary>
        public static IReadOnlyList<ChannelDetection> DetectChannels(
            RecFrameRecording recording,
            FacialCharacterProfileSO profileAsset)
        {
            if (recording == null)
            {
                throw new ArgumentNullException(nameof(recording));
            }

            return CollectDetections(RecFrameTrackBuilder.Build(recording, null, CreateGazeSlugResolver(profileAsset), interpolate: false));
        }

        /// <summary>
        /// 目線の channel id から、その目線の入力源の slug を返す関数を作る。Profile の binding の gaze 宣言のうち、その channel を宣言した
        /// slug（複数なら序数で最小）、無ければワイルドカード宣言の slug（序数で最小）。どちらも無ければ null。
        /// </summary>
        /// <remarks>ライブの目線は registry の入力源 id（<c>slug:channel[.left|.right]</c>）を規約で解決している（<c>GazeChannelResolver</c>）。
        /// v2 は channel id だけを記録するので、Timeline の乗っ取り先 id は Profile の binding から組み立て直す。</remarks>
        internal static Func<string, string> CreateGazeSlugResolver(FacialCharacterProfileSO profileAsset)
        {
            if (profileAsset == null)
            {
                return _ => null;
            }

            GazeDeclarations declarations = CollectGazeDeclarations(profileAsset);
            return channelId =>
            {
                string best = null;
                foreach (KeyValuePair<string, HashSet<string>> pair in declarations.DeclaredChannels)
                {
                    if (pair.Value.Contains(channelId) && (best == null || string.CompareOrdinal(pair.Key, best) < 0))
                    {
                        best = pair.Key;
                    }
                }

                if (best != null)
                {
                    return best;
                }

                foreach (string slug in declarations.WildcardSlugs)
                {
                    if (best == null || string.CompareOrdinal(slug, best) < 0)
                    {
                        best = slug;
                    }
                }

                return best;
            };
        }

        private static void WarnBuildResult(RecFrameTrackBuilder.Result built)
        {
            var indexedSourceIds = new List<string>();
            var splitSourceIds = new List<string>();
            for (int i = 0; i < built.ValueTracks.Count; i++)
            {
                RecFrameTrackBuilder.ValueTrack track = built.ValueTracks[i];
                if (!track.NamesResolved && !indexedSourceIds.Contains(track.SourceId))
                {
                    indexedSourceIds.Add(track.SourceId);
                }

                if (!string.IsNullOrEmpty(track.LayerName) && !splitSourceIds.Contains(track.SourceId))
                {
                    splitSourceIds.Add(track.SourceId);
                }
            }

            if (indexedSourceIds.Count > 0)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] BlendShape names could not be resolved for source(s) '{string.Join("', '", indexedSourceIds)}', " +
                    "so their BlendShapes are stored by recorded index (playback maps them correctly only on a character with the same " +
                    "BlendShape layout as the recording).");
            }

            if (splitSourceIds.Count > 0)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] Source(s) '{string.Join("', '", splitSourceIds)}' recorded different outputs on different layers, " +
                    "so one track per layer was exported. Timeline playback currently takes over input sources by id only, " +
                    "so only one of those tracks is played back.");
            }

            if (built.GazeChannelsWithoutSlug.Count > 0)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] No adapter binding of the profile declares gaze channel(s) '{string.Join("', '", built.GazeChannelsWithoutSlug)}', " +
                    $"so their gaze tracks use the placeholder slug '{RecFrameTrackBuilder.FallbackGazeSlug}'. " +
                    "Change the track's input source id to the gaze source id of the target character to play it back.");
            }
        }

        private static IReadOnlyList<ChannelDetection> CollectDetections(RecFrameTrackBuilder.Result built)
        {
            var detections = new List<ChannelDetection>(built.ValueTracks.Count + built.GazeTracks.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < built.ValueTracks.Count; i++)
            {
                RecFrameTrackBuilder.ValueTrack track = built.ValueTracks[i];
                if (!seen.Add(track.SourceId))
                {
                    continue;
                }

                detections.Add(new ChannelDetection(
                    track.SourceId,
                    FacialValueChannelKind.ValueProvider,
                    track.NamesResolved ? ChannelDetectionReason.ValueProviderNamed : ChannelDetectionReason.ValueProviderIndexed,
                    track.RecordedIndices.Length));
            }

            var slugless = new HashSet<string>(built.GazeChannelsWithoutSlug, StringComparer.Ordinal);
            for (int i = 0; i < built.GazeTracks.Count; i++)
            {
                RecFrameTrackBuilder.GazeTrack track = built.GazeTracks[i];
                if (!seen.Add(track.SourceId))
                {
                    continue;
                }

                detections.Add(new ChannelDetection(
                    track.SourceId,
                    FacialValueChannelKind.Gaze,
                    slugless.Contains(track.ChannelId)
                        ? ChannelDetectionReason.RecordedGazeWithoutSlug
                        : ChannelDetectionReason.GazeProviderDeclaration,
                    2));
            }

            detections.Sort((left, right) => string.CompareOrdinal(left.SourceId, right.SourceId));
            return detections;
        }

        /// <summary>
        /// Timeline の Facial Character トラック（最初の 1 本）を返す。無ければ root に作る。書き出すトラックはすべてこの子にする。
        /// </summary>
        private static FacialCharacterTrack ResolveCharacterTrack(TimelineAsset timeline)
        {
            FacialCharacterTrack reusable = FindReusableCharacterTrack(timeline);
            return reusable != null
                ? reusable
                : timeline.CreateTrack<FacialCharacterTrack>(null, CharacterTrackName);
        }

        /// <summary>
        /// 再利用する親トラック: ミュートされていない（親階層のミュートも無い）最初の Facial Character トラック。
        /// ミュート中の親を使うと子トラックが鳴らないため使わない（HID-408 レビュー指摘）。
        /// </summary>
        private static FacialCharacterTrack FindReusableCharacterTrack(TimelineAsset timeline)
        {
            List<FacialCharacterTrack> active = FacialCharacterTrackBinding.CollectCharacterTracks(timeline, includeMuted: false);
            return active.Count > 0 ? active[0] : null;
        }

        private static void CreateValueTracks(
            FacialCharacterTrack character,
            List<RecFrameTrackBuilder.ValueTrack> tracks,
            double durationSeconds)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                RecFrameTrackBuilder.ValueTrack trackInfo = tracks[i];
                string trackName = string.IsNullOrEmpty(trackInfo.LayerName)
                    ? trackInfo.SourceId
                    : $"{trackInfo.SourceId} ({trackInfo.LayerName})";
                var track = character.CreateChildTrack<FacialValueTrack>(trackName);
                track.ChannelSubId = trackInfo.SourceId;
                track.ChannelKind = FacialValueChannelKind.ValueProvider;
                track.LayerName = trackInfo.LayerName;

                // スロットが記録される前の区間は validity 0 のキーで表すので、Clip は録画の先頭から終わりまで置く。
                TimelineClip clip = track.CreateClip<FacialValueClip>();
                clip.start = 0d;
                clip.duration = durationSeconds;

                var valueClip = (FacialValueClip)clip.asset;
                valueClip.Axes = trackInfo.Values;
                valueClip.BlendShapeNames = trackInfo.BlendShapeNames;
                valueClip.BlendShapeIndices = trackInfo.RecordedIndices;
                valueClip.Contributes = trackInfo.Contributes;
                valueClip.Validity = trackInfo.Validity;
                valueClip.Coverages = trackInfo.Coverages;
            }
        }

        private static void CreateGazeTracks(
            FacialCharacterTrack character,
            List<RecFrameTrackBuilder.GazeTrack> tracks,
            double durationSeconds,
            RecFrameRecording recording)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                RecFrameTrackBuilder.GazeTrack trackInfo = tracks[i];
                var track = character.CreateChildTrack<FacialValueTrack>(trackInfo.SourceId);
                track.ChannelSubId = trackInfo.SourceId;
                track.ChannelKind = FacialValueChannelKind.Gaze;
                track.LeftEyeBonePath = recording.LeftEyeBonePath;
                track.RightEyeBonePath = recording.RightEyeBonePath;

                TimelineClip clip = track.CreateClip<FacialValueClip>();
                clip.start = 0d;
                clip.duration = durationSeconds;
                ((FacialValueClip)clip.asset).Axes = trackInfo.Axes;
            }
        }

        private static void CreateLayerWeightTracks(
            FacialCharacterTrack character,
            List<LayerWeightTrackBuilder.LayerTrack> tracks,
            double durationSeconds)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                LayerWeightTrackBuilder.LayerTrack trackInfo = tracks[i];
                var track = character.CreateChildTrack<FacialLayerWeightTrack>(trackInfo.LayerName + LayerWeightTrackNameSuffix);
                track.LayerName = trackInfo.LayerName;

                TimelineClip clip = track.CreateClip<FacialLayerWeightClip>();
                clip.start = trackInfo.ClipStart;
                clip.duration = Math.Max(MinimumClipDuration, durationSeconds - trackInfo.ClipStart);
                ((FacialLayerWeightClip)clip.asset).Weight = trackInfo.Curve;
            }
        }

        private static GazeDeclarations CollectGazeDeclarations(FacialCharacterProfileSO profileAsset)
        {
            var declarations = new GazeDeclarations();
            IReadOnlyList<AdapterBindingBase> bindings = profileAsset.AdapterBindings;
            if (bindings == null)
            {
                return declarations;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                if (!(bindings[i] is IGazeSourceProvider provider) || string.IsNullOrWhiteSpace(bindings[i].Slug))
                {
                    continue;
                }

                string slug = bindings[i].Slug;
                IEnumerable<GazeSourceDeclaration> sources = provider.GetGazeSourceDeclarations();
                if (sources == null)
                {
                    continue;
                }

                foreach (GazeSourceDeclaration declaration in sources)
                {
                    if (string.IsNullOrEmpty(declaration.ChannelId))
                    {
                        declarations.WildcardSlugs.Add(slug);
                        continue;
                    }

                    if (!declarations.DeclaredChannels.TryGetValue(slug, out HashSet<string> channels))
                    {
                        channels = new HashSet<string>(StringComparer.Ordinal);
                        declarations.DeclaredChannels.Add(slug, channels);
                    }

                    channels.Add(declaration.ChannelId);
                }
            }

            return declarations;
        }

        /// <summary>Profile の binding の gaze 宣言。</summary>
        private sealed class GazeDeclarations
        {
            /// <summary>slug → 宣言されたチャネル id。</summary>
            public Dictionary<string, HashSet<string>> DeclaredChannels { get; } =
                new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            /// <summary>ワイルドカード宣言（チャネル id 空）を持つ binding の slug。</summary>
            public HashSet<string> WildcardSlugs { get; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private static TimelineAsset ResolveOrCreateTimelineAsset(
            string outputAssetPath,
            TimelineAsset existingTimeline,
            out bool createdTimeline,
            out bool overwritingExistingAsset)
        {
            createdTimeline = false;
            overwritingExistingAsset = false;

            if (existingTimeline != null)
            {
                overwritingExistingAsset = true;
                return existingTimeline;
            }

            TimelineAsset loadedTimeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(outputAssetPath);
            if (loadedTimeline != null)
            {
                overwritingExistingAsset = true;
                return loadedTimeline;
            }

            if (File.Exists(outputAssetPath))
            {
                Debug.LogError($"[RecToTimelineExporter] Output path '{outputAssetPath}' is not a TimelineAsset.");
                return null;
            }

            createdTimeline = true;
            return ScriptableObject.CreateInstance<TimelineAsset>();
        }

        /// <summary>
        /// 上書き Export の前にトラックを消す。再利用する Facial Character トラック（ミュートされていない最初の 1 本）は残して子だけ消す
        /// （シーンの Director がこのトラックに Bind した FacialController を失わないため。自動 Bind は無いので、親を作り直すと Bind が
        /// 外れたままになる。HID-408）。ほかの親トラック（ミュート中・2 本目以降）は子ごと消し、1 Timeline 1 体に戻す。
        /// </summary>
        private static void ClearTimeline(TimelineAsset timeline)
        {
            FacialCharacterTrack keep = FindReusableCharacterTrack(timeline);
            TrackAsset[] outputTracks = ToArray(timeline.GetOutputTracks());
            var scheduled = new HashSet<TrackAsset>();
            for (int i = 0; i < outputTracks.Length; i++)
            {
                if (!ReferenceEquals(outputTracks[i], keep))
                {
                    scheduled.Add(outputTracks[i]);
                }
            }

            for (int i = 0; i < outputTracks.Length; i++)
            {
                TrackAsset track = outputTracks[i];

                // 親トラックそのものは残す。消す対象の祖先を持つトラックは祖先と一緒に消えるので二重に消さない。
                if (!scheduled.Contains(track) || HasScheduledAncestor(track, scheduled))
                {
                    continue;
                }

                timeline.DeleteTrack(track);
            }
        }

        private static bool HasScheduledAncestor(TrackAsset track, HashSet<TrackAsset> scheduled)
        {
            for (TrackAsset parent = track.parent as TrackAsset; parent != null; parent = parent.parent as TrackAsset)
            {
                if (scheduled.Contains(parent))
                {
                    return true;
                }
            }

            return false;
        }

        private static T[] ToArray<T>(IEnumerable<T> items)
        {
            var list = new List<T>();
            foreach (T item in items)
            {
                list.Add(item);
            }

            return list.ToArray();
        }

        private static FacialTimelineBakeAsset FindBakeAsset(string timelinePath)
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(timelinePath);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is FacialTimelineBakeAsset bakeAsset)
                {
                    return bakeAsset;
                }
            }

            return null;
        }

        private static string NormalizeAssetPath(string outputAssetPath)
        {
            string normalized = outputAssetPath.Replace('\\', '/');
            if (!normalized.StartsWith("Assets/", StringComparison.Ordinal)
                && !normalized.StartsWith("Packages/", StringComparison.Ordinal))
            {
                throw new ArgumentException("Output asset path must be inside Assets/ or Packages/.", nameof(outputAssetPath));
            }

            return normalized;
        }

        public sealed class ExportResult
        {
            private ExportResult(
                bool success,
                bool cancelled,
                string recordingPath,
                string outputAssetPath,
                TimelineAsset timeline,
                FacialTimelineBakeAsset bakeAsset,
                bool createdTimeline,
                bool createdBake,
                IReadOnlyList<ChannelDetection> channelDetections)
            {
                Success = success;
                Cancelled = cancelled;
                RecordingPath = recordingPath ?? string.Empty;
                OutputAssetPath = outputAssetPath ?? string.Empty;
                Timeline = timeline;
                BakeAsset = bakeAsset;
                CreatedTimeline = createdTimeline;
                CreatedBake = createdBake;
                ChannelDetections = channelDetections ?? Array.Empty<ChannelDetection>();
            }

            public bool Success { get; }

            public bool Cancelled { get; }

            public string RecordingPath { get; }

            public string OutputAssetPath { get; }

            public TimelineAsset Timeline { get; }

            public FacialTimelineBakeAsset BakeAsset { get; }

            public bool CreatedTimeline { get; }

            public bool CreatedBake { get; }

            /// <summary>書き出した値トラック（入力源の値・目線）の種別と理由（入力源 id 昇順）。</summary>
            public IReadOnlyList<ChannelDetection> ChannelDetections { get; }

            public static ExportResult Succeeded(
                string recordingPath,
                string outputAssetPath,
                TimelineAsset timeline,
                FacialTimelineBakeAsset bakeAsset,
                bool createdTimeline,
                bool createdBake,
                IReadOnlyList<ChannelDetection> channelDetections = null)
            {
                return new ExportResult(
                    true, false, recordingPath, outputAssetPath, timeline, bakeAsset, createdTimeline, createdBake, channelDetections);
            }

            public static ExportResult CreateCancelled(string recordingPath, string outputAssetPath)
            {
                return new ExportResult(false, true, recordingPath, outputAssetPath, null, null, false, false, null);
            }

            public static ExportResult CreateFailed(string recordingPath, string outputAssetPath)
            {
                return new ExportResult(false, false, recordingPath, outputAssetPath, null, null, false, false, null);
            }
        }
    }
}
