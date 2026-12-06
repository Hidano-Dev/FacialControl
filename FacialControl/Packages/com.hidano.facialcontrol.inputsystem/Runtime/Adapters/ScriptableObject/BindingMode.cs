namespace Hidano.FacialControl.InputSystem.Adapters.ScriptableObject
{
    /// <summary>
    /// <see cref="ExpressionBindingEntry"/> の動作モード。
    /// 通常表情 / 目線操作 / アナログ表情を 1 リスト内で分別するための区分。
    /// </summary>
    /// <remarks>
    /// 旧 <c>InputSystemGazeBinding</c> と
    /// <c>AnalogExpressionBindingEntry</c> 由来の機能をこの区分で統合する。
    /// </remarks>
    public enum BindingMode
    {
        /// <summary>通常のキー押下による Expression トリガ（Hold/Toggle 駆動）。</summary>
        Normal = 0,

        /// <summary>Vector2 入力で目線操作を駆動。GazeChannel と連動する。</summary>
        Gaze = 1,

        /// <summary>Scalar 連続値で Expression weight を 0..1 駆動する Analog モード。</summary>
        Analog = 2,

        /// <summary>
        /// Scalar 連続値で、選んだ Expression を別レイヤー（<c>overlayTargetLayer</c>）に重ねる Overlay モード (HID-531)。
        /// 下のレイヤーまでの顔から Expression へ、Action の値の割合で寄せる（<c>下 + (Expression − 下) × 値</c>。HID-544）。
        /// Analog は Expression × 値で置き換えるので、Expression の値 0 のキーの扱いが違う
        /// （Analog は少し押しただけで 0 になり、Overlay は押し込みに比例して 0 へ寄る）。
        /// レイヤー weight は変えない。
        /// </summary>
        Overlay = 3,
    }
}
