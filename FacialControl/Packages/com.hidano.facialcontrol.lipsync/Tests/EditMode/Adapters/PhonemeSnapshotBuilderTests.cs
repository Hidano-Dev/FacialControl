using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.EditMode.Adapters
{
    [TestFixture]
    [MediumTest]
    public class PhonemeSnapshotBuilderTests : SizedTestFixture
    {
        private const string TempFolderParent = "Assets";
        private const string TempFolderName = "__Temp_ULipSyncPhonemeSnapshotBuilderTests";
        private static readonly string TempFolderPath = TempFolderParent + "/" + TempFolderName;

        private readonly List<UnityEngine.Object> _createdObjects =
            new List<UnityEngine.Object>();

        private readonly List<string> _createdAssetPaths = new List<string>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdAssetPaths.Count - 1; i >= 0; i--)
            {
                AssetDatabase.DeleteAsset(_createdAssetPaths[i]);
            }

            _createdAssetPaths.Clear();

            if (AssetDatabase.IsValidFolder(TempFolderPath))
            {
                var remaining = AssetDatabase.FindAssets(string.Empty, new[] { TempFolderPath });
                if (remaining == null || remaining.Length == 0)
                {
                    AssetDatabase.DeleteAsset(TempFolderPath);
                }
            }

            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
                }
            }

            _createdObjects.Clear();
        }

        [Test]
        public void BuildSnapshots_WithExpressionPhonemeEntry_ResolvesFromProfile()
        {
            GameObject host = CreateHost();
            SkinnedMeshRenderer renderer = AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I", "Unused");
            renderer.SetBlendShapeWeight(0, 45f);
            renderer.SetBlendShapeWeight(1, 55f);
            renderer.SetBlendShapeWeight(2, 65f);

            var entry = new ExpressionPhonemeEntry
            {
                PhonemeId = "A",
                MaxWeight = 50f,
                ExpressionId = "expr-a",
            };
            ULipSyncAdapterBinding binding = CreateBinding(
                entry);
            var profile = new FacialProfile(
                "1.0",
                expressions: new[]
                {
                    new Expression(
                        "expr-a",
                        "A",
                        "lipsync",
                        blendShapeValues: new[]
                        {
                            new BlendShapeMapping("Mouth_A", 0.8f),
                            new BlendShapeMapping("Mouth_I", 0.25f),
                            new BlendShapeMapping("MissingBlendShape", 1f),
                        }),
                });

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, profile, "Mouth_A", "Mouth_I", "Unused"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("A"));
            AssertWeights(snapshots[0].Weights, 0.4f, 0.125f, 0f);
            Assert.That(renderer.GetBlendShapeWeight(0), Is.EqualTo(45f).Within(1e-6f));
            Assert.That(renderer.GetBlendShapeWeight(1), Is.EqualTo(55f).Within(1e-6f));
            Assert.That(renderer.GetBlendShapeWeight(2), Is.EqualTo(65f).Within(1e-6f));
        }

        [Test]
        public void BuildSnapshots_WithEmptyAiueoExpressionId_HeuristicAutoLinksWithoutPersisting()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ExpressionPhonemeEntry entry = CreateExpressionEntry("A", string.Empty);
            ULipSyncAdapterBinding binding = CreateBinding(entry);
            var profile = new FacialProfile(
                "1.0",
                expressions: new[]
                {
                    new Expression(
                        "A",
                        "あ",
                        "lipsync",
                        blendShapeValues: new[]
                        {
                            new BlendShapeMapping("Mouth_A", 0.8f),
                            new BlendShapeMapping("Mouth_I", 0.25f),
                        }),
                });

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, profile, "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("A"));
            AssertWeights(snapshots[0].Weights, 0.8f, 0.25f);
            Assert.That(entry.ExpressionId, Is.Empty);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void BuildSnapshots_WithEmptyAiueoExpressionIdAndNoHeuristicMatch_LogsWarningAndSkips()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A");
            ExpressionPhonemeEntry entry = CreateExpressionEntry("A", string.Empty);
            ULipSyncAdapterBinding binding = CreateBinding(entry);
            var profile = new FacialProfile(
                "1.0",
                expressions: new[]
                {
                    new Expression(
                        "あ",
                        "あ",
                        "lipsync",
                        blendShapeValues: new[]
                        {
                            new BlendShapeMapping("Mouth_A", 1f),
                        }),
                });

            LogAssert.Expect(
                LogType.Warning,
                new Regex("ULipSyncAdapterBinding.*PhonemeId='A'"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, profile, "Mouth_A"));

            Assert.That(snapshots, Is.Empty);
            Assert.That(entry.ExpressionId, Is.Empty);
        }

        [Test]
        public void BuildSnapshots_WithExpressionPhonemeEntryEmptyExpressionId_LogsWarningSkipsAndContinues()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ULipSyncAdapterBinding binding = CreateBinding(
                CreateExpressionEntry("A", string.Empty),
                CreateExpressionEntry("I", "expr-i", 75f));

            LogAssert.Expect(
                LogType.Warning,
                new Regex("ULipSyncAdapterBinding.*PhonemeId='A'"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, MouthIProfile(), "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("I"));
            AssertWeights(snapshots[0].Weights, 0f, 0.75f);
        }

        [Test]
        public void BuildSnapshots_WithExpressionPhonemeEntryMissingExpression_LogsWarningSkipsAndContinues()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ULipSyncAdapterBinding binding = CreateBinding(
                CreateExpressionEntry("A", "missing-expression"),
                CreateExpressionEntry("I", "expr-i", 75f));

            LogAssert.Expect(
                LogType.Warning,
                new Regex("ULipSyncAdapterBinding.*ExpressionId='missing-expression'"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, MouthIProfile(), "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("I"));
            AssertWeights(snapshots[0].Weights, 0f, 0.75f);
        }

        [Test]
        public void BuildSnapshots_WithExpressionPhonemeEntryEmptyBlendShapeValues_LogsWarningSkipsAndContinues()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ULipSyncAdapterBinding binding = CreateBinding(
                CreateExpressionEntry("A", "expr-empty"),
                CreateExpressionEntry("I", "expr-i", 75f));
            var profile = new FacialProfile(
                "1.0",
                expressions: new[]
                {
                    new Expression("expr-empty", "A", "lipsync", blendShapeValues: Array.Empty<BlendShapeMapping>()),
                    MouthIExpression(),
                });

            LogAssert.Expect(
                LogType.Warning,
                new Regex("ULipSyncAdapterBinding.*ExpressionId='expr-empty'"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, profile, "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("I"));
            AssertWeights(snapshots[0].Weights, 0f, 0.75f);
        }

        [Test]
        public void BuildSnapshots_WithEmptyAiueoExpressionIdAndNameMatch_HeuristicAutoLinksByExpressionName()
        {
            // Expression の Id ではなく Name が音素 id と一致する場合もヒューリスティックで自動リンクされる。
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ExpressionPhonemeEntry entry = CreateExpressionEntry("A", string.Empty);
            ULipSyncAdapterBinding binding = CreateBinding(entry);
            var profile = new FacialProfile(
                "1.0",
                expressions: new[]
                {
                    new Expression(
                        "expr-a",
                        "A",
                        "lipsync",
                        blendShapeValues: new[]
                        {
                            new BlendShapeMapping("Mouth_A", 0.6f),
                            new BlendShapeMapping("Mouth_I", 0.4f),
                        }),
                });

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, profile, "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("A"));
            AssertWeights(snapshots[0].Weights, 0.6f, 0.4f);
            Assert.That(entry.ExpressionId, Is.Empty);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void BuildSnapshots_NullEntry_LogsWarningSkipsAndContinues()
        {
            // 廃止した型（BlendShape / AnimationClip 形式）の音素エントリは型が見つからず null で復元される。
            // 実機の旧アセットで null エントリがあっても、残りの音素は動き続ける。
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            ULipSyncAdapterBinding binding = CreateBinding(
                null,
                CreateExpressionEntry("I", "expr-i", 75f));

            LogAssert.Expect(
                LogType.Warning,
                new Regex("ULipSyncAdapterBinding.*index 0"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                binding,
                CreateContext(host, MouthIProfile(), "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("I"));
            AssertWeights(snapshots[0].Weights, 0f, 0.75f);
        }

        [Test]
        public void BuildSnapshots_ExpressionEntrySerializeReferenceFixture_LoadsAndBuildsExpectedSnapshots()
        {
            GameObject host = CreateHost();
            AddRenderer(host, "FaceMesh", "Mouth_A", "Mouth_I");
            var entries = new PhonemeEntryBase[]
            {
                CreateExpressionEntry("I", "expr-i", 87.5f),
            };

            PhonemeEntryFixtureAsset fixture = SaveAndReloadFixture("ExpressionOnly", entries);
            Assert.That(fixture.Entries, Has.Count.EqualTo(1));
            Assert.That(fixture.Entries[0], Is.InstanceOf<ExpressionPhonemeEntry>());
            Assert.That(fixture.Entries[0].PhonemeId, Is.EqualTo("I"));
            Assert.That(fixture.Entries[0].MaxWeight, Is.EqualTo(87.5f).Within(1e-6f));
            Assert.That(((ExpressionPhonemeEntry)fixture.Entries[0]).ExpressionId, Is.EqualTo("expr-i"));

            PhonemeSnapshot[] snapshots = BuildSnapshots(
                CreateBinding(fixture.Entries.ToArray()),
                CreateContext(host, MouthIProfile(), "Mouth_A", "Mouth_I"));

            Assert.That(snapshots, Has.Length.EqualTo(1));
            Assert.That(snapshots[0].PhonemeId, Is.EqualTo("I"));
            AssertWeights(snapshots[0].Weights, 0f, 0.875f);
        }

        private GameObject CreateHost()
        {
            var host = new GameObject("PhonemeSnapshotBuilderTestsHost");
            _createdObjects.Add(host);
            return host;
        }

        private SkinnedMeshRenderer AddRenderer(
            GameObject host,
            string childName,
            params string[] blendShapeNames)
        {
            var child = new GameObject(childName);
            child.transform.SetParent(host.transform, false);
            var renderer = child.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = CreateMesh(childName + "Mesh", blendShapeNames);
            return renderer;
        }

        private Mesh CreateMesh(string name, params string[] blendShapeNames)
        {
            var mesh = new Mesh { name = name };
            _createdObjects.Add(mesh);
            mesh.vertices = new[]
            {
                Vector3.zero,
                Vector3.right,
                Vector3.up,
            };
            mesh.triangles = new[] { 0, 1, 2 };

            var deltaVertices = new[]
            {
                Vector3.up * 0.01f,
                Vector3.up * 0.01f,
                Vector3.up * 0.01f,
            };
            var deltaNormals = new Vector3[deltaVertices.Length];
            var deltaTangents = new Vector3[deltaVertices.Length];
            for (int i = 0; i < blendShapeNames.Length; i++)
            {
                mesh.AddBlendShapeFrame(
                    blendShapeNames[i],
                    100f,
                    deltaVertices,
                    deltaNormals,
                    deltaTangents);
            }

            return mesh;
        }

        private static Expression MouthIExpression()
        {
            return new Expression(
                "expr-i",
                "I",
                "lipsync",
                blendShapeValues: new[]
                {
                    new BlendShapeMapping("Mouth_I", 1f),
                });
        }

        private static FacialProfile MouthIProfile()
        {
            return new FacialProfile("1.0", expressions: new[] { MouthIExpression() });
        }

        private ULipSyncAdapterBinding CreateBinding(params PhonemeEntryBase[] entries)
        {
            var binding = new ULipSyncAdapterBinding();
            binding.Configure(
                default,
                null,
                entries);
            return binding;
        }

        private static ExpressionPhonemeEntry CreateExpressionEntry(
            string phonemeId,
            string expressionId,
            float maxWeight = 100f)
        {
            return new ExpressionPhonemeEntry
            {
                PhonemeId = phonemeId,
                MaxWeight = maxWeight,
                ExpressionId = expressionId,
            };
        }

        private static AdapterBuildContext CreateContext(
            GameObject host,
            FacialProfile profile,
            params string[] blendShapeNames)
        {
            return new AdapterBuildContext(
                profile,
                new List<string>(blendShapeNames),
                new InputSourceRegistry(),
                new FacialOutputBus(),
                new UnityTimeProvider(),
                host,
                null);
        }

        /// <summary>
        /// private な BuildSnapshots を reflection で呼ぶ。assert 対象は snapshot の数値結果
        /// （BlendShape weight / SerializeReference fixture）であり公開契約に相当するが、
        /// 公開 API 経由（OnStart → Provider）で同じ値を観測するには PlayMode 移行が必要なため保留中。
        /// </summary>
        private static PhonemeSnapshot[] BuildSnapshots(
            ULipSyncAdapterBinding binding,
            AdapterBuildContext ctx)
        {
            MethodInfo method = typeof(ULipSyncAdapterBinding).GetMethod(
                "BuildSnapshots",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);

            try
            {
                return (PhonemeSnapshot[])method.Invoke(binding, new object[] { ctx });
            }
            catch (TargetInvocationException exception)
            {
                if (exception.InnerException != null)
                {
                    throw exception.InnerException;
                }

                throw;
            }
        }

        private static void AssertWeights(float[] actual, params float[] expected)
        {
            Assert.That(actual, Has.Length.EqualTo(expected.Length));
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1e-6f), "index " + i);
            }
        }

        private PhonemeEntryFixtureAsset SaveAndReloadFixture(
            string fixtureName,
            IReadOnlyList<PhonemeEntryBase> entries)
        {
            if (!AssetDatabase.IsValidFolder(TempFolderPath))
            {
                AssetDatabase.CreateFolder(TempFolderParent, TempFolderName);
            }

            string assetPath = TempFolderPath
                + "/PhonemeSnapshotBuilder_"
                + fixtureName
                + "_"
                + Guid.NewGuid().ToString("N")
                + ".asset";
            _createdAssetPaths.Add(assetPath);

            var fixture = ScriptableObject.CreateInstance<PhonemeEntryFixtureAsset>();
            AssetDatabase.CreateAsset(fixture, assetPath);

            using (var serialized = new SerializedObject(fixture))
            {
                SerializedProperty entriesProperty =
                    serialized.FindProperty(nameof(PhonemeEntryFixtureAsset.Entries));
                entriesProperty.arraySize = entries.Count;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                serialized.Update();

                for (int i = 0; i < entries.Count; i++)
                {
                    SerializedProperty entry = entriesProperty.GetArrayElementAtIndex(i);
                    entry.managedReferenceValue = entries[i];
                }

                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorUtility.SetDirty(fixture);
            AssetDatabase.SaveAssets();
            Resources.UnloadAsset(fixture);

            PhonemeEntryFixtureAsset loaded =
                AssetDatabase.LoadAssetAtPath<PhonemeEntryFixtureAsset>(assetPath);
            Assert.That(loaded, Is.Not.Null);
            return loaded;
        }
    }
}
