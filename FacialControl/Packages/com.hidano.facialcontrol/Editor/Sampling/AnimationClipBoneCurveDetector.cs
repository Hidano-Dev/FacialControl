using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Hidano.FacialControl.Editor.Sampling
{
    /// <summary>
    /// AnimationClip にボーン（Transform）のカーブが含まれるかを判定する（HID-599）。
    /// <para>
    /// v1 の表情が実行時に動かすのは BlendShape と目線だけで、clip の Transform カーブは適用されない。
    /// Inspector の注意書き（<c>ExpressionClipBoneCurveNotice</c>）が、画面で見えるものと実行時に動くものの
    /// 食い違いを使う人に知らせるために使う。
    /// </para>
    /// </summary>
    public static class AnimationClipBoneCurveDetector
    {
        /// <summary>
        /// clip に Transform を対象とするカーブが 1 本でもあれば true。clip が null なら false。
        /// </summary>
        public static bool ContainsBoneCurves(AnimationClip clip)
        {
            if (clip == null) return false;
            return ContainsBoneCurves(AnimationUtility.GetCurveBindings(clip));
        }

        /// <summary>
        /// binding の一覧に Transform（およびその派生型）を対象とするものが 1 つでもあれば true。null なら false。
        /// </summary>
        public static bool ContainsBoneCurves(IReadOnlyList<EditorCurveBinding> bindings)
        {
            if (bindings == null) return false;
            for (int i = 0; i < bindings.Count; i++)
            {
                var type = bindings[i].type;
                if (type != null && typeof(Transform).IsAssignableFrom(type))
                    return true;
            }
            return false;
        }
    }
}
