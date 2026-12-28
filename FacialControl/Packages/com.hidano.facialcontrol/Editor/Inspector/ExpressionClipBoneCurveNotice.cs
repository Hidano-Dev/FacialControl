using Hidano.FacialControl.Editor.Sampling;
using UnityEngine;
using UnityEngine.UIElements;

namespace Hidano.FacialControl.Editor.Inspector
{
    /// <summary>
    /// 表情の行で、AnimationClip にボーンのキーが含まれるときに出す注意書き（HID-599）。
    /// <para>
    /// 注意書きは行の AnimationClip 欄（<see cref="FacialCharacterProfileSOInspector.ExpressionRowClipFieldName"/>）の
    /// 直後（Variant の上書きトグルと横並びのときはその並びの直後）に、初めて必要になったときに差し込む。
    /// 以後は表示・非表示だけを切り替える。
    /// </para>
    /// </summary>
    public static class ExpressionClipBoneCurveNotice
    {
        public const string ElementName = "expression-row-bone-curve-notice";

        /// <summary>Inspector の他の HelpBox（<c>MakeHelpBox</c>）と揃える。</summary>
        private const int NoticeFontSize = 12;

        public const string Message =
            "この clip にはボーンのキーが含まれます。ボーンは実行時に動きません（動くのは BlendShape と目線だけです）。";

        /// <summary>
        /// 行の注意書きを clip に合わせて更新する。clip にボーンのカーブがあれば表示し、無ければ隠す。
        /// 行に AnimationClip 欄が無い場合は何もしない。
        /// </summary>
        /// <returns>注意書きを表示したら true</returns>
        public static bool Refresh(VisualElement row, AnimationClip clip)
        {
            if (row == null) return false;

            bool show = AnimationClipBoneCurveDetector.ContainsBoneCurves(clip);
            var notice = row.Q<HelpBox>(ElementName);
            if (notice == null)
            {
                if (!show) return false;

                var anchor = row.Q<VisualElement>(FacialCharacterProfileSOInspector.ExpressionRowClipFieldName);
                if (anchor?.parent == null) return false;

                // Variant では AnimationClip 欄が上書きトグルと横並びの wrapper に入っている。
                // 横並びの中に差し込むと欄が縮むので、縦並びの親に出るまで遡ってその直後に置く。
                while (anchor.parent != row
                    && anchor.parent.parent != null
                    && anchor.parent.style.flexDirection.value == FlexDirection.Row)
                {
                    anchor = anchor.parent;
                }

                var parent = anchor.parent;
                notice = new HelpBox(Message, HelpBoxMessageType.Warning) { name = ElementName };
                notice.style.fontSize = NoticeFontSize;
                parent.Insert(parent.IndexOf(anchor) + 1, notice);
            }

            notice.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            return show;
        }
    }
}
