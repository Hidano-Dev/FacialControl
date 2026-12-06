using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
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
    /// 既定に戻るときは抜けた表情の遷移時間）。今の形は「形ごとの寄与率」（合計 1）で持つ。クロスフェードは、切り替えた時点の
    /// 寄与率から遷移先の形 1 へ進行率で寄せる。割り込まれても各形の寄与率が残るので、適用度（<see cref="GetShare"/>）と
    /// 抑止（<see cref="Accumulate"/>）は形ごとに正しく効く。
    /// </para>
    /// <para>
    /// 各形は値と「その形に含まれるか（1）」を BlendShape ごとに持ち、寄与率を掛けて足す。含まれる度合いは補間率に掛けるので、
    /// 旧い形にだけある BlendShape は下の値へ戻っていく。
    /// </para>
    /// <para>毎フレームの処理（<see cref="Advance"/> / <see cref="Accumulate"/>）はヒープ確保をしない。</para>
    /// </remarks>
    internal sealed class OverlayShapeSelector
    {
        // 0 が既定の形、1 以降が差し替え先の形（差し替えを持つ表情ごと）。
        private readonly Shape[] _shapes;
        private readonly Dictionary<string, Candidate> _candidatesByTriggerId;
        private readonly string[] _triggerLayers;
        private readonly IActiveExpressionProvider _activeProvider;

        private readonly float[] _weights;
        private readonly float[] _fromWeights;

        private int _targetIndex;
        private float _targetDuration;
        private float _elapsed;
        private float _duration;
        private bool _fading;
        private bool _initialized;

        private OverlayShapeSelector(
            Shape[] shapes,
            Dictionary<string, Candidate> candidatesByTriggerId,
            string[] triggerLayers,
            IActiveExpressionProvider activeProvider)
        {
            _shapes = shapes;
            _candidatesByTriggerId = candidatesByTriggerId;
            _triggerLayers = triggerLayers;
            _activeProvider = activeProvider;
            _weights = new float[shapes.Length];
            _fromWeights = new float[shapes.Length];
            _weights[0] = 1f;
        }

        /// <summary>今向かっている形の Expression id（既定なら Overlay 行の Expression の id）。</summary>
        public string TargetExpressionId => _shapes[_targetIndex].ExpressionId;

        /// <summary><paramref name="expressionId"/> が既定または差し替え先の形として登録されていれば true。</summary>
        public bool ContainsExpression(string expressionId)
        {
            for (int i = 0; i < _shapes.Length; i++)
            {
                if (string.Equals(_shapes[i].ExpressionId, expressionId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>今の形のうち <paramref name="expressionId"/> の形が占める割合（0..1）。</summary>
        public float GetShare(string expressionId)
        {
            float share = 0f;
            for (int i = 0; i < _shapes.Length; i++)
            {
                if (_weights[i] > 0f && string.Equals(_shapes[i].ExpressionId, expressionId, StringComparison.Ordinal))
                {
                    share += _weights[i];
                }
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
            var shapes = new List<Shape>();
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

                if (shapes.Count == 0)
                {
                    shapes.Add(BuildShape(overlay.Value, nameToIndex, blendShapeCount, contributeMask));
                }

                candidates.Add(trigger.Id, new Candidate(shapes.Count, trigger.TransitionDuration));
                shapes.Add(BuildShape(target.Value, nameToIndex, blendShapeCount, contributeMask));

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

            return new OverlayShapeSelector(shapes.ToArray(), candidates, layers.ToArray(), activeProvider);
        }

        /// <summary>
        /// アクティブな表情から向かう形を決め、クロスフェードを <paramref name="deltaTime"/> 秒進める。
        /// 最初の呼び出しはクロスフェードせずに向かう形にする。
        /// </summary>
        public void Advance(float deltaTime)
        {
            Resolve(out int desired, out float desiredDuration);

            if (!_initialized)
            {
                _initialized = true;
                SetSole(desired);
                _targetIndex = desired;
                _targetDuration = desiredDuration;
                _fading = false;
                return;
            }

            if (desired != _targetIndex)
            {
                // 切り替えた時点の各形の寄与率から、遷移先の形へ寄せる。
                Array.Copy(_weights, _fromWeights, _weights.Length);
                // 差し替えに入るときは入る表情の、既定に戻るときは抜けた表情の遷移時間。
                _duration = desired == 0 ? _targetDuration : desiredDuration;
                _targetIndex = desired;
                _targetDuration = desiredDuration;
                _elapsed = 0f;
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
                _fading = false;
                SetSole(_targetIndex);
                return;
            }

            for (int i = 0; i < _weights.Length; i++)
            {
                _weights[i] = _fromWeights[i] * (1f - t) + (i == _targetIndex ? t : 0f);
            }
        }

        /// <summary>まだ一度も <see cref="Advance"/> していなければ、今の状態に合わせる。</summary>
        public void EnsureInitialized()
        {
            if (!_initialized)
            {
                Advance(0f);
            }
        }

        /// <summary>
        /// 今の形を <paramref name="values"/> / <paramref name="coverage"/> に <paramref name="scalar"/> 倍で足す。
        /// 形ごとに、その Expression を止める抑止を掛ける（<paramref name="overlayExpressionId"/> の抑止は呼び出し側で掛け済み）。
        /// 寄与が残らなければ false。
        /// </summary>
        public bool Accumulate(
            Span<float> values,
            Span<float> coverage,
            float scalar,
            ExpressionSuppressionState suppression,
            string overlayExpressionId)
        {
            bool hasSuppression = suppression != null && suppression.HasAny;
            bool any = false;
            for (int s = 0; s < _shapes.Length; s++)
            {
                float weight = _weights[s];
                if (weight <= 0f)
                {
                    continue;
                }

                Shape shape = _shapes[s];
                if (hasSuppression && !string.Equals(shape.ExpressionId, overlayExpressionId, StringComparison.Ordinal))
                {
                    weight *= 1f - suppression.GetFactor(shape.ExpressionId);
                    if (weight <= 0f)
                    {
                        continue;
                    }
                }

                float w = weight * scalar;
                int[] indices = shape.Indices;
                float[] shapeValues = shape.Values;
                for (int k = 0; k < indices.Length; k++)
                {
                    int index = indices[k];
                    if (index < values.Length)
                    {
                        values[index] += shapeValues[k] * w;
                    }
                    if (index < coverage.Length)
                    {
                        coverage[index] += w;
                    }
                }

                any = true;
            }

            return any;
        }

        private void SetSole(int index)
        {
            Array.Clear(_weights, 0, _weights.Length);
            _weights[index] = 1f;
        }

        // 差し替えを持つ表情のレイヤーを priority の高い順に調べ、一番上にアクティブな表情が差し替えを持てばその形。
        private void Resolve(out int shapeIndex, out float duration)
        {
            for (int i = 0; i < _triggerLayers.Length; i++)
            {
                Expression? active = _activeProvider.TryGetTopActiveExpression(_triggerLayers[i]);
                if (active.HasValue
                    && !string.IsNullOrEmpty(active.Value.Id)
                    && _candidatesByTriggerId.TryGetValue(active.Value.Id, out Candidate candidate))
                {
                    shapeIndex = candidate.ShapeIndex;
                    duration = candidate.TransitionDuration;
                    return;
                }
            }

            shapeIndex = 0;
            duration = 0f;
        }

        private static Shape BuildShape(
            Expression expression,
            IReadOnlyDictionary<string, int> nameToIndex,
            int blendShapeCount,
            BitArray contributeMask)
        {
            var indices = new List<int>();
            var values = new List<float>();
            ReadOnlySpan<BlendShapeMapping> mappings = expression.BlendShapeValues.Span;
            for (int i = 0; i < mappings.Length; i++)
            {
                if (!nameToIndex.TryGetValue(mappings[i].Name, out int index)
                    || index >= blendShapeCount
                    || indices.Contains(index))
                {
                    continue;
                }

                indices.Add(index);
                values.Add(mappings[i].Value);
                contributeMask[index] = true;
            }

            return new Shape(expression.Id, indices.ToArray(), values.ToArray());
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
            public readonly int[] Indices;
            public readonly float[] Values;

            public Shape(string expressionId, int[] indices, float[] values)
            {
                ExpressionId = expressionId;
                Indices = indices;
                Values = values;
            }
        }

        private readonly struct Candidate
        {
            public readonly int ShapeIndex;
            public readonly float TransitionDuration;

            public Candidate(int shapeIndex, float transitionDuration)
            {
                ShapeIndex = shapeIndex;
                TransitionDuration = transitionDuration;
            }
        }
    }
}
