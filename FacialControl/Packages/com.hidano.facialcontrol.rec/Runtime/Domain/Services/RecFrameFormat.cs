using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// REC の記録ファイル <c>.fcrec</c> の形式 v2（HID-581）。入力源ごとの出力をフレーム単位で持つ。
    /// </summary>
    /// <remarks>
    /// <para>
    /// REC は入力源ごとの出力で記録する（HID-576 の案 A-2）。1 フレームの中身は <see cref="SourceOutputFrame"/>
    /// （HID-580 の記録点が埋める）そのもので、前のフレームから変わった部分だけを書く（<see cref="RecFrameState"/>）。
    /// </para>
    /// <para>
    /// 時刻は「フレーム番号 + そのフレームの dt」で持つ。実時刻（壁時計）は Footer のメタデータとしてだけ残す
    /// （HID-576 の 2/3 の T1〜T3: 記録と再生で時計を混ぜない）。
    /// </para>
    /// <para>
    /// v1（操作のイベント列）は読まない（HID-576 の決定 3）。v1 のファイルを開くと、読めない理由が分かるエラーになる。
    /// </para>
    /// <para>
    /// ファイルの構成（すべてリトルエンディアン）:
    /// <list type="bullet">
    /// <item>Header（16 byte）: "FREC"、版（uint16 = 2）、flags（uint16 = 0）、録画開始の実時刻（Unix ミリ秒、int64）</item>
    /// <item>レコードの並び: 種類（1 byte）+ 本体の長さ（int32）+ 本体</item>
    /// <item>
    /// 先頭は Session（1 回だけ）: 開始オフセット秒・目線ボーンのパス・記録開始時の設定のスナップショット
    /// （<see cref="DownstreamConfigSnapshot"/>）
    /// </item>
    /// <item>Layout: レイアウトが変わったフレームの直前。そのフレームの Frame が必ず続く</item>
    /// <item>Frame: フレーム番号・dt・差分。変化が無く dt も同じフレームは書かない</item>
    /// <item>Footer（最後に 1 回）: フレーム数・dt の合計・実時刻の録画長・レコード数</item>
    /// </list>
    /// </para>
    /// <para>
    /// Footer が無いファイル（録画中に落ちた等）は、最後の完全なフレームまで読む。
    /// </para>
    /// </remarks>
    public static class RecFrameFormat
    {
        /// <summary>今の形式の版。</summary>
        public const ushort CurrentFormatVersion = 2;

        /// <summary>読まなくなった旧形式（操作のイベント列）の版。</summary>
        public const ushort LegacyFormatVersion = 1;

        public const int HeaderSize = 16;

        /// <summary>レコードの枠（種類 1 byte + 長さ int32）の大きさ。</summary>
        public const int RecordHeaderSize = 5;

        public const byte SessionRecordKind = 1;
        public const byte LayoutRecordKind = 2;
        public const byte FrameRecordKind = 3;
        public const byte FooterRecordKind = 0x7F;

        private const int FooterPayloadSize = 8 + 8 + 8 + 4;

        /// <summary>Footer のレコードの大きさ（枠を含む）。</summary>
        public const int FooterRecordSize = RecordHeaderSize + FooterPayloadSize;

        /// <summary>
        /// 1 本の録画のフレーム数の上限（24 時間を 120 fps で録った長さ = 10,368,000 フレーム）。
        /// </summary>
        /// <remarks>
        /// 変化の無いフレームは書かないので、Footer のフレーム数やフレーム番号の飛びはファイルの大きさと比例しない。
        /// 読む側（カーソル・Export・長さの集計）はフレームを 1 つずつ展開するため、上限が無いと数百 byte のファイルで
        /// 事実上終わらない処理を起こせる。配信や収録の 1 テイクとして十分に長く、展開しても実用の時間で終わる値にする。
        /// </remarks>
        public const long MaxFrameCount = 24L * 60 * 60 * 120;

        private const byte MagicF = (byte)'F';
        private const byte MagicR = (byte)'R';
        private const byte MagicE = (byte)'E';
        private const byte MagicC = (byte)'C';

        /// <summary>v1 のファイルを開いたときのエラー。</summary>
        public const string LegacyVersionError =
            "This .fcrec file is format version 1, which is no longer supported. "
            + "REC v2 records each input source's output per frame (HID-581) and cannot read the old event-based takes. "
            + "Re-record the take with the current version.";

        // ================================================================
        // 書く
        // ================================================================

        /// <summary>Header を書く。</summary>
        public static int WriteHeader(Span<byte> destination, long startedAtUnixMilliseconds)
        {
            if (destination.Length < HeaderSize)
            {
                throw new ArgumentException("Destination is too small for the REC header.", nameof(destination));
            }

            destination[0] = MagicF;
            destination[1] = MagicR;
            destination[2] = MagicE;
            destination[3] = MagicC;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), CurrentFormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), 0);
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(8, 8), startedAtUnixMilliseconds);
            return HeaderSize;
        }

        /// <summary>Session のレコードを書く（録画の開始時に 1 回。確保を伴う）。</summary>
        public static void WriteSessionRecord(
            RecByteWriter writer,
            DownstreamConfigSnapshot snapshot,
            double startOffsetSeconds,
            string leftEyeBonePath,
            string rightEyeBonePath)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

            int start = writer.BeginRecord(SessionRecordKind);
            writer.WriteDouble(startOffsetSeconds);
            writer.WriteString(leftEyeBonePath);
            writer.WriteString(rightEyeBonePath);

            WriteStrings(writer, snapshot.BlendShapeNames);
            writer.WriteInt32(snapshot.BaseValues.Count);
            for (int i = 0; i < snapshot.BaseValues.Count; i++)
            {
                writer.WriteSingle(snapshot.BaseValues[i]);
            }

            writer.WriteInt32(snapshot.Layers.Count);
            for (int i = 0; i < snapshot.Layers.Count; i++)
            {
                LayerConfigSnapshot layer = snapshot.Layers[i];
                writer.WriteString(layer.Name);
                writer.WriteInt32(layer.Priority);
                writer.WriteByte((byte)layer.ExclusionMode);
            }

            writer.WriteInt32(snapshot.Expressions.Count);
            for (int i = 0; i < snapshot.Expressions.Count; i++)
            {
                ExpressionConfigSnapshot expression = snapshot.Expressions[i];
                writer.WriteBool(expression != null);
                if (expression == null)
                {
                    continue;
                }

                writer.WriteString(expression.Id);
                writer.WriteString(expression.Layer);
                writer.WriteInt32((int)expression.OverrideMask);
                WriteStrings(writer, expression.SuppressedExpressionIds);
            }

            writer.WriteInt32(snapshot.GazeChannels.Count);
            for (int i = 0; i < snapshot.GazeChannels.Count; i++)
            {
                GazeChannelConfigSnapshot channel = snapshot.GazeChannels[i];
                writer.WriteString(channel.ChannelId);
                writer.WriteSingle(channel.LookUpAngle);
                writer.WriteSingle(channel.LookDownAngle);
                writer.WriteSingle(channel.OuterYawAngle);
                writer.WriteSingle(channel.InnerYawAngle);
                writer.WriteInt32(channel.Biases.Count);
                for (int b = 0; b < channel.Biases.Count; b++)
                {
                    writer.WriteString(channel.Biases[b].ExpressionId);
                    writer.WriteSingle(channel.Biases[b].Amount);
                }
            }

            writer.EndRecord(start);
        }

        /// <summary><paramref name="frame"/> の今のレイアウトを Layout のレコードにして書く。</summary>
        public static void WriteLayoutRecord(RecByteWriter writer, SourceOutputFrame frame)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            int slots = frame.LayerCount * frame.SlotsPerLayer;
            if (slots > ushort.MaxValue || frame.ExpressionCount > ushort.MaxValue)
            {
                throw new InvalidOperationException(
                    $"REC v2 records at most {ushort.MaxValue} slots and expressions (slots: {slots}, expressions: {frame.ExpressionCount}).");
            }

            int start = writer.BeginRecord(LayoutRecordKind);
            writer.WriteInt64(frame.FrameIndex);
            writer.WriteInt32(frame.LayerCount);
            writer.WriteInt32(frame.SlotsPerLayer);
            writer.WriteInt32(frame.BlendShapeCount);
            writer.WriteInt32(frame.ExpressionCount);
            for (int i = 0; i < frame.ExpressionCount; i++)
            {
                writer.WriteString(frame.GetExpressionId(i));
            }

            writer.WriteInt32(frame.GazeCount);
            for (int i = 0; i < frame.GazeCount; i++)
            {
                writer.WriteString(frame.GetGazeChannelId(i));
                writer.WriteBool(frame.IsGazeLeftEye(i));
            }

            writer.EndRecord(start);
        }

        /// <summary>Footer のレコードを書く（確保しない）。</summary>
        public static int WriteFooterRecord(
            Span<byte> destination,
            long frameCount,
            double durationSeconds,
            double wallClockSeconds,
            uint recordCount)
        {
            if (destination.Length < FooterRecordSize)
            {
                throw new ArgumentException("Destination is too small for the REC footer.", nameof(destination));
            }

            destination[0] = FooterRecordKind;
            BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(1, 4), FooterPayloadSize);
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(5, 8), frameCount);
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(13, 8), BitConverter.DoubleToInt64Bits(durationSeconds));
            BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(21, 8), BitConverter.DoubleToInt64Bits(wallClockSeconds));
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(29, 4), recordCount);
            return FooterRecordSize;
        }

        /// <summary>
        /// <paramref name="frame"/> のレイアウトで、1 フレームのレコード（Layout + Frame）が取り得る大きさの見込み。
        /// 全スロットの全成分が変わり、状態入力源は <paramref name="stateSourceCount"/> 個とする（スロットの id 文字列は含まない）。
        /// </summary>
        public static int EstimateMaxFrameRecordSize(SourceOutputFrame frame, int stateSourceCount = 4)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            long bs = frame.BlendShapeCount;
            long e = frame.ExpressionCount;
            long slots = (long)frame.LayerCount * frame.SlotsPerLayer;
            long bitsE = (e + 7) / 8;
            long size = RecordHeaderSize + 8 + 4 + 1;
            size += frame.LayerCount * 5L;
            size += 2 + (2 * e);
            size += 2 + (stateSourceCount * (bitsE + (4 * e) + 2 + (2 * e)));
            size += frame.GazeCount * 9L;
            size += 2 + (slots * (2 + 1 + 1 + (4 * bs) + ((bs + 7) / 8) + 1 + (4 * bs) + 1 + bitsE + (8 * e) + 2 + (2 * e)));
            return (int)Math.Min(int.MaxValue / 2, size);
        }

        // ================================================================
        // 読む
        // ================================================================

        /// <summary>
        /// <c>.fcrec</c> v2 を読む。v1 は <see cref="LegacyVersionError"/> で失敗する。
        /// Footer が無ければ最後の完全なフレームまで読み、<see cref="RecFrameRecording.RecoveredFromTruncatedTail"/> を立てる。
        /// </summary>
        public static bool TryRead(ReadOnlySpan<byte> source, out RecFrameRecording recording, out string error)
        {
            recording = null;
            error = null;

            if (source.Length < HeaderSize)
            {
                error = "REC data is shorter than the header.";
                return false;
            }

            if (source[0] != MagicF || source[1] != MagicR || source[2] != MagicE || source[3] != MagicC)
            {
                error = "REC data does not start with the FREC magic.";
                return false;
            }

            ushort formatVersion = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(4, 2));
            if (formatVersion == LegacyFormatVersion)
            {
                error = LegacyVersionError;
                return false;
            }

            if (formatVersion != CurrentFormatVersion)
            {
                error = $"Unsupported REC format version {formatVersion}. Expected {CurrentFormatVersion}.";
                return false;
            }

            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(6, 2));
            if (flags != 0)
            {
                error = $"Unsupported REC header flags 0x{flags:X4}.";
                return false;
            }

            long startedAtUnixMilliseconds = BinaryPrimitives.ReadInt64LittleEndian(source.Slice(8, 8));
            byte[] data = source.ToArray();
            var strings = new RecStringTable();
            var records = new List<RecFrameRecording.Record>();
            var state = new RecFrameState();

            bool hasSession = false;
            double startOffsetSeconds = 0d;
            string leftEyeBonePath = null;
            string rightEyeBonePath = null;
            DownstreamConfigSnapshot snapshot = null;
            RecFrameLayout pendingLayout = null;
            int pendingLayoutOffset = 0;
            int pendingLayoutLength = 0;
            bool hasLayout = false;
            long lastFrameIndex = -1;
            float lastDeltaTime = 0f;
            double durationSeconds = 0d;
            bool hasFooter = false;
            bool truncated = false;
            long footerFrameCount = 0;
            double footerDurationSeconds = 0d;
            double wallClockSeconds = 0d;
            uint recordCount = 0;

            // 先頭から展開したときの総量（フレームごとの要素数の和）。Frame レコードで 1 フレームの要素数が変わる。
            RecFrameLayout currentLayout = null;
            long totalElements = 0;
            long elementsFrom = 0;
            long elementsPerFrame = 0;

            int position = HeaderSize;
            try
            {
                while (position < data.Length)
                {
                    if (data.Length - position < RecordHeaderSize)
                    {
                        truncated = true;
                        break;
                    }

                    byte kind = data[position];
                    int payloadLength = BinaryPrimitives.ReadInt32LittleEndian(new ReadOnlySpan<byte>(data, position + 1, 4));
                    if (payloadLength < 0)
                    {
                        throw new RecFormatException($"Record length {payloadLength} is invalid.");
                    }

                    int payloadOffset = position + RecordHeaderSize;
                    if (data.Length - payloadOffset < payloadLength)
                    {
                        truncated = true;
                        break;
                    }

                    var payload = new ReadOnlySpan<byte>(data, payloadOffset, payloadLength);
                    switch (kind)
                    {
                        case SessionRecordKind:
                            if (hasSession)
                            {
                                throw new RecFormatException("The session record appears more than once.");
                            }

                            snapshot = ReadSession(payload, payloadOffset, strings, out startOffsetSeconds,
                                out leftEyeBonePath, out rightEyeBonePath);
                            hasSession = true;
                            recordCount++;
                            break;

                        case LayoutRecordKind:
                            RequireSession(hasSession);
                            if (pendingLayout != null)
                            {
                                throw new RecFormatException("Two layout records appear without a frame record between them.");
                            }

                            pendingLayout = ReadLayout(payload, payloadOffset, strings);
                            if (pendingLayout.FrameIndex <= lastFrameIndex)
                            {
                                throw new RecFormatException($"Layout frame index {pendingLayout.FrameIndex} does not advance.");
                            }

                            pendingLayoutOffset = payloadOffset;
                            pendingLayoutLength = payloadLength;
                            recordCount++;
                            break;

                        case FrameRecordKind:
                        {
                            RequireSession(hasSession);
                            RecFrameState.ReadFrameHeader(payload, out long frameIndex, out float deltaTime);
                            if (frameIndex <= lastFrameIndex)
                            {
                                throw new RecFormatException($"Frame index {frameIndex} does not advance (previous {lastFrameIndex}).");
                            }

                            if (frameIndex >= MaxFrameCount)
                            {
                                throw new RecFormatException($"Frame index {frameIndex} exceeds the limit of {MaxFrameCount} frames.");
                            }

                            if (lastFrameIndex < 0 && frameIndex != 0)
                            {
                                throw new RecFormatException($"The first frame record is frame {frameIndex}, not 0.");
                            }

                            if (pendingLayout != null)
                            {
                                if (pendingLayout.FrameIndex != frameIndex)
                                {
                                    throw new RecFormatException(
                                        $"Layout for frame {pendingLayout.FrameIndex} is followed by frame {frameIndex}.");
                                }

                                state.Reset(
                                    pendingLayout.LayerCount,
                                    pendingLayout.SlotsPerLayer,
                                    pendingLayout.BlendShapeCount,
                                    pendingLayout.ExpressionIds.Count,
                                    pendingLayout.GazeChannelIds.Count);
                                records.Add(new RecFrameRecording.Record(
                                    LayoutRecordKind, pendingLayout.FrameIndex, pendingLayoutOffset, pendingLayoutLength, pendingLayout));
                                currentLayout = pendingLayout;
                                pendingLayout = null;
                                hasLayout = true;
                            }
                            else if (!hasLayout)
                            {
                                throw new RecFormatException("A frame record appears before any layout record.");
                            }

                            state.ApplyFrameRecord(payload, payloadOffset, strings);

                            // 前の Frame レコードからこのフレームの直前までは、前の要素数で展開される。
                            totalElements = AddFrameElements(totalElements, frameIndex - elementsFrom, elementsPerFrame);
                            elementsPerFrame = FrameElementCount(currentLayout, state.StateSourceCount);
                            elementsFrom = frameIndex;
                            if (totalElements > MaxTotalFrameElements)
                            {
                                throw new RecFormatException(TotalFrameElementsError(totalElements, frameIndex));
                            }

                            // 書かれなかったフレーム（変化なし）は直前の dt で進んでいる。
                            long skipped = frameIndex - lastFrameIndex - 1;
                            durationSeconds += skipped * (double)lastDeltaTime;
                            durationSeconds += deltaTime;
                            lastDeltaTime = deltaTime;
                            lastFrameIndex = frameIndex;
                            records.Add(new RecFrameRecording.Record(FrameRecordKind, frameIndex, payloadOffset, payloadLength, null));
                            recordCount++;
                            break;
                        }

                        case FooterRecordKind:
                        {
                            RequireSession(hasSession);
                            if (payloadLength != FooterPayloadSize)
                            {
                                throw new RecFormatException($"Footer length {payloadLength} is invalid.");
                            }

                            var reader = new RecByteReader(payload, payloadOffset);
                            footerFrameCount = reader.ReadInt64();
                            footerDurationSeconds = reader.ReadDouble();
                            wallClockSeconds = reader.ReadDouble();
                            uint footerRecordCount = reader.ReadUInt32();
                            if (footerFrameCount > MaxFrameCount)
                            {
                                throw new RecFormatException(
                                    $"Footer frame count {footerFrameCount} exceeds the limit of {MaxFrameCount} frames.");
                            }

                            if (footerFrameCount < lastFrameIndex + 1)
                            {
                                throw new RecFormatException(
                                    $"Footer frame count {footerFrameCount} is smaller than the recorded frames ({lastFrameIndex + 1}).");
                            }

                            if (footerRecordCount != recordCount)
                            {
                                throw new RecFormatException(
                                    $"Footer record count {footerRecordCount} does not match the records read ({recordCount}).");
                            }

                            if (pendingLayout != null)
                            {
                                throw new RecFormatException("A layout record is not followed by its frame record.");
                            }

                            if (payloadOffset + payloadLength != data.Length)
                            {
                                throw new RecFormatException("REC data has trailing bytes after the footer.");
                            }

                            hasFooter = true;
                            break;
                        }

                        default:
                            throw new RecFormatException($"Unknown REC record kind {kind}.");
                    }

                    position = payloadOffset + payloadLength;
                    if (hasFooter)
                    {
                        break;
                    }
                }
            }
            catch (RecFormatException ex)
            {
                error = $"REC data is corrupt at byte {position}: {ex.Message}";
                return false;
            }

            if (!hasSession)
            {
                error = "REC data has no session record.";
                return false;
            }

            long frameCount;
            if (hasFooter)
            {
                frameCount = footerFrameCount;
                durationSeconds = footerDurationSeconds;
            }
            else
            {
                truncated = true;
                frameCount = lastFrameIndex + 1;
            }

            totalElements = AddFrameElements(totalElements, frameCount - elementsFrom, elementsPerFrame);
            if (totalElements > MaxTotalFrameElements)
            {
                error = TotalFrameElementsError(totalElements, frameCount);
                return false;
            }

            recording = new RecFrameRecording(
                formatVersion,
                startedAtUnixMilliseconds,
                startOffsetSeconds,
                leftEyeBonePath,
                rightEyeBonePath,
                snapshot,
                frameCount,
                durationSeconds,
                wallClockSeconds,
                hasFooter,
                truncated,
                data,
                records.ToArray(),
                strings);
            return true;
        }

        // total + frames × elementsPerFrame（checked。溢れたら long.MaxValue にして上限で弾く）。
        private static long AddFrameElements(long total, long frames, long elementsPerFrame)
        {
            try
            {
                checked
                {
                    return total + (frames * elementsPerFrame);
                }
            }
            catch (OverflowException)
            {
                return long.MaxValue;
            }
        }

        private static string TotalFrameElementsError(long total, long frameCount)
        {
            return $"REC data would expand to {total} frame elements ({frameCount} frames), "
                + $"which exceeds the limit of {MaxTotalFrameElements}.";
        }

        /// <summary>
        /// 1 フレームを展開するときに書く要素の数の見積もり（状態入力源なし）。<see cref="FrameElementCount(RecFrameLayout, int)"/> を参照。
        /// </summary>
        public static long FrameElementCount(RecFrameLayout layout)
        {
            return FrameElementCount(layout, 0);
        }

        /// <summary>
        /// 1 フレームを展開するときに書く要素の数の見積もり: レイヤー + スロット + スロット × BlendShape + スロット × Expression
        /// + Expression + 目線のエントリ + 状態入力源 × (Expression + 1)（0 にはしない）。
        /// 状態入力源は Expression ごとの handled・適用度・active の写しを持つので、Expression が 0 でも 1 入力源 1 要素に数える。
        /// </summary>
        public static long FrameElementCount(RecFrameLayout layout, int stateSourceCount)
        {
            if (layout == null)
            {
                return 1;
            }

            checked
            {
                long slots = (long)layout.LayerCount * layout.SlotsPerLayer;
                long expressions = layout.ExpressionIds.Count;
                long elements = layout.LayerCount + slots + (slots * layout.BlendShapeCount) + (slots * expressions)
                    + expressions + layout.GazeChannelIds.Count
                    + ((long)stateSourceCount * (expressions + 1));
                return elements > 0 ? elements : 1;
            }
        }

        private static void RequireSession(bool hasSession)
        {
            if (!hasSession)
            {
                throw new RecFormatException("The first record must be the session record.");
            }
        }

        private static DownstreamConfigSnapshot ReadSession(
            ReadOnlySpan<byte> payload,
            int payloadOffset,
            RecStringTable strings,
            out double startOffsetSeconds,
            out string leftEyeBonePath,
            out string rightEyeBonePath)
        {
            var reader = new RecByteReader(payload, payloadOffset);
            startOffsetSeconds = reader.ReadDouble();
            leftEyeBonePath = reader.ReadString(strings);
            rightEyeBonePath = reader.ReadString(strings);

            // 配列を確保する前に、宣言された数が残りの本体に収まるか（1 要素の最小のバイト数で）と、確保の総量が上限以下かを確かめる
            // （細工したファイルで、本体の小さい Session から大きな配列を確保させない）。
            long estimatedBytes = 0;
            string[] blendShapeNames = ReadSessionStrings(ref reader, strings, ref estimatedBytes, "blend shape names");
            var baseValues = new float[ReadSessionCount(ref reader, 4, 4, ref estimatedBytes, "base values")];
            for (int i = 0; i < baseValues.Length; i++)
            {
                baseValues[i] = reader.ReadSingle();
            }

            // レイヤー: 名前（4 以上）+ 優先度（4）+ 排他モード（1）。
            var layers = new LayerConfigSnapshot[ReadSessionCount(ref reader, 9, SessionObjectBytes, ref estimatedBytes, "layers")];
            for (int i = 0; i < layers.Length; i++)
            {
                string name = reader.ReadString(strings);
                int priority = reader.ReadInt32();
                byte exclusionMode = reader.ReadByte();
                if (exclusionMode > (byte)ExclusionMode.Blend)
                {
                    throw new RecFormatException($"Exclusion mode {exclusionMode} is invalid.");
                }

                layers[i] = new LayerConfigSnapshot(name, priority, (ExclusionMode)exclusionMode);
            }

            // Expression: 記録があるか（1）。null の Expression はそれだけ。
            var expressions = new ExpressionConfigSnapshot[ReadSessionCount(ref reader, 1, SessionObjectBytes, ref estimatedBytes, "expressions")];
            for (int i = 0; i < expressions.Length; i++)
            {
                if (!reader.ReadBool())
                {
                    continue;
                }

                string id = reader.ReadString(strings);
                string layer = reader.ReadString(strings);
                var overrideMask = (LayerOverrideMask)reader.ReadInt32();
                string[] suppressed = ReadSessionStrings(ref reader, strings, ref estimatedBytes, "suppressed expression ids");
                expressions[i] = new ExpressionConfigSnapshot(id, layer, overrideMask, suppressed);
            }

            // 目線の channel: id（4 以上）+ 角度 4 つ（16）+ bias の数（4）。
            var gazeChannels = new GazeChannelConfigSnapshot[ReadSessionCount(ref reader, 24, SessionObjectBytes, ref estimatedBytes, "gaze channels")];
            for (int i = 0; i < gazeChannels.Length; i++)
            {
                string channelId = reader.ReadString(strings);
                float lookUp = reader.ReadSingle();
                float lookDown = reader.ReadSingle();
                float outerYaw = reader.ReadSingle();
                float innerYaw = reader.ReadSingle();
                // bias: Expression id（4 以上）+ 量（4）。
                var biases = new GazeBiasConfigSnapshot[ReadSessionCount(ref reader, 8, SessionObjectBytes, ref estimatedBytes, "gaze biases")];
                for (int b = 0; b < biases.Length; b++)
                {
                    string expressionId = reader.ReadString(strings);
                    float amount = reader.ReadSingle();
                    biases[b] = new GazeBiasConfigSnapshot(expressionId, amount);
                }

                gazeChannels[i] = new GazeChannelConfigSnapshot(channelId, lookUp, lookDown, outerYaw, innerYaw, biases);
            }

            if (reader.Remaining != 0)
            {
                throw new RecFormatException($"The session record has {reader.Remaining} trailing bytes.");
            }

            return new DownstreamConfigSnapshot(blendShapeNames, baseValues, layers, expressions, gazeChannels);
        }

        // Session の配列 1 要素が確保するメモリの見積もり（参照 + オブジェクト）。
        private const int SessionObjectBytes = 64;

        /// <summary>Session を読むのに確保する配列・オブジェクトの推定バイト数の上限（256 MiB）。</summary>
        public const long MaxSessionEstimatedBytes = 256L * 1024 * 1024;

        // Session の配列の要素数を読み、確保する前に、残りの本体に 1 要素 minimumBytesPerElement byte で収まるかと、
        // 確保の総量（checked）が MaxSessionEstimatedBytes 以下かを確かめる。
        private static int ReadSessionCount(
            ref RecByteReader reader, int minimumBytesPerElement, int bytesPerElementInMemory, ref long estimatedBytes, string what)
        {
            int count = reader.ReadCount(int.MaxValue);
            long minimumBytes = (long)count * minimumBytesPerElement;
            if (minimumBytes > reader.Remaining)
            {
                throw new RecFormatException(
                    $"{count} {what} do not fit the session record ({reader.Remaining} bytes left, at least {minimumBytesPerElement} bytes each).");
            }

            try
            {
                checked
                {
                    estimatedBytes += (long)count * bytesPerElementInMemory;
                }
            }
            catch (OverflowException)
            {
                estimatedBytes = long.MaxValue;
            }

            if (estimatedBytes > MaxSessionEstimatedBytes)
            {
                throw new RecFormatException(
                    $"The session record would need about {estimatedBytes / (1024 * 1024)} MiB to read "
                    + $"(limit {MaxSessionEstimatedBytes / (1024 * 1024)} MiB).");
            }

            return count;
        }

        // 文字列 1 つは長さ（int32、4 byte）以上。
        private static string[] ReadSessionStrings(ref RecByteReader reader, RecStringTable strings, ref long estimatedBytes, string what)
        {
            var values = new string[ReadSessionCount(ref reader, 4, 8, ref estimatedBytes, what)];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = reader.ReadString(strings);
            }

            return values;
        }

        private static RecFrameLayout ReadLayout(ReadOnlySpan<byte> payload, int payloadOffset, RecStringTable strings)
        {
            var reader = new RecByteReader(payload, payloadOffset);
            long frameIndex = reader.ReadInt64();
            int layerCount = reader.ReadCount(ushort.MaxValue);
            int slotsPerLayer = reader.ReadCount(ushort.MaxValue);
            int blendShapeCount = reader.ReadCount(payload.Length * 8 + ushort.MaxValue);
            if ((long)layerCount * slotsPerLayer > ushort.MaxValue)
            {
                throw new RecFormatException($"Slot count {layerCount}x{slotsPerLayer} is too large.");
            }

            int expressionCount = reader.ReadCount(ushort.MaxValue);
            ValidateLayoutSize(layerCount, slotsPerLayer, blendShapeCount, expressionCount);
            var expressionIds = new string[expressionCount];
            for (int i = 0; i < expressionIds.Length; i++)
            {
                expressionIds[i] = reader.ReadString(strings);
            }

            int gazeCount = reader.ReadCount(payload.Length);
            var gazeChannelIds = new string[gazeCount];
            var gazeIsLeftEye = new bool[gazeCount];
            for (int i = 0; i < gazeCount; i++)
            {
                gazeChannelIds[i] = reader.ReadString(strings);
                gazeIsLeftEye[i] = reader.ReadBool();
            }

            if (reader.Remaining != 0)
            {
                throw new RecFormatException($"The layout record has {reader.Remaining} trailing bytes.");
            }

            return new RecFrameLayout(frameIndex, layerCount, slotsPerLayer, blendShapeCount, expressionIds, gazeChannelIds, gazeIsLeftEye);
        }

        /// <summary>
        /// Layout の寸法から、読み込み側が確保する配列の大きさを確保の前に見積もり、上限を超えれば拒否する（細工したファイルで
        /// 数 GB を確保させない）。各寸法の上限だけでは、掛け合わせた大きさ（例: 32768 スロット × 65535 BlendShape）を防げない。
        /// </summary>
        internal static void ValidateLayoutSize(int layerCount, int slotsPerLayer, int blendShapeCount, int expressionCount)
        {
            long slotValueElements;
            long slotExpressionElements;
            long estimatedBytes;
            try
            {
                checked
                {
                    long slots = (long)layerCount * slotsPerLayer;
                    slotValueElements = slots * blendShapeCount;
                    slotExpressionElements = slots * expressionCount;
                    estimatedBytes = LayoutAllocationCopies
                        * ((slotValueElements * BytesPerSlotValueElement) + (slotExpressionElements * BytesPerSlotExpressionElement));
                }
            }
            catch (OverflowException)
            {
                throw new RecFormatException(
                    $"Layout {layerCount}x{slotsPerLayer} slots x {blendShapeCount} blend shapes x {expressionCount} expressions is too large.");
            }

            if (slotValueElements > MaxLayoutArrayElements
                || slotExpressionElements > MaxLayoutArrayElements
                || estimatedBytes > MaxLayoutEstimatedBytes)
            {
                throw new RecFormatException(
                    $"Layout {layerCount}x{slotsPerLayer} slots x {blendShapeCount} blend shapes x {expressionCount} expressions "
                    + $"would need about {estimatedBytes / (1024 * 1024)} MiB to read (limit {MaxLayoutEstimatedBytes / (1024 * 1024)} MiB, "
                    + $"{MaxLayoutArrayElements} elements per array).");
            }
        }

        // Layout の大きさの上限。実用の構成（10 レイヤー × 8 入力源 × 2,000 BlendShape × 512 表情）は
        // 配列 1 本あたり 16 万要素・見積もり 4 MiB 程度なので、桁違いの余裕を持たせつつ、細工したファイルで
        // Editor / 実行プロセスを OOM にさせない値にする。
        /// <summary>スロット × BlendShape、スロット × Expression の配列 1 本の要素数の上限。</summary>
        public const long MaxLayoutArrayElements = 1L << 24;

        /// <summary>1 つの Layout を読むのに確保する配列の推定バイト数の上限（256 MiB）。</summary>
        public const long MaxLayoutEstimatedBytes = 256L * 1024 * 1024;

        /// <summary>
        /// 読み込んだ録画を先頭から展開するときの総量（各フレームの 1 フレームあたりの要素数の合計。<see cref="FrameElementCount"/>）の上限（2^36）。
        /// </summary>
        /// <remarks>
        /// 再生・書き出しは、書かれなかったフレームも 1 つずつ展開し、そのたびに Layout の配列をすべて書く（<c>RecFrameCursor.MoveNext</c>）。
        /// 寸法とフレーム数をそれぞれ制限しても、掛け合わせると約 1.36 兆回（65,535 レイヤー × 最大フレーム数）になるので、積も制限する。
        /// 1 フレームの要素数は Layout の寸法に加え、そのフレームの状態入力源 × (Expression + 1) を含む（状態入力源の数は Frame レコードで変わるので、
        /// Frame レコードごとに数え直し、書かれなかったフレームは直前の数で数える）。
        /// 2^36（約 687 億）は、最大の長さ（24 時間 × 120 fps）で 1 フレーム約 6,600 要素（例: 3 レイヤー × 4 入力源 × 500 BlendShape と
        /// 40 表情で 6,535 要素。状態入力源 1 つにつき 41 要素増える）、1 時間 × 60 fps なら約 31 万要素まで読める。
        /// 上限ちょうどの展開でも単純な書き込みの繰り返しで、デスクトップで数分程度に収まる。
        /// </remarks>
        public const long MaxTotalFrameElements = 1L << 36;

        // 推定に使う、要素 1 つあたりのバイト数と、同じ大きさの配列を持つ箇所の数。
        // スロット × BlendShape: 値 float・mask bool・coverage float。スロット × Expression: handled bool・適用度 float × 2・active int。
        // 復元の状態（RecFrameState）と再生のフレーム（SourceOutputFrame）が同じ大きさを持つので 2 倍。
        private const long BytesPerSlotValueElement = 4 + 1 + 4;
        private const long BytesPerSlotExpressionElement = 1 + 4 + 4 + 4;
        private const long LayoutAllocationCopies = 2;

        private static void WriteStrings(RecByteWriter writer, IReadOnlyList<string> values)
        {
            int count = values?.Count ?? 0;
            writer.WriteInt32(count);
            for (int i = 0; i < count; i++)
            {
                writer.WriteString(values[i]);
            }
        }

        private static string[] ReadStrings(ref RecByteReader reader, RecStringTable strings, int maxCount)
        {
            var values = new string[reader.ReadCount(maxCount)];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = reader.ReadString(strings);
            }

            return values;
        }
    }
}
