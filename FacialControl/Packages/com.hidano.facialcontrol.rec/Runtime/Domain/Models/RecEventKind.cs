namespace Hidano.FacialControl.Rec.Domain.Models
{
    /// <summary>
    /// Record kinds persisted by the REC package.
    /// </summary>
    public enum RecEventKind : byte
    {
        IdDefine = 1,
        TriggerOn = 2,
        TriggerOff = 3,
        AnalogSample = 4,
        BaselineTrigger = 5,
        BaselineAnalog = 6,
        ValueProviderSample = 7,
        BaselineValueProvider = 8,
        ExpressionActivate = 9,
        ExpressionDeactivate = 10,
        BaselineExpression = 11,
        LayerWeightSample = 12,

        /// <summary>
        /// 旧形式の入力源 weight サンプル（HID-535 で入力源 weight の概念ごと廃止）。新しく書くことはなく、
        /// 既存ファイルに含まれていれば読込時にレコードサイズ分読み飛ばす。値 13 は他の種別へ再利用しない。
        /// </summary>
        LegacyInputSourceWeightSample = 13,
        BaselineLayerWeight = 14,

        /// <summary>
        /// 旧形式の入力源 weight 基準（HID-535 で廃止）。新しく書くことはなく、読込時は読み飛ばす。
        /// 値 15 は他の種別へ再利用しない。
        /// </summary>
        LegacyBaselineInputSourceWeight = 15,
        Footer = 255,
    }
}
