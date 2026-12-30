namespace Hidano.FacialControl.Domain.Models
{
    /// <summary>
    /// アナログバインディングのターゲット種別。
    /// 列挙値は JSON / 永続化フォーマットの安定性のため固定（BlendShape=0）。
    /// 1 は v1 で削除したボーン姿勢（BonePose）が使っていた番号で、再利用しない。
    /// </summary>
    public enum AnalogBindingTargetKind
    {
        /// <summary>BlendShape 値を駆動するターゲット。</summary>
        BlendShape = 0
    }
}
