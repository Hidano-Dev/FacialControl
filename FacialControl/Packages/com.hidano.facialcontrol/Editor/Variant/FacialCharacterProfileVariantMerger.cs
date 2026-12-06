using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.Json.Dto;
using Hidano.FacialControl.Adapters.ScriptableObject;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;

namespace Hidano.FacialControl.Editor.Variant
{
    /// <summary>
    /// Profile Variant (HID-540) の合成。base と上書きの記録から Variant の実体（全フィールド）を作る。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 合成は 2 段で行う（<see cref="Sync"/>）。
    /// <list type="number">
    /// <item><see cref="CaptureOverrides"/>: Variant の実体のうち上書きしている値を、上書きの記録へ写す
    /// （Inspector は実体のフィールドを直接編集するため）。</item>
    /// <item><see cref="Rebuild"/>: base の値を複製し、上書きの記録を当てて実体を作り直す。</item>
    /// </list>
    /// 上書きしていない値への編集は Rebuild で base の値に戻る。
    /// </para>
    /// <para>
    /// base の値は必ず複製して Variant に入れる（<see cref="SerializableDeepCopy"/>）。特に AdapterBinding は
    /// 実行時の状態をインスタンスに持つため、base と共有すると 2 体目が無言で動かなくなる。
    /// </para>
    /// </remarks>
    public static class FacialCharacterProfileVariantMerger
    {
        /// <summary>
        /// 上書きの記録を実体から取り込み（<see cref="CaptureOverrides"/>）、base から実体を作り直す
        /// （<see cref="Rebuild"/>）。合成に使える base が無ければ何もせず false。
        /// </summary>
        public static bool Sync(FacialCharacterProfileVariantSO variant)
        {
            if (variant == null || !variant.HasUsableBase) return false;
            CaptureOverrides(variant);
            Rebuild(variant);
            return true;
        }

        /// <summary>
        /// Variant の実体のうち上書きしている値を、上書きの記録へ写す。
        /// 実体に無い（base で id / Slug が変わった）記録は値をそのまま残す。
        /// </summary>
        public static void CaptureOverrides(FacialCharacterProfileVariantSO variant)
        {
            if (variant == null) return;

            CaptureExpressionOverrides(variant);
            CaptureAdapterBindingOverrides(variant);
        }

        private static void CaptureExpressionOverrides(FacialCharacterProfileVariantSO variant)
        {
            var records = variant.ExpressionOverrides;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || !record.HasAnyOverride) continue;

                var materialized = FindExpression(variant.Expressions, record.expressionId);
                if (materialized == null) continue;

                if (record.overrideAnimationClip)
                {
                    record.animationClip = materialized.animationClip;
                }

                if (record.overrideTransition)
                {
                    record.transitionDuration = materialized.transitionDuration;
                    record.transitionCurve = SerializableDeepCopy.Copy(materialized.transitionCurve)
                                             ?? new TransitionCurveSerializable();
                }

