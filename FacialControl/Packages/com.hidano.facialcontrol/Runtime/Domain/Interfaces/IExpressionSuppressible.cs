using Hidano.FacialControl.Domain.Services;

namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>
    /// Expression を扱う入力源が、抑止リスト (HID-531) による抑止を受け取る口。
    /// </summary>
    /// <remarks>
    /// <c>LayerUseCase</c> がレイヤーに登録された入力源のうちこれを実装するものへ、毎フレーム
    /// 値を書かせる前に <see cref="ExpressionSuppressionState"/> を渡す。入力源は
    /// <see cref="IInputSource.TryWriteValues"/> で、Expression ごとに「適用度 × 抑止係数」ぶんの値を差し引く。
    /// </remarks>
    public interface IExpressionSuppressible
    {
        /// <summary>抑止の状態を設定する。null は抑止なしとして扱う。</summary>
        void SetExpressionSuppression(ExpressionSuppressionState suppression);
    }
}
