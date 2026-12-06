using System;
using System.Collections.Generic;
using Hidano.FacialControl.Adapters.Json;
using Hidano.FacialControl.Adapters.Json.Dto;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Hidano.FacialControl.Testing;
using Object = UnityEngine.Object;
using RoundTripProfileSO = Hidano.FacialControl.Tests.EditMode.Adapters.ScriptableObjectTests.AdapterBindings.TestFacialCharacterProfileSO;

namespace Hidano.FacialControl.Tests.EditMode.Adapters.ScriptableObjectTests
{
    /// <summary>
    /// Expression ごとの「リップシンクの口形の差し替え」（phonemeOverrides）が
    /// JSON / DTO / SO アセットを往復しても保たれることを検証する。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public class FacialCharacterProfileConverterPhonemeOverrideTests : SizedTestFixture
    {
        private const string TempFolderParent = "Assets";
        private const string TempFolderName = "__Temp_FacialCharacterProfileSO_PhonemeOverrideRoundTrip";
        private static readonly string TempFolderPath = TempFolderParent + "/" + TempFolderName;

        private string _assetPath;

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(TempFolderPath))
            {
                AssetDatabase.CreateFolder(TempFolderParent, TempFolderName);
            }

            _assetPath = TempFolderPath + "/PhonemeOverrideRoundTrip_" + Guid.NewGuid().ToString("N") + ".asset";
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_assetPath))
            {
                AssetDatabase.DeleteAsset(_assetPath);
                _assetPath = null;
            }

            if (AssetDatabase.IsValidFolder(TempFolderPath))
            {
                var remaining = AssetDatabase.FindAssets(string.Empty, new[] { TempFolderPath });
                if (remaining == null || remaining.Length == 0)
                {
                    AssetDatabase.DeleteAsset(TempFolderPath);
                }
            }
        }

        [Test]
        public void SerializeProfile_PhonemeOverrides_RoundTripPreservesPhonemeAndExpression()
        {
            var parser = new SystemTextJsonParser();
            var profile = BuildDomainProfile();

            var serialized = parser.SerializeProfile(profile);
            var reparsed = parser.ParseProfile(serialized);
            var reserialized = parser.SerializeProfile(reparsed);

            Assert.That(reserialized, Is.EqualTo(serialized));
            StringAssert.Contains(@"""phonemeOverrides""", serialized);
            StringAssert.Contains(@"""phoneme"": ""A""", serialized);
            StringAssert.Contains(@"""expression"": ""mouth_a_smile""", serialized);

            AssertSmileOverrides(reparsed);
        }

        [Test]
        public void ToProfileSnapshotDto_PhonemeOverrides_WritesDtoEntriesAndReparses()
        {
            var parser = new SystemTextJsonParser();
            var profile = BuildDomainProfile();

            ProfileSnapshotDto dto = FacialCharacterProfileConverter.ToProfileSnapshotDto(profile);
            string json = parser.SerializeProfileSnapshot(dto);
            var reparsed = parser.ParseProfile(json);

            var smileDto = dto.expressions.Find(e => e.id == "smile");
            Assert.That(smileDto, Is.Not.Null);
            Assert.That(smileDto.phonemeOverrides, Has.Count.EqualTo(2));
            Assert.That(smileDto.phonemeOverrides[0].phoneme, Is.EqualTo("A"));
            Assert.That(smileDto.phonemeOverrides[0].expression, Is.EqualTo("mouth_a_smile"));
            Assert.That(smileDto.phonemeOverrides[1].phoneme, Is.EqualTo("U"));
            Assert.That(smileDto.phonemeOverrides[1].expression, Is.EqualTo("mouth_u_smile"));

            var plainDto = dto.expressions.Find(e => e.id == "mouth_a_smile");
            Assert.That(plainDto.phonemeOverrides, Is.Empty);

            AssertSmileOverrides(reparsed);
        }

        [Test]
        public void FacialCharacterProfileSO_PhonemeOverrides_RoundTripThroughAssetReloadPreservesEntries()
        {
            var so = ScriptableObject.CreateInstance<RoundTripProfileSO>();

            try
            {
                so.SchemaVersion = SystemTextJsonParser.SchemaVersionV2;
                so.Layers.Add(new LayerDefinitionSerializable
                {
                    name = "emotion",
                    priority = 0,
                    exclusionMode = ExclusionMode.LastWins,
                    inputSources = { new InputSourceDeclarationSerializable { id = "input" } },
                });
                so.RendererPaths.Add("Face");
                so.Expressions.Add(new ExpressionSerializable
                {
                    id = "smile",
                    name = "Smile",
                    layer = "emotion",
                    transitionDuration = 0.2f,
                    phonemeOverrides = new List<PhonemeOverrideSerializable>
                    {
                        new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" },
                        new PhonemeOverrideSerializable { phoneme = "U", expressionId = "mouth_u_smile" },
                    },
                });

                AssetDatabase.CreateAsset(so, _assetPath);
                EditorUtility.SetDirty(so);
                AssetDatabase.SaveAssets();
                Resources.UnloadAsset(so);

                var loaded = AssetDatabase.LoadAssetAtPath<RoundTripProfileSO>(_assetPath);
                Assert.That(loaded, Is.Not.Null);

                var loadedExpression = loaded.Expressions[0];
                Assert.That(loadedExpression.phonemeOverrides, Has.Count.EqualTo(2));
                Assert.That(loadedExpression.phonemeOverrides[0].phoneme, Is.EqualTo("A"));
                Assert.That(loadedExpression.phonemeOverrides[0].expressionId, Is.EqualTo("mouth_a_smile"));
                Assert.That(loadedExpression.phonemeOverrides[1].phoneme, Is.EqualTo("U"));
                Assert.That(loadedExpression.phonemeOverrides[1].expressionId, Is.EqualTo("mouth_u_smile"));

                var profile = loaded.BuildFallbackProfile();
                AssertSmileOverrides(profile);
            }
            finally
            {
                if (so != null && !EditorUtility.IsPersistent(so))
                {
                    Object.DestroyImmediate(so);
                }
            }
        }

        private static FacialProfile BuildDomainProfile()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("lipsync", 1, ExclusionMode.Blend),
            };
            var layerInputSources = new[]
            {
                new[] { new InputSourceDeclaration("input", null) },
                new[] { new InputSourceDeclaration("input", null) },
            };
            var smile = new Expression(
                "smile",
                "Smile",
                "emotion",
                transitionDuration: 0.2f,
                transitionCurve: TransitionCurve.Linear,
                blendShapeValues: new[] { new BlendShapeMapping("Smile", 1f, "Face") },
                phonemeOverrides: new[]
                {
                    new PhonemeOverride("A", "mouth_a_smile"),
                    new PhonemeOverride("U", "mouth_u_smile"),
                });
            var mouthASmile = new Expression(
                "mouth_a_smile",
                "MouthASmile",
                "lipsync",
                blendShapeValues: new[] { new BlendShapeMapping("Mouth_A_Smile", 1f, "Face") });
            var mouthUSmile = new Expression(
                "mouth_u_smile",
                "MouthUSmile",
                "lipsync",
                blendShapeValues: new[] { new BlendShapeMapping("Mouth_U_Smile", 1f, "Face") });

            return new FacialProfile(
                SystemTextJsonParser.SchemaVersionV2,
                layers,
                new[] { smile, mouthASmile, mouthUSmile },
                rendererPaths: new[] { "Face" },
                layerInputSources: layerInputSources);
        }

        private static void AssertSmileOverrides(FacialProfile profile)
        {
            var smile = profile.FindExpressionById("smile").Value;
            var overrides = smile.PhonemeOverrides.Span;
            Assert.That(overrides.Length, Is.EqualTo(2));
            Assert.That(overrides[0].Phoneme, Is.EqualTo("A"));
            Assert.That(overrides[0].ExpressionId, Is.EqualTo("mouth_a_smile"));
            Assert.That(overrides[1].Phoneme, Is.EqualTo("U"));
            Assert.That(overrides[1].ExpressionId, Is.EqualTo("mouth_u_smile"));

            Assert.That(smile.TryGetPhonemeOverride("a", out var expressionId), Is.True);
            Assert.That(expressionId, Is.EqualTo("mouth_a_smile"));
        }
    }
}
