using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.InputSources
{
    /// <summary>
    /// Overlay 行で重ねる Expression の「今の形」を決める（HID-544）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 既定は Overlay 行の Expression の形。<see cref="Expression.OverlayOverrides"/> でこの Expression を差し替える表情が
    /// そのレイヤーで一番上にアクティブなら、差し替え先の形にする。差し替えを持つ表情のレイヤーの priority が高い順に調べる。
    /// </para>
    /// <para>
    /// 形が切り替わるときは、差し替えを持つ表情の遷移時間で線形にクロスフェードする（差し替えに入るときは入る表情の、
    /// 既定に戻るときは抜けた表情の遷移時間）。形は BlendShape index 順の値と「その形に含まれるか（0/1）」の組で持ち、
    /// クロスフェード中は両方を補間する。含まれる度合いは補間率に掛けるので、旧い形にだけある BlendShape は下の値へ戻っていく。
    /// </para>
    /// <para>毎フレームの処理（<see cref="Advance"/>）はヒープ確保をしない。</para>
    /// </remarks>
    internal sealed class OverlayShapeSelector
    {
        private readonly Shape _default;
        private readonly Dictionary<string, Candidate> _candidatesByTriggerId;
        private readonly string[] _triggerLayers;
        private readonly IActiveExpressionProvider _activeProvider;

        // クロスフェードの遷移元の形（割り込まれた遷移では、割り込み時点の混ざった形）。
        private readonly float[] _fromValues;
        private readonly float[] _fromPresence;

        private Shape _target;
        private Shape _from;
        private float _targetDuration;
        private float _elapsed;
        private float _duration;
        private float _progress = 1f;
        private bool _fading;
        private bool _initialized;

        private OverlayShapeSelector(
            Shape defaultShape,
            Dictionary<string, Candidate> candidatesByTriggerId,
            string[] triggerLayers,
            IActiveExpressionProvider activeProvider,
            int blendShapeCount)
        {
            _default = defaultShape;
            _candidatesByTriggerId = candidatesByTriggerId;
            _triggerLayers = triggerLayers;
            _activeProvider = activeProvider;
            _fromValues = new float[blendShapeCount];
            _fromPresence = new float[blendShapeCount];
            _target = defaultShape;
        }

        /// <summary>今向かっている形の Expression id（既定なら Overlay 行の Expression の id）。</summary>
        public string TargetExpressionId => _target.ExpressionId;

        /// <summary><paramref name="expressionId"/> が既定または差し替え先の形として登録されていれば true。</summary>
        public bool ContainsExpression(string expressionId)
        {
            if (string.Equals(_default.ExpressionId, expressionId, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (Candidate candidate in _candidatesByTriggerId.Values)
            {
                if (string.Equals(candidate.Shape.ExpressionId, expressionId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 今の形のうち <paramref name="expressionId"/> の形が占める割合（0..1）。クロスフェード中は進行率で
        /// 遷移元と遷移先に分ける（割り込まれた遷移の遷移元は、直前に向かっていた形として扱う）。
        /// </summary>
        public float GetShare(string expressionId)
        {
            float share = 0f;
            if (string.Equals(_target.ExpressionId, expressionId, StringComparison.Ordinal))
            {
                share += _fading ? _progress : 1f;
            }

            if (_fading && _from != null && string.Equals(_from.ExpressionId, expressionId, StringComparison.Ordinal))
            {
                share += 1f - _progress;
            }

            return share > 1f ? 1f : share;
        }

        /// <summary>
        /// Profile に <paramref name="overlayExpressionId"/> を差し替える表情があれば作る。無ければ null。
        /// 既定の形と差し替え先の形の BlendShape を <paramref name="contributeMask"/> に足す。
        /// </summary>
        public static OverlayShapeSelector TryCreate(
            string overlayExpressionId,
            FacialProfile profile,
            IReadOnlyDictionary<string, int> nameToIndex,
            int blendShapeCount,
            IActiveExpressionProvider activeProvider,
            BitArray contributeMask)
        {
            if (activeProvider == null || string.IsNullOrEmpty(overlayExpressionId))
            {
                return null;
            }

            Expression? overlay = profile.FindExpressionById(overlayExpressionId);
            if (!overlay.HasValue)
            {
                return null;
            }

            Dictionary<string, Candidate> candidates = null;
            var layers = new List<string>();
            var layerPriorities = new List<int>();
            ReadOnlySpan<Expression> expressions = profile.Expressions.Span;
            for (int i = 0; i < expressions.Length; i++)
            {
                Expression trigger = expressions[i];
                if (string.IsNullOrEmpty(trigger.Id)
                    || !trigger.TryGetOverlayOverride(overlayExpressionId, out string targetId))
                {
                    continue;
                }

                Expression? target = profile.FindExpressionById(targetId);
                if (!target.HasValue)
                {
                    Debug.LogWarning(
                        $"[OverlayShapeSelector] 表情 '{trigger.Name}' の Overlay の差し替え先 '{targetId}'（'{overlayExpressionId}' の差し替え）が Profile にありません。"
                        + "この差し替えは無視します。");
                    continue;
                }

                candidates ??= new Dictionary<string, Candidate>(StringComparer.Ordinal);
                if (candidates.ContainsKey(trigger.Id))
                {
                    continue;
                }

                candidates.Add(trigger.Id, new Candidate(
                    BuildShape(target.Value, nameToIndex, blendShapeCount, contributeMask),
                    trigger.TransitionDuration));

                // 削除・改名済みのレイヤーを指す表情は有効レイヤーへフォールバックして動くので、判定も有効レイヤーで行う。
                string triggerLayer = profile.GetEffectiveLayer(trigger) ?? string.Empty;
                if (layers.Contains(triggerLayer))
                {
                    continue;
                }

                int priority = FindLayerPriority(profile, triggerLayer);
                int insertAt = layers.Count;
                while (insertAt > 0 && layerPriorities[insertAt - 1] < priority)
                {
                    insertAt--;
                }
                layers.Insert(insertAt, triggerLayer);
                layerPriorities.Insert(insertAt, priority);
            }

            if (candidates == null)
            {
                return null;
            }

            Shape defaultShape = BuildShape(overlay.Value, nameToIndex, blendShapeCount, contributeMask);
            return new OverlayShapeSelector(defaultShape, candidates, layers.ToArray(), activeProvider, blendShapeCount);
        }

        /// <summary>
        /// アクティブな表情から向かう形を決め、クロスフェードを <paramref name="deltaTime"/> 秒進める。
        /// 最初の呼び出しはクロスフェードせずに向かう形にする。
        /// </summary>
        public void Advance(float deltaTime)
        {
            Resolve(out Shape desired, out float desiredDuration);

            if (!_initialized)
            {
                _initialized = true;
                _target = desired;
                _targetDuration = desiredDuration;
                _fading = false;
                _progress = 1f;
                return;
            }

            if (!ReferenceEquals(desired, _target))
            {
                // 今の混ざった形を遷移元として残す（クロスフェード中でなければ今の遷移先の形そのもの）。
                float[] toValues = _target.Values;
                float[] toPresence = _target.Presence;
                for (int i = 0; i < _fromValues.Length; i++)
                {
                    if (_fading)
                    {
                        _fromValues[i] += (toValues[i] - _fromValues[i]) * _progress;
                        _fromPresence[i] += (toPresence[i] - _fromPresence[i]) * _progress;
                    }
                    else
                    {
                        _fromValues[i] = toValues[i];
                        _fromPresence[i] = toPresence[i];
                    }
                }

                // 差し替えに入るときは入る表情の、既定に戻るときは抜けた表情の遷移時間。
                _duration = ReferenceEquals(desired, _default) ? _targetDuration : desiredDuration;
                _from = _target;
                _target = desired;
                _targetDuration = desiredDuration;
                _elapsed = 0f;
                _progress = 0f;
                _fading = true;
            }

            if (!_fading)
            {
                return;
            }

            _elapsed += deltaTime > 0f ? deltaTime : 0f;
            float t = _duration > 0f ? _elapsed / _duration : 1f;
            if (t >= 1f)
            {
                t = 1f;
                _fading = false;
                _from = null;
            }
            _progress = t;
        }

        /// <summary>クロスフェード中の遷移元の Expression id。クロスフェード中でなければ null。</summary>
        public string FromExpressionId => _fading && _from != null ? _from.ExpressionId : null;

        /// <summary>
        /// 今の形を <paramref name="values"/> / <paramref name="coverage"/> に足す。遷移元の寄与には
        /// <paramref name="fromScale"/>、遷移先の寄与には <paramref name="targetScale"/> を掛ける（抑止をそれぞれに効かせるため）。
        /// 寄与が残らなければ false。
        /// </summary>
        public bool Accumulate(Span<float> values, Span<float> coverage, float fromScale, float targetScale)
        {
            float targetWeight = (_fading ? _progress : 1f) * targetScale;
            float fromWeight = _fading ? (1f - _progress) * fromScale : 0f;
            if (targetWeight <= 0f && fromWeight <= 0f)
            {
                return false;
            }

            float[] toValues = _target.Values;
            float[] toPresence = _target.Presence;
            int length = values.Length < toValues.Length ? values.Length : toValues.Length;
            bool writeCoverage = coverage.Length >= length;
            for (int i = 0; i < length; i++)
            {
                float v = toValues[i] * targetWeight;
                float p = toPresence[i] * targetWeight;
                if (fromWeight > 0f)
                {
                    // 割り込まれた遷移の遷移元は、割り込み時点の混ざった形（_fromValues）を使う。
                    v += _fromValues[i] * fromWeight;
                    p += _fromPresence[i] * fromWeight;
                }

                values[i] += v;
                if (writeCoverage)
                {
                    coverage[i] += p;
                }
            }

            return true;
        }

        /// <summary>まだ一度も <see cref="Advance"/> していなければ、今の状態に合わせる。</summary>
        public void EnsureInitialized()
        {
            if (!_initialized)
            {
                Advance(0f);
            }
        }

        // 差し替えを持つ表情のレイヤーを priority の高い順に調べ、一番上にアクティブな表情が差し替えを持てばその形。
        private void Resolve(out Shape shape, out float duration)
        {
            for (int i = 0; i < _triggerLayers.Length; i++)
            {
                Expression? active = _activeProvider.TryGetTopActiveExpression(_triggerLayers[i]);
                if (active.HasValue
                    && !string.IsNullOrEmpty(active.Value.Id)
                    && _candidatesByTriggerId.TryGetValue(active.Value.Id, out Candidate candidate))
                {
                    shape = candidate.Shape;
                    duration = candidate.TransitionDuration;
                    return;
                }
            }

            shape = _default;
            duration = 0f;
        }

        private static Shape BuildShape(
            Expression expression,
            IReadOnlyDictionary<string, int> nameToIndex,
            int blendShapeCount,
            BitArray contributeMask)
        {
            var values = new float[blendShapeCount];
            var presence = new float[blendShapeCount];
            ReadOnlySpan<BlendShapeMapping> mappings = expression.BlendShapeValues.Span;
            for (int i = 0; i < mappings.Length; i++)
            {
                if (!nameToIndex.TryGetValue(mappings[i].Name, out int index) || index >= blendShapeCount)
                {
                    continue;
                }

                values[index] = mappings[i].Value;
                presence[index] = 1f;
                contributeMask[index] = true;
            }

            return new Shape(expression.Id, values, presence);
        }

        private static int FindLayerPriority(FacialProfile profile, string layerName)
        {
            ReadOnlySpan<LayerDefinition> layers = profile.Layers.Span;
            for (int i = 0; i < layers.Length; i++)
            {
                if (string.Equals(layers[i].Name, layerName, StringComparison.Ordinal))
                {
                    return layers[i].Priority;
                }
            }

            return int.MinValue;
        }

        private sealed class Shape
        {
            public readonly string ExpressionId;
            public readonly float[] Values;
            public readonly float[] Presence;

            public Shape(string expressionId, float[] values, float[] presence)
            {
                ExpressionId = expressionId;
                Values = values;
                Presence = presence;
            }
        }

        private readonly struct Candidate
        {
            public readonly Shape Shape;
            public readonly float TransitionDuration;

            public Candidate(Shape shape, float transitionDuration)
            {
                Shape = shape;
                TransitionDuration = transitionDuration;
            }
        }
    }
}
