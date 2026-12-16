using System;
using System.Runtime.InteropServices;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 のフレームレコード（差分形式）の、前のフレームまでの状態（HID-581）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 書く側（<see cref="RecFrameEncoder"/>）は「前のフレームまでに書いた内容」として、読む側（<see cref="RecFrameCursor"/>）は
    /// 「ここまでに読んだ内容」として同じ型を使う。レイアウトのレコードで両方とも <see cref="Reset"/> して既定値に戻すので、
    /// 両者は常に同じ状態を持つ。
    /// </para>
    /// <para>
    /// フレームレコードには、前のフレームから変わった部分だけを書く。変わった単位は「セクション」（レイヤー・系1・状態入力源・目線）
    /// と「スロット」で、スロットの中はさらに成分（id と種別・値・マスク・補間率・適用度・active 集合）ごとに書く。
    /// 何も変わらず dt も同じフレームはレコードを書かない。
    /// </para>
    /// <para>
    /// 記録されなかったスロット・目線のエントリ（<see cref="SourceOutputFrame.IsSlotPresent"/> が false）の値は比べない。
    /// <see cref="WriteTo"/> でも記録されたものだけを書く。
    /// </para>
    /// <para>メインスレッド専用。レイアウトの変更（<see cref="Reset"/>）と状態入力源の数が増えたとき以外は確保しない。</para>
    /// </remarks>
    public sealed class RecFrameState
    {
        // セクションの bit
        internal const byte SectionLayers = 1 << 0;
        internal const byte SectionSystem1 = 1 << 1;
        internal const byte SectionStateSources = 1 << 2;
        internal const byte SectionGaze = 1 << 3;
        internal const byte SectionSlots = 1 << 4;
        private const byte KnownSections = SectionLayers | SectionSystem1 | SectionStateSources | SectionGaze | SectionSlots;

        // スロットの成分の bit
        internal const byte SlotPresent = 1 << 0;
        internal const byte SlotHeader = 1 << 1;
        internal const byte SlotValid = 1 << 2;
        internal const byte SlotValues = 1 << 3;
        internal const byte SlotMask = 1 << 4;
        internal const byte SlotCoverage = 1 << 5;
        internal const byte SlotWeights = 1 << 6;
        internal const byte SlotActive = 1 << 7;

        // 目線のエントリの bit
        private const byte GazePresent = 1 << 0;
        private const byte GazeValid = 1 << 1;

        private int _slotCount;

        // スロット
        private bool[] _present = Array.Empty<bool>();
        private string[] _ids = Array.Empty<string>();
        private byte[] _types = Array.Empty<byte>();
        private bool[] _valid = Array.Empty<bool>();
        private float[] _values = Array.Empty<float>();
        private bool[] _masks = Array.Empty<bool>();
        private bool[] _providesCoverage = Array.Empty<bool>();
        private float[] _coverage = Array.Empty<float>();
        private bool[] _hasWeights = Array.Empty<bool>();
        private bool[] _handled = Array.Empty<bool>();
        private float[] _weights = Array.Empty<float>();
        private float[] _suppressedWeights = Array.Empty<float>();
        private int[] _activeCounts = Array.Empty<int>();
        private int[] _activeHandles = Array.Empty<int>();

        // レイヤー
        private float[] _layerWeights = Array.Empty<float>();
        private bool[] _layerParticipates = Array.Empty<bool>();

        // 系1
        private int _system1Count;
        private int[] _system1Handles = Array.Empty<int>();

        // 状態入力源
        private int _stateCount;
        private int _stateCapacity;
        private bool[] _stateHandled = Array.Empty<bool>();
        private float[] _stateWeights = Array.Empty<float>();
        private int[] _stateActiveCounts = Array.Empty<int>();
        private int[] _stateActiveHandles = Array.Empty<int>();

        // 目線
        private bool[] _gazePresent = Array.Empty<bool>();
        private bool[] _gazeValid = Array.Empty<bool>();
        private float[] _gazeX = Array.Empty<float>();
        private float[] _gazeY = Array.Empty<float>();

        private bool _hasDeltaTime;

        public int LayerCount { get; private set; }

        public int SlotsPerLayer { get; private set; }

        public int BlendShapeCount { get; private set; }

        public int ExpressionCount { get; private set; }

        public int GazeCount { get; private set; }

        /// <summary>最後に書いた・読んだフレームの状態入力源の数。</summary>
        public int StateSourceCount => _stateCount;

        /// <summary>最後に書いた・読んだフレームの番号。</summary>
        public long FrameIndex { get; private set; } = -1;

        /// <summary>最後に書いた・読んだフレームの dt。</summary>
        public float DeltaTime { get; private set; }

        /// <summary>
        /// 同じ寸法で <see cref="Reset"/> したときに新しく確保するバイト数の見積もり（容量を超える配列だけ。HID-581）。
        /// 読み込みはこれを <see cref="Reset"/> の前に読み込み全体の上限へ数える（寸法が交互に変わる Layout で確保を繰り返させない）。
        /// </summary>
        public long EstimateResetAllocationBytes(int layerCount, int slotsPerLayer, int blendShapeCount, int expressionCount, int gazeCount)
        {
            if (layerCount < 0 || slotsPerLayer < 0 || blendShapeCount < 0 || expressionCount < 0 || gazeCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(layerCount), "レイアウトの大きさは 0 以上にしてください。");
            }

            long slots = (long)layerCount * slotsPerLayer;
            long slotValues = slots * blendShapeCount;
            long slotExpressions = slots * expressionCount;
            long stateExpressions = (long)_stateCapacity * expressionCount;
            const long reference = 8;
            long bytes = 0;
            bytes += GrowthBytes(_present, slots, 1);
            bytes += GrowthBytes(_ids, slots, reference);
            bytes += GrowthBytes(_types, slots, 1);
            bytes += GrowthBytes(_valid, slots, 1);
            bytes += GrowthBytes(_values, slotValues, 4);
            bytes += GrowthBytes(_masks, slotValues, 1);
            bytes += GrowthBytes(_providesCoverage, slots, 1);
            bytes += GrowthBytes(_coverage, slotValues, 4);
            bytes += GrowthBytes(_hasWeights, slots, 1);
            bytes += GrowthBytes(_handled, slotExpressions, 1);
            bytes += GrowthBytes(_weights, slotExpressions, 4);
            bytes += GrowthBytes(_suppressedWeights, slotExpressions, 4);
            bytes += GrowthBytes(_activeCounts, slots, 4);
            bytes += GrowthBytes(_activeHandles, slotExpressions, 4);
            bytes += GrowthBytes(_layerWeights, layerCount, 4);
            bytes += GrowthBytes(_layerParticipates, layerCount, 1);
            bytes += GrowthBytes(_system1Handles, expressionCount, 4);
            bytes += GrowthBytes(_gazePresent, gazeCount, 1);
            bytes += GrowthBytes(_gazeValid, gazeCount, 1);
            bytes += GrowthBytes(_gazeX, gazeCount, 4);
            bytes += GrowthBytes(_gazeY, gazeCount, 4);
            bytes += GrowthBytes(_stateHandled, stateExpressions, 1);
            bytes += GrowthBytes(_stateWeights, stateExpressions, 4);
            bytes += GrowthBytes(_stateActiveHandles, stateExpressions, 4);
            return bytes;
        }

        /// <summary>
        /// レイアウトを決めて、全ての状態を既定値（何も記録されていない）に戻す。配列は容量を使い回し、足りないときだけ広げる
        /// （寸法が交互に変わる Layout でも確保を繰り返さない。HID-581）。各配列は論理の大きさの範囲だけを使う。
        /// </summary>
        public void Reset(int layerCount, int slotsPerLayer, int blendShapeCount, int expressionCount, int gazeCount)
        {
            if (layerCount < 0 || slotsPerLayer < 0 || blendShapeCount < 0 || expressionCount < 0 || gazeCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(layerCount), "レイアウトの大きさは 0 以上にしてください。");
            }

            int slots = checked(layerCount * slotsPerLayer);
            LayerCount = layerCount;
            SlotsPerLayer = slotsPerLayer;
            BlendShapeCount = blendShapeCount;
            ExpressionCount = expressionCount;
            GazeCount = gazeCount;
            _slotCount = slots;

            Resize(ref _present, slots);
            Resize(ref _ids, slots);
            Resize(ref _types, slots);
            Resize(ref _valid, slots);
            Resize(ref _values, checked(slots * blendShapeCount));
            Resize(ref _masks, checked(slots * blendShapeCount));
            Resize(ref _providesCoverage, slots);
            Resize(ref _coverage, checked(slots * blendShapeCount));
            Resize(ref _hasWeights, slots);
            Resize(ref _handled, checked(slots * expressionCount));
            Resize(ref _weights, checked(slots * expressionCount));
            Resize(ref _suppressedWeights, checked(slots * expressionCount));
            Resize(ref _activeCounts, slots);
            Resize(ref _activeHandles, checked(slots * expressionCount));
            Resize(ref _layerWeights, layerCount);
            Resize(ref _layerParticipates, layerCount);
            Resize(ref _system1Handles, expressionCount);
            Resize(ref _gazePresent, gazeCount);
            Resize(ref _gazeValid, gazeCount);
            Resize(ref _gazeX, gazeCount);
            Resize(ref _gazeY, gazeCount);

            // 状態入力源は容量を保ったまま中身を消す（Expression 数が変わったら大きさを合わせて作り直す）。
            AllocateStateSources(_stateCapacity);

            _system1Count = 0;
            _stateCount = 0;
            _hasDeltaTime = false;
            DeltaTime = 0f;
        }

        // ================================================================
        // 書く側
        // ================================================================

        /// <summary>
        /// <paramref name="frame"/> を前のフレームとの差分でフレームレコードにして <paramref name="writer"/> に書き、状態を更新する。
        /// 何も変わらず dt も同じなら書かない（<paramref name="force"/> なら必ず書く）。
        /// </summary>
        /// <returns>レコードを書いたら true。</returns>
        public bool WriteFrameRecord(SourceOutputFrame frame, RecByteWriter writer, bool force)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (frame.LayerCount != LayerCount || frame.SlotsPerLayer != SlotsPerLayer || frame.BlendShapeCount != BlendShapeCount
                || frame.ExpressionCount != ExpressionCount || frame.GazeCount != GazeCount)
            {
                throw new InvalidOperationException("フレームのレイアウトが状態と一致しません。先にレイアウトのレコードを書いてください。");
            }

            int start = writer.BeginRecord(RecFrameFormat.FrameRecordKind);
            writer.WriteInt64(frame.FrameIndex);
            writer.WriteSingle(frame.DeltaTime);
            int sectionsPosition = writer.Position;
            writer.WriteByte(0);
            byte sections = 0;

            if (LayersChanged(frame))
            {
                sections |= SectionLayers;
                WriteLayers(frame, writer);
            }

            if (System1Changed(frame))
            {
                sections |= SectionSystem1;
                WriteSystem1(frame, writer);
            }

            if (StateSourcesChanged(frame))
            {
                sections |= SectionStateSources;
                WriteStateSources(frame, writer);
            }

            if (GazeChanged(frame))
            {
                sections |= SectionGaze;
                WriteGaze(frame, writer);
            }

            int slotsPosition = writer.Position;
            writer.WriteUInt16(0);
            int slotRecords = 0;
            for (int l = 0; l < LayerCount; l++)
            {
                for (int s = 0; s < SlotsPerLayer; s++)
                {
                    if (TryWriteSlot(frame, l, s, writer))
                    {
                        slotRecords++;
                    }
                }
            }

            if (slotRecords > 0)
            {
                sections |= SectionSlots;
                writer.PatchUInt16(slotsPosition, checked((ushort)slotRecords));
            }
            else
            {
                writer.Rewind(slotsPosition);
            }

            bool deltaTimeChanged = !_hasDeltaTime
                || BitConverter.SingleToInt32Bits(frame.DeltaTime) != BitConverter.SingleToInt32Bits(DeltaTime);
            FrameIndex = frame.FrameIndex;
            DeltaTime = frame.DeltaTime;
            _hasDeltaTime = true;

            if (sections == 0 && !deltaTimeChanged && !force)
            {
                writer.Rewind(start);
                return false;
            }

            writer.PatchByte(sectionsPosition, sections);
            writer.EndRecord(start);
            return true;
        }

        private bool LayersChanged(SourceOutputFrame frame)
        {
            for (int l = 0; l < LayerCount; l++)
            {
                if (BitConverter.SingleToInt32Bits(frame.GetLayerWeight(l)) != BitConverter.SingleToInt32Bits(_layerWeights[l])
                    || frame.GetLayerParticipates(l) != _layerParticipates[l])
                {
                    return true;
                }
            }

            return false;
        }

        private void WriteLayers(SourceOutputFrame frame, RecByteWriter writer)
        {
            for (int l = 0; l < LayerCount; l++)
            {
                _layerWeights[l] = frame.GetLayerWeight(l);
                _layerParticipates[l] = frame.GetLayerParticipates(l);
                writer.WriteSingle(_layerWeights[l]);
                writer.WriteBool(_layerParticipates[l]);
            }
        }

        private bool System1Changed(SourceOutputFrame frame)
        {
            int count = frame.System1ActivatedCount;
            if (count != _system1Count)
            {
                return true;
            }

            for (int i = 0; i < count; i++)
            {
                if (frame.GetSystem1ActivatedHandle(i) != _system1Handles[i])
                {
                    return true;
                }
            }

            return false;
        }

        private void WriteSystem1(SourceOutputFrame frame, RecByteWriter writer)
        {
            _system1Count = frame.System1ActivatedCount;
            writer.WriteUInt16(checked((ushort)_system1Count));
            for (int i = 0; i < _system1Count; i++)
            {
                _system1Handles[i] = frame.GetSystem1ActivatedHandle(i);
                writer.WriteUInt16(checked((ushort)_system1Handles[i]));
            }
        }

        private bool StateSourcesChanged(SourceOutputFrame frame)
        {
            int count = frame.StateSourceCount;
            if (count != _stateCount)
            {
                return true;
            }

            int e = ExpressionCount;
            for (int i = 0; i < count; i++)
            {
                int baseIdx = i * e;
                for (int h = 0; h < e; h++)
                {
                    bool handled = frame.TryGetStateSourceExpressionWeight(i, h, out float weight);
                    if (handled != _stateHandled[baseIdx + h]
                        || BitConverter.SingleToInt32Bits(weight) != BitConverter.SingleToInt32Bits(_stateWeights[baseIdx + h]))
                    {
                        return true;
                    }
                }

                int activeCount = frame.GetStateSourceActiveExpressionCount(i);
                if (activeCount != _stateActiveCounts[i])
                {
                    return true;
                }

                for (int j = 0; j < activeCount; j++)
                {
                    if (frame.GetStateSourceActiveExpressionHandle(i, j) != _stateActiveHandles[baseIdx + j])
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void WriteStateSources(SourceOutputFrame frame, RecByteWriter writer)
        {
            int count = frame.StateSourceCount;
            EnsureStateCapacity(count);
            _stateCount = count;
            writer.WriteUInt16(checked((ushort)count));
            int e = ExpressionCount;
            for (int i = 0; i < count; i++)
            {
                int baseIdx = i * e;
                for (int h = 0; h < e; h++)
                {
                    bool handled = frame.TryGetStateSourceExpressionWeight(i, h, out float weight);
                    _stateHandled[baseIdx + h] = handled;
                    _stateWeights[baseIdx + h] = handled ? weight : 0f;
                }

                writer.WriteBits(new ReadOnlySpan<bool>(_stateHandled, baseIdx, e));
                for (int h = 0; h < e; h++)
                {
                    if (_stateHandled[baseIdx + h])
                    {
                        writer.WriteSingle(_stateWeights[baseIdx + h]);
                    }
                }

                int activeCount = frame.GetStateSourceActiveExpressionCount(i);
                _stateActiveCounts[i] = activeCount;
                writer.WriteUInt16(checked((ushort)activeCount));
                for (int j = 0; j < activeCount; j++)
                {
                    int handle = frame.GetStateSourceActiveExpressionHandle(i, j);
                    _stateActiveHandles[baseIdx + j] = handle;
                    writer.WriteUInt16(checked((ushort)handle));
                }
            }
        }

        private bool GazeChanged(SourceOutputFrame frame)
        {
            for (int i = 0; i < GazeCount; i++)
            {
                bool present = frame.IsGazePresent(i);
                if (present != _gazePresent[i])
                {
                    return true;
                }

                if (present
                    && (frame.IsGazeValid(i) != _gazeValid[i]
                        || BitConverter.SingleToInt32Bits(frame.GetGazeX(i)) != BitConverter.SingleToInt32Bits(_gazeX[i])
                        || BitConverter.SingleToInt32Bits(frame.GetGazeY(i)) != BitConverter.SingleToInt32Bits(_gazeY[i])))
                {
                    return true;
                }
            }

            return false;
        }

        private void WriteGaze(SourceOutputFrame frame, RecByteWriter writer)
        {
            for (int i = 0; i < GazeCount; i++)
            {
                bool present = frame.IsGazePresent(i);
                _gazePresent[i] = present;
                if (!present)
                {
                    writer.WriteByte(0);
                    continue;
                }

                _gazeValid[i] = frame.IsGazeValid(i);
                _gazeX[i] = frame.GetGazeX(i);
                _gazeY[i] = frame.GetGazeY(i);
                writer.WriteByte((byte)(GazePresent | (_gazeValid[i] ? GazeValid : 0)));
                writer.WriteSingle(_gazeX[i]);
                writer.WriteSingle(_gazeY[i]);
            }
        }

        private bool TryWriteSlot(SourceOutputFrame frame, int layerIdx, int slotIdx, RecByteWriter writer)
        {
            int slot = (layerIdx * SlotsPerLayer) + slotIdx;
            if (!frame.IsSlotPresent(layerIdx, slotIdx))
            {
                if (!_present[slot])
                {
                    return false;
                }

                _present[slot] = false;
                writer.WriteUInt16(checked((ushort)slot));
                writer.WriteByte(0);
                return true;
            }

            int bs = BlendShapeCount;
            int e = ExpressionCount;
            int valueBase = slot * bs;
            int weightBase = slot * e;

            byte flags = SlotPresent;
            bool changed = !_present[slot];

            string id = frame.GetSlotId(layerIdx, slotIdx);
            byte type = (byte)frame.GetSlotType(layerIdx, slotIdx);
            if (!string.Equals(id, _ids[slot], StringComparison.Ordinal) || type != _types[slot])
            {
                flags |= SlotHeader;
            }

            bool valid = frame.IsSlotValid(layerIdx, slotIdx);
            if (valid)
            {
                flags |= SlotValid;
            }

            changed |= valid != _valid[slot];

            ReadOnlySpan<float> values = frame.GetSlotValues(layerIdx, slotIdx);
            if (!BitsEqual(values, new ReadOnlySpan<float>(_values, valueBase, bs)))
            {
                flags |= SlotValues;
            }

            ReadOnlySpan<bool> mask = frame.GetSlotContributeMask(layerIdx, slotIdx);
            if (!mask.SequenceEqual(new ReadOnlySpan<bool>(_masks, valueBase, bs)))
            {
                flags |= SlotMask;
            }

            bool providesCoverage = frame.SlotProvidesCoverage(layerIdx, slotIdx);
            ReadOnlySpan<float> coverage = frame.GetSlotCoverage(layerIdx, slotIdx);
            if (providesCoverage != _providesCoverage[slot] || !BitsEqual(coverage, new ReadOnlySpan<float>(_coverage, valueBase, bs)))
            {
                flags |= SlotCoverage;
            }

            bool hasWeights = frame.SlotHasExpressionWeights(layerIdx, slotIdx);
            if (hasWeights != _hasWeights[slot] || (hasWeights && WeightsChanged(frame, layerIdx, slotIdx, weightBase)))
            {
                flags |= SlotWeights;
            }

            if (ActiveChanged(frame, layerIdx, slotIdx, slot, weightBase))
            {
                flags |= SlotActive;
            }

            if (!changed && (flags & ~(SlotPresent | SlotValid)) == 0)
            {
                return false;
            }

            _present[slot] = true;
            _valid[slot] = valid;
            writer.WriteUInt16(checked((ushort)slot));
            writer.WriteByte(flags);

            if ((flags & SlotHeader) != 0)
            {
                _ids[slot] = id;
                _types[slot] = type;
                writer.WriteString(id);
                writer.WriteByte(type);
            }

            if ((flags & SlotValues) != 0)
            {
                values.CopyTo(new Span<float>(_values, valueBase, bs));
                writer.WriteSingles(values);
            }

            if ((flags & SlotMask) != 0)
            {
                mask.CopyTo(new Span<bool>(_masks, valueBase, bs));
                writer.WriteBits(mask);
            }

            if ((flags & SlotCoverage) != 0)
            {
                _providesCoverage[slot] = providesCoverage;
                coverage.CopyTo(new Span<float>(_coverage, valueBase, bs));
                writer.WriteBool(providesCoverage);
                writer.WriteSingles(coverage);
            }

            if ((flags & SlotWeights) != 0)
            {
                _hasWeights[slot] = hasWeights;
                writer.WriteBool(hasWeights);
                if (hasWeights)
                {
                    for (int h = 0; h < e; h++)
                    {
                        bool handled = frame.TryGetSlotExpressionWeight(layerIdx, slotIdx, h, out float weight);
                        frame.TryGetSlotSuppressedExpressionWeight(layerIdx, slotIdx, h, out float suppressed);
                        _handled[weightBase + h] = handled;
                        _weights[weightBase + h] = handled ? weight : 0f;
                        _suppressedWeights[weightBase + h] = handled ? suppressed : 0f;
                    }

                    writer.WriteBits(new ReadOnlySpan<bool>(_handled, weightBase, e));
                    for (int h = 0; h < e; h++)
                    {
                        if (_handled[weightBase + h])
                        {
                            writer.WriteSingle(_weights[weightBase + h]);
                            writer.WriteSingle(_suppressedWeights[weightBase + h]);
                        }
                    }
                }
                else
                {
                    Array.Clear(_handled, weightBase, e);
                    Array.Clear(_weights, weightBase, e);
                    Array.Clear(_suppressedWeights, weightBase, e);
                }
            }

            if ((flags & SlotActive) != 0)
            {
                int count = frame.GetSlotActiveExpressionCount(layerIdx, slotIdx);
                _activeCounts[slot] = count;
                writer.WriteUInt16(checked((ushort)count));
                for (int i = 0; i < count; i++)
                {
                    int handle = frame.GetSlotActiveExpressionHandle(layerIdx, slotIdx, i);
                    _activeHandles[weightBase + i] = handle;
                    writer.WriteUInt16(checked((ushort)handle));
                }
            }

            return true;
        }

        private bool WeightsChanged(SourceOutputFrame frame, int layerIdx, int slotIdx, int weightBase)
        {
            for (int h = 0; h < ExpressionCount; h++)
            {
                bool handled = frame.TryGetSlotExpressionWeight(layerIdx, slotIdx, h, out float weight);
                frame.TryGetSlotSuppressedExpressionWeight(layerIdx, slotIdx, h, out float suppressed);
                if (handled != _handled[weightBase + h])
                {
                    return true;
                }

                if (handled
                    && (BitConverter.SingleToInt32Bits(weight) != BitConverter.SingleToInt32Bits(_weights[weightBase + h])
                        || BitConverter.SingleToInt32Bits(suppressed) != BitConverter.SingleToInt32Bits(_suppressedWeights[weightBase + h])))
                {
                    return true;
                }
            }

            return false;
        }

        private bool ActiveChanged(SourceOutputFrame frame, int layerIdx, int slotIdx, int slot, int handleBase)
        {
            int count = frame.GetSlotActiveExpressionCount(layerIdx, slotIdx);
            if (count != _activeCounts[slot])
            {
                return true;
            }

            for (int i = 0; i < count; i++)
            {
                if (frame.GetSlotActiveExpressionHandle(layerIdx, slotIdx, i) != _activeHandles[handleBase + i])
                {
                    return true;
                }
            }

            return false;
        }

        // ================================================================
        // 読む側
        // ================================================================

        /// <summary>
        /// フレームレコードの本体（種類と長さの枠を除いた部分）を読み、状態に反映する。不正なら <see cref="RecFormatException"/>。
        /// </summary>
        /// <param name="payload">本体。</param>
        /// <param name="payloadOffset">本体のファイル内の位置（文字列の表のキー）。</param>
        /// <param name="strings">文字列の表。</param>
        public void ApplyFrameRecord(ReadOnlySpan<byte> payload, int payloadOffset, RecStringTable strings)
        {
            var reader = new RecByteReader(payload, payloadOffset);
            long frameIndex = reader.ReadInt64();
            float deltaTime = reader.ReadSingle();
            byte sections = reader.ReadByte();
            if ((sections & ~KnownSections) != 0)
            {
                throw new RecFormatException($"フレーム {frameIndex} のセクション 0x{sections:X2} に未知の bit があります。");
            }

            if ((sections & SectionLayers) != 0)
            {
                for (int l = 0; l < LayerCount; l++)
                {
                    _layerWeights[l] = reader.ReadSingle();
                    _layerParticipates[l] = reader.ReadBool();
                }
            }

            if ((sections & SectionSystem1) != 0)
            {
                _system1Count = ReadHandleList(ref reader, _system1Handles, 0);
            }

            if ((sections & SectionStateSources) != 0)
            {
                ReadStateSources(ref reader);
            }

            if ((sections & SectionGaze) != 0)
            {
                for (int i = 0; i < GazeCount; i++)
                {
                    byte gazeFlags = reader.ReadByte();
                    if ((gazeFlags & ~(GazePresent | GazeValid)) != 0 || (gazeFlags & GazePresent) == 0 && gazeFlags != 0)
                    {
                        throw new RecFormatException($"目線のエントリの bit 0x{gazeFlags:X2} は不正です。");
                    }

                    _gazePresent[i] = (gazeFlags & GazePresent) != 0;
                    if (_gazePresent[i])
                    {
                        _gazeValid[i] = (gazeFlags & GazeValid) != 0;
                        _gazeX[i] = reader.ReadSingle();
                        _gazeY[i] = reader.ReadSingle();
                    }
                }
            }

            if ((sections & SectionSlots) != 0)
            {
                int count = reader.ReadUInt16();
                for (int i = 0; i < count; i++)
                {
                    ReadSlot(ref reader, strings);
                }
            }

            if (reader.Remaining != 0)
            {
                throw new RecFormatException($"フレーム {frameIndex} のレコードの後ろに {reader.Remaining} byte の余りがあります。");
            }

            FrameIndex = frameIndex;
            DeltaTime = deltaTime;
            _hasDeltaTime = true;
        }

        /// <summary>フレームレコードの先頭からフレーム番号と dt だけを読む。</summary>
        public static void ReadFrameHeader(ReadOnlySpan<byte> payload, out long frameIndex, out float deltaTime)
        {
            var reader = new RecByteReader(payload, 0);
            frameIndex = reader.ReadInt64();
            deltaTime = reader.ReadSingle();
        }

        private void ReadStateSources(ref RecByteReader reader)
        {
            int count = reader.ReadUInt16();
            int e = ExpressionCount;

            // 状態入力源 × Expression の配列を確保する前に、宣言された数を本体の長さと配列の上限で確かめる
            // （細工したファイルで数 GB を確保させない）。1 入力源の本体は最小でも handled の bit 列 + active の数（2 byte）。
            long minimumBytes = (long)count * (((e + 7) >> 3) + 2);
            long elements = (long)count * e;
            if (minimumBytes > reader.Remaining || elements > RecFrameLimits.MaxLayoutArrayElements)
            {
                throw new RecFormatException(
                    $"{count} state sources x {e} expressions do not fit the frame record ({reader.Remaining} bytes left, "
                    + $"limit {RecFrameLimits.MaxLayoutArrayElements} elements).");
            }

            EnsureStateCapacity(count);
            for (int i = 0; i < count; i++)
            {
                int baseIdx = i * e;
                reader.ReadBits(new Span<bool>(_stateHandled, baseIdx, e));
                for (int h = 0; h < e; h++)
                {
                    _stateWeights[baseIdx + h] = _stateHandled[baseIdx + h] ? reader.ReadSingle() : 0f;
                }

                _stateActiveCounts[i] = ReadHandleList(ref reader, _stateActiveHandles, baseIdx);
            }

            _stateCount = count;
        }

        private void ReadSlot(ref RecByteReader reader, RecStringTable strings)
        {
            int slot = reader.ReadUInt16();
            if (slot >= _slotCount)
            {
                throw new RecFormatException($"スロット {slot} はレイアウトの範囲外です（{_slotCount}）。");
            }

            byte flags = reader.ReadByte();
            if ((flags & SlotPresent) == 0)
            {
                if (flags != 0)
                {
                    throw new RecFormatException($"記録されていないスロット {slot} に成分の bit 0x{flags:X2} があります。");
                }

                _present[slot] = false;
                return;
            }

            int bs = BlendShapeCount;
            int e = ExpressionCount;
            int valueBase = slot * bs;
            int weightBase = slot * e;
            _present[slot] = true;
            _valid[slot] = (flags & SlotValid) != 0;

            if ((flags & SlotHeader) != 0)
            {
                _ids[slot] = reader.ReadString(strings);
                byte type = reader.ReadByte();
                if (type > (byte)InputSourceType.ValueProvider)
                {
                    throw new RecFormatException($"入力源の種別 {type} は不正です。");
                }

                _types[slot] = type;
            }

            if ((flags & SlotValues) != 0)
            {
                reader.ReadSingles(new Span<float>(_values, valueBase, bs));
            }

            if ((flags & SlotMask) != 0)
            {
                reader.ReadBits(new Span<bool>(_masks, valueBase, bs));
            }

            if ((flags & SlotCoverage) != 0)
            {
                _providesCoverage[slot] = reader.ReadBool();
                reader.ReadSingles(new Span<float>(_coverage, valueBase, bs));
            }

            if ((flags & SlotWeights) != 0)
            {
                bool hasWeights = reader.ReadBool();
                _hasWeights[slot] = hasWeights;
                if (hasWeights)
                {
                    reader.ReadBits(new Span<bool>(_handled, weightBase, e));
                    for (int h = 0; h < e; h++)
                    {
                        bool handled = _handled[weightBase + h];
                        _weights[weightBase + h] = handled ? reader.ReadSingle() : 0f;
                        _suppressedWeights[weightBase + h] = handled ? reader.ReadSingle() : 0f;
                    }
                }
                else
                {
                    Array.Clear(_handled, weightBase, e);
                    Array.Clear(_weights, weightBase, e);
                    Array.Clear(_suppressedWeights, weightBase, e);
                }
            }

            if ((flags & SlotActive) != 0)
            {
                _activeCounts[slot] = ReadHandleList(ref reader, _activeHandles, weightBase);
            }
        }

        private int ReadHandleList(ref RecByteReader reader, int[] destination, int baseIdx)
        {
            int count = reader.ReadUInt16();
            if (count > ExpressionCount)
            {
                throw new RecFormatException($"Expression のハンドルの数 {count} が Expression 数 {ExpressionCount} を超えています。");
            }

            for (int i = 0; i < count; i++)
            {
                int handle = reader.ReadUInt16();
                if (handle >= ExpressionCount)
                {
                    throw new RecFormatException($"Expression のハンドル {handle} が範囲外です（{ExpressionCount}）。");
                }

                destination[baseIdx + i] = handle;
            }

            return count;
        }

        /// <summary>
        /// 今の状態を <paramref name="frame"/> に書く（<see cref="SourceOutputFrame.BeginRestoredFrame"/> から始める）。
        /// <paramref name="frame"/> のレイアウトは状態と同じであること。状態入力源の容量が足りないときだけ確保する。
        /// </summary>
        public void WriteTo(SourceOutputFrame frame, long frameIndex)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            frame.BeginRestoredFrame(frameIndex, DeltaTime);
            int bs = BlendShapeCount;
            int e = ExpressionCount;
            for (int l = 0; l < LayerCount; l++)
            {
                frame.SetLayerState(l, _layerWeights[l], _layerParticipates[l]);
                for (int s = 0; s < SlotsPerLayer; s++)
                {
                    int slot = (l * SlotsPerLayer) + s;
                    if (!_present[slot])
                    {
                        continue;
                    }

                    int valueBase = slot * bs;
                    int weightBase = slot * e;
                    frame.RestoreSlot(
                        l,
                        s,
                        _ids[slot],
                        (InputSourceType)_types[slot],
                        _valid[slot],
                        new ReadOnlySpan<float>(_values, valueBase, bs),
                        new ReadOnlySpan<bool>(_masks, valueBase, bs),
                        _providesCoverage[slot],
                        new ReadOnlySpan<float>(_coverage, valueBase, bs));
                    frame.RestoreSlotExpressionWeights(
                        l,
                        s,
                        _hasWeights[slot],
                        new ReadOnlySpan<bool>(_handled, weightBase, e),
                        new ReadOnlySpan<float>(_weights, weightBase, e),
                        new ReadOnlySpan<float>(_suppressedWeights, weightBase, e));
                    frame.RestoreSlotActiveExpressions(l, s, new ReadOnlySpan<int>(_activeHandles, weightBase, _activeCounts[slot]));
                }
            }

            frame.RestoreSystem1Activated(new ReadOnlySpan<int>(_system1Handles, 0, _system1Count));

            if (_stateCount > frame.StateSourceCapacity)
            {
                frame.EnsureStateSourceCapacity(_stateCount);
            }

            for (int i = 0; i < _stateCount; i++)
            {
                int baseIdx = i * e;
                frame.RestoreStateSource(
                    i,
                    new ReadOnlySpan<bool>(_stateHandled, baseIdx, e),
                    new ReadOnlySpan<float>(_stateWeights, baseIdx, e),
                    new ReadOnlySpan<int>(_stateActiveHandles, baseIdx, _stateActiveCounts[i]));
            }

            frame.SetStateSourceCount(_stateCount);

            for (int i = 0; i < GazeCount; i++)
            {
                if (_gazePresent[i])
                {
                    frame.CaptureGaze(i, _gazeValid[i], _gazeX[i], _gazeY[i]);
                }
            }
        }

        // ================================================================
        // 内部
        // ================================================================

        // 状態入力源の容量を count 以上にする。書く側・読む側とも [0, count) を必ず全部書くので、中身は引き継がない。
        private void EnsureStateCapacity(int count)
        {
            if (count <= _stateCapacity)
            {
                return;
            }

            AllocateStateSources(count);
        }

        private void AllocateStateSources(int capacity)
        {
            int e = ExpressionCount;
            Resize(ref _stateHandled, capacity * e);
            Resize(ref _stateWeights, capacity * e);
            Resize(ref _stateActiveCounts, capacity);
            Resize(ref _stateActiveHandles, capacity * e);
            _stateCapacity = capacity;
        }

        // 容量が足りれば使う範囲 [0, length) だけ消して使い回す。足りないときだけ広げる（中身は引き継がない）。
        private static void Resize<T>(ref T[] array, int length)
        {
            if (array.Length >= length)
            {
                Array.Clear(array, 0, length);
                return;
            }

            array = new T[length];
        }

        private static long GrowthBytes<T>(T[] array, long length, long bytesEach)
        {
            return length > array.Length ? length * bytesEach : 0;
        }

        private static bool BitsEqual(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            return MemoryMarshal.Cast<float, int>(a).SequenceEqual(MemoryMarshal.Cast<float, int>(b));
        }
    }
}
