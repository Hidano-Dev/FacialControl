using System;
using System.Collections;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Rec.Adapters.Playback
{
    /// <summary>REC 再生中に値提供型として振る舞う注入ソース。</summary>
    /// <remarks>
    /// 下から寄せるソース（HID-544）の記録は、値の後ろに同じ並びの補間率を持つ。再生でもその補間率を
    /// <see cref="IBlendCoverageSource"/> として出し、録画時と同じ合成にする。
    /// </remarks>
    public sealed class RecPlaybackValueProviderSource : ValueProviderInputSourceBase, IInjectedInputSource, IBlendCoverageSource
    {
        private readonly float[] _values;
        private readonly float[] _coverage;
        private readonly BitArray _contributeMask;
        private bool _isValid;
        private bool _hasCoverage;

        public RecPlaybackValueProviderSource(string id, int blendShapeCount, IInputSource replacedSource)
            : base(InputSourceId.Parse(id), blendShapeCount)
        {
            _values = new float[blendShapeCount];
            _coverage = new float[blendShapeCount];
            _contributeMask = new BitArray(blendShapeCount, false);
            ReplacedSource = replacedSource;
        }

        public override BitArray ContributeMask => _contributeMask;

        public IInputSource ReplacedSource { get; }

        public bool IsValid => _isValid;

        /// <inheritdoc />
        public bool ProvidesBlendCoverage => _hasCoverage;

        /// <inheritdoc />
        public void WriteBlendCoverage(Span<float> coverage)
        {
            if (!_hasCoverage)
            {
                return;
            }

            int count = Math.Min(coverage.Length, BlendShapeCount);
            for (int index = 0; index < count; index++)
            {
                if (_contributeMask[index])
                {
                    coverage[index] = _coverage[index];
                }
            }
        }

        /// <summary>
        /// 記録済みの疎な状態を差分として適用する。記録は変化した成分だけを載せる差分形式なので、
        /// 空の <paramref name="maskBytes"/> は「mask は従来のまま」、空の <paramref name="values"/> は
        /// 「値は従来のまま」を意味し、有効性だけの更新では両方を保持する。
        /// mask を載せるイベントは set-bit 数ぶんの値を伴う必要があり、値だけのイベントは現在の mask の
        /// set-bit 数と一致しなければ拒否して状態を変えない。値が set-bit 数の 2 倍なら、後半を補間率として読む
        /// （HID-544。値を載せるたびに補間率の有無も更新する）。
        /// </summary>
        public bool ApplyState(bool isValid, ReadOnlySpan<byte> maskBytes, ReadOnlySpan<float> values)
        {
            int expectedMaskLength = (BlendShapeCount + 7) / 8;
            bool hasMask = maskBytes.Length != 0;
            if (hasMask && maskBytes.Length != expectedMaskLength)
            {
                return false;
            }

            int valueCount = hasMask ? CountSetBits(maskBytes) : CountSetBits(_contributeMask);
            bool hasValues = values.Length != 0;
            bool withCoverage = hasValues && valueCount > 0 && values.Length == valueCount * 2;
            if ((hasMask || hasValues) && values.Length != valueCount && !withCoverage)
            {
                return false;
            }

            if (hasMask)
            {
                _values.AsSpan().Clear();
                _coverage.AsSpan().Clear();
                for (int index = 0; index < BlendShapeCount; index++)
                {
                    _contributeMask[index] = (maskBytes[index >> 3] & (1 << (index & 7))) != 0;
                }
            }

            if (hasMask || hasValues)
            {
                _hasCoverage = withCoverage;
            }

            if (hasValues)
            {
                int valueIndex = 0;
                for (int index = 0; index < BlendShapeCount; index++)
                {
                    if (_contributeMask[index])
                    {
                        _values[index] = values[valueIndex];
                        if (withCoverage)
                        {
                            _coverage[index] = values[valueCount + valueIndex];
                        }

                        valueIndex++;
                    }
                }
            }

            _isValid = isValid;
            return true;
        }

        public override bool TryWriteValues(Span<float> output)
        {
            if (!_isValid)
            {
                return false;
            }

            int count = Math.Min(output.Length, BlendShapeCount);
            for (int index = 0; index < count; index++)
            {
                if (_contributeMask[index])
                {
                    output[index] = _values[index];
                }
            }

            return true;
        }

        private int CountSetBits(ReadOnlySpan<byte> maskBytes)
        {
            int count = 0;
            for (int index = 0; index < BlendShapeCount; index++)
            {
                if ((maskBytes[index >> 3] & (1 << (index & 7))) != 0)
                {
                    count++;
                }
            }

            return count;
        }

        private int CountSetBits(BitArray mask)
        {
            int count = 0;
            for (int index = 0; index < BlendShapeCount; index++)
            {
                if (mask[index])
                {
                    count++;
                }
            }

            return count;
        }
    }
}
