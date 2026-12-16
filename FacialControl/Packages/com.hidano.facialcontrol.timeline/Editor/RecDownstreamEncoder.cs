using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Timeline.Adapters.Assets;
using Hidano.FacialControl.Timeline.Domain.Models;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// REC v2 の録画から、Timeline の Play で下流を録画時の設定で計算し直すための情報（<see cref="FacialRecordedDownstream"/>）を組み立てる（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// フレームのレイアウトは録画全体の和集合にする（レイヤーごとに、入力源 id が初めて現れた順にスロットを割り当てる）。
    /// Expression は id で突き合わせるので、録画の途中でレイアウトが変わっても同じ Expression は同じハンドルになる。
    /// </para>
    /// <para>
    /// トラックにしない付随情報（Expression ごとの適用度・active 集合・系1・状態入力源・レイヤーの合成への参加）は、
    /// 前のフレームから変わったときだけ時刻付きのレコードにする（再生は時刻以前で最後のレコードを保持する）。
    /// </para>
    /// </remarks>
    internal static class RecDownstreamEncoder
    {
        /// <param name="recording">読み込んだ v2 の録画。</param>
        /// <param name="built">同じ録画・同じ対応表で組み立てたトラック（スロット・目線・レイヤーをトラックへ結び付けるのに使う）。</param>
        /// <param name="remap">入力源・レイヤーの対応表（null なら付け替えない）。</param>
        public static FacialRecordedDownstream Encode(
            RecFrameRecording recording,
            RecFrameTrackBuilder.Result built,
            RecSourceRemap remap)
        {
            if (recording == null) throw new ArgumentNullException(nameof(recording));
            if (built == null) throw new ArgumentNullException(nameof(built));

            remap ??= RecSourceRemap.Identity;
            RecExportBudget budget = built.Budget ?? new RecExportBudget();
            DownstreamConfigSnapshot snapshot = recording.Snapshot;
            int layerCount = snapshot.Layers.Count;

            // ---- 1 周目: 和集合のレイアウト ----
            // レイヤーごとに、スロット 0 は録画のスロット 0（系1。REC 再生はスロット 0 の OverrideMask を使わない）の入力源に予約する。
            // 系1 を対応表で除外したり、系1 が記録されていなかったりしても空けておく（他の入力源がスロット 0 に詰まると、
            // そのトリガーの OverrideMask が系1 として飛ばされるため）。
            var layerUnions = new LayerUnion[layerCount];
            for (int l = 0; l < layerCount; l++)
            {
                layerUnions[l] = new LayerUnion();
            }

            var expressionIds = new List<string>();
            var expressionIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var gazeKeys = new List<(string Channel, bool Left)>();
            var gazeKeySet = new HashSet<(string Channel, bool Left)>();
            int stateCapacity = 0;

            RecFrameCursor cursor = recording.CreateCursor();
            cursor.WriteUnchangedFrames = false;
            while (cursor.MoveNext())
            {
                // 変化の無いフレームは前のフレームと同じ入力源・Expression・目線しか持たない。
                if (!cursor.FrameChanged && cursor.FrameIndex > 0)
                {
                    continue;
                }

                SourceOutputFrame frame = cursor.Frame;
                if (cursor.FrameLayoutChanged || cursor.FrameIndex == 0)
                {
                    // Expression と目線のエントリはレイアウトにだけある。
                    for (int h = 0; h < frame.ExpressionCount; h++)
                    {
                        string id = frame.GetExpressionId(h) ?? string.Empty;
                        if (!expressionIndex.ContainsKey(id))
                        {
                            budget.Add(1, RecExportBudget.BytesPerEntry, "expression ids");
                            expressionIndex.Add(id, expressionIds.Count);
                            expressionIds.Add(id);
                        }
                    }

                    for (int g = 0; g < frame.GazeCount; g++)
                    {
                        var key = (frame.GetGazeChannelId(g) ?? string.Empty, frame.IsGazeLeftEye(g));
                        if (gazeKeySet.Add(key))
                        {
                            budget.Add(1, RecExportBudget.BytesPerEntry, "gaze entries");
                            gazeKeys.Add(key);
                        }
                    }
                }

                int frameLayers = Math.Min(frame.LayerCount, layerCount);
                for (int l = 0; l < frameLayers; l++)
                {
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

                        layerUnions[l].Observe(s, id, frame, l, remap, budget);
                    }
                }

                stateCapacity = Math.Max(stateCapacity, frame.StateSourceCount);
            }

            int slotsPerLayer = 1;
            for (int l = 0; l < layerCount; l++)
            {
                slotsPerLayer = Math.Max(slotsPerLayer, layerUnions[l].Slots.Count);
            }

            budget.Add((long)layerCount * slotsPerLayer, RecExportBudget.BytesPerEntry, "union slots");
            var slots = new FacialRecordedDownstream.SlotEntry[layerCount * slotsPerLayer];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new FacialRecordedDownstream.SlotEntry
                {
                    recordedId = string.Empty,
                    trackChannelSubId = string.Empty,
                    trackLayerName = string.Empty,
                };
            }

            // トラックの検索は id で引く（入力源・目線のエントリの数の 2 乗にしない）。
            var valueTracksById = GroupBy(built.ValueTracks, track => track.RecordedSourceId);
            var gazeTracksByChannel = GroupBy(built.GazeTracks, track => track.ChannelId);
            for (int l = 0; l < layerCount; l++)
            {
                string layerName = RecFrameTrackBuilder.LayerName(snapshot, l);
                List<SlotInfo> layerSlots = layerUnions[l].Slots;
                for (int s = 0; s < layerSlots.Count; s++)
                {
                    SlotInfo info = layerSlots[s];
                    if (string.IsNullOrEmpty(info.Id))
                    {
                        // 系1 の予約（記録が無い、または対応表で除外した）。付随情報は書かない。
                        continue;
                    }

                    RecFrameTrackBuilder.ValueTrack track = FindValueTrack(valueTracksById, info.Id, layerName, remap);
                    slots[(l * slotsPerLayer) + s] = new FacialRecordedDownstream.SlotEntry
                    {
                        recordedId = info.Id,
                        type = info.Type,
                        providesCoverage = info.ProvidesCoverage,
                        trackChannelSubId = track?.SourceId ?? string.Empty,
                        trackLayerName = track?.LayerName ?? string.Empty,
                    };
                }
            }

            // 対応表で目線を別の channel へ付け替えたら、再生で目ボーンと対応づける channel id と、その目線の設定（角度・バイアス）も
            // 付け替え先の channel にする（Play は channel id で目ボーンの binding と照合し、Edit プレビューは付け替え後のトラックの channel で
            // 設定を引くので、どちらも付け替え先の channel で録画時の設定を使う）。
            Dictionary<string, string> gazeChannelMap = BuildGazeChannelMap(built.GazeTracks);
            var gazeEntries = new FacialRecordedDownstream.GazeEntry[gazeKeys.Count];
            for (int i = 0; i < gazeKeys.Count; i++)
            {
                gazeEntries[i] = new FacialRecordedDownstream.GazeEntry
                {
                    channelId = MapGazeChannel(gazeChannelMap, gazeKeys[i].Channel),
                    isLeftEye = gazeKeys[i].Left,
                    trackChannelSubId = FindGazeTrack(gazeTracksByChannel, gazeKeys[i].Channel, gazeKeys[i].Left)?.SourceId ?? string.Empty,
                };
            }

            // ---- 2 周目: 付随情報のレコード ----
            var times = new List<double>();
            var intOffsets = new List<int>();
            var floatOffsets = new List<int>();
            var ints = new List<int>();
            var floats = new List<float>();
            var currentInts = new List<int>();
            var currentFloats = new List<float>();
            var previousInts = new List<int>();
            var previousFloats = new List<float>();
            bool hasPrevious = false;
            int[] handleMap = Array.Empty<int>();
            int participationWords = (layerCount + 31) >> 5;

            cursor = recording.CreateCursor();
            cursor.WriteUnchangedFrames = false;
            // フレーム n の始まりの時刻は、値トラック・REC 再生と同じ規則（RecFrameTiming: 開始オフセット + フレーム 1..n の dt の和）。
            var timing = new RecFrameTiming(RecFrameTiming.ResolveStartOffset(recording));
            // 各レコードの 1 つ前のフレームの始まり（補間で、その時刻から レコードの時刻までを前のレコードから補間する）。
            var previousFrameTimes = new List<double>();
            double previousFrameTime = 0d;
            bool firstFrame = true;
            while (cursor.MoveNext())
            {
                SourceOutputFrame frame = cursor.Frame;

                // ただしフレーム 0 のレコードは 0 秒に置く（REC 再生はオフセットより前もフレーム 0 を出すため）。
                double frameStart = timing.CurrentStartSeconds;
                double time = timing.Advance(frame.DeltaTime);
                if (!firstFrame)
                {
                    previousFrameTime = frameStart;
                }
                bool isFirstFrame = firstFrame;
                firstFrame = false;

                // 変化の無いフレームは前のフレームと同じ付随情報なので、レコードにならない。
                if (!isFirstFrame && !cursor.FrameChanged)
                {
                    continue;
                }
                if (handleMap.Length != frame.ExpressionCount || cursor.FrameLayoutChanged)
                {
                    handleMap = new int[frame.ExpressionCount];
                    for (int h = 0; h < handleMap.Length; h++)
                    {
                        handleMap[h] = expressionIndex[frame.GetExpressionId(h) ?? string.Empty];
                    }
                }

                currentInts.Clear();
                currentFloats.Clear();
                int frameLayers = Math.Min(frame.LayerCount, layerCount);

                for (int w = 0; w < participationWords; w++)
                {
                    int bits = 0;
                    for (int l = w << 5; l < Math.Min(layerCount, (w + 1) << 5); l++)
                    {
                        if (l >= frameLayers || frame.GetLayerParticipates(l))
                        {
                            bits |= 1 << (l & 31);
                        }
                    }

                    currentInts.Add(bits);
                }

                int slotCountPos = currentInts.Count;
                currentInts.Add(0);
                int slotCount = 0;
                for (int l = 0; l < frameLayers; l++)
                {
                    for (int s = 0; s < frame.SlotsPerLayer; s++)
                    {
                        if (!frame.IsSlotPresent(l, s))
                        {
                            continue;
                        }

                        int unionSlot = layerUnions[l].Find(s, frame.GetSlotId(l, s));
                        if (unionSlot < 0)
                        {
                            continue;
                        }

                        slotCount++;
                        currentInts.Add((l * slotsPerLayer) + unionSlot);
                        bool hasWeights = frame.SlotHasExpressionWeights(l, s);
                        currentInts.Add(hasWeights ? 1 : 0);
                        int countPos = currentInts.Count;
                        currentInts.Add(0);
                        int handled = 0;
                        for (int h = 0; h < frame.ExpressionCount && hasWeights; h++)
                        {
                            if (!frame.TryGetSlotExpressionWeight(l, s, h, out float weight))
                            {
                                continue;
                            }

                            frame.TryGetSlotSuppressedExpressionWeight(l, s, h, out float suppressed);
                            currentInts.Add(handleMap[h]);
                            currentFloats.Add(weight);
                            currentFloats.Add(suppressed);
                            handled++;
                        }

                        currentInts[countPos] = handled;
                        int activeCount = frame.GetSlotActiveExpressionCount(l, s);
                        currentInts.Add(activeCount);
                        for (int a = 0; a < activeCount; a++)
                        {
                            currentInts.Add(handleMap[frame.GetSlotActiveExpressionHandle(l, s, a)]);
                        }
                    }
                }

                currentInts[slotCountPos] = slotCount;

                currentInts.Add(frame.System1ActivatedCount);
                for (int i = 0; i < frame.System1ActivatedCount; i++)
                {
                    currentInts.Add(handleMap[frame.GetSystem1ActivatedHandle(i)]);
                }

                currentInts.Add(frame.StateSourceCount);
                for (int st = 0; st < frame.StateSourceCount; st++)
                {
                    int countPos = currentInts.Count;
                    currentInts.Add(0);
                    int handled = 0;
                    for (int h = 0; h < frame.ExpressionCount; h++)
                    {
                        if (frame.TryGetStateSourceExpressionWeight(st, h, out float weight))
                        {
                            currentInts.Add(handleMap[h]);
                            currentFloats.Add(weight);
                            handled++;
                        }
                    }

                    currentInts[countPos] = handled;
                    int activeCount = frame.GetStateSourceActiveExpressionCount(st);
                    currentInts.Add(activeCount);
                    for (int a = 0; a < activeCount; a++)
                    {
                        currentInts.Add(handleMap[frame.GetStateSourceActiveExpressionHandle(st, a)]);
                    }
                }

                if (!hasPrevious || !SequenceEqual(currentInts, previousInts) || !SequenceEqual(currentFloats, previousFloats))
                {
                    budget.Add(
                        (long)currentInts.Count + currentFloats.Count + 4,
                        RecExportBudget.BytesPerSideInfoElement,
                        "side information records");
                    times.Add(isFirstFrame ? 0d : time);
                    previousFrameTimes.Add(isFirstFrame ? 0d : previousFrameTime);
                    intOffsets.Add(ints.Count);
                    floatOffsets.Add(floats.Count);
                    ints.AddRange(currentInts);
                    floats.AddRange(currentFloats);
                    previousInts.Clear();
                    previousInts.AddRange(currentInts);
                    previousFloats.Clear();
                    previousFloats.AddRange(currentFloats);
                    hasPrevious = true;
                }
            }

            FacialRecordedDownstream result = FacialRecordedDownstream.Create(
                RemapGazeChannels(snapshot, gazeChannelMap),
                slotsPerLayer,
                expressionIds,
                slots,
                gazeEntries,
                stateCapacity,
                times,
                intOffsets,
                floatOffsets,
                ints,
                floats,
                built.Interpolate,
                previousFrameTimes);

            var weightTrackLayers = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < built.LayerWeightTracks.Count; i++)
            {
                weightTrackLayers.Add(built.LayerWeightTracks[i].LayerName ?? string.Empty);
            }

            for (int l = 0; l < layerCount; l++)
            {
                string layerName = RecFrameTrackBuilder.LayerName(snapshot, l);
                if (remap.TryMapLayer(layerName, out string mappedLayer) && mappedLayer != null && weightTrackLayers.Contains(mappedLayer))
                {
                    result.SetLayerWeightTrack(l, mappedLayer);
                }
            }

            return result;
        }

        private static RecFrameTrackBuilder.ValueTrack FindValueTrack(
            Dictionary<string, List<RecFrameTrackBuilder.ValueTrack>> valueTracksById,
            string recordedId,
            string layerName,
            RecSourceRemap remap)
        {
            if (!valueTracksById.TryGetValue(recordedId, out List<RecFrameTrackBuilder.ValueTrack> candidates))
            {
                return null;
            }

            string mappedLayer = remap.TryMapLayer(layerName, out string mapped) ? mapped : layerName;
            RecFrameTrackBuilder.ValueTrack shared = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                RecFrameTrackBuilder.ValueTrack track = candidates[i];
                if (string.IsNullOrEmpty(track.LayerName))
                {
                    shared ??= track;
                }
                else if (string.Equals(track.LayerName, mappedLayer, StringComparison.Ordinal))
                {
                    return track;
                }
            }

            return shared;
        }

        // 録画の目線の channel id → 付け替え先の channel id（目線のトラックの ChannelSubId から読む）。付け替えていない channel は入れない。
        private static Dictionary<string, string> BuildGazeChannelMap(List<RecFrameTrackBuilder.GazeTrack> tracks)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < tracks.Count; i++)
            {
                RecFrameTrackBuilder.GazeTrack track = tracks[i];
                string recorded = track.ChannelId ?? string.Empty;
                if (map.ContainsKey(recorded)
                    || !GazeSourceIdConvention.TryParse(track.SourceId, out _, out string target, out _)
                    || string.Equals(target, recorded, StringComparison.Ordinal))
                {
                    continue;
                }

                map.Add(recorded, target);
            }

            return map;
        }

        private static string MapGazeChannel(Dictionary<string, string> map, string channelId)
        {
            return channelId != null && map.TryGetValue(channelId, out string target) ? target : channelId;
        }

        // 録画時の目線の設定の channel id を、対応表の付け替え先にしたスナップショット（付け替えが無ければそのまま）。
        // 付け替えた結果同じ channel id が並んだら、先のものを使う（再生も Edit プレビューも先に見つかった設定を使う）。
        private static DownstreamConfigSnapshot RemapGazeChannels(DownstreamConfigSnapshot snapshot, Dictionary<string, string> map)
        {
            if (map.Count == 0)
            {
                return snapshot;
            }

            var channels = new List<GazeChannelConfigSnapshot>(snapshot.GazeChannels.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < snapshot.GazeChannels.Count; i++)
            {
                GazeChannelConfigSnapshot channel = snapshot.GazeChannels[i];
                string id = MapGazeChannel(map, channel.ChannelId);
                if (!seen.Add(id ?? string.Empty))
                {
                    continue;
                }

                channels.Add(string.Equals(id, channel.ChannelId, StringComparison.Ordinal)
                    ? channel
                    : new GazeChannelConfigSnapshot(
                        id, channel.LookUpAngle, channel.LookDownAngle, channel.OuterYawAngle, channel.InnerYawAngle, channel.Biases));
            }

            return new DownstreamConfigSnapshot(
                snapshot.BlendShapeNames, snapshot.BaseValues, snapshot.Layers, snapshot.Expressions, channels);
        }

        private static Dictionary<string, List<T>> GroupBy<T>(List<T> items, Func<T, string> key)
        {
            var groups = new Dictionary<string, List<T>>(StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                string k = key(items[i]) ?? string.Empty;
                if (!groups.TryGetValue(k, out List<T> group))
                {
                    group = new List<T>();
                    groups.Add(k, group);
                }

                group.Add(items[i]);
            }

            return groups;
        }

        private static RecFrameTrackBuilder.GazeTrack FindGazeTrack(
            Dictionary<string, List<RecFrameTrackBuilder.GazeTrack>> gazeTracksByChannel, string channelId, bool isLeftEye)
        {
            if (!gazeTracksByChannel.TryGetValue(channelId ?? string.Empty, out List<RecFrameTrackBuilder.GazeTrack> candidates))
            {
                return null;
            }

            RecFrameTrackBuilder.GazeTrack shared = null;
            for (int i = 0; i < candidates.Count; i++)
            {
                RecFrameTrackBuilder.GazeTrack track = candidates[i];

                if (track.Side == GazeSide.Shared)
                {
                    shared ??= track;
                }
                else if ((track.Side == GazeSide.Left) == isLeftEye)
                {
                    return track;
                }
            }

            return shared;
        }

        private static bool SequenceEqual<T>(List<T> a, List<T> b)
            where T : IEquatable<T>
        {
            if (a.Count != b.Count)
            {
                return false;
            }

            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 1 レイヤーの和集合のスロット。スロット 0 は録画のスロット 0（系1）の入力源に予約し、それ以外の入力源は 1 から、
        /// 初めて現れた順に割り当てる。
        /// </summary>
        /// <remarks>
        /// 録画のスロット 0 に最初に現れた id を系1 とみなす。その後スロット 0 に別の id が現れたら（ライブでは起きない）、
        /// 通常の入力源と同じく 1 以降に割り当てる。
        /// </remarks>
        private sealed class LayerUnion
        {
            private readonly Dictionary<string, int> _regular = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly HashSet<string> _excluded = new HashSet<string>(StringComparer.Ordinal);
            private string _system1Id;
            private bool _system1Excluded;

            public LayerUnion()
            {
                // スロット 0 の予約（系1 が記録されていない・除外したときは id が空のまま）。
                Slots.Add(default);
            }

            /// <summary>和集合のスロット（index 0 は系1 の予約）。</summary>
            public List<SlotInfo> Slots { get; } = new List<SlotInfo>();

            public void Observe(int frameSlot, string id, SourceOutputFrame frame, int layerIdx, RecSourceRemap remap, RecExportBudget budget)
            {
                if (frameSlot == 0 && (_system1Id == null || string.Equals(_system1Id, id, StringComparison.Ordinal)))
                {
                    if (_system1Id == null)
                    {
                        _system1Id = id;

                        // 対応表で除外した系1 は、スロット 0 を空けたまま付随情報を残さない。
                        _system1Excluded = !remap.TryMapSource(id, out _);
                        if (!_system1Excluded)
                        {
                            Slots[0] = new SlotInfo(id, frame.GetSlotType(layerIdx, 0), frame.SlotProvidesCoverage(layerIdx, 0));
                        }
                    }

                    return;
                }

                if (_regular.ContainsKey(id) || _excluded.Contains(id))
                {
                    return;
                }

                // 対応表で除外した入力源は、値トラックと同じく付随情報（適用度・active 集合）も残さない。
                // 残すと、除外した入力源の active 表情の OverrideMask が Timeline の再生で効き続ける。
                budget.Add(1, RecExportBudget.BytesPerEntry, "union slots");
                if (!remap.TryMapSource(id, out _))
                {
                    _excluded.Add(id);
                    return;
                }

                _regular.Add(id, Slots.Count);
                Slots.Add(new SlotInfo(id, frame.GetSlotType(layerIdx, frameSlot), frame.SlotProvidesCoverage(layerIdx, frameSlot)));
            }

            /// <summary>録画のスロット <paramref name="frameSlot"/> の入力源 <paramref name="id"/> の和集合のスロット（付随情報を書かないなら -1）。</summary>
            public int Find(int frameSlot, string id)
            {
                if (string.IsNullOrEmpty(id))
                {
                    return -1;
                }

                if (frameSlot == 0 && string.Equals(_system1Id, id, StringComparison.Ordinal))
                {
                    return _system1Excluded ? -1 : 0;
                }

                return _regular.TryGetValue(id, out int slot) ? slot : -1;
            }
        }

        private readonly struct SlotInfo
        {
            public SlotInfo(string id, InputSourceType type, bool providesCoverage)
            {
                Id = id;
                Type = type;
                ProvidesCoverage = providesCoverage;
            }

            public string Id { get; }

            public InputSourceType Type { get; }

            public bool ProvidesCoverage { get; }
        }
    }
}
