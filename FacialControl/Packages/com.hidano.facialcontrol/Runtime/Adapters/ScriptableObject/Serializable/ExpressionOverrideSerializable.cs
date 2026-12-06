using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// Profile Variant (HID-540) で、base の表情 1 つに対して上書きする値。表情は <see cref="expressionId"/> で引く。
    /// </summary>
    /// <remarks>
    /// 上書きした値はここにも保存する。base で表情の id が変わって紐付かなくなっても値を失わず、
    /// Variant の Inspector に「紐付かない上書き」として出して付け直せるようにするため。
    /// 上書きしない項目の値は使わない。
    /// </remarks>
    [Serializable]
    public sealed class ExpressionOverrideSerializable
    {
        [Tooltip("上書きする base の表情の id。")]
        public string expressionId = string.Empty;

        [Tooltip("AnimationClip を上書きする。")]
        public bool overrideAnimationClip;

        public AnimationClip animationClip;

        [Tooltip("遷移時間と遷移カーブを上書きする。")]
        public bool overrideTransition;

        [Range(0f, 1f)]
        public float transitionDuration = Expression.DefaultTransitionDuration;

        public TransitionCurveSerializable transitionCurve = new TransitionCurveSerializable();

        [Tooltip("抑止する表情を上書きする（集合として丸ごと）。")]
        public bool overrideSuppressedExpressions;

        public List<string> suppressedExpressions = new List<string>();

        /// <summary>何か 1 つでも上書きしているとき true。</summary>
        public bool HasAnyOverride => overrideAnimationClip || overrideTransition || overrideSuppressedExpressions;
    }
}
