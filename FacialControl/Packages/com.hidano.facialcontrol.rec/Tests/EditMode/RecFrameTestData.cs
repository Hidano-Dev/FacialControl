using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Services;

namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    /// <summary>
    /// <c>.fcrec</c> v2（HID-581）のテスト用に、入力源ごとの出力のフレームを組み立て・比較・ファイル化する。
    /// </summary>
    internal static class RecFrameTestData
    {
        public static readonly string[] ExpressionIds = { "smile", "angry", "blink", "目閉じ" };

        public static SourceOutputFrame CreateFrame(int layerCount = 2, int slotsPerLayer = 3, int blendShapeCount = 5, int gazeCount = 2)
        {
            var frame = new SourceOutputFrame(layerCount, slotsPerLayer, blendShapeCount, ExpressionIds);
            var channelIds = new string[gazeCount];
            var isLeft = new bool[gazeCount];
            for (int i = 0; i < gazeCount; i++)
            {
                channelIds[i] = "gaze";
                isLeft[i] = i % 2 == 0;
            }

            frame.SetGazeLayout(channelIds, isLeft);
            frame.EnsureStateSourceCapacity(2);
            return frame;
        }

        public static DownstreamConfigSnapshot CreateSnapshot()
        {
            return new DownstreamConfigSnapshot(
                new[] { "jawOpen", "mouthSmile", "eyeBlink_L", "eyeBlink_R", "あ" },
                new[] { 0f, 0.1f, 0f, 0f, 0.5f },
                new[]
                {
                    new LayerConfigSnapshot("emotion", 0, ExclusionMode.LastWins),
                    new LayerConfigSnapshot("eye", 2, ExclusionMode.Blend),
                },
                new[]
                {
                    new ExpressionConfigSnapshot("smile", "emotion", LayerOverrideMask.Bit1, new[] { "blink" }),
                    new ExpressionConfigSnapshot("angry", "emotion", LayerOverrideMask.None, null),
                    new ExpressionConfigSnapshot("blink", "eye", LayerOverrideMask.None, null),
                    new ExpressionConfigSnapshot("目閉じ", "eye", LayerOverrideMask.Bit0 | LayerOverrideMask.Bit1, new[] { "smile", "angry" }),
                },
                new[]
                {
                    new GazeChannelConfigSnapshot("gaze", 15f, 12f, 30f, 25f,
                        new[] { new GazeBiasConfigSnapshot("smile", 0.2f) }),
                });
        }

        /// <summary>
        /// <paramref name="seed"/> で決まる内容をフレームに入れる（記録点が埋めるのと同じ範囲の全成分）。
        /// <paramref name="variation"/> を 0 にすると内容は seed だけで決まり、同じ seed なら毎回同じになる。
        /// </summary>
        public static void Fill(SourceOutputFrame frame, long frameIndex, float deltaTime, int seed)
        {
            frame.BeginRestoredFrame(frameIndex, deltaTime);
            var random = new Random(seed);
            int bs = frame.BlendShapeCount;
            int e = frame.ExpressionCount;
            var values = new float[bs];
            var mask = new bool[bs];
            var coverage = new float[bs];
            var handled = new bool[e];
            var weights = new float[e];
            var suppressed = new float[e];

            for (int l = 0; l < frame.LayerCount; l++)
            {
                frame.SetLayerState(l, (float)random.NextDouble(), random.Next(2) == 0);
                for (int s = 0; s < frame.SlotsPerLayer; s++)
                {
                    if (random.Next(4) == 0)
                    {
                        continue;
                    }

                    for (int k = 0; k < bs; k++)
                    {
                        values[k] = (float)random.NextDouble();
                        mask[k] = random.Next(3) != 0;
                        coverage[k] = (float)random.NextDouble();
                    }

                    // 比べる単位がビットであることを確かめるため、-0 と NaN の payload を混ぜる。
                    if (bs > 1 && random.Next(5) == 0)
                    {
                        values[0] = -0f;
                        values[1] = BitConverter.Int32BitsToSingle(unchecked((int)0x7FC0_0123));
                    }

                    bool provides = random.Next(2) == 0;
                    if (!provides)
                    {
                        Array.Clear(coverage, 0, bs);
                    }

                    string id = random.Next(6) == 0 ? "user:custom" : (s == 0 ? "expression" : "input" + s);
                    var type = random.Next(2) == 0 ? InputSourceType.ExpressionTrigger : InputSourceType.ValueProvider;
                    frame.RestoreSlot(l, s, id, type, random.Next(5) != 0, values, mask, provides, coverage);

                    bool hasWeights = random.Next(2) == 0;
                    for (int h = 0; h < e; h++)
                    {
                        handled[h] = random.Next(2) == 0;
                        weights[h] = handled[h] ? (float)random.NextDouble() : 0f;
                        suppressed[h] = handled[h] ? weights[h] * 0.5f : 0f;
                    }

                    frame.RestoreSlotExpressionWeights(l, s, hasWeights, handled, weights, suppressed);
                    frame.RestoreSlotActiveExpressions(l, s, RandomHandles(random, e));
                }
            }

            frame.RestoreSystem1Activated(RandomHandles(random, e));
            int stateCount = random.Next(frame.StateSourceCapacity + 1);
            for (int i = 0; i < stateCount; i++)
            {
                for (int h = 0; h < e; h++)
                {
                    handled[h] = random.Next(2) == 0;
                    weights[h] = handled[h] ? (float)random.NextDouble() : 0f;
                }

                frame.RestoreStateSource(i, handled, weights, RandomHandles(random, e));
            }

            frame.SetStateSourceCount(stateCount);
            for (int i = 0; i < frame.GazeCount; i++)
            {
                if (random.Next(3) != 0)
                {
                    bool valid = random.Next(4) != 0;
                    frame.CaptureGaze(i, valid, (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
                }
            }
        }

        /// <summary>フレームの記録された内容を、float はビットのまま文字列にする（比べる用）。</summary>
        public static string Dump(SourceOutputFrame frame)
        {
            var sb = new StringBuilder();
            sb.Append("frame ").Append(frame.FrameIndex).Append(" dt ").Append(Bits(frame.DeltaTime)).AppendLine();
            for (int l = 0; l < frame.LayerCount; l++)
            {
                sb.Append("layer ").Append(l).Append(' ').Append(Bits(frame.GetLayerWeight(l))).Append(' ')
                    .Append(frame.GetLayerParticipates(l)).AppendLine();
                for (int s = 0; s < frame.SlotsPerLayer; s++)
                {
                    if (!frame.IsSlotPresent(l, s))
                    {
                        continue;
                    }

                    sb.Append(" slot ").Append(l).Append(',').Append(s).Append(' ').Append(frame.GetSlotId(l, s))
                        .Append(' ').Append(frame.GetSlotType(l, s)).Append(" valid=").Append(frame.IsSlotValid(l, s));
                    sb.Append(" values=");
                    foreach (float v in frame.GetSlotValues(l, s)) sb.Append(Bits(v)).Append(',');
                    sb.Append(" mask=");
                    foreach (bool m in frame.GetSlotContributeMask(l, s)) sb.Append(m ? '1' : '0');
                    sb.Append(" cov=").Append(frame.SlotProvidesCoverage(l, s)).Append(':');
                    foreach (float c in frame.GetSlotCoverage(l, s)) sb.Append(Bits(c)).Append(',');
                    sb.Append(" weights=").Append(frame.SlotHasExpressionWeights(l, s)).Append(':');
                    for (int h = 0; h < frame.ExpressionCount; h++)
                    {
                        if (frame.TryGetSlotExpressionWeight(l, s, h, out float w))
                        {
                            frame.TryGetSlotSuppressedExpressionWeight(l, s, h, out float sw);
                            sb.Append(h).Append('=').Append(Bits(w)).Append('/').Append(Bits(sw)).Append(',');
                        }
                    }

                    sb.Append(" active=");
                    for (int i = 0; i < frame.GetSlotActiveExpressionCount(l, s); i++)
                    {
                        sb.Append(frame.GetSlotActiveExpressionHandle(l, s, i)).Append(',');
                    }

                    sb.AppendLine();
                }
            }

            sb.Append("system1=");
            for (int i = 0; i < frame.System1ActivatedCount; i++) sb.Append(frame.GetSystem1ActivatedHandle(i)).Append(',');
            sb.AppendLine();
            for (int i = 0; i < frame.StateSourceCount; i++)
            {
                sb.Append("state ").Append(i).Append(' ');
                for (int h = 0; h < frame.ExpressionCount; h++)
                {
                    if (frame.TryGetStateSourceExpressionWeight(i, h, out float w))
                    {
                        sb.Append(h).Append('=').Append(Bits(w)).Append(',');
                    }
                }

                sb.Append(" active=");
                for (int j = 0; j < frame.GetStateSourceActiveExpressionCount(i); j++)
                {
                    sb.Append(frame.GetStateSourceActiveExpressionHandle(i, j)).Append(',');
                }

                sb.AppendLine();
            }

            for (int i = 0; i < frame.GazeCount; i++)
            {
                sb.Append("gaze ").Append(i).Append(' ').Append(frame.GetGazeChannelId(i)).Append(' ').Append(frame.IsGazeLeftEye(i));
                if (frame.IsGazePresent(i))
                {
                    sb.Append(" valid=").Append(frame.IsGazeValid(i)).Append(' ').Append(Bits(frame.GetGazeX(i)))
                        .Append(' ').Append(Bits(frame.GetGazeY(i)));
                }

                sb.AppendLine();
            }

            return sb.ToString();
        }

        /// <summary>
        /// フレーム列を <see cref="RecFrameEncoder"/> で組み立て、Header・Session・Footer を付けた <c>.fcrec</c> v2 のバイト列にする。
        /// </summary>
        public static byte[] BuildFile(IEnumerable<SourceOutputFrame> frames, bool withFooter = true, double startOffsetSeconds = 0d)
        {
            var output = new List<byte>();
            var header = new byte[RecFrameFormat.HeaderSize];
            RecFrameFormat.WriteHeader(header, 1234L);
            output.AddRange(header);

            var session = new RecByteWriter();
            RecFrameFormat.WriteSessionRecord(session, CreateSnapshot(), startOffsetSeconds, "Armature/Head/LeftEye", null);
            output.AddRange(session.WrittenSpan.ToArray());
            uint recordCount = 1;

            var encoder = new RecFrameEncoder();
            long frameCount = 0;
            double duration = 0d;
            foreach (SourceOutputFrame frame in frames)
            {
                ReadOnlySpan<byte> records = encoder.Encode(frame, out int count);
                output.AddRange(records.ToArray());
                recordCount += (uint)count;
                frameCount = frame.FrameIndex + 1;
                duration += frame.DeltaTime;
            }

            if (withFooter)
            {
                var footer = new byte[RecFrameFormat.FooterRecordSize];
                RecFrameFormat.WriteFooterRecord(footer, frameCount, duration, 9.5d, recordCount);
                output.AddRange(footer);
            }

            return output.ToArray();
        }

        private static int[] RandomHandles(Random random, int expressionCount)
        {
            int count = random.Next(expressionCount + 1);
            var handles = new int[count];
            for (int i = 0; i < count; i++)
            {
                handles[i] = random.Next(expressionCount);
            }

            return handles;
        }

        private static string Bits(float value)
        {
            return BitConverter.SingleToInt32Bits(value).ToString("X8", CultureInfo.InvariantCulture);
        }
    }
}
