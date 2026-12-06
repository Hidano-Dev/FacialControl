using System.IO;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using UnityEditor;
using UnityEngine;

namespace Hidano.FacialControl.Editor.Variant
{
    /// <summary>
    /// Project ウィンドウで選んだ Profile から Profile Variant (HID-540) を作るメニュー。
    /// </summary>
    internal static class FacialCharacterProfileVariantMenu
    {
        private const string MenuPath = "Assets/Create/FacialControl/Facial Character Profile Variant";

        [MenuItem(MenuPath, priority = 81)]
        private static void CreateFromSelection()
        {
            var baseProfile = Selection.activeObject as FacialCharacterProfileSO;
            var variant = CreateVariant(baseProfile, null);
            if (variant == null) return;

            Selection.activeObject = variant;
            EditorGUIUtility.PingObject(variant);
        }

        [MenuItem(MenuPath, validate = true)]
        private static bool CanCreateFromSelection()
        {
            var selected = Selection.activeObject as FacialCharacterProfileSO;
            return selected != null
                   && !(selected is FacialCharacterProfileVariantSO)
                   && EditorUtility.IsPersistent(selected);
        }

        /// <summary>
        /// <paramref name="baseProfile"/> の Variant を作り、base と同じ内容で保存する。
        /// </summary>
        /// <param name="baseProfile">継承元。Variant は指定できない。</param>
        /// <param name="assetPath">保存先。null なら base と同じフォルダに「{base 名} Variant」で作る。</param>
        /// <returns>作った Variant。作れなかったときは null。</returns>
        public static FacialCharacterProfileVariantSO CreateVariant(FacialCharacterProfileSO baseProfile, string assetPath)
        {
            if (baseProfile == null || baseProfile is FacialCharacterProfileVariantSO) return null;

            if (string.IsNullOrEmpty(assetPath))
            {
                string basePath = AssetDatabase.GetAssetPath(baseProfile);
                // base がパッケージ内（読み取り専用の場合がある）なら Assets 直下に作る。
                string folder = FacialCharacterProfileVariantSync.IsWritableAsset(baseProfile) && !string.IsNullOrEmpty(basePath)
                    ? Path.GetDirectoryName(basePath).Replace('\\', '/')
                    : "Assets";
                assetPath = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{baseProfile.name} Variant.asset");
            }

            var variant = ScriptableObject.CreateInstance<FacialCharacterProfileVariantSO>();
            variant.BaseProfile = baseProfile;
            FacialCharacterProfileVariantMerger.Sync(variant);
            AssetDatabase.CreateAsset(variant, assetPath);
            FacialCharacterProfileVariantSync.SyncAndSave(variant, export: true);
            return variant;
        }
    }
}
