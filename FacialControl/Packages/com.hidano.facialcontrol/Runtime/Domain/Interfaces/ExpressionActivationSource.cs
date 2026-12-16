namespace Hidano.FacialControl.Domain.Interfaces
{
    /// <summary>旧形式 .fcrec v1 で系1（表情アクティベーション）の source id として予約していた id。v1 の書き出し（等価性テストの旧ハーネス）だけが使う。</summary>
    public static class ExpressionActivationSource
    {
        public const string ReservedId = "@expression";
    }
}
