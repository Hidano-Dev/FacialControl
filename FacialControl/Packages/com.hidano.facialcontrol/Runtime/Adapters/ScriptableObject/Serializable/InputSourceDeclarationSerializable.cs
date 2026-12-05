using System;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// レイヤーごとのソース宣言 (JSON: layers[].inputSources[])。
    /// <see cref="Hidano.FacialControl.Domain.Models.InputSourceDeclaration"/> の Unity Serializable 投影。
    /// </summary>
    [Serializable]
    public sealed class InputSourceDeclarationSerializable
    {
        [Tooltip("ソース id。Adapter Binding が公開する id（例: input-system / input-system:analog / osc / lipsync:a）を Inspector で選ぶ。")]
        public string id;

        [Tooltip("ソース固有の options を JSON オブジェクトで記述。空文字なら未指定。")]
        [TextArea(2, 8)]
        public string optionsJson;
    }
}
