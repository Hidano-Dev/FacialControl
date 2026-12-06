using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Editor.Variant;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Variant
{
    /// <summary>
    /// Profile Variant (HID-540) をアセットとして作り、base の変更が Variant と profile.json に流れることを守る。
    /// </summary>
    /// <remarks>AssetDatabase とファイル I/O を使うため Medium。</remarks>
    [TestFixture]
    [MediumTest]
    public class FacialCharacterProfileVariantSyncTests : SizedTestFixture
    {
        private const string Folder = "Assets/__FacialControlVariantSyncTests";
        private const string BaseName = "VariantSyncTestBase";
        private const string VariantName = "VariantSyncTestBase Variant";

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(Folder))
            {
                AssetDatabase.CreateFolder("Assets", "__FacialControlVariantSyncTests");
            }
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(Folder);
            DeleteStreamingAssetsExport(BaseName);
            DeleteStreamingAssetsExport(VariantName);
        }

        private FacialCharacterProfileSO CreateBaseAsset()
        {
            var baseProfile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            baseProfile.Layers.Add(new LayerDefinitionSerializable { name = "emotion" });
            baseProfile.Expressions.Add(new ExpressionSerializable { id = "smile", name = "Smile", layer = "emotion", transitionDuration = 0.25f });
            baseProfile.ReplaceAdapterBindings(new List<AdapterBindingBase> { new VariantMergerTestBinding { Slug = "osc" } });
            AssetDatabase.CreateAsset(baseProfile, $"{Folder}/{BaseName}.asset");
            return baseProfile;
        }

        [Test]
        public void CreateVariant_FromBase_CreatesAssetWithBaseContent()
        {
            var baseProfile = CreateBaseAsset();

            var variant = FacialCharacterProfileVariantMenu.CreateVariant(baseProfile, null);

            Assert.That(variant, Is.Not.Null);
            Assert.That(AssetDatabase.GetAssetPath(variant), Is.EqualTo($"{Folder}/{VariantName}.asset"));
            Assert.That(variant.BaseProfile, Is.SameAs(baseProfile));
            Assert.That(variant.Expressions.Count, Is.EqualTo(1));
            Assert.That(variant.AdapterBindings[0], Is.Not.SameAs(baseProfile.AdapterBindings[0]));
        }

        [Test]
        public void SyncVariantsOf_BaseChanged_UpdatesVariantAndExportsFlattenedJson()
        {
            var baseProfile = CreateBaseAsset();
            var variant = FacialCharacterProfileVariantMenu.CreateVariant(baseProfile, null);

            baseProfile.Expressions[0].transitionDuration = 0.8f;
            EditorUtility.SetDirty(baseProfile);
            int changed = FacialCharacterProfileVariantSync.SyncVariantsOf(baseProfile, export: true);

            Assert.That(changed, Is.EqualTo(1));
            Assert.That(variant.Expressions[0].transitionDuration, Is.EqualTo(0.8f));
            string json = File.ReadAllText(FacialCharacterProfileSO.GetStreamingAssetsProfilePath(VariantName));
            StringAssert.Contains("smile", json);
        }

        [Test]
        public void SyncVariantsOf_NothingChanged_DoesNotDirtyVariant()
        {
            var baseProfile = CreateBaseAsset();
            var variant = FacialCharacterProfileVariantMenu.CreateVariant(baseProfile, null);

            int changed = FacialCharacterProfileVariantSync.SyncVariantsOf(baseProfile, export: false);

            Assert.That(changed, Is.EqualTo(0));
            Assert.That(EditorUtility.IsDirty(variant), Is.False);
        }

        [Test]
        public void TryResolveEditTarget_Variant_ReturnsBaseWithNotice()
        {
            var baseProfile = CreateBaseAsset();
            var variant = FacialCharacterProfileVariantMenu.CreateVariant(baseProfile, null);

            bool ok = FacialCharacterProfileVariantEditing.TryResolveEditTarget(variant, out var target, out var notice, out var error);

            Assert.That(ok, Is.True);
            Assert.That(target, Is.SameAs(baseProfile));
            Assert.That(notice, Is.Not.Empty);
            Assert.That(error, Is.Null);
        }

        private static void DeleteStreamingAssetsExport(string profileName)
        {
            string exportDir = Path.Combine(
                UnityEngine.Application.streamingAssetsPath,
                FacialCharacterProfileSO.StreamingAssetsRootFolder,
                profileName);
            if (Directory.Exists(exportDir)) Directory.Delete(exportDir, recursive: true);
            if (File.Exists(exportDir + ".meta")) File.Delete(exportDir + ".meta");
        }
    }
}
