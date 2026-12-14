using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>
    /// 利用者がリアルタイム用に自作した入力源の代役を登録する binding（HID-585）。
    /// OnStart で slug だけの id（既定 <c>user</c>）に <see cref="UserWrittenWaveInputSource"/> を登録する。
    /// </summary>
    /// <remarks>
    /// <para>REC の型を一切参照しない。REC は Aggregator の記録点（HID-580）で、何も登録せずにこの入力源の出力を記録・再生できなければならない。</para>
    /// <para><c>[SerializeReference]</c> で Profile SO の AdapterBindings に保存できるよう <see cref="SerializableAttribute"/> を付ける。</para>
    /// </remarks>
    [Serializable]
    public sealed class UserWrittenWaveAdapterBinding : AdapterBindingBase
    {
        public const string DefaultSlug = "user";

        /// <summary>入力源が書く BlendShape の名前。</summary>
        public const string TargetBlendShape = "EyeWide";

        [NonSerialized] private UserWrittenWaveInputSource _source;

        public UserWrittenWaveAdapterBinding()
        {
            Slug = DefaultSlug;
        }

        /// <summary>直近の OnStart で登録した入力源（未開始なら null）。</summary>
        public UserWrittenWaveInputSource Source => _source;

        public override void OnStart(in AdapterBuildContext ctx)
        {
            AdapterSlug slug = AdapterSlug.Parse(string.IsNullOrWhiteSpace(Slug) ? DefaultSlug : Slug);
            Slug = slug.Value;
            IReadOnlyList<string> names = ctx.BlendShapeNames ?? Array.Empty<string>();
            int target = -1;
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], TargetBlendShape, StringComparison.Ordinal))
                {
                    target = i;
                    break;
                }
            }

            _source = new UserWrittenWaveInputSource(slug.Value, names.Count, target);
            ctx.InputSourceRegistry.Register(slug, _source);
        }

        public override void Dispose()
        {
        }
    }

    /// <summary>
    /// 自作の入力源（<see cref="IInputSource"/> を直接実装。core の基底クラスも REC も使わない）。
    /// Tick で受けた dt を自分で積算し、その時刻の波形を 1 つの BlendShape に書く。
    /// 積算時刻を 1 秒で割った余りが <see cref="InvalidPhaseFrom"/> 以上 <see cref="InvalidPhaseUntil"/> 未満の間は無効を返す。
    /// </summary>
    /// <remarks>出力は dt の履歴の関数なので、REC 再生で同じ値を出すには出力そのものを記録しなければならない。</remarks>
    public sealed class UserWrittenWaveInputSource : IInputSource
    {
        public const double InvalidPhaseFrom = 0.4d;
        public const double InvalidPhaseUntil = 0.6d;

        private readonly BitArray _mask;
        private readonly int _target;
        private double _time;

        public UserWrittenWaveInputSource(string id, int blendShapeCount, int targetIndex)
        {
            Id = id;
            BlendShapeCount = blendShapeCount;
            _target = targetIndex;
            _mask = new BitArray(blendShapeCount, false);
            if (targetIndex >= 0 && targetIndex < blendShapeCount)
            {
                _mask[targetIndex] = true;
            }
        }

        public string Id { get; }

        public InputSourceType Type => InputSourceType.ValueProvider;

        public int BlendShapeCount { get; }

        public BitArray ContributeMask => _mask;

        /// <summary>Tick で積算した時刻（秒）。</summary>
        public double ElapsedSeconds => _time;

        /// <summary>
        /// 利用者の外部入力が来ているか（既定 false = 何も出さない）。録画するキャラクターだけで true にし、REC 再生のキャラクターでは
        /// 立てない（再生で値が出るなら、それは記録から戻した値）。
        /// </summary>
        public bool Driven { get; set; }

        public void Tick(float deltaTime)
        {
            if (deltaTime > 0f)
            {
                _time += deltaTime;
            }
        }

        public bool TryWriteValues(Span<float> output)
        {
            if (!Driven || _target < 0 || _target >= output.Length)
            {
                return false;
            }

            double phase = _time % 1d;
            if (phase >= InvalidPhaseFrom && phase < InvalidPhaseUntil)
            {
                return false;
            }

            output[_target] = (float)(0.5d + 0.45d * Math.Sin(_time * 7.3d));
            return true;
        }
    }
}
