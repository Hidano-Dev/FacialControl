using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.EditMode.Adapters
{
    /// <summary>
    /// 同梱サンプル MicLipSyncDemo の Profile アセットが README に書かれた構成
    /// （音素エントリは Expression 形式で Profile の Expression を指す、smile が音素 A の口形を差し替える、
    /// uLipSync の音素ソースは binding の対象レイヤーへ自動でつながる）を保っていることを固定する。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class MicLipSyncDemoProfileAssetTests : SizedTestFixture
    {
        private const string AssetPath =
            "Packages/com.hidano.facialcontrol.lipsync/Samples~/MicLipSyncDemo/Profiles/MicLipSyncDemoProfile.asset";

        private const string AdapterBindingsPropertyName = "_adapterBindings";
        private const string PhonemeEntriesPropertyName = "_phonemeEntries";

        [Test]
        public void Asset_ULipSyncBinding_AllPhonemeEntriesAreExpressionEntriesResolvableInProfile()
        {
            FacialCharacterProfileSO asset = LoadAsset();
            var expressionIds = new HashSet<string>(asset.Expressions.Select(expression => expression.id));

            List<PhonemeEntryBase> entries = ReadPhonemeEntries(asset);

            Assert.That(entries, Is.Not.Empty);
            foreach (PhonemeEntryBase entry in entries)
            {
                Assert.That(entry, Is.InstanceOf<ExpressionPhonemeEntry>(), "音素エントリは Expression 形式のみ。");
                var expressionEntry = (ExpressionPhonemeEntry)entry;
                Assert.That(
                    expressionIds,
                    Does.Contain(expressionEntry.ExpressionId),
                    $"音素 '{entry.PhonemeId}' の Expression '{expressionEntry.ExpressionId}' が Profile にありません。");
            }
        }

        [Test]
        public void Asset_SmileExpression_OverridesPhonemeAWithProfileExpression()
        {
            FacialCharacterProfileSO asset = LoadAsset();

            ExpressionSerializable smile = asset.Expressions.Single(expression => expression.id == "smile");
            PhonemeOverrideSerializable phonemeOverride =
                smile.phonemeOverrides.Single(entry => PhonemeOverride.PhonemeEquals(entry.phoneme, "A"));
            Assert.That(
                asset.Expressions.Any(expression => expression.id == phonemeOverride.expressionId),
                Is.True,
                $"差し替え先 '{phonemeOverride.expressionId}' が Profile にありません。");

            FacialProfile profile = asset.BuildFallbackProfile();
            Expression domainSmile = profile.FindExpressionById("smile").Value;
            Assert.That(domainSmile.TryGetPhonemeOverride("A", out string targetId), Is.True);
            Assert.That(targetId, Is.EqualTo(phonemeOverride.expressionId));
        }

        [Test]
        public void Asset_ProfilePhonemeOverrides_AllTargetsExistInProfile()
        {
            FacialCharacterProfileSO asset = LoadAsset();
            var expressionIds = new HashSet<string>(asset.Expressions.Select(expression => expression.id));

            foreach (ExpressionSerializable expression in asset.Expressions)
            {
                foreach (PhonemeOverrideSerializable entry in expression.phonemeOverrides)
                {
                    Assert.That(
                        expressionIds,
                        Does.Contain(entry.expressionId),
                        $"表情 '{expression.id}' の音素 '{entry.phoneme}' の差し替え先が Profile にありません。");
                }
            }
        }

        [Test]
        public void Asset_Layers_DoNotDeclareSlotSourcesAndContainBindingTargetLayer()
        {
            FacialCharacterProfileSO asset = LoadAsset();
            FacialProfile profile = asset.BuildFallbackProfile();

            AssertNoSlotSourceDeclarations(profile);

            ULipSyncAdapterBinding binding = asset.AdapterBindings.OfType<ULipSyncAdapterBinding>().Single();
            if (!string.IsNullOrEmpty(binding.TargetLayer))
            {
                Assert.That(
                    profile.FindLayerByName(binding.TargetLayer).HasValue,
                    Is.True,
                    $"binding の対象レイヤー '{binding.TargetLayer}' が Profile にありません。");
            }

            IReadOnlyList<TargetLayerInput> inputs = binding.GetTargetLayerInputs(true);
            CollectionAssert.AreEquivalent(
                new[] { "lipsync:a", "lipsync:i", "lipsync:u", "lipsync:e", "lipsync:o" },
                inputs.Select(input => input.InputSourceId).ToArray());
        }

        private static void AssertNoSlotSourceDeclarations(FacialProfile profile)
        {
            InputSourceDeclaration[][] declarations = profile.LayerInputSources.ToArray();
            foreach (InputSourceDeclaration[] layerDeclarations in declarations)
            {
                if (layerDeclarations == null)
                {
                    continue;
                }

                foreach (InputSourceDeclaration declaration in layerDeclarations)
                {
                    Assert.That(
                        declaration.Id,
                        Does.Not.StartWith("overlay:"),
                        "廃止した overlay slot のソースを宣言してはならない。");
                }
            }
        }

        private static List<PhonemeEntryBase> ReadPhonemeEntries(FacialCharacterProfileSO asset)
        {
            var entries = new List<PhonemeEntryBase>();
            using (var serialized = new SerializedObject(asset))
            {
                SerializedProperty bindings = serialized.FindProperty(AdapterBindingsPropertyName);
                Assert.That(bindings, Is.Not.Null);
                for (int i = 0; i < bindings.arraySize; i++)
                {
                    SerializedProperty binding = bindings.GetArrayElementAtIndex(i);
                    if (!(binding.managedReferenceValue is ULipSyncAdapterBinding))
                    {
                        continue;
                    }

                    SerializedProperty list = binding.FindPropertyRelative(PhonemeEntriesPropertyName);
                    Assert.That(list, Is.Not.Null);
                    for (int j = 0; j < list.arraySize; j++)
                    {
                        entries.Add(list.GetArrayElementAtIndex(j).managedReferenceValue as PhonemeEntryBase);
                    }
                }
            }

            return entries;
        }

        private static FacialCharacterProfileSO LoadAsset()
        {
            var asset = AssetDatabase.LoadAssetAtPath<FacialCharacterProfileSO>(AssetPath);
            if (asset == null)
            {
                string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
                string absolutePath = Path.GetFullPath(Path.Combine(projectRoot, AssetPath.Replace('/', Path.DirectorySeparatorChar)));
                asset = InternalEditorUtility
                    .LoadSerializedFileAndForget(absolutePath)
                    .OfType<FacialCharacterProfileSO>()
                    .SingleOrDefault();
            }

            Assert.That(asset, Is.Not.Null, $"{AssetPath} could not be loaded.");
            return asset;
        }
    }
}
