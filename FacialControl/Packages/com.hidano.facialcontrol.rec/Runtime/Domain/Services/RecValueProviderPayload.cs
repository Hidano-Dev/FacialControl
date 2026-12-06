using System;
using System.Collections.Generic;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 値提供型レコードの値ペイロードの読み方（HID-544）。
    /// </summary>
    /// <remarks>
    /// 値は mask の set bit 順に並ぶ。下から寄せるソース（<c>IBlendCoverageSource</c>）の記録は、値の後ろに同じ並びの
    /// 補間率を続けるので、値の数が「set bit 数 × 2」になる（<see cref="Models.RecValueProviderFlags.HasCoverage"/>）。
    /// 補間率の有無は値の数から判別できる（set bit 数が 0 のときは値も補間率も無い）。
    /// </remarks>
    public static class RecValueProviderPayload
    {
        /// <summary>mask の set bit 数を数える（<paramref name="bitCount"/> 以降の bit は無視する。負なら全 bit）。</summary>
        public static int CountSetBits(ReadOnlySpan<byte> maskBytes, int bitCount = -1)
        {
            int limit = bitCount < 0 ? maskBytes.Length * 8 : Math.Min(bitCount, maskBytes.Length * 8);
            int count = 0;
            for (int index = 0; index < limit; index++)
            {
                if ((maskBytes[index >> 3] & (1 << (index & 7))) != 0)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>mask の set bit 数を数える。</summary>
        public static int CountSetBits(IReadOnlyList<byte> maskBytes)
        {
            int count = 0;
            if (maskBytes == null)
            {
                return 0;
            }

            for (int i = 0; i < maskBytes.Count; i++)
            {
                int b = maskBytes[i];
                while (b != 0)
                {
                    count += b & 1;
                    b >>= 1;
                }
            }

            return count;
        }

        /// <summary>値の数が「set bit 数 × 2」（値の後ろに補間率が続く）なら true。</summary>
        public static bool HasCoverage(int setBitCount, int valueCount)
        {
            return setBitCount > 0 && valueCount == setBitCount * 2;
        }
    }
}
