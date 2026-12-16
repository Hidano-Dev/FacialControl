using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Timeline.Adapters.Assets
{
    /// <summary>
    /// REC v2 から Export した Timeline が持つ、録画の開始時の下流の設定（<see cref="DownstreamConfigSnapshot"/>）と、
    /// 入力源ごとの出力のうちトラックにしない付随情報（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Play では Timeline のトラックの値（入力源の値・レイヤー weight・目線）とこの付随情報からフレームを組み、
    /// FacialController の記録再生の口（<c>TryStartSourceOutputReplay</c>）へ渡して、下流（合成・OverrideMask・抑止・
    /// 目線のボーン）を今の Profile ではなく録画時の設定で計算し直す（HID-576 の案 A-2）。
    /// </para>
    /// <para>
    /// 付随情報は Expression ごとの適用度・active な Expression の集合・系1 の Activate 集合・状態入力源・レイヤーの合成への参加。
    /// 変わったフレームだけを時刻付きのレコードにして持ち、再生時刻以前で最後のレコードを使う（値の保持）。
    /// </para>
    /// <para>
    /// <c>FacialCharacterTrack</c> がシリアライズして持つ。<see cref="HasData"/> が false なら録画由来の情報は無く、
    /// 再生は従来どおり今の Profile で合成する。
    /// </para>
    /// </remarks>
    [Serializable]
    public sealed class FacialRecordedDownstream
    {
        [SerializeField] private bool hasData;

        // ---- スナップショット ----
        [SerializeField] private string[] blendShapeNames = Array.Empty<string>();
        [SerializeField] private float[] baseValues = Array.Empty<float>();
        [SerializeField] private LayerEntry[] layers = Array.Empty<LayerEntry>();
        [SerializeField] private ExpressionEntry[] expressions = Array.Empty<ExpressionEntry>();
        [SerializeField] private GazeChannelEntry[] gazeChannels = Array.Empty<GazeChannelEntry>();

        // ---- フレームのレイアウト ----
        [SerializeField] private int slotsPerLayer;
        [SerializeField] private string[] layoutExpressionIds = Array.Empty<string>();
        [SerializeField] private SlotEntry[] slots = Array.Empty<SlotEntry>();
        [SerializeField] private GazeEntry[] gazeEntries = Array.Empty<GazeEntry>();
        [SerializeField] private int stateSourceCapacity;

        // ---- 付随情報のレコード（時刻昇順）。ints / floats は各レコードの先頭位置から読む ----
        [SerializeField] private double[] recordTimes = Array.Empty<double>();
        [SerializeField] private int[] recordIntOffsets = Array.Empty<int>();
        [SerializeField] private int[] recordFloatOffsets = Array.Empty<int>();
        [SerializeField] private int[] recordInts = Array.Empty<int>();
        [SerializeField] private float[] recordFloats = Array.Empty<float>();

        // ---- 補間（Export の「フレームの間を補間」）。各レコードの 1 つ前のフレームの始まりの時刻 ----
        [SerializeField] private bool interpolate;
        [SerializeField] private double[] recordPreviousFrameTimes = Array.Empty<double>();

        [NonSerialized] private DownstreamConfigSnapshot _snapshot;

        /// <summary>録画由来の情報を持つか。</summary>
        public bool HasData => hasData;

        /// <summary>レイヤーごとのスロット数。</summary>
        public int SlotsPerLayer => slotsPerLayer;

        /// <summary>レイヤー数（スナップショットのレイヤー数）。</summary>
        public int LayerCount => layers.Length;

        /// <summary>BlendShape 数（スナップショットの並び）。</summary>
        public int BlendShapeCount => blendShapeNames.Length;

        /// <summary>フレームの Expression のハンドル順の id。</summary>
        public IReadOnlyList<string> LayoutExpressionIds => layoutExpressionIds;

        /// <summary>スロット（index = レイヤー × <see cref="SlotsPerLayer"/> + スロット）。</summary>
        public IReadOnlyList<SlotEntry> Slots => slots;

        /// <summary>目線のエントリ（目ごと）。</summary>
        public IReadOnlyList<GazeEntry> GazeEntries => gazeEntries;

        /// <summary>レイヤー（index = スナップショットのレイヤー index）。</summary>
        public IReadOnlyList<LayerEntry> Layers => layers;

        /// <summary>状態入力源の数の上限（録画中の最大）。</summary>
        public int StateSourceCapacity => stateSourceCapacity;

        /// <summary>付随情報のレコード数。</summary>
        public int RecordCount => recordTimes.Length;

        /// <summary>録画の開始時の下流の設定（初回の呼び出しで組み立てて使い回す）。</summary>
        public DownstreamConfigSnapshot GetSnapshot()
        {
            if (!hasData)
            {
                return null;
            }

            if (_snapshot != null)
            {
                return _snapshot;
            }

            var layerSnapshots = new LayerConfigSnapshot[layers.Length];
            for (int i = 0; i < layers.Length; i++)
            {
                layerSnapshots[i] = new LayerConfigSnapshot(layers[i].name, layers[i].priority, layers[i].exclusionMode);
            }

            var expressionSnapshots = new ExpressionConfigSnapshot[expressions.Length];
            for (int i = 0; i < expressions.Length; i++)
            {
                ExpressionEntry e = expressions[i];
                expressionSnapshots[i] = new ExpressionConfigSnapshot(e.id, e.layer, (LayerOverrideMask)e.overrideMask, e.suppressedExpressionIds);
            }

            var gazeSnapshots = new GazeChannelConfigSnapshot[gazeChannels.Length];
            for (int i = 0; i < gazeChannels.Length; i++)
            {
                GazeChannelEntry g = gazeChannels[i];
                var biases = new GazeBiasConfigSnapshot[g.biases?.Length ?? 0];
                for (int b = 0; b < biases.Length; b++)
                {
                    biases[b] = new GazeBiasConfigSnapshot(g.biases[b].expressionId, g.biases[b].amount);
                }

                gazeSnapshots[i] = new GazeChannelConfigSnapshot(
                    g.channelId, g.lookUpAngle, g.lookDownAngle, g.outerYawAngle, g.innerYawAngle, biases);
            }

            _snapshot = new DownstreamConfigSnapshot(blendShapeNames, baseValues, layerSnapshots, expressionSnapshots, gazeSnapshots);
            return _snapshot;
        }

        /// <summary>時刻 <paramref name="timeSeconds"/> 以前で最後のレコードの index（無ければ -1）。</summary>
        public int FindRecord(double timeSeconds)
        {
            int lo = 0;
            int hi = recordTimes.Length - 1;
            int found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (recordTimes[mid] <= timeSeconds)
                {
                    found = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return found;
        }

        /// <summary>
        /// レコード <paramref name="record"/> の付随情報をフレームへ書く（スロットの値は書かない。ヒープ確保をしない）。
        /// </summary>
        /// <param name="frame">レイアウトを合わせたフレーム（BeginRestoredFrame の後、スロットの値を書いた後に呼ぶ）。</param>
        /// <param name="scratch">Expression 数ぶんの作業領域。</param>
        /// <param name="slotEnabled">
        /// スロット（<see cref="Slots"/> の並び）ごとに付随情報を書くか。空ならすべて書く。false のスロットは書かない
        /// （呼び出し側が BeginRestoredFrame 後に空にしたままにする。値トラックをミュートした入力源など）。
        /// </param>
        public void ApplyRecord(int record, SourceOutputFrame frame, Scratch scratch, ReadOnlySpan<bool> slotEnabled = default)
        {
            if ((uint)record >= (uint)recordTimes.Length)
            {
                return;
            }

            int ip = recordIntOffsets[record];
            int fp = recordFloatOffsets[record];
            int e = layoutExpressionIds.Length;

            // レイヤーの合成への参加（ビット列。32 レイヤーごとに 1 int）。
            int layerCount = layers.Length;
            int participationWords = (layerCount + 31) >> 5;
            for (int l = 0; l < layerCount; l++)
            {
                bool participates = (recordInts[ip + (l >> 5)] & (1 << (l & 31))) != 0;
                frame.SetLayerState(l, frame.GetLayerWeight(l), participates);
            }

            ip += participationWords;

            // スロットの付随情報。
            int slotCount = recordInts[ip++];
            for (int i = 0; i < slotCount; i++)
            {
                int flat = recordInts[ip++];
                int layer = flat / slotsPerLayer;
                int slot = flat % slotsPerLayer;
                bool hasWeights = recordInts[ip++] != 0;
                ReadWeights(ref ip, ref fp, e, scratch, withSuppressed: true);
                if (!slotEnabled.IsEmpty && ((uint)flat >= (uint)slotEnabled.Length || !slotEnabled[flat]))
                {
                    ReadHandles(ref ip, scratch);
                    continue;
                }

                frame.RestoreSlotExpressionWeights(
                    layer,
                    slot,
                    hasWeights,
                    new ReadOnlySpan<bool>(scratch.Handled, 0, e),
                    new ReadOnlySpan<float>(scratch.Weights, 0, e),
                    new ReadOnlySpan<float>(scratch.SuppressedWeights, 0, e));
                int activeCount = ReadHandles(ref ip, scratch);
                frame.RestoreSlotActiveExpressions(layer, slot, new ReadOnlySpan<int>(scratch.Handles, 0, activeCount));
            }

            // 系1 の Activate 集合。
            int system1Count = ReadHandles(ref ip, scratch);
            frame.RestoreSystem1Activated(new ReadOnlySpan<int>(scratch.Handles, 0, system1Count));

            // 状態入力源。
            int stateCount = recordInts[ip++];
            for (int i = 0; i < stateCount; i++)
            {
                ReadWeights(ref ip, ref fp, e, scratch, withSuppressed: false);
                int activeCount = ReadHandles(ref ip, scratch);
                frame.RestoreStateSource(
                    i,
                    new ReadOnlySpan<bool>(scratch.Handled, 0, e),
                    new ReadOnlySpan<float>(scratch.Weights, 0, e),
                    new ReadOnlySpan<int>(scratch.Handles, 0, activeCount));
            }

            frame.SetStateSourceCount(stateCount);
        }

        /// <summary>
        /// 時刻 <paramref name="timeSeconds"/> の付随情報をフレームへ書く（<see cref="ApplyRecord"/> にその時刻のレコードを渡すのと同じ。ヒープ確保をしない）。
        /// フレームの間を補間して書き出した記録では、REC 再生（<c>SourceOutputFrame.LerpFrom</c>）と同じく、次のレコードのフレームの
        /// 直前のフレームの区間で、適用度（スロットの適用度・抑止後の適用度と状態入力源の適用度）を次のレコードへ向けて補間する。
        /// 離散の情報（扱うかどうか・active な集合・系1・参加）は今のレコードのまま。
        /// </summary>
        public void ApplyAt(double timeSeconds, SourceOutputFrame frame, Scratch scratch, ReadOnlySpan<bool> slotEnabled = default)
        {
            int record = FindRecord(timeSeconds);
            ApplyRecord(record, frame, scratch, slotEnabled);
            if (!interpolate || record < 0 || record + 1 >= recordTimes.Length || record + 1 >= recordPreviousFrameTimes.Length)
            {
                return;
            }

            // 次のレコードは時刻 recordTimes[r+1] のフレームで、その 1 つ前のフレームは recordPreviousFrameTimes[r+1] から始まる
            // （レコードは付随情報が変わったフレームにだけあるので、それより前のフレームは今のレコードと同じで補間しても変わらない）。
            double from = recordPreviousFrameTimes[record + 1];
            double to = recordTimes[record + 1];
            if (!(to > from) || timeSeconds < from || timeSeconds >= to)
            {
                return;
            }

            LerpTowardRecord(record + 1, (float)((timeSeconds - from) / (to - from)), frame, scratch, slotEnabled);
        }

        // フレームに書いた今のレコードの適用度を、レコード next の適用度へ向けて u（0..1）だけ補間する。
        // REC 再生と同じく、スロットは両方に適用度の記録があるとき、状態入力源は両方にある数だけ、Expression ごとに（扱わないものは 0 として）補間する。
        private void LerpTowardRecord(int next, float u, SourceOutputFrame frame, Scratch scratch, ReadOnlySpan<bool> slotEnabled)
        {
            int ip = recordIntOffsets[next];
            int fp = recordFloatOffsets[next];
            int e = layoutExpressionIds.Length;
            ip += (layers.Length + 31) >> 5;

            int slotCount = recordInts[ip++];
            for (int i = 0; i < slotCount; i++)
            {
                int flat = recordInts[ip++];
                int layer = flat / slotsPerLayer;
                int slot = flat % slotsPerLayer;
                bool hasWeights = recordInts[ip++] != 0;
                ReadWeights(ref ip, ref fp, e, scratch.NextHandled, scratch.NextWeights, scratch.NextSuppressedWeights, withSuppressed: true);
                SkipHandles(ref ip);
                bool enabled = slotEnabled.IsEmpty || ((uint)flat < (uint)slotEnabled.Length && slotEnabled[flat]);
                if (!hasWeights || !enabled || !frame.SlotHasExpressionWeights(layer, slot))
                {
                    continue;
                }

                for (int h = 0; h < e; h++)
                {
                    bool handled = frame.TryGetSlotExpressionWeight(layer, slot, h, out float weight);
                    frame.TryGetSlotSuppressedExpressionWeight(layer, slot, h, out float suppressed);
                    scratch.Handled[h] = handled;
                    scratch.Weights[h] = Lerp(handled ? weight : 0f, scratch.NextWeights[h], u);
                    scratch.SuppressedWeights[h] = Lerp(handled ? suppressed : 0f, scratch.NextSuppressedWeights[h], u);
                }

                frame.RestoreSlotExpressionWeights(
                    layer,
                    slot,
                    true,
                    new ReadOnlySpan<bool>(scratch.Handled, 0, e),
                    new ReadOnlySpan<float>(scratch.Weights, 0, e),
                    new ReadOnlySpan<float>(scratch.SuppressedWeights, 0, e));
            }

            SkipHandles(ref ip); // 系1

            int stateCount = recordInts[ip++];
            int lerpStates = Math.Min(stateCount, frame.StateSourceCount);
            for (int i = 0; i < stateCount; i++)
            {
                ReadWeights(ref ip, ref fp, e, scratch.NextHandled, scratch.NextWeights, scratch.NextSuppressedWeights, withSuppressed: false);
                SkipHandles(ref ip);
                if (i >= lerpStates)
                {
                    continue;
                }

                for (int h = 0; h < e; h++)
                {
                    bool handled = frame.TryGetStateSourceExpressionWeight(i, h, out float weight);
                    scratch.Handled[h] = handled;
                    scratch.Weights[h] = Lerp(handled ? weight : 0f, scratch.NextWeights[h], u);
                }

                int activeCount = Math.Min(frame.GetStateSourceActiveExpressionCount(i), scratch.Handles.Length);
                for (int a = 0; a < activeCount; a++)
                {
                    scratch.Handles[a] = frame.GetStateSourceActiveExpressionHandle(i, a);
                }

                frame.RestoreStateSource(
                    i,
                    new ReadOnlySpan<bool>(scratch.Handled, 0, e),
                    new ReadOnlySpan<float>(scratch.Weights, 0, e),
                    new ReadOnlySpan<int>(scratch.Handles, 0, activeCount));
            }
        }

        private static float Lerp(float a, float b, float u) => a + ((b - a) * u);

        private void SkipHandles(ref int ip)
        {
            int count = recordInts[ip++];
            ip += count;
        }

        private void ReadWeights(ref int ip, ref int fp, int e, Scratch scratch, bool withSuppressed)
        {
            ReadWeights(ref ip, ref fp, e, scratch.Handled, scratch.Weights, scratch.SuppressedWeights, withSuppressed);
        }

        private void ReadWeights(ref int ip, ref int fp, int e, bool[] handledOut, float[] weightsOut, float[] suppressedOut, bool withSuppressed)
        {
            Array.Clear(handledOut, 0, e);
            Array.Clear(weightsOut, 0, e);
            Array.Clear(suppressedOut, 0, e);
            int count = recordInts[ip++];
            for (int i = 0; i < count; i++)
            {
                int handle = recordInts[ip++];
                float weight = recordFloats[fp++];
                float suppressed = withSuppressed ? recordFloats[fp++] : 0f;
                if ((uint)handle < (uint)e)
                {
                    handledOut[handle] = true;
                    weightsOut[handle] = weight;
                    suppressedOut[handle] = suppressed;
                }
            }
        }

        private int ReadHandles(ref int ip, Scratch scratch)
        {
            int count = recordInts[ip++];
            int written = 0;
            for (int i = 0; i < count; i++)
            {
                int handle = recordInts[ip++];
                if (written < scratch.Handles.Length)
                {
                    scratch.Handles[written++] = handle;
                }
            }

            return written;
        }

        /// <summary>Export 用: 録画由来の情報を組み立てる。</summary>
        public static FacialRecordedDownstream Create(
            DownstreamConfigSnapshot snapshot,
            int slotsPerLayer,
            IReadOnlyList<string> layoutExpressionIds,
            IReadOnlyList<SlotEntry> slots,
            IReadOnlyList<GazeEntry> gazeEntries,
            int stateSourceCapacity,
            IReadOnlyList<double> recordTimes,
            IReadOnlyList<int> recordIntOffsets,
            IReadOnlyList<int> recordFloatOffsets,
            IReadOnlyList<int> recordInts,
            IReadOnlyList<float> recordFloats,
            bool interpolate = false,
            IReadOnlyList<double> recordPreviousFrameTimes = null)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var result = new FacialRecordedDownstream
            {
                hasData = true,
                blendShapeNames = ToArray(snapshot.BlendShapeNames),
                baseValues = ToArray(snapshot.BaseValues),
                slotsPerLayer = slotsPerLayer,
                layoutExpressionIds = ToArray(layoutExpressionIds),
                slots = ToArray(slots),
                gazeEntries = ToArray(gazeEntries),
                stateSourceCapacity = stateSourceCapacity,
                recordTimes = ToArray(recordTimes),
                recordIntOffsets = ToArray(recordIntOffsets),
                recordFloatOffsets = ToArray(recordFloatOffsets),
                recordInts = ToArray(recordInts),
                recordFloats = ToArray(recordFloats),
                interpolate = interpolate && recordPreviousFrameTimes != null && recordPreviousFrameTimes.Count == recordTimes.Count,
                recordPreviousFrameTimes = ToArray(recordPreviousFrameTimes),
            };

            result.layers = new LayerEntry[snapshot.Layers.Count];
            for (int i = 0; i < result.layers.Length; i++)
            {
                LayerConfigSnapshot layer = snapshot.Layers[i];
                result.layers[i] = new LayerEntry
                {
                    name = layer.Name,
                    priority = layer.Priority,
                    exclusionMode = layer.ExclusionMode,
                };
            }

            result.expressions = new ExpressionEntry[snapshot.Expressions.Count];
            for (int i = 0; i < result.expressions.Length; i++)
            {
                ExpressionConfigSnapshot expression = snapshot.Expressions[i];
                result.expressions[i] = new ExpressionEntry
                {
                    id = expression?.Id ?? string.Empty,
                    layer = expression?.Layer ?? string.Empty,
                    overrideMask = expression != null ? (int)expression.OverrideMask : 0,
                    suppressedExpressionIds = expression != null ? ToArray(expression.SuppressedExpressionIds) : Array.Empty<string>(),
                };
            }

            result.gazeChannels = new GazeChannelEntry[snapshot.GazeChannels.Count];
            for (int i = 0; i < result.gazeChannels.Length; i++)
            {
                GazeChannelConfigSnapshot gaze = snapshot.GazeChannels[i];
                var biases = new GazeBiasEntry[gaze.Biases.Count];
                for (int b = 0; b < biases.Length; b++)
                {
                    biases[b] = new GazeBiasEntry { expressionId = gaze.Biases[b].ExpressionId, amount = gaze.Biases[b].Amount };
                }

                result.gazeChannels[i] = new GazeChannelEntry
                {
                    channelId = gaze.ChannelId,
                    lookUpAngle = gaze.LookUpAngle,
                    lookDownAngle = gaze.LookDownAngle,
                    outerYawAngle = gaze.OuterYawAngle,
                    innerYawAngle = gaze.InnerYawAngle,
                    biases = biases,
                };
            }

            return result;
        }

        private static T[] ToArray<T>(IReadOnlyList<T> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<T>();
            }

            var array = new T[source.Count];
            for (int i = 0; i < array.Length; i++)
            {
                array[i] = source[i];
            }

            return array;
        }

        /// <summary><see cref="ApplyRecord"/> の作業領域（Expression 数ぶん）。</summary>
        public sealed class Scratch
        {
            public Scratch(int expressionCount)
            {
                int n = Math.Max(1, expressionCount);
                Handled = new bool[n];
                Weights = new float[n];
                SuppressedWeights = new float[n];
                Handles = new int[n];
                NextHandled = new bool[n];
                NextWeights = new float[n];
                NextSuppressedWeights = new float[n];
            }

            public bool[] Handled { get; }

            /// <summary>補間で読む次のレコードの適用度。</summary>
            public bool[] NextHandled { get; }

            public float[] NextWeights { get; }

            public float[] NextSuppressedWeights { get; }

            public float[] Weights { get; }

            public float[] SuppressedWeights { get; }

            public int[] Handles { get; }
        }

        /// <summary>スナップショットのレイヤー。</summary>
        [Serializable]
        public struct LayerEntry
        {
            public string name;
            public int priority;
            public ExclusionMode exclusionMode;

            /// <summary>このレイヤーの weight を書くレイヤー weight トラックの LayerName（無ければ空。weight は 1）。</summary>
            public string weightTrackLayer;
        }

        /// <summary>スナップショットの Expression。</summary>
        [Serializable]
        public struct ExpressionEntry
        {
            public string id;
            public string layer;
            public int overrideMask;
            public string[] suppressedExpressionIds;
        }

        /// <summary>スナップショットの目線の channel。</summary>
        [Serializable]
        public struct GazeChannelEntry
        {
            public string channelId;
            public float lookUpAngle;
            public float lookDownAngle;
            public float outerYawAngle;
            public float innerYawAngle;
            public GazeBiasEntry[] biases;
        }

        /// <summary>目線の Expression バイアス。</summary>
        [Serializable]
        public struct GazeBiasEntry
        {
            public string expressionId;
            public float amount;
        }

        /// <summary>フレームのスロット 1 つ。</summary>
        [Serializable]
        public struct SlotEntry
        {
            /// <summary>録画したスロットの id（空ならこのスロットは使わない）。</summary>
            public string recordedId;
            public InputSourceType type;
            public bool providesCoverage;

            /// <summary>値を書く FacialValueTrack の ChannelSubId（対応表で付け替えた後。空なら除外されたので無効）。</summary>
            public string trackChannelSubId;

            /// <summary>値を書く FacialValueTrack の LayerName（全レイヤーで共通のトラックなら空）。</summary>
            public string trackLayerName;
        }

        /// <summary>フレームの目線のエントリ（目ごと）。</summary>
        [Serializable]
        public struct GazeEntry
        {
            public string channelId;
            public bool isLeftEye;

            /// <summary>値を書く Gaze トラックの ChannelSubId（空なら値なし）。</summary>
            public string trackChannelSubId;
        }

        /// <summary>Export 用: レイヤーの weight トラックの LayerName を書く。</summary>
        public void SetLayerWeightTrack(int layerIndex, string trackLayerName)
        {
            layers[layerIndex].weightTrackLayer = trackLayerName ?? string.Empty;
        }
    }
}
