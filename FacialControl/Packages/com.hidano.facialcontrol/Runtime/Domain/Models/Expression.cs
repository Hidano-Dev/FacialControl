using System;

namespace Hidano.FacialControl.Domain.Models
{
    /// <summary>
    /// 表情定義。AnimationClip 由来の <see cref="ExpressionSnapshot"/> を <see cref="SnapshotId"/> で参照する不変オブジェクト。
    /// <para>
    /// Domain の primary identity は (Id, Name, Layer, OverrideMask, SnapshotId) の 5 値。
    /// Bridge field（<see cref="TransitionDuration"/> / <see cref="TransitionCurve"/> /
    /// <see cref="BlendShapeValues"/>）は互換目的で保持され、将来的に
    /// <see cref="ExpressionSnapshot"/> 経路へ移行後に撤去予定。
    /// </para>
    /// </summary>
    public readonly struct Expression
    {
        /// <summary>
        /// 表情遷移時間の既定値（秒）。1 / 15 秒 ≒ 0.0667 秒。
        /// SnapshotId / Bridge ctor、<see cref="ExpressionSnapshot"/> の既定値、
        /// <see cref="Hidano.FacialControl.Adapters.ScriptableObject.Serializable.ExpressionSerializable"/>
        /// 等、本値を参照する全箇所で source-of-truth として用いる。
        /// </summary>
        public const float DefaultTransitionDuration = 1f / 15f;

        /// <summary>
        /// 一意識別子（GUID）
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// 表情名
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 所属レイヤー名
        /// </summary>
        public string Layer { get; }

        /// <summary>
        /// 他レイヤーへのオーバーライド対象を示すビットフラグ。
        /// </summary>
        public LayerOverrideMask OverrideMask { get; }

        /// <summary>
        /// AnimationClip 由来の <see cref="ExpressionSnapshot"/> を識別する snapshot id。
        /// 通常は <see cref="Id"/> と同値で運用するが、別 snapshot を参照することも許される。
        /// </summary>
        public string SnapshotId { get; }

        // ===== Bridge fields (将来撤去予定) =====

        /// <summary>
        /// [Bridge] 遷移時間（0〜1 秒、範囲外は自動クランプ）。
        /// <see cref="ExpressionSnapshot.TransitionDuration"/> 経路へ移行後に撤去予定。
        /// </summary>
        public float TransitionDuration { get; }

        /// <summary>
        /// [Bridge] 遷移カーブ設定。<see cref="TransitionCurvePreset"/> 経路へ移行後に撤去予定。
        /// </summary>
        public TransitionCurve TransitionCurve { get; }

        /// <summary>
        /// [Bridge] BlendShape 値の配列。<see cref="ExpressionSnapshot.BlendShapes"/> 経路へ移行後に撤去予定。
        /// </summary>
        public ReadOnlyMemory<BlendShapeMapping> BlendShapeValues { get; }

        /// <summary>
        /// この表情の間だけリップシンクの口形を差し替える、音素ごとの Expression の対応表（HID-533）。
        /// </summary>
        /// <remarks>
        /// 例: smile の表に <c>A → mouth_a_smile</c> があれば、smile がアクティブな間の音素 A は
        /// mouth_a_smile の口形で出す（口を動かす強さはリップシンクの値のまま）。
        /// 音素は大文字小文字を区別しない。空の値の要素は取り除き、同じ音素が重なれば先の要素を使う。
        /// </remarks>
        public ReadOnlyMemory<PhonemeOverride> PhonemeOverrides { get; }

        /// <summary>
        /// この表情がアクティブな間、出力を止める Expression の id 一覧（抑止リスト。HID-531）。
        /// </summary>
        /// <remarks>
        /// 止める対象は Expression を扱う入力源（Normal / Analog / Overlay の各 binding、
        /// <c>FacialController.Activate</c>）から出た出力すべて。止める強さはこの表情の今の適用度に比例する。
        /// 自分自身の id、Profile に無い id は無視される。null / 空白の要素と重複は構築時に取り除く。
        /// </remarks>
        public ReadOnlyMemory<string> SuppressedExpressionIds { get; }

        /// <summary>
        /// この表情の間だけ、InputSystem の Overlay 行で重ねる Expression を別の Expression に差し替える対応表（HID-544）。
        /// </summary>
        /// <remarks>
        /// 例: ジト目の表に <c>blink → blink_jitome</c> があれば、ジト目がそのレイヤーで一番上にアクティブな間、
        /// Overlay 行の blink は blink_jitome の形で重ねる（重ねる強さは Overlay 行の入力値のまま）。
        /// 空の値の要素は取り除き、同じ Overlay Expression が重なれば先の要素を使う。
        /// </remarks>
        public ReadOnlyMemory<OverlayOverride> OverlayOverrides { get; }

        /// <summary>
        /// SnapshotId 参照型コンストラクタ。
        /// Bridge field（TransitionDuration / TransitionCurve / BlendShapeValues）は default 値で初期化される。
        /// </summary>
        /// <param name="id">一意識別子（空文字不可）</param>
        /// <param name="name">表情名（空文字不可）</param>
        /// <param name="layer">所属レイヤー名（空文字不可）</param>
        /// <param name="overrideMask">オーバーライド対象レイヤーのビットフラグ</param>
        /// <param name="snapshotId">AnimationClip 由来 snapshot の識別子（空文字不可）</param>
        public Expression(
            string id,
            string name,
            string layer,
            LayerOverrideMask overrideMask,
            string snapshotId,
            PhonemeOverride[] phonemeOverrides = null,
            string[] suppressedExpressionIds = null,
            OverlayOverride[] overlayOverrides = null)
        {
            if (id == null)
                throw new ArgumentNullException(nameof(id));
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("ID を空にすることはできません。", nameof(id));
            if (name == null)
                throw new ArgumentNullException(nameof(name));
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("名前を空にすることはできません。", nameof(name));
            if (layer == null)
                throw new ArgumentNullException(nameof(layer));
            if (string.IsNullOrWhiteSpace(layer))
                throw new ArgumentException("レイヤー名を空にすることはできません。", nameof(layer));
            if (snapshotId == null)
                throw new ArgumentNullException(nameof(snapshotId));
            if (string.IsNullOrWhiteSpace(snapshotId))
                throw new ArgumentException("SnapshotId を空にすることはできません。", nameof(snapshotId));

            Id = id;
            Name = name;
            Layer = layer;
            OverrideMask = overrideMask;
            SnapshotId = snapshotId;

            TransitionDuration = DefaultTransitionDuration;
            TransitionCurve = default;
            BlendShapeValues = Array.Empty<BlendShapeMapping>();
            PhonemeOverrides = CopyPhonemeOverrides(phonemeOverrides);
            SuppressedExpressionIds = CopySuppressedIds(suppressedExpressionIds);
            OverlayOverrides = CopyOverlayOverrides(overlayOverrides);
        }

        /// <summary>
        /// [Bridge ctor] 撤去予定の旧 API。
        /// 新規コードは SnapshotId 受けの ctor を使用すること。
        /// 配列パラメータは防御的コピーされる。
        /// </summary>
        /// <param name="id">一意識別子（空文字不可）</param>
        /// <param name="name">表情名（空文字不可）</param>
        /// <param name="layer">所属レイヤー名（空文字不可）</param>
        /// <param name="transitionDuration">遷移時間（0〜1 秒、範囲外は自動クランプ）</param>
        /// <param name="transitionCurve">遷移カーブ設定</param>
        /// <param name="blendShapeValues">BlendShape 値の配列。null の場合は空配列</param>
        /// <param name="phonemeOverrides">音素ごとの口形の差し替え表（HID-533）。null の場合は空配列</param>
        /// <param name="overrideMask">
        /// この表情がアクティブな間、抑制対象とする他レイヤーのビットフラグ。
        /// 既定値 <see cref="LayerOverrideMask.None"/>（後方互換）。
        /// </param>
        /// <param name="suppressedExpressionIds">
        /// この表情がアクティブな間に出力を止める Expression の id 配列（HID-531）。null の場合は空配列。
        /// </param>
        /// <param name="overlayOverrides">Overlay で重ねる Expression の差し替え表（HID-544）。null の場合は空配列</param>
        public Expression(
            string id,
            string name,
            string layer,
            float transitionDuration = DefaultTransitionDuration,
            TransitionCurve transitionCurve = default,
            BlendShapeMapping[] blendShapeValues = null,
            PhonemeOverride[] phonemeOverrides = null,
            LayerOverrideMask overrideMask = LayerOverrideMask.None,
            string[] suppressedExpressionIds = null,
            OverlayOverride[] overlayOverrides = null)
        {
            if (id == null)
                throw new ArgumentNullException(nameof(id));
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("ID を空にすることはできません。", nameof(id));
            if (name == null)
                throw new ArgumentNullException(nameof(name));
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("名前を空にすることはできません。", nameof(name));
            if (layer == null)
                throw new ArgumentNullException(nameof(layer));
            if (string.IsNullOrWhiteSpace(layer))
                throw new ArgumentException("レイヤー名を空にすることはできません。", nameof(layer));

            Id = id;
            Name = name;
            Layer = layer;
            OverrideMask = overrideMask;
            SnapshotId = id;
            TransitionDuration = Math.Clamp(transitionDuration, 0f, 1f);
            TransitionCurve = transitionCurve;

            if (blendShapeValues != null)
            {
                var bsCopy = new BlendShapeMapping[blendShapeValues.Length];
                Array.Copy(blendShapeValues, bsCopy, blendShapeValues.Length);
                BlendShapeValues = bsCopy;
            }
            else
            {
                BlendShapeValues = Array.Empty<BlendShapeMapping>();
            }

            PhonemeOverrides = CopyPhonemeOverrides(phonemeOverrides);
            SuppressedExpressionIds = CopySuppressedIds(suppressedExpressionIds);
            OverlayOverrides = CopyOverlayOverrides(overlayOverrides);
        }

        // どちらかの id が空の要素と、同じ Overlay Expression の 2 件目以降を取り除いてコピーする。
        private static ReadOnlyMemory<OverlayOverride> CopyOverlayOverrides(OverlayOverride[] source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<OverlayOverride>();
            }

            var buffer = new OverlayOverride[source.Length];
            int count = 0;
            for (int i = 0; i < source.Length; i++)
            {
                var entry = source[i];
                if (string.IsNullOrWhiteSpace(entry.OverlayExpressionId) || string.IsNullOrWhiteSpace(entry.ExpressionId))
                {
                    continue;
                }

                bool duplicate = false;
                for (int j = 0; j < count; j++)
                {
                    if (string.Equals(buffer[j].OverlayExpressionId, entry.OverlayExpressionId, StringComparison.Ordinal))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                {
                    buffer[count++] = entry;
                }
            }

            if (count == 0)
            {
                return Array.Empty<OverlayOverride>();
            }
            if (count != buffer.Length)
            {
                Array.Resize(ref buffer, count);
            }
            return buffer;
        }

        /// <summary>
        /// Overlay で重ねる Expression <paramref name="overlayExpressionId"/> の差し替え先 Expression id を探す（Ordinal 比較）。
        /// </summary>
        /// <param name="overlayExpressionId">Overlay で重ねる Expression の id。null / 空文字なら false。</param>
        /// <param name="expressionId">見つかった差し替え先の id。見つからなければ null。</param>
        public bool TryGetOverlayOverride(string overlayExpressionId, out string expressionId)
        {
            expressionId = null;
            if (string.IsNullOrEmpty(overlayExpressionId))
            {
                return false;
            }

            var span = OverlayOverrides.Span;
            for (int i = 0; i < span.Length; i++)
            {
                if (string.Equals(span[i].OverlayExpressionId, overlayExpressionId, StringComparison.Ordinal))
                {
                    expressionId = span[i].ExpressionId;
                    return true;
                }
            }
            return false;
        }

        // 音素か Expression id が空の要素と、同じ音素の 2 件目以降を取り除いてコピーする。
        private static ReadOnlyMemory<PhonemeOverride> CopyPhonemeOverrides(PhonemeOverride[] source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<PhonemeOverride>();
            }

            var buffer = new PhonemeOverride[source.Length];
            int count = 0;
            for (int i = 0; i < source.Length; i++)
            {
                var entry = source[i];
                if (string.IsNullOrWhiteSpace(entry.Phoneme) || string.IsNullOrWhiteSpace(entry.ExpressionId))
                {
                    continue;
                }

                bool duplicate = false;
                for (int j = 0; j < count; j++)
                {
                    if (PhonemeOverride.PhonemeEquals(buffer[j].Phoneme, entry.Phoneme))
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (!duplicate)
                {
                    buffer[count++] = entry;
                }
            }

            if (count == 0)
            {
                return Array.Empty<PhonemeOverride>();
            }
            if (count != buffer.Length)
            {
                Array.Resize(ref buffer, count);
            }
            return buffer;
        }

        /// <summary>
        /// 音素 <paramref name="phoneme"/> の口形の差し替え先 Expression id を探す（大文字小文字を区別しない）。
        /// </summary>
        /// <param name="phoneme">音素の id。null / 空文字なら false。</param>
        /// <param name="expressionId">見つかった差し替え先の id。見つからなければ null。</param>
        public bool TryGetPhonemeOverride(string phoneme, out string expressionId)
        {
            expressionId = null;
            if (string.IsNullOrEmpty(phoneme))
            {
                return false;
            }

            var span = PhonemeOverrides.Span;
            for (int i = 0; i < span.Length; i++)
            {
                if (PhonemeOverride.PhonemeEquals(span[i].Phoneme, phoneme))
                {
                    expressionId = span[i].ExpressionId;
                    return true;
                }
            }
            return false;
        }

        // null / 空白の要素と重複を取り除いてコピーする。
        private static ReadOnlyMemory<string> CopySuppressedIds(string[] source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<string>();
            }

            var buffer = new string[source.Length];
            int count = 0;
            for (int i = 0; i < source.Length; i++)
            {
                string id = source[i];
                if (string.IsNullOrWhiteSpace(id) || Array.IndexOf(buffer, id, 0, count) >= 0)
                {
                    continue;
                }
                buffer[count++] = id;
            }

            if (count == 0)
            {
                return Array.Empty<string>();
            }
            if (count != buffer.Length)
            {
                Array.Resize(ref buffer, count);
            }
            return buffer;
        }

        /// <summary>
        /// <paramref name="expressionId"/> がこの表情の抑止リストにあるか（Ordinal 比較）。
        /// </summary>
        /// <param name="expressionId">調べる Expression の id。null / 空文字なら false。</param>
        public bool Suppresses(string expressionId)
        {
            if (string.IsNullOrEmpty(expressionId))
            {
                return false;
            }

            var span = SuppressedExpressionIds.Span;
            for (int i = 0; i < span.Length; i++)
            {
                if (string.Equals(span[i], expressionId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 表情の人間可読表現を返す（<c>{Id}:{Name}@{Layer}</c> 形式）。
        /// </summary>
        public override string ToString()
        {
            return $"{Id}:{Name}@{Layer}";
        }
    }
}
