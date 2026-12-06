using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.InputSources
{
    /// <summary>
    /// Analog 入力 (LT/RT 等の連続値) を Expression 単位の weight として、
    /// Expression に含まれる全 BlendShape を 0..1 の連続値で滑らかに駆動する入力源 (Req: アナログ表情精密操作)。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AnalogBlendShapeInputSource"/> が「analog axis 1 軸 → BlendShape 1 個」の
    /// per-BlendShape 直接マッピングなのに対し、本クラスは「analog axis 1 軸 → Expression 1 個 (= 複数 BlendShape)」を
    /// 一括スケールするための上位レイヤである。LT 半押し→ smile 表情の各 BlendShape が一律 50% で出力される、
    /// といった用途に使う。
    /// </para>
    /// <para>
    /// 構築時に <paramref name="bindings"/> から sourceId → <see cref="IAnalogInputSource"/> 解決と
    /// expressionId → BlendShape 値配列 (mask + 値ペア) を事前計算する。runtime ループでは
    /// 走査と加算のみ行い GC アロケーションを発生させない。
    /// </para>
    /// <para>
    /// <see cref="ContributeMask"/> は全 binding 対象 Expression の BlendShape mask の和集合。
    /// <see cref="TryWriteValues"/> は scalar &gt; 0 の有効 binding が 1 つでもあれば true を返し、
    /// 全 binding が無効なら false (Aggregator 側で空寄与扱い)。
    /// </para>
    /// <para>
    /// <see cref="IRegistryAttachableAnalogConsumer"/> を実装し、<see cref="AttachRegistry"/> で渡された registry の
    /// <c>{slug}:{SourceId}</c> を購読して、Replace / Unregister 通知に追従して読む先の source を差し替える
    /// （Timeline / REC の乗っ取りが BlendShape 出力まで届くための経路）。Attach しない限り従来どおり構築時の source を読む。
    /// </para>
    /// </remarks>
    public sealed class AnalogExpressionInputSource : ValueProviderInputSourceBase, IRegistryAttachableAnalogConsumer, ISuppressionAwareExpressionWeightSource, IExpressionSuppressible, IBlendCoverageSource
    {
        /// <summary>本ソースの予約識別子。binding の slug と合わせて <c>&lt;slug&gt;:analog</c> で登録される。</summary>
        public const string ReservedId = "analog";

        private readonly ResolvedBinding[] _resolvedBindings;
        private readonly BitArray _contributeMask;
        private readonly float[] _outputCache;

        // 下から寄せるモード（HID-544。InputSystem の Overlay 行）。直前の TryWriteValues の補間率を持つ。
        private readonly bool _blendFromLower;
        private readonly float[] _coverageCache;

        private IInputSourceRegistry _attachedRegistry;
        private int _attachGeneration;
        private ExpressionSuppressionState _suppression;

        /// <summary>
        /// <see cref="AnalogExpressionInputSource"/> を構築する。
        /// </summary>
        /// <param name="id">入力源識別子。</param>
        /// <param name="blendShapeCount">書込む BlendShape 個数 (&gt;= 0)。</param>
        /// <param name="blendShapeNames">BlendShape 名配列。expressionId 解決時に使用。</param>
        /// <param name="profile">Expression 検索元 <see cref="FacialProfile"/>。</param>
        /// <param name="sources">sourceId → <see cref="IAnalogInputSource"/> の辞書。</param>
        /// <param name="bindings">analog expression バインディング集合。</param>
        public AnalogExpressionInputSource(
            InputSourceId id,
            int blendShapeCount,
            IReadOnlyList<string> blendShapeNames,
            FacialProfile profile,
            IReadOnlyDictionary<string, IAnalogInputSource> sources,
            IReadOnlyList<AnalogExpressionBinding> bindings)
            : this(id, blendShapeCount, blendShapeNames, profile, sources, bindings, blendFromLower: false)
        {
        }

        /// <summary>
        /// <see cref="AnalogExpressionInputSource"/> を構築する。
        /// </summary>
        /// <param name="id">入力源識別子。</param>
        /// <param name="blendShapeCount">書込む BlendShape 個数 (&gt;= 0)。</param>
        /// <param name="blendShapeNames">BlendShape 名配列。expressionId 解決時に使用。</param>
        /// <param name="profile">Expression 検索元 <see cref="FacialProfile"/>。</param>
        /// <param name="sources">sourceId → <see cref="IAnalogInputSource"/> の辞書。</param>
        /// <param name="bindings">analog expression バインディング集合。</param>
        /// <param name="blendFromLower">
        /// true なら下のレイヤーの値から Expression へ入力値の割合で寄せる（HID-544。InputSystem の Overlay 行）。
        /// 出力値は今までと同じ「Expression × 入力値」で、BlendShape ごとの補間率（入力値）を
        /// <see cref="IBlendCoverageSource"/> として出す。false なら Expression × 入力値で置き換える（Analog 行）。
        /// </param>
        /// <param name="activeExpressionProvider">
        /// レイヤーのアクティブな表情を返す provider。<paramref name="blendFromLower"/> が true のとき、
        /// アクティブな表情の <see cref="Expression.OverlayOverrides"/> で重ねる Expression を差し替える（HID-544）。null なら差し替えない。
        /// </param>
        public AnalogExpressionInputSource(
            InputSourceId id,
            int blendShapeCount,
            IReadOnlyList<string> blendShapeNames,
            FacialProfile profile,
            IReadOnlyDictionary<string, IAnalogInputSource> sources,
            IReadOnlyList<AnalogExpressionBinding> bindings,
            bool blendFromLower,
            IActiveExpressionProvider activeExpressionProvider = null)
            : base(id, blendShapeCount)
        {
            if (blendShapeNames == null) throw new ArgumentNullException(nameof(blendShapeNames));
            if (sources == null) throw new ArgumentNullException(nameof(sources));
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));

            _contributeMask = new BitArray(blendShapeCount);
            _outputCache = blendShapeCount == 0 ? Array.Empty<float>() : new float[blendShapeCount];
            _blendFromLower = blendFromLower;
            _coverageCache = blendFromLower && blendShapeCount > 0 ? new float[blendShapeCount] : Array.Empty<float>();

            // 名前 → index の逆引きマップ。
            var nameToIndex = new Dictionary<string, int>(blendShapeNames.Count, StringComparer.Ordinal);
            for (int i = 0; i < blendShapeNames.Count; i++)
            {
                var name = blendShapeNames[i];
                if (string.IsNullOrEmpty(name)) continue;
                if (!nameToIndex.ContainsKey(name)) nameToIndex[name] = i;
            }

            var resolved = new List<ResolvedBinding>(bindings.Count);
            for (int i = 0; i < bindings.Count; i++)
            {
                var b = bindings[i];
                if (string.IsNullOrEmpty(b.SourceId) || string.IsNullOrEmpty(b.ExpressionId))
                {
                    continue;
                }

                if (!sources.TryGetValue(b.SourceId, out var source) || source == null)
                {
                    Debug.LogWarning(
                        $"[AnalogExpressionInputSource] source '{b.SourceId}' not registered " +
                        $"(expressionId='{b.ExpressionId}'). Binding skipped.");
                    continue;
                }

                Expression? expr = profile.FindExpressionById(b.ExpressionId);
                if (!expr.HasValue)
                {
                    Debug.LogWarning(
                        $"[AnalogExpressionInputSource] expression '{b.ExpressionId}' not found in profile " +
                        $"(sourceId='{b.SourceId}'). Binding skipped.");
                    continue;
                }

                var bsValues = expr.Value.BlendShapeValues.Span;
                var indexList = new List<int>(bsValues.Length);
                var valueList = new List<float>(bsValues.Length);
                for (int v = 0; v < bsValues.Length; v++)
                {
                    if (!nameToIndex.TryGetValue(bsValues[v].Name, out int idx))
                    {
                        continue;
                    }
                    indexList.Add(idx);
                    valueList.Add(bsValues[v].Value);
                    _contributeMask[idx] = true;
                }

                // 表情ごとの Overlay の差し替え（HID-544）は下から寄せるモードだけ。置き換えモードで差し替え先の
                // BlendShape を mask に足すと、差し替えていない間それらを 0 で置き換えてしまうため。
                OverlayShapeSelector selector = blendFromLower
                    ? OverlayShapeSelector.TryCreate(
                        b.ExpressionId, profile, nameToIndex, blendShapeCount, activeExpressionProvider, _contributeMask)
                    : null;

                resolved.Add(new ResolvedBinding(
                    sourceId: b.SourceId,
                    expressionId: b.ExpressionId,
                    source: source,
                    sourceAxis: Math.Max(0, b.SourceAxis),
                    scale: b.Scale,
                    responseCurve: b.ResponseCurve,
                    blendShapeIndices: indexList.ToArray(),
                    blendShapeValues: valueList.ToArray(),
                    selector: selector));
            }

            _resolvedBindings = resolved.Count == 0
                ? Array.Empty<ResolvedBinding>()
                : resolved.ToArray();
        }

        /// <inheritdoc />
        public override BitArray ContributeMask => _contributeMask;

        /// <inheritdoc />
        public bool IsRegistryAttached => _attachedRegistry != null;

        /// <inheritdoc />
        public void AttachRegistry(IInputSourceRegistry registry, AdapterSlug slug)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }
            if (slug.Value == null)
            {
                throw new ArgumentException("slug must be initialized.", nameof(slug));
            }

            if (ReferenceEquals(_attachedRegistry, registry))
            {
                return;
            }

            if (_attachedRegistry != null)
            {
                DetachRegistry();
            }

            _attachedRegistry = registry;
            int generation = ++_attachGeneration;

            for (int i = 0; i < _resolvedBindings.Length; i++)
            {
                ResolvedBinding binding = _resolvedBindings[i];
                string key = slug.Value + ":" + binding.SourceId;
                registry.Subscribe(key, notified =>
                {
                    // Detach / 再 Attach 後に届く旧世代の通知は無視する（Unsubscribe が無いため世代番号で no-op 化）。
                    if (generation != _attachGeneration)
                    {
                        return;
                    }

                    if (notified == null)
                    {
                        binding.Source = binding.OriginalSource;
                        return;
                    }

                    if (notified is IAnalogInputSource analog)
                    {
                        binding.Source = analog;
                    }
                });
            }
        }

        /// <inheritdoc />
        public void DetachRegistry()
        {
            if (_attachedRegistry == null)
            {
                return;
            }

            _attachGeneration++;
            _attachedRegistry = null;

            for (int i = 0; i < _resolvedBindings.Length; i++)
            {
                ResolvedBinding binding = _resolvedBindings[i];
                binding.Source = binding.OriginalSource;
            }
        }

        /// <inheritdoc />
        /// <remarks>表情ごとの Overlay の差し替え（HID-544）のクロスフェードを進める。</remarks>
        public override void Tick(float deltaTime)
        {
            for (int i = 0; i < _resolvedBindings.Length; i++)
            {
                _resolvedBindings[i].Selector?.Advance(deltaTime);
            }
        }

        /// <inheritdoc />
        public override bool TryWriteValues(Span<float> output)
        {
            int resolvedCount = _resolvedBindings.Length;
            if (resolvedCount == 0)
            {
                return false;
            }

            Span<float> cache = _outputCache;
            cache.Clear();
            Span<float> coverage = _coverageCache;
            coverage.Clear();

            bool anyContribution = false;
            for (int i = 0; i < resolvedCount; i++)
            {
                var rb = _resolvedBindings[i];
                if (!TryEvaluateScalar(rb, out float scalar)) continue;
                if (scalar <= 0f) continue;

                OverlayShapeSelector selector = rb.Selector;

                // 抑止リスト (HID-531): 止められているぶんだけ弱める。Overlay 行の Expression を止める抑止は全体に効く。
                bool hasSuppression = _suppression != null && _suppression.HasAny;
                if (hasSuppression)
                {
                    scalar *= 1f - _suppression.GetFactor(rb.ExpressionId);
                    if (scalar <= 0f) continue;
                }

                if (selector != null)
                {
                    // 表情ごとの Overlay の差し替え（HID-544）: 今の形に残っている各 Expression に、それぞれの抑止を効かせる。
                    selector.EnsureInitialized();
                    if (selector.Accumulate(cache, coverage, scalar, hasSuppression ? _suppression : null, rb.ExpressionId))
                    {
                        anyContribution = true;
                    }
                    continue;
                }

                anyContribution = true;

                var indices = rb.BlendShapeIndices;
                var values = rb.BlendShapeValues;
                for (int k = 0; k < indices.Length; k++)
                {
                    cache[indices[k]] += values[k] * scalar;
                }

                if (_blendFromLower)
                {
                    for (int k = 0; k < indices.Length; k++)
                    {
                        coverage[indices[k]] += scalar;
                    }
                }
            }

            if (!anyContribution)
            {
                return false;
            }

            int copyLen = output.Length < cache.Length ? output.Length : cache.Length;
            for (int i = 0; i < copyLen; i++)
            {
                output[i] = cache[i];
            }

            return true;
        }

        /// <inheritdoc />
        public void SetExpressionSuppression(ExpressionSuppressionState suppression)
        {
            _suppression = suppression;
        }

        /// <inheritdoc />
        public bool ProvidesBlendCoverage => _blendFromLower;

        /// <inheritdoc />
        /// <remarks>
        /// 補間率は binding ごとの入力値（応答カーブ・抑止の適用後）を、その Expression の BlendShape に足したもの。
        /// 値 0 のキーにも補間率が付くので、0 のキーは下の値から入力値の割合で 0 へ寄る。
        /// </remarks>
        public void WriteBlendCoverage(Span<float> coverage)
        {
            if (!_blendFromLower)
            {
                return;
            }

            int len = coverage.Length < _coverageCache.Length ? coverage.Length : _coverageCache.Length;
            for (int i = 0; i < len; i++)
            {
                coverage[i] = _coverageCache[i];
            }
        }

        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度を返す (HID-530)。
        /// binding ごとの <c>curve(入力) × scale</c> を足し、0..1 に収める（BlendShape 値に掛けるのと同じ値）。
        /// 読み先は REC / Timeline が差し替えた入力にも追従する。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="weight">適用度 (0..1)。binding が無ければ 0。</param>
        /// <returns>この入力源に <paramref name="expressionId"/> の binding があれば true。</returns>
        public bool TryGetExpressionWeight(string expressionId, out float weight)
        {
            return TryGetExpressionWeightCore(expressionId, null, out weight);
        }

        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度を、Overlay の差し替え元（Overlay 行の Expression）に掛かる抑止を
        /// 差し引いて返す（HID-544）。差し替え中に差し替え元が止められれば、差し替え先の目線バイアス等も止まる。
        /// <paramref name="expressionId"/> 自身の抑止は差し引かない（呼び出し側が掛ける）。
        /// </summary>
        public bool TryGetSuppressedExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight)
        {
            return TryGetExpressionWeightCore(expressionId, suppression, out weight);
        }

        private bool TryGetExpressionWeightCore(string expressionId, ExpressionSuppressionState suppression, out float weight)
        {
            weight = 0f;
            if (expressionId == null)
            {
                return false;
            }

            bool found = false;
            float sum = 0f;
            for (int i = 0; i < _resolvedBindings.Length; i++)
            {
                var rb = _resolvedBindings[i];
                OverlayShapeSelector selector = rb.Selector;
                if (selector == null)
                {
                    if (!string.Equals(rb.ExpressionId, expressionId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    found = true;
                    if (TryEvaluateScalar(rb, out float plain) && plain > 0f)
                    {
                        sum += plain;
                    }
                    continue;
                }

                // 表情ごとの Overlay の差し替え（HID-544）があれば、今の形のうちその Expression の形が占める割合を掛ける。
                // 目線バイアス等が、BlendShape と同じ速さで差し替え先へ移るようにするため。
                if (!selector.ContainsExpression(expressionId))
                {
                    continue;
                }

                found = true;
                selector.EnsureInitialized();
                if (TryEvaluateScalar(rb, out float scalar) && scalar > 0f)
                {
                    // 差し替え先には、差し替え元（Overlay 行の Expression）の抑止も効かせる（TryWriteValues と同じ）。
                    if (suppression != null && suppression.HasAny
                        && !string.Equals(rb.ExpressionId, expressionId, StringComparison.Ordinal))
                    {
                        scalar *= 1f - suppression.GetFactor(rb.ExpressionId);
                    }

                    sum += scalar * selector.GetShare(expressionId);
                }
            }

            weight = sum > 1f ? 1f : sum;
            return found;
        }

        // binding の入力を読み、応答カーブと scale を掛けた値を返す。読めなければ false。
        private static bool TryEvaluateScalar(ResolvedBinding rb, out float scalar)
        {
            scalar = 0f;
            var source = rb.Source;
            if (!source.IsValid) return false;
            if (rb.SourceAxis >= source.AxisCount) return false;
            if (!TryReadAxis(source, rb.SourceAxis, out float raw)) return false;

            // analog scalar の負方向は 0 にクランプ (LT/RT は 0..1 を想定)。
            // 応答カーブは入力値に掛ける (REC / Timeline が差し替えた入力にも同じく掛かる)。
            scalar = raw < 0f ? 0f : raw;
            scalar = AnalogResponseCurve.Evaluate(rb.ResponseCurve, scalar);
            scalar *= rb.Scale;
            return true;
        }

        private static bool TryReadAxis(IAnalogInputSource source, int axis, out float value)
        {
            if (axis < 0 || axis >= source.AxisCount)
            {
                value = 0f;
                return false;
            }

            if (source.AxisCount == 1)
            {
                return source.TryReadScalar(out value);
            }

            if (source.AxisCount == 2)
            {
                if (source.TryReadVector2(out float x, out float y))
                {
                    value = axis == 0 ? x : y;
                    return true;
                }
                value = 0f;
                return false;
            }

            Span<float> buf = stackalloc float[source.AxisCount];
            if (source.TryReadAxes(buf))
            {
                value = buf[axis];
                return true;
            }

            value = 0f;
            return false;
        }

        /// <summary>
        /// 構築時に解決した binding。<see cref="Source"/> は registry 通知で差し替わる現在の読み先、
        /// <see cref="OriginalSource"/> は構築時に解決した source（Unregister / Detach で戻す先）。
        /// </summary>
        private sealed class ResolvedBinding
        {
            public readonly string SourceId;
            public readonly string ExpressionId;
            public readonly IAnalogInputSource OriginalSource;
            public readonly int SourceAxis;
            public readonly float Scale;
            public readonly AnimationCurve ResponseCurve;
            public readonly int[] BlendShapeIndices;
            public readonly float[] BlendShapeValues;

            /// <summary>表情ごとの Overlay の差し替えがあれば、今の形を決める selector（HID-544）。無ければ null。</summary>
            public readonly OverlayShapeSelector Selector;

            public IAnalogInputSource Source;

            public ResolvedBinding(
                string sourceId,
                string expressionId,
                IAnalogInputSource source,
                int sourceAxis,
                float scale,
                AnimationCurve responseCurve,
                int[] blendShapeIndices,
                float[] blendShapeValues,
                OverlayShapeSelector selector)
            {
                Selector = selector;
                SourceId = sourceId;
                ExpressionId = expressionId;
                OriginalSource = source;
                Source = source;
                SourceAxis = sourceAxis;
                Scale = scale;
                ResponseCurve = responseCurve;
                BlendShapeIndices = blendShapeIndices;
                BlendShapeValues = blendShapeValues;
            }
        }
    }

    /// <summary>
    /// <see cref="AnalogExpressionInputSource"/> 構築時に渡す Domain レベルの宣言的バインディング。
    /// </summary>
    public readonly struct AnalogExpressionBinding
    {
        public string SourceId { get; }
        public int SourceAxis { get; }
        public string ExpressionId { get; }
        public float Scale { get; }

        /// <summary>
        /// 入力値に掛ける応答カーブ (HID-427)。null またはキーが無ければ入力をそのまま使う。
        /// <see cref="Scale"/> より先に掛ける。
        /// </summary>
        public AnimationCurve ResponseCurve { get; }

        public AnalogExpressionBinding(string sourceId, int sourceAxis, string expressionId, float scale)
            : this(sourceId, sourceAxis, expressionId, scale, null)
        {
        }

        public AnalogExpressionBinding(
            string sourceId,
            int sourceAxis,
            string expressionId,
            float scale,
            AnimationCurve responseCurve)
        {
            SourceId = sourceId ?? string.Empty;
            SourceAxis = sourceAxis;
            ExpressionId = expressionId ?? string.Empty;
            Scale = scale;
            ResponseCurve = responseCurve;
        }
    }
}
