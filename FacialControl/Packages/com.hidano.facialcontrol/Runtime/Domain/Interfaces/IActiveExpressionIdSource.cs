using System.Collections.Generic;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// 今 active な Expression の id 列を読ませる入力源の口（HID-580）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// OverrideMask による他レイヤーの抑制や Overlay の差し替えは、入力源の BlendShape 値ではなく
    /// 「どの Expression が積まれているか」を読む。REC は入力源ごとの出力に加えてこの集合を記録し、
    /// 再生時に下流（抑制など）をライブと同じコードで計算し直す。
    /// </para>
    /// <para>
    /// 並びは積まれた順で、末尾が最新（LIFO の top）。毎フレーム読んでもヒープ確保をしないこと。
    /// Expression を扱わない入力源は実装しない。
    /// </para>
    /// </remarks>
    public interface IActiveExpressionIdSource
    {
        /// <summary>今 active な Expression の id。末尾が最新。</summary>
        IReadOnlyList<string> ActiveExpressionIds { get; }
    }
}
