using System;

namespace Hidano.FacialControl.Timeline.Tests.Shared
{
    /// <summary>往復検証のフレームの刻み方。</summary>
    public enum RecEquivalenceFrameStepMode
    {
        /// <summary>1/60 秒固定。</summary>
        Fixed60 = 0,

        /// <summary>1/120 秒固定。</summary>
        Fixed120 = 1,

        /// <summary>1/144〜1/40 秒の間でフレームごとに揺らす（シード付き）。</summary>
        Jitter = 2,

        /// <summary>
        /// 1/60 秒を基本に、<see cref="RecEquivalenceFrameStep.HitchInterval"/> フレームごとに <see cref="RecEquivalenceFrameStep.HitchDelta"/> 秒の
        /// 引っかかりを入れる（maximumDeltaTime を超えるヒッチ。HID-585）。
        /// </summary>
        Hitch = 3,
    }

    /// <summary>フレームごとの dt を決定的に返す。</summary>
    public sealed class RecEquivalenceFrameStep
    {
        private const int JitterSeed = 7919;
        private const double MinJitterDelta = 1d / 144d;
        private const double MaxJitterDelta = 1d / 40d;

        /// <summary><see cref="RecEquivalenceFrameStepMode.Hitch"/> の引っかかりの間隔（フレーム）。</summary>
        public const int HitchInterval = 29;

        /// <summary><see cref="RecEquivalenceFrameStepMode.Hitch"/> の引っかかりの dt（秒）。</summary>
        public const float HitchDelta = 0.25f;

        private readonly Random _random;
        private int _count;

        public RecEquivalenceFrameStep(RecEquivalenceFrameStepMode mode)
        {
            Mode = mode;
            _random = mode == RecEquivalenceFrameStepMode.Jitter ? new Random(JitterSeed) : null;
        }

        public RecEquivalenceFrameStepMode Mode { get; }

        /// <summary>次のフレームの dt（秒）。</summary>
        public float NextDelta()
        {
            _count++;
            switch (Mode)
            {
                case RecEquivalenceFrameStepMode.Hitch:
                    return _count % HitchInterval == 0 ? HitchDelta : 1f / 60f;
                case RecEquivalenceFrameStepMode.Fixed120:
                    return 1f / 120f;
                case RecEquivalenceFrameStepMode.Jitter:
                    // 1/10000 秒単位に丸め、float への変換で値が揺れないようにする。
                    double delta = MinJitterDelta + _random.NextDouble() * (MaxJitterDelta - MinJitterDelta);
                    return (float)(Math.Round(delta * 10000d) / 10000d);
                default:
                    return 1f / 60f;
            }
        }
    }
}
