using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [SmallTest]
    public class RecBinaryFormatTests : SizedTestFixture
    {
        [Test]
        public void SerializeThenRead_AllRecordKinds_RoundTripsTimeline()
        {
            var timeline = CreateTimeline();
            const long startedAtUnixMilliseconds = 1_721_234_567_890L;

            byte[] bytes = RecBinaryFormat.Serialize(timeline, startedAtUnixMilliseconds);

            bool success = RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error);

            Assert.That(success, Is.True, error);
            Assert.That(result.HasFooter, Is.True);
            Assert.That(result.RecoveredFromTruncatedTail, Is.False);
            Assert.That(result.Header.FormatVersion, Is.EqualTo(RecBinaryFormat.CurrentFormatVersion));
            Assert.That(result.Header.StartedAtUnixMilliseconds, Is.EqualTo(startedAtUnixMilliseconds));
            AssertRoundTrip(timeline, result.Timeline);
        }

        [Test]
        public void SerializeThenRead_BaselineWithBlendShapeNames_RoundTripsNamesInIndexOrder()
        {
            RecBaselineState baseline = RecBaselineState.Empty.WithBlendShapeNames(new[] { "ex_agosage", "browInnerUp", "jawOpen" });
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(), 1d);

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Timeline.Baseline.BlendShapeNames, Is.EqualTo(new[] { "ex_agosage", "browInnerUp", "jawOpen" }));
        }

        [Test]
        public void SerializeThenRead_BaselineWithoutBlendShapeNames_ReadsEmptyNames()
        {
            byte[] bytes = RecBinaryFormat.Serialize(CreateTimeline(), 123L);

            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Timeline.Baseline.BlendShapeNames, Is.Empty);
        }

        [Test]
        public void TryRead_BlendShapeNameTableWithGap_ReturnsError()
        {
            // index 0 を欠いた BlendShape 名（index 1 だけ定義）。index と名前の対応が崩れるため読込エラーにする。
            var bytes = new byte[RecBinaryFormat.HeaderSize + 64];
            int offset = RecBinaryFormat.WriteHeader(bytes, 123L);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(1, RecEvent.IdDefinitionKind.BlendShape), ReadOnlySpan<float>.Empty, "jawOpen");
            offset += RecBinaryFormat.WriteFooter(bytes.AsSpan(offset), 1d, 1);

            bool success = RecBinaryFormat.TryRead(bytes.AsSpan(0, offset), out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("BlendShape"));
        }

        [Test]
        public void SerializeThenRead_BaselineWithGazeEyeBonePaths_RoundTripsLeftAndRightPaths()
        {
            RecBaselineState baseline = RecBaselineState.Empty
                .WithBlendShapeNames(new[] { "jawOpen" })
                .WithGazeEyeBonePaths("Armature/Hips/Head/目_L", "Armature/Hips/Head/目_R");
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(), 1d);

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Header.FormatVersion, Is.EqualTo((ushort)1), "目線パスは任意レコードで、formatVersion は上げない");
            Assert.That(result.Timeline.Baseline.LeftEyeBonePath, Is.EqualTo("Armature/Hips/Head/目_L"));
            Assert.That(result.Timeline.Baseline.RightEyeBonePath, Is.EqualTo("Armature/Hips/Head/目_R"));
            Assert.That(result.Timeline.Baseline.BlendShapeNames, Is.EqualTo(new[] { "jawOpen" }), "他の IdDefine と共存する");
        }

        [Test]
        public void SerializeThenRead_SameGazeEyeBonePathForBothEyes_RoundTrips()
        {
            // 左右が同じボーン (単眼のモデル等) でも、id 種別の一意性検査で読込エラーにしない。
            RecBaselineState baseline = RecBaselineState.Empty.WithGazeEyeBonePaths("Head/Eye", "Head/Eye");
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(), 1d);

            Assert.That(RecBinaryFormat.TryRead(RecBinaryFormat.Serialize(timeline, 123L), out RecBinaryFormat.ReadResult result, out string error),
                Is.True, error);
            Assert.That(result.Timeline.Baseline.LeftEyeBonePath, Is.EqualTo("Head/Eye"));
            Assert.That(result.Timeline.Baseline.RightEyeBonePath, Is.EqualTo("Head/Eye"));
        }

        [Test]
        public void SerializeThenRead_OnlyLeftGazeEyeBonePath_ReadsRightAsNull()
        {
            RecBaselineState baseline = RecBaselineState.Empty.WithGazeEyeBonePaths("Head/LeftEye", " ");
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(), 1d);

            Assert.That(RecBinaryFormat.TryRead(RecBinaryFormat.Serialize(timeline, 123L), out RecBinaryFormat.ReadResult result, out string error),
                Is.True, error);
            Assert.That(result.Timeline.Baseline.LeftEyeBonePath, Is.EqualTo("Head/LeftEye"));
            Assert.That(result.Timeline.Baseline.RightEyeBonePath, Is.Null);
        }

        [Test]
        public void SerializeThenRead_BaselineWithoutGazeEyeBonePaths_ReadsNullPaths()
        {
            // 目線パスを記録していない REC（本項目の導入前のファイルを含む）もそのまま読める。
            byte[] bytes = RecBinaryFormat.Serialize(CreateTimeline(), 123L);

            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Timeline.Baseline.LeftEyeBonePath, Is.Null);
            Assert.That(result.Timeline.Baseline.RightEyeBonePath, Is.Null);
        }

        [Test]
        public void TryRead_GazeEyeBonePathIndexOutOfRange_ReturnsError()
        {
            var bytes = new byte[RecBinaryFormat.HeaderSize + 64];
            int offset = RecBinaryFormat.WriteHeader(bytes, 123L);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(2, RecEvent.IdDefinitionKind.GazeEyeBonePath), ReadOnlySpan<float>.Empty, "Head/Eye");
            offset += RecBinaryFormat.WriteFooter(bytes.AsSpan(offset), 1d, 1);

            bool success = RecBinaryFormat.TryRead(bytes.AsSpan(0, offset), out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Gaze eye bone path"));
        }

        [Test]
        public void WithBlendShapeNames_KeepsGazeEyeBonePaths()
        {
            RecBaselineState baseline = RecBaselineState.Empty
                .WithGazeEyeBonePaths("Head/LeftEye", "Head/RightEye")
                .WithBlendShapeNames(new[] { "jawOpen" });

            Assert.That(baseline.LeftEyeBonePath, Is.EqualTo("Head/LeftEye"));
            Assert.That(baseline.RightEyeBonePath, Is.EqualTo("Head/RightEye"));
        }

        [Test]
        public void IsRecordableBlendShapeNames_EmptyOrDuplicateName_ReturnsFalse()
        {
            Assert.That(RecBaselineState.IsRecordableBlendShapeNames(new[] { "a", "b" }), Is.True);
            Assert.That(RecBaselineState.IsRecordableBlendShapeNames(new[] { "a", " " }), Is.False);
            Assert.That(RecBaselineState.IsRecordableBlendShapeNames(new[] { "a", "a" }), Is.False);
            Assert.That(RecBaselineState.IsRecordableBlendShapeNames(Array.Empty<string>()), Is.False);
        }

        [Test]
        public void TryRead_MissingFooter_RecoversTimeline()
        {
            var timeline = CreateTimeline();
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            Array.Resize(ref bytes, bytes.Length - RecBinaryFormat.FooterRecordSize);

            bool success = RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error);

            Assert.That(success, Is.True, error);
            Assert.That(result.HasFooter, Is.False);
            Assert.That(result.RecoveredFromTruncatedTail, Is.True);
            AssertRoundTrip(timeline, result.Timeline);
        }

        [Test]
        public void TryRead_TruncatedFooter_RecoversTimeline()
        {
            var timeline = CreateTimeline();
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            Array.Resize(ref bytes, bytes.Length - 2);

            bool success = RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error);

            Assert.That(success, Is.True, error);
            Assert.That(result.HasFooter, Is.False);
            Assert.That(result.RecoveredFromTruncatedTail, Is.True);
            AssertRoundTrip(timeline, result.Timeline);
        }

        [Test]
        public void TryRead_UnsupportedVersion_ReturnsFalse()
        {
            var timeline = CreateTimeline();
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            bytes[4] = 2;
            bytes[5] = 0;

            bool success = RecBinaryFormat.TryRead(bytes, out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Unsupported REC format version"));
        }

        [Test]
        public void WriteHeader_Always_SetsFullInputBaselineFlag()
        {
            byte[] header = new byte[RecBinaryFormat.HeaderSize];

            RecBinaryFormat.WriteHeader(header, 123L);

            ushort flags = BitConverter.ToUInt16(header, 6);
            Assert.That(flags & (ushort)RecHeaderFlags.FullInputBaseline,
                Is.EqualTo((ushort)RecHeaderFlags.FullInputBaseline));
        }

        [Test]
        public void TryRead_HeaderWithoutFullInputBaselineFlag_ReturnsError()
        {
            byte[] bytes = RecBinaryFormat.Serialize(CreateTimeline(), 123L);
            bytes[6] = 0;
            bytes[7] = 0;

            bool success = RecBinaryFormat.TryRead(bytes, out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("lack the required bits"));
        }

        [Test]
        public void Serialize_WeightBaselineAndSamples_RoundTripsBitExact()
        {
            float layerWeight = BitConverter.Int32BitsToSingle(unchecked((int)0x80000000));
            var baseline = new RecBaselineState(
                null, null, null, null,
                new[] { new LayerWeightEntry("face", layerWeight) });
            var events = new[]
            {
                RecEvent.CreateLayerWeightSample(0.1d, 0),
                RecEvent.CreateLayerWeightSample(0.2d, 0),
            };
            var timeline = new RecTimeline(baseline, events, Array.Empty<string>(), Array.Empty<string>(),
                new[] { "face" }, 0.2d,
                new IReadOnlyList<float>[] { new[] { 0.25f }, new[] { 0.75f } });

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(BitConverter.SingleToInt32Bits(result.Timeline.Baseline.LayerWeightEntries[0].Weight),
                Is.EqualTo(BitConverter.SingleToInt32Bits(layerWeight)));
            Assert.That(result.Timeline.LayerIds, Is.EqualTo(new[] { "face" }));
            Assert.That(result.Timeline.Events, Is.EqualTo(events));
            Assert.That(result.Timeline.GetPayloadSpan(0).ToArray(), Is.EqualTo(new[] { 0.25f }));
            Assert.That(result.Timeline.GetPayloadSpan(1).ToArray(), Is.EqualTo(new[] { 0.75f }));
        }

        [Test]
        public void TryRead_LegacyInputSourceWeightRecords_SkipsThemAndKeepsOtherRecords()
        {
            // HID-535 以前の形式: 入力源 weight の基準（kind 15）と時刻付き値（kind 13）を含むファイルを手で組む。
            // 読込はエラーにせず、kind 13 / 15 だけを読み飛ばす（イベントにも基準にも入れない）。
            byte[] bytes = new byte[256];
            int offset = RecBinaryFormat.WriteHeader(bytes, 123L);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(0, RecEvent.IdDefinitionKind.Source), ReadOnlySpan<float>.Empty, "input:osc");
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(0, RecEvent.IdDefinitionKind.Layer), ReadOnlySpan<float>.Empty, "face");
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset), RecEvent.CreateBaselineLayerWeight(0), new[] { 0.5f });
            offset += WriteLegacyBaselineInputSourceWeight(bytes.AsSpan(offset), 0, 0, 0.75f);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset), RecEvent.CreateLayerWeightSample(0.1d, 0), new[] { 0.25f });
            offset += WriteLegacyInputSourceWeightSample(bytes.AsSpan(offset), 0.15d, 0, 0, 0.4f);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset), RecEvent.CreateLayerWeightSample(0.2d, 0), new[] { 1f });
            offset += RecBinaryFormat.WriteFooter(bytes.AsSpan(offset), 0.2d, 7);

            bool success = RecBinaryFormat.TryRead(bytes.AsSpan(0, offset), out RecBinaryFormat.ReadResult result, out string error);

            Assert.That(success, Is.True, error);
            Assert.That(result.HasFooter, Is.True);
            Assert.That(result.RecoveredFromTruncatedTail, Is.False);
            Assert.That(result.RecordCount, Is.EqualTo(7u), "読み飛ばしたレコードも footer のレコード数に数える");
            Assert.That(result.Timeline.Events, Is.EqualTo(new[]
            {
                RecEvent.CreateLayerWeightSample(0.1d, 0),
                RecEvent.CreateLayerWeightSample(0.2d, 0),
            }));
            Assert.That(result.Timeline.GetPayloadSpan(0).ToArray(), Is.EqualTo(new[] { 0.25f }));
            Assert.That(result.Timeline.GetPayloadSpan(1).ToArray(), Is.EqualTo(new[] { 1f }));
            Assert.That(result.Timeline.Baseline.LayerWeightEntries, Is.EqualTo(new[] { new LayerWeightEntry("face", 0.5f) }));
            Assert.That(result.Timeline.SourceIds, Is.EqualTo(new[] { "input:osc" }));
            Assert.That(result.Timeline.DurationSeconds, Is.EqualTo(0.2d));
        }

        [Test]
        public void TryRead_TruncatedLegacyInputSourceWeightSampleAtTail_RecoversPrecedingRecords()
        {
            // 末尾で途切れた旧形式レコードは、他の種別と同じく末尾切れとして復旧する。
            byte[] bytes = new byte[256];
            int offset = RecBinaryFormat.WriteHeader(bytes, 123L);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(0, RecEvent.IdDefinitionKind.Layer), ReadOnlySpan<float>.Empty, "face");
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset), RecEvent.CreateLayerWeightSample(0.1d, 0), new[] { 0.25f });
            offset += WriteLegacyInputSourceWeightSample(bytes.AsSpan(offset), 0.15d, 0, 0, 0.4f) - 3;

            bool success = RecBinaryFormat.TryRead(bytes.AsSpan(0, offset), out RecBinaryFormat.ReadResult result, out string error);

            Assert.That(success, Is.True, error);
            Assert.That(result.HasFooter, Is.False);
            Assert.That(result.RecoveredFromTruncatedTail, Is.True);
            Assert.That(result.Timeline.Events, Is.EqualTo(new[] { RecEvent.CreateLayerWeightSample(0.1d, 0) }));
        }

        [Test]
        public void TryRead_LegacyBaselineInputSourceWeightAfterTimedRecord_ReturnsError()
        {
            // 旧形式の基準レコードも、基準は時刻付きレコードより前という並びの検査からは外さない。
            byte[] bytes = new byte[256];
            int offset = RecBinaryFormat.WriteHeader(bytes, 123L);
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset),
                RecEvent.CreateIdDefine(0, RecEvent.IdDefinitionKind.Layer), ReadOnlySpan<float>.Empty, "face");
            offset += RecBinaryFormat.WriteRecord(bytes.AsSpan(offset), RecEvent.CreateLayerWeightSample(0.1d, 0), new[] { 0.25f });
            offset += WriteLegacyBaselineInputSourceWeight(bytes.AsSpan(offset), 0, 0, 0.75f);
            offset += RecBinaryFormat.WriteFooter(bytes.AsSpan(offset), 0.1d, 3);

            bool success = RecBinaryFormat.TryRead(bytes.AsSpan(0, offset), out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("precede"));
        }

        /// <summary>旧形式の kind 13（kind + timestamp + layer index + source index + weight = 17 バイト）を書く。</summary>
        private static int WriteLegacyInputSourceWeightSample(Span<byte> destination, double timestamp, ushort layerIndex,
            ushort sourceIndex, float weight)
        {
            destination[0] = 13;
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(1, 8), BitConverter.DoubleToInt64Bits(timestamp));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(9, 2), layerIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(11, 2), sourceIndex);
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(13, 4), BitConverter.SingleToInt32Bits(weight));
            return 17;
        }

        /// <summary>旧形式の kind 15（kind + layer index + source index + weight = 9 バイト）を書く。</summary>
        private static int WriteLegacyBaselineInputSourceWeight(Span<byte> destination, ushort layerIndex, ushort sourceIndex,
            float weight)
        {
            destination[0] = 15;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(1, 2), layerIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(3, 2), sourceIndex);
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(5, 4), BitConverter.SingleToInt32Bits(weight));
            return 9;
        }

        [Test]
        public void WriteHeader_Always_SetsFullInputAndWeightBaselineFlags()
        {
            byte[] header = new byte[RecBinaryFormat.HeaderSize];
            RecBinaryFormat.WriteHeader(header, 123L);
            Assert.That(BitConverter.ToUInt16(header, 6), Is.EqualTo(0x0003));
        }

        [Test]
        public void TryRead_HeaderWithoutWeightBaselineFlag_ReturnsError()
        {
            byte[] bytes = RecBinaryFormat.Serialize(CreateTimeline(), 123L);
            bytes[6] = 0x01;
            bytes[7] = 0;
            Assert.That(RecBinaryFormat.TryRead(bytes, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("WeightBaseline"));
        }

        [Test]
        public void TryRead_WeightBaselineAfterTimedRecord_ReturnsError()
        {
            var events = new[] { RecEvent.CreateTriggerOn(0.1d, 0, 0) };
            var timeline = new RecTimeline(RecBaselineState.Empty, events, new[] { "src" }, new[] { "expr" }, 0.1d);
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int footer = bytes.Length - RecBinaryFormat.FooterRecordSize;
            byte[] record = new byte[7];
            RecBinaryFormat.WriteRecord(record, RecEvent.CreateBaselineLayerWeight(0), new[] { 0.5f });
            byte[] malformed = new byte[bytes.Length + record.Length];
            Buffer.BlockCopy(bytes, 0, malformed, 0, footer);
            Buffer.BlockCopy(record, 0, malformed, footer, record.Length);
            Buffer.BlockCopy(bytes, footer, malformed, footer + record.Length, bytes.Length - footer);
            Assert.That(RecBinaryFormat.TryRead(malformed, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("precede"));
        }

        [Test]
        public void TryRead_DuplicateBaselineLayerWeight_ReturnsError()
        {
            var baseline = new RecBaselineState(null, null, null, null,
                new[] { new LayerWeightEntry("face", 0.5f) });
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), Array.Empty<string>(), Array.Empty<string>(),
                new[] { "face" }, 0d);
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int record = FindRecord(bytes, (byte)RecEventKind.BaselineLayerWeight);
            const int recordSize = 7;
            byte[] duplicate = new byte[bytes.Length + recordSize];
            Buffer.BlockCopy(bytes, 0, duplicate, 0, record);
            Buffer.BlockCopy(bytes, record, duplicate, record + recordSize, bytes.Length - record);
            Buffer.BlockCopy(bytes, record, duplicate, record, recordSize);
            BinaryPrimitives.WriteUInt32LittleEndian(duplicate.AsSpan(duplicate.Length - 4), 3);
            Assert.That(RecBinaryFormat.TryRead(duplicate, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("Duplicate BaselineLayerWeight"));
        }

        [Test]
        public void TryRead_WeightSampleWithUnknownLayerIndex_ReturnsError()
        {
            var timeline = new RecTimeline(RecBaselineState.Empty,
                new[] { RecEvent.CreateLayerWeightSample(0.1d, 0) }, Array.Empty<string>(), Array.Empty<string>(),
                new[] { "face" }, 0.1d, new IReadOnlyList<float>[] { new[] { 0.5f } });
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int sample = FindRecord(bytes, (byte)RecEventKind.LayerWeightSample);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sample + 9, 2), 1);
            Assert.That(RecBinaryFormat.TryRead(bytes, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("unknown layer id index"));
        }

        [Test]
        public void TryRead_PreCoverageFileWithKinds1To6Only_ReturnsError()
        {
            byte[] bytes = RecBinaryFormat.Serialize(CreateTimeline(), 123L);
            bytes[6] = 0;
            bytes[7] = 0;

            bool success = RecBinaryFormat.TryRead(bytes, out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("re-record with the current version"));
        }

        [Test]
        public void TryRead_DuplicateBaselineValueProviderForSameSource_ReturnsError()
        {
            var baseline = new RecBaselineState(
                null, null,
                new[] { new RecBaselineState.ValueProviderEntry("vp", true, new byte[] { 0x01 }, new[] { 0.5f }) },
                null);
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), new[] { "vp" }, Array.Empty<string>(), 0d);
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            int firstBaseline = FindRecord(bytes, (byte)RecEventKind.BaselineValueProvider);
            int baselineSize = 1 + 2 + 1 + 2 + 1 + 2 + 4;
            byte[] duplicated = new byte[bytes.Length + baselineSize];
            Buffer.BlockCopy(bytes, 0, duplicated, 0, firstBaseline + baselineSize);
            Buffer.BlockCopy(bytes, firstBaseline, duplicated, firstBaseline + baselineSize, baselineSize);
            Buffer.BlockCopy(bytes, firstBaseline + baselineSize, duplicated, firstBaseline + baselineSize * 2,
                bytes.Length - (firstBaseline + baselineSize));
            BinaryPrimitives.WriteUInt32LittleEndian(duplicated.AsSpan(duplicated.Length - 4), 3);

            bool success = RecBinaryFormat.TryRead(duplicated, out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Duplicate value-provider source id 'vp'"));
        }

        [TestCase(0x00)]
        [TestCase(0x01)]
        [TestCase(0x02)]
        [TestCase(0x17)]
        public void TryRead_BaselineValueProviderWithInvalidFlags_ReturnsError(int rawFlags)
        {
            var baseline = new RecBaselineState(
                null, null,
                new[] { new RecBaselineState.ValueProviderEntry("vp", true, new byte[] { 0x01 }, new[] { 0.5f }) },
                null);
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), new[] { "vp" }, Array.Empty<string>(), 0d);
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int record = FindRecord(bytes, (byte)RecEventKind.BaselineValueProvider);
            bytes[record + 3] = (byte)rawFlags;

            bool success = RecBinaryFormat.TryRead(bytes, out _, out string error);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Baseline value-provider record flags"));
        }

        [Test]
        public void Serialize_BaselineExpression_UsesReservedSourceIndexFromIdTable()
        {
            // 基準に VP があると "@expression" は index 0 ではない。kind 11 の source index は予約 ID の実 index を書く。
            var baseline = new RecBaselineState(
                null, null,
                new[] { new RecBaselineState.ValueProviderEntry("vp", true, new byte[] { 0x01 }, new[] { 0.5f }) },
                new[] { "smile" });
            var timeline = new RecTimeline(baseline, Array.Empty<RecEvent>(), new[] { "vp", "@expression" }, new[] { "smile" }, 0d);

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            // イベント無しなので kind 11（5 バイト）は footer の直前。先頭からの kind 走査はペイロード中の同値バイトを拾い得る。
            int record = bytes.Length - RecBinaryFormat.FooterRecordSize - (1 + 2 + 2);
            Assert.That(bytes[record], Is.EqualTo((byte)RecEventKind.BaselineExpression));
            Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(record + 1, 2)), Is.EqualTo(1));
            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Timeline.Baseline.ExpressionEntries, Is.EqualTo(new[] { "smile" }));
        }

        [TestCase(0x10)]
        [TestCase(0x87)]
        public void TryRead_ValueProviderSampleWithUnknownFlags_ReturnsErrorInsteadOfTruncatedRecovery(int rawFlags)
        {
            var events = new[]
            {
                RecEvent.CreateValueProviderSample(0.1d, 0, RecValueProviderFlags.IsValid | RecValueProviderFlags.HasValues, 1, 0),
                RecEvent.CreateTriggerOn(0.2d, 0, 0),
            };
            var timeline = new RecTimeline(RecBaselineState.Empty, events, new[] { "vp" }, new[] { "smile" }, 0.2d,
                new IReadOnlyList<float>[] { new[] { 0.5f }, Array.Empty<float>() });
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int record = FindRecord(bytes, (byte)RecEventKind.ValueProviderSample);
            bytes[record + 11] = (byte)rawFlags;

            bool success = RecBinaryFormat.TryRead(bytes, out _, out string error);

            Assert.That(success, Is.False, "末尾切れ復旧として後続イベントを捨てた timeline で成功してはならない");
            Assert.That(error, Does.Contain("unknown bits"));
        }

        [TestCase(RecEventKind.ValueProviderSample, double.NegativeInfinity)]
        [TestCase(RecEventKind.ValueProviderSample, -1d)]
        [TestCase(RecEventKind.ExpressionActivate, double.NaN)]
        [TestCase(RecEventKind.ExpressionDeactivate, double.PositiveInfinity)]
        [TestCase(RecEventKind.TriggerOn, double.NaN)]
        [TestCase(RecEventKind.AnalogSample, -0.5d)]
        public void TryRead_TimedRecordWithInvalidTimestamp_ReturnsErrorWithoutThrowing(RecEventKind kind, double invalidTimestamp)
        {
            // 不正時刻を factory 例外のまま漏らしたり、末尾切れ復旧（後続の正常レコードと footer を捨てて成功）に落とさない。
            RecEvent first = kind switch
            {
                RecEventKind.ValueProviderSample => RecEvent.CreateValueProviderSample(0.1d, 0, RecValueProviderFlags.IsValid | RecValueProviderFlags.HasValues, 1, 0),
                RecEventKind.ExpressionActivate => RecEvent.CreateExpressionActivate(0.1d, 0, 0),
                RecEventKind.ExpressionDeactivate => RecEvent.CreateExpressionDeactivate(0.1d, 0, 0),
                RecEventKind.TriggerOn => RecEvent.CreateTriggerOn(0.1d, 0, 0),
                _ => RecEvent.CreateAnalogSample(0.1d, 0, 1),
            };
            var events = new[] { first, RecEvent.CreateTriggerOn(0.2d, 0, 0) };
            IReadOnlyList<float> firstPayload = kind == RecEventKind.ValueProviderSample || kind == RecEventKind.AnalogSample
                ? new[] { 0.5f }
                : Array.Empty<float>();
            var timeline = new RecTimeline(RecBaselineState.Empty, events, new[] { "src" }, new[] { "smile" }, 0.2d,
                new IReadOnlyList<float>[] { firstPayload, Array.Empty<float>() });
            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            int record = SkipIdDefineRecords(bytes);
            Assert.That(bytes[record], Is.EqualTo((byte)kind));
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(record + 1, 8), BitConverter.DoubleToInt64Bits(invalidTimestamp));

            bool success = false;
            string error = null;
            Assert.DoesNotThrow(() => success = RecBinaryFormat.TryRead(bytes, out _, out error));

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("invalid timestamp"));
        }

        /// <summary>ヘッダ直後の IdDefine 列を読み飛ばし、最初の非 IdDefine レコードの先頭 offset を返す。</summary>
        private static int SkipIdDefineRecords(byte[] bytes)
        {
            int offset = RecBinaryFormat.HeaderSize;
            while (offset < bytes.Length && bytes[offset] == (byte)RecEventKind.IdDefine)
            {
                ushort utf8Length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 4, 2));
                offset += 6 + utf8Length;
            }

            return offset;
        }

        private static int FindRecord(byte[] bytes, byte kind)
        {
            for (int i = RecBinaryFormat.HeaderSize; i < bytes.Length; i++)
            {
                if (bytes[i] == kind)
                {
                    return i;
                }
            }

            throw new AssertionException($"Record kind {kind} was not found.");
        }

        [Test]
        public void RecTimeline_StoresAnalogAxesOutOfLine()
        {
            RecEvent[] events =
            {
                RecEvent.CreateTriggerOn(0.1d, 0, 0),
                RecEvent.CreateAnalogSample(0.2d, 1, 2),
            };

            var timeline = new RecTimeline(
                RecBaselineState.Empty,
                events,
                new[] { "input:trigger", "input:gaze" },
                new[] { "smile" },
                0.2d,
                new[] { Array.Empty<float>(), new[] { 0.5f, -0.25f } });

            Assert.That(timeline.GetAnalogAxes(0).Count, Is.EqualTo(0));
            Assert.That(timeline.GetAnalogAxes(1).ToArray(), Is.EqualTo(new[] { 0.5f, -0.25f }));
        }

        [Test]
        public void SerializeThenRead_ValueProviderAndExpressionKinds_RoundTrip()
        {
            var values = Enumerable.Range(0, 300).Select(i => BitConverter.Int32BitsToSingle(i ^ 0x3f800000)).ToArray();
            var mask = Enumerable.Range(0, 38).Select(i => (byte)(i * 7)).ToArray();
            var baseline = new RecBaselineState(
                null, null,
                new[] { new RecBaselineState.ValueProviderEntry("vp", true, mask, values) },
                new[] { "smile" });
            var events = new[]
            {
                RecEvent.CreateValueProviderSample(0.1d, 0, RecValueProviderFlags.HasMask, 0, 2),
                RecEvent.CreateValueProviderSample(0.2d, 0, RecValueProviderFlags.HasValues, 2, 0),
                RecEvent.CreateExpressionActivate(0.3d, 0, 0),
                RecEvent.CreateExpressionDeactivate(0.4d, 0, 0),
            };
            var timeline = new RecTimeline(baseline, events, new[] { "vp" }, new[] { "smile" }, 0.4d,
                new IReadOnlyList<float>[] { Array.Empty<float>(), new[] { 1f, -2f }, Array.Empty<float>(), Array.Empty<float>() },
                new IReadOnlyList<byte>[] { new byte[] { 0x05, 0x90 }, Array.Empty<byte>(), Array.Empty<byte>(), Array.Empty<byte>() });

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.Timeline.Baseline.ValueProviderEntries.Count, Is.EqualTo(1));
            Assert.That(result.Timeline.Baseline.ValueProviderEntries[0].Values.ToArray(), Is.EqualTo(values));
            Assert.That(result.Timeline.Baseline.ValueProviderEntries[0].MaskBytes.ToArray(), Is.EqualTo(mask));
            Assert.That(result.Timeline.Baseline.ExpressionEntries.ToArray(), Is.EqualTo(new[] { "smile" }));
            Assert.That(result.Timeline.Events.ToArray(), Is.EqualTo(events));
            Assert.That(result.Timeline.GetMaskBytesSpan(0).ToArray(), Is.EqualTo(new byte[] { 0x05, 0x90 }));
            Assert.That(result.Timeline.GetAnalogAxes(1).ToArray(), Is.EqualTo(new[] { 1f, -2f }));
        }

        [Test]
        public void SerializeThenRead_ValueProviderWithCoverage_RoundTripsFlagAndPayload()
        {
            // 下から寄せるソース（HID-544）の記録: 値の後ろに補間率が続き、基準でも時刻付きでも HasCoverage を保つ。
            var baseline = new RecBaselineState(
                null, null,
                new[] { new RecBaselineState.ValueProviderEntry("vp", true, new byte[] { 0x05 }, new[] { 0.1f, 0.2f, 0.25f, 0.5f }) },
                null);
            RecValueProviderFlags flags = RecValueProviderFlags.IsValid | RecValueProviderFlags.HasMask
                | RecValueProviderFlags.HasValues | RecValueProviderFlags.HasCoverage;
            var events = new[] { RecEvent.CreateValueProviderSample(0.1d, 0, flags, 2, 1) };
            var timeline = new RecTimeline(baseline, events, new[] { "vp" }, Array.Empty<string>(), 0.1d,
                new IReadOnlyList<float>[] { new[] { 0.3f, 0.75f } },
                new IReadOnlyList<byte>[] { new byte[] { 0x01 } });

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);
            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);

            RecBaselineState.ValueProviderEntry entry = result.Timeline.Baseline.ValueProviderEntries[0];
            Assert.That(entry.HasCoverage, Is.True);
            Assert.That(entry.Values.ToArray(), Is.EqualTo(new[] { 0.1f, 0.2f, 0.25f, 0.5f }));
            Assert.That(result.Timeline.Events[0].Flags, Is.EqualTo(flags));
            Assert.That(result.Timeline.GetAnalogAxes(0).ToArray(), Is.EqualTo(new[] { 0.3f, 0.75f }));
        }

        [Test]
        public void SerializeThenRead_ValueProviderMaskClearedToEmpty_RoundTripsWithZeroValueCount()
        {
            // mask が空集合へ変化したイベントは HasMask | HasValues かつ ValueCount 0 になる。
            // Writer は HasValues があれば count の 2 バイトを書くので、サイズ計算も同じ判定でないと末尾が溢れる。
            var events = new[]
            {
                RecEvent.CreateValueProviderSample(0.1d, 0,
                    RecValueProviderFlags.IsValid | RecValueProviderFlags.HasMask | RecValueProviderFlags.HasValues, 0, 1),
            };
            var timeline = new RecTimeline(RecBaselineState.Empty, events, new[] { "vp" }, Array.Empty<string>(), 0.1d,
                new IReadOnlyList<float>[] { Array.Empty<float>() },
                new IReadOnlyList<byte>[] { new byte[] { 0x00 } });

            byte[] bytes = RecBinaryFormat.Serialize(timeline, 123L);

            Assert.That(bytes.Length, Is.EqualTo(RecBinaryFormat.GetSerializedSize(timeline)));
            Assert.That(RecBinaryFormat.TryRead(bytes, out RecBinaryFormat.ReadResult result, out string error), Is.True, error);
            Assert.That(result.HasFooter, Is.True);
            Assert.That(result.Timeline.Events.ToArray(), Is.EqualTo(events));
            Assert.That(result.Timeline.GetMaskBytesSpan(0).ToArray(), Is.EqualTo(new byte[] { 0x00 }));
            Assert.That(result.Timeline.GetPayloadSpan(0).Length, Is.EqualTo(0));
        }

        private static RecTimeline CreateTimeline()
        {
            var baseline = new RecBaselineState(
                new[]
                {
                    new RecBaselineState.TriggerEntry("input:trigger", new[] { "smile", "blink" }),
                },
                new[]
                {
                    new RecBaselineState.AnalogEntry("input:gaze", new[] { 0.25f, -0.75f }),
                });

            RecEvent[] events =
            {
                RecEvent.CreateTriggerOn(0.1d, 0, 0),
                RecEvent.CreateAnalogSample(0.25d, 1, 2),
                RecEvent.CreateTriggerOff(0.5d, 0, 1),
            };

            return new RecTimeline(
                baseline,
                events,
                new[] { "input:trigger", "input:gaze" },
                new[] { "smile", "blink" },
                0.5d,
                new IReadOnlyList<float>[]
                {
                    Array.Empty<float>(),
                    new[] { -0.1f, 0.2f },
                    Array.Empty<float>(),
                });
        }

        private static void AssertRoundTrip(RecTimeline expected, RecTimeline actual)
        {
            Assert.That(actual.SourceIds.ToArray(), Is.EqualTo(expected.SourceIds.ToArray()));
            Assert.That(actual.ExpressionIds.ToArray(), Is.EqualTo(expected.ExpressionIds.ToArray()));
            Assert.That(actual.DurationSeconds, Is.EqualTo(expected.DurationSeconds));
            Assert.That(actual.Events.ToArray(), Is.EqualTo(expected.Events.ToArray()));

            Assert.That(actual.Baseline.TriggerEntries.Count, Is.EqualTo(expected.Baseline.TriggerEntries.Count));
            Assert.That(actual.Baseline.TriggerEntries[0].SourceId, Is.EqualTo(expected.Baseline.TriggerEntries[0].SourceId));
            Assert.That(actual.Baseline.TriggerEntries[0].ExpressionIds.ToArray(), Is.EqualTo(expected.Baseline.TriggerEntries[0].ExpressionIds.ToArray()));

            Assert.That(actual.Baseline.AnalogEntries.Count, Is.EqualTo(expected.Baseline.AnalogEntries.Count));
            Assert.That(actual.Baseline.AnalogEntries[0].SourceId, Is.EqualTo(expected.Baseline.AnalogEntries[0].SourceId));
            Assert.That(actual.Baseline.AnalogEntries[0].Axes.ToArray(), Is.EqualTo(expected.Baseline.AnalogEntries[0].Axes.ToArray()));

            for (int i = 0; i < expected.Events.Count; i++)
            {
                Assert.That(actual.GetAnalogAxes(i).ToArray(), Is.EqualTo(expected.GetAnalogAxes(i).ToArray()));
            }
        }
    }
}
