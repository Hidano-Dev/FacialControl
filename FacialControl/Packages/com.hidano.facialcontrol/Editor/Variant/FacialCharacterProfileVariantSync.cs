using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Editor.AutoExport;
using Hidano.FacialControl.Editor.Sampling;
using UnityEditor;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using PackageSource = UnityEditor.PackageManager.PackageSource;

namespace Hidano.FacialControl.Editor.Variant
{
    /// <summary>
    /// Profile Variant (HID-540) を base に追従させる Editor の入口。
    /// </summary>
    /// <remarks>
    /// base の変更は次の経路で Variant へ流し込む。
    /// <list type="bullet">
    /// <item>base の .asset が保存・再インポートされたとき（<see cref="FacialCharacterProfileVariantPostprocessor"/>）。
    /// Inspector の自動保存もここを通る。</item>
    /// <item>Play 突入・ビルド前の一括書き出し（<see cref="FacialCharacterProfileAutoExporter.ExportAll"/>）。</item>
    /// <item>Variant の Inspector の自動保存。</item>
    /// </list>
    /// 流し込んだ Variant は profile.json も書き出し直す。書き出しイベントで Timeline のベイクも dirty になる。
    /// </remarks>
    public static class FacialCharacterProfileVariantSync
    {
        /// <summary>
        /// Variant を base と上書きから合成し直し、clip 由来のデータを焼き直す。中身が変わったときだけ dirty にして保存する。
        /// </summary>
        /// <param name="variant">対象。</param>
        /// <param name="export">合成後に profile.json を書き出すとき true。</param>
        /// <returns>Variant の中身が変わったとき true。</returns>
        public static bool SyncAndSave(FacialCharacterProfileVariantSO variant, bool export)
        {
            if (variant == null || !variant.HasUsableBase) return false;
            // 読み取り専用のパッケージ内の Variant は書き換えない（保存できず、メモリとディスクがずれるだけになる）。
            if (!IsWritableAsset(variant)) return false;

            bool changed = SyncInMemory(variant);
            if (changed)
            {
                EditorUtility.SetDirty(variant);
                if (EditorUtility.IsPersistent(variant))
                {
                    AssetDatabase.SaveAssetIfDirty(variant);
                }

                RaiseSynced(variant);
            }

            if (export && EditorUtility.IsPersistent(variant))
            {
                FacialCharacterProfileAutoExporter.ExportIfEnabled(variant);
            }

            return changed;
        }

        /// <summary>
        /// <see cref="SyncAndSave"/> が Variant の中身を変えた直後に発火する。開いている Variant の Inspector が
        /// 表示を作り直すために使う。
        /// </summary>
        public static event Action<FacialCharacterProfileVariantSO> Synced;

