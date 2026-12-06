using System;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// <see cref="Hidano.FacialControl.Domain.Models.PhonemeOverride"/> の Unity Serializable 投影（HID-533）。
    /// 「この表情の間は音素 <see cref="phoneme"/> の口形を Expression <see cref="expressionId"/> にする」を表す。
    /// </summary>
    [Serializable]
    public sealed class PhonemeOverrideSerializable
    {
        [Tooltip("差し替える音素の id（uLipSync の A / I / U / E / O 等。大文字小文字を区別しない）。")]
        public string phoneme;

        [Tooltip("差し替え先の口形を持つ Expression の id。")]
        public string expressionId;
    }
}
