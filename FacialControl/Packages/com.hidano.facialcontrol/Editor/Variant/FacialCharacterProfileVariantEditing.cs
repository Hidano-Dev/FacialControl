using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;

namespace Hidano.FacialControl.Editor.Variant
{
    /// <summary>
    /// Profile Variant (HID-540) を開いたツールが、実際に編集する Profile を決める。
    /// </summary>
    /// <remarks>
    /// レイヤーや表情の構成は base のものなので、ルーティングエディタなど構成を編集するツールは
    /// Variant を開かれたら base を編集する（その旨の注意書きを出す）。
    /// base が書き込めない場所（Registry / Git から入れたパッケージ）にあるときは編集させない。
    /// </remarks>
    public static class FacialCharacterProfileVariantEditing
    {
        /// <summary>
        /// <paramref name="requested"/> を開いたときに編集する Profile を返す。
        /// </summary>
        /// <param name="requested">開かれた Profile。</param>
        /// <param name="editTarget">編集する Profile。Variant なら base、通常の Profile ならそのもの。</param>
        /// <param name="notice">Variant から base へ切り替えたときの注意書き。切り替えていなければ null。</param>
        /// <param name="error">編集できない理由。編集できるときは null。</param>
        /// <returns>編集できるとき true。</returns>
        public static bool TryResolveEditTarget(
            FacialCharacterProfileSO requested,
            out FacialCharacterProfileSO editTarget,
            out string notice,
            out string error)
        {
            editTarget = requested;
            notice = null;
            error = null;
            if (requested == null)
            {
                error = "Profile が指定されていません。";
                return false;
            }

            if (!(requested is FacialCharacterProfileVariantSO variant))
            {
                return true;
            }

            if (!variant.HasUsableBase)
            {
                editTarget = null;
                error = $"Variant「{variant.name}」に base の Profile が設定されていないため開けません。"
                        + "Variant の Inspector で base を指定してください。";
                return false;
            }

            var baseProfile = variant.BaseProfile;
            if (!FacialCharacterProfileVariantSync.IsWritableAsset(baseProfile))
            {
                editTarget = null;
                error = $"Variant「{variant.name}」の base「{baseProfile.name}」は読み取り専用の場所（パッケージ）にあるため編集できません。";
                return false;
            }

            editTarget = baseProfile;
            notice = $"Variant「{variant.name}」から開きました。レイヤーと表情の構成は base「{baseProfile.name}」のものを編集しています。"
                     + "変更は base を使うすべての Variant に反映されます。";
            return true;
        }
    }
}
