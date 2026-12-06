using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// Profile Variant (HID-540) の Adapter Binding 1 つ分の上書き。binding は <see cref="slug"/> で引く。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="added"/> が false のときは base の binding の一部のフィールドを上書きする。
    /// 上書きするフィールド名（binding 型の直下のシリアライズ対象フィールド。<c>Disabled</c> も含む）を
    /// <see cref="overriddenFields"/> に持ち、値は <see cref="values"/> から取る。リスト型のフィールドはリスト丸ごと。
    /// </para>
    /// <para>
    /// <see cref="added"/> が true のときは Variant だけの binding で、<see cref="values"/> をそのまま足す。
    /// </para>
    /// <para>
    /// 値を Variant 側にも保存するのは、base で slug が変わって紐付かなくなっても値を失わないため。
    /// </para>
    /// </remarks>
    [Serializable]
    public sealed class AdapterBindingOverrideSerializable
    {
        [Tooltip("上書きする base の binding の Slug（Variant だけの binding ならその Slug）。")]
        public string slug = string.Empty;

        [Tooltip("Variant だけの binding。")]
        public bool added;

        [Tooltip("上書きするフィールド名。")]
        public List<string> overriddenFields = new List<string>();

        [SerializeReference]
        public AdapterBindingBase values;

        /// <summary>フィールドを上書きしているとき true。</summary>
        public bool IsFieldOverridden(string fieldName)
        {
            if (overriddenFields == null || string.IsNullOrEmpty(fieldName))
            {
                return false;
            }

            for (int i = 0; i < overriddenFields.Count; i++)
            {
                if (string.Equals(overriddenFields[i], fieldName, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
