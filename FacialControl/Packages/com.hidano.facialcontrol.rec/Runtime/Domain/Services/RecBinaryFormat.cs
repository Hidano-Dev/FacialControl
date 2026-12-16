using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 旧形式 <c>.fcrec</c> v1（操作のイベント列）の書き出しだけを残したもの。読み込みは撤去済み（HID-584）。
    /// 録画は v2（<see cref="RecFrameFormat"/>）で行うので、REC の録画・再生では使わない。
    /// 等価性テストの旧ハーネス（HID-585 で作り直し中）と、v1 を開いたときのエラーを確かめるテストが
    /// v1 のバイト列を作るためにだけ残している。
    /// </summary>
    public static class RecBinaryFormat
    {
        public const ushort CurrentFormatVersion = 1;
        // bit0 identifies the current full-input baseline record layout.
        public const ushort RequiredHeaderFlags = (ushort)(RecHeaderFlags.FullInputBaseline | RecHeaderFlags.WeightBaseline);
        public const ushort DefaultFlags = RequiredHeaderFlags;
        public const int HeaderSize = 16;
        public const int FooterRecordSize = 13;

        private const byte MagicF = (byte)'F';
        private const byte MagicR = (byte)'R';
        private const byte MagicE = (byte)'E';
        private const byte MagicC = (byte)'C';

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static int GetMaxRecordSize(int maxIdUtf8ByteCount, int maxAxisCount)
            => GetMaxRecordSize(maxIdUtf8ByteCount, maxAxisCount, 0, 0);

        public static int GetMaxRecordSize(int maxIdUtf8ByteCount, int maxAxisCount, int maxValueCount, int maxMaskByteCount)
        {
            if (maxIdUtf8ByteCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxIdUtf8ByteCount));
            }

            if (maxAxisCount < 0 || maxAxisCount > byte.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(maxAxisCount));
            }

            if (maxValueCount < 0 || maxValueCount > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(maxValueCount));
            }

            if (maxMaskByteCount < 0 || maxMaskByteCount > ushort.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(maxMaskByteCount));
            }

            int idDefineSize = 1 + 2 + 1 + 2 + maxIdUtf8ByteCount;
            int analogSize = 1 + 8 + 2 + 1 + (4 * maxAxisCount);
            int valueProviderSize = GetValueProviderRecordSize(maxValueCount, maxMaskByteCount, true, true);
            int baselineValueProviderSize = GetBaselineValueProviderRecordSize(maxValueCount, maxMaskByteCount);
            int expressionSize = 1 + 8 + 2 + 2;
            int baselineExpressionSize = 1 + 2 + 2;
            int timedLayerWeightSize = 1 + 8 + 2 + 4;
            int baselineLayerWeightSize = 1 + 2 + 4;
            int weightSize = Math.Max(timedLayerWeightSize, baselineLayerWeightSize);
            int expressionRecordSize = Math.Max(expressionSize, baselineExpressionSize);
            int providerSize = Math.Max(valueProviderSize, baselineValueProviderSize);
            return Math.Max(Math.Max(idDefineSize, analogSize), Math.Max(providerSize, Math.Max(expressionRecordSize, weightSize)));
        }

        public static int GetSerializedSize(RecTimeline timeline)
        {
            if (timeline == null)
            {
                throw new ArgumentNullException(nameof(timeline));
            }

            int size = HeaderSize + FooterRecordSize;

            for (int i = 0; i < timeline.SourceIds.Count; i++)
            {
                size += GetIdDefineRecordSize(timeline.SourceIds[i]);
            }

            for (int i = 0; i < timeline.ExpressionIds.Count; i++)
            {
                size += GetIdDefineRecordSize(timeline.ExpressionIds[i]);
            }

            for (int i = 0; i < timeline.LayerIds.Count; i++)
            {
                size += GetIdDefineRecordSize(timeline.LayerIds[i]);
            }

            for (int i = 0; i < timeline.Baseline.BlendShapeNames.Count; i++)
            {
                size += GetIdDefineRecordSize(timeline.Baseline.BlendShapeNames[i]);
            }

            if (timeline.Baseline.LeftEyeBonePath != null)
            {
                size += GetIdDefineRecordSize(timeline.Baseline.LeftEyeBonePath);
            }

            if (timeline.Baseline.RightEyeBonePath != null)
            {
                size += GetIdDefineRecordSize(timeline.Baseline.RightEyeBonePath);
            }

            foreach (RecBaselineState.TriggerEntry entry in timeline.Baseline.TriggerEntries)
            {
                size += 5 * entry.ExpressionIds.Count;
            }

            foreach (RecBaselineState.AnalogEntry entry in timeline.Baseline.AnalogEntries)
            {
                size += 4 + (4 * entry.Axes.Count);
            }

            foreach (RecBaselineState.ValueProviderEntry entry in timeline.Baseline.ValueProviderEntries)
            {
                size += GetBaselineValueProviderRecordSize(entry.Values.Count, entry.MaskBytes.Count);
            }

            size += timeline.Baseline.ExpressionEntries.Count * (1 + 2 + 2);
            size += timeline.Baseline.LayerWeightEntries.Count * 7;

            for (int i = 0; i < timeline.Events.Count; i++)
            {
                size += GetEventRecordSize(timeline.Events[i], timeline.GetAnalogAxes(i).Count);
            }

            return size;
        }

        public static byte[] Serialize(RecTimeline timeline, long startedAtUnixMilliseconds)
        {
            byte[] bytes = new byte[GetSerializedSize(timeline)];
            int written = Write(timeline, startedAtUnixMilliseconds, bytes);
            if (written != bytes.Length)
            {
                throw new InvalidOperationException("Serialized REC size did not match the expected size.");
            }

            return bytes;
        }

        public static int Write(RecTimeline timeline, long startedAtUnixMilliseconds, Span<byte> destination)
        {
            if (timeline == null)
            {
                throw new ArgumentNullException(nameof(timeline));
            }

            int requiredSize = GetSerializedSize(timeline);
            if (destination.Length < requiredSize)
            {
                throw new ArgumentException("Destination buffer is too small.", nameof(destination));
            }

            int offset = 0;
            offset += WriteHeader(destination, startedAtUnixMilliseconds);

            var idTable = new RecIdTable();
            for (int i = 0; i < timeline.SourceIds.Count; i++)
            {
                offset += WriteRecord(
                    destination.Slice(offset),
                    RecEvent.CreateIdDefine(idTable.GetOrAddSourceId(timeline.SourceIds[i]), RecEvent.IdDefinitionKind.Source),
                    ReadOnlySpan<float>.Empty,
                    timeline.SourceIds[i]);
            }

            for (int i = 0; i < timeline.ExpressionIds.Count; i++)
            {
                offset += WriteRecord(
                    destination.Slice(offset),
                    RecEvent.CreateIdDefine(idTable.GetOrAddExpressionId(timeline.ExpressionIds[i]), RecEvent.IdDefinitionKind.Expression),
                    ReadOnlySpan<float>.Empty,
                    timeline.ExpressionIds[i]);
            }

            for (int i = 0; i < timeline.LayerIds.Count; i++)
            {
                ushort layerIndex = idTable.GetOrAddLayerId(timeline.LayerIds[i]);
                offset += WriteRecord(destination.Slice(offset),
                    RecEvent.CreateIdDefine(layerIndex, RecEvent.IdDefinitionKind.Layer),
                    ReadOnlySpan<float>.Empty, timeline.LayerIds[i]);
            }

            IReadOnlyList<string> blendShapeNames = timeline.Baseline.BlendShapeNames;
            for (int i = 0; i < blendShapeNames.Count; i++)
            {
                offset += WriteRecord(destination.Slice(offset),
                    RecEvent.CreateIdDefine(checked((ushort)i), RecEvent.IdDefinitionKind.BlendShape),
                    ReadOnlySpan<float>.Empty, blendShapeNames[i]);
            }

            uint recordCount = checked((uint)(timeline.SourceIds.Count + timeline.ExpressionIds.Count + timeline.LayerIds.Count
                + blendShapeNames.Count));

            // 目線ボーンのパス（任意レコード。Export が Generic のモデルでも目線ボーンを引けるように）。
            if (timeline.Baseline.LeftEyeBonePath != null)
            {
                offset += WriteRecord(destination.Slice(offset),
                    RecEvent.CreateIdDefine(RecIdTable.GazeLeftEyeIndex, RecEvent.IdDefinitionKind.GazeEyeBonePath),
                    ReadOnlySpan<float>.Empty, timeline.Baseline.LeftEyeBonePath);
                recordCount++;
            }

            if (timeline.Baseline.RightEyeBonePath != null)
            {
                offset += WriteRecord(destination.Slice(offset),
                    RecEvent.CreateIdDefine(RecIdTable.GazeRightEyeIndex, RecEvent.IdDefinitionKind.GazeEyeBonePath),
                    ReadOnlySpan<float>.Empty, timeline.Baseline.RightEyeBonePath);
                recordCount++;
            }

            for (int i = 0; i < timeline.Baseline.TriggerEntries.Count; i++)
            {
                RecBaselineState.TriggerEntry entry = timeline.Baseline.TriggerEntries[i];
                if (!idTable.TryGetSourceIndex(entry.SourceId, out ushort sourceIndex))
                {
                    throw new InvalidOperationException("Unknown baseline trigger source id.");
                }

                for (int j = 0; j < entry.ExpressionIds.Count; j++)
                {
                    if (!idTable.TryGetExpressionIndex(entry.ExpressionIds[j], out ushort expressionIndex))
                    {
                        throw new InvalidOperationException("Unknown baseline trigger expression id.");
                    }

                    offset += WriteRecord(destination.Slice(offset), RecEvent.CreateBaselineTrigger(sourceIndex, expressionIndex), ReadOnlySpan<float>.Empty);
                    recordCount++;
                }
            }

            for (int i = 0; i < timeline.Baseline.AnalogEntries.Count; i++)
            {
                RecBaselineState.AnalogEntry entry = timeline.Baseline.AnalogEntries[i];
                if (!idTable.TryGetSourceIndex(entry.SourceId, out ushort sourceIndex))
                {
                    throw new InvalidOperationException("Unknown baseline analog source id.");
                }

                float[] axes = entry.Axes.ToArray();
                offset += WriteRecord(destination.Slice(offset), RecEvent.CreateBaselineAnalog(sourceIndex, checked((byte)axes.Length)), axes);
                recordCount++;
            }

            for (int i = 0; i < timeline.Baseline.ValueProviderEntries.Count; i++)
            {
                RecBaselineState.ValueProviderEntry entry = timeline.Baseline.ValueProviderEntries[i];
                if (!idTable.TryGetSourceIndex(entry.SourceId, out ushort sourceIndex))
                {
                    throw new InvalidOperationException("Unknown baseline value-provider source id.");
                }

                RecEvent evt = RecEvent.CreateBaselineValueProvider(sourceIndex, entry.IsValid,
                    checked((ushort)entry.Values.Count), checked((ushort)entry.MaskBytes.Count), entry.HasCoverage);
                offset += WriteRecord(destination.Slice(offset), evt, entry.Values.ToArray(), entry.MaskBytes.ToArray());
                recordCount++;
            }

            // 系1の予約 source の実 index を使う（SourceIds に無い timeline は 0 のまま。reader はこのフィールドを読まない）。
            ushort expressionSourceIndex = idTable.TryGetSourceIndex(ExpressionActivationSource.ReservedId, out ushort reservedIndex)
                ? reservedIndex
                : (ushort)0;
            for (int i = 0; i < timeline.Baseline.ExpressionEntries.Count; i++)
            {
                if (!idTable.TryGetExpressionIndex(timeline.Baseline.ExpressionEntries[i], out ushort expressionIndex))
                {
                    throw new InvalidOperationException("Unknown baseline expression id.");
                }

                offset += WriteRecord(destination.Slice(offset), RecEvent.CreateBaselineExpression(expressionSourceIndex, expressionIndex),
                    ReadOnlySpan<float>.Empty, ReadOnlySpan<byte>.Empty);
                recordCount++;
            }

            for (int i = 0; i < timeline.Baseline.LayerWeightEntries.Count; i++)
            {
                var entry = timeline.Baseline.LayerWeightEntries[i];
                if (!idTable.TryGetLayerIndex(entry.LayerName, out ushort layerIndex))
                    throw new InvalidOperationException("Unknown baseline layer weight id.");
                offset += WriteRecord(destination.Slice(offset), RecEvent.CreateBaselineLayerWeight(layerIndex), new[] { entry.Weight });
                recordCount++;
            }

            for (int i = 0; i < timeline.Events.Count; i++)
            {
                IReadOnlyList<float> axes = timeline.GetAnalogAxes(i);
                offset += WriteNonIdRecord(destination.Slice(offset), timeline.Events[i], CopyAxesToTemp(axes),
                    timeline.GetMaskBytesSpan(i));
                recordCount++;
            }

            offset += WriteFooter(destination.Slice(offset), timeline.DurationSeconds, recordCount);
            return offset;
        }

        public static int WriteHeader(Span<byte> destination, long startedAtUnixMilliseconds)
        {
            if (destination.Length < HeaderSize)
            {
                throw new ArgumentException("Destination buffer is too small for the REC header.", nameof(destination));
            }

            destination[0] = MagicF;
            destination[1] = MagicR;
            destination[2] = MagicE;
            destination[3] = MagicC;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), CurrentFormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), DefaultFlags);
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(8, 8), startedAtUnixMilliseconds);
            return HeaderSize;
        }

        public static int WriteRecord(Span<byte> destination, in RecEvent evt, ReadOnlySpan<float> axes, string idValue = null)
            => WriteRecord(destination, evt, axes, ReadOnlySpan<byte>.Empty, idValue);

        public static int WriteRecord(Span<byte> destination, in RecEvent evt, ReadOnlySpan<float> values,
            ReadOnlySpan<byte> maskBytes, string idValue = null)
        {
            if (evt.Kind == RecEventKind.IdDefine)
            {
                if (string.IsNullOrWhiteSpace(idValue))
                {
                    throw new ArgumentException("IdDefine records require an id value.", nameof(idValue));
                }

                if (!values.IsEmpty || !maskBytes.IsEmpty)
                {
                    throw new ArgumentException("IdDefine records do not accept payloads.", nameof(values));
                }

                return WriteIdDefine(destination, evt.IdIndex, evt.DefinedIdKind, idValue);
            }

            return WriteNonIdRecord(destination, evt, values, maskBytes);
        }

        private static int GetIdDefineRecordSize(string value)
        {
            return 1 + 2 + 1 + 2 + StrictUtf8.GetByteCount(value);
        }

        private static int GetEventRecordSize(RecEvent evt, int axesCount)
        {
            switch (evt.Kind)
            {
                case RecEventKind.TriggerOn:
                case RecEventKind.TriggerOff:
                    return 1 + 8 + 2 + 2;
                case RecEventKind.AnalogSample:
                    return 1 + 8 + 2 + 1 + (4 * axesCount);
                case RecEventKind.BaselineTrigger:
                    return 1 + 2 + 2;
                case RecEventKind.BaselineAnalog:
                    return 1 + 2 + 1 + (4 * axesCount);
                case RecEventKind.ValueProviderSample:
                    return GetValueProviderRecordSize(
                        evt.ValueCount,
                        evt.MaskByteCount,
                        (evt.Flags & RecValueProviderFlags.HasMask) != 0,
                        (evt.Flags & RecValueProviderFlags.HasValues) != 0);
                case RecEventKind.BaselineValueProvider:
                    return GetBaselineValueProviderRecordSize(evt.ValueCount, evt.MaskByteCount);
                case RecEventKind.ExpressionActivate:
                case RecEventKind.ExpressionDeactivate:
                    return 1 + 8 + 2 + 2;
                case RecEventKind.BaselineExpression:
                    return 1 + 2 + 2;
                case RecEventKind.LayerWeightSample:
                    return 1 + 8 + 2 + 4;
                case RecEventKind.BaselineLayerWeight:
                    return 1 + 2 + 4;
                default:
                    throw new ArgumentOutOfRangeException(nameof(evt), $"Unsupported event kind {evt.Kind}.");
            }
        }

        private static int WriteIdDefine(Span<byte> destination, ushort idIndex, RecEvent.IdDefinitionKind idKind, string value)
        {
            int utf8ByteCount = StrictUtf8.GetByteCount(value);
            int recordSize = 1 + 2 + 1 + 2 + utf8ByteCount;
            if (destination.Length < recordSize)
            {
                throw new ArgumentException("Destination buffer is too small for the IdDefine record.", nameof(destination));
            }

            destination[0] = (byte)RecEventKind.IdDefine;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(1, 2), idIndex);
            destination[3] = (byte)idKind;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), checked((ushort)utf8ByteCount));
            StrictUtf8.GetBytes(value.AsSpan(), destination.Slice(6, utf8ByteCount));
            return recordSize;
        }

        private static int WriteNonIdRecord(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> values, ReadOnlySpan<byte> maskBytes)
        {
            int recordSize = GetEventRecordSize(evt, values.Length);
            if (destination.Length < recordSize)
            {
                throw new ArgumentException("Destination buffer is too small for the REC record.", nameof(destination));
            }

            destination[0] = (byte)evt.Kind;
            switch (evt.Kind)
            {
                case RecEventKind.TriggerOn:
                case RecEventKind.TriggerOff:
                    WriteTimedTrigger(destination.Slice(1), evt);
                    break;
                case RecEventKind.AnalogSample:
                    WriteTimedAnalog(destination.Slice(1), evt, values);
                    break;
                case RecEventKind.BaselineTrigger:
                    BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(1, 2), evt.SourceIdIndex);
                    BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(3, 2), evt.ExpressionIdIndex);
                    break;
                case RecEventKind.BaselineAnalog:
                    BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(1, 2), evt.SourceIdIndex);
                    destination[3] = evt.AxisCount;
                    WriteAxes(destination.Slice(4), values);
                    break;
                case RecEventKind.ValueProviderSample:
                    WriteValueProvider(destination.Slice(1), evt, values, maskBytes);
                    break;
                case RecEventKind.BaselineValueProvider:
                    WriteBaselineValueProvider(destination.Slice(1), evt, values, maskBytes);
                    break;
                case RecEventKind.ExpressionActivate:
                case RecEventKind.ExpressionDeactivate:
                    WriteTimedExpression(destination.Slice(1), evt);
                    break;
                case RecEventKind.BaselineExpression:
                    BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(1, 2), evt.SourceIdIndex);
                    BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(3, 2), evt.ExpressionIdIndex);
                    break;
                case RecEventKind.LayerWeightSample:
                    WriteTimedWeight(destination.Slice(1), evt, values);
                    break;
                case RecEventKind.BaselineLayerWeight:
                    WriteBaselineWeight(destination.Slice(1), evt, values);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(evt), $"Unsupported event kind {evt.Kind}.");
            }

            return recordSize;
        }

        public static int WriteFooter(Span<byte> destination, double durationSeconds, uint recordCount)
        {
            if (destination.Length < FooterRecordSize)
            {
                throw new ArgumentException("Destination buffer is too small for the REC footer.", nameof(destination));
            }

            destination[0] = (byte)RecEventKind.Footer;
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(1, 8), BitConverter.DoubleToInt64Bits(durationSeconds));
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(9, 4), recordCount);
            return FooterRecordSize;
        }

        private static void WriteTimedTrigger(Span<byte> destination, RecEvent evt)
        {
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(0, 8), BitConverter.DoubleToInt64Bits(evt.TimestampSeconds));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), evt.SourceIdIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10, 2), evt.ExpressionIdIndex);
        }

        private static void WriteTimedAnalog(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> axes)
        {
            if (axes.Length != evt.AxisCount)
            {
                throw new ArgumentException("Axis payload length must match the event axis count.", nameof(axes));
            }

            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(0, 8), BitConverter.DoubleToInt64Bits(evt.TimestampSeconds));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), evt.SourceIdIndex);
            destination[10] = evt.AxisCount;
            WriteAxes(destination.Slice(11), axes);
        }

        private static void WriteTimedExpression(Span<byte> destination, RecEvent evt)
        {
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(0, 8), BitConverter.DoubleToInt64Bits(evt.TimestampSeconds));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), evt.SourceIdIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10, 2), evt.ExpressionIdIndex);
        }

        private static void WriteTimedWeight(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> values)
        {
            if (values.Length != 1) throw new ArgumentException("Weight payload must contain one float.", nameof(values));
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(0, 8), BitConverter.DoubleToInt64Bits(evt.TimestampSeconds));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), evt.LayerIdIndex);
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(10, 4), BitConverter.SingleToInt32Bits(values[0]));
        }

        private static void WriteBaselineWeight(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> values)
        {
            if (values.Length != 1) throw new ArgumentException("Weight payload must contain one float.", nameof(values));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), evt.LayerIdIndex);
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(2, 4), BitConverter.SingleToInt32Bits(values[0]));
        }

        private static void WriteValueProvider(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> values, ReadOnlySpan<byte> maskBytes)
        {
            if ((evt.Flags & RecValueProviderFlags.HasMask) != 0 && maskBytes.Length != evt.MaskByteCount)
            {
                throw new ArgumentException("Mask payload length must match the event mask byte count.", nameof(maskBytes));
            }

            if ((evt.Flags & RecValueProviderFlags.HasValues) != 0 && values.Length != evt.ValueCount)
            {
                throw new ArgumentException("Value payload length must match the event value count.", nameof(values));
            }

            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(0, 8), BitConverter.DoubleToInt64Bits(evt.TimestampSeconds));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8, 2), evt.SourceIdIndex);
            destination[10] = (byte)evt.Flags;
            int offset = 11;
            if ((evt.Flags & RecValueProviderFlags.HasMask) != 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), evt.MaskByteCount);
                offset += 2;
                maskBytes.CopyTo(destination.Slice(offset));
                offset += maskBytes.Length;
            }

            if ((evt.Flags & RecValueProviderFlags.HasValues) != 0)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), evt.ValueCount);
                offset += 2;
                WriteAxes(destination.Slice(offset), values);
            }
        }

        private static void WriteBaselineValueProvider(Span<byte> destination, RecEvent evt, ReadOnlySpan<float> values, ReadOnlySpan<byte> maskBytes)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), evt.SourceIdIndex);
            destination[2] = (byte)evt.Flags;
            int offset = 3;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), evt.MaskByteCount);
            offset += 2;
            maskBytes.CopyTo(destination.Slice(offset));
            offset += maskBytes.Length;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), evt.ValueCount);
            offset += 2;
            WriteAxes(destination.Slice(offset), values);
        }

        /// <summary>
        /// <see cref="WriteValueProvider"/> と同じ判定で求める。HasValues が立っていれば ValueCount が 0 でも
        /// 2 バイトの count を書くため、値数ではなくフラグで領域を数える（mask が空集合へ変化したイベントが該当する）。
        /// </summary>
        private static int GetValueProviderRecordSize(int valueCount, int maskByteCount, bool hasMask, bool hasValues)
        {
            return 1 + 8 + 2 + 1 + (hasMask ? 2 + maskByteCount : 0) + (hasValues ? 2 + (valueCount * 4) : 0);
        }

        private static int GetBaselineValueProviderRecordSize(int valueCount, int maskByteCount)
        {
            return 1 + 2 + 1 + 2 + maskByteCount + 2 + (valueCount * 4);
        }

        private static void WriteAxes(Span<byte> destination, ReadOnlySpan<float> axes)
        {
            for (int i = 0; i < axes.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4, 4), BitConverter.SingleToInt32Bits(axes[i]));
            }
        }

        private static float[] CopyAxesToTemp(IReadOnlyList<float> axes)
        {
            if (axes == null || axes.Count == 0)
            {
                return Array.Empty<float>();
            }

            var copied = new float[axes.Count];
            for (int i = 0; i < copied.Length; i++)
            {
                copied[i] = axes[i];
            }

            return copied;
        }
    }
}
