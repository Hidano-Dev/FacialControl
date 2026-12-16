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

        /// <summary>1 本の録画のフレーム数の上限（<see cref="RecFrameLimits.MaxFrameCount"/>）。</summary>
        public const long MaxFrameCount = RecFrameLimits.MaxFrameCount;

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
            return TryRead(source, out recording, out error, RecFrameLimits.MaxReadRetainedBytes);
        }

        /// <summary>
        /// <see cref="TryRead(ReadOnlySpan{byte}, out RecFrameRecording, out string)"/> と同じ。読み終えた後も持ち続ける量
        /// （<see cref="RecReadBudget"/>）の上限を <paramref name="maxRetainedBytes"/> にする（テストやメモリの少ない環境向け）。
        /// </summary>
        public static bool TryRead(ReadOnlySpan<byte> source, out RecFrameRecording recording, out string error, long maxRetainedBytes)
        {
            recording = null;
            error = null;
            if (maxRetainedBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxRetainedBytes));
            }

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
            // 読み終えた後も持ち続けるもの（レコードの一覧・Layout・Session・文字列の表）は、持つ前にこの見積もりで数える。
            var budget = new RecReadBudget(maxRetainedBytes);
            var strings = new RecStringTable(budget);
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
                                out leftEyeBonePath, out rightEyeBonePath, out long sessionBytes);
                            budget.Add(1, sessionBytes, "session");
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

                            // Layout はレコードの一覧が持ち続ける（Expression id と目線の配列）。
                            budget.Add(
                                1,
                                BytesPerRetainedLayout
                                    + ((long)(pendingLayout.ExpressionIds.Count + pendingLayout.GazeChannelIds.Count) * BytesPerRetainedLayoutEntry),
                                "layout records");

                            pendingLayoutOffset = payloadOffset;
                            pendingLayoutLength = payloadLength;
                            recordCount++;
                            break;

                        case FrameRecordKind:
                        {
                            RequireSession(hasSession);
                            RecFrameState.ReadFrameHeader(payload, out long frameIndex, out float deltaTime);

                            // dt は有限の 0 以上（時刻は非減少。NaN や無限大の dt は録画の長さと Timeline の Clip を壊す）。
                            if (float.IsNaN(deltaTime) || float.IsInfinity(deltaTime) || deltaTime < 0f)
                            {
                                throw new RecFormatException($"Frame {frameIndex} has an invalid delta time {deltaTime}.");
                            }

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

                                budget.Add(1, BytesPerRecordEntry, "record index");

                                // Layout が変わるたびに作り直す配列も、作り直す前に読み込み全体の上限へ数える。
                                // 復元の状態は容量を使い回すので広げる分だけ、再生のフレーム（RecFrameCursor の SourceOutputFrame）は
                                // Layout ごとに作り直すので 1 組分を数える（寸法が交互に変わる Layout で確保を繰り返させない）。
                                budget.Add(
                                    1,
                                    state.EstimateResetAllocationBytes(
                                        pendingLayout.LayerCount,
                                        pendingLayout.SlotsPerLayer,
                                        pendingLayout.BlendShapeCount,
                                        pendingLayout.ExpressionIds.Count,
                                        pendingLayout.GazeChannelIds.Count)
                                    + EstimatePlaybackFrameBytes(pendingLayout),
                                    "arrays rebuilt at layout changes");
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
                            // Export はフレームごとに Session の全レイヤーの合成への参加（32 レイヤーで 1 要素）も書く。
                            totalElements = AddFrameElements(totalElements, frameIndex - elementsFrom, elementsPerFrame);
                            elementsPerFrame = FrameElementCount(currentLayout, state.StateSourceCount)
                                + ParticipationWords(snapshot.Layers.Count);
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
                            budget.Add(1, BytesPerRecordEntry, "record index");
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

            // 長さ（開始オフセット + dt の和、または Footer の長さ）は Timeline の Clip の長さになる。有限で上限以下か確かめる。
            double resolvedOffset = double.IsNaN(startOffsetSeconds) || double.IsInfinity(startOffsetSeconds) || startOffsetSeconds < 0d
                ? 0d
                : startOffsetSeconds;
            if (!RecFrameLimits.IsValidDuration(durationSeconds) || !RecFrameLimits.IsValidDuration(resolvedOffset + durationSeconds))
            {
                error = $"REC data has an invalid length ({durationSeconds} seconds after a start offset of {resolvedOffset} seconds). "
                    + $"The limit is {RecFrameLimits.MaxDurationSeconds} seconds.";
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
            return RecFrameLimits.SaturatingAdd(total, frames, elementsPerFrame);
        }

        /// <summary>レイヤーの合成への参加を 32 レイヤーごとに 1 要素で書いたときの要素数。</summary>
        public static int ParticipationWords(int layerCount)
        {
            return (int)(((long)layerCount + 31) >> 5);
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
            out string rightEyeBonePath,
            out long estimatedBytesOut)
        {
            var reader = new RecByteReader(payload, payloadOffset);
            startOffsetSeconds = reader.ReadDouble();
            leftEyeBonePath = reader.ReadInternedString(strings);
            rightEyeBonePath = reader.ReadInternedString(strings);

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
                string name = reader.ReadInternedString(strings);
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

                string id = reader.ReadInternedString(strings);
                string layer = reader.ReadInternedString(strings);
                var overrideMask = (LayerOverrideMask)reader.ReadInt32();
                string[] suppressed = ReadSessionStrings(ref reader, strings, ref estimatedBytes, "suppressed expression ids");
                expressions[i] = new ExpressionConfigSnapshot(id, layer, overrideMask, suppressed);
            }

            // 目線の channel: id（4 以上）+ 角度 4 つ（16）+ bias の数（4）。
            var gazeChannels = new GazeChannelConfigSnapshot[ReadSessionCount(ref reader, 24, SessionObjectBytes, ref estimatedBytes, "gaze channels")];
            for (int i = 0; i < gazeChannels.Length; i++)
            {
                string channelId = reader.ReadInternedString(strings);
                float lookUp = reader.ReadSingle();
                float lookDown = reader.ReadSingle();
                float outerYaw = reader.ReadSingle();
                float innerYaw = reader.ReadSingle();
                // bias: Expression id（4 以上）+ 量（4）。
                var biases = new GazeBiasConfigSnapshot[ReadSessionCount(ref reader, 8, SessionObjectBytes, ref estimatedBytes, "gaze biases")];
                for (int b = 0; b < biases.Length; b++)
                {
                    string expressionId = reader.ReadInternedString(strings);
                    float amount = reader.ReadSingle();
                    biases[b] = new GazeBiasConfigSnapshot(expressionId, amount);
                }

                gazeChannels[i] = new GazeChannelConfigSnapshot(channelId, lookUp, lookDown, outerYaw, innerYaw, biases);
            }

            if (reader.Remaining != 0)
            {
                throw new RecFormatException($"The session record has {reader.Remaining} trailing bytes.");
            }

            estimatedBytesOut = estimatedBytes;
            return new DownstreamConfigSnapshot(blendShapeNames, baseValues, layers, expressions, gazeChannels);
        }

        // Session の配列 1 要素が確保するメモリの見積もり（参照 + オブジェクト）。
        private const int SessionObjectBytes = 64;

        /// <summary>Session を読むのに確保する推定バイト数の上限（<see cref="RecFrameLimits.MaxSessionEstimatedBytes"/>）。</summary>
        public const long MaxSessionEstimatedBytes = RecFrameLimits.MaxSessionEstimatedBytes;

        // Session の配列の要素数を読み、確保する前に、残りの本体に 1 要素 minimumBytesPerElement byte で収まるかと、
        // 確保の総量（checked）が MaxSessionEstimatedBytes 以下かを確かめる。
        private static int ReadSessionCount(
            ref RecByteReader reader, int minimumBytesPerElement, int bytesPerElementInMemory, ref long estimatedBytes, string what)
        {
            int count = reader.ReadCount(int.MaxValue);
            RecFrameLimits.RequireFitsPayload(count, minimumBytesPerElement, reader.Remaining, what, "session");
            RecFrameLimits.AddEstimatedBytes(ref estimatedBytes, count, bytesPerElementInMemory, MaxSessionEstimatedBytes, "session");
            return count;
        }

        // 文字列 1 つは長さ（int32、4 byte）以上。
        private static string[] ReadSessionStrings(ref RecByteReader reader, RecStringTable strings, ref long estimatedBytes, string what)
        {
            var values = new string[ReadSessionCount(ref reader, 4, 8, ref estimatedBytes, what)];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = reader.ReadInternedString(strings);
            }

            return values;
        }

        private static RecFrameLayout ReadLayout(ReadOnlySpan<byte> payload, int payloadOffset, RecStringTable strings)
        {
            var reader = new RecByteReader(payload, payloadOffset);
            long frameIndex = reader.ReadInt64();
            int layerCount = reader.ReadCount(ushort.MaxValue);
            int slotsPerLayer = reader.ReadCount(ushort.MaxValue);
            // BlendShape 数は本体の長さ × 8 + 65,535 まで（溢れないよう long で計算し、配列 1 本の上限でも抑える）。
            int blendShapeCount = reader.ReadCount(
                (int)Math.Min(RecFrameLimits.MaxLayoutArrayElements, ((long)payload.Length * 8) + ushort.MaxValue));
            if ((long)layerCount * slotsPerLayer > ushort.MaxValue)
            {
                throw new RecFormatException($"Slot count {layerCount}x{slotsPerLayer} is too large.");
            }

            int expressionCount = reader.ReadCount(ushort.MaxValue);

            // Expression id は 1 つ最小 4 byte（文字列の長さ）。宣言された数で配列を確保する前に、残りの本体に収まるか確かめる。
            RecFrameLimits.RequireFitsPayload(expressionCount, 4, reader.Remaining, "expression ids", "layout");
            long estimatedBytes = EstimateLayoutBytes(layerCount, slotsPerLayer, blendShapeCount, expressionCount);
            var expressionIds = new string[expressionCount];
            for (int i = 0; i < expressionIds.Length; i++)
            {
                expressionIds[i] = reader.ReadInternedString(strings);
            }

            // 目線のエントリは 1 つ最小 5 byte（channel id の長さ 4 + 左目か 1）。確保の前に本体の長さと見積もりの総量で確かめる。
            int gazeCount = reader.ReadCount(int.MaxValue);
            RecFrameLimits.RequireFitsPayload(gazeCount, 5, reader.Remaining, "gaze entries", "layout");
            RecFrameLimits.AddEstimatedBytes(
                ref estimatedBytes,
                gazeCount,
                (LayoutAllocationCopies * BytesPerGazeEntry) + BytesPerLayoutRecordEntry,
                RecFrameLimits.MaxLayoutEstimatedBytes,
                "layout");
            var gazeChannelIds = new string[gazeCount];
            var gazeIsLeftEye = new bool[gazeCount];
            for (int i = 0; i < gazeCount; i++)
            {
                gazeChannelIds[i] = reader.ReadInternedString(strings);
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
        /// <returns>寸法（目線を除く）から見積もった確保のバイト数。</returns>
        internal static long EstimateLayoutBytes(int layerCount, int slotsPerLayer, int blendShapeCount, int expressionCount)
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
                        * ((slotValueElements * BytesPerSlotValueElement) + (slotExpressionElements * BytesPerSlotExpressionElement)
                            + (slots * BytesPerSlot) + (layerCount * BytesPerLayer) + (expressionCount * BytesPerExpression))
                        + (expressionCount * BytesPerLayoutRecordEntry);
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

            return estimatedBytes;
        }

        /// <summary>
        /// 再生のフレーム（<see cref="SourceOutputFrame"/>）が 1 つの Layout で確保する推定バイト数（<see cref="EstimateLayoutBytes"/> の 1 組分と目線）。
        /// 寸法は <see cref="ReadLayout"/> で上限を確かめ済みなので溢れない。
        /// </summary>
        private static long EstimatePlaybackFrameBytes(RecFrameLayout layout)
        {
            long slots = (long)layout.LayerCount * layout.SlotsPerLayer;
            long expressions = layout.ExpressionIds.Count;
            return (slots * layout.BlendShapeCount * BytesPerSlotValueElement)
                + (slots * expressions * BytesPerSlotExpressionElement)
                + (slots * BytesPerSlot)
                + ((long)layout.LayerCount * BytesPerLayer)
                + (expressions * BytesPerExpression)
                + ((long)layout.GazeChannelIds.Count * BytesPerGazeEntry);
        }

        /// <summary>配列 1 本の要素数の上限（<see cref="RecFrameLimits.MaxLayoutArrayElements"/>）。</summary>
        public const long MaxLayoutArrayElements = RecFrameLimits.MaxLayoutArrayElements;

        /// <summary>1 つの Layout を読むのに確保する推定バイト数の上限（<see cref="RecFrameLimits.MaxLayoutEstimatedBytes"/>）。</summary>
        public const long MaxLayoutEstimatedBytes = RecFrameLimits.MaxLayoutEstimatedBytes;

        /// <summary>展開の総量の上限（<see cref="RecFrameLimits.MaxTotalFrameElements"/>）。</summary>
        public const long MaxTotalFrameElements = RecFrameLimits.MaxTotalFrameElements;

        // 推定に使う、要素 1 つあたりのバイト数と、同じ大きさの配列を持つ箇所の数。
        // スロット × BlendShape: 値 float・mask bool・coverage float。スロット × Expression: handled bool・適用度 float × 2・active int。
        // スロット: 記録・id・種別・有効・補間率の有無・適用度の有無・active の数（参照と値で 32 byte）。
        // 目線のエントリ: 記録・有効・x・y と channel id・左目か（32 byte）。Expression: id の参照・系1 のハンドル（16 byte）。
        // 復元の状態（RecFrameState）と再生のフレーム（SourceOutputFrame）が同じ大きさを持つので 2 倍。
        private const long BytesPerSlotValueElement = 4 + 1 + 4;
        private const long BytesPerSlotExpressionElement = 1 + 4 + 4 + 4;
        private const long BytesPerSlot = 32;
        private const long BytesPerGazeEntry = 32;
        private const long BytesPerExpression = 16;
        private const long BytesPerLayer = 8;
        private const long LayoutAllocationCopies = 2;

        // Layout のレコード自身が持つ配列（Expression id・目線の id と左右。RecFrameLayout が写しを持つので 2 倍）。
        private const long BytesPerLayoutRecordEntry = 2 * 9;

        // 読み終えた後も持ち続ける量（RecReadBudget）の見積もり。
        // レコードの一覧の項目 1 つ: Record（種別・フレーム番号・位置・長さ・Layout の参照で 32 byte）と、List の伸び代・最終の配列への写し。
        private const long BytesPerRecordEntry = 64;

        // 持ち続ける Layout 1 つ: オブジェクトと配列のヘッダ（64 byte）+ Expression id・目線のエントリ 1 つ（参照と左右と写しで 18 byte）。
        private const long BytesPerRetainedLayout = 64;
        private const long BytesPerRetainedLayoutEntry = BytesPerLayoutRecordEntry;

        private static void WriteStrings(RecByteWriter writer, IReadOnlyList<string> values)
        {
            int count = values?.Count ?? 0;
            writer.WriteInt32(count);
            for (int i = 0; i < count; i++)
            {
                writer.WriteString(values[i]);
            }
        }
    }
}