        private static void RaiseSynced(FacialCharacterProfileVariantSO variant)
        {
            var handlers = Synced;
            if (handlers == null) return;
            var invocationList = handlers.GetInvocationList();
            for (int i = 0; i < invocationList.Length; i++)
            {
                try
                {
                    ((Action<FacialCharacterProfileVariantSO>)invocationList[i])(variant);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        /// <summary>
        /// Variant を合成し直して clip 由来のデータを焼き直す（保存はしない）。中身が変わったとき true。
        /// </summary>
        public static bool SyncInMemory(FacialCharacterProfileVariantSO variant)
        {
            return SyncInMemory(variant, new AnimationClipExpressionSampler());
        }

        /// <summary>
        /// <see cref="SyncInMemory(FacialCharacterProfileVariantSO)"/> の sampler を差し替えられる版。
        /// </summary>
        public static bool SyncInMemory(FacialCharacterProfileVariantSO variant, IExpressionAnimationClipSampler sampler)
        {
            if (variant == null || !variant.HasUsableBase) return false;

            string before = EditorJsonUtility.ToJson(variant);
            FacialCharacterProfileVariantMerger.Sync(variant);
            FacialCharacterProfileExporter.SampleAnimationClipsIntoCachedSnapshots(
                variant, sampler ?? new AnimationClipExpressionSampler());
            string after = EditorJsonUtility.ToJson(variant);
            return !string.Equals(before, after, StringComparison.Ordinal);
        }

        /// <summary><paramref name="baseProfile"/> を base にしている Variant をすべて合成し直す。</summary>
        public static int SyncVariantsOf(FacialCharacterProfileSO baseProfile, bool export)
        {
            if (baseProfile == null || baseProfile is FacialCharacterProfileVariantSO) return 0;

            int changed = 0;
            foreach (var variant in FindVariantsOf(baseProfile))
            {
                try
                {
                    if (SyncAndSave(variant, export)) changed++;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[FacialCharacterProfileVariant] '{AssetDatabase.GetAssetPath(variant)}' を base に合わせられませんでした: {ex.Message}");
                }
            }

            return changed;
        }

        /// <summary>プロジェクト内の Variant をすべて合成し直す（書き出しはしない）。</summary>
        public static int SyncAll()
        {
            int changed = 0;
            foreach (var variant in FindAllVariants())
            {
                try
                {
                    if (SyncAndSave(variant, export: false)) changed++;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[FacialCharacterProfileVariant] '{AssetDatabase.GetAssetPath(variant)}' を base に合わせられませんでした: {ex.Message}");
                }
            }

            return changed;
        }

        /// <summary>プロジェクト内の Variant を列挙する。</summary>
        public static IEnumerable<FacialCharacterProfileVariantSO> FindAllVariants()
        {
            var guids = AssetDatabase.FindAssets("t:" + nameof(FacialCharacterProfileVariantSO));
            for (int i = 0; i < guids.Length; i++)
            {
                var path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path)) continue;
                var variant = AssetDatabase.LoadAssetAtPath<FacialCharacterProfileVariantSO>(path);
                if (variant != null) yield return variant;
            }
        }

        /// <summary><paramref name="baseProfile"/> を base にしている Variant を列挙する。</summary>
        public static IEnumerable<FacialCharacterProfileVariantSO> FindVariantsOf(FacialCharacterProfileSO baseProfile)
        {
            if (baseProfile == null) yield break;
            foreach (var variant in FindAllVariants())
            {
                if (ReferenceEquals(variant.BaseProfile, baseProfile)) yield return variant;
            }
        }

        /// <summary>
        /// アセットを書き換えてよい場所にあるとき true。Registry / Git などから入れたパッケージ内（読み取り専用）なら false。
        /// </summary>
        public static bool IsWritableAsset(UnityEngine.Object asset)
        {
            if (asset == null) return false;
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) return true;

            var package = PackageInfo.FindForAssetPath(path);
            if (package == null) return true;
            return package.source == PackageSource.Embedded || package.source == PackageSource.Local;
        }
    }

    /// <summary>base の Profile が保存・再インポートされたら、その Variant を合成し直す (HID-540)。</summary>
    internal sealed class FacialCharacterProfileVariantPostprocessor : AssetPostprocessor
    {
        private static readonly HashSet<string> PendingBasePaths = new HashSet<string>(StringComparer.Ordinal);
        private static bool _scheduled;

        private static void OnPostprocessAllAssets(
            string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            for (int i = 0; i < importedAssets.Length; i++)
            {
                string path = importedAssets[i];
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) continue;
                var type = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (type == null) continue;
                // Variant 自身の保存では動かさない（Variant の Variant は扱わないので、ここで止まる）。
                if (!typeof(FacialCharacterProfileSO).IsAssignableFrom(type)) continue;
                if (typeof(FacialCharacterProfileVariantSO).IsAssignableFrom(type)) continue;
                PendingBasePaths.Add(path);
            }

            if (PendingBasePaths.Count == 0 || _scheduled) return;

            // インポートの最中に別アセットを保存しないよう、次の Editor 更新で行う。
            _scheduled = true;
            EditorApplication.delayCall += FlushPending;
        }

        private static void FlushPending()
        {
            _scheduled = false;
            if (PendingBasePaths.Count == 0) return;

            var paths = new List<string>(PendingBasePaths);
            PendingBasePaths.Clear();
            for (int i = 0; i < paths.Count; i++)
            {
                var baseProfile = AssetDatabase.LoadAssetAtPath<FacialCharacterProfileSO>(paths[i]);
                if (baseProfile == null) continue;
                FacialCharacterProfileVariantSync.SyncVariantsOf(baseProfile, export: true);
            }
        }
    }
}
