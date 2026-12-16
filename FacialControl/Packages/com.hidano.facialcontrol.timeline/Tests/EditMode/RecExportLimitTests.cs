using System;
using System.Collections.Generic;
using System.Diagnostics;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Timeline.Adapters.Session;
using Hidano.FacialControl.Timeline.Editor;
using Hidano.FacialControl.Timeline.Tests.Shared;
using Hidano.FacialControl.Timeline.Tracks;
using NUnit.Framework;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Timeline.Tests.EditMode
{
    /// <summary>
    /// REC の Export が確保する量に上限をかけ、変化の無いフレームを展開・保存しないこと（HID-583）。
    /// 正常な大きさの録画（1 時間 × 60 fps、3 レイヤー × 4 入力源 × 500 BlendShape）は読めて Export できる。
    /// </summary>
    [MediumTest]
    public sealed class RecExportLimitTests : SizedTestFixture
    {
        private const int LayerCount = 3;
        private const int SourcesPerLayer = 4;
        private const int BlendShapeCount = 500;
        private const int FramesPerSecond = 60;
        private const int FrameCount = 60 * 60 * FramesPerSecond;
        private const float FrameDeltaSeconds = 1f / FramesPerSecond;

        // 値が変わるのは 6 フレーム（0.1 秒）ごと。変わるフレームでは各レイヤーの入力源 0 の BlendShape 2 つが動く。
        private const int ChangeEveryFrames = 6;

        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }

            _created.Clear();
        }

        [Test]
        public void Build_LongRecordingWithoutChanges_DoesNotStoreSamplesPerFrame()
        {
            // 1 時間 × 60 fps で、レイヤー weight も値も変わらない録画。フレームごと × レイヤーごとにサンプルを積むと
            // 216,000 × 3 = 648,000 サンプル（約 40 MiB の見積もり）になる。変化の無いフレームは積まない。
            RecFrameRecording recording = CreateRecording(FrameCount, changeEveryFrames: int.MaxValue);
            RecFrameRecording shortRecording = CreateRecording(600, changeEveryFrames: int.MaxValue);

            foreach (bool interpolate in new[] { false, true })
            {
                RecFrameTrackBuilder.Result built = RecFrameTrackBuilder.Build(recording, null, null, interpolate);
                RecFrameTrackBuilder.Result shortBuilt = RecFrameTrackBuilder.Build(shortRecording, null, null, interpolate);

                Assert.That(built.FrameCount, Is.EqualTo(FrameCount));
                Assert.That(built.Budget.EstimatedBytes, Is.EqualTo(shortBuilt.Budget.EstimatedBytes),
                    $"interpolate={interpolate}: 確保の見積もりはフレーム数に比例しない（10 秒の録画と同じ）");
                Assert.That(built.Budget.EstimatedBytes, Is.LessThan(8L * 1024 * 1024),
                    $"interpolate={interpolate}: カーブの入れ物と最初のキーだけ");
            }
        }

        [Test]
        public void Build_BudgetExceeded_ThrowsExportLimitBeforeKeepingAllKeys()
        {
            RecFrameRecording recording = CreateRecording(600, ChangeEveryFrames);

            var exception = Assert.Throws<RecExportLimitException>(
                () => RecFrameTrackBuilder.Build(recording, null, null, interpolate: false, new RecExportBudget(64 * 1024)));
            Assert.That(exception.Message, Does.Contain("exceeds the limit"));
        }

        [Test]
        public void Encode_BudgetExceeded_ThrowsExportLimit()
        {
            // 和集合のスロット・付随情報のレコード（変化のたびに全体を写す）も同じ予算で数える。
            RecFrameRecording recording = CreateRecording(600, ChangeEveryFrames);
            RecFrameTrackBuilder.Result built = RecFrameTrackBuilder.Build(recording, null, null, interpolate: false);
            built.Budget = new RecExportBudget(256);

            Assert.Throws<RecExportLimitException>(() => RecDownstreamEncoder.Encode(recording, built, null));
        }

        [Test]
        public void NormalSizeRecording_OneHourAt60Fps_ReadsAndExports()
        {
            var stopwatch = Stopwatch.StartNew();
            byte[] bytes = BuildBytes(FrameCount, ChangeEveryFrames);
            long buildMs = stopwatch.ElapsedMilliseconds;

            stopwatch.Restart();
            Assert.That(RecFrameFormat.TryRead(bytes, out RecFrameRecording recording, out string error), Is.True, error);
            long readMs = stopwatch.ElapsedMilliseconds;

            stopwatch.Restart();
            TimelineAsset timeline = RecToTimelineExporter.CreateTimelineAsset(recording, null, null, null);
            _created.Add(timeline);
            long exportMs = stopwatch.ElapsedMilliseconds;
            UnityEngine.Debug.Log($"[RecExportLimitTests] 1h x 60fps: build {buildMs} ms, read {readMs} ms, export {exportMs} ms, {bytes.Length} bytes");

            FacialCharacterTrack character = FacialCharacterTrackBinding.CollectCharacterTracks(timeline)[0];
            int valueTracks = 0;
            foreach (TrackAsset child in character.GetChildTracks())
            {
                if (child is FacialValueTrack)
                {
                    valueTracks++;
                }
            }

            Assert.That(valueTracks, Is.EqualTo(LayerCount * SourcesPerLayer), "入力源 × レイヤー（レイヤーごとに出力が違う）");

            // 変化したフレームの値が、そのフレームの区間でトラックから読める。
            var builder = new TimelineRecordedFrameBuilder(character);
            foreach (int k in new[] { 1, 777, (FrameCount / ChangeEveryFrames) - 1 })
            {
                int n = k * ChangeEveryFrames;
                double t = (n + 0.5d) / FramesPerSecond;
                SourceOutputFrame frame = builder.Build(t, FrameDeltaSeconds);
                for (int l = 0; l < LayerCount; l++)
                {
                    int slot = FindSlot(frame, l, SourceId(0));
                    Assert.That(slot, Is.GreaterThanOrEqualTo(0), $"k={k} layer {l}");
                    Assert.That(frame.GetSlotValues(l, slot)[ChangedIndex(k)], Is.EqualTo(Wave(k, l)).Within(1e-5f), $"k={k} layer {l}");
                }
            }
        }

        private static RecFrameRecording CreateRecording(int frameCount, int changeEveryFrames)
        {
            Assert.That(RecFrameFormat.TryRead(BuildBytes(frameCount, changeEveryFrames), out RecFrameRecording recording, out string error), Is.True, error);
            return recording;
        }

        /// <summary>
        /// 3 レイヤー × 4 入力源 × 500 BlendShape の録画。変化の無いフレームは書かない（記録と同じ）。
        /// <paramref name="changeEveryFrames"/> フレームごとに、各レイヤーの入力源 0 の BlendShape 2 つが変わる。
        /// </summary>
        private static byte[] BuildBytes(int frameCount, int changeEveryFrames)
        {
            var names = new string[BlendShapeCount];
            for (int b = 0; b < names.Length; b++)
            {
                names[b] = "bs" + b;
            }

            var layers = new LayerConfigSnapshot[LayerCount];
            for (int l = 0; l < LayerCount; l++)
            {
                layers[l] = new LayerConfigSnapshot("layer" + l, l, ExclusionMode.Blend);
            }

            var snapshot = new DownstreamConfigSnapshot(
                names, new float[BlendShapeCount], layers, Array.Empty<ExpressionConfigSnapshot>(), Array.Empty<GazeChannelConfigSnapshot>());

            var output = new List<byte>();
            var header = new byte[RecFrameFormat.HeaderSize];
            RecFrameFormat.WriteHeader(header, 1L);
            output.AddRange(header);
            var session = new RecByteWriter();
            RecFrameFormat.WriteSessionRecord(session, snapshot, 0d, null, null);
            output.AddRange(session.WrittenSpan.ToArray());
            uint records = 1;

            var frame = new SourceOutputFrame(LayerCount, SourcesPerLayer, BlendShapeCount, Array.Empty<string>());
            var values = new float[LayerCount * SourcesPerLayer][];
            var mask = new bool[BlendShapeCount];
            for (int b = 0; b < mask.Length; b++)
            {
                mask[b] = true;
            }

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = new float[BlendShapeCount];
                for (int b = 0; b < BlendShapeCount; b++)
                {
                    values[i][b] = ((b + i) % 10) * 0.1f;
                }
            }

            var encoder = new RecFrameEncoder();
            for (int n = 0; n < frameCount; n++)
            {
                // 変化の無いフレームはエンコーダへ渡さない（書かれないフレームは直前の内容と dt のまま）。
                bool change = n == 0 || (changeEveryFrames != int.MaxValue && n % changeEveryFrames == 0);
                if (!change)
                {
                    continue;
                }

                int k = n / changeEveryFrames;
                frame.BeginRestoredFrame(n, FrameDeltaSeconds);
                for (int l = 0; l < LayerCount; l++)
                {
                    frame.SetLayerState(l, 1f, true);
                    if (n > 0)
                    {
                        values[l * SourcesPerLayer][ChangedIndex(k)] = Wave(k, l);
                        values[l * SourcesPerLayer][ChangedIndex(k) + 1] = Wave(k, l);
                    }

                    for (int s = 0; s < SourcesPerLayer; s++)
                    {
                        frame.RestoreSlot(l, s, SourceId(s), InputSourceType.ValueProvider, true, values[(l * SourcesPerLayer) + s], mask, false, default);
                    }
                }

                output.AddRange(encoder.Encode(frame, out int count).ToArray());
                records += (uint)count;
            }

            var footer = new byte[RecFrameFormat.FooterRecordSize];
            RecFrameFormat.WriteFooterRecord(footer, frameCount, frameCount * (double)FrameDeltaSeconds, 0d, records);
            output.AddRange(footer);
            return output.ToArray();
        }

        private static string SourceId(int source)
        {
            return "src" + source;
        }

        private static int ChangedIndex(int k)
        {
            return (k * 2) % (BlendShapeCount - 1);
        }

        private static float Wave(int k, int layer)
        {
            return 0.1f + ((k + layer) % 80) * 0.01f;
        }

        private static int FindSlot(SourceOutputFrame frame, int layer, string id)
        {
            for (int s = 0; s < frame.SlotsPerLayer; s++)
            {
                if (frame.IsSlotPresent(layer, s) && string.Equals(frame.GetSlotId(layer, s), id, StringComparison.Ordinal))
                {
                    return s;
                }
            }

            return -1;
        }
    }
}
