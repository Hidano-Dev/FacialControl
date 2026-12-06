using System;
using UnityEngine;

namespace Hidano.FacialControl.LipSync.Adapters.PhonemeEntries
{
    /// <summary>
    /// 音素の既定の口形を Expression で指定する音素エントリ。<see cref="ExpressionId"/> が空なら、
    /// AIUEO に限り Id / Name が音素 id と一致する Expression を自動で使う。
    /// </summary>
    [Serializable]
    public sealed class ExpressionPhonemeEntry : PhonemeEntryBase
    {
        [SerializeField] private string _expressionId = string.Empty;

        /// <summary>既定の口形を持つ Expression の id。</summary>
        public string ExpressionId
        {
            get => _expressionId;
            set => _expressionId = value ?? string.Empty;
        }
    }
}