                if (record.overrideSuppressedExpressions)
                {
                    record.suppressedExpressions = materialized.suppressedExpressions != null
                        ? new List<string>(materialized.suppressedExpressions)
                        : new List<string>();
                }
            }
        }

        private static void CaptureAdapterBindingOverrides(FacialCharacterProfileVariantSO variant)
        {
            var records = variant.AdapterBindingOverrides;
            var inherited = variant.InheritedBindingSlugs;
            var addedRecords = new List<AdapterBindingOverrideSerializable>();
            var bindings = variant.AdapterBindings;

            // 型を解決できず null になっている Variant だけの binding の記録（values も null）。null の実体と
            // 出てきた順に対応付けて残す（パッケージを一時的に外しても、戻せば binding が戻るように）。
            var unresolvedAdded = new List<AdapterBindingOverrideSerializable>();
            // 値の変わらない記録は今のインスタンスを使い続ける（SerializeReference の参照 ID を変えない）。
            var previousAdded = new List<AdapterBindingOverrideSerializable>();
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if (r == null || !r.added) continue;
                if (r.values == null) unresolvedAdded.Add(r);
                else previousAdded.Add(r);
            }

            int unresolvedIndex = 0;

            // 実体は「base の binding（base の順）→ Variant だけの binding」の順に並ぶ（Rebuild が作る順。
            // Variant の Inspector では base の binding の並べ替え・削除・Slug の変更をさせない）。
            // 先頭から base の数までで Slug が一致するものを base 由来とみなす。
            for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (binding == null)
                {
                    if (i >= inherited.Count && unresolvedIndex < unresolvedAdded.Count)
                    {
                        addedRecords.Add(unresolvedAdded[unresolvedIndex++]);
                    }

                    continue;
                }

                string slug = binding.Slug ?? string.Empty;

                if (i < inherited.Count && string.Equals(inherited[i], slug, StringComparison.Ordinal))
                {
                    if (IsAmbiguousInheritedSlug(inherited, slug)) continue;
                    var record = FindInheritedBindingRecord(records, slug);
                    // 型が違う（base で型が変わった）ときは上書きの値を残す。当たらないまま消さないため。
                    if (record != null && (record.values == null || record.values.GetType() == binding.GetType()))
                    {
                        if (record.values == null || !SerializableDeepCopy.ValueEquals(record.values, binding))
                        {
                            record.values = SerializableDeepCopy.Copy(binding);
                        }
                    }

                    continue;
                }

                // base から来ていない binding は Variant だけの binding（Inspector で追加したもの）。
                var reused = TakeEqualAddedRecord(previousAdded, slug, binding);
                addedRecords.Add(reused ?? new AdapterBindingOverrideSerializable
                {
                    slug = slug,
                    added = true,
                    values = SerializableDeepCopy.Copy(binding),
                });
            }
            // 実体に現れなかった型未解決の記録は、Inspector で削除されたものなので捨てる
            // （Rebuild は型未解決の記録にも null の実体を作るため、合成済みの Variant では必ず実体に現れる）。

            // Variant だけの binding の記録は実体の並びで作り直す（削除・Slug の変更・並べ替えをそのまま反映する）。
            records.RemoveAll(r => r == null || r.added);
            records.AddRange(addedRecords);
        }

        private static bool IsSnapshotContentEmpty(ExpressionSnapshotDto snapshot)
        {
            return (snapshot.blendShapes == null || snapshot.blendShapes.Count == 0)
                   && (snapshot.bones == null || snapshot.bones.Count == 0)
                   && (snapshot.rendererPaths == null || snapshot.rendererPaths.Count == 0);
        }

        private static AdapterBindingOverrideSerializable TakeEqualAddedRecord(
            List<AdapterBindingOverrideSerializable> candidates, string slug, AdapterBindingBase binding)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                if (!string.Equals(candidate.slug, slug, StringComparison.Ordinal)) continue;
                if (!SerializableDeepCopy.ValueEquals(candidate.values, binding)) continue;
                candidates.RemoveAt(i);
                return candidate;
            }

            return null;
        }

        /// <summary>
        /// base の binding の Slug が空か base 内で重複していて、上書きの紐付けに使えないとき true。
        /// このような binding はフィールドの上書きをせず、base のまま使う。
        /// </summary>
        public static bool IsAmbiguousInheritedSlug(IReadOnlyList<string> inheritedSlugs, string slug)
        {
            if (string.IsNullOrEmpty(slug)) return true;
            int count = 0;
            for (int i = 0; i < inheritedSlugs.Count; i++)
            {
                if (string.Equals(inheritedSlugs[i], slug, StringComparison.Ordinal) && ++count > 1) return true;
            }

            return false;
        }

        /// <summary>base を複製し、上書きの記録を当てて Variant の実体を作り直す。</summary>
        public static void Rebuild(FacialCharacterProfileVariantSO variant)
        {
            if (variant == null || !variant.HasUsableBase) return;
            var baseProfile = variant.BaseProfile;

            variant.SchemaVersion = baseProfile.SchemaVersion;
            variant.ReplaceLayers(SerializableDeepCopy.Copy(baseProfile.Layers) ?? new List<LayerDefinitionSerializable>());
            variant.ReplaceRendererPaths(SerializableDeepCopy.Copy(baseProfile.RendererPaths) ?? new List<string>());
            variant.ReplaceExpressions(BuildExpressions(baseProfile, variant));

            if (!variant.OverrideBaseExpression)
            {
                variant.ReplaceBaseExpression(SerializableDeepCopy.Copy(baseProfile.BaseExpression));
            }

            if (!variant.OverrideGaze)
            {
                var channels = new List<GazeChannel>();
                var source = baseProfile.GazeChannels;
                for (int i = 0; i < source.Count; i++)
                {
                    channels.Add(SerializableDeepCopy.Copy(source[i]));
                }

                variant.ReplaceGazeChannels(channels);
            }

            if (!variant.OverrideReferenceModel)
            {
                variant.ReferenceModel = baseProfile.ReferenceModel;
            }

            RebuildAdapterBindings(baseProfile, variant);
        }

        private static List<ExpressionSerializable> BuildExpressions(
            FacialCharacterProfileSO baseProfile, FacialCharacterProfileVariantSO variant)
        {
            var source = baseProfile.Expressions;
            var previous = variant.Expressions;
            var result = new List<ExpressionSerializable>(source != null ? source.Count : 0);
            if (source == null) return result;

            for (int i = 0; i < source.Count; i++)
            {
                var expression = SerializableDeepCopy.Copy(source[i]);
                if (expression != null)
                {
                    ApplyExpressionOverride(expression, variant.FindExpressionOverride(expression.id));

                    // clip の無い表情は焼き直されず base の snapshot をそのまま継承する。ただし base が snapshot を
                    // 持たない（null）ときに Variant 側が空の snapshot を持っているなら、それを使い続ける
                    // （null と空の違いだけで毎回変更扱いになるのを避ける。中身のある snapshot は必ず base に合わせる）。
                    if (expression.animationClip == null)
                    {
                        // snapshot の遷移時間は書き出し（BuildProfileSnapshotDto）が表情の遷移時間で上書きする派生値なので、
                        // 比較の前に同じ値へそろえる。
                        if (expression.cachedSnapshot != null)
                        {
                            expression.cachedSnapshot.transitionDuration = expression.transitionDuration;
                        }

                        var current = FindExpression(previous, expression.id);
                        if (current != null && current.animationClip == null && current.cachedSnapshot != null
                            && (expression.cachedSnapshot == null
                                ? IsSnapshotContentEmpty(current.cachedSnapshot)
                                : SerializableDeepCopy.ValueEquals(current.cachedSnapshot, expression.cachedSnapshot)))
                        {
                            expression.cachedSnapshot = current.cachedSnapshot;
                        }
                    }
                }

                result.Add(expression);
            }

            return result;
        }

        private static void ApplyExpressionOverride(ExpressionSerializable expression, ExpressionOverrideSerializable record)
        {
            if (record == null) return;

            if (record.overrideAnimationClip)
            {
                if (!ReferenceEquals(expression.animationClip, record.animationClip))
                {
                    // clip 由来のデータは base のものを使わず、Variant で焼き直す。
                    expression.cachedSnapshot = null;
                }

                expression.animationClip = record.animationClip;
            }

            if (record.overrideTransition)
            {
                expression.transitionDuration = record.transitionDuration;
                expression.transitionCurve = SerializableDeepCopy.Copy(record.transitionCurve)
                                             ?? new TransitionCurveSerializable();
            }

            if (record.overrideSuppressedExpressions)
            {
                expression.suppressedExpressions = record.suppressedExpressions != null
                    ? new List<string>(record.suppressedExpressions)
                    : new List<string>();
            }
        }

        private static void RebuildAdapterBindings(FacialCharacterProfileSO baseProfile, FacialCharacterProfileVariantSO variant)
        {
            var records = variant.AdapterBindingOverrides;
            var source = baseProfile.AdapterBindings;
            var result = new List<AdapterBindingBase>();
            var inheritedSlugs = new List<string>();

            // InheritedBindingSlugs は実体と同じ位置で base 由来かを判定するので、null の位置にも 1 つ積む
            // （積まないと後ろの base の binding が Variant だけの binding と誤判定されて複製が増える）。
            for (int i = 0; i < source.Count; i++)
            {
                inheritedSlugs.Add(source[i] != null ? source[i].Slug ?? string.Empty : string.Empty);
            }

            for (int i = 0; i < source.Count; i++)
            {
                var baseBinding = source[i];
                // 型が見つからない binding（null）も base と同じ位置に残す。
                var binding = SerializableDeepCopy.Copy(baseBinding);
                if (binding != null)
                {
                    string slug = binding.Slug ?? string.Empty;
                    // Slug が空・重複の binding はどれに当てる上書きか決められないので base のまま使う。
                    var record = IsAmbiguousInheritedSlug(inheritedSlugs, slug) ? null : FindInheritedBindingRecord(records, slug);
                    if (record != null && record.values != null && record.overriddenFields != null)
                    {
                        for (int f = 0; f < record.overriddenFields.Count; f++)
                        {
                            string field = record.overriddenFields[f];
                            // Slug は binding の紐付けに使うキーなので上書きしない。
                            if (string.Equals(field, nameof(AdapterBindingBase.Slug), StringComparison.Ordinal)) continue;
                            SerializableDeepCopy.CopyField(record.values, binding, field);
                        }
                    }
                }

                result.Add(binding);
            }

            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || !record.added) continue;
                if (record.values == null)
                {
                    // 型を解決できない Variant だけの binding は、位置を保つため null のまま残す（記録は消さない）。
                    result.Add(null);
                    continue;
                }

                var binding = SerializableDeepCopy.Copy(record.values);
                binding.Slug = record.slug;
                result.Add(binding);
            }

            // 値が変わらない binding は今のインスタンスを使い続ける。SerializeReference の参照 ID が保存のたびに
            // 変わってアセットの差分が出続けるのを避けるため（インスタンスは Variant だけのもので base と共有しない）。
            var previous = variant.AdapterBindings;
            for (int i = 0; i < result.Count && i < previous.Count; i++)
            {
                var current = previous[i];
                if (current != null && result[i] != null && SerializableDeepCopy.ValueEquals(current, result[i]))
                {
                    result[i] = current;
                }
            }

            variant.ReplaceAdapterBindings(result);
            variant.InheritedBindingSlugs.Clear();
            variant.InheritedBindingSlugs.AddRange(inheritedSlugs);
        }

        // ====================================================================
        // Inspector 向けの診断
        // ====================================================================

        /// <summary>
        /// base に同じ id の表情が無い（base で id が変わった・消えた）表情の上書きを返す。
        /// </summary>
        public static List<ExpressionOverrideSerializable> FindOrphanExpressionOverrides(FacialCharacterProfileVariantSO variant)
        {
            var result = new List<ExpressionOverrideSerializable>();
            if (variant == null || !variant.HasUsableBase) return result;

            var records = variant.ExpressionOverrides;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || !record.HasAnyOverride) continue;
                if (FindExpression(variant.BaseProfile.Expressions, record.expressionId) == null)
                {
                    result.Add(record);
                }
            }

            return result;
        }

        /// <summary>
        /// base に同じ Slug の binding が無い（base で Slug が変わった・消えた）binding の上書きを返す。
        /// Variant だけの binding は含まない。
        /// </summary>
        public static List<AdapterBindingOverrideSerializable> FindOrphanAdapterBindingOverrides(FacialCharacterProfileVariantSO variant)
        {
            var result = new List<AdapterBindingOverrideSerializable>();
            if (variant == null || !variant.HasUsableBase) return result;

            var baseSlugs = new HashSet<string>(StringComparer.Ordinal);
            var source = variant.BaseProfile.AdapterBindings;
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null) baseSlugs.Add(source[i].Slug ?? string.Empty);
            }

            var records = variant.AdapterBindingOverrides;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || record.added) continue;
                if (record.overriddenFields == null || record.overriddenFields.Count == 0) continue;
                if (!baseSlugs.Contains(record.slug ?? string.Empty))
                {
                    result.Add(record);
                }
            }

            return result;
        }

        /// <summary>
        /// 抑止する表情を上書きしている表情のうち、base に存在しない表情 id を指しているものを
        /// （上書きしている表情の id, 存在しない id）で返す。
        /// </summary>
        public static List<(string expressionId, string missingId)> FindMissingSuppressedExpressionIds(FacialCharacterProfileVariantSO variant)
        {
            var result = new List<(string, string)>();
            if (variant == null || !variant.HasUsableBase) return result;

            var records = variant.ExpressionOverrides;
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record == null || !record.overrideSuppressedExpressions || record.suppressedExpressions == null) continue;
                for (int s = 0; s < record.suppressedExpressions.Count; s++)
                {
                    string id = record.suppressedExpressions[s];
                    if (string.IsNullOrEmpty(id)) continue;
                    if (FindExpression(variant.BaseProfile.Expressions, id) == null)
                    {
                        result.Add((record.expressionId, id));
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// 合成後の binding の Slug のうち重複しているものを返す（base の binding と Variant だけの binding を合わせて数える）。
        /// 空の Slug は数えない。
        /// </summary>
        public static List<string> FindDuplicateSlugs(FacialCharacterProfileSO profile)
        {
            var result = new List<string>();
            if (profile == null) return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var bindings = profile.AdapterBindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                string slug = bindings[i]?.Slug;
                if (string.IsNullOrEmpty(slug)) continue;
                if (!seen.Add(slug) && !result.Contains(slug))
                {
                    result.Add(slug);
                }
            }

            return result;
        }

        // ====================================================================
        // 上書きの記録の操作（Inspector から使う）
        // ====================================================================

        /// <summary>表情 id の上書きの記録を返す。無ければ作る。</summary>
        public static ExpressionOverrideSerializable GetOrAddExpressionOverride(FacialCharacterProfileVariantSO variant, string expressionId)
        {
            var record = variant.FindExpressionOverride(expressionId);
            if (record != null) return record;

            record = new ExpressionOverrideSerializable { expressionId = expressionId ?? string.Empty };
            variant.ExpressionOverrides.Add(record);
            return record;
        }

        /// <summary>
        /// 紐付かなくなった表情の上書きを、base の別の表情（<paramref name="newExpressionId"/>）へ付け直す。
        /// 付け直し先に既にある上書きは置き換える。上書きの値は保ったまま実体にも当てる
        /// （次の <see cref="Sync"/> の取り込みで、付け直し先の今の値に上書きされないようにする）。
        /// </summary>
        public static void RelinkExpressionOverride(
            FacialCharacterProfileVariantSO variant, ExpressionOverrideSerializable record, string newExpressionId)
        {
            if (variant == null || record == null || string.IsNullOrEmpty(newExpressionId)) return;

            variant.ExpressionOverrides.RemoveAll(r => r != null && !ReferenceEquals(r, record)
                && string.Equals(r.expressionId, newExpressionId, StringComparison.Ordinal));
            record.expressionId = newExpressionId;
            var materialized = FindExpression(variant.Expressions, newExpressionId);
            if (materialized != null)
            {
                ApplyExpressionOverride(materialized, record);
            }
        }

        /// <summary>
        /// 紐付かなくなった binding の上書きを、base の別の binding（<paramref name="newSlug"/>）へ付け直す。
        /// 付け直し先に既にある上書きは置き換える。上書きの値は保ったまま実体にも当てる。
        /// </summary>
        public static void RelinkAdapterBindingOverride(
            FacialCharacterProfileVariantSO variant, AdapterBindingOverrideSerializable record, string newSlug)
        {
            if (variant == null || record == null || record.added || string.IsNullOrEmpty(newSlug)) return;

            variant.AdapterBindingOverrides.RemoveAll(r => r != null && !ReferenceEquals(r, record) && !r.added
                && string.Equals(r.slug, newSlug, StringComparison.Ordinal));
            record.slug = newSlug;
            if (record.values != null) record.values.Slug = newSlug;

            var bindings = variant.AdapterBindings;
            var inherited = variant.InheritedBindingSlugs;
            for (int i = 0; i < bindings.Count && i < inherited.Count; i++)
            {
                var binding = bindings[i];
                if (binding == null || !string.Equals(inherited[i], newSlug, StringComparison.Ordinal)) continue;
                if (record.values == null || record.overriddenFields == null) break;
                for (int f = 0; f < record.overriddenFields.Count; f++)
                {
                    string field = record.overriddenFields[f];
                    if (string.Equals(field, nameof(AdapterBindingBase.Slug), StringComparison.Ordinal)) continue;
                    SerializableDeepCopy.CopyField(record.values, binding, field);
                }

                break;
            }
        }

        /// <summary>
        /// base の binding（Slug）の 1 フィールドの上書きを切り替える。上書きを始めるときは今の値をそのまま使う。
        /// </summary>
        public static void SetAdapterBindingFieldOverridden(
            FacialCharacterProfileVariantSO variant, string slug, string fieldName, bool overridden)
        {
            if (variant == null || string.IsNullOrEmpty(fieldName)) return;

            var record = FindInheritedBindingRecord(variant.AdapterBindingOverrides, slug ?? string.Empty);
            if (record == null)
            {
                if (!overridden) return;
                // Slug が空・重複の base の binding には上書きを付けられない（どれに当てるか決められない）。
                if (IsAmbiguousInheritedSlug(variant.InheritedBindingSlugs, slug)) return;
                record = new AdapterBindingOverrideSerializable { slug = slug ?? string.Empty };
                variant.AdapterBindingOverrides.Add(record);
            }

            record.overriddenFields ??= new List<string>();
            record.overriddenFields.RemoveAll(f => string.Equals(f, fieldName, StringComparison.Ordinal));
            if (overridden)
            {
                record.overriddenFields.Add(fieldName);
            }

            if (record.overriddenFields.Count == 0)
            {
                variant.AdapterBindingOverrides.Remove(record);
            }
        }

        /// <summary>Slug の binding（base から来たもの）のフィールドを上書きしているとき true。</summary>
        public static bool IsAdapterBindingFieldOverridden(FacialCharacterProfileVariantSO variant, string slug, string fieldName)
        {
            if (variant == null) return false;
            var record = FindInheritedBindingRecord(variant.AdapterBindingOverrides, slug ?? string.Empty);
            return record != null && record.IsFieldOverridden(fieldName);
        }

        // ====================================================================
        // helper
        // ====================================================================

        private static ExpressionSerializable FindExpression(List<ExpressionSerializable> expressions, string id)
        {
            if (expressions == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < expressions.Count; i++)
            {
                var expression = expressions[i];
                if (expression != null && string.Equals(expression.id, id, StringComparison.Ordinal))
                {
                    return expression;
                }
            }

            return null;
        }

        private static AdapterBindingOverrideSerializable FindInheritedBindingRecord(
            List<AdapterBindingOverrideSerializable> records, string slug)
        {
            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                if (record != null && !record.added && string.Equals(record.slug ?? string.Empty, slug, StringComparison.Ordinal))
                {
                    return record;
                }
            }

            return null;
        }

    }
}
