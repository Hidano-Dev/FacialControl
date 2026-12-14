using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Timeline.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// <c>.fcrec</c> v2（入力源ごとの出力。HID-581）を先頭から 1 フレームずつ読み、Timeline のトラックのデータ
    /// （入力源ごとの値・目線・レイヤー weight のカーブ）に組み立てる（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// フレーム n の時刻は、フレーム 1..n の dt の合計（フレーム 0 が 0 秒。各フレームの dt は直前のフレームから進んだ時間）。
    /// 録画の長さは全フレームの dt の合計。
    /// カーブは既定で値の保持（<see cref="RecCurveAccumulator"/>）なので、どの時刻で評価しても直前の録画フレームの値になる
    /// （60 Hz のベイクも、各サンプル時刻の直前の録画フレームの値を読む）。
    /// </para>
    /// <para>
    /// 入力源の値は、スロット（レイヤー × 入力源）ごとに、値・validity・ContributeMask・補間率を持つ。同じ入力源 id が複数のレイヤーで
    /// 全フレーム同じ出力なら 1 本にまとめ（Timeline の乗っ取りは入力源 id 単位のため）、違えばレイヤーごとに分ける。
    /// スロットが記録されていないフレームは無効（validity 0）として扱う。
    /// </para>
    /// <para>
    /// 目線は目ごとの xy（バイアスを掛ける前）。無効なフレームは 0 にする（ライブでも、入力の無い目は 0 と同じ回転になる）。
    /// 左右の目が全フレーム同じなら左右共通の 1 本にする。
    /// </para>
    /// <para>
    /// 操作（トリガー）は v2 に無いので、表情単位の Clip は作らない（HID-576 の決定 1）。Expression ごとの適用度・active な表情の集合・
    /// 系1 の Activate・状態入力源は、Timeline 再生で下流（抑止・OverrideMask・目線バイアス）を計算し直す仕組み（後続）が読むもので、
    /// ここではトラックにしない。
    /// </para>
    /// </remarks>
    internal static class RecFrameTrackBuilder
    {
        /// <summary>レイヤー名が分からない（スナップショットより後ろの）レイヤーの名前。</summary>
        internal const string UnknownLayerNamePrefix = "layer";

        /// <summary>入力源 1 本（または入力源 × レイヤー 1 つ）の値トラック。</summary>
        internal sealed class ValueTrack
        {
            /// <summary>トラックの ChannelSubId（対応表を当てた後の入力源 id）。</summary>
            public string SourceId { get; set; }

            /// <summary>REC に記録された入力源 id（スロットの id）。</summary>
            public string RecordedSourceId { get; set; }

            /// <summary>レイヤーごとに分けたときのレイヤー名（対応表を当てた後）。まとめたときは null。</summary>
            public string LayerName { get; set; }

            public int[] RecordedIndices { get; set; } = Array.Empty<int>();

            public string[] BlendShapeNames { get; set; } = Array.Empty<string>();

            public bool NamesResolved { get; set; }

            public AnimationCurve[] Values { get; set; } = Array.Empty<AnimationCurve>();

            public AnimationCurve[] Contributes { get; set; } = Array.Empty<AnimationCurve>();

            public AnimationCurve Validity { get; set; } = new AnimationCurve();

            /// <summary>補間率（どのフレームでも補間率を出さなかった入力源は空）。</summary>
            public AnimationCurve[] Coverages { get; set; } = Array.Empty<AnimationCurve>();
        }

        /// <summary>目線 1 本（左右共通、または片目）。</summary>
        internal sealed class GazeTrack
        {
            /// <summary>トラックの ChannelSubId（<c>slug:channel[.left|.right]</c>。対応表を当てた後）。</summary>
            public string SourceId { get; set; }

            /// <summary>REC から組み立てた（対応表を当てる前の）入力源 id。</summary>
            public string RecordedSourceId { get; set; }

            public string ChannelId { get; set; }

            public GazeSide Side { get; set; }

            /// <summary>x と y の 2 軸。</summary>
            public AnimationCurve[] Axes { get; set; } = Array.Empty<AnimationCurve>();
        }

        /// <summary>組み立てた結果。</summary>
        internal sealed class Result
        {
            public double DurationSeconds { get; set; }

            public long FrameCount { get; set; }

            /// <summary>フレームの間を補間して書き出したか（付随情報の適用度も補間する）。</summary>
            public bool Interpolate { get; set; }

            public List<ValueTrack> ValueTracks { get; } = new List<ValueTrack>();

            public List<GazeTrack> GazeTracks { get; } = new List<GazeTrack>();

            public List<LayerWeightTrackBuilder.LayerTrack> LayerWeightTracks { get; set; } =
                new List<LayerWeightTrackBuilder.LayerTrack>();

            /// <summary>目線の channel の slug を決められず、仮の slug で id を作った channel（昇順）。</summary>
            public List<string> GazeChannelsWithoutSlug { get; } = new List<string>();
        }

        /// <summary>目線の slug が決まらないときに使う slug（Timeline の乗っ取り先が見つからず、Inspector に診断が出る）。</summary>
        internal const string FallbackGazeSlug = "rec";

        /// <summary>入力源 id とレイヤーの一覧だけを集める（対応表の UI 用。カーブは作らない）。</summary>
        public static RecFrameSourceSummary Summarize(RecFrameRecording recording, Func<string, string> resolveGazeSlug)
        {
            if (recording == null) throw new ArgumentNullException(nameof(recording));

            var slotIds = new SortedSet<string>(StringComparer.Ordinal);
            var gazeKeys = new SortedSet<(string, bool)>();
            RecFrameCursor cursor = recording.CreateCursor();
            while (cursor.MoveNext())
            {
                SourceOutputFrame frame = cursor.Frame;
                for (int l = 0; l < frame.LayerCount; l++)
                {
                    for (int s = 0; s < frame.SlotsPerLayer; s++)
                    {
                        if (frame.IsSlotPresent(l, s) && !string.IsNullOrEmpty(frame.GetSlotId(l, s)))
                        {
                            slotIds.Add(frame.GetSlotId(l, s));
                        }
                    }
                }

                for (int g = 0; g < frame.GazeCount; g++)
                {
                    if (frame.IsGazePresent(g))
                    {
                        gazeKeys.Add((frame.GetGazeChannelId(g) ?? string.Empty, frame.IsGazeLeftEye(g)));
                    }
                }
            }

            var gazeIds = new SortedSet<string>(StringComparer.Ordinal);
            foreach ((string channelId, bool _) in gazeKeys)
            {
                if (!GazeSourceIdConvention.IsValidChannelId(channelId))
                {
                    continue;
                }

                // 対応表では、左右を分けるかに関わらず channel の共通 id で示す（左右の id は同じ対応表で付け替える）。
                gazeIds.Add(ComposeGazeId(ResolveSlug(resolveGazeSlug, channelId, out _), channelId, GazeSide.Shared));
            }

            return new RecFrameSourceSummary(new List<string>(slotIds), new List<string>(gazeIds), CollectLayerNames(recording.Snapshot));
        }

        /// <param name="recording">読み込んだ v2 の録画。</param>
        /// <param name="remap">入力源・レイヤーの対応表（null なら付け替えない）。除外した入力源・レイヤーは組み立てない。</param>
        /// <param name="resolveGazeSlug">目線の channel id から、その入力源の slug を返す（決まらなければ null）。</param>
        /// <param name="interpolate">フレームの間を線形に補間するか（既定 false = 値の保持）。</param>
        public static Result Build(
            RecFrameRecording recording,
            RecSourceRemap remap,
            Func<string, string> resolveGazeSlug,
            bool interpolate)
        {
            if (recording == null) throw new ArgumentNullException(nameof(recording));

            remap ??= RecSourceRemap.Identity;
            DownstreamConfigSnapshot snapshot = recording.Snapshot;
            IReadOnlyList<string> snapshotNames = snapshot.BlendShapeNames;

            var slots = new Dictionary<(string Layer, string Id), SlotAccumulator>();
            var slotOrder = new List<SlotAccumulator>();
            var gazeEntries = new Dictionary<(string Channel, bool Left), GazeAccumulator>();
            var gazeOrder = new List<GazeAccumulator>();
            var layerWeightSamples = new List<RecordedLayerWeightSample>();
            bool namesMatchLayout = true;

            RecFrameCursor cursor = recording.CreateCursor();
            // 録画の開始オフセット（RecCharacterBinding.RecordingStartOffsetSeconds）。REC 再生（RecFramePlayer）と同じく、
            // 全フレームの時刻と出力の長さをこの秒数だけ後ろへずらす。オフセットより前は、REC 再生と同じくフレーム 0 の値を出す。
            double startOffset = RecFrameTiming.ResolveStartOffset(recording);
            var timing = new RecFrameTiming(startOffset);
            double duration = startOffset;
            long frameCount = 0;
            while (cursor.MoveNext())
            {
                SourceOutputFrame frame = cursor.Frame;

                // フレーム n の始まりの時刻（開始オフセット + フレーム 1..n の dt の和）。REC 再生（RecFramePlayer）と同じ規則
                // （RecFrameTiming）。保持のカーブはこの時刻から次のフレームの始まりまで値を保ち、補間のカーブはこの時刻の間を線形補間する。
                double time = timing.Advance(frame.DeltaTime);
                duration += frame.DeltaTime;
                float t = (float)time;
                int bs = frame.BlendShapeCount;
                if (cursor.FrameLayoutChanged && snapshotNames.Count != bs)
                {
                    namesMatchLayout = false;
                }

                for (int l = 0; l < frame.LayerCount; l++)
                {
                    string layerName = LayerName(snapshot, l);
                    if (remap.TryMapLayer(layerName, out string mappedLayer))
                    {
                        // レイヤー weight の Clip は最初のサンプルの時刻から始まる。開始オフセットより前も REC 再生と同じく
                        // フレーム 0 の weight を出すよう、フレーム 0 は 0 秒にも置く。
                        if (frameCount == 0 && time > 0d)
                        {
                            layerWeightSamples.Add(new RecordedLayerWeightSample(0d, mappedLayer, frame.GetLayerWeight(l)));
                        }

                        layerWeightSamples.Add(new RecordedLayerWeightSample(time, mappedLayer, frame.GetLayerWeight(l)));
                    }

                    for (int s = 0; s < frame.SlotsPerLayer; s++)
                    {
                        if (!frame.IsSlotPresent(l, s))
                        {
                            continue;
                        }

                        string id = frame.GetSlotId(l, s);
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        var key = (layerName, id);
                        if (!slots.TryGetValue(key, out SlotAccumulator slot))
                        {
                            slot = new SlotAccumulator(layerName, id, interpolate, startTime: t, appearedAfterFirstFrame: frameCount > 0);
                            slots.Add(key, slot);
                            slotOrder.Add(slot);
                        }

                        slot.Capture(frame, l, s, t);
                    }
                }

                // このフレームで記録されなかったスロットは無効（validity 0）にする。
                for (int i = 0; i < slotOrder.Count; i++)
                {
                    slotOrder[i].FinishFrame(t);
                }

                for (int g = 0; g < frame.GazeCount; g++)
                {
                    var key = (frame.GetGazeChannelId(g) ?? string.Empty, frame.IsGazeLeftEye(g));
                    if (!gazeEntries.TryGetValue(key, out GazeAccumulator gaze))
                    {
                        gaze = new GazeAccumulator(key.Item1, key.Item2, interpolate, t, appearedAfterFirstFrame: frameCount > 0);
                        gazeEntries.Add(key, gaze);
                        gazeOrder.Add(gaze);
                    }

                    bool present = frame.IsGazePresent(g) && frame.IsGazeValid(g);
                    gaze.Add(t, frame.GetGazeX(g), frame.GetGazeY(g), present);
                }

                // このフレームの目線のレイアウトに無い目（録画中に目線の入力源が外れた等）は、REC 再生では入力なし（rest 回転）になる。
                // 書き出しも中立の値（0, 0）を記録して、最後の値のまま残さない。
                for (int i = 0; i < gazeOrder.Count; i++)
                {
                    gazeOrder[i].FinishFrame(t);
                }

                frameCount++;
            }

            var result = new Result
            {
                DurationSeconds = duration,
                FrameCount = frameCount,
                Interpolate = interpolate,
                LayerWeightTracks = LayerWeightTrackBuilder.Build(layerWeightSamples, interpolate),
            };

            BuildValueTracks(slotOrder, remap, namesMatchLayout ? snapshotNames : null, result.ValueTracks);
            BuildGazeTracks(gazeOrder, remap, resolveGazeSlug, result);
            return result;
        }

        /// <summary>スナップショットのレイヤー名（範囲外は <c>layer{index}</c>）。</summary>
        internal static string LayerName(DownstreamConfigSnapshot snapshot, int layerIdx)
        {
            IReadOnlyList<LayerConfigSnapshot> layers = snapshot.Layers;
            return layerIdx < layers.Count && !string.IsNullOrEmpty(layers[layerIdx].Name)
                ? layers[layerIdx].Name
                : UnknownLayerNamePrefix + layerIdx;
        }

        internal static string ComposeGazeId(string slug, string channelId, GazeSide side)
        {
            return GazeSourceIdConvention.Compose(slug, channelId, side);
        }

        private static IReadOnlyList<string> CollectLayerNames(DownstreamConfigSnapshot snapshot)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.Layers.Count; i++)
            {
                names.Add(LayerName(snapshot, i));
            }

            return new List<string>(names);
        }

        private static string ResolveSlug(Func<string, string> resolveGazeSlug, string channelId, out bool resolved)
        {
            string slug = resolveGazeSlug?.Invoke(channelId);
            resolved = !string.IsNullOrEmpty(slug);
            return resolved ? slug : FallbackGazeSlug;
        }

        private static void BuildValueTracks(
            List<SlotAccumulator> slots,
            RecSourceRemap remap,
            IReadOnlyList<string> blendShapeNames,
            List<ValueTrack> output)
        {
            // 同じ入力源 id のスロットをまとめる（レイヤーの宣言順）。
            var byId = new Dictionary<string, List<SlotAccumulator>>(StringComparer.Ordinal);
            var ids = new List<string>();
            for (int i = 0; i < slots.Count; i++)
            {
                if (!byId.TryGetValue(slots[i].Id, out List<SlotAccumulator> group))
                {
                    group = new List<SlotAccumulator>();
                    byId.Add(slots[i].Id, group);
                    ids.Add(slots[i].Id);
                }

                group.Add(slots[i]);
            }

            ids.Sort(StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                if (!remap.TryMapSource(ids[i], out string targetId))
                {
                    continue;
                }

                List<SlotAccumulator> group = byId[ids[i]];
                bool merge = true;
                for (int g = 1; g < group.Count && merge; g++)
                {
                    merge = group[g].HasSameOutput(group[0]);
                }

                if (merge)
                {
                    AddValueTrack(group[0], targetId, null, blendShapeNames, output);
                    continue;
                }

                for (int g = 0; g < group.Count; g++)
                {
                    string layer = remap.TryMapLayer(group[g].LayerName, out string mappedLayer) ? mappedLayer : group[g].LayerName;
                    AddValueTrack(group[g], targetId, layer, blendShapeNames, output);
                }
            }
        }

        private static void AddValueTrack(
            SlotAccumulator slot,
            string targetId,
            string layerName,
            IReadOnlyList<string> blendShapeNames,
            List<ValueTrack> output)
        {
            List<int> indices = slot.CollectUsedIndices();
            if (indices.Count == 0)
            {
                // 一度も BlendShape を動かしていない（寄与も値も無い）入力源はトラックにしない。
                return;
            }

            bool namesResolved = CanUseNames(blendShapeNames, indices);
            var track = new ValueTrack
            {
                SourceId = targetId,
                RecordedSourceId = slot.Id,
                LayerName = layerName,
                RecordedIndices = indices.ToArray(),
                BlendShapeNames = new string[indices.Count],
                NamesResolved = namesResolved,
                Values = new AnimationCurve[indices.Count],
                Contributes = new AnimationCurve[indices.Count],
                Validity = slot.Validity.Build(),
                Coverages = slot.EverProvidedCoverage ? new AnimationCurve[indices.Count] : Array.Empty<AnimationCurve>(),
            };

            for (int axis = 0; axis < indices.Count; axis++)
            {
                int k = indices[axis];
                track.BlendShapeNames[axis] = namesResolved ? blendShapeNames[k] : string.Empty;
                track.Values[axis] = slot.Values[k].Build();
                track.Contributes[axis] = slot.Contributes[k].Build();
                if (slot.EverProvidedCoverage)
                {
                    track.Coverages[axis] = slot.Coverages[k].Build();
                }
            }

            output.Add(track);
        }

        private static bool CanUseNames(IReadOnlyList<string> names, List<int> indices)
        {
            if (names == null || names.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < indices.Count; i++)
            {
                if (indices[i] >= names.Count || string.IsNullOrEmpty(names[indices[i]]))
                {
                    return false;
                }
            }

            return true;
        }

        private static void BuildGazeTracks(
            List<GazeAccumulator> entries,
            RecSourceRemap remap,
            Func<string, string> resolveGazeSlug,
            Result result)
        {
            var byChannel = new SortedDictionary<string, (GazeAccumulator Left, GazeAccumulator Right)>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
            {
                GazeAccumulator entry = entries[i];
                if (!GazeSourceIdConvention.IsValidChannelId(entry.ChannelId))
                {
                    Debug.LogWarning(
                        $"[RecToTimelineExporter] Gaze channel id '{entry.ChannelId}' is not a valid channel id, so its gaze is not exported.");
                    continue;
                }

                byChannel.TryGetValue(entry.ChannelId, out var pair);
                if (entry.IsLeftEye)
                {
                    pair.Left = entry;
                }
                else
                {
                    pair.Right = entry;
                }

                byChannel[entry.ChannelId] = pair;
            }

            foreach (KeyValuePair<string, (GazeAccumulator Left, GazeAccumulator Right)> pair in byChannel)
            {
                string channelId = pair.Key;
                string slug = ResolveSlug(resolveGazeSlug, channelId, out bool resolved);
                if (!resolved)
                {
                    result.GazeChannelsWithoutSlug.Add(channelId);
                }

                GazeAccumulator left = pair.Value.Left;
                GazeAccumulator right = pair.Value.Right;
                if (left != null && right != null && left.HasSameOutput(right))
                {
                    // 左右とも記録があり全フレーム同じなら左右共通の 1 本（ライブの入力源も左右共通のことが多い）。
                    AddGazeTrack(left, slug, channelId, GazeSide.Shared, remap, result.GazeTracks);
                    continue;
                }

                // 片目だけの記録は、その目のトラックにする（共通のトラックは Edit プレビュー・AnimationClip 出力で両目を動かすが、
                // REC 再生では記録の無い目は入力なし = rest 回転のまま）。
                if (left != null)
                {
                    AddGazeTrack(left, slug, channelId, GazeSide.Left, remap, result.GazeTracks);
                }

                if (right != null)
                {
                    AddGazeTrack(right, slug, channelId, GazeSide.Right, remap, result.GazeTracks);
                }
            }
        }

        private static void AddGazeTrack(
            GazeAccumulator entry,
            string slug,
            string channelId,
            GazeSide side,
            RecSourceRemap remap,
            List<GazeTrack> output)
        {
            string recordedId;
            try
            {
                recordedId = ComposeGazeId(slug, channelId, side);
            }
            catch (ArgumentException exception)
            {
                Debug.LogWarning(
                    $"[RecToTimelineExporter] The gaze of channel '{channelId}' is not exported because its source id cannot be composed: {exception.Message}");
                return;
            }

            // 左右の id も、対応表では channel の共通 id（slug:channel）で付け替える。
            string sharedId = ComposeGazeId(slug, channelId, GazeSide.Shared);
            if (!remap.TryMapSource(sharedId, out string mappedShared))
            {
                return;
            }

            string targetId = recordedId;
            if (!string.Equals(mappedShared, sharedId, StringComparison.Ordinal))
            {
                targetId = side == GazeSide.Shared
                    ? mappedShared
                    : mappedShared + (side == GazeSide.Left ? ".left" : ".right");
            }

            output.Add(new GazeTrack
            {
                SourceId = targetId,
                RecordedSourceId = recordedId,
                ChannelId = channelId,
                Side = side,
                Axes = new[] { entry.X.Build(), entry.Y.Build() },
            });
        }

        /// <summary>スロット（レイヤー × 入力源 id）1 つぶんのカーブを貯める。</summary>
        private sealed class SlotAccumulator
        {
            private readonly bool _interpolate;
            private readonly float _startTime;
            private bool[] _everUsed = Array.Empty<bool>();
            private bool _capturedThisFrame;

            public SlotAccumulator(string layerName, string id, bool interpolate, float startTime, bool appearedAfterFirstFrame)
            {
                LayerName = layerName;
                Id = id;
                _interpolate = interpolate;
                _startTime = startTime;
                // 有効かどうかは離散の情報なので、補間しても階段にする（REC 再生はフレーム k の間 k の値を使う）。
                Validity = new RecCurveAccumulator(false);

                // 最初に記録されたフレームより前は無効（Clip は 0 秒から始まる）。フレーム 0 から記録されたスロットは、
                // 開始オフセットより前も REC 再生と同じくフレーム 0 の値を出す（最初のキーの値を保つ）。
                if (appearedAfterFirstFrame && startTime > 0f)
                {
                    Validity.Add(0f, 0f);
                }
            }

            public string LayerName { get; }

            public string Id { get; }

            public RecCurveAccumulator Validity { get; }

            public RecCurveAccumulator[] Values { get; private set; } = Array.Empty<RecCurveAccumulator>();

            public RecCurveAccumulator[] Contributes { get; private set; } = Array.Empty<RecCurveAccumulator>();

            public RecCurveAccumulator[] Coverages { get; private set; } = Array.Empty<RecCurveAccumulator>();

            public bool EverProvidedCoverage { get; private set; }

            public void Capture(SourceOutputFrame frame, int layerIdx, int slotIdx, float time)
            {
                int bs = frame.BlendShapeCount;
                EnsureCapacity(bs);
                bool valid = frame.IsSlotValid(layerIdx, slotIdx);
                bool providesCoverage = frame.SlotProvidesCoverage(layerIdx, slotIdx);
                EverProvidedCoverage |= providesCoverage;
                ReadOnlySpan<float> values = frame.GetSlotValues(layerIdx, slotIdx);
                ReadOnlySpan<bool> mask = frame.GetSlotContributeMask(layerIdx, slotIdx);
                ReadOnlySpan<float> coverage = frame.GetSlotCoverage(layerIdx, slotIdx);

                Validity.Add(time, valid ? 1f : 0f);
                for (int k = 0; k < Values.Length; k++)
                {
                    float value = k < bs ? values[k] : 0f;
                    bool contributes = k < bs && mask[k];
                    // 補間率を出さない入力源は、寄与する BlendShape を補間率 1（置き換え）とする（Aggregator と同じ）。
                    float cov = providesCoverage ? (k < bs ? coverage[k] : 0f) : (contributes ? 1f : 0f);
                    Values[k].Add(time, value);
                    Contributes[k].Add(time, contributes ? 1f : 0f);
                    Coverages[k].Add(time, cov);
                    if (valid && (contributes || BitConverter.SingleToInt32Bits(value) != 0))
                    {
                        _everUsed[k] = true;
                    }
                }

                _capturedThisFrame = true;
            }

            /// <summary>フレームの終わり。このフレームに記録されなかったら無効にする。</summary>
            public void FinishFrame(float time)
            {
                if (!_capturedThisFrame)
                {
                    Validity.Add(time, 0f);

                    // 補間では、不在のフレームまで直前の値と補間率を保つ（REC 再生は片方にスロットが無ければ補間しないので、
                    // 不在になる前の区間は直前の値のまま。後で同じ id が再登録されても、その値へ向かって補間しない）。
                    if (_interpolate)
                    {
                        for (int k = 0; k < Values.Length; k++)
                        {
                            Values[k].Hold(time);
                            Coverages[k].Hold(time);
                        }
                    }
                }

                _capturedThisFrame = false;
            }

            public List<int> CollectUsedIndices()
            {
                var indices = new List<int>();
                for (int k = 0; k < _everUsed.Length; k++)
                {
                    if (_everUsed[k])
                    {
                        indices.Add(k);
                    }
                }

                return indices;
            }

            public bool HasSameOutput(SlotAccumulator other)
            {
                if (other == null || other.Values.Length != Values.Length || !Validity.HasSameKeys(other.Validity))
                {
                    return false;
                }

                for (int k = 0; k < Values.Length; k++)
                {
                    if (!Values[k].HasSameKeys(other.Values[k])
                        || !Contributes[k].HasSameKeys(other.Contributes[k])
                        || !Coverages[k].HasSameKeys(other.Coverages[k]))
                    {
                        return false;
                    }
                }

                return true;
            }

            private void EnsureCapacity(int blendShapeCount)
            {
                int old = Values.Length;
                if (blendShapeCount <= old)
                {
                    return;
                }

                Values = Grow(Values, blendShapeCount, _interpolate);
                // 寄与の有無は離散の情報なので、補間しても階段にする（REC 再生はフレーム k の間 k の値を使う）。
                Contributes = Grow(Contributes, blendShapeCount, false);
                Coverages = Grow(Coverages, blendShapeCount, _interpolate);
                Array.Resize(ref _everUsed, blendShapeCount);
            }

            private RecCurveAccumulator[] Grow(RecCurveAccumulator[] source, int size, bool interpolate)
            {
                var grown = new RecCurveAccumulator[size];
                Array.Copy(source, grown, source.Length);
                for (int k = source.Length; k < size; k++)
                {
                    grown[k] = new RecCurveAccumulator(interpolate);

                    // 途中で増えた BlendShape は、それまで 0 だったものとして始める。
                    grown[k].Add(_startTime, 0f);
                }

                return grown;
            }
        }

        /// <summary>目線のエントリ（channel × 目）1 つぶんのカーブを貯める。</summary>
        private sealed class GazeAccumulator
        {
            private bool _addedThisFrame;
            private bool _hasPrevious;
            private bool _previousValid;

            public GazeAccumulator(string channelId, bool isLeftEye, bool interpolate, float startTime, bool appearedAfterFirstFrame)
            {
                ChannelId = channelId;
                IsLeftEye = isLeftEye;
                X = new RecCurveAccumulator(interpolate);
                Y = new RecCurveAccumulator(interpolate);
                if (appearedAfterFirstFrame && startTime > 0f)
                {
                    // 現れる前は入力なし（無効と同じ）。
                    Append(0f, 0f, 0f, false);
                }
            }

            public string ChannelId { get; }

            public bool IsLeftEye { get; }

            public RecCurveAccumulator X { get; }

            public RecCurveAccumulator Y { get; }

            /// <summary>このフレームの目線（<paramref name="valid"/> が false なら入力なしとして 0 を書く）。</summary>
            public void Add(float time, float x, float y, bool valid)
            {
                Append(time, valid ? x : 0f, valid ? y : 0f, valid);
                _addedThisFrame = true;
            }

            /// <summary>このフレームに現れなかった目は中立の値（入力なし）にする。</summary>
            public void FinishFrame(float time)
            {
                if (!_addedThisFrame)
                {
                    Append(time, 0f, 0f, false);
                }

                _addedThisFrame = false;
            }

            // REC 再生は、前後のフレームの目線がどちらも有効なときだけ補間する。それ以外は前のフレームの値を保ってから切り替える
            // （補間モードのカーブの段差）。
            private void Append(float time, float x, float y, bool valid)
            {
                bool step = _hasPrevious && !(valid && _previousValid);
                X.Add(time, x, step);
                Y.Add(time, y, step);
                _hasPrevious = true;
                _previousValid = valid;
            }

            public bool HasSameOutput(GazeAccumulator other)
            {
                return other != null && X.HasSameKeys(other.X) && Y.HasSameKeys(other.Y);
            }
        }
    }

    /// <summary>v2 の録画にある入力源 id・目線の id・レイヤー名（対応表の UI 用。HID-583）。</summary>
    internal sealed class RecFrameSourceSummary
    {
        public RecFrameSourceSummary(IReadOnlyList<string> slotSourceIds, IReadOnlyList<string> gazeSourceIds, IReadOnlyList<string> layerNames)
        {
            SlotSourceIds = slotSourceIds;
            GazeSourceIds = gazeSourceIds;
            LayerNames = layerNames;
        }

        /// <summary>入力源の値を記録したスロットの id（昇順）。</summary>
        public IReadOnlyList<string> SlotSourceIds { get; }

        /// <summary>目線の channel ごとの id（<c>slug:channel</c>。昇順）。</summary>
        public IReadOnlyList<string> GazeSourceIds { get; }

        /// <summary>レイヤー名（昇順）。</summary>
        public IReadOnlyList<string> LayerNames { get; }
    }
}
