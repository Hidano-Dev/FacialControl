using System;
using System.Collections.Generic;
using Hidano.FacialControl.Rec.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Timeline.Editor
{
    /// <summary>
    /// REC のフレームごとの値を 1 本の AnimationCurve にまとめる（HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 既定（<see cref="Interpolate"/> が false）は値の保持: キーの接線を無限大（階段）にし、値が変わったフレームだけにキーを置く。
    /// 次に値が変わるフレームまで、録画した値そのものを返す（HID-582 の「録画と違うフレームレートで再生したとき」の既定と同じ）。
    /// </para>
    /// <para>
    /// <see cref="Interpolate"/> が true のときは、隣り合うフレームの間を線形に補間する。値が変わる直前のフレームにもキーを置くので、
    /// 値が一定の区間は平らなまま、変化したフレームの間だけを結ぶ（録画の値そのものではなくなる）。
    /// </para>
    /// <para>値の比較はビット単位（-0 と 0 も区別する）。</para>
    /// </remarks>
    internal sealed class RecCurveAccumulator
    {
        private const float StepTangent = float.PositiveInfinity;

        private readonly List<Keyframe> _keys = new List<Keyframe>();
        // _keys と同じ並び。true のキーは、直前のキーからそのキーまでを補間せず直前の値で保つ（補間モードの段差）。
        private readonly List<bool> _stepIn = new List<bool>();
        private readonly RecExportClock _clock;
        private bool _hasSample;
        private bool _lastStored;
        private float _lastTime;
        private float _lastValue;

        /// <param name="interpolate">フレームの間を線形に補間するか。</param>
        /// <param name="clock">
        /// Export が共有する時計と確保の予算（null なら、すべてのフレームで値を足す前提で動き、予算も数えない）。
        /// 時計があるときは、変化の無いフレームで値を足さなくてよい（足すときに、直前のフレームまで直前の値が続いていたものとして扱う）。
        /// </param>
        public RecCurveAccumulator(bool interpolate, RecExportClock clock = null)
        {
            Interpolate = interpolate;
            _clock = clock;
        }

        /// <summary>フレームの間を線形に補間するか（false なら値の保持）。</summary>
        public bool Interpolate { get; }

        /// <summary>まだ 1 つも値を受けていないか。</summary>
        public bool IsEmpty => !_hasSample;

        /// <summary>時刻 <paramref name="time"/>（秒。非減少）のフレームの値を足す。</summary>
        /// <param name="stepFromPrevious">
        /// 補間モードで、直前のフレームからこのフレームまでを補間せず、直前のフレームの値を保ってからこのフレームで切り替えるか
        /// （REC 再生が補間しない区間。例: 目線の片方が無効）。値の保持モードでは意味を持たない。
        /// </param>
        public void Add(float time, float value, bool stepFromPrevious = false)
        {
            if (_clock != null && _clock.PreviousFrameTime <= time)
            {
                // 足さなかった（変化の無い）フレームも、直前の値が続いていたものとして扱う。
                CatchUpTo(_clock.PreviousFrameTime);
            }

            if (!_hasSample)
            {
                AddKey(time, value, false);
                _hasSample = true;
                _lastStored = true;
            }
            else if (BitConverter.SingleToInt32Bits(value) != BitConverter.SingleToInt32Bits(_lastValue))
            {
                if (Interpolate && !_lastStored)
                {
                    // 補間では、一定だった区間の終わり（変化の直前のフレーム）にもキーが要る。
                    AddKey(_lastTime, _lastValue, false);
                }

                if (_keys.Count > 0 && _keys[_keys.Count - 1].time == time)
                {
                    // 同じ時刻（dt 0 のフレーム）は後勝ち。
                    _keys.RemoveAt(_keys.Count - 1);
                    _stepIn.RemoveAt(_stepIn.Count - 1);
                }

                AddKey(time, value, stepFromPrevious);
                _lastStored = true;
            }
            else
            {
                _lastStored = false;
            }

            _lastTime = time;
            _lastValue = value;
        }

        // 時刻 time のフレームに直前の値を足したのと同じ状態にする（キーは増えない）。
        private void CatchUpTo(float time)
        {
            if (_hasSample && time > _lastTime)
            {
                _lastStored = false;
                _lastTime = time;
            }
        }

        // 時計があるときは、最後のフレームまで直前の値が続いていたものとして扱う（Build・比較の前）。
        private void CatchUpToClock()
        {
            if (_clock != null)
            {
                CatchUpTo(_clock.FrameTime);
            }
        }

        private void AddKey(float time, float value, bool stepIn)
        {
            _clock?.Budget.Add(1, RecExportBudget.BytesPerCurveKey, "curve keys");
            _keys.Add(new Keyframe(time, value));
            _stepIn.Add(stepIn);
        }

        /// <summary>キー列が同じか（時刻と値のビット）。トラックをまとめられるかの判定に使う。</summary>
        public bool HasSameKeys(RecCurveAccumulator other)
        {
            CatchUpToClock();
            other?.CatchUpToClock();
            if (other == null || other.Interpolate != Interpolate || other._keys.Count != _keys.Count
                || other._lastStored != _lastStored
                || (_hasSample && (other._lastTime != _lastTime
                    || BitConverter.SingleToInt32Bits(other._lastValue) != BitConverter.SingleToInt32Bits(_lastValue))))
            {
                return false;
            }

            for (int i = 0; i < _keys.Count; i++)
            {
                if (_keys[i].time != other._keys[i].time
                    || BitConverter.SingleToInt32Bits(_keys[i].value) != BitConverter.SingleToInt32Bits(other._keys[i].value)
                    || _stepIn[i] != other._stepIn[i])
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>AnimationCurve を作る。</summary>
        public AnimationCurve Build()
        {
            CatchUpToClock();
            var keys = new List<Keyframe>(_keys.Count + 1);
            keys.AddRange(_keys);
            if (Interpolate && _hasSample && !_lastStored)
            {
                keys.Add(new Keyframe(_lastTime, _lastValue));
            }

            for (int i = 0; i < keys.Count; i++)
            {
                Keyframe key = keys[i];
                if (Interpolate)
                {
                    // 段差の区間（次のキーの stepIn）は、左のキーの値で保ってから右のキーで切り替える（接線を無限大にする）。
                    bool stepIn = i < _stepIn.Count && _stepIn[i];
                    bool stepOut = i + 1 < _stepIn.Count && _stepIn[i + 1];
                    key.inTangent = stepIn ? StepTangent : (i > 0 ? Slope(keys[i - 1], key) : 0f);
                    key.outTangent = stepOut ? StepTangent : (i + 1 < keys.Count ? Slope(key, keys[i + 1]) : 0f);
                }
                else
                {
                    key.inTangent = StepTangent;
                    key.outTangent = StepTangent;
                }

                keys[i] = key;
            }

            return new AnimationCurve(keys.ToArray());
        }

        private static float Slope(Keyframe from, Keyframe to)
        {
            float dt = to.time - from.time;
            return dt > 0f ? (to.value - from.value) / dt : 0f;
        }
    }
}
