using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Performance
{
    /// <summary>
    /// <see cref="LayerInputSourceAggregator"/> の per-frame Aggregate を 60 frame 回したときの GC ゼロ検証。
    /// </summary>
    /// <remarks>
    /// 観測完了条件: <see cref="LayerInputSourceRegistry"/> / <see cref="LayerInputSourceAggregator"/> の
    /// ホットパス (Aggregate) を 5 layer × 4 source × 200 BlendShape で 60 フレーム回しても
    /// managed 差分が 0 バイトとなること。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class LayerInputSourceAggregatorZeroAllocationTests : SizedTestFixture
    {
        private const int LayerCount = 5;
        private const int SourcesPerLayer = 4;
        private const int BlendShapeCount = 200;
        private const int FramesToMeasure = 60;

        /// <summary>
        /// 固定値を書込む最小 <see cref="IInputSource"/> フェイク。GC ゼロ検証用。
        /// </summary>
        private sealed class FixedValueSource : IInputSource
        {
            private readonly float _value;

            public FixedValueSource(string id, int blendShapeCount, float value)
            {
                Id = id;
                BlendShapeCount = blendShapeCount;
                ContributeMask = new BitArray(blendShapeCount, true);
                _value = value;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime)
            {
            }

            public bool TryWriteValues(Span<float> output)
            {
                int len = output.Length < BlendShapeCount ? output.Length : BlendShapeCount;
                for (int i = 0; i < len; i++)
                {
                    output[i] = _value;
                }
                return true;
            }
        }

        [Test]
        public void Aggregate_60Frames_ZeroManagedAllocation()
        {
            var profile = BuildProfile(LayerCount);
            var bindings = new List<(int, int, IInputSource)>(LayerCount * SourcesPerLayer);
            for (int l = 0; l < LayerCount; l++)
            {
                for (int s = 0; s < SourcesPerLayer; s++)
                {
                    bindings.Add((l, s, new FixedValueSource($"src_{l}_{s}", BlendShapeCount, 0.2f)));
                }
            }

            using var registry = new LayerInputSourceRegistry(profile, BlendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, BlendShapeCount);

            var outputPerLayer = new LayerBlender.LayerInput[LayerCount];
            var outputSpan = outputPerLayer.AsSpan();

            // ウォームアップ: JIT / 初回キャッシュの初期化を済ませる。
            for (int w = 0; w < 2; w++)
            {
                aggregator.Aggregate(deltaTime: 0.016f, outputSpan);
            }

            // 計測前に managed ヒープを安定させる。
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            foreach (var binding in bindings)
            {
                BitArray mask = binding.Item3.ContributeMask;
                Assert.That(mask.Length, Is.EqualTo(BlendShapeCount));
                Assert.That(binding.Item3.ContributeMask, Is.SameAs(mask));
            }

            long managedBefore = GC.GetTotalMemory(forceFullCollection: false);
            long profilerBefore = Profiler.GetTotalAllocatedMemoryLong();
            long monoBefore = Profiler.GetMonoUsedSizeLong();
            using var gcAllocRecorder = ProfilerRecorder.StartNew(
                ProfilerCategory.Memory,
                "GC.Alloc",
                1,
                ProfilerRecorderOptions.SumAllSamplesInFrame
                    | ProfilerRecorderOptions.CollectOnlyOnCurrentThread);

            // 60 フレーム分の Aggregate ホットループ。
            for (int frame = 0; frame < FramesToMeasure; frame++)
            {
                aggregator.Aggregate(deltaTime: 0.016f, outputSpan);
            }

            long gcAllocBytes = gcAllocRecorder.LastValue;
            long managedAfter = GC.GetTotalMemory(forceFullCollection: false);
            long profilerAfter = Profiler.GetTotalAllocatedMemoryLong();
            long monoAfter = Profiler.GetMonoUsedSizeLong();

            long managedDiff = managedAfter - managedBefore;
            long profilerDiff = profilerAfter - profilerBefore;
            long monoDiff = monoAfter - monoBefore;

            Assert.AreEqual(0, gcAllocBytes,
                $"60 frame Aggregate hot loop reported GC.Alloc: {gcAllocBytes} bytes " +
                $"(managed diff={managedDiff}, profiler diff={profilerDiff}, mono diff={monoDiff})");

            // Profiler.GetTotalAllocatedMemoryLong 経由の差分も参考値として検証する。
            // こちらは native 側の確保も含むため、ゼロに近いしきい値で評価する（Unity 内部の軽微な変動は許容）。
            Assert.LessOrEqual(profilerDiff, 1024,
                $"Profiler.GetTotalAllocatedMemoryLong 差分が想定範囲を超えました: {profilerDiff} bytes " +
                $"(managed diff={managedDiff}, mono diff={monoDiff})");

            // 4 source × 0.2 = 0.8 の単純和がそのまま出ること（入力源は常に 1 で足し合わせる）。
            Assert.That(outputPerLayer[0].BlendShapeValues.Span[0], Is.EqualTo(0.8f).Within(1e-5f),
                "fixture: Aggregate が実際に 4 source を合算していること");
        }

        private static FacialProfile BuildProfile(int layerCount)
        {
            var layers = new LayerDefinition[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                layers[i] = new LayerDefinition($"layer{i}", priority: i, ExclusionMode.LastWins);
            }
            return new FacialProfile("1.0", layers: layers);
        }
    }
}
