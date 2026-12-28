using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Hidano.FacialControl.Editor.Sampling
{
    /// <summary>
    /// AnimationClip にボーンを動かすカーブが含まれるかを判定する（HID-599）。
    /// <para>
    /// v1 の表情が実行時に動かすのは BlendShape と目線だけで、clip のボーンのカーブは適用されない。
    /// Inspector の注意書き（<c>ExpressionClipBoneCurveNotice</c>）が、画面で見えるものと実行時に動くものの
    /// 食い違いを使う人に知らせるために使う。
    /// </para>
    /// <para>
    /// ボーンを動かすカーブとして扱うもの:
    /// - Transform（および派生型）を対象とするカーブ（Generic の clip）
    /// - Animator を対象とする Humanoid のマッスル・Root / Motion・IK ゴールのカーブ（Humanoid の clip）。
    ///   Animator の他のカーブ（Animator のパラメータ）はボーンではないので数えない。
    /// </para>
    /// </summary>
    public static class AnimationClipBoneCurveDetector
    {
        private static readonly string[] HumanoidTransformPrefixes =
        {
            "RootT.", "RootQ.", "MotionT.", "MotionQ.",
            "LeftHandT.", "LeftHandQ.", "RightHandT.", "RightHandQ.",
            "LeftFootT.", "LeftFootQ.", "RightFootT.", "RightFootQ.",
            // 指のマッスルは clip では "LeftHand.Thumb.1 Stretched" の形で入る（HumanTrait.MuscleName とは綴りが違う）。
            "LeftHand.", "RightHand.",
        };

        private static HashSet<string> _muscleNames;

        /// <summary>
        /// clip にボーンを動かすカーブが 1 本でもあれば true。clip が null なら false。
        /// </summary>
        public static bool ContainsBoneCurves(AnimationClip clip)
        {
            if (clip == null) return false;
            return ContainsBoneCurves(AnimationUtility.GetCurveBindings(clip));
        }

        /// <summary>
        /// binding の一覧にボーンを動かすものが 1 つでもあれば true。null なら false。
        /// </summary>
        public static bool ContainsBoneCurves(IReadOnlyList<EditorCurveBinding> bindings)
        {
            if (bindings == null) return false;
            for (int i = 0; i < bindings.Count; i++)
            {
                if (IsBoneCurve(bindings[i]))
                    return true;
            }
            return false;
        }

        private static bool IsBoneCurve(EditorCurveBinding binding)
        {
            var type = binding.type;
            if (type == null) return false;
            if (typeof(Transform).IsAssignableFrom(type)) return true;
            return type == typeof(Animator) && IsHumanoidBoneProperty(binding.propertyName);
        }

        private static bool IsHumanoidBoneProperty(string propertyName)
        {
            if (string.IsNullOrEmpty(propertyName)) return false;

            for (int i = 0; i < HumanoidTransformPrefixes.Length; i++)
            {
                if (propertyName.StartsWith(HumanoidTransformPrefixes[i], StringComparison.Ordinal))
                    return true;
            }

            if (_muscleNames == null)
                _muscleNames = new HashSet<string>(HumanTrait.MuscleName, StringComparer.Ordinal);
            return _muscleNames.Contains(propertyName);
        }
    }
}
