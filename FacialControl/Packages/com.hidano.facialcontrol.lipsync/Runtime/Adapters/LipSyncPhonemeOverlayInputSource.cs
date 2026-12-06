using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.LipSync.Adapters
{
    /// <summary>
    /// uLipSync の 1 音素ぶんの口形を出す入力源（ソース id <c>&lt;binding slug&gt;:&lt;音素 id の小文字&gt;</c>）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 出力は「口形 × 音素 weight × 音量」。口形は次の順で決まる（HID-533）。
    /// </para>
    /// <list type="number">
    /// <item>アクティブな表情が <see cref="Expression.PhonemeOverrides"/> でこの音素を別の表情に差し替えていれば、その表情の口形</item>
    /// <item>それ以外は binding の音素ごとの既定の口形（音素に割り当てた Expression）</item>
    /// </list>
    /// <para>
    /// 使っている口形の Expression が抑止リスト（<see cref="Expression.SuppressedExpressionIds"/>）で止められていれば、
    /// 抑止係数ぶん出力を弱め、係数 1 で出力しない。無音のフレームは出力しない（押さえ込み中は押さえ込み対象に 0 を書く）。
    /// 毎フレームの処理はヒープ確保をしない。
    /// </para>
    /// </remarks>
    public sealed class LipSyncPhonemeOverlayInputSource : ValueProviderInputSourceBase, IExpressionSuppressible
    {
        /// <summary>
        /// 音素のソース id（<c>&lt;binding slug&gt;:&lt;音素 id の小文字&gt;</c>。既定 slug・音素 A なら <c>lipsync:a</c>）を作る。
        /// </summary>
        public static string ComposeId(string bindingSlug, string phonemeId)
        {
            return bindingSlug + ":" + ToSubId(phonemeId);
        }

        /// <summary>音素 id からソース id の後半（小文字）を作る。</summary>
        public static string ToSubId(string phonemeId)
        {
            return (phonemeId ?? string.Empty).ToLowerInvariant();
        }

        // provider が出す合成値（uLipSync 委譲後の volume × phoneme weight × snapshot）の総和が
        // この閾値を下回るフレームはレイヤー合成に乗せない。無音時に下位レイヤーを上書きしない契約。
        public const float SilenceThreshold = 1e-4f;

        // ContributeMask に取り込む閾値（ULipSyncProvider.ContributeThreshold と同値で整合）。
        private const float MaskThreshold = 1e-4f;

        private readonly string _phonemeId;
        private readonly ULipSyncProvider _provider;
        private readonly BitArray _defaultContributeMask;

        // 押さえ込み（ULipSyncProvider.SuppressActive）中に使う mask。
        // 発話あり: 音素の mask ∪ SuppressMask、無音: SuppressMask のみ（0 を書く）。
        private readonly BitArray _defaultContributeMaskWithSuppress;
        private readonly BitArray _suppressOnlyMask;
        private readonly float[] _scratch;
        private readonly bool _phonemeRegistered;

        private readonly string _defaultExpressionId;
        private readonly IActiveExpressionProvider _activeProvider;
        private readonly Dictionary<string, ResolvedOverride> _overridesByTriggerId;
        private readonly string[] _overrideLayers;
        private ExpressionSuppressionState _suppression;
        private BitArray _currentContributeMask;

        public LipSyncPhonemeOverlayInputSource(
            InputSourceId id,
            string phonemeId,
            ULipSyncProvider provider,
            int blendShapeCount)
            : this(id, phonemeId, provider, blendShapeCount, null, null, null)
        {
        }

        /// <param name="id">ソース id。</param>
        /// <param name="phonemeId">uLipSync の音素 id。</param>
        /// <param name="provider">音素 weight × 音量を出す provider。</param>
        /// <param name="blendShapeCount">BlendShape 数。</param>
        /// <param name="defaultExpressionId">既定の口形の Expression id（抑止の判定に使う）。null 可。</param>
        /// <param name="overrides">表情ごとの口形の差し替え。先に並んだもののレイヤーを先に調べる。null 可。</param>
        /// <param name="activeProvider">レイヤーのアクティブな表情を返す provider。null なら差し替えを行わない。</param>
        public LipSyncPhonemeOverlayInputSource(
            InputSourceId id,
            string phonemeId,
            ULipSyncProvider provider,
            int blendShapeCount,
            string defaultExpressionId,
            IReadOnlyList<PhonemeOverrideShape> overrides,
            IActiveExpressionProvider activeProvider)
            : base(id, blendShapeCount)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            _phonemeId = phonemeId;
            _provider = provider;
            _scratch = new float[blendShapeCount];
            _phonemeRegistered = provider.TryGetPhonemeIndex(phonemeId, out _);
            _defaultContributeMask = _phonemeRegistered
                ? ResolveContributeMask(provider, phonemeId, blendShapeCount)
                : new BitArray(blendShapeCount, false);
            _currentContributeMask = _defaultContributeMask;
            _suppressOnlyMask = provider.HasSuppressIndices ? provider.SuppressMask : null;
            _defaultContributeMaskWithSuppress = Union(_defaultContributeMask, _suppressOnlyMask);
            _defaultExpressionId = string.IsNullOrEmpty(defaultExpressionId) ? null : defaultExpressionId;
            _activeProvider = activeProvider;

            if (overrides == null || overrides.Count == 0)
            {
                _overridesByTriggerId = null;
                _overrideLayers = Array.Empty<string>();
                return;
            }

            _overridesByTriggerId = new Dictionary<string, ResolvedOverride>(overrides.Count, StringComparer.Ordinal);
            var layers = new List<string>();
            for (int i = 0; i < overrides.Count; i++)
            {
                PhonemeOverrideShape shape = overrides[i];
                if (string.IsNullOrEmpty(shape.TriggerExpressionId)
                    || shape.Weights == null
                    || _overridesByTriggerId.ContainsKey(shape.TriggerExpressionId))
                {
                    continue;
                }

                _overridesByTriggerId.Add(
                    shape.TriggerExpressionId,
                    ResolvedOverride.Build(shape, blendShapeCount, _suppressOnlyMask));
                string layer = shape.TriggerLayer ?? string.Empty;
                if (!layers.Contains(layer))
                {
                    layers.Add(layer);
                }
            }

            _overrideLayers = layers.ToArray();
        }

        /// <summary>音素 id。</summary>
        public string PhonemeId => _phonemeId;

        public override BitArray ContributeMask => _currentContributeMask;

        /// <inheritdoc />
        public void SetExpressionSuppression(ExpressionSuppressionState suppression)
        {
            _suppression = suppression;
        }

        public override bool TryWriteValues(Span<float> output)
        {
            if (!_phonemeRegistered)
            {
                return false;
            }

            bool overridden = TryResolveOverride(out ResolvedOverride overrideEntry);
            string effectiveExpressionId = overridden ? overrideEntry.TargetExpressionId : _defaultExpressionId;
            float suppressFactor = effectiveExpressionId != null && _suppression != null
                ? _suppression.GetFactor(effectiveExpressionId)
                : 0f;
            if (suppressFactor >= 1f)
            {
                return false;
            }

            Span<float> scratch = _scratch;
            scratch.Clear();
            bool composed = overridden
                ? _provider.TryComposePhonemeWeights(_phonemeId, overrideEntry.Weights, scratch)
                : _provider.TryComposePhonemeWeights(_phonemeId, scratch);
            if (!composed)
            {
                return false;
            }

            float keep = suppressFactor > 0f ? 1f - suppressFactor : 1f;
            float sum = 0f;
            for (int i = 0; i < scratch.Length; i++)
            {
                scratch[i] *= keep;
                sum += scratch[i];
            }

            bool suppressing = _suppressOnlyMask != null && _provider.SuppressActive;
            if (sum < SilenceThreshold)
            {
                if (!suppressing)
                {
                    return false;
                }

                // 無音でも押さえ込み対象には 0 を書き、下位レイヤー（キャプチャ）の口を止める。
                int clearLength = output.Length < scratch.Length ? output.Length : scratch.Length;
                output.Slice(0, clearLength).Clear();
                _currentContributeMask = _suppressOnlyMask;
                return true;
            }

            int copyLength = output.Length < scratch.Length ? output.Length : scratch.Length;
            for (int i = 0; i < copyLength; i++)
            {
                output[i] = scratch[i];
            }

            if (overridden)
            {
                _currentContributeMask = suppressing ? overrideEntry.MaskWithSuppress : overrideEntry.Mask;
            }
            else
            {
                _currentContributeMask = suppressing ? _defaultContributeMaskWithSuppress : _defaultContributeMask;
            }

            return true;
        }

        /// <summary>
        /// 差し替えを持つ表情のレイヤーを順に調べ、そのレイヤーのアクティブな表情がこの音素を差し替えていれば返す。
        /// Dictionary の参照だけでヒープ確保をしない。
        /// </summary>
        private bool TryResolveOverride(out ResolvedOverride overrideEntry)
        {
            overrideEntry = default;
            if (_overridesByTriggerId == null || _activeProvider == null)
            {
                return false;
            }

            for (int i = 0; i < _overrideLayers.Length; i++)
            {
                Expression? active = _activeProvider.TryGetTopActiveExpression(_overrideLayers[i]);
                if (active.HasValue
                    && !string.IsNullOrEmpty(active.Value.Id)
                    && _overridesByTriggerId.TryGetValue(active.Value.Id, out overrideEntry))
                {
                    return true;
                }
            }

            return false;
        }

        private static BitArray Union(BitArray mask, BitArray other)
        {
            if (other == null)
            {
                return mask;
            }

            var union = new BitArray(mask);
            return union.Or(other);
        }

        private static BitArray ResolveContributeMask(
            ULipSyncProvider provider,
            string phonemeId,
            int blendShapeCount)
        {
            BitArray mask = provider.GetPhonemeContributeMask(phonemeId);
            if (mask == null)
            {
                return new BitArray(blendShapeCount, false);
            }

            if (mask.Length != blendShapeCount)
            {
                throw new ArgumentException(
                    "provider phoneme ContributeMask.Length must match blendShapeCount.",
                    nameof(provider));
            }

            return mask;
        }

        /// <summary>
        /// 差し替え先の口形を BlendShape index 空間の dense 配列へ事前解決したエントリ（毎フレーム 0-alloc で参照する）。
        /// </summary>
        private readonly struct ResolvedOverride
        {
            public readonly string TargetExpressionId;
            public readonly float[] Weights;
            public readonly BitArray Mask;
            public readonly BitArray MaskWithSuppress;

            private ResolvedOverride(string targetExpressionId, float[] weights, BitArray mask, BitArray maskWithSuppress)
            {
                TargetExpressionId = targetExpressionId;
                Weights = weights;
                Mask = mask;
                MaskWithSuppress = maskWithSuppress;
            }

            public static ResolvedOverride Build(PhonemeOverrideShape shape, int blendShapeCount, BitArray suppressMask)
            {
                var weights = new float[blendShapeCount];
                var mask = new BitArray(blendShapeCount, false);
                int length = shape.Weights.Length < blendShapeCount ? shape.Weights.Length : blendShapeCount;
                for (int i = 0; i < length; i++)
                {
                    float w = shape.Weights[i];
                    weights[i] = w;
                    if ((w < 0f ? -w : w) > MaskThreshold)
                    {
                        mask[i] = true;
                    }
                }

                string target = string.IsNullOrEmpty(shape.TargetExpressionId) ? null : shape.TargetExpressionId;
                return new ResolvedOverride(target, weights, mask, Union(mask, suppressMask));
            }
        }
    }

    /// <summary>
    /// 「表情 <see cref="TriggerExpressionId"/> がアクティブな間、この音素の口形を表情 <see cref="TargetExpressionId"/> にする」を
    /// BlendShape index 空間へ解決したもの（<see cref="Expression.PhonemeOverrides"/> 1 件ぶん）。
    /// </summary>
    public readonly struct PhonemeOverrideShape
    {
        public PhonemeOverrideShape(string triggerExpressionId, string triggerLayer, string targetExpressionId, float[] weights)
        {
            TriggerExpressionId = triggerExpressionId;
            TriggerLayer = triggerLayer;
            TargetExpressionId = targetExpressionId;
            Weights = weights;
        }

        /// <summary>差し替えを持つ表情の id。</summary>
        public string TriggerExpressionId { get; }

        /// <summary>差し替えを持つ表情のレイヤー名（アクティブかどうかをこのレイヤーで調べる）。</summary>
        public string TriggerLayer { get; }

        /// <summary>差し替え先の口形を持つ表情の id（抑止の判定に使う）。</summary>
        public string TargetExpressionId { get; }

        /// <summary>差し替え先の口形（BlendShape index 順。0..1）。</summary>
        public float[] Weights { get; }
    }
}
