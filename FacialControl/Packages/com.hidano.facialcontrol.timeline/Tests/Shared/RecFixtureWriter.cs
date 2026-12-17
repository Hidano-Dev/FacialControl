using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>
    /// REC Export の入力になる <c>.fcrec</c> v2（入力源ごとの出力。HID-581）を組み立てて書き出すテスト用ヘルパー（EditMode / PlayMode 共用）。
    /// </summary>
    /// <remarks>
    /// <para>フレームは <see cref="Recording.FrameDeltaSeconds"/>（既定 1/64 秒。2 進で割り切れるので時刻に誤差が出ない）の等間隔。
    /// レイヤーは <see cref="Layers"/> の 3 つ（e2e の Profile と同じ名前）で、各レイヤー 2 スロット。</para>
    /// <para>既定の記録は次のとおり（いずれも <see cref="Recording.FirstSampleSeconds"/> から記録の終わりまで）:</para>
    /// <list type="bullet">
    /// <item>analog expression の出力 — emotion レイヤーのスロット <see cref="AnalogSlotId"/>（Squint = <see cref="Recording.AnalogValue"/>）。</item>
    /// <item>目線 — channel <see cref="GazeChannelId"/> の左右（同じ xy）。</item>
    /// </list>
    /// <para>任意で、表情トリガーの出力（<see cref="TriggerSourceId"/>）・値提供型（<see cref="ValueProviderSourceId"/>）・
    /// レイヤー weight（<see cref="LayerWeightLayer"/>）を足す。</para>
    /// </remarks>
    public static class RecFixtureWriter
    {
        public const string TriggerSourceId = "osc:trigger";

        /// <summary>analog expression（Fake binding の <c>{slug}:analog</c>）のスロットの id。</summary>
        public const string AnalogSlotId = "osc:analog";

        /// <summary>目線の channel id（Profile の既定チャネル）。</summary>
        public const string GazeChannelId = "gaze";

        /// <summary>Fake binding（slug <c>osc</c>）が gaze を宣言したときの目線の入力源 id。</summary>
        public const string GazeSourceId = "osc:gaze";

        public const string TriggerExpressionId = "smile";

        private const long StartedAtUnixMilliseconds = 123L;

        /// <summary>記録のレイヤー（index = 記録のレイヤー index。e2e の Profile と同じ名前）。</summary>
        public static readonly string[] Layers = { "emotion", "overlay", "face" };

        public const int EmotionLayerIndex = 0;
        public const int FaceLayerIndex = 2;

        /// <summary>既定の BlendShape 名（e2e のメッシュと同じ並び）。</summary>
        public static readonly string[] DefaultBlendShapeNames = { "Smile", "Squint", "Blink", "JawOpen", "EyeWide" };

        public const int SmileIndex = 0;
        public const int SquintIndex = 1;

        /// <summary>記録の内容。</summary>
        public sealed class Recording
        {
            /// <summary>1 フレームの dt（秒）。</summary>
            public float FrameDeltaSeconds { get; set; } = 1f / 64f;

            public double DurationSeconds { get; set; } = 2.0d;

            /// <summary>analog expression の出力と目線を記録し始める時刻。</summary>
            public double FirstSampleSeconds { get; set; } = 0.1d;

            /// <summary>analog expression のスロット（<see cref="AnalogSlotId"/>）を含めるか。</summary>
            public bool IncludeAnalogSlot { get; set; } = true;

            /// <summary>analog expression の出力（Squint の値）。</summary>
            public float AnalogValue { get; set; } = 0.5f;

            /// <summary>目線を含めるか。</summary>
            public bool IncludeGaze { get; set; } = true;

            public float GazeX { get; set; } = 0.5f;

            public float GazeY { get; set; } = 0.25f;

            /// <summary>右目だけ違う xy にする（null なら左右同じ）。</summary>
            public (float X, float Y)? RightGazeOverride { get; set; }

            /// <summary>表情トリガーの出力（<see cref="TriggerSourceId"/>。on の間 Smile = 1）を含めるか。</summary>
            public bool IncludeTrigger { get; set; }

            public double TriggerOnSeconds { get; set; } = 0.2d;

            public double TriggerOffSeconds { get; set; } = 0.8d;

            /// <summary>値提供型（<see cref="ValueProviderSourceId"/>。face レイヤー）を含めるか。</summary>
            public bool IncludeValueProvider { get; set; }

            /// <summary>レイヤー weight（<see cref="LayerWeightLayer"/> を <see cref="LayerWeightSamples"/> のとおり上下）を含めるか。</summary>
            public bool IncludeLayerWeights { get; set; }

            /// <summary>録画時のホストの BlendShape 名（スナップショットに入る）。null なら名前を記録しない（index で保存される）。</summary>
            public string[] BlendShapeNames { get; set; } = DefaultBlendShapeNames;

            /// <summary>録画時のホストの BlendShape 数。</summary>
            public int BlendShapeCount { get; set; } = DefaultBlendShapeNames.Length;

            public string LeftEyeBonePath { get; set; } = DefaultLeftEyeBonePath;

            public string RightEyeBonePath { get; set; } = DefaultRightEyeBonePath;

            /// <summary>フレームごとに内容を書き足す（スロットの追加など。null なら何もしない）。引数はフレーム・時刻。</summary>
            public Action<SourceOutputFrame, double> CustomizeFrame { get; set; }

            /// <summary>録画の開始オフセット秒（<c>RecCharacterBinding.RecordingStartOffsetSeconds</c>。Session に書く）。</summary>
            public double StartOffsetSeconds { get; set; }
        }

        /// <summary>既定の左目の目線ボーンのパス（e2e のキャラクターの root 直下）。</summary>
        public const string DefaultLeftEyeBonePath = "LeftEye";

        /// <summary>既定の右目の目線ボーンのパス。</summary>
        public const string DefaultRightEyeBonePath = "RightEye";

        /// <summary>レイヤー weight を上下させるレイヤー。</summary>
        public const string LayerWeightLayer = "emotion";

        /// <summary>レイヤー weight の基準（t=0）。</summary>
        public const float LayerWeightBaseline = 1f;

        /// <summary>レイヤー weight の変化（この時刻以降のフレームでこの値）。</summary>
        public static IReadOnlyList<(double TimeSeconds, float Weight)> LayerWeightSamples { get; } = new[]
        {
            (0.41d, 0f),
            (0.61d, 1f),
        };

        /// <summary>値提供型の source id（iFacialMocap の BlendShape 受信と同じく slug だけ）。</summary>
        public const string ValueProviderSourceId = "ifm";

        /// <summary>値提供型の状態の変化（REC v1 の差分形式と同じ書き方。空の mask / 値は「従来のまま」）。</summary>
        public readonly struct ValueProviderRecord
        {
            public ValueProviderRecord(double timeSeconds, bool isValid, byte[] maskBytes, float[] values)
            {
                TimeSeconds = timeSeconds;
                IsValid = isValid;
                MaskBytes = maskBytes ?? Array.Empty<byte>();
                Values = values ?? Array.Empty<float>();
            }

            public double TimeSeconds { get; }

            public bool IsValid { get; }

            public byte[] MaskBytes { get; }

            public float[] Values { get; }
        }

        /// <summary>値提供型の最初の状態（t=0）。BlendShape index 2 / 3 が寄与（e2e のメッシュでは Blink / JawOpen）。</summary>
        public static ValueProviderRecord ValueProviderBaseline =>
            new ValueProviderRecord(0d, true, new byte[] { 0b0000_1100 }, new[] { 0.2f, 0.4f });

        /// <summary>
        /// 値提供型の状態の変化。値だけの更新 / mask の変更 / 無効化 / 再有効化 / 形の合わない変化（入力源が拒否するので出力は変わらない）を含む。
        /// </summary>
        public static IReadOnlyList<ValueProviderRecord> ValueProviderSamples { get; } = new[]
        {
            new ValueProviderRecord(0.31d, true, null, new[] { 0.5f, 0.1f }),
            new ValueProviderRecord(0.61d, true, new byte[] { 0b0001_1000 }, new[] { 0.7f, 0.9f }),
            new ValueProviderRecord(0.91d, false, null, null),
            new ValueProviderRecord(1.21d, true, null, new[] { 0.3f, 0.6f }),
            new ValueProviderRecord(1.51d, true, null, new[] { 1f, 1f, 1f }),
            new ValueProviderRecord(1.81d, true, null, new[] { 1f, 0f }),
        };

        /// <summary>
        /// 時刻 <paramref name="timeSeconds"/> の値提供型の出力（<see cref="ValueProviderBaseline"/> に、その時刻までの
        /// <see cref="ValueProviderSamples"/> を順に当てたもの）。形の合わない変化は当てない。
        /// </summary>
        public static void EvaluateValueProvider(double timeSeconds, out bool isValid, float[] values, bool[] mask)
        {
            Array.Clear(values, 0, values.Length);
            Array.Clear(mask, 0, mask.Length);
            isValid = false;
            Apply(ValueProviderBaseline, ref isValid, values, mask);
            for (int i = 0; i < ValueProviderSamples.Count; i++)
            {
                if (ValueProviderSamples[i].TimeSeconds > timeSeconds)
                {
                    break;
                }

                Apply(ValueProviderSamples[i], ref isValid, values, mask);
            }
        }

        private static void Apply(ValueProviderRecord record, ref bool isValid, float[] values, bool[] mask)
        {
            var nextMask = (bool[])mask.Clone();
            if (record.MaskBytes.Length > 0)
            {
                for (int k = 0; k < nextMask.Length; k++)
                {
                    int b = k >> 3;
                    nextMask[k] = b < record.MaskBytes.Length && (record.MaskBytes[b] & (1 << (k & 7))) != 0;
                }
            }

            int maskCount = 0;
            for (int k = 0; k < nextMask.Length; k++)
            {
                maskCount += nextMask[k] ? 1 : 0;
            }

            if (record.Values.Length > 0 && record.Values.Length != maskCount)
            {
                return;
            }

            Array.Copy(nextMask, mask, mask.Length);
            int packed = 0;
            for (int k = 0; k < mask.Length && packed < record.Values.Length; k++)
            {
                if (mask[k])
                {
                    values[k] = record.Values[packed++];
                }
            }

            isValid = record.IsValid;
        }

        /// <summary>レイヤー weight の時刻 <paramref name="timeSeconds"/> の値。</summary>
        public static float EvaluateLayerWeight(double timeSeconds)
        {
            float weight = LayerWeightBaseline;
            for (int i = 0; i < LayerWeightSamples.Count; i++)
            {
                if (LayerWeightSamples[i].TimeSeconds <= timeSeconds)
                {
                    weight = LayerWeightSamples[i].Weight;
                }
            }

            return weight;
        }

        /// <summary>記録のスナップショット（BlendShape 名・レイヤー・目線チャネル。目線の角度は Profile の既定と同じ）。</summary>
        public static DownstreamConfigSnapshot CreateSnapshot(Recording recording)
        {
            var layers = new LayerConfigSnapshot[Layers.Length];
            for (int i = 0; i < Layers.Length; i++)
            {
                layers[i] = new LayerConfigSnapshot(Layers[i], i, ExclusionMode.LastWins);
            }

            return new DownstreamConfigSnapshot(
                recording.BlendShapeNames ?? Array.Empty<string>(),
                new float[recording.BlendShapeNames?.Length ?? 0],
                layers,
                new[] { new ExpressionConfigSnapshot(TriggerExpressionId, Layers[EmotionLayerIndex], LayerOverrideMask.None, null) },
                new[] { new GazeChannelConfigSnapshot(GazeChannelId, 15f, 9f, 15f, 18f, null) });
        }

        /// <summary>記録の各フレームを組み立てて <paramref name="visit"/> に渡す（同じフレームを使い回す）。</summary>
        public static void ForEachFrame(Recording recording, Action<SourceOutputFrame> visit)
        {
            if (recording == null) throw new ArgumentNullException(nameof(recording));

            int bs = recording.BlendShapeCount;
            var frame = new SourceOutputFrame(Layers.Length, 2, bs, new[] { TriggerExpressionId });
            frame.SetGazeLayout(new[] { GazeChannelId, GazeChannelId }, new[] { true, false });
            var values = new float[bs];
            var mask = new bool[bs];
            float dt = recording.FrameDeltaSeconds;
            int frameCount = (int)Math.Round(recording.DurationSeconds / dt);
            double time = 0d;
            for (int n = 0; n < frameCount; n++)
            {
                frame.BeginRestoredFrame(n, dt);
                for (int l = 0; l < Layers.Length; l++)
                {
                    float weight = recording.IncludeLayerWeights && Layers[l] == LayerWeightLayer ? EvaluateLayerWeight(time) : 1f;
                    frame.SetLayerState(l, weight, true);
                }

                bool sampling = time >= recording.FirstSampleSeconds;
                if (recording.IncludeAnalogSlot && sampling)
                {
                    Array.Clear(values, 0, bs);
                    Array.Clear(mask, 0, bs);
                    values[SquintIndex] = recording.AnalogValue;
                    mask[SquintIndex] = true;
                    frame.RestoreSlot(EmotionLayerIndex, 0, AnalogSlotId, InputSourceType.ValueProvider, true, values, mask, false, default);
                }

                if (recording.IncludeTrigger)
                {
                    bool on = time >= recording.TriggerOnSeconds && time < recording.TriggerOffSeconds;
                    Array.Clear(values, 0, bs);
                    Array.Clear(mask, 0, bs);
                    values[SmileIndex] = on ? 1f : 0f;
                    mask[SmileIndex] = on;
                    frame.RestoreSlot(EmotionLayerIndex, 1, TriggerSourceId, InputSourceType.ExpressionTrigger, true, values, mask, false, default);
                }

                if (recording.IncludeValueProvider)
                {
                    EvaluateValueProvider(time, out bool valid, values, mask);
                    frame.RestoreSlot(FaceLayerIndex, 0, ValueProviderSourceId, InputSourceType.ValueProvider, valid, values, mask, false, default);
                }

                if (recording.IncludeGaze && sampling)
                {
                    frame.CaptureGaze(0, true, recording.GazeX, recording.GazeY);
                    (float X, float Y) right = recording.RightGazeOverride ?? (recording.GazeX, recording.GazeY);
                    frame.CaptureGaze(1, true, right.X, right.Y);
                }

                recording.CustomizeFrame?.Invoke(frame, time);
                visit(frame);
                time += dt;
            }
        }

        /// <summary>記録を <c>.fcrec</c> v2 のバイト列にする。</summary>
        public static byte[] Build(Recording recording)
        {
            return Build(
                CreateSnapshot(recording),
                recording.LeftEyeBonePath,
                recording.RightEyeBonePath,
                visit => ForEachFrame(recording, visit),
                recording.StartOffsetSeconds);
        }

        /// <summary>
        /// 任意のスナップショットとフレーム列から <c>.fcrec</c> v2 のバイト列を作る（独自のレイヤー構成の記録を作るテスト用）。
        /// </summary>
        /// <param name="forEachFrame">各フレームを組み立てて、渡された visit を呼ぶ。</param>
        public static byte[] Build(
            DownstreamConfigSnapshot snapshot,
            string leftEyeBonePath,
            string rightEyeBonePath,
            Action<Action<SourceOutputFrame>> forEachFrame,
            double startOffsetSeconds = 0d)
        {
            var output = new List<byte>();
            var header = new byte[RecFrameFormat.HeaderSize];
            RecFrameFormat.WriteHeader(header, StartedAtUnixMilliseconds);
            output.AddRange(header);

            var session = new RecByteWriter();
            RecFrameFormat.WriteSessionRecord(session, snapshot, startOffsetSeconds, leftEyeBonePath, rightEyeBonePath);
            output.AddRange(session.WrittenSpan.ToArray());
            uint recordCount = 1;

            var encoder = new RecFrameEncoder();
            long frameCount = 0;
            double duration = 0d;
            forEachFrame(frame =>
            {
                ReadOnlySpan<byte> records = encoder.Encode(frame, out int count);
                output.AddRange(records.ToArray());
                recordCount += (uint)count;
                frameCount++;
                duration += frame.DeltaTime;
            });

            var footer = new byte[RecFrameFormat.FooterRecordSize];
            RecFrameFormat.WriteFooterRecord(footer, frameCount, duration, duration, recordCount);
            output.AddRange(footer);
            return output.ToArray();
        }

        /// <summary>記録を読み込んだ状態（<see cref="RecFrameRecording"/>）にする。</summary>
        public static RecFrameRecording CreateRecording(Recording recording)
        {
            if (!RecFrameFormat.TryRead(Build(recording), out RecFrameRecording result, out string error))
            {
                throw new InvalidOperationException("fixture: 組み立てた REC を読めません: " + error);
            }

            return result;
        }

        private static readonly FieldInfo AdapterBindingsField = typeof(FacialCharacterProfileSO).GetField(
            "_adapterBindings",
            BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>
        /// Profile SO の AdapterBindings に binding を足す（目線の入力源 id の slug を Profile の gaze 宣言から決めるテスト用）。
        /// </summary>
        public static void AddAdapterBinding(FacialCharacterProfileSO profile, AdapterBindingBase binding)
        {
            ((List<AdapterBindingBase>)AdapterBindingsField.GetValue(profile)).Add(binding);
        }

        /// <summary>記録を <c>.fcrec</c> v2 として書き出す。親ディレクトリは呼び出し側が用意する。</summary>
        public static void Write(string path, Recording recording)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("path must be non-empty.", nameof(path));
            }

            File.WriteAllBytes(path, Build(recording));
        }

        /// <summary>
        /// 旧形式（v1）のヘッダだけのバイト列を作る。v1 は読まない（HID-576）ので、読み込みが v1 を拒否することを確かめるテスト専用。
        /// </summary>
        /// <remarks>
        /// v1 と v2 はヘッダの並び（マジック <c>FREC</c> + 版 uint16 + flags uint16 + 開始時刻 int64、いずれも little endian）が同じで、
        /// 読み込み側（<c>RecFrameFormat.TryRead</c>）は版が
        /// <see cref="RecFrameFormat.LegacyFormatVersion"/> なら本体を読む前に拒否する。そのため本体は書かない。
        /// </remarks>
        public static byte[] BuildLegacyV1Header()
        {
            var bytes = new byte[RecFrameFormat.HeaderSize];
            bytes[0] = (byte)'F';
            bytes[1] = (byte)'R';
            bytes[2] = (byte)'E';
            bytes[3] = (byte)'C';
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), RecFrameFormat.LegacyFormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6, 2), 0);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8, 8), StartedAtUnixMilliseconds);
            return bytes;
        }

        /// <summary>旧形式（v1）のヘッダだけのファイルを書き出す（<see cref="BuildLegacyV1Header"/>）。親ディレクトリは呼び出し側が用意する。</summary>
        public static void WriteLegacyV1Header(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("path must be non-empty.", nameof(path));
            }

            File.WriteAllBytes(path, BuildLegacyV1Header());
        }
    }
}
