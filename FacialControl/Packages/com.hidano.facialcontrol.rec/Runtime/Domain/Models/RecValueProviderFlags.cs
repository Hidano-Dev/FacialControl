using System;

namespace Hidano.FacialControl.Rec.Domain.Models
{
    [Flags]
    public enum RecValueProviderFlags : byte
    {
        None = 0,
        IsValid = 1,
        HasMask = 2,
        HasValues = 4,

        /// <summary>
        /// 値の後ろに、同じ BlendShape（mask の set bit 順）の補間率を続けて載せる（HID-544。下から寄せるソース）。
        /// <see cref="HasValues"/> と併用し、value count は「mask の set bit 数 × 2」になる。
        /// </summary>
        HasCoverage = 8,
    }
}
