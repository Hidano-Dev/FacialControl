using System;
using System.Collections;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Adapters.InputSources
{
    /// <summary>
    /// Aggregator が消費した ValueProvider の値を、入力源ごとの最終 publish 状態と比較して通知する。
    /// </summary>
    /// <remarks>
    /// publish する source ID は Aggregator が渡す <paramref name="sourceId"/>（レイヤー内スロットの同定キー =
    /// レイヤー宣言の id = <c>InputSourceRegistry</c> の登録キー。<see cref="Services.LayerInputSourceRegistry"/> の slot id）を
    /// そのまま使う。同じインスタンスが複数の登録キーで宣言されていてもスロットごとに別 ID で記録され、
    /// REC の基準捕捉・注入（registry キーごとに 1 エントリ）と対応が取れる。
    /// </remarks>
    public sealed class ValueProviderObservationSampler : ILayerSourceValueObserver
    {
        private readonly IFacialInputObservationBus _bus;
        private readonly Dictionary<string, State> _states = new Dictionary<string, State>(StringComparer.Ordinal);

        public ValueProviderObservationSampler(IFacialInputObservationBus bus)
        {
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        }

        /// <summary>前回の観測状態を破棄する。</summary>
        public void Reset()
        {
            _states.Clear();
        }

        public void OnSourceValuesObserved(
            int layerIdx,
            int sourceIdx,
            IInputSource source,
            InputSourceId sourceId,
            bool isValid,
            ReadOnlySpan<float> preWeightValues)
        {
            if (!_bus.HasObservers || !(source is ValueProviderInputSourceBase))
            {
                return;
            }

            string id = sourceId.Value;
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            if (!_states.TryGetValue(id, out State state) || !ReferenceEquals(state.Source, source))
            {
                state = new State(source);
                _states[id] = state;
            }

            bool validityChanged = !state.HasSample || state.IsValid != isValid;
            bool valuesChanged = false;
            bool maskChanged = false;

            // 下から寄せるソース（HID-544）は補間率も記録する。補間率だけが変わったときも値の変化として publish する
            // （値 0 のキーだけの Expression は、入力が変わっても値が 0 のまま補間率だけが変わる）。
            ReadOnlySpan<float> coverage = ReadOnlySpan<float>.Empty;
            if (isValid && source is IBlendCoverageSource coverageSource && coverageSource.ProvidesBlendCoverage)
            {
                float[] scratch = state.EnsureCoverageScratch(preWeightValues.Length);
                Array.Clear(scratch, 0, scratch.Length);
                coverageSource.WriteBlendCoverage(scratch);
                coverage = scratch;
            }

            if (isValid)
            {
                // 無効 → 有効への復帰は mask と値を全量 publish する。無効中に録画を始めた基準は値を持たないため、
                // 復帰時に「有効性のみ」の差分しか残らないと、再生で有効化後もゼロのままになる。
                bool becameValid = !state.HasValidSample || !state.IsValid;
                maskChanged = becameValid || !MasksEqual(state.Mask, source.ContributeMask);
                valuesChanged = becameValid
                    || !ValuesEqual(state.Values, preWeightValues)
                    || !ValuesEqual(state.Coverage, coverage);
                if (maskChanged)
                {
                    valuesChanged = true;
                }

                state.SetValidSample(preWeightValues, source.ContributeMask, coverage);
            }

            state.HasSample = true;
            state.IsValid = isValid;

            if (!validityChanged && !valuesChanged && !maskChanged)
            {
                return;
            }

            var sample = new ValueProviderSample(
                isValid,
                validityChanged,
                valuesChanged,
                maskChanged,
                preWeightValues,
                source.ContributeMask,
                coverage);
            _bus.PublishValueProviderSample(id, in sample);
        }

        private static bool ValuesEqual(float[] previous, ReadOnlySpan<float> current)
        {
            if (previous == null)
            {
                return current.Length == 0;
            }

            if (previous.Length != current.Length)
            {
                return false;
            }

            for (int i = 0; i < current.Length; i++)
            {
                if (BitConverter.SingleToInt32Bits(previous[i]) != BitConverter.SingleToInt32Bits(current[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool MasksEqual(BitArray previous, BitArray current)
        {
            if (previous == null || current == null || previous.Length != current.Length)
            {
                return false;
            }

            for (int i = 0; i < current.Length; i++)
            {
                if (previous[i] != current[i])
                {
                    return false;
                }
            }

            return true;
        }

        private sealed class State
        {
            public State(IInputSource source)
            {
                Source = source;
            }

            private float[] _coverageScratch;

            public IInputSource Source { get; }
            public float[] Values { get; private set; }
            public BitArray Mask { get; private set; }

            /// <summary>前回 publish した補間率。補間率を出さないソースは null。</summary>
            public float[] Coverage { get; private set; }
            public bool HasValidSample { get; private set; }
            public bool HasSample;
            public bool IsValid;

            public float[] EnsureCoverageScratch(int length)
            {
                if (_coverageScratch == null || _coverageScratch.Length != length)
                {
                    _coverageScratch = new float[length];
                }

                return _coverageScratch;
            }

            public void SetValidSample(ReadOnlySpan<float> values, BitArray mask, ReadOnlySpan<float> coverage)
            {
                if (coverage.Length == 0)
                {
                    Coverage = null;
                }
                else
                {
                    if (Coverage == null || Coverage.Length != coverage.Length)
                    {
                        Coverage = new float[coverage.Length];
                    }

                    coverage.CopyTo(Coverage);
                }

                if (Values == null || Values.Length != values.Length)
                {
                    Values = new float[values.Length];
                }

                values.CopyTo(Values);

                if (Mask == null || Mask.Length != mask.Length)
                {
                    Mask = new BitArray(mask.Length);
                }

                for (int i = 0; i < mask.Length; i++)
                {
                    Mask[i] = mask[i];
                }

                HasValidSample = true;
            }
        }
    }
}
