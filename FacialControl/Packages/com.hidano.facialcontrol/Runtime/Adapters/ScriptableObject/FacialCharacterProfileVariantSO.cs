using System;
using System.Collections.Generic;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.ScriptableObject.Serializable
{
    /// <summary>
    /// base の <see cref="FacialCharacterProfileSO"/> を継承し、差分だけを上書きする Profile Variant (HID-540)。
    /// 衣装違いのモデルごとに Profile を全部複製して直して回る手間をなくす（Material Variant と同じ考え方）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Variant も通常の Profile と同じフィールドを全部持つ（Editor で base と上書きを合成した結果を書き込む）。
    /// そのためランタイム・Timeline・REC・JSON 書き出しは Variant を通常の Profile と同じに扱う。
    /// base の変更は Editor が Variant へ流し込む（<c>Hidano.FacialControl.Editor.Variant.FacialCharacterProfileVariantSync</c>）。
    /// ビルド後に base の profile.json を差し替えても Variant には反映されない。
    /// </para>
    /// <para>
    /// 上書きできるのは、ベース表情・目線・参照モデル（それぞれ丸ごと）、表情ごとの AnimationClip / 遷移 /
    /// 抑止する表情、Adapter Binding のフィールド（リストは丸ごと）と Variant だけの binding。
    /// レイヤー・表情の構成（追加・削除・並び・id・layer・layerOverrideMask）は base のまま。
    /// Variant の Variant は扱わない（base に Variant を指定した場合は合成しない）。
    /// </para>
    /// </remarks>
    public sealed class FacialCharacterProfileVariantSO : FacialCharacterProfileSO
    {
        [SerializeField] private FacialCharacterProfileSO _baseProfile;

        [SerializeField] private bool _overrideBaseExpression;
        [SerializeField] private bool _overrideGaze;
        [SerializeField] private bool _overrideReferenceModel;

        [SerializeField] private List<ExpressionOverrideSerializable> _expressionOverrides = new List<ExpressionOverrideSerializable>();
        [SerializeField] private List<AdapterBindingOverrideSerializable> _adapterBindingOverrides = new List<AdapterBindingOverrideSerializable>();

        // 直近の合成で base から入れた binding の Slug（実体の先頭からの並び）。
        // 実体の binding が base 由来か Variant だけのものかを見分けるために合成が書く。
        [SerializeField, HideInInspector] private List<string> _inheritedBindingSlugs = new List<string>();

        /// <summary>継承元の Profile。</summary>
        public FacialCharacterProfileSO BaseProfile
        {
            get => _baseProfile;
            set => _baseProfile = value;
        }

        /// <summary>ベース表情タブを丸ごと上書きする。</summary>
        public bool OverrideBaseExpression
        {
            get => _overrideBaseExpression;
            set => _overrideBaseExpression = value;
        }

        /// <summary>目線タブ（<c>expressionBiases</c> を含む）を丸ごと上書きする。</summary>
        public bool OverrideGaze
        {
            get => _overrideGaze;
            set => _overrideGaze = value;
        }

        /// <summary>参照モデルを上書きする。</summary>
        public bool OverrideReferenceModel
        {
            get => _overrideReferenceModel;
            set => _overrideReferenceModel = value;
        }

        /// <summary>表情ごとの上書き（表情 id で引く）。</summary>
        public List<ExpressionOverrideSerializable> ExpressionOverrides
            => _expressionOverrides ??= new List<ExpressionOverrideSerializable>();

        /// <summary>Adapter Binding ごとの上書きと Variant だけの binding（Slug で引く）。</summary>
        public List<AdapterBindingOverrideSerializable> AdapterBindingOverrides
            => _adapterBindingOverrides ??= new List<AdapterBindingOverrideSerializable>();

        /// <summary>直近の合成で base から入れた binding の Slug（実体の先頭からの並び）。合成が書く。</summary>
        public List<string> InheritedBindingSlugs
            => _inheritedBindingSlugs ??= new List<string>();

        /// <summary>
        /// 合成に使える base があるとき true。base が未設定・自分自身・別の Variant（Variant の Variant）のときは false。
        /// </summary>
        public bool HasUsableBase
            => _baseProfile != null
               && !ReferenceEquals(_baseProfile, this)
               && !(_baseProfile is FacialCharacterProfileVariantSO);

        /// <summary>表情 id の上書きを返す。無ければ null。</summary>
        public ExpressionOverrideSerializable FindExpressionOverride(string expressionId)
        {
            if (string.IsNullOrEmpty(expressionId) || _expressionOverrides == null) return null;
            for (int i = 0; i < _expressionOverrides.Count; i++)
            {
                var entry = _expressionOverrides[i];
                if (entry != null && string.Equals(entry.expressionId, expressionId, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            return null;
        }

        /// <summary>Slug の binding 上書き（Variant だけの binding を含む）を返す。無ければ null。</summary>
        public AdapterBindingOverrideSerializable FindAdapterBindingOverride(string slug)
        {
            if (string.IsNullOrEmpty(slug) || _adapterBindingOverrides == null) return null;
            for (int i = 0; i < _adapterBindingOverrides.Count; i++)
            {
                var entry = _adapterBindingOverrides[i];
                if (entry != null && string.Equals(entry.slug, slug, StringComparison.Ordinal))
                {
                    return entry;
                }
            }

            return null;
        }
    }
}
