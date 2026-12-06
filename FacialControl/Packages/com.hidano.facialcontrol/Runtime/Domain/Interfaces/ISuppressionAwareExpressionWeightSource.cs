using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// ある Expression が別の Expression の代わりに出ている（Overlay の差し替え。HID-544）入力源が、
    /// 代わりの元に掛かる抑止 (HID-531) を差し引いた適用度を返す口。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IExpressionWeightSource.TryGetExpressionWeight"/> は抑止係数の計算に使う生の適用度なので抑止を差し引かない
    /// （抑止の連鎖で振動しないように）。目線バイアス等へ公開する適用度には、差し替え元が止められているぶんも効かせる必要が
    /// あるため、この口で別に返す。
    /// </para>
    /// <para>
    /// <paramref name="expressionId"/> 自身の抑止は差し引かない（呼び出し側が掛ける）。毎フレーム呼んでもヒープ確保をしないこと。
    /// </para>
    /// </remarks>
    public interface ISuppressionAwareExpressionWeightSource : IExpressionWeightSource
    {
        /// <summary>
        /// <paramref name="expressionId"/> の今の適用度を、差し替え元に掛かる抑止を差し引いて返す。
        /// </summary>
        /// <param name="expressionId">Expression の id。</param>
        /// <param name="suppression">抑止の状態。null なら抑止なし。</param>
        /// <param name="weight">適用度 (0..1)。扱わない Expression なら 0。</param>
        /// <returns>この入力源が <paramref name="expressionId"/> を扱うなら true（適用度が 0 でも true）。</returns>
        bool TryGetSuppressedExpressionWeight(string expressionId, ExpressionSuppressionState suppression, out float weight);
    }
}
