using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// Expression ごとの「今どれだけ止められているか」(抑止係数 0..1) を持つ (HID-531)。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 抑止係数は <see cref="Expression.SuppressedExpressionIds"/> から決まる。
    /// Expression S の抑止リストに E があるとき、E の抑止係数は S の今の適用度になる
    /// （複数の S が E を止めるときは最大値）。自分自身を止める指定は無視する。
    /// </para>
    /// <para>
    /// Expression を扱う入力源は、出力に「E の適用度 × E の抑止係数」ぶんの E の値を差し引く。
    /// 係数の計算は <see cref="Recompute"/> で 1 フレームに 1 回行う。毎フレーム呼んでもヒープ確保をしない。
    /// </para>
    /// </remarks>
    public sealed class ExpressionSuppressionState
    {
        private readonly Dictionary<string, int> _indexById;
        private readonly string[] _ids;
        private readonly float[] _factors;

        // 抑止リストを持つ Expression（抑止元）と、その止める先の index 列。
        private readonly string[] _suppressorIds;
        private readonly int[][] _suppressedIndices;

        private bool _hasAny;

        /// <summary>
        /// <paramref name="profile"/> の Expression と抑止リストから状態を作る。
        /// </summary>
        /// <param name="profile">対象プロファイル。</param>
        public ExpressionSuppressionState(FacialProfile profile)
            : this(ExtractIds(profile), ExtractTargets(profile))
        {
        }

        /// <summary>
        /// 記録の開始時に固めた下流の設定（<see cref="DownstreamConfigSnapshot"/>）の Expression と抑止リストから状態を作る。
        /// REC の再生（HID-582）が今の Profile を読まずに抑止係数を計算し直すために使う。
        /// </summary>
        /// <param name="snapshot">下流の設定。</param>
        public ExpressionSuppressionState(DownstreamConfigSnapshot snapshot)
            : this(ExtractIds(snapshot), ExtractTargets(snapshot))
        {
        }

        private ExpressionSuppressionState(string[] expressionIds, IReadOnlyList<string>[] suppressedIds)
        {
            _indexById = new Dictionary<string, int>(expressionIds.Length, StringComparer.Ordinal);
            var ids = new List<string>(expressionIds.Length);
            for (int i = 0; i < expressionIds.Length; i++)
            {
                string id = expressionIds[i];
                if (id != null && !_indexById.ContainsKey(id))
                {
                    _indexById.Add(id, ids.Count);
                    ids.Add(id);
                }
            }

            _ids = ids.ToArray();
            _factors = new float[_ids.Length];

            var suppressorIds = new List<string>();
            var suppressedIndices = new List<int[]>();
            var indexBuffer = new List<int>();
            for (int i = 0; i < expressionIds.Length; i++)
            {
                string expressionId = expressionIds[i];
                IReadOnlyList<string> targets = suppressedIds[i];
                if (targets == null || targets.Count == 0 || expressionId == null)
                {
                    continue;
                }

                indexBuffer.Clear();
                for (int t = 0; t < targets.Count; t++)
                {
                    string target = targets[t];
                    if (target == null || string.Equals(target, expressionId, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (_indexById.TryGetValue(target, out int targetIndex) && !indexBuffer.Contains(targetIndex))
                    {
                        indexBuffer.Add(targetIndex);
                    }
                }

                if (indexBuffer.Count == 0)
                {
                    continue;
                }

                suppressorIds.Add(expressionId);
                suppressedIndices.Add(indexBuffer.ToArray());
            }

            _suppressorIds = suppressorIds.ToArray();
            _suppressedIndices = suppressedIndices.ToArray();
        }

        private static string[] ExtractIds(FacialProfile profile)
        {
            var expressions = profile.Expressions.Span;
            var ids = new string[expressions.Length];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = expressions[i].Id;
            }
            return ids;
        }

        private static IReadOnlyList<string>[] ExtractTargets(FacialProfile profile)
        {
            var expressions = profile.Expressions.Span;
            var targets = new IReadOnlyList<string>[expressions.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                targets[i] = expressions[i].SuppressedExpressionIds.ToArray();
            }
            return targets;
        }

        private static string[] ExtractIds(DownstreamConfigSnapshot snapshot)
        {
            if (snapshot == null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var expressions = snapshot.Expressions;
            var ids = new string[expressions.Count];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = expressions[i]?.Id;
            }
            return ids;
        }

        private static IReadOnlyList<string>[] ExtractTargets(DownstreamConfigSnapshot snapshot)
        {
            var expressions = snapshot.Expressions;
            var targets = new IReadOnlyList<string>[expressions.Count];
            for (int i = 0; i < targets.Length; i++)
            {
                targets[i] = expressions[i]?.SuppressedExpressionIds;
            }
            return targets;
        }

        /// <summary>抑止リストを持つ Expression が 1 つでもあるか（無ければ毎フレームの計算を省ける）。</summary>
        public bool HasSuppressors => _suppressorIds.Length > 0;

        /// <summary>直近の <see cref="Recompute"/> で、抑止係数が 0 より大きい Expression が 1 つでもあったか。</summary>
        public bool HasAny => _hasAny;

        /// <summary>
        /// 抑止係数を計算し直す。<paramref name="weightReader"/> は Expression の今の適用度 (0..1) を返す。
        /// </summary>
        /// <param name="weightReader">抑止元の適用度を読む口。</param>
        public void Recompute(IExpressionWeightReader weightReader)
        {
            if (_hasAny)
            {
                Array.Clear(_factors, 0, _factors.Length);
                _hasAny = false;
            }

            if (weightReader == null)
            {
                return;
            }

            for (int s = 0; s < _suppressorIds.Length; s++)
            {
                float weight = weightReader.ReadExpressionWeight(_suppressorIds[s]);
                if (!(weight > 0f))
                {
                    continue;
                }
                if (weight > 1f)
                {
                    weight = 1f;
                }

                int[] targets = _suppressedIndices[s];
                for (int t = 0; t < targets.Length; t++)
                {
                    if (weight > _factors[targets[t]])
                    {
                        _factors[targets[t]] = weight;
                        _hasAny = true;
                    }
                }
            }
        }

        /// <summary>
        /// <paramref name="expressionId"/> の抑止係数 (0..1) を返す。Profile に無い id は 0。
        /// </summary>
        public float GetFactor(string expressionId)
        {
            if (!_hasAny || expressionId == null || !_indexById.TryGetValue(expressionId, out int index))
            {
                return 0f;
            }
            return _factors[index];
        }

        /// <summary>
        /// テスト・診断用: 抑止係数を直接書く。次の <see cref="Recompute"/> で上書きされる。
        /// </summary>
        public void SetFactorForTesting(string expressionId, float factor)
        {
            if (expressionId == null || !_indexById.TryGetValue(expressionId, out int index))
            {
                return;
            }
            _factors[index] = factor < 0f ? 0f : (factor > 1f ? 1f : factor);
            if (_factors[index] > 0f)
            {
                _hasAny = true;
            }
        }
    }

    /// <summary>
    /// <see cref="ExpressionSuppressionState.Recompute"/> が抑止元の適用度を読むための口。
    /// </summary>
    public interface IExpressionWeightReader
    {
        /// <summary><paramref name="expressionId"/> の今の適用度 (0..1)。扱う入力源が無ければ 0。</summary>
        float ReadExpressionWeight(string expressionId);
    }
}
