using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Osc.Tests.EditMode.Adapters.OSC
{
    /// <summary>
    /// <see cref="OscReceiverRecompileDuringPlayTests"/> 専用の <see cref="FacialCharacterProfileSO"/>。
    /// </summary>
    /// <remarks>
    /// Play 中のドメインリロードを越えて使うので、プロファイルはフィールドに持たず、役割（送信側か受信側か）だけを
    /// シリアライズして <see cref="LoadProfile"/> のたびにコードで組み立てる。リロード後に Unity が
    /// ScriptableObject を作り直せるよう、独立したファイルの public な型にしている（MonoScript の解決のため）。
    /// </remarks>
    public sealed class OscDomainReloadTestProfileSO : FacialCharacterProfileSO
    {
        public const string BlendShapeName = "smile";
        public const string BaseLayerName = "emotion";
        public const string TargetLayerName = "face-capture";

        /// <summary>送信側の表情の値。段階（リロード前・1 回目の後・2 回目の後）ごとに別の値にして、受信の再開を値で見分ける。</summary>
        public static readonly float[] PhaseValues = { 0.3f, 0.6f, 0.9f };

        [SerializeField] private bool _isSender;

        public bool IsSender
        {
            get => _isSender;
            set => _isSender = value;
        }

        public List<AdapterBindingBase> WritableAdapterBindings => _adapterBindings;

        public override FacialProfile LoadProfile()
        {
            if (_isSender)
            {
                var expressions = new Expression[PhaseValues.Length];
                for (int i = 0; i < PhaseValues.Length; i++)
                {
                    expressions[i] = CreatePhaseExpression(i);
                }
                return new FacialProfile(
                    "2.0",
                    new[] { new LayerDefinition(BaseLayerName, 0, ExclusionMode.LastWins) },
                    expressions);
            }

            return new FacialProfile(
                "2.0",
                new[]
                {
                    new LayerDefinition(BaseLayerName, 0, ExclusionMode.LastWins),
                    new LayerDefinition(TargetLayerName, 1, ExclusionMode.LastWins),
                });
        }

        public static Expression CreatePhaseExpression(int phase)
        {
            return new Expression(
                "phase-" + phase,
                "Phase " + phase,
                BaseLayerName,
                transitionDuration: 0f,
                transitionCurve: TransitionCurve.Linear,
                blendShapeValues: new[] { new BlendShapeMapping(BlendShapeName, PhaseValues[phase]) });
        }
    }
}
