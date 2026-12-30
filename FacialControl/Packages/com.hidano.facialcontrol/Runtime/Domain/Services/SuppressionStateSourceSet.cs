using System.Collections.Generic;
using Hidano.FacialControl.Domain.Interfaces;

namespace Hidano.FacialControl.Domain.Services
{
    /// <summary>
    /// レイヤー入力源ではなく、抑制の計算にだけ加える状態入力源の集合（HID-297 / HID-546。Play の Timeline の state sink 等）。
    /// </summary>
    /// <remarks>
    /// <para>状態入力源は Aggregator に Tick されないので、<see cref="Tick"/> で 1 フレームに 1 回進める
    /// （Edit プレビューでレイヤーへ後付けした state sink と同じ進み方）。その適用度を抑止リスト（HID-531）の抑止元と、
    /// 適用度の問い合わせ（目線バイアス等）に入れる。値を出さないので差し替え元の抑止は無く、生の適用度を使う。</para>
    /// <para>毎フレームの <see cref="Tick"/> / <see cref="AccumulateWeight"/> / <see cref="AccumulateRecordedWeight"/> は
    /// ヒープ確保しない。メインスレッド専用。</para>
    /// </remarks>
    public sealed class SuppressionStateSourceSet
    {
        private readonly List<ExpressionTriggerInputSourceBase> _sources = new List<ExpressionTriggerInputSourceBase>();

        /// <summary>登録されている状態入力源の数。</summary>
        public int Count => _sources.Count;

        /// <summary><paramref name="index"/> 番目の状態入力源（登録順）。</summary>
        public ExpressionTriggerInputSourceBase this[int index] => _sources[index];

        /// <summary>状態入力源を加える。null と登録済みのものは何もしない。</summary>
        public void Add(ExpressionTriggerInputSourceBase source)
        {
            if (source != null && !_sources.Contains(source))
            {
                _sources.Add(source);
            }
        }

        /// <summary><see cref="Add"/> の逆操作。取り除いた場合 true。未登録・null は false。</summary>
        public bool Remove(ExpressionTriggerInputSourceBase source)
        {
            return source != null && _sources.Remove(source);
        }

        /// <summary>すべて取り除く。</summary>
        public void Clear()
        {
            _sources.Clear();
        }

        /// <summary>
        /// 状態入力源を 1 フレーム分進める。<paramref name="registry"/> にレイヤー入力源としても入っているもの
        /// （Aggregator が Tick する）は二重に進めない。
        /// </summary>
        public void Tick(float deltaTime, LayerInputSourceRegistry registry)
        {
            for (int i = 0; i < _sources.Count; i++)
            {
                ExpressionTriggerInputSourceBase source = _sources[i];
                if (!Contains(registry, source))
                {
                    source.Tick(deltaTime);
                }
            }
        }

        /// <summary>
        /// 状態入力源の <paramref name="expressionId"/> の適用度を、<paramref name="weight"/> との最大値にする。
        /// 適用度は <see cref="IExpressionWeightSource"/> として読む（Timeline の state sink は再生器の値を返す）。
        /// 適用度が 0 の状態入力源は「扱う」に数えない（状態入力源は Profile の全表情に答えるので、数えると
        /// どの入力源も扱わない表情まで true になる）。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="found">ここまでに扱う入力源が見つかっていたか。</param>
        /// <param name="weight">ここまでの最大の適用度。状態入力源の値が大きければ置き換える。</param>
        /// <returns><paramref name="found"/>、またはどれかの状態入力源が <paramref name="expressionId"/> を扱うなら true。</returns>
        public bool AccumulateWeight(string expressionId, bool found, ref float weight)
        {
            for (int i = 0; i < _sources.Count; i++)
            {
                IExpressionWeightSource weights = _sources[i];
                if (weights.TryGetExpressionWeight(expressionId, out float stateWeight) && stateWeight > 0f)
                {
                    found = true;
                    if (stateWeight > weight)
                    {
                        weight = stateWeight;
                    }
                }
            }

            return found;
        }

        /// <summary>
        /// 記録したフレームの状態入力源の適用度で、<see cref="AccumulateWeight"/> と同じ計算をする（REC の再生。HID-582）。
        /// </summary>
        /// <param name="frame">記録したフレーム。</param>
        /// <param name="expressionHandle"><see cref="SourceOutputFrame.FindExpressionHandle"/> のハンドル。</param>
        /// <param name="found">ここまでに扱う入力源が見つかっていたか。</param>
        /// <param name="weight">ここまでの最大の適用度。</param>
        public static bool AccumulateRecordedWeight(SourceOutputFrame frame, int expressionHandle, bool found, ref float weight)
        {
            int count = frame.StateSourceCount;
            for (int i = 0; i < count; i++)
            {
                if (frame.TryGetStateSourceExpressionWeight(i, expressionHandle, out float stateWeight) && stateWeight > 0f)
                {
                    found = true;
                    if (stateWeight > weight)
                    {
                        weight = stateWeight;
                    }
                }
            }

            return found;
        }

        private static bool Contains(LayerInputSourceRegistry registry, IInputSource source)
        {
            if (registry == null)
            {
                return false;
            }

            for (int l = 0; l < registry.LayerCount; l++)
            {
                int sourceCount = registry.GetSourceCountForLayer(l);
                for (int s = 0; s < sourceCount; s++)
                {
                    if (ReferenceEquals(registry.GetSource(l, s), source))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
