namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// Expression を扱う入力源が、Expression ごとの今の適用度 (0..1) を返す口 (HID-530)。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IInputSource.TryWriteValues"/> は BlendShape 値の配列しか出さないため、
    /// 「どの Expression がどれだけ効いているか」を読みたい機能（目線バイアス等）のために、配列と並べてこの口を持たせる。
    /// 値を直接書く入力源（ARKit / リップシンク / OSC 受信など）は Expression を持たないので実装しない。
    /// </para>
    /// <para>
    /// 適用度は入力源の中での値で、レイヤー weight や入力源 weight は掛けていない。
    /// 毎フレーム呼んでもヒープ確保をしないこと。
    /// </para>
    /// </remarks>
    public interface IExpressionWeightSource
    {
        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度を返す。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="weight">適用度 (0..1)。扱わない Expression なら 0。</param>
        /// <returns>この入力源が <paramref name="expressionId"/> を扱うなら true（適用度が 0 でも true）。</returns>
        bool TryGetExpressionWeight(string expressionId, out float weight);
    }
}
