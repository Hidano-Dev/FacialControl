using System;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// BlendShape ごとに「下のレイヤーの値からどれだけ寄せるか」（補間率 0..1）を出す入力源（HID-544）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 補間率 <c>a</c> を出す入力源は、<see cref="IInputSource.TryWriteValues"/> に「目標値 × a」を書く。
    /// レイヤー合成は <c>下 + (値 − 下 × a) × レイヤー weight</c> になり、<c>a</c> の割合で下の値から目標値へ寄る
    /// （InputSystem の Overlay 行: 目標値 = Expression、<c>a</c> = トリガー値）。
    /// </para>
    /// <para>
    /// このインターフェースを持たない入力源（または <see cref="ProvidesBlendCoverage"/> が false の入力源）は、
    /// 自分の <see cref="IInputSource.ContributeMask"/> の BlendShape を補間率 1 で置き換える（従来の挙動）。
    /// 同じレイヤーの入力源の補間率は足し合わせて 1 に収める。
    /// </para>
    /// </remarks>
    public interface IBlendCoverageSource
    {
        /// <summary>この入力源が補間率を出すか。false なら補間率 1 の入力源として扱う。</summary>
        bool ProvidesBlendCoverage { get; }

        /// <summary>
        /// 直前の <see cref="IInputSource.TryWriteValues"/>（true を返した呼び出し）に対応する補間率を書く。
        /// 呼び出し側がゼロで埋めたバッファを渡す。書かない index は補間率 0（下の値のまま）。
        /// </summary>
        /// <param name="coverage">BlendShape index 順の書き込み先。</param>
        void WriteBlendCoverage(Span<float> coverage);
    }
}
