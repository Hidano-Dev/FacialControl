using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    /// <summary>
    /// <c>.fcrec</c> v2（HID-581）の書き出しと読み出しが対になっていることを確かめる。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class RecFrameFormatTests : SizedTestFixture
    {
        [Test]
        public void TryRead_RandomFrames_RestoresEveryFrameBitForBit()
        {
            byte[] bytes = Record(40, i => 1f / 60f + (i % 3) * 0.001f, i => 1000 + i, out List<string> expected);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.FrameCount, Is.EqualTo(40));
            Assert.That(recording.HasFooter, Is.True);
            Assert.That(recording.RecoveredFromTruncatedTail, Is.False);
            AssertCursorMatches(recording, expected);
        }

        [Test]
        public void Encode_UnchangedFrames_WritesNoRecordAndRestoresSameContent()
        {
            var counts = new List<int>();
            byte[] bytes = Record(10, _ => 1f / 30f, _ => 7, out List<string> expected, recordCounts: counts);

            // 同じ seed なら内容は同じ。dt も同じなので、2 フレーム目以降は何も書かない。
            Assert.That(counts[0], Is.EqualTo(2));
            for (int i = 1; i < counts.Count; i++)
            {
                Assert.That(counts[i], Is.EqualTo(0), $"frame {i}");
            }

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.FrameCount, Is.EqualTo(10));
            Assert.That(recording.DurationSeconds, Is.EqualTo(10d * (1f / 30f)).Within(1e-6));
            AssertCursorMatches(recording, expected);
        }

        [Test]
        public void TryRead_WithoutFooter_ReadsUpToLastCompleteFrame()
        {
            byte[] complete = Record(12, _ => 0.02f, i => 50 + i, out List<string> expected, withFooter: false);

            // 最後のレコードの途中で切れたファイル（書き出し中のクラッシュ）。
            byte[] truncated = new byte[complete.Length - 3];
            Array.Copy(complete, truncated, truncated.Length);

            Assert.That(RecFrameFormat.TryRead(truncated, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.HasFooter, Is.False);
            Assert.That(recording.RecoveredFromTruncatedTail, Is.True);
            Assert.That(recording.FrameCount, Is.EqualTo(11));
            AssertCursorMatches(recording, expected.GetRange(0, 11));

            // Footer が無いだけで、最後まで書けているファイルは全フレームを読む。
            Assert.That(RecFrameFormat.TryRead(complete, out RecFrameRecording whole, out error), Is.True, error);
            Assert.That(whole.HasFooter, Is.False);
            Assert.That(whole.FrameCount, Is.EqualTo(12));
            AssertCursorMatches(whole, expected);
        }

        [Test]
        public void TryRead_HeaderOnly_ReturnsFalse()
        {
            Assert.That(RecFrameFormat.TryRead(Header(), out _, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void TryRead_Version1File_ReturnsLegacyError()
        {
            byte[] bytes = Record(1, _ => 0.02f, _ => 1, out _);
            bytes[4] = 1;
            bytes[5] = 0;

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Is.EqualTo(RecFrameFormat.LegacyVersionError));
            Assert.That(error, Does.Contain("version 1"));
        }

        [Test]
        public void TryRead_UnknownVersion_ReturnsFalse()
        {
            byte[] bytes = Record(1, _ => 0.02f, _ => 1, out _);
            bytes[4] = 9;

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out string error), Is.False);
            Assert.That(error, Does.Contain("9"));
        }

        [Test]
        public void TryRead_BadMagic_ReturnsFalse()
        {
            byte[] bytes = Record(1, _ => 0.02f, _ => 1, out _);
            bytes[0] = (byte)'X';

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out _), Is.False);
        }

        [Test]
        public void TryRead_FooterRecordCountMismatch_ReturnsFalse()
        {
            byte[] bytes = Record(2, _ => 0.02f, i => i, out _);
            bytes[bytes.Length - 4] ^= 0x01;

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out _), Is.False);
        }

        [Test]
        public void TryRead_FooterFrameCountBeyondLimit_ReturnsFalseWithReason()
        {
            // 1 フレームしか無いファイルに巨大なフレーム数を書いても、読み込みで拒否する（展開で事実上止まらないようにする）。
            byte[] bytes = Record(1, _ => 0.02f, _ => 1, out _, footerFrameCount: long.MaxValue);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("Footer frame count"));
        }

        [Test]
        public void TryRead_FooterFrameCountAtLimit_IsAccepted()
        {
            byte[] bytes = Record(1, _ => 0.02f, _ => 1, out _, footerFrameCount: RecFrameFormat.MaxFrameCount);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.FrameCount, Is.EqualTo(RecFrameFormat.MaxFrameCount));
        }

        [Test]
        public void TryRead_LayoutTooLargeToAllocate_ReturnsFalseWithReason()
        {
            // 各寸法は上限内でも、掛け合わせると数 GB を確保させる Layout は、確保の前に拒否する。
            byte[] bytes = FileWithLayout(layerCount: 1, slotsPerLayer: 32768, blendShapeCount: 65535, expressionCount: 0);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("Layout"));
        }

        [Test]
        public void TryRead_StateSourceCountWithoutPayload_ReturnsFalseBeforeAllocating()
        {
            // Expression 8,000 の Layout に続くフレームで、状態入力源を 65,535 と宣言して本体を付けない。
            // 状態入力源 × Expression の配列（数 GB）を確保する前に、本体の長さが足りないことで拒否する。
            List<byte> output = new List<byte>(FileWithLayout(layerCount: 1, slotsPerLayer: 1, blendShapeCount: 1, expressionCount: 8000));
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.FrameRecordKind);
            writer.WriteInt64(0);
            writer.WriteSingle(1f / 60f);
            writer.WriteByte(1 << 2); // 状態入力源のセクション（RecFrameState.SectionStateSources）
            writer.WriteUInt16(ushort.MaxValue);
            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            Assert.That(RecFrameFormat.TryRead(output.ToArray(), out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("state source"), "確保の前に、状態入力源の数と本体の長さで拒否する");
        }

        [Test]
        public void TryRead_FrameCountTimesLayoutBeyondWorkLimit_ReturnsFalseWithReason()
        {
            // 各寸法も Footer のフレーム数も上限内だが、読み込み後の展開（フレーム数 × 1 フレームの要素数）が約 1.36 兆回になる。
            byte[] bytes = FileWithLayoutAndFrames(
                layerCount: 65535, slotsPerLayer: 1, blendShapeCount: 0, expressionCount: 0, footerFrameCount: RecFrameFormat.MaxFrameCount);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("expand"));
        }

        [Test]
        public void TryRead_FrameCountTimesLayoutAtWorkLimit_IsAcceptedAndOneMoreFrameIsRejected()
        {
            // 1 レイヤー × 1 入力源 × 8,189 BlendShape と Session のレイヤーの参加 1 要素（2 レイヤー）:
            // 1 フレームの要素数は 1 + 1 + 8,189 + 1 = 8,192（2^13）。2^23 フレームで総量がちょうど上限（2^36）。
            const long framesAtLimit = RecFrameFormat.MaxTotalFrameElements / 8192;
            byte[] atLimit = FileWithLayoutAndFrames(1, 1, 8189, 0, framesAtLimit);
            byte[] beyond = FileWithLayoutAndFrames(1, 1, 8189, 0, framesAtLimit + 1);

            Assert.That(RecFrameFormat.TryRead(atLimit, out _, out string error), Is.True, error);
            Assert.That(RecFrameFormat.TryRead(beyond, out _, out string beyondError), Is.False);
            Assert.That(beyondError, Does.Contain("expand"));
        }

        [Test]
        public void TryRead_StateSourcesMakeWorkBeyondLimit_ReturnsFalseWithReason()
        {
            // Layout だけなら 1 フレーム 2 要素だが、フレームが状態入力源を 60,000 宣言している（1 フレーム 60,002 要素）。
            // 200 万フレームで約 1,200 億 > 上限。
            byte[] bytes = FileWithLayoutAndFrames(1, 1, 0, 0, 2_000_000, stateSourceCount: 60000);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("expand"));
        }

        [Test]
        public void TryRead_StateSourcesAtWorkLimit_IsAcceptedAndOneMoreFrameIsRejected()
        {
            // 1 レイヤー × 1 入力源 × 7,189 BlendShape と状態入力源 1,000（Expression 0）と Session のレイヤーの参加 1 要素:
            // 1 フレーム 1 + 1 + 7,189 + 1,000 + 1 = 8,192 要素。
            const long framesAtLimit = RecFrameFormat.MaxTotalFrameElements / 8192;
            byte[] atLimit = FileWithLayoutAndFrames(1, 1, 7189, 0, framesAtLimit, stateSourceCount: 1000);
            byte[] beyond = FileWithLayoutAndFrames(1, 1, 7189, 0, framesAtLimit + 1, stateSourceCount: 1000);

            Assert.That(RecFrameFormat.TryRead(atLimit, out _, out string error), Is.True, error);
            Assert.That(RecFrameFormat.TryRead(beyond, out _, out string beyondError), Is.False);
            Assert.That(beyondError, Does.Contain("expand"));
        }

        [Test]
        public void TryRead_SessionArrayCountBeyondPayload_ReturnsFalseBeforeAllocating()
        {
            // Session の BlendShape 名の数を、残りの本体に収まらない数（1 要素は最小 4 byte）で宣言する。
            var output = new List<byte>(Header());
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.SessionRecordKind);
            writer.WriteDouble(0d);
            writer.WriteString(null);
            writer.WriteString(null);
            writer.WriteInt32(30); // 本体の長さ以下だが、30 × 4 byte は残りの 40 byte に収まらない
            for (int i = 0; i < 40; i++)
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            Assert.That(RecFrameFormat.TryRead(output.ToArray(), out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("do not fit the session record"));
        }

        [Test]
        public void TryRead_SessionGazeBiasCountBeyondPayload_ReturnsFalseBeforeAllocating()
        {
            // 目線の channel の bias の数（1 要素は最小 8 byte）を、残りの本体に収まらない数で宣言する。
            var output = new List<byte>(Header());
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.SessionRecordKind);
            writer.WriteDouble(0d);
            writer.WriteString(null);
            writer.WriteString(null);
            writer.WriteInt32(0); // BlendShape 名
            writer.WriteInt32(0); // 基準値
            writer.WriteInt32(0); // レイヤー
            writer.WriteInt32(0); // Expression
            writer.WriteInt32(1); // 目線の channel
            writer.WriteString("gaze");
            for (int i = 0; i < 4; i++)
            {
                writer.WriteSingle(10f);
            }

            writer.WriteInt32(10); // bias の数（10 × 8 byte。本体は 16 byte だけ）
            for (int i = 0; i < 16; i++)
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            Assert.That(RecFrameFormat.TryRead(output.ToArray(), out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("do not fit the session record"));
        }

        [Test]
        public void TryRead_LayoutGazeCountBeyondPayload_ReturnsFalseBeforeAllocating()
        {
            // 目線のエントリの数（1 エントリは最小 5 byte）を、残りの本体に収まらない数で宣言する。
            // 宣言された数で目線の配列（id と左右）を確保する前に拒否する。
            var output = new List<byte>(Header());
            output.AddRange(Session());
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.LayoutRecordKind);
            writer.WriteInt64(0);
            writer.WriteInt32(1);
            writer.WriteInt32(1);
            writer.WriteInt32(1);
            writer.WriteInt32(0);
            writer.WriteInt32(30); // 本体の長さ以下だが、30 × 5 byte は残りの 40 byte に収まらない
            for (int i = 0; i < 40; i++)
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            Assert.That(RecFrameFormat.TryRead(output.ToArray(), out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("do not fit the layout record"));
        }

        [Test]
        public void TryRead_LayoutExpressionIdCountBeyondPayload_ReturnsFalseBeforeAllocating()
        {
            // Expression id の数（1 つは最小 4 byte）を、残りの本体に収まらない数で宣言する。
            var output = new List<byte>(Header());
            output.AddRange(Session());
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.LayoutRecordKind);
            writer.WriteInt64(0);
            writer.WriteInt32(1);
            writer.WriteInt32(1);
            writer.WriteInt32(1);
            writer.WriteInt32(60000);
            for (int i = 0; i < 40; i++)
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            Assert.That(RecFrameFormat.TryRead(output.ToArray(), out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("do not fit the layout record"));
        }

        [Test]
        public void TryRead_LayoutGazeEntriesPushEstimateBeyondLimit_ReturnsFalseWithReason()
        {
            // 寸法だけの見積もりは上限のわずか下（1 × 1 × 14,900,000 BlendShape で約 255.8 MiB）で、目線のエントリ 3,000 を足すと上限を超える。
            // 目線の配列も確保の見積もりに含めて拒否する（BlendShape 数は本体の長さ × 8 までなので、本体を 1.9 MB 足す）。
            byte[] bytes = FileWithLayout(1, 1, 14_900_000, 0, gazeCount: 3000, trailingBytes: 1_900_000);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("layout record would need"));
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(-0.01f)]
        public void TryRead_FrameDeltaTimeNotFiniteOrNegative_ReturnsFalseWithReason(float deltaTime)
        {
            byte[] bytes = Record(3, i => i == 1 ? deltaTime : 0.02f, i => i, out _);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("invalid delta time"));
        }

        [Test]
        public void TryRead_DurationBeyondLimit_ReturnsFalseWithReason()
        {
            // 3 フレームの dt が 100 万秒ずつ: 録画の長さ（Timeline の Clip の長さ）が 48 時間を超える。
            byte[] bytes = Record(3, _ => 1_000_000f, i => i, out _);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("invalid length"));
        }

        [Test]
        public void TryRead_StartOffsetBeyondLimit_ReturnsFalseWithReason()
        {
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            RecFrameTestData.Fill(frame, 0, 0.02f, 3);
            byte[] bytes = RecFrameTestData.BuildFile(new[] { frame }, startOffsetSeconds: 1e9d);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("invalid length"));
        }

        [Test]
        public void TryRead_SessionLayersMakeExportWorkBeyondLimit_ReturnsFalseWithReason()
        {
            // Layout は 1 フレーム 2 要素だが、Session のレイヤーが 220,000（Export はフレームごとに 32 レイヤーで 1 要素の参加を書く）。
            // 最大のフレーム数で 10,368,000 × 6,877 ≈ 713 億 > 上限。
            byte[] bytes = FileWithLayoutAndFrames(1, 1, 0, 0, RecFrameFormat.MaxFrameCount, snapshot: SnapshotWithLayers(220_000));

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("expand"));
        }

        [Test]
        public void TryRead_SessionRepeatedStrings_KeepsOneInstancePerContent()
        {
            // 同じ内容の文字列（BlendShape 名・レイヤー名）は、ファイル内の位置が違っても 1 つの文字列にまとめる
            // （細工したファイルで、同じ名前を大量に並べて文字列の表を膨らませない）。
            var names = new string[1000];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = new string('b', 5);
            }

            var snapshot = new DownstreamConfigSnapshot(
                names, new float[names.Length], Array.Empty<LayerConfigSnapshot>(),
                Array.Empty<ExpressionConfigSnapshot>(), Array.Empty<GazeChannelConfigSnapshot>());
            byte[] bytes = FileWithLayout(1, 1, 1, 0, snapshot: snapshot);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            IReadOnlyList<string> read = recording.Snapshot.BlendShapeNames;
            Assert.That(read.Count, Is.EqualTo(names.Length));
            for (int i = 1; i < read.Count; i++)
            {
                Assert.That(ReferenceEquals(read[i], read[0]), Is.True, $"name {i}");
            }
        }

        [Test]
        public void TryRead_DistinctSessionStringsBeyondRetainedLimit_ReturnsFalseWithReason()
        {
            // 異なる名前 5,000 個（1 つ数十 byte で約 450 KiB）は、持ち続ける量の上限（ここでは 256 KiB）を超える。
            var names = new string[5000];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = "n" + i;
            }

            var snapshot = new DownstreamConfigSnapshot(
                names, new float[names.Length], Array.Empty<LayerConfigSnapshot>(),
                Array.Empty<ExpressionConfigSnapshot>(), Array.Empty<GazeChannelConfigSnapshot>());
            byte[] bytes = FileWithLayout(1, 1, 1, 0, snapshot: snapshot);

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out string acceptedError), Is.True, acceptedError);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error, 256 * 1024), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("keep about"));
        }

        [Test]
        public void TryRead_FrameRecordsBeyondRetainedLimit_ReturnsFalseWithReason()
        {
            // 毎フレーム内容が変わる 300 フレーム: レコードの一覧（1 レコード 64 byte）と文字列で、上限 16 KiB を超える。
            byte[] bytes = Record(300, _ => 0.02f, i => 7000 + i, out _);

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out string acceptedError), Is.True, acceptedError);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error, 16 * 1024), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("keep about"));
        }

        [Test]
        public void TryRead_LayoutsAlternatingDimensions_RejectedBeforeRebuildingBeyondLimit()
        {
            // 指摘の例（32,768 スロット × 399 / 400 BlendShape を交互に並べる）を縮めたもの。1 つの Layout は小さくても、
            // Layout ごとの作り直しの累計（再生のフレーム 1 組で約 3.5 MiB）が、上限（ここでは 32 MiB）を超える前に止める。
            byte[] bytes = FileWithAlternatingLayouts(slotsPerLayer: 1024, blendShapeCountA: 399, blendShapeCountB: 400, layoutCount: 32);

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out string acceptedError), Is.True, acceptedError);
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error, 32L * 1024 * 1024), Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(error, Does.Contain("arrays rebuilt at layout changes"));
        }

        [Test]
        public void TryRead_RecordingWithSeveralLayoutChanges_ReadsAndReplays()
        {
            // 通常の録画で、入力源や Profile の切り替えでレイアウトが数回変わっても、既定の上限で読めて再生も一致する。
            byte[] bytes = Record(40, _ => 0.016f, i => 500 + i, out List<string> expected, beforeFill: (frame, i) =>
            {
                if (i == 8)
                {
                    frame.Relayout(3, 2, 4, new[] { "smile", "surprised" });
                }
                else if (i == 16)
                {
                    frame.Relayout(2, 3, 5, RecFrameTestData.ExpressionIds);
                }
                else if (i == 24)
                {
                    frame.Relayout(3, 3, 6, new[] { "smile" });
                }
                else if (i == 32)
                {
                    frame.Relayout(2, 3, 5, RecFrameTestData.ExpressionIds);
                }
            });

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True, $"frame {i}");
                Assert.That(cursor.FrameLayoutChanged, Is.EqualTo(i % 8 == 0), $"frame {i}");
                Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[i]), $"frame {i}");
            }

            Assert.That(cursor.MoveNext(), Is.False);

            // 戻ってから読み直しても同じ内容（容量を使い回した状態に前の Layout の値が残らない）。
            Assert.That(cursor.SeekTo(12), Is.True);
            Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[12]));
        }

        [Test]
        public void FrameState_ResetToSmallerThenSameDimensions_ReusesCapacity()
        {
            var state = new RecFrameState();
            state.Reset(1, 1024, 400, 2, 2);

            Assert.That(state.EstimateResetAllocationBytes(1, 1024, 399, 2, 2), Is.EqualTo(0), "小さい寸法は確保しない");
            state.Reset(1, 1024, 399, 2, 2);
            Assert.That(state.EstimateResetAllocationBytes(1, 1024, 400, 2, 2), Is.EqualTo(0), "広げた容量まで戻るのは確保しない");
            Assert.That(state.EstimateResetAllocationBytes(1, 1024, 401, 2, 2), Is.GreaterThan(0), "容量を超えるときだけ確保する");
        }

        [Test]
        public void StringTable_PositionBeyondBudget_RejectsBeforeAdding()
        {
            // 位置の項目は表に入れる前に数える。上限を超える項目は入れずに拒否する。
            var budget = new RecReadBudget(RecStringTable.BytesPerOffsetEntry + RecStringTable.BytesPerContentEntry
                + RecStringTable.BytesPerStringObject + 2);
            var table = new RecStringTable(budget);
            byte[] utf8 = { (byte)'a' };

            Assert.That(table.Resolve(0, utf8), Is.EqualTo("a"));
            Assert.That(table.Resolve(0, utf8), Is.EqualTo("a"), "同じ位置は数え直さない");
            Assert.Throws<RecFormatException>(() => table.Resolve(10, utf8));
            Assert.That(table.OffsetCount, Is.EqualTo(1));
            Assert.That(table.DistinctCount, Is.EqualTo(1));
        }

        [Test]
        public void TryRead_LargeButRealisticLayout_IsAccepted()
        {
            // 10 レイヤー × 8 入力源 × 2,000 BlendShape × 512 表情は読める。
            byte[] bytes = FileWithLayout(layerCount: 10, slotsPerLayer: 8, blendShapeCount: 2000, expressionCount: 512);

            Assert.That(RecFrameFormat.TryRead(bytes, out _, out string error), Is.True, error);
        }

        [Test]
        public void TryRead_SessionRecord_RestoresSnapshotAndMetadata()
        {
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            RecFrameTestData.Fill(frame, 0, 0.02f, 3);
            byte[] bytes = RecFrameTestData.BuildFile(new[] { frame }, startOffsetSeconds: 1.5d);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            Assert.That(recording.FormatVersion, Is.EqualTo(RecFrameFormat.CurrentFormatVersion));
            Assert.That(recording.StartedAtUnixMilliseconds, Is.EqualTo(1234L));
            Assert.That(recording.StartOffsetSeconds, Is.EqualTo(1.5d));
            Assert.That(recording.LeftEyeBonePath, Is.EqualTo("Armature/Head/LeftEye"));
            Assert.That(recording.RightEyeBonePath, Is.Null);
            Assert.That(recording.WallClockSeconds, Is.EqualTo(9.5d));

            DownstreamConfigSnapshot expected = RecFrameTestData.CreateSnapshot();
            DownstreamConfigSnapshot actual = recording.Snapshot;
            Assert.That(actual.BlendShapeNames, Is.EqualTo(expected.BlendShapeNames));
            Assert.That(actual.BaseValues, Is.EqualTo(expected.BaseValues));
            Assert.That(actual.Layers.Count, Is.EqualTo(2));
            Assert.That(actual.Layers[1].Name, Is.EqualTo("eye"));
            Assert.That(actual.Layers[1].Priority, Is.EqualTo(2));
            Assert.That(actual.Layers[1].ExclusionMode, Is.EqualTo(ExclusionMode.Blend));
            Assert.That(actual.Expressions.Count, Is.EqualTo(4));
            Assert.That(actual.Expressions[3].Id, Is.EqualTo("目閉じ"));
            Assert.That(actual.Expressions[3].Layer, Is.EqualTo("eye"));
            Assert.That(actual.Expressions[3].OverrideMask, Is.EqualTo(LayerOverrideMask.Bit0 | LayerOverrideMask.Bit1));
            Assert.That(actual.Expressions[3].SuppressedExpressionIds, Is.EqualTo(new[] { "smile", "angry" }));
            Assert.That(actual.GazeChannels.Count, Is.EqualTo(1));
            Assert.That(actual.GazeChannels[0].ChannelId, Is.EqualTo("gaze"));
            Assert.That(actual.GazeChannels[0].OuterYawAngle, Is.EqualTo(30f));
            Assert.That(actual.GazeChannels[0].Biases[0].ExpressionId, Is.EqualTo("smile"));
            Assert.That(actual.GazeChannels[0].Biases[0].Amount, Is.EqualTo(0.2f));
        }

        [Test]
        public void TryRead_LayoutChangesMidRecording_RestoresBothLayouts()
        {
            byte[] bytes = Record(20, _ => 0.016f, i => 300 + i, out List<string> expected, beforeFill: (frame, i) =>
            {
                if (i == 8)
                {
                    // Profile の切り替え相当。レイアウトの版が上がり、記録側は id 表を書き直す。
                    frame.Relayout(3, 2, 4, new[] { "smile", "surprised" });
                }
            });

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < 20; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True, $"frame {i}");
                Assert.That(cursor.FrameLayoutChanged, Is.EqualTo(i == 0 || i == 8), $"frame {i}");
                Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[i]), $"frame {i}");
            }

            Assert.That(cursor.Layout.ExpressionIds, Is.EqualTo(new[] { "smile", "surprised" }));
            Assert.That(cursor.MoveNext(), Is.False);
        }

        [Test]
        public void SeekTo_EarlierAndLaterFrames_RestoresSameContentAsSequentialRead()
        {
            byte[] bytes = Record(15, _ => 0.01f, i => 900 + i, out List<string> expected);

            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            RecFrameCursor cursor = recording.CreateCursor();

            Assert.That(cursor.SeekTo(9), Is.True);
            Assert.That(cursor.FrameIndex, Is.EqualTo(9));
            Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[9]));

            Assert.That(cursor.SeekTo(3), Is.True);
            Assert.That(cursor.FrameIndex, Is.EqualTo(3));
            Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[3]));

            Assert.That(cursor.SeekTo(15), Is.False);
        }

        /// <summary>
        /// 1 つのフレームを記録点と同じく毎フレーム埋め直してエンコードし、ファイルのバイト列と各フレームの内容を返す。
        /// </summary>
        private static byte[] Record(
            int frameCount,
            Func<int, float> deltaTime,
            Func<int, int> seed,
            out List<string> expected,
            bool withFooter = true,
            Action<SourceOutputFrame, int> beforeFill = null,
            List<int> recordCounts = null,
            long? footerFrameCount = null)
        {
            expected = new List<string>();
            var output = new List<byte>(Header());
            output.AddRange(Session());
            uint records = 1;
            double duration = 0d;
            var encoder = new RecFrameEncoder();
            SourceOutputFrame frame = RecFrameTestData.CreateFrame();
            for (int i = 0; i < frameCount; i++)
            {
                beforeFill?.Invoke(frame, i);
                RecFrameTestData.Fill(frame, i, deltaTime(i), seed(i));
                expected.Add(RecFrameTestData.Dump(frame));
                output.AddRange(encoder.Encode(frame, out int count).ToArray());
                recordCounts?.Add(count);
                records += (uint)count;
                duration += frame.DeltaTime;
            }

            if (withFooter)
            {
                var footer = new byte[RecFrameFormat.FooterRecordSize];
                RecFrameFormat.WriteFooterRecord(footer, footerFrameCount ?? frameCount, duration, 9.5d, records);
                output.AddRange(footer);
            }

            return output.ToArray();
        }

        private static void AssertCursorMatches(RecFrameRecording recording, IReadOnlyList<string> expected)
        {
            RecFrameCursor cursor = recording.CreateCursor();
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.That(cursor.MoveNext(), Is.True, $"frame {i}");
                Assert.That(cursor.FrameIndex, Is.EqualTo(i));
                Assert.That(RecFrameTestData.Dump(cursor.Frame), Is.EqualTo(expected[i]), $"frame {i}");
            }

            Assert.That(cursor.MoveNext(), Is.False);
        }

        /// <summary>Header・Session・Layout だけのファイル（Layout の寸法の検査用。Frame は続けない）。</summary>
        private static byte[] FileWithLayout(
            int layerCount,
            int slotsPerLayer,
            int blendShapeCount,
            int expressionCount,
            int gazeCount = 0,
            DownstreamConfigSnapshot snapshot = null,
            int trailingBytes = 0)
        {
            var output = new List<byte>(Header());
            output.AddRange(Session(snapshot));
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.LayoutRecordKind);
            writer.WriteInt64(0);
            writer.WriteInt32(layerCount);
            writer.WriteInt32(slotsPerLayer);
            writer.WriteInt32(blendShapeCount);
            writer.WriteInt32(expressionCount);
            for (int i = 0; i < expressionCount; i++)
            {
                writer.WriteString("e" + i);
            }

            writer.WriteInt32(gazeCount);
            for (int i = 0; i < gazeCount; i++)
            {
                writer.WriteString("g");
                writer.WriteBool(i % 2 == 0);
            }

            for (int i = 0; i < trailingBytes; i++)
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());
            return output.ToArray();
        }

        /// <summary>
        /// Header・Session・Layout に、フレーム 0 のレコード（内容なし）と Footer（フレーム数 <paramref name="footerFrameCount"/>）を続けたファイル。
        /// 書かれなかったフレームは変化なしとして展開される。
        /// </summary>
        private static byte[] FileWithLayoutAndFrames(
            int layerCount,
            int slotsPerLayer,
            int blendShapeCount,
            int expressionCount,
            long footerFrameCount,
            int stateSourceCount = 0,
            DownstreamConfigSnapshot snapshot = null)
        {
            var output = new List<byte>(FileWithLayout(layerCount, slotsPerLayer, blendShapeCount, expressionCount, snapshot: snapshot));
            var writer = new RecByteWriter();
            int start = writer.BeginRecord(RecFrameFormat.FrameRecordKind);
            writer.WriteInt64(0);
            writer.WriteSingle(1f / 60f);
            if (stateSourceCount > 0)
            {
                // 状態入力源のセクション（RecFrameState.SectionStateSources）。Expression 0 なので各入力源は active の数（0）だけ。
                writer.WriteByte(1 << 2);
                writer.WriteUInt16((ushort)stateSourceCount);
                for (int i = 0; i < stateSourceCount; i++)
                {
                    writer.WriteUInt16(0);
                }
            }
            else
            {
                writer.WriteByte(0);
            }

            writer.EndRecord(start);
            output.AddRange(writer.WrittenSpan.ToArray());

            var footer = new byte[RecFrameFormat.FooterRecordSize];
            RecFrameFormat.WriteFooterRecord(footer, footerFrameCount, footerFrameCount / 60d, 1d, 3);
            output.AddRange(footer);
            return output.ToArray();
        }

        /// <summary>
        /// 1 レイヤー × <paramref name="slotsPerLayer"/> スロットの Layout を、BlendShape 数を交互に変えながらフレームごとに並べたファイル
        /// （各 Layout の後に内容なしの Frame レコード）。
        /// </summary>
        private static byte[] FileWithAlternatingLayouts(int slotsPerLayer, int blendShapeCountA, int blendShapeCountB, int layoutCount)
        {
            var output = new List<byte>(Header());
            output.AddRange(Session());
            var writer = new RecByteWriter();
            for (int i = 0; i < layoutCount; i++)
            {
                int start = writer.BeginRecord(RecFrameFormat.LayoutRecordKind);
                writer.WriteInt64(i);
                writer.WriteInt32(1);
                writer.WriteInt32(slotsPerLayer);
                writer.WriteInt32(i % 2 == 0 ? blendShapeCountA : blendShapeCountB);
                writer.WriteInt32(0);
                writer.WriteInt32(0);
                writer.EndRecord(start);

                start = writer.BeginRecord(RecFrameFormat.FrameRecordKind);
                writer.WriteInt64(i);
                writer.WriteSingle(1f / 60f);
                writer.WriteByte(0);
                writer.EndRecord(start);
            }

            output.AddRange(writer.WrittenSpan.ToArray());
            var footer = new byte[RecFrameFormat.FooterRecordSize];
            RecFrameFormat.WriteFooterRecord(footer, layoutCount, layoutCount / 60d, 1d, (uint)(1 + (2 * layoutCount)));
            output.AddRange(footer);
            return output.ToArray();
        }

        private static byte[] Header()
        {
            var header = new byte[RecFrameFormat.HeaderSize];
            RecFrameFormat.WriteHeader(header, 1234L);
            return header;
        }

        private static byte[] Session(DownstreamConfigSnapshot snapshot = null)
        {
            var writer = new RecByteWriter();
            RecFrameFormat.WriteSessionRecord(writer, snapshot ?? RecFrameTestData.CreateSnapshot(), 0d, "Armature/Head/LeftEye", null);
            return writer.WrittenSpan.ToArray();
        }

        /// <summary>レイヤーを <paramref name="layerCount"/> 個持つスナップショット（それ以外は空）。</summary>
        private static DownstreamConfigSnapshot SnapshotWithLayers(int layerCount)
        {
            var layers = new LayerConfigSnapshot[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                layers[i] = new LayerConfigSnapshot(null, i, ExclusionMode.LastWins);
            }

            return new DownstreamConfigSnapshot(
                Array.Empty<string>(), Array.Empty<float>(), layers, Array.Empty<ExpressionConfigSnapshot>(), Array.Empty<GazeChannelConfigSnapshot>());
        }
    }
}
