using System.Collections.Generic;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Adapters.Json.Dto
{
    /// <summary>
    /// 中間 JSON Schema v2.0: <c>expressions[].snapshot</c> オブジェクト。
    /// AnimationClip サンプリング結果（時刻 0 の BlendShape 値 + 遷移メタ）を
    /// JSON へ運搬する DTO。
    /// <para>
    /// 旧版が書き出した <c>bones</c> 項目（表情のボーン姿勢。v1 で削除）は読み飛ばす
    /// （JsonUtility は未知の項目を無視する）。
    /// </para>JsonUtility 互換のため <see cref="System.SerializableAttribute"/> を付与する。
    /// <para>
    /// Domain 側の対応値型は <see cref="Hidano.FacialControl.Domain.Models.ExpressionSnapshot"/>。
    /// </para>
    /// </summary>
    [System.Serializable]
    public sealed class ExpressionSnapshotDto
    {
        /// <summary>表情遷移時間（秒）。0〜1 秒、デフォルトは <see cref="Expression.DefaultTransitionDuration"/>（1/15 秒）。</summary>
        public float transitionDuration = Expression.DefaultTransitionDuration;

        /// <summary>
        /// 遷移カーブプリセット名（"Linear" / "EaseIn" / "EaseOut" / "EaseInOut"）。
        /// デフォルト "Linear"。
        /// 空文字 / null は Linear として解釈される。
        /// </summary>
        public string transitionCurvePreset = "Linear";

        /// <summary>BlendShape スナップショット配列。</summary>
        public List<BlendShapeSnapshotDto> blendShapes;

        /// <summary>
        /// この snapshot 内に登場する SkinnedMeshRenderer Transform 階層パスのサマリ。
        /// トップレベル <see cref="ProfileSnapshotDto.rendererPaths"/> の subset である必要がある。
        /// </summary>
        public List<string> rendererPaths;
    }
}
