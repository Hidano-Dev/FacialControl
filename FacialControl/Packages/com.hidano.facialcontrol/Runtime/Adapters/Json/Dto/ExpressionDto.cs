using System.Collections.Generic;

namespace Hidano.FacialControl.Adapters.Json.Dto
{
    /// <summary>
    /// 中間 JSON Schema v2.0: <c>expressions[]</c> の 1 エントリ。
    /// 旧 schema v1.0 の (transitionDuration / transitionCurve / blendShapeValues / layerSlots)
    /// は撤去され、サンプリング結果は <see cref="ExpressionSnapshotDto"/> 配下にまとめられる。
    /// JsonUtility 互換のため <see cref="System.SerializableAttribute"/> を付与する。
    /// <para>
    /// 注意: 本クラスは v2.0 schema 専用。v1.0 schema の Expression DTO は
    /// <see cref="SystemTextJsonParser"/> 内部の private DTO に残されている（将来物理削除予定）。
    /// </para>
    /// </summary>
    [System.Serializable]
    public sealed class ExpressionDto
    {
        /// <summary>表情を一意に識別する Id（GUID 文字列）。</summary>
        public string id;

        /// <summary>表情名（多バイト文字許容）。</summary>
        public string name;

        /// <summary>
        /// 所属レイヤー名。<see cref="ProfileSnapshotDto.layers"/> 内の name のいずれかと一致必須。
        /// </summary>
        public string layer;

        /// <summary>
        /// 同時に上書き対象とする layer 名配列。
        /// Domain 側の <see cref="Hidano.FacialControl.Domain.Models.LayerOverrideMask"/> へ
        /// Adapters 層のヘルパーが bit position と layer 名を対応付けて変換する。
        /// </summary>
        public List<string> layerOverrideMask;

        /// <summary>
        /// この表情がアクティブな間、出力を止める Expression の id 配列（抑止リスト。HID-531）。
        /// 欠落時はパーサが空配列に正規化する。
        /// </summary>
        public List<string> suppressedExpressions;

        /// <summary>
        /// この表情の間だけリップシンクの口形を差し替える、音素ごとの Expression の対応表（HID-533）。
        /// 欠落時はパーサが空配列に正規化する。
        /// </summary>
        public List<PhonemeOverrideDto> phonemeOverrides;

        /// <summary>
        /// この表情の間だけ、Overlay で重ねる Expression を差し替える対応表（HID-544）。
        /// 欠落時はパーサが空配列に正規化する。
        /// </summary>
        public List<OverlayOverrideDto> overlayOverrides;

        /// <summary>
        /// AnimationClip サンプリング結果の snapshot。
        /// 欠落時はパーサが空 snapshot（デフォルト値 + 空配列）に正規化する。
        /// </summary>
        public ExpressionSnapshotDto snapshot;
    }
}
