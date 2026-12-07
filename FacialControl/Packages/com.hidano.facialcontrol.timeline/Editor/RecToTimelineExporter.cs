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
using Hidano.FacialControl.Timeline.Adapters;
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
    public static class RecToTimelineExporter
    {
        private const string DefaultFallbackLayerName = "Expressions";
        private const double MinimumClipDuration = 1d / 60d;
        private const float AnalogStepTangent = float.PositiveInfinity;
        private const string DefaultBakeAssetName = "FacialTimelineBake";
        private const string OverwriteDialogTitle = "Overwrite Timeline Export";

        // FacialExpressionTrack はトラック名がレイヤー名なので、同名にならないよう区別する。
        private const string LayerWeightTrackNameSuffix = " (weight)";

        /// <summary>書き出す親トラック（Facial Character）の名前。</summary>
        internal const string CharacterTrackName = "Facial Character";

        public static Func<string, string, string, string, bool> ConfirmOverwriteDialog =
            (title, message, ok, cancel) => EditorUtility.DisplayDialog(title, message, ok, cancel);

        public static TimelineAsset CreateTimelineAsset(
            IRecordedEventSequence sequence,
            FacialCharacterProfileSO profileAsset)
        {
            if (profileAsset == null)
            {
                throw new ArgumentNullException(nameof(profileAsset));
            }

            return CreateTimelineAssetInternal(
                sequence,
                TimelineProfileSource.Resolve(profileAsset),
                CollectGazeDetectionContext(profileAsset),
                null,
                ResolveRecordedBlendShapeNames(sequence));
        }

        /// <param name="referenceBlendShapeNames">
        /// 値提供型の BlendShape 名の解決に使う名前列（FacialController と同じ並び）。null なら index で保存する。
        /// </param>
        public static TimelineAsset CreateTimelineAsset(
            IRecordedEventSequence sequence,
            FacialProfile profile,
            IReadOnlyCollection<string> gazeSourceIds = null,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides = null,
            IReadOnlyList<string> referenceBlendShapeNames = null)
        {
            return CreateTimelineAssetInternal(
                sequence,
                profile,
                CreateExplicitGazeContext(gazeSourceIds),
                sourceKindOverrides,
                referenceBlendShapeNames);
        }

        private static TimelineAsset CreateTimelineAssetInternal(
            IRecordedEventSequence sequence,
            FacialProfile profile,
            GazeDetectionContext gazeContext,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides,
            IReadOnlyList<string> referenceBlendShapeNames)
        {
            ValidateSequence(sequence);

            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            PopulateTimelineInternal(timeline, sequence, profile, gazeContext, sourceKindOverrides, referenceBlendShapeNames);
            return timeline;
        }

        /// <param name="referenceBlendShapeNames">
        /// 値提供型の BlendShape 名の解決に使う名前列（FacialController と同じ並び）。null なら index で保存する。
        /// </param>
        public static void PopulateTimeline(
            TimelineAsset timeline,
            IRecordedEventSequence sequence,
            FacialProfile profile,
            IReadOnlyCollection<string> gazeSourceIds = null,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides = null,
            IReadOnlyList<string> referenceBlendShapeNames = null)
        {
            PopulateTimelineInternal(
                timeline,
                sequence,
                profile,
                CreateExplicitGazeContext(gazeSourceIds),
                sourceKindOverrides,
                referenceBlendShapeNames);
        }

        /// <summary>
        /// <see cref="CreateTimelineAsset(IRecordedEventSequence, FacialCharacterProfileSO)"/> と同じ規則（Profile の Gaze 宣言・REC の
        /// BlendShape 名）で、呼び出し側が用意した <paramref name="timeline"/> にトラックを作る。作りかけで例外が出ても、
        /// 呼び出し側が自分の持つ <paramref name="timeline"/> を破棄できる（REC から直接 AnimationClip を書き出す経路。HID-409）。
        /// </summary>
        internal static void PopulateTimelineForProfileAsset(
            TimelineAsset timeline,
            IRecordedEventSequence sequence,
            FacialCharacterProfileSO profileAsset,
            FacialProfile profile)
        {
            if (profileAsset == null)
            {
                throw new ArgumentNullException(nameof(profileAsset));
            }

            PopulateTimelineInternal(
                timeline,
                sequence,
                profile,
                CollectGazeDetectionContext(profileAsset),
                null,
                ResolveRecordedBlendShapeNames(sequence));
        }

        private static List<ChannelDetection> PopulateTimelineInternal(
            TimelineAsset timeline,
            IRecordedEventSequence sequence,
            FacialProfile profile,
            GazeDetectionContext gazeContext,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides,
            IReadOnlyList<string> referenceBlendShapeNames)
        {
            if (timeline == null)
            {
                throw new ArgumentNullException(nameof(timeline));
            }

            ValidateSequence(sequence);

            // すべての Facial トラックはキャラ 1 体ぶんの親トラックの子にする（親に FacialController を Bind して再生する。HID-408）。
            FacialCharacterTrack character = ResolveCharacterTrack(timeline);

            List<ExpressionClipInfo> expressionClips = BuildExpressionClips(sequence, profile);
            CreateExpressionTracks(timeline, character, expressionClips);

            List<AnalogTrackInfo> analogTracks = BuildAnalogTracks(
                sequence, gazeContext, sourceKindOverrides, out List<ChannelDetection> detections);
            CreateAnalogTracks(character, analogTracks, sequence.DurationSeconds, sequence as RecEventSequenceAdapter);

            List<ValueProviderTrackBuilder.SourceTrack> valueProviderTracks =
                BuildValueProviderTracks(sequence, referenceBlendShapeNames, detections, warn: true);
            CreateValueProviderTracks(character, valueProviderTracks, sequence.DurationSeconds);

            // レイヤー weight（発話ゲート等が書く inter-layer weight）は REC 再生と同じ結果にするためトラックにする（HID-182）。
            IReadOnlyList<RecordedLayerWeightSample> layerWeights = (sequence as RecEventSequenceAdapter)?.LayerWeightSamples;
            CreateLayerWeightTracks(character, LayerWeightTrackBuilder.Build(layerWeights), sequence.DurationSeconds);

            detections.Sort((left, right) => string.CompareOrdinal(left.SourceId, right.SourceId));
            return detections;
        }

        /// <summary>
        /// REC を TimelineAsset として書き出す。出力は TimelineAsset 1 つ（Bake サブアセットと全 Facial トラックの Bake 参照を含む）で完結し、
        /// シーン上の PlayableDirector には触れない（Req 10.5）。再生するには、PlayableDirector に TimelineAsset をセットし、
        /// Facial Character トラックに FacialController を Bind する（HID-408）。
        /// </summary>
        /// <param name="sourceKindOverrides">
        /// チャネル種別の上書き（プログラム・テスト用途。Export ウィンドウは渡さない）。キーは入力源 id。
        /// <paramref name="sourceRemap"/> で付け替えた入力源は、REC 上の元の id と付け替え後の id のどちらでも指定でき、両方あれば元の id を優先する。
        /// </param>
        /// <param name="sourceRemap">REC の入力源 id / レイヤー名を対象 Profile の id / 名前へ付け替える対応表（HID-412）。null なら付け替えない。</param>
        public static bool TryExportTimelineAsset(
            string recordingPath,
            FacialCharacterProfileSO profileAsset,
            string outputAssetPath,
            out ExportResult result,
            TimelineAsset existingTimeline = null,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides = null,
            RecSourceRemap sourceRemap = null)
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

            if (!RecFileReader.TryRead(recordingPath, out RecBinaryFormat.ReadResult readResult))
            {
                result = ExportResult.CreateFailed(recordingPath, outputAssetPath);
                return false;
            }

            // 入力源・レイヤーを対象キャラの構成へ付け替える（HID-412）。対応先の重複・不正な id があれば書き出さない。
            FacialProfile profile = TimelineProfileSource.Resolve(profileAsset);
            if (!TryCheckSourceRemap(readResult.Timeline, profile, profileAsset.name, sourceRemap, recordingPath))
            {
                result = ExportResult.CreateFailed(recordingPath, outputAssetPath);
                return false;
            }

            var sequence = new RecEventSequenceAdapter(readResult.Timeline, sourceRemap);
            GazeDetectionContext gazeContext = CollectGazeDetectionContext(profileAsset);

            string normalizedPath = NormalizeAssetPath(outputAssetPath);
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
                List<ChannelDetection> detections = PopulateTimelineInternal(
                    targetTimeline,
                    sequence,
                    profile,
                    gazeContext,
                    sourceKindOverrides,
                    ResolveRecordedBlendShapeNames(sequence));
                WarnSkippedExpressionRecords(sequence, recordingPath);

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
        /// レイヤー・表情と、除外で書き出さない表情トリガーは 1 回の Warning にまとめて示し、書き出しは続ける（無言で捨てない）。
        /// </summary>
        private static bool TryCheckSourceRemap(
            RecTimeline timeline,
            FacialProfile profile,
            string profileName,
            RecSourceRemap sourceRemap,
            string recordingPath)
        {
            return TryCheckSourceRemap(timeline, profile, profileName, sourceRemap, recordingPath, out IReadOnlyList<string> _);
        }

        /// <param name="problems">未対応・除外・衝突の一覧（<see cref="RecSourceRemapResolver.DescribeProblems"/>。対応表が null なら空）。</param>
        /// <remarks>REC から直接 AnimationClip を書き出す経路（HID-409）も同じ判定とログを使う。</remarks>
        internal static bool TryCheckSourceRemap(
            RecTimeline timeline,
            FacialProfile profile,
            string profileName,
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

            RecRemapReport report = RecSourceRemapResolver.Analyze(timeline, profile, sourceRemap);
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
                Debug.LogWarning(
                    $"[RecToTimelineExporter] '{recordingPath}' has sources / layers / expressions that the profile '{profileName}' " +
                    "does not play back. Map them to the profile's input sources and layers in REC Export if needed:\n" +
                    string.Join("\n", problems));
            }

            return true;
        }

        /// <summary>
        /// 系1 の時刻付きレコード（kind 9 / 10）を Export 対象外として読み捨てたことを、Export 1 回につき 1 回だけ件数付きで警告する。
        /// </summary>
        /// <remarks>
        /// 系1（<c>ExpressionUseCase</c> / <c>FacialController.Activate</c> 経由の Expression 操作）は REC 再生では再現されるが、
        /// Timeline に表現するトラックが無いため Export した Timeline の再生では再現されない。無言では捨てず、件数は 1 行にまとめる（Console を埋めないため）。
        /// </remarks>
        internal static void WarnSkippedExpressionRecords(RecEventSequenceAdapter sequence, string recordingPath)
        {
            if (sequence.SkippedExpressionEventCount <= 0)
            {
                return;
            }

            Debug.LogWarning(
                $"[RecToTimelineExporter] '{recordingPath}' contains {sequence.SkippedExpressionEventCount} expression activate/deactivate " +
                "record(s) (kind 9 / 10: expressions driven through ExpressionUseCase / FacialController.Activate). Timeline has no track " +
                "for them, so they are not exported and the exported Timeline does not reproduce those expression changes.");
        }

        /// <summary>
        /// REC に記録された録画時のホストの BlendShape 名（index = 値提供型の BlendShape index）。記録が無ければ null（index で保存する）。
        /// </summary>
        /// <remarks>
        /// 参照モデル等から名前を推測しない。mask のバイト数は BlendShape 数を 8 単位でしか表さないため、
        /// 録画時と BlendShape が 1 つ違うモデルでも一致とみなし、名前が 1 つずつずれて割り当てられていた（HID-180）。
        /// </remarks>
        private static IReadOnlyList<string> ResolveRecordedBlendShapeNames(IRecordedEventSequence sequence)
        {
            IReadOnlyList<string> names = (sequence as RecEventSequenceAdapter)?.BlendShapeNames;
            return names != null && names.Count > 0 ? names : null;
        }

        private static List<ValueProviderTrackBuilder.SourceTrack> BuildValueProviderTracks(
            IRecordedEventSequence sequence,
            IReadOnlyList<string> referenceBlendShapeNames,
            List<ChannelDetection> detections,
            bool warn)
        {
            List<ValueProviderTrackBuilder.SourceTrack> built = ValueProviderTrackBuilder.Build(sequence, referenceBlendShapeNames);
            var tracks = new List<ValueProviderTrackBuilder.SourceTrack>(built.Count);
            var indexedSourceIds = new List<string>();
            for (int i = 0; i < built.Count; i++)
            {
                ValueProviderTrackBuilder.SourceTrack track = built[i];
                if (ContainsSource(detections, track.SourceId))
                {
                    // 同じ source id の Analog トラックがある（1 つの入力源が両方の型として記録された）。ChannelSubId が重複すると
                    // 再生側が後続を不正扱いするため、先に作った Analog を残す。
                    if (warn)
                    {
                        Debug.LogWarning(
                            $"[RecToTimelineExporter] Source '{track.SourceId}' has both analog and value-provider records. " +
                            "Only the analog channel is exported.");
                    }

                    continue;
                }

                if (warn && track.RejectedRecords > 0)
                {
                    Debug.LogWarning(
                        $"[RecToTimelineExporter] Value-provider source '{track.SourceId}' has {track.RejectedRecords} record(s) whose " +
                        "mask / value count does not match. They are skipped (REC playback skips them as well).");
                }

                if (!track.NamesResolved)
                {
                    indexedSourceIds.Add(track.SourceId);
                }

                tracks.Add(track);
                detections.Add(new ChannelDetection(
                    track.SourceId,
                    FacialValueChannelKind.ValueProvider,
                    track.NamesResolved ? ChannelDetectionReason.ValueProviderNamed : ChannelDetectionReason.ValueProviderIndexed,
                    track.RecordedIndices.Length));
            }

            if (warn && indexedSourceIds.Count > 0)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] BlendShape names could not be resolved for value-provider source(s) " +
                    $"'{string.Join("', '", indexedSourceIds)}', so their BlendShapes are stored by recorded index " +
                    "(playback maps them correctly only on a character with the same BlendShape layout as the recording). " +
                    "Recordings made with an older REC package do not contain BlendShape names; record again to store them by name.");
            }

            return tracks;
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

        private static bool ContainsSource(List<ChannelDetection> detections, string sourceId)
        {
            for (int i = 0; i < detections.Count; i++)
            {
                if (string.Equals(detections[i].SourceId, sourceId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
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

        private static void CreateValueProviderTracks(
            FacialCharacterTrack character,
            List<ValueProviderTrackBuilder.SourceTrack> tracks,
            double durationSeconds)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                ValueProviderTrackBuilder.SourceTrack trackInfo = tracks[i];
                var track = character.CreateChildTrack<FacialValueTrack>(trackInfo.SourceId);
                track.ChannelSubId = trackInfo.SourceId;
                track.ChannelKind = FacialValueChannelKind.ValueProvider;

                TimelineClip clip = track.CreateClip<FacialValueClip>();
                clip.start = trackInfo.ClipStart;
                clip.duration = Math.Max(MinimumClipDuration, durationSeconds - trackInfo.ClipStart);

                var valueClip = (FacialValueClip)clip.asset;
                valueClip.Axes = trackInfo.Values;
                valueClip.BlendShapeNames = trackInfo.BlendShapeNames;
                valueClip.BlendShapeIndices = trackInfo.RecordedIndices;
                valueClip.Contributes = trackInfo.Contributes;
                valueClip.Validity = trackInfo.Validity;
                valueClip.Coverages = trackInfo.Coverages;
            }
        }

        /// <summary>
        /// REC の値チャネルごとに、Export で使うチャネル種別と判定理由・軸数を返す（source id 昇順）。
        /// Analog イベントを持つ source と、寄与 BlendShape のある値提供型レコードを持つ source を含む。
        /// トリガー専用の source は含めない。
        /// </summary>
        public static IReadOnlyList<ChannelDetection> DetectChannels(
            RecBinaryFormat.ReadResult readResult,
            FacialCharacterProfileSO profileAsset)
        {
            if (readResult.Timeline == null)
            {
                throw new ArgumentException("REC timeline is missing.", nameof(readResult));
            }

            return DetectChannels(new RecEventSequenceAdapter(readResult.Timeline), profileAsset);
        }

        /// <summary>
        /// <see cref="DetectChannels(RecBinaryFormat.ReadResult, FacialCharacterProfileSO)"/> の記録列版。
        /// <paramref name="sourceKindOverrides"/> はプログラム・テスト用途の種別上書き（キーは入力源 id。対応表で付け替えた列なら、
        /// REC 上の元の id と付け替え後の id のどちらでも指定でき、元の id を優先する）。
        /// </summary>
        /// <remarks>
        /// Gaze 判定順: (1) 規約 id のチャネル id が GazeChannels にある →
        /// (2) Profile の binding の gaze 宣言（slug + チャネル id、またはワイルドカード宣言の slug）→
        /// (3) Gaze 候補でも 2 軸でないサンプルを含めば Analog（Warning を出して継続）→ (4) それ以外は Analog。
        /// 明示 source id による判定は <see cref="FacialProfile"/> 版の <c>gazeSourceIds</c> 引数でのみ行う
        /// (GazeChannel の旧 source id は HID-196 で削除した)。
        /// </remarks>
        public static IReadOnlyList<ChannelDetection> DetectChannels(
            IRecordedEventSequence sequence,
            FacialCharacterProfileSO profileAsset,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides = null)
        {
            if (sequence == null)
            {
                throw new ArgumentNullException(nameof(sequence));
            }

            List<SourceSamples> sources = GroupAnalogEventsBySource(sequence);
            GazeDetectionContext context = profileAsset != null
                ? CollectGazeDetectionContext(profileAsset)
                : GazeDetectionContext.Empty();
            var detections = new List<ChannelDetection>(sources.Count);
            for (int i = 0; i < sources.Count; i++)
            {
                detections.Add(Detect(sources[i], context, sourceKindOverrides, sequence as RecEventSequenceAdapter));
            }

            BuildValueProviderTracks(sequence, ResolveRecordedBlendShapeNames(sequence), detections, warn: false);
            detections.Sort((left, right) => string.CompareOrdinal(left.SourceId, right.SourceId));
            return detections;
        }

        /// <param name="recSequence">
        /// REC から読んだ列（それ以外は null）。対応表で付け替えた入力源は、REC 上の元の id と付け替え後の id の両方で判定する（HID-412）。
        /// </param>
        private static ChannelDetection Detect(
            SourceSamples source,
            GazeDetectionContext context,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides,
            RecEventSequenceAdapter recSequence)
        {
            string sourceId = source.SourceId;
            int maxAxisCount = 0;
            bool hasNonGazeAxisCount = false;
            for (int i = 0; i < source.Events.Count; i++)
            {
                int axisCount = source.Events[i].Axes.Length;
                maxAxisCount = Math.Max(maxAxisCount, axisCount);
                hasNonGazeAxisCount |= axisCount != 2;
            }

            // 付け替えた入力源は、REC 上の元の id と付け替え後の id のどちらかが手がかりに合えば判定する。元の id の Gaze の手がかり
            // （規約 id・binding の宣言）も、対象 Profile のヒント（wildcard slug 等）が新しい id にだけ合う場合も拾うため（HID-412）。
            // 上書きは元の id を優先する。
            string recordedSourceId = recSequence != null ? recSequence.GetRecordedSourceId(sourceId) : sourceId;
            bool remapped = !string.Equals(recordedSourceId, sourceId, StringComparison.Ordinal);
            ChannelDetectionReason gazeReason;
            bool wantsGaze;
            if (TryGetSourceKindOverride(sourceKindOverrides, recordedSourceId, out FacialValueChannelKind overrideKind)
                || (remapped && TryGetSourceKindOverride(sourceKindOverrides, sourceId, out overrideKind)))
            {
                if (overrideKind != FacialValueChannelKind.Gaze)
                {
                    return new ChannelDetection(sourceId, overrideKind, ChannelDetectionReason.Overridden, maxAxisCount);
                }

                wantsGaze = true;
                gazeReason = ChannelDetectionReason.Overridden;
            }
            else
            {
                wantsGaze = TryDetectGaze(recordedSourceId, context, out gazeReason)
                    || (remapped && TryDetectGaze(sourceId, context, out gazeReason));
            }

            if (!wantsGaze)
            {
                return new ChannelDetection(sourceId, FacialValueChannelKind.Analog, ChannelDetectionReason.DefaultAnalog, maxAxisCount);
            }

            if (hasNonGazeAxisCount)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] Gaze source '{sourceId}' has non-2D samples. It is exported as Analog instead.");
                return new ChannelDetection(sourceId, FacialValueChannelKind.Analog, ChannelDetectionReason.NonTwoAxisSamples, maxAxisCount);
            }

            return new ChannelDetection(sourceId, FacialValueChannelKind.Gaze, gazeReason, maxAxisCount);
        }

        private static bool TryDetectGaze(string sourceId, GazeDetectionContext context, out ChannelDetectionReason reason)
        {
            if (context.ExplicitSourceIds.Contains(sourceId))
            {
                reason = ChannelDetectionReason.ExplicitGazeSourceId;
                return true;
            }

            bool parsed = GazeSourceIdConvention.TryParse(sourceId, out string slug, out string channelId, out _);
            if (parsed && context.ChannelIds.Contains(channelId))
            {
                reason = ChannelDetectionReason.ConventionGazeChannel;
                return true;
            }

            string sourceSlug = parsed ? slug : ExtractSlug(sourceId);
            if (!string.IsNullOrEmpty(sourceSlug))
            {
                if (context.WildcardSlugs.Contains(sourceSlug)
                    || (parsed
                        && context.DeclaredChannels.TryGetValue(sourceSlug, out HashSet<string> declared)
                        && declared.Contains(channelId)))
                {
                    reason = ChannelDetectionReason.GazeProviderDeclaration;
                    return true;
                }
            }

            reason = ChannelDetectionReason.DefaultAnalog;
            return false;
        }

        private static string ExtractSlug(string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                return null;
            }

            int colon = sourceId.IndexOf(':');
            return colon > 0 ? sourceId.Substring(0, colon) : null;
        }

        private static void ValidateSequence(IRecordedEventSequence sequence)
        {
            if (sequence == null)
            {
                throw new ArgumentNullException(nameof(sequence));
            }

            if (sequence.DurationSeconds < 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(sequence), "Duration must be non-negative.");
            }

            double lastTime = 0d;
            bool first = true;
            for (int i = 0; i < sequence.Count; i++)
            {
                RecordedEvent evt = sequence[i];
                if (!first && evt.TimeSeconds < lastTime)
                {
                    throw new ArgumentException("Recorded events must be sorted by non-decreasing time.", nameof(sequence));
                }

                if (evt.TimeSeconds > sequence.DurationSeconds)
                {
                    throw new ArgumentException("Recorded event time exceeds the declared duration.", nameof(sequence));
                }

                if (evt.Kind == RecordedEventKind.AnalogValue && evt.AxisCount <= 0)
                {
                    throw new ArgumentException("Analog events must have at least one axis.", nameof(sequence));
                }

                lastTime = evt.TimeSeconds;
                first = false;
            }
        }

        private static List<ExpressionClipInfo> BuildExpressionClips(IRecordedEventSequence sequence, FacialProfile profile)
        {
            var clips = new List<ExpressionClipInfo>();
            // 録画時は入力源ごとに別のスタックを持つ。入力源ごとに振り分け先のレイヤーが違い得るので、Off は同じ入力源の On と組にする。
            var openClipsByExpression = new Dictionary<(string SourceId, string ExpressionId), Stack<OpenExpressionClip>>();
            var triggerSourcesByLayer = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var warnedTriggers = new HashSet<(string SourceId, string ExpressionId)>();
            string fallbackLayerName = ResolveFallbackLayerName(profile);

            for (int i = 0; i < sequence.Count; i++)
            {
                RecordedEvent evt = sequence[i];
                var key = (evt.SourceId ?? string.Empty, evt.ExpressionId);
                if (evt.Kind == RecordedEventKind.TriggerOn)
                {
                    IReadOnlyList<string> layerNames = ResolveTriggerLayers(
                        profile, evt, fallbackLayerName, warnedTriggers);

                    if (!openClipsByExpression.TryGetValue(key, out Stack<OpenExpressionClip> openClips))
                    {
                        openClips = new Stack<OpenExpressionClip>();
                        openClipsByExpression.Add(key, openClips);
                    }

                    openClips.Push(new OpenExpressionClip(evt.ExpressionId, layerNames, evt.TimeSeconds, i, evt.IsBaseline));
                    for (int l = 0; l < layerNames.Count; l++)
                    {
                        AddTriggerSource(triggerSourcesByLayer, layerNames[l], evt.SourceId);
                    }

                    continue;
                }

                if (evt.Kind != RecordedEventKind.TriggerOff)
                {
                    continue;
                }

                if (!openClipsByExpression.TryGetValue(key, out Stack<OpenExpressionClip> pendingClips)
                    || pendingClips.Count == 0)
                {
                    continue;
                }

                OpenExpressionClip openClip = pendingClips.Pop();
                for (int l = 0; l < openClip.LayerNames.Count; l++)
                {
                    clips.Add(new ExpressionClipInfo(
                        openClip.ExpressionId,
                        openClip.LayerNames[l],
                        openClip.StartTime,
                        evt.TimeSeconds,
                        openClip.Sequence,
                        openClip.IsBaseline));
                }
            }

            foreach (KeyValuePair<(string SourceId, string ExpressionId), Stack<OpenExpressionClip>> pair in openClipsByExpression)
            {
                foreach (OpenExpressionClip openClip in pair.Value)
                {
                    for (int l = 0; l < openClip.LayerNames.Count; l++)
                    {
                        clips.Add(new ExpressionClipInfo(
                            openClip.ExpressionId,
                            openClip.LayerNames[l],
                            openClip.StartTime,
                            sequence.DurationSeconds,
                            openClip.Sequence,
                            openClip.IsBaseline,
                            isHeldToEnd: true));
                    }
                }
            }

            clips.Sort(ExpressionClipInfoComparer.Instance);
            WarnMergedTriggerSources(triggerSourcesByLayer);
            return clips;
        }

        /// <summary>
        /// 表情トリガーの Clip を置くレイヤーを、録画時に表情が出たレイヤーと同じに決める（HID-296）。
        /// </summary>
        /// <remarks>
        /// <para>録画時のトリガー型入力源は、入力源を宣言したレイヤーごとに子スタックを持ち、表情を Expression.Layer の子スタックへ積む。
        /// Expression.Layer がその入力源を宣言していないとき（Profile に無い表情を含む）は、宣言している全レイヤーの子スタックへ積む
        /// （<c>ExpressionTriggerInputSourceBase</c>。HID-418）。ここでも同じ規則で、宣言しているレイヤーそれぞれに Clip を置く。</para>
        /// <para>記録の入力源 id を宣言しているレイヤーが Profile に 1 つも無い（記録の id と宣言の id が違う・宣言が無い）ときは、
        /// 録画時の振り分けを判断できないので、従来どおり Expression.Layer（Profile に無い表情は既定のレイヤー）に置く。</para>
        /// <para>判断に使うのは Export 先の Profile の宣言（対応表を当てた後の id）。録画時と同じ Profile なら録画時のレイヤーと一致する。</para>
        /// <para>警告は (入力源, 表情) ごとに 1 回だけ出す。</para>
        /// </remarks>
        private static IReadOnlyList<string> ResolveTriggerLayers(
            FacialProfile profile,
            RecordedEvent evt,
            string fallbackLayerName,
            HashSet<(string SourceId, string ExpressionId)> warnedTriggers)
        {
            Expression? expression = profile.FindExpressionById(evt.ExpressionId);
            string expressionLayer = expression.HasValue ? profile.GetEffectiveLayer(expression.Value) : null;
            IReadOnlyList<string> declaringLayers = string.IsNullOrEmpty(evt.SourceId)
                ? Array.Empty<string>()
                : RecSourceRemapResolver.FindDeclaringLayers(profile, evt.SourceId);

            if (expressionLayer != null && (declaringLayers.Count == 0 || Contains(declaringLayers, expressionLayer)))
            {
                return new[] { expressionLayer };
            }

            bool firstWarning = warnedTriggers.Add((evt.SourceId ?? string.Empty, evt.ExpressionId));
            if (declaringLayers.Count == 0)
            {
                if (firstWarning)
                {
                    Debug.LogWarning(
                        $"[RecToTimelineExporter] Missing expression '{evt.ExpressionId}' at {evt.TimeSeconds:0.###}s. The clip is exported to layer '{fallbackLayerName}'.");
                }

                return new[] { fallbackLayerName };
            }

            if (firstWarning)
            {
                string reason = expressionLayer != null
                    ? $"its layer '{expressionLayer}' does not declare input source '{evt.SourceId}'"
                    : "it is missing from the profile";
                Debug.LogWarning(
                    $"[RecToTimelineExporter] Expression '{evt.ExpressionId}' is exported to the layers that declare input source '{evt.SourceId}' " +
                    $"({string.Join(", ", declaringLayers)}) because {reason}. These are the layers the expression plays on with this profile " +
                    "(the trigger input source pushes it to every layer that declares the source).");
            }

            return declaringLayers;
        }

        private static bool Contains(IReadOnlyList<string> names, string name)
        {
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static void AddTriggerSource(Dictionary<string, HashSet<string>> sourcesByLayer, string layerName, string sourceId)
        {
            if (string.IsNullOrEmpty(sourceId))
            {
                return;
            }

            if (!sourcesByLayer.TryGetValue(layerName, out HashSet<string> sources))
            {
                sources = new HashSet<string>(StringComparer.Ordinal);
                sourcesByLayer.Add(layerName, sources);
            }

            sources.Add(sourceId);
        }

        /// <summary>
        /// 同じレイヤーの表情を複数の trigger 入力源から押した記録を、Export 1 回につき 1 回だけ警告する（HID-298）。
        /// </summary>
        /// <remarks>
        /// 録画時は入力源ごとに別のスタックを持ち、レイヤーで weighted-sum される。Timeline の表情トラックはレイヤーごとに
        /// 1 つのスタックへまとめるため、LastWins の結果や戻り先の表情が REC 再生と変わり得る。入力源ごとのスタックの再現は
        /// 行わない（トラックの構成を変える必要があるため別 Issue）が、無言では食い違わせない。
        /// </remarks>
        private static void WarnMergedTriggerSources(Dictionary<string, HashSet<string>> sourcesByLayer)
        {
            List<string> mergedLayers = null;
            foreach (KeyValuePair<string, HashSet<string>> pair in sourcesByLayer)
            {
                if (pair.Value.Count > 1)
                {
                    var sources = new List<string>(pair.Value);
                    sources.Sort(StringComparer.Ordinal);
                    (mergedLayers ??= new List<string>()).Add($"{pair.Key} ({string.Join(", ", sources)})");
                }
            }

            if (mergedLayers == null)
            {
                return;
            }

            mergedLayers.Sort(StringComparer.Ordinal);
            Debug.LogWarning(
                "[RecToTimelineExporter] Expressions on the same layer were triggered from multiple input sources: " +
                $"{string.Join("; ", mergedLayers)}. While recording each input source kept its own expression stack, " +
                "but the exported expression track merges them into one stack per layer, so the result may differ from REC playback " +
                "where the stacks overlap.");
        }

        private static void CreateExpressionTracks(TimelineAsset timeline, FacialCharacterTrack character, List<ExpressionClipInfo> clips)
        {
            if (clips == null || clips.Count == 0)
            {
                return;
            }

            var clipsByLayer = new Dictionary<string, List<ExpressionClipInfo>>(StringComparer.Ordinal);
            for (int i = 0; i < clips.Count; i++)
            {
                ExpressionClipInfo clip = clips[i];
                if (!clipsByLayer.TryGetValue(clip.LayerName, out List<ExpressionClipInfo> layerClips))
                {
                    layerClips = new List<ExpressionClipInfo>();
                    clipsByLayer.Add(clip.LayerName, layerClips);
                }

                layerClips.Add(clip);
            }

            foreach (KeyValuePair<string, List<ExpressionClipInfo>> pair in clipsByLayer)
            {
                pair.Value.Sort(ExpressionClipInfoComparer.Instance);

                FacialExpressionTrack rootTrack = character.CreateChildTrack<FacialExpressionTrack>(pair.Key);
                var lanes = new List<ExpressionLane>
                {
                    new ExpressionLane(rootTrack),
                };

                for (int i = 0; i < pair.Value.Count; i++)
                {
                    ExpressionClipInfo clip = pair.Value[i];
                    int laneIndex = FindAvailableLane(lanes, clip.StartTime);
                    if (laneIndex < 0)
                    {
                        laneIndex = lanes.Count;
                        lanes.Add(new ExpressionLane(
                            timeline.CreateTrack<FacialExpressionTrack>(rootTrack, $"{rootTrack.name} Lane {laneIndex}")));
                    }

                    TimelineClip timelineClip = lanes[laneIndex].Track.CreateClip<FacialExpressionClip>();
                    timelineClip.start = clip.StartTime;
                    timelineClip.duration = Math.Max(0d, clip.EndTime - clip.StartTime);
                    var expressionClipAsset = (FacialExpressionClip)timelineClip.asset;
                    expressionClipAsset.ExpressionId = clip.ExpressionId;
                    // 録画開始時に押されていた表情は、REC 再生と同じく先頭から遷移なしで有効にする（HID-298）。
                    expressionClipAsset.StartsActive = clip.IsBaseline;
                    // 録画の終わりまで押していた表情は、REC 再生と同じく終わりで離さない（HID-318）。
                    expressionClipAsset.EndsActive = clip.IsHeldToEnd;
                    lanes[laneIndex].LastEndTime = clip.EndTime;
                }
            }
        }

        private static int FindAvailableLane(List<ExpressionLane> lanes, double clipStartTime)
        {
            for (int i = 0; i < lanes.Count; i++)
            {
                if (lanes[i].LastEndTime <= clipStartTime)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Analog イベントを source ごとにまとめる（source id 昇順）。</summary>
        private static List<SourceSamples> GroupAnalogEventsBySource(IRecordedEventSequence sequence)
        {
            var analogEventsBySource = new Dictionary<string, List<AnalogEventInfo>>(StringComparer.Ordinal);
            for (int i = 0; i < sequence.Count; i++)
            {
                RecordedEvent evt = sequence[i];
                if (evt.Kind != RecordedEventKind.AnalogValue)
                {
                    continue;
                }

                if (!analogEventsBySource.TryGetValue(evt.SourceId, out List<AnalogEventInfo> sourceEvents))
                {
                    sourceEvents = new List<AnalogEventInfo>();
                    analogEventsBySource.Add(evt.SourceId, sourceEvents);
                }

                sourceEvents.Add(new AnalogEventInfo(evt.TimeSeconds, evt.Axes));
            }

            var sources = new List<SourceSamples>(analogEventsBySource.Count);
            foreach (KeyValuePair<string, List<AnalogEventInfo>> pair in analogEventsBySource)
            {
                sources.Add(new SourceSamples(pair.Key, pair.Value));
            }

            sources.Sort((left, right) => string.CompareOrdinal(left.SourceId, right.SourceId));
            return sources;
        }

        private static List<AnalogTrackInfo> BuildAnalogTracks(
            IRecordedEventSequence sequence,
            GazeDetectionContext gazeContext,
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides,
            out List<ChannelDetection> detections)
        {
            List<SourceSamples> sources = GroupAnalogEventsBySource(sequence);
            var tracks = new List<AnalogTrackInfo>(sources.Count);
            detections = new List<ChannelDetection>(sources.Count);
            for (int i = 0; i < sources.Count; i++)
            {
                ChannelDetection detection = Detect(sources[i], gazeContext, sourceKindOverrides, sequence as RecEventSequenceAdapter);
                detections.Add(detection);
                tracks.Add(new AnalogTrackInfo(sources[i].SourceId, detection.Kind, detection.AxisCount, sources[i].Events));
            }

            return tracks;
        }

        private static bool TryGetSourceKindOverride(
            IReadOnlyDictionary<string, FacialValueChannelKind> sourceKindOverrides,
            string sourceId,
            out FacialValueChannelKind kind)
        {
            if (sourceKindOverrides != null && !string.IsNullOrEmpty(sourceId))
            {
                return sourceKindOverrides.TryGetValue(sourceId, out kind);
            }

            kind = default;
            return false;
        }

        /// <param name="recSequence">
        /// REC から読んだ列（それ以外の列なら null）。REC の Gaze トラックには録画時の目線ボーンのパスを持たせ、
        /// パスを記録していない REC（旧形式を含む）の Gaze トラックは作らない（HID-192。書き出し側のモデルで
        /// 目線ボーンを推測しない）。
        /// </param>
        private static void CreateAnalogTracks(
            FacialCharacterTrack character,
            List<AnalogTrackInfo> tracks,
            double durationSeconds,
            RecEventSequenceAdapter recSequence)
        {
            if (tracks == null || tracks.Count == 0)
            {
                return;
            }

            List<string> skippedGazeSourceIds = null;
            for (int i = 0; i < tracks.Count; i++)
            {
                AnalogTrackInfo trackInfo = tracks[i];
                bool isRecGaze = recSequence != null && trackInfo.ChannelKind == FacialValueChannelKind.Gaze;
                if (isRecGaze && !recSequence.HasGazeEyeBonePaths)
                {
                    (skippedGazeSourceIds ??= new List<string>()).Add(trackInfo.SourceId);
                    continue;
                }

                var track = character.CreateChildTrack<FacialValueTrack>(trackInfo.SourceId);
                track.ChannelSubId = trackInfo.SourceId;
                track.ChannelKind = trackInfo.ChannelKind;
                if (isRecGaze)
                {
                    track.LeftEyeBonePath = recSequence.LeftEyeBonePath;
                    track.RightEyeBonePath = recSequence.RightEyeBonePath;
                }

                // REC 再生は再生開始時に録画開始時の値（基準 kind 6。無ければ全軸 0）を入れ、最初のサンプルまで保持する
                // （RecAnalogInjector）。Clip を t=0 から始めて 0 のキーを置き、基準の無い記録では最初のサンプルより前も揃える。
                // 基準の値は RecEventSequenceAdapter が t=0 のサンプルとして渡し、同時刻の後勝ちで 0 のキーを置き換える（HID-298）。
                TimelineClip clip = track.CreateClip<FacialValueClip>();
                clip.start = 0d;
                clip.duration = Math.Max(MinimumClipDuration, durationSeconds);
                ((FacialValueClip)clip.asset).Axes = BuildAnalogAxisCurves(trackInfo);
            }

            if (skippedGazeSourceIds != null)
            {
                // ソースごとには出さず 1 行にまとめる（Console を埋めないため）。
                Debug.LogWarning(
                    $"[RecToTimelineExporter] This recording has no gaze eye bone paths (recorded before they were supported, " +
                    $"or the eye bones could not be resolved while recording). Skipped {skippedGazeSourceIds.Count} gaze track(s): " +
                    $"{string.Join(", ", skippedGazeSourceIds)}. Other tracks are exported as usual.");
            }
        }

        /// <summary>
        /// Analog / 目線の軸ごとの階段カーブ（Clip の開始 = t=0 基準）。REC 再生は次のサンプルまで直前の値を保持するため、
        /// 全キーの接線を無限大にする（滑らかな補間ではサンプル間の値が REC 再生と食い違う。HID-317）。
        /// </summary>
        private static AnimationCurve[] BuildAnalogAxisCurves(AnalogTrackInfo trackInfo)
        {
            var axes = new AnimationCurve[trackInfo.AxisCount];
            var keys = new List<Keyframe>(trackInfo.Events.Count + 1);
            for (int axisIndex = 0; axisIndex < trackInfo.AxisCount; axisIndex++)
            {
                keys.Clear();
                AddAnalogStepKey(keys, 0f, 0f);
                for (int eventIndex = 0; eventIndex < trackInfo.Events.Count; eventIndex++)
                {
                    AnalogEventInfo evt = trackInfo.Events[eventIndex];
                    float value = axisIndex < evt.Axes.Length ? evt.Axes[axisIndex] : 0f;
                    AddAnalogStepKey(keys, (float)evt.TimeSeconds, value);
                }

                axes[axisIndex] = new AnimationCurve(keys.ToArray());
            }

            return axes;
        }

        private static void AddAnalogStepKey(List<Keyframe> keys, float time, float value)
        {
            if (keys.Count > 0)
            {
                Keyframe last = keys[keys.Count - 1];
                if (last.time == time)
                {
                    // 同時刻は後勝ち（REC 再生も同じフレームで順に上書きする）。
                    keys.RemoveAt(keys.Count - 1);
                    if (keys.Count > 0 && keys[keys.Count - 1].value == value)
                    {
                        return;
                    }
                }
                else if (last.value == value)
                {
                    return;
                }
            }

            keys.Add(new Keyframe(time, value, AnalogStepTangent, AnalogStepTangent));
        }

        private static string ResolveFallbackLayerName(FacialProfile profile)
        {
            LayerDefinition? emotionLayer = profile.FindLayerByName("emotion");
            if (emotionLayer.HasValue)
            {
                return emotionLayer.Value.Name;
            }

            ReadOnlySpan<LayerDefinition> layers = profile.Layers.Span;
            return layers.Length > 0 ? layers[0].Name : DefaultFallbackLayerName;
        }

        /// <summary>Profile SO の GazeChannels と binding の gaze 宣言から Gaze 判定の手がかりを集める。</summary>
        private static GazeDetectionContext CollectGazeDetectionContext(FacialCharacterProfileSO profileAsset)
        {
            GazeDetectionContext context = GazeDetectionContext.Empty();
            IReadOnlyList<GazeChannel> gazeChannels = profileAsset.GazeChannels;
            if (gazeChannels != null)
            {
                for (int i = 0; i < gazeChannels.Count; i++)
                {
                    GazeChannel channel = gazeChannels[i];
                    if (channel == null || !GazeSourceIdConvention.IsValidChannelId(channel.id))
                    {
                        continue;
                    }

                    context.ChannelIds.Add(channel.id);
                }
            }

            IReadOnlyList<AdapterBindingBase> bindings = profileAsset.AdapterBindings;
            if (bindings == null)
            {
                return context;
            }

            for (int i = 0; i < bindings.Count; i++)
            {
                if (!(bindings[i] is IGazeSourceProvider provider) || string.IsNullOrWhiteSpace(bindings[i].Slug))
                {
                    continue;
                }

                string slug = bindings[i].Slug;
                IEnumerable<GazeSourceDeclaration> declarations = provider.GetGazeSourceDeclarations();
                if (declarations == null)
                {
                    continue;
                }

                foreach (GazeSourceDeclaration declaration in declarations)
                {
                    if (string.IsNullOrEmpty(declaration.ChannelId))
                    {
                        context.WildcardSlugs.Add(slug);
                        continue;
                    }

                    if (!context.DeclaredChannels.TryGetValue(slug, out HashSet<string> channels))
                    {
                        channels = new HashSet<string>(StringComparer.Ordinal);
                        context.DeclaredChannels.Add(slug, channels);
                    }

                    channels.Add(declaration.ChannelId);
                }
            }

            return context;
        }

        private static GazeDetectionContext CreateExplicitGazeContext(IReadOnlyCollection<string> sourceIds)
        {
            GazeDetectionContext context = GazeDetectionContext.Empty();
            if (sourceIds != null)
            {
                foreach (string sourceId in sourceIds)
                {
                    if (!string.IsNullOrWhiteSpace(sourceId))
                    {
                        context.ExplicitSourceIds.Add(sourceId);
                    }
                }
            }

            return context;
        }

        /// <summary>Gaze 判定の手がかり（明示 source id / GazeChannels のチャネル id / binding の gaze 宣言）。</summary>
        private sealed class GazeDetectionContext
        {
            private GazeDetectionContext()
            {
            }

            public HashSet<string> ExplicitSourceIds { get; } = new HashSet<string>(StringComparer.Ordinal);

            public HashSet<string> ChannelIds { get; } = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>slug → 宣言されたチャネル id。</summary>
            public Dictionary<string, HashSet<string>> DeclaredChannels { get; } =
                new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            /// <summary>ワイルドカード宣言（チャネル id 空）を持つ binding の slug。</summary>
            public HashSet<string> WildcardSlugs { get; } = new HashSet<string>(StringComparer.Ordinal);


            public static GazeDetectionContext Empty()
            {
                return new GazeDetectionContext();
            }
        }

        private readonly struct SourceSamples
        {
            public SourceSamples(string sourceId, List<AnalogEventInfo> events)
            {
                SourceId = sourceId;
                Events = events;
            }

            public string SourceId { get; }

            public List<AnalogEventInfo> Events { get; }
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
                createdTimeline = false;
                overwritingExistingAsset = true;
                return existingTimeline;
            }

            TimelineAsset loadedTimeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(outputAssetPath);
            if (loadedTimeline != null)
            {
                createdTimeline = false;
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

        private readonly struct OpenExpressionClip
        {
            public OpenExpressionClip(string expressionId, IReadOnlyList<string> layerNames, double startTime, int sequence, bool isBaseline)
            {
                ExpressionId = expressionId;
                LayerNames = layerNames;
                StartTime = startTime;
                Sequence = sequence;
                IsBaseline = isBaseline;
            }

            public bool IsBaseline { get; }

            public string ExpressionId { get; }

            /// <summary>Clip を置くレイヤー（録画時に表情が出たレイヤー。1 つ以上）。</summary>
            public IReadOnlyList<string> LayerNames { get; }

            public double StartTime { get; }

            public int Sequence { get; }
        }

        private readonly struct ExpressionClipInfo
        {
            public ExpressionClipInfo(
                string expressionId,
                string layerName,
                double startTime,
                double endTime,
                int sequence,
                bool isBaseline,
                bool isHeldToEnd = false)
            {
                ExpressionId = expressionId;
                LayerName = layerName;
                StartTime = startTime;
                EndTime = Math.Max(startTime, endTime);
                Sequence = sequence;
                IsBaseline = isBaseline;
                IsHeldToEnd = isHeldToEnd;
            }

            /// <summary>録画開始時の基準（REC の kind 5）から作った Clip か。</summary>
            public bool IsBaseline { get; }

            /// <summary>録画の終わりまで押していた（記録に Off が無く、記録の終わりで閉じた）Clip か。</summary>
            public bool IsHeldToEnd { get; }

            public string ExpressionId { get; }

            public string LayerName { get; }

            public double StartTime { get; }

            public double EndTime { get; }

            public int Sequence { get; }
        }

        private sealed class ExpressionClipInfoComparer : IComparer<ExpressionClipInfo>
        {
            public static ExpressionClipInfoComparer Instance { get; } = new ExpressionClipInfoComparer();

            public int Compare(ExpressionClipInfo left, ExpressionClipInfo right)
            {
                int layer = string.CompareOrdinal(left.LayerName, right.LayerName);
                if (layer != 0)
                {
                    return layer;
                }

                int start = left.StartTime.CompareTo(right.StartTime);
                if (start != 0)
                {
                    return start;
                }

                // 基準の Clip は記録のスタック順（下 → 上 = Sequence 順）で先に並べる。Lane へ順に割り当てられ、
                // TimelineStateEventCollector がルート → Lane の順に集めるため、Bake で復元するスタックの順が記録と揃う。
                if (left.IsBaseline != right.IsBaseline)
                {
                    return left.IsBaseline ? -1 : 1;
                }

                if (left.IsBaseline)
                {
                    return left.Sequence.CompareTo(right.Sequence);
                }

                int end = left.EndTime.CompareTo(right.EndTime);
                if (end != 0)
                {
                    return end;
                }

                return left.Sequence.CompareTo(right.Sequence);
            }
        }

        private sealed class ExpressionLane
        {
            public ExpressionLane(TrackAsset track)
            {
                Track = track;
            }

            public TrackAsset Track { get; }

            public double LastEndTime { get; set; }
        }

        private readonly struct AnalogEventInfo
        {
            public AnalogEventInfo(double timeSeconds, float[] axes)
            {
                TimeSeconds = timeSeconds;
                Axes = axes ?? Array.Empty<float>();
            }

            public double TimeSeconds { get; }

            public float[] Axes { get; }
        }

        private readonly struct AnalogTrackInfo
        {
            public AnalogTrackInfo(
                string sourceId,
                FacialValueChannelKind channelKind,
                int axisCount,
                List<AnalogEventInfo> events)
            {
                SourceId = sourceId;
                ChannelKind = channelKind;
                AxisCount = axisCount;
                Events = events;
            }

            public string SourceId { get; }

            public FacialValueChannelKind ChannelKind { get; }

            public int AxisCount { get; }

            public List<AnalogEventInfo> Events { get; }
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

            /// <summary>各値チャネルの種別と判定理由（source id 昇順。トリガー専用 source は含まない）。</summary>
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
