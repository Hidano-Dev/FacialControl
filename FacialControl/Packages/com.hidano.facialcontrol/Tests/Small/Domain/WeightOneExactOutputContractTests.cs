using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Tests.Shared;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// 契約テスト:
    /// 入力源が 1 本だけのレイヤーでは、レイヤー出力がその入力源の値と
    /// 浮動小数点誤差範囲 (<c>Mathf.Approximately</c> 相当) で一致する。
    /// </summary>
    /// <remarks>
    /// 入力源は常に weight 1 で足し合わされる（HID-535 で入力源ごとの weight を廃止）ため、
    /// 単独の入力源の値が加工されずにそのまま出ることを保証する。
    /// </remarks>
    [TestFixture]
    [SmallTest]
    public class WeightOneExactOutputContractTests : SizedTestFixture
    {
        /// <summary>
        /// 浮動小数点比較の許容誤差。<c>Mathf.Approximately</c> は <c>max(1e-6, 1e-6 * max(|a|,|b|)) * 8</c>
        /// 相当の比較を行うため、確実に包含するよう余裕を持って <c>1e-6f</c> を基準値とする。
        /// </summary>
        private const float Tolerance = 1e-6f;

        /// <summary>
        /// BlendShape ごとに異なる値を書込む最小 <see cref="IInputSource"/> フェイク。
        /// index ごとの値一致を検証するため、配列ベースで任意パターンを注入できるようにする。
        /// </summary>
        private sealed class PatternValueSource : IInputSource
        {
            private readonly float[] _values;

            public PatternValueSource(string id, float[] values)
            {
                Id = id;
                BlendShapeCount = values.Length;
                ContributeMask = ContributeMaskTestHelper.AllSetContributeMask(values.Length);
                _values = values;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                int len = Math.Min(output.Length, _values.Length);
                for (int i = 0; i < len; i++)
                {
                    output[i] = _values[i];
                }
                return true;
            }
        }

        private static FacialProfile BuildSingleLayerProfile()
        {
            var layers = new[]
            {
                new LayerDefinition("layer0", priority: 0, ExclusionMode.LastWins),
            };
            return new FacialProfile("1.0", layers: layers);
        }

        [Test]
        public void Aggregate_SingleSource_OutputMatchesSourceValuesExactly(
            [Values(0f, 0.1f, 0.25f, 0.5f, 0.75f, 0.9f, 1.0f)] float representativeValue)
        {
            // 観測完了条件: 代表値について単一 source の出力が source 値と一致する。
            const int blendShapeCount = 4;
            var profile = BuildSingleLayerProfile();

            var pattern = new float[blendShapeCount];
            for (int i = 0; i < blendShapeCount; i++)
            {
                pattern[i] = representativeValue;
            }
            var src = new PatternValueSource("osc", pattern);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, src) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            Assert.AreEqual(blendShapeCount, values.Length);
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(representativeValue, values[k], Tolerance,
                    $"単独 source の値がそのまま出力されること " +
                    $"(value={representativeValue}, k={k})");
            }
        }

        [Test]
        public void Aggregate_SingleSource_NonUniformValues_MatchPerIndex()
        {
            // BlendShape ごとに異なる値を持つ source (index パターン) → 出力は index ごとに完全一致。
            // per-index の順序や off-by-one を含む誤りを検出するための代表パターン。
            float[] pattern = { 0.0f, 0.33333334f, 0.66666667f, 1.0f, 0.1234567f, 0.9876543f };
            var profile = BuildSingleLayerProfile();

            var src = new PatternValueSource("osc", pattern);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, src) };

            using var registry = new LayerInputSourceRegistry(profile, pattern.Length, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, pattern.Length);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < pattern.Length; k++)
            {
                Assert.AreEqual(pattern[k], values[k], Tolerance,
                    $"index ごとに異なる source 値も忠実に反映されること (k={k}, expected={pattern[k]})");
            }
        }

        [Test]
        public void Aggregate_SingleSource_EdgeBoundaryValues_MatchExactly()
        {
            // 境界値 0.0 と 1.0 を含む代表値セット。和 = v のあと clamp01 が適用されるが、
            // v は [0, 1] に収まっているため clamp で変化してはならない。
            float[] pattern = { 0.0f, 1.0f, 0.0f, 1.0f };
            var profile = BuildSingleLayerProfile();

            var src = new PatternValueSource("osc", pattern);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, src) };

            using var registry = new LayerInputSourceRegistry(profile, pattern.Length, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, pattern.Length);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < pattern.Length; k++)
            {
                Assert.AreEqual(pattern[k], values[k], Tolerance,
                    $"境界値 (0 または 1) も clamp で変化せず、そのまま出力されること (k={k})");
            }
        }
    }
}
