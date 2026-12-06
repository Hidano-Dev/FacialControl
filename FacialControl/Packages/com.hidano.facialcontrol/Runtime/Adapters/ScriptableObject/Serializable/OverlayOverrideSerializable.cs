using System;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// <see cref="Hidano.FacialControl.Domain.Models.OverlayOverride"/> の Unity Serializable 投影（HID-544）。
    /// 「この表情の間は、Overlay で重ねる Expression <see cref="overlayExpressionId"/> を Expression <see cref="expressionId"/> に差し替える」を表す。
    /// </summary>
    [Serializable]
    public sealed class OverlayOverrideSerializable
    {
        [Tooltip("差し替える、Overlay で重ねる Expression の id。")]
        public string overlayExpressionId;

        [Tooltip("差し替え先の Expression の id。")]
        public string expressionId;
    }
}
