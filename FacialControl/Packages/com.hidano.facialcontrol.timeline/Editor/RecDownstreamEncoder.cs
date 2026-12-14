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
            DownstreamConfigSnapshot snapshot = recording.Snapshot;
            int layerCount = snapshot.Layers.Count;

            // ---- 1 周目: 和集合のレイアウト ----
            var layerSlots = new List<SlotInfo>[layerCount];
            for (int l = 0; l < layerCount; l++)
            {
                layerSlots[l] = new List<SlotInfo>();
            }

            var expressionIds = new List<string>();
            var expressionIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            var gazeKeys = new List<(string Channel, bool Left)>();
            int stateCapacity = 0;

            RecFrameCursor cursor = recording.CreateCursor();
            while (cursor.MoveNext())
            {
                SourceOutputFrame frame = cursor.Frame;
                for (int h = 0; h < frame.ExpressionCount; h++)
                {
                    string id = frame.GetExpressionId(h) ?? string.Empty;
                    if (!expressionIndex.ContainsKey(id))
                    {
                        expressionIndex.Add(id, expressionIds.Count);
                        expressionIds.Add(id);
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

                        // 対応表で除外した入力源は、値トラックと同じく付随情報（適用度・active 集合）も残さない。
                        // 残すと、除外した入力源の active 表情の OverrideMask が Timeline の再生で効き続ける。
                        string id = frame.GetSlotId(l, s);
                        if (string.IsNullOrEmpty(id) || FindSlot(layerSlots[l], id) >= 0 || !remap.TryMapSource(id, out _))
                        {
                            continue;
                        }

                        layerSlots[l].Add(new SlotInfo(id, frame.GetSlotType(l, s), frame.SlotProvidesCoverage(l, s)));
                    }
                }

                for (int g = 0; g < frame.GazeCount; g++)
                {
                    var key = (frame.GetGazeChannelId(g) ?? string.Empty, frame.IsGazeLeftEye(g));
                    if (!gazeKeys.Contains(key))
                    {
                        gazeKeys.Add(key);
                    }
                }

                stateCapacity = Math.Max(stateCapacity, frame.StateSourceCount);
            }

            int slotsPerLayer = 1;
            for (int l = 0; l < layerCount; l++)
            {
                slotsPerLayer = Math.Max(slotsPerLayer, layerSlots[l].Count);
            }

            var slots = new FacialRecordedDownstream.SlotEntry[layerCount * slotsPerLayer];
            for (int l = 0; l < layerCount; l++)
            {
                string layerName = RecFrameTrackBuilder.LayerName(snapshot, l);
                for (int s = 0; s < layerSlots[l].Count; s++)
                {
                    SlotInfo info = layerSlots[l][s];
                    RecFrameTrackBuilder.ValueTrack track = FindValueTrack(built, info.Id, layerName, remap);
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

            var gazeEntries = new FacialRecordedDownstream.GazeEntry[gazeKeys.Count];
            for (int i = 0; i < gazeKeys.Count; i++)
            {
                gazeEntries[i] = new FacialRecordedDownstream.GazeEntry
                {
                    channelId = gazeKeys[i].Channel,
                    isLeftEye = gazeKeys[i].Left,
                    trackChannelSubId = FindGazeTrack(built, gazeKeys[i].Channel, gazeKeys[i].Left)?.SourceId ?? string.Empty,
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

                        int unionSlot = FindSlot(layerSlots[l], frame.GetSlotId(l, s));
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
                snapshot,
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

            for (int l = 0; l < layerCount; l++)
            {
                string layerName = RecFrameTrackBuilder.LayerName(snapshot, l);
                if (!remap.TryMapLayer(layerName, out string mappedLayer))
                {
                    continue;
                }

                for (int i = 0; i < built.LayerWeightTracks.Count; i++)
                {
                    if (string.Equals(built.LayerWeightTracks[i].LayerName, mappedLayer, StringComparison.Ordinal))
                    {
                        result.SetLayerWeightTrack(l, mappedLayer);
                        break;
                    }
                }
            }

            return result;
        }

        private static int FindSlot(List<SlotInfo> slots, string id)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                if (string.Equals(slots[i].Id, id, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private static RecFrameTrackBuilder.ValueTrack FindValueTrack(
            RecFrameTrackBuilder.Result built,
            string recordedId,
            string layerName,
            RecSourceRemap remap)
        {
            string mappedLayer = remap.TryMapLayer(layerName, out string mapped) ? mapped : layerName;
            RecFrameTrackBuilder.ValueTrack shared = null;
            for (int i = 0; i < built.ValueTracks.Count; i++)
            {
                RecFrameTrackBuilder.ValueTrack track = built.ValueTracks[i];
                if (!string.Equals(track.RecordedSourceId, recordedId, StringComparison.Ordinal))
                {
                    continue;
                }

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

        private static RecFrameTrackBuilder.GazeTrack FindGazeTrack(RecFrameTrackBuilder.Result built, string channelId, bool isLeftEye)
        {
            RecFrameTrackBuilder.GazeTrack shared = null;
            for (int i = 0; i < built.GazeTracks.Count; i++)
            {
                RecFrameTrackBuilder.GazeTrack track = built.GazeTracks[i];
                if (!string.Equals(track.ChannelId, channelId, StringComparison.Ordinal))
                {
                    continue;
                }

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
