using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Tests.Shared;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// <see cref="LayerInputSourceAggregator"/> の per-layer 単純和と最終クランプ、
    /// 空レイヤー警告、2 段パイプライン (AggregateAndBlend)、
    /// layer ContributeMask の OR 集約、および <see cref="ILayerSourceValueObserver"/> への値通知を検証する。
    /// </summary>
    /// <remarks>
    /// 入力源ごとの weight は持たない（HID-535）。各レイヤーの出力は
    /// <c>output[k] = clamp01(Σ values_i[k])</c>（有効な入力源の値の単純和を [0, 1] にクランプ）。
    /// </remarks>
    [TestFixture]
    [SmallTest]
    public class LayerInputSourceAggregatorTests : SizedTestFixture
    {
        /// <summary>
        /// 固定値を書込む最小 <see cref="IInputSource"/> フェイク。
        /// </summary>
        private sealed class FixedValueSource : IInputSource
        {
            private readonly float _value;
            private readonly bool _isValid;

            public FixedValueSource(string id, int blendShapeCount, float value, bool isValid = true)
            {
                Id = id;
                BlendShapeCount = blendShapeCount;
                ContributeMask = ContributeMaskTestHelper.AllSetContributeMask(blendShapeCount);
                _value = value;
                _isValid = isValid;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public int TickCallCount { get; private set; }

            public void Tick(float deltaTime)
            {
                TickCallCount++;
            }

            public bool TryWriteValues(Span<float> output)
            {
                if (!_isValid)
                {
                    return false;
                }

                int len = Math.Min(output.Length, BlendShapeCount);
                for (int i = 0; i < len; i++)
                {
                    output[i] = _value;
                }
                return true;
            }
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

        [Test]
        public void Aggregate_TwoSources_SumsValues()
        {
            // 入力源は常に 1 で足し合わせる: 0.25 + 0.5 = 0.75
            const int blendShapeCount = 4;
            var profile = BuildProfile(layerCount: 1);

            var s0 = new FixedValueSource("s0", blendShapeCount, value: 0.25f);
            var s1 = new FixedValueSource("s1", blendShapeCount, value: 0.5f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, s0),
                (0, 1, s1),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            Assert.AreEqual(blendShapeCount, values.Length);
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(0.75f, values[k], 1e-6f,
                    $"0.25 + 0.5 = 0.75 に一致すること (k={k})");
            }
        }

        [Test]
        public void Aggregate_SumExceedsOne_IsClamped()
        {
            // Σv > 1 でもクランプのみ
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 1);

            var s0 = new FixedValueSource("s0", blendShapeCount, value: 1f);
            var s1 = new FixedValueSource("s1", blendShapeCount, value: 1f);
            var s2 = new FixedValueSource("s2", blendShapeCount, value: 1f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, s0),
                (0, 1, s1),
                (0, 2, s2),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(1.0f, values[k], 1e-6f,
                    $"Σv = 3.0 でもクランプで 1.0 に収まること (k={k})");
            }
        }

        [Test]
        public void Aggregate_NegativeSum_IsClampedToZero()
        {
            // 負の値を書く入力源があっても、和は下限 0 にクランプされる: 0.25 + (-0.75) = -0.5 → 0
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);

            var positive = new FixedValueSource("positive", blendShapeCount, value: 0.25f);
            var negative = new FixedValueSource("negative", blendShapeCount, value: -0.75f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, positive),
                (0, 1, negative),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(0f, values[k], 1e-6f,
                    $"Σv = -0.5 は 0 にクランプされること (k={k})");
            }
        }

        [Test]
        public void Aggregate_ThreeSourcesTwoLayers_MatchesManualSum()
        {
            // 3 source × 2 layer、異なる値で手計算と一致すること（レイヤー間で値が混ざらないこと）。
            // layer 0: values (0.125, 0.25, 0.0625) → 0.4375
            // layer 1: values (0.25, 0.125, 0.25)  → 0.625
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 2);

            var l0s0 = new FixedValueSource("l0s0", blendShapeCount, value: 0.125f);
            var l0s1 = new FixedValueSource("l0s1", blendShapeCount, value: 0.25f);
            var l0s2 = new FixedValueSource("l0s2", blendShapeCount, value: 0.0625f);
            var l1s0 = new FixedValueSource("l1s0", blendShapeCount, value: 0.25f);
            var l1s1 = new FixedValueSource("l1s1", blendShapeCount, value: 0.125f);
            var l1s2 = new FixedValueSource("l1s2", blendShapeCount, value: 0.25f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, l0s0), (0, 1, l0s1), (0, 2, l0s2),
                (1, 0, l1s0), (1, 1, l1s1), (1, 2, l1s2),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[2];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var l0Values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < l0Values.Length; k++)
            {
                Assert.AreEqual(0.4375f, l0Values[k], 1e-6f,
                    $"layer0: Σv = 0.4375 (k={k})");
            }

            var l1Values = outputPerLayer[1].BlendShapeValues.Span;
            for (int k = 0; k < l1Values.Length; k++)
            {
                Assert.AreEqual(0.625f, l1Values[k], 1e-6f,
                    $"layer1: Σv = 0.625 (k={k})");
            }
        }

        [Test]
        public void Aggregate_CallsTickOnSources()
        {
            // Aggregate は各 source の Tick を毎フレーム 1 回呼ぶ。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var s0 = new FixedValueSource("s0", blendShapeCount, value: 1f);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, s0) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];

            aggregator.Aggregate(deltaTime: 0.016f, outputPerLayer);
            aggregator.Aggregate(deltaTime: 0.016f, outputPerLayer);

            Assert.AreEqual(2, s0.TickCallCount,
                "Aggregate 呼出しごとに Tick が 1 回呼ばれること");
        }

        // --- 補間率（BlendCoverage。HID-544） ---

        /// <summary>
        /// 値と BlendShape ごとの補間率を出す <see cref="IBlendCoverageSource"/> フェイク。
        /// </summary>
        private sealed class CoverageSource : IInputSource, IBlendCoverageSource
        {
            private readonly float[] _values;
            private readonly float[] _coverage;

            public CoverageSource(string id, float[] values, float[] coverage, BitArray mask)
            {
                Id = id;
                BlendShapeCount = values.Length;
                ContributeMask = mask;
                _values = values;
                _coverage = coverage;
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
                _values.AsSpan().CopyTo(output);
                return true;
            }

            public bool ProvidesBlendCoverage => true;

            public void WriteBlendCoverage(Span<float> coverage)
            {
                _coverage.AsSpan().CopyTo(coverage);
            }
        }

        [Test]
        public void Aggregate_NoCoverageSource_LeavesBlendCoverageEmpty()
        {
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var s0 = new FixedValueSource("s0", blendShapeCount, value: 0.5f);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, s0) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            Assert.IsTrue(outputPerLayer[0].BlendCoverage.IsEmpty,
                "補間率を出す入力源が無いレイヤーは補間率を持たない（従来どおり置き換え）");
        }

        [Test]
        public void Aggregate_CoverageSource_PassesCoverageToLayerInput()
        {
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var source = new CoverageSource(
                "overlay",
                values: new[] { 0f, 0.3f },
                coverage: new[] { 0.3f, 0.3f },
                mask: ContributeMaskTestHelper.AllSetContributeMask(blendShapeCount));
            var bindings = new List<(int, int, IInputSource)> { (0, 0, source) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            Assert.That(outputPerLayer[0].BlendCoverage.ToArray(), Is.EqualTo(new[] { 0.3f, 0.3f }).Within(1e-6f));
            Assert.That(outputPerLayer[0].BlendShapeValues.ToArray(), Is.EqualTo(new[] { 0f, 0.3f }).Within(1e-6f));
        }

        [Test]
        public void Aggregate_CoverageAndNormalSourcesInOneLayer_NormalSourceCoversItsMaskFully()
        {
            // 補間率を出さない入力源は、自分の mask の BlendShape を補間率 1 で置き換える（従来の挙動）。
            // 補間率は足してから 1 に収める: index0 = 0.3 + 1 → 1、index1 = 0.3。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var overlay = new CoverageSource(
                "overlay",
                values: new[] { 0.3f, 0.3f },
                coverage: new[] { 0.3f, 0.3f },
                mask: ContributeMaskTestHelper.AllSetContributeMask(blendShapeCount));
            var normal = new FixedValueSource("normal", blendShapeCount, value: 0.5f);
            normal.ContributeMask.SetAll(false);
            normal.ContributeMask[0] = true;
            var bindings = new List<(int, int, IInputSource)> { (0, 0, overlay), (0, 1, normal) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            Assert.That(outputPerLayer[0].BlendCoverage.ToArray(), Is.EqualTo(new[] { 1f, 0.3f }).Within(1e-6f));
        }

        /// <summary>
        /// 書込長を制限できる <see cref="IInputSource"/> フェイク。
        /// <c>writeLength</c> で指定した先頭 N インデックスにのみ値を書込む。
        /// 残余は <see cref="TryWriteValues"/> 内で一切触らず、Aggregator のゼロクリア契約
        /// (overlap-only) を検証するために使う。
        /// </summary>
        private sealed class PartialWriteSource : IInputSource
        {
            private readonly float _value;
            private readonly int _writeLength;

            public PartialWriteSource(string id, int blendShapeCount, int writeLength, float value)
            {
                Id = id;
                BlendShapeCount = blendShapeCount;
                ContributeMask = ContributeMaskTestHelper.AllSetContributeMask(blendShapeCount);
                _writeLength = writeLength;
                _value = value;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                int len = Math.Min(_writeLength, output.Length);
                for (int i = 0; i < len; i++)
                {
                    output[i] = _value;
                }
                return true;
            }
        }

        [Test]
        public void Aggregate_SourceWritesShorterSpan_UnwrittenIndicesContributeZero()
        {
            // overlap-only: source が BlendShape 個数未満しか書込まない場合、
            // Aggregator 側で scratch が事前ゼロクリアされるため、未書込インデックスの
            // 寄与は 0 になり、前フレームの値が残らない契約を検証する。
            const int blendShapeCount = 4;
            var profile = BuildProfile(layerCount: 1);

            // 先頭 2 indices のみ 1.0 を書込む。残余 (index 2, 3) は触らない。
            var partial = new PartialWriteSource("partial", blendShapeCount, writeLength: 2, value: 1f);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, partial) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];

            // 1 フレーム目
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            var values1 = outputPerLayer[0].BlendShapeValues.Span;
            Assert.AreEqual(1f, values1[0], 1e-6f, "overlap 範囲の index 0 は書込値");
            Assert.AreEqual(1f, values1[1], 1e-6f, "overlap 範囲の index 1 は書込値");
            Assert.AreEqual(0f, values1[2], 1e-6f, "未書込 index 2 はゼロ (事前クリア済み)");
            Assert.AreEqual(0f, values1[3], 1e-6f, "未書込 index 3 はゼロ (事前クリア済み)");

            // 2 フレーム目 (前フレーム値の leakage が無いことを確認)
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            var values2 = outputPerLayer[0].BlendShapeValues.Span;
            Assert.AreEqual(0f, values2[2], 1e-6f, "前フレーム値が leakage しないこと");
            Assert.AreEqual(0f, values2[3], 1e-6f, "前フレーム値が leakage しないこと");
        }

        [Test]
        public void Aggregate_InvalidSource_ContributesZeroWithoutException()
        {
            // 3 source のうち 1 source だけ IsValid=false のとき、残り 2 source の
            // 和のみが出力され、例外が発生しないこと。
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 1);

            var valid0 = new FixedValueSource("valid0", blendShapeCount, value: 0.5f);
            var invalid = new FixedValueSource("invalid", blendShapeCount, value: 1f, isValid: false);
            var valid1 = new FixedValueSource("valid1", blendShapeCount, value: 0.25f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, valid0),
                (0, 1, invalid),
                (0, 2, valid1),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];

            // 無効ソースが混在していても Aggregate は例外を出してはならない
            // (Span<T> は ref struct で Assert.DoesNotThrow のラムダに捕捉できないため直呼び出しで検証)
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            var values = outputPerLayer[0].BlendShapeValues.Span;
            // 期待値: 0.5 + 0 (無効ソース) + 0.25 = 0.75
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(0.75f, values[k], 1e-6f,
                    $"無効ソース (isValid=false) の寄与は 0、残り 2 source の和のみ (k={k})");
            }
        }

        // ----- 空レイヤー（source 未登録 / 全 source 無効）の出力はゼロ -----

        [Test]
        public void Aggregate_NoSourcesRegisteredForLayer_OutputsZero()
        {
            // source 登録ゼロのレイヤーは warning を出し（照合はクラスタグとレイヤー番号のみ）、出力はゼロ。
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 1);
            var bindings = new List<(int, int, IInputSource)>();

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];

            LogAssert.Expect(LogType.Warning,
                new Regex("LayerInputSourceAggregator.*layer 0"));

            for (int frame = 0; frame < 5; frame++)
            {
                aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            }

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(0f, values[k], 1e-6f,
                    $"空レイヤーの出力はゼロであること (k={k})");
            }
        }

        [Test]
        public void Aggregate_AllSourcesInvalid_OutputsZero()
        {
            // 全 source が IsValid=false のレイヤーも空レイヤー扱いで出力はゼロ。
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 1);

            var invalid0 = new FixedValueSource("invalid0", blendShapeCount, value: 1f, isValid: false);
            var invalid1 = new FixedValueSource("invalid1", blendShapeCount, value: 0.5f, isValid: false);
            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, invalid0),
                (0, 1, invalid1),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];

            LogAssert.Expect(LogType.Warning,
                new Regex("LayerInputSourceAggregator.*layer 0"));

            for (int frame = 0; frame < 10; frame++)
            {
                aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            }

            var values = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < values.Length; k++)
            {
                Assert.AreEqual(0f, values[k], 1e-6f,
                    $"全 source が IsValid=false のレイヤー出力はゼロであること (k={k})");
            }
        }

        [Test]
        public void Aggregate_EmptyLayerCoexistsWithValidLayer_OnlyValidLayerContributes()
        {
            // 2 レイヤー構成: layer 0 は valid、layer 1 は全 source 無効。
            // layer 0 は通常どおり出力され、layer 1 はゼロ出力になる。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 2);

            var valid = new FixedValueSource("valid", blendShapeCount, value: 0.5f);
            var invalid = new FixedValueSource("invalid", blendShapeCount, value: 1f, isValid: false);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, valid),
                (1, 0, invalid),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[2];

            LogAssert.Expect(LogType.Warning,
                new Regex("LayerInputSourceAggregator.*layer 1"));

            for (int frame = 0; frame < 3; frame++)
            {
                aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            }

            var layer0Values = outputPerLayer[0].BlendShapeValues.Span;
            var layer1Values = outputPerLayer[1].BlendShapeValues.Span;
            for (int k = 0; k < layer0Values.Length; k++)
            {
                Assert.AreEqual(0.5f, layer0Values[k], 1e-6f,
                    $"valid レイヤーは通常通り出力 (k={k})");
                Assert.AreEqual(0f, layer1Values[k], 1e-6f,
                    $"空レイヤー出力はゼロ (k={k})");
            }
        }

        [Test]
        public void Constructor_NullRegistry_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new LayerInputSourceAggregator(null, blendShapeCount: 4));
        }

        [Test]
        public void Constructor_NegativeBlendShapeCount_Throws()
        {
            var profile = BuildProfile(layerCount: 1);
            var bindings = new List<(int, int, IInputSource)>();
            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount: 0, bindings);

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new LayerInputSourceAggregator(registry, blendShapeCount: -1));
        }

        // ----- 2 段パイプライン: Aggregator → LayerBlender.Blend 接続 -----

        [Test]
        public void Aggregate_WithPrioritiesAndLayerWeights_AppliesThemToLayerInputs()
        {
            // priorities / layerWeights が LayerInput.Priority / LayerInput.Weight に直接載ること。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 2);

            var l0s0 = new FixedValueSource("l0s0", blendShapeCount, value: 0.5f);
            var l1s0 = new FixedValueSource("l1s0", blendShapeCount, value: 0.25f);
            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, l0s0),
                (1, 0, l1s0),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[2];

            ReadOnlySpan<int> priorities = new int[] { 42, 7 };
            ReadOnlySpan<float> layerWeights = new float[] { 0.25f, 0.75f };

            aggregator.Aggregate(deltaTime: 0f, priorities, layerWeights, outputPerLayer);

            Assert.AreEqual(42, outputPerLayer[0].Priority, "layer 0 の priority はスパンから転写される");
            Assert.AreEqual(7, outputPerLayer[1].Priority, "layer 1 の priority はスパンから転写される");
            Assert.AreEqual(0.25f, outputPerLayer[0].Weight, 1e-6f, "layer 0 の inter-layer weight");
            Assert.AreEqual(0.75f, outputPerLayer[1].Weight, 1e-6f, "layer 1 の inter-layer weight");
        }

        [Test]
        public void Aggregate_WithLayerWeight_DoesNotMultiplyLayerWeightIntoPerLayerValues()
        {
            // per-layer 出力は入力源の値の和だけで決まり、inter-layer weight は
            // LayerInput.Weight にそのまま載るだけであること（per-layer 値に乗算しない）。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);

            var src = new FixedValueSource("s0", blendShapeCount, value: 0.4f);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, src) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            ReadOnlySpan<int> priorities = new int[] { 0 };
            ReadOnlySpan<float> layerWeights = new float[] { 0.5f };

            aggregator.Aggregate(deltaTime: 0f, priorities, layerWeights, outputPerLayer);

            var layerValues = outputPerLayer[0].BlendShapeValues.Span;
            for (int k = 0; k < layerValues.Length; k++)
            {
                // per-layer バッファは入力源の値そのもの (0.4)。inter-layer weight は乗算しない。
                Assert.AreEqual(0.4f, layerValues[k], 1e-6f,
                    $"per-layer 出力に inter-layer weight が乗算されないこと (k={k})");
            }
            Assert.AreEqual(0.5f, outputPerLayer[0].Weight, 1e-6f,
                "inter-layer weight は LayerInput.Weight に独立に載ること");
        }

        [Test]
        public void AggregateAndBlend_TwoLayersWithLayerWeights_MatchesReferenceLayerBlender()
        {
            // per-layer 集約値が inter-layer blend を経由して最終出力に届くこと。
            // 既存 LayerBlender の挙動を壊さないこと (参照実装との一致)。
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 2);

            // layer 0: value 1.0、layer 1: value 0.5
            var l0s0 = new FixedValueSource("l0s0", blendShapeCount, value: 1f);
            var l1s0 = new FixedValueSource("l1s0", blendShapeCount, value: 0.5f);
            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, l0s0),
                (1, 0, l1s0),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);

            // inter-layer: layer 0 が低優先 (基底)、layer 1 が高優先 (上書き)。
            // layer1.Weight=0.5 で lerp(1.0, 0.5, 0.5) = 0.75 を期待。
            ReadOnlySpan<int> priorities = new int[] { 0, 1 };
            ReadOnlySpan<float> layerWeights = new float[] { 1f, 0.5f };

            Span<float> finalOutput = stackalloc float[blendShapeCount];
            aggregator.AggregateAndBlend(deltaTime: 0f, priorities, layerWeights, finalOutput);

            // 参照: 同じ per-layer 値と weight で LayerBlender.Blend を直接呼んだ結果。
            var referenceLayers = new LayerBlender.LayerInput[]
            {
                new LayerBlender.LayerInput(
                    priority: 0, weight: 1f, blendShapeValues: new float[] { 1f, 1f }),
                new LayerBlender.LayerInput(
                    priority: 1, weight: 0.5f, blendShapeValues: new float[] { 0.5f, 0.5f }),
            };
            Span<float> referenceOutput = stackalloc float[blendShapeCount];
            LayerBlender.Blend(referenceLayers, referenceOutput);

            for (int k = 0; k < blendShapeCount; k++)
            {
                Assert.AreEqual(0.75f, finalOutput[k], 1e-6f,
                    $"2 段パイプラインの最終出力 (k={k})");
                Assert.AreEqual(referenceOutput[k], finalOutput[k], 1e-6f,
                    $"参照 LayerBlender.Blend と完全一致すること (k={k})");
            }
        }

        [Test]
        public void AggregateAndBlend_SingleLayer_AppliesLayerWeightOnlyOnce()
        {
            // レイヤー 1 本構成なら LayerBlender.Blend は basis として values*weight を clamp01 する。
            //   final = clamp01(perLayer * layerWeight) = clamp01(source * layerWeight)
            // もし Aggregator 側でも layerWeight を per-layer 値に掛けていれば、
            // 最終出力は source * layerWeight^2 になって過小になる。
            const int blendShapeCount = 1;
            var profile = BuildProfile(layerCount: 1);

            var src = new FixedValueSource("s0", blendShapeCount, value: 0.4f);
            var bindings = new List<(int, int, IInputSource)> { (0, 0, src) };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);

            const float layerWeight = 0.5f;
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            ReadOnlySpan<int> priorities = new int[] { 0 };
            ReadOnlySpan<float> layerWeights = new float[] { layerWeight };

            Span<float> finalOutput = stackalloc float[blendShapeCount];
            aggregator.AggregateAndBlend(deltaTime: 0f, priorities, layerWeights, finalOutput);

            // 期待値: 0.4 * 0.5 = 0.20
            // もし二重に掛かっていれば: 0.4 * 0.5 * 0.5 = 0.10 → 不一致で失敗
            Assert.AreEqual(0.20f, finalOutput[0], 1e-6f,
                "layer weight は LayerBlender で 1 回だけ適用される");
        }

        [Test]
        public void AggregateAndBlend_IsStableAcrossMultipleInvocations()
        {
            // 同一入力で複数回呼出しても安定した結果を返す (内部 LayerInput[] スクラッチが
            // 前フレームの値に影響されないこと、GC-free 再利用の回帰防止)。
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 2);

            var l0 = new FixedValueSource("l0", blendShapeCount, value: 1f);
            var l1 = new FixedValueSource("l1", blendShapeCount, value: 0.5f);
            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, l0),
                (1, 0, l1),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            ReadOnlySpan<int> priorities = new int[] { 0, 1 };
            ReadOnlySpan<float> layerWeights = new float[] { 1f, 1f };

            Span<float> out1 = stackalloc float[blendShapeCount];
            Span<float> out2 = stackalloc float[blendShapeCount];
            aggregator.AggregateAndBlend(deltaTime: 0f, priorities, layerWeights, out1);
            aggregator.AggregateAndBlend(deltaTime: 0f, priorities, layerWeights, out2);

            // layer 1 が weight=1 で完全上書き → 0.5
            for (int k = 0; k < blendShapeCount; k++)
            {
                Assert.AreEqual(0.5f, out1[k], 1e-6f, $"1 回目の出力 (k={k})");
                Assert.AreEqual(out1[k], out2[k], 1e-6f, $"繰返し呼出しで安定 (k={k})");
            }
        }

        [Test]
        public void Aggregate_PrioritiesSpanTooShort_Throws()
        {
            const int blendShapeCount = 1;
            var profile = BuildProfile(layerCount: 2);
            var bindings = new List<(int, int, IInputSource)>();

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);

            var priorities = new int[] { 0 };           // 長さ 1 < LayerCount=2
            var layerWeights = new float[] { 1f, 1f };
            var output = new LayerBlender.LayerInput[2];
            Assert.Throws<ArgumentException>(() =>
            {
                aggregator.Aggregate(
                    deltaTime: 0f,
                    new ReadOnlySpan<int>(priorities),
                    new ReadOnlySpan<float>(layerWeights),
                    new Span<LayerBlender.LayerInput>(output));
            });
        }

        [Test]
        public void Aggregate_LayerWeightsSpanTooShort_Throws()
        {
            const int blendShapeCount = 1;
            var profile = BuildProfile(layerCount: 2);
            var bindings = new List<(int, int, IInputSource)>();

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);

            var priorities = new int[] { 0, 1 };
            var layerWeights = new float[] { 1f };      // 長さ 1 < LayerCount=2
            var output = new LayerBlender.LayerInput[2];
            Assert.Throws<ArgumentException>(() =>
            {
                aggregator.Aggregate(
                    deltaTime: 0f,
                    new ReadOnlySpan<int>(priorities),
                    new ReadOnlySpan<float>(layerWeights),
                    new Span<LayerBlender.LayerInput>(output));
            });
        }

        // ----- layer ContributeMask の OR 集約 -----

        /// <summary>
        /// 指定 index のみ contribute する <see cref="IInputSource"/> フェイク。値は常に 1.0 を書込む。
        /// </summary>
        private sealed class MaskedValueSource : IInputSource
        {
            private readonly bool _isValid;

            public MaskedValueSource(string id, int blendShapeCount, bool isValid, params int[] contributeIndexes)
            {
                Id = id;
                BlendShapeCount = blendShapeCount;
                ContributeMask = new BitArray(blendShapeCount, false);
                for (int i = 0; i < contributeIndexes.Length; i++)
                {
                    int index = contributeIndexes[i];
                    if ((uint)index < (uint)blendShapeCount)
                    {
                        ContributeMask[index] = true;
                    }
                }
                _isValid = isValid;
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                if (!_isValid)
                {
                    return false;
                }

                int len = Math.Min(output.Length, BlendShapeCount);
                for (int i = 0; i < len; i++)
                {
                    output[i] = 1f;
                }
                return true;
            }
        }

        private static LayerBlender.LayerInput[] AggregateSingleLayer(
            int blendShapeCount,
            IReadOnlyList<(int layerIdx, int sourceIdx, IInputSource source)> bindings)
        {
            var profile = BuildProfile(layerCount: 1);
            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            var outputPerLayer = new LayerBlender.LayerInput[registry.LayerCount];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);
            return outputPerLayer;
        }

        [Test]
        public void Aggregate_MultipleSourcesContributeSameIndex_OrsMaskIndexToTrue()
        {
            const int blendShapeCount = 4;
            var source0 = new MaskedValueSource("source0", blendShapeCount, true, 1);
            var source1 = new MaskedValueSource("source1", blendShapeCount, true, 1, 2);

            var outputPerLayer = AggregateSingleLayer(
                blendShapeCount,
                new List<(int, int, IInputSource)>
                {
                    (0, 0, source0),
                    (0, 1, source1),
                });

            BitArray mask = outputPerLayer[0].ContributeMask;
            Assert.That(mask, Is.Not.Null,
                "Aggregator は layer ごとの OR 集約済み ContributeMask を LayerInput に渡す必要がある。");
            Assert.That(mask[1], Is.True,
                "複数 source が同じ index に contribute する場合、layer mask は OR で true になること。");
        }

        [Test]
        public void Aggregate_AllSourcesDoNotContributeIndex_LeavesMaskIndexFalse()
        {
            const int blendShapeCount = 4;
            var source0 = new MaskedValueSource("source0", blendShapeCount, true, 0);
            var source1 = new MaskedValueSource("source1", blendShapeCount, true, 2);

            var outputPerLayer = AggregateSingleLayer(
                blendShapeCount,
                new List<(int, int, IInputSource)>
                {
                    (0, 0, source0),
                    (0, 1, source1),
                });

            BitArray mask = outputPerLayer[0].ContributeMask;
            Assert.That(mask, Is.Not.Null,
                "Aggregator は全 false を表現できる layer mask 参照を渡す必要がある。");
            Assert.That(mask[1], Is.False,
                "どの valid source も contribute しない index は false のまま残ること。");
            Assert.That(mask[3], Is.False,
                "全 source が非 contribute の index は OR 集約後も false のままであること。");
        }

        [Test]
        public void Aggregate_InvalidSourceHasMask_ExcludesMaskFromOrAggregation()
        {
            const int blendShapeCount = 3;
            var valid = new MaskedValueSource("valid", blendShapeCount, true, 0);
            var invalid = new MaskedValueSource("invalid", blendShapeCount, false, 1);

            var outputPerLayer = AggregateSingleLayer(
                blendShapeCount,
                new List<(int, int, IInputSource)>
                {
                    (0, 0, valid),
                    (0, 1, invalid),
                });

            BitArray mask = outputPerLayer[0].ContributeMask;
            Assert.That(mask, Is.Not.Null);
            Assert.That(mask[0], Is.True,
                "valid source の contribute index は layer mask に含まれること。");
            Assert.That(mask[1], Is.False,
                "TryWriteValues が false の source の mask は OR 集約対象外であること。");
        }

        [Test]
        public void Aggregate_NoSourcesRegistered_CreatesAllFalseLayerMask()
        {
            const int blendShapeCount = 3;

            LogAssert.Expect(LogType.Warning,
                new Regex("LayerInputSourceAggregator.*layer 0"));

            var outputPerLayer = AggregateSingleLayer(
                blendShapeCount,
                new List<(int, int, IInputSource)>());

            BitArray mask = outputPerLayer[0].ContributeMask;
            Assert.That(mask, Is.Not.Null,
                "source 0 本の layer でも全 false の layer mask を渡す必要がある。");
            Assert.That(mask.Length, Is.EqualTo(blendShapeCount));
            for (int i = 0; i < blendShapeCount; i++)
            {
                Assert.That(mask[i], Is.False,
                    $"source 0 本の layer mask は全 false であること (index={i})。");
            }
        }

        // ----- ILayerSourceValueObserver への値通知 -----

        /// <summary>観測された source 値をそのまま記録する <see cref="ILayerSourceValueObserver"/>。</summary>
        private sealed class RecordingObserver : ILayerSourceValueObserver
        {
            public readonly List<Call> Calls = new List<Call>();

            public void OnSourceValuesObserved(
                int layerIdx,
                int sourceIdx,
                IInputSource source,
                InputSourceId sourceId,
                bool isValid,
                ReadOnlySpan<float> preWeightValues)
            {
                var copy = new float[preWeightValues.Length];
                preWeightValues.CopyTo(copy);
                Calls.Add(new Call(layerIdx, sourceIdx, source, sourceId.Value, isValid, copy));
            }

            public readonly struct Call
            {
                public Call(int layerIdx, int sourceIdx, IInputSource source, string sourceId, bool isValid, float[] values)
                {
                    LayerIdx = layerIdx;
                    SourceIdx = sourceIdx;
                    Source = source;
                    SourceId = sourceId;
                    IsValid = isValid;
                    Values = values;
                }

                public int LayerIdx { get; }
                public int SourceIdx { get; }
                public IInputSource Source { get; }
                public string SourceId { get; }
                public bool IsValid { get; }
                public float[] Values { get; }
            }
        }

        /// <summary>
        /// index ごとに異なる固定値を書込む <see cref="IInputSource"/> フェイク。
        /// BlendShapeCount は渡した値配列の長さで決まる。
        /// </summary>
        private sealed class PerIndexValueSource : IInputSource
        {
            private readonly float[] _values;
            private readonly bool _isValid;

            public PerIndexValueSource(string id, bool isValid, params float[] values)
            {
                Id = id;
                _isValid = isValid;
                _values = values ?? Array.Empty<float>();
                BlendShapeCount = _values.Length;
                ContributeMask = new BitArray(BlendShapeCount, true);
            }

            public string Id { get; }
            public InputSourceType Type => InputSourceType.ValueProvider;
            public int BlendShapeCount { get; }
            public BitArray ContributeMask { get; }

            public void Tick(float deltaTime) { }

            public bool TryWriteValues(Span<float> output)
            {
                if (!_isValid)
                {
                    return false;
                }

                _values.AsSpan().CopyTo(output);
                return true;
            }
        }

        [Test]
        public void Aggregate_WithObserver_ReportsRawValuesPerSource()
        {
            const int blendShapeCount = 3;
            var profile = BuildProfile(layerCount: 1);
            var source0 = new PerIndexValueSource("osc", isValid: true, 0.2f, 0.4f, 0.6f);
            var source1 = new PerIndexValueSource("lipsync", isValid: true, 0.9f, 0.1f, 0.3f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, source0),
                (0, 1, source1),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            var observer = new RecordingObserver();
            aggregator.SetSourceValueObserver(observer);

            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            Assert.That(observer.Calls.Count, Is.EqualTo(2));
            Assert.That(observer.Calls[0].LayerIdx, Is.EqualTo(0));
            Assert.That(observer.Calls[0].SourceIdx, Is.EqualTo(0));
            Assert.That(observer.Calls[0].SourceId, Is.EqualTo("osc"));
            Assert.That(observer.Calls[0].Source, Is.SameAs(source0));
            Assert.That(observer.Calls[0].IsValid, Is.True);
            Assert.That(observer.Calls[0].Values, Is.EqualTo(new[] { 0.2f, 0.4f, 0.6f }));

            Assert.That(observer.Calls[1].LayerIdx, Is.EqualTo(0));
            Assert.That(observer.Calls[1].SourceIdx, Is.EqualTo(1));
            Assert.That(observer.Calls[1].SourceId, Is.EqualTo("lipsync"));
            Assert.That(observer.Calls[1].Source, Is.SameAs(source1));
            Assert.That(observer.Calls[1].IsValid, Is.True);
            Assert.That(observer.Calls[1].Values, Is.EqualTo(new[] { 0.9f, 0.1f, 0.3f }));
        }

        [Test]
        public void Aggregate_InvalidSource_ObserverSeesFalseAndZeroedScratch()
        {
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var invalid = new PerIndexValueSource("invalid", isValid: false, 1f, 1f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, invalid),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);
            var observer = new RecordingObserver();
            aggregator.SetSourceValueObserver(observer);

            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            Assert.That(observer.Calls.Count, Is.EqualTo(1));
            Assert.That(observer.Calls[0].SourceId, Is.EqualTo("invalid"));
            Assert.That(observer.Calls[0].Source, Is.SameAs(invalid));
            Assert.That(observer.Calls[0].IsValid, Is.False);
            Assert.That(observer.Calls[0].Values, Is.EqualTo(new[] { 0f, 0f }));
        }

        [Test]
        public void Aggregate_WithoutObserver_StillAggregatesNormally()
        {
            const int blendShapeCount = 2;
            var profile = BuildProfile(layerCount: 1);
            var source = new PerIndexValueSource("osc", isValid: true, 0.5f, 1f);

            var bindings = new List<(int, int, IInputSource)>
            {
                (0, 0, source),
            };

            using var registry = new LayerInputSourceRegistry(profile, blendShapeCount, bindings);
            var aggregator = new LayerInputSourceAggregator(registry, blendShapeCount);

            Span<LayerBlender.LayerInput> outputPerLayer = new LayerBlender.LayerInput[1];
            aggregator.Aggregate(deltaTime: 0f, outputPerLayer);

            // 入力源 1 本なので値がそのまま出る
            Assert.That(outputPerLayer[0].BlendShapeValues.Span.ToArray(), Is.EqualTo(new[] { 0.5f, 1f }));
        }
    }
}
