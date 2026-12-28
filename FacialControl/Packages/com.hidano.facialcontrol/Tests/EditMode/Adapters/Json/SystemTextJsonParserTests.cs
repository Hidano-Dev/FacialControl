using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Adapters.Json;
using Hidano.FacialControl.Adapters.Json.Dto;
using Hidano.FacialControl.Domain.Models;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Adapters.Json
{
    /// <summary>
    /// <see cref="SystemTextJsonParser"/> の profile.json パース / シリアライズ契約テスト。
    /// schemaVersion 検証、Serialize → Parse → Serialize の round-trip、baseExpression、
    /// layers[].inputSources（必須フィールド / 検証エラー / options 抽出）、
    /// expressions[].phonemeOverrides と廃止した slot フィールドの読み捨て、gaze セクションの読み取りを扱う。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class SystemTextJsonParserTests : SizedTestFixture
    {
        private SystemTextJsonParser _parser;

        /// <summary>
        /// 技術仕様書 §13.7 のサンプルプロファイル JSON（schema v1.0 / snapshot 形式）
        /// </summary>
        private const string SampleProfileJson = @"{
    ""schemaVersion"": ""1.0"",
    ""rendererPaths"":[""Armature/Body"", ""Face""],
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""input""},
            {""id"": ""osc"", ""options"": {""stalenessSeconds"": 1.0}}
        ]},
        {""name"": ""lipsync"", ""priority"": 1, ""exclusionMode"": ""blend"", ""inputSources"": [
            {""id"": ""lipsync""}
        ]},
        {""name"": ""eye"", ""priority"": 2, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""input""}
        ]}
    ],
    ""expressions"": [
        {
            ""id"": ""smile"",
            ""name"": ""笑顔"",
            ""layer"": ""emotion"",
            ""layerOverrideMask"": [""lipsync""],
            ""phonemeOverrides"": [
                {""phoneme"": ""A"", ""expression"": ""mouth_a_smile""}
            ],
            ""snapshot"": {
                ""transitionDuration"": 0.0667,
                ""transitionCurvePreset"": ""EaseInOut"",
                ""blendShapes"": [
                    {""rendererPath"": """", ""name"": ""Fcl_ALL_Joy"", ""value"": 1.0},
                    {""rendererPath"": """", ""name"": ""Fcl_EYE_Joy"", ""value"": 0.8},
                    {""rendererPath"": ""Face"", ""name"": ""Fcl_EYE_Joy_R"", ""value"": 0.6}
                ],
                ""rendererPaths"": [""Armature/Body"", ""Face""]
            }
        },
        {
            ""id"": ""smile_closed_eye"",
            ""name"": ""笑顔（閉眼）"",
            ""layer"": ""emotion"",
            ""layerOverrideMask"": [],
            ""suppressedExpressions"": [""mouth_o""],
            ""snapshot"": {
                ""transitionDuration"": 0.15,
                ""transitionCurvePreset"": ""Linear"",
                ""blendShapes"": [
                    {""rendererPath"": """", ""name"": ""Fcl_ALL_Joy"", ""value"": 1.0},
                    {""rendererPath"": """", ""name"": ""Fcl_EYE_Close"", ""value"": 1.0}
                ],
                ""rendererPaths"": [""Armature/Body""]
            }
        },
        {
            ""id"": ""mouth_a_smile"",
            ""name"": ""あ（笑顔）"",
            ""layer"": ""lipsync"",
            ""layerOverrideMask"": [],
            ""snapshot"": {
                ""transitionDuration"": 0.0,
                ""transitionCurvePreset"": ""Linear"",
                ""blendShapes"": [
                    {""rendererPath"": ""Face"", ""name"": ""Fcl_MTH_A"", ""value"": 0.7},
                    {""rendererPath"": ""Face"", ""name"": ""Fcl_MTH_Joy"", ""value"": 0.5}
                ],
                ""rendererPaths"": [""Face""]
            }
        },
        {
            ""id"": ""mouth_o"",
            ""name"": ""お"",
            ""layer"": ""lipsync"",
            ""layerOverrideMask"": [],
            ""snapshot"": {
                ""transitionDuration"": 0.0,
                ""transitionCurvePreset"": ""Linear"",
                ""blendShapes"": [
                    {""rendererPath"": ""Face"", ""name"": ""Fcl_MTH_O"", ""value"": 1.0}
                ],
                ""rendererPaths"": [""Face""]
            }
        }
    ]
}";

        [SetUp]
        public void SetUp()
        {
            _parser = new SystemTextJsonParser();
        }

        #region schemaVersion / 基本パース

        [Test]
        public void ParseProfile_SchemaVersion10_ReturnsExpectedProfile()
        {
            var json = @"{
                ""schemaVersion"": ""1.0"",
                ""rendererPaths"": [""Body""],
                ""layers"": [
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"": [
                    {
                        ""id"": ""550e8400-e29b-41d4-a716-446655440000"",
                        ""name"": ""Smile"",
                        ""layer"": ""emotion"",
                        ""layerOverrideMask"": [""emotion""],
                        ""snapshot"": {
                            ""transitionDuration"": 0.3,
                            ""transitionCurvePreset"": ""EaseInOut"",
                            ""blendShapes"": [
                                {""rendererPath"":""Body"",""name"":""Smile"",""value"":1.0}
                            ],
                            ""bones"": [],
                            ""rendererPaths"": [""Body""]
                        }
                    }
                ]
            }";

            var profile = _parser.ParseProfile(json);

            Assert.AreEqual(SystemTextJsonParser.SchemaVersionV2, profile.SchemaVersion);
            Assert.AreEqual(1, profile.Layers.Length);
            Assert.AreEqual("emotion", profile.Layers.Span[0].Name);

            Assert.AreEqual(1, profile.Expressions.Length);
            var expr = profile.Expressions.Span[0];
            Assert.AreEqual("550e8400-e29b-41d4-a716-446655440000", expr.Id);
            Assert.AreEqual("Smile", expr.Name);
            Assert.AreEqual("emotion", expr.Layer);
            Assert.AreEqual(0.3f, expr.TransitionDuration);
            Assert.AreEqual(TransitionCurveType.EaseInOut, expr.TransitionCurve.Type);

            Assert.AreEqual(1, expr.BlendShapeValues.Length);
            Assert.AreEqual("Smile", expr.BlendShapeValues.Span[0].Name);
            Assert.AreEqual(1.0f, expr.BlendShapeValues.Span[0].Value);
            Assert.AreEqual("Body", expr.BlendShapeValues.Span[0].Renderer);

            Assert.AreEqual(1, profile.RendererPaths.Length);
            Assert.AreEqual("Body", profile.RendererPaths.Span[0]);
        }

        [Test]
        public void ParseProfile_DuplicateLayerNames_KeepsFirstAndWarns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("重複|duplicate", RegexOptions.IgnoreCase));

            var profile = _parser.ParseProfile(@"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [
                    {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [{""id"": ""input""}]},
                    {""name"": ""emotion"", ""priority"": 1, ""exclusionMode"": ""blend"", ""inputSources"": [{""id"": ""input""}]},
                    {""name"": ""eye"", ""priority"": 2, ""exclusionMode"": ""lastWins"", ""inputSources"": [{""id"": ""input""}]}
                ],
                ""expressions"": [], ""rendererPaths"": []
            }");

            Assert.That(profile.Layers.Length, Is.EqualTo(2));
            Assert.That(profile.Layers.Span[0].Name, Is.EqualTo("emotion"));
            Assert.That(profile.Layers.Span[1].Name, Is.EqualTo("eye"));
        }

        [Test]
        public void ParseProfile_LayerOverrideMask_MapsToOverrideMaskBits()
        {
            // layers 宣言順: emotion(bit0), overlay(bit1)。
            // smile.layerOverrideMask=["overlay"] が OverrideMask=Bit1 に変換されることを検証する。
            var json = @"{
                ""schemaVersion"": ""1.0"",
                ""rendererPaths"": [""Body""],
                ""layers"": [
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input""}]},
                    {""name"":""overlay"",""priority"":1,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input:overlay:blink""}]}
                ],
                ""expressions"": [
                    {
                        ""id"": ""smile"",
                        ""name"": ""Smile"",
                        ""layer"": ""emotion"",
                        ""layerOverrideMask"": [""overlay""],
                        ""snapshot"": {
                            ""transitionDuration"": 0.1,
                            ""transitionCurvePreset"": ""Linear"",
                            ""blendShapes"": [],
                            ""bones"": [],
                            ""rendererPaths"": []
                        }
                    }
                ]
            }";

            var profile = _parser.ParseProfile(json);
            var expr = profile.Expressions.Span[0];

            Assert.AreEqual(LayerOverrideMask.Bit1, expr.OverrideMask,
                "overlay は layers index1 なので Bit1 が立つべき。");
        }

        [Test]
        public void ParseProfile_UnsupportedSchemaVersion_ThrowsNotSupportedException()
        {
            var json = @"{
                ""schemaVersion"": ""2.0"",
                ""layers"": [
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"": [],
                ""rendererPaths"": [],
                ""gazeConfigs"": []
            }";

            LogAssert.Expect(LogType.Error, new Regex("strict"));

            var ex = Assert.Throws<NotSupportedException>(() => _parser.ParseProfile(json));
            StringAssert.Contains("'2.0'", ex.Message);
            StringAssert.Contains("'1.0'", ex.Message);
        }

        [Test]
        public void ParseProfile_MissingSchemaVersion_ThrowsNotSupportedExceptionAndLogsError()
        {
            var json = @"{
                ""layers"": [
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"": []
            }";

            LogAssert.Expect(LogType.Error, new Regex("strict"));

            var ex = Assert.Throws<NotSupportedException>(() => _parser.ParseProfile(json));
            StringAssert.Contains("<missing>", ex.Message);
            StringAssert.Contains("'1.0'", ex.Message);
        }

        #endregion

        #region RoundTrip（Serialize → Parse → Serialize 文字列等価）

        [Test]
        public void SerializeParseSerialize_SampleJson_ProducesIdenticalString()
        {
            var profile = _parser.ParseProfile(SampleProfileJson);

            var s1 = _parser.SerializeProfile(profile);
            var p2 = _parser.ParseProfile(s1);
            var s2 = _parser.SerializeProfile(p2);

            Assert.AreEqual(s1, s2, "round-trip 後の JSON 文字列が一致すること");
        }

        [Test]
        public void SerializeParseSerialize_MinimalProfile_ProducesIdenticalString()
        {
            // in-memory 構築プロファイル（inputSources 未設定）。Serialize 側が placeholder を emit し、
            // Parse で LayerInputSources に取り込まれ、再 Serialize で同一出力になる。
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("lipsync", 1, ExclusionMode.Blend)
            };
            var profile = new FacialProfile(SystemTextJsonParser.SchemaVersionV2, layers);

            var s1 = _parser.SerializeProfile(profile);
            var s2 = _parser.SerializeProfile(_parser.ParseProfile(s1));

            Assert.AreEqual(s1, s2);
        }

        [Test]
        public void SerializeParseSerialize_MultipleInputSourcesPerLayer_PreservesOrderAndString()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""input""},
            {""id"": ""osc""}
        ]}
    ],
    ""expressions"": [],
    ""rendererPaths"": []
}";

            var p1 = _parser.ParseProfile(json);
            var s1 = _parser.SerializeProfile(p1);
            var p2 = _parser.ParseProfile(s1);
            var s2 = _parser.SerializeProfile(p2);

            Assert.AreEqual(s1, s2);

            // 宣言順の保持 : [input, osc] が保たれる。
            Assert.AreEqual(2, p2.LayerInputSources.Span[0].Length);
            Assert.AreEqual("input", p2.LayerInputSources.Span[0][0].Id);
            Assert.AreEqual("osc", p2.LayerInputSources.Span[0][1].Id);
        }

        [Test]
        public void SerializeParseSerialize_WithOscOptions_PreservesOptionsAndString()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""osc"", ""options"": {""stalenessSeconds"": 2.5}}
        ]}
    ],
    ""expressions"": [],
    ""rendererPaths"": []
}";

            var p1 = _parser.ParseProfile(json);
            var s1 = _parser.SerializeProfile(p1);
            var p2 = _parser.ParseProfile(s1);
            var s2 = _parser.SerializeProfile(p2);

            Assert.AreEqual(s1, s2);

            // options が round-trip で optionsJson として保持されていること。
            Assert.AreEqual(1, p2.LayerInputSources.Span[0].Length);
            var decl = p2.LayerInputSources.Span[0][0];
            Assert.AreEqual("osc", decl.Id);
            Assert.IsNotNull(decl.OptionsJson);
            StringAssert.Contains("stalenessSeconds", decl.OptionsJson);
            StringAssert.Contains("2.5", decl.OptionsJson);
        }

        [Test]
        public void ParseProfile_PreservesInputSourceDeclarationOrder()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""osc""},
            {""id"": ""input""},
            {""id"": ""analog-blendshape""}
        ]}
    ],
    ""expressions"": [],
    ""rendererPaths"": []
}";

            var profile = _parser.ParseProfile(json);

            var span = profile.LayerInputSources.Span[0];
            Assert.AreEqual(3, span.Length);
            Assert.AreEqual("osc", span[0].Id);
            Assert.AreEqual("input", span[1].Id);
            Assert.AreEqual("analog-blendshape", span[2].Id);
        }

        [Test]
        public void SerializeProfile_EmitsInputSourcesInDeclarationOrder()
        {
            var profile = _parser.ParseProfile(@"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""osc""},
            {""id"": ""input""}
        ]}
    ],
    ""expressions"": [],
    ""rendererPaths"": []
}");

            var serialized = _parser.SerializeProfile(profile);

            // 出力中の "osc" が "input" より先に現れること。
            int oscIdx = serialized.IndexOf("\"osc\"", StringComparison.Ordinal);
            int ctrlIdx = serialized.IndexOf("\"input\"", StringComparison.Ordinal);
            Assert.Greater(oscIdx, 0);
            Assert.Greater(ctrlIdx, 0);
            Assert.Less(oscIdx, ctrlIdx, "宣言順が維持されて出力されること");
        }

        [Test]
        public void SerializeProfile_InputSources_DoesNotEmitWeight()
        {
            // 入力源ごとの weight は廃止済み（HID-535）。入力源宣言に weight を出力しない。
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins)
            };
            var layerInputSources = new[]
            {
                new[] { new InputSourceDeclaration("input-system", null) }
            };
            var profile = new FacialProfile(
                SystemTextJsonParser.SchemaVersionV2,
                layers,
                layerInputSources: layerInputSources);

            var serialized = _parser.SerializeProfile(profile);

            StringAssert.Contains("\"input-system\"", serialized);
            StringAssert.DoesNotContain("\"weight\"", serialized);
        }

        [Test]
        public void SerializeProfile_LayerWithoutInputSources_EmitsEmptyArray()
        {
            // 手で選んだソースが無いレイヤーは空のまま書く。架空の "input" を補わない（HID-533）。
            var layers = new[]
            {
                new LayerDefinition("lipsync", 10, ExclusionMode.Blend)
            };
            var profile = new FacialProfile(SystemTextJsonParser.SchemaVersionV2, layers);

            var serialized = _parser.SerializeProfile(profile);

            StringAssert.Contains("\"inputSources\": []", serialized);
            StringAssert.DoesNotContain("\"input\"", serialized);
        }

        [Test]
        public void ParseProfile_LegacyInputSourceWeight_IsIgnoredAndDeclarationIdsRemain()
        {
            // 旧形式（HID-535 以前）の inputSources[].weight は未知フィールドとして読み飛ばされ、
            // エラーにならずに宣言 id と options が残る。
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""input"", ""weight"": 0.5},
            {""id"": ""osc"", ""weight"": 0.25, ""options"": {""stalenessSeconds"": 2.5}}
        ]}
    ],
    ""expressions"": [],
    ""rendererPaths"": []
}";

            var profile = _parser.ParseProfile(json);

            var span = profile.LayerInputSources.Span[0];
            Assert.AreEqual(2, span.Length);
            Assert.AreEqual("input", span[0].Id);
            Assert.AreEqual("osc", span[1].Id);
            StringAssert.Contains("2.5", span[1].OptionsJson);
            StringAssert.DoesNotContain("\"weight\"", _parser.SerializeProfile(profile),
                "再出力時に旧 weight は書き戻されない");
        }

        [Test]
        public void SerializeProfile_Always_EmitsSchemaVersion10()
        {
            var profile = new FacialProfile(SystemTextJsonParser.SchemaVersionV2);
            var serialized = _parser.SerializeProfile(profile);
            StringAssert.Contains("\"schemaVersion\": \"1.0\"", serialized);
        }

        [Test]
        public void ParseProfile_PopulatesLayerInputSourcesAlignedWithLayers()
        {
            var profile = _parser.ParseProfile(SampleProfileJson);

            Assert.AreEqual(profile.Layers.Length, profile.LayerInputSources.Length,
                "LayerInputSources の外側インデックスは Layers と揃う");

            Assert.AreEqual("input", profile.LayerInputSources.Span[0][0].Id);
            Assert.AreEqual("osc", profile.LayerInputSources.Span[0][1].Id);
            Assert.AreEqual("lipsync", profile.LayerInputSources.Span[1][0].Id);
            Assert.AreEqual("input", profile.LayerInputSources.Span[2][0].Id);
        }

        [Test]
        public void FacialProfile_WithExplicitLayerInputSources_RoundTripsThroughParser()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins)
            };
            var layerInputSources = new[]
            {
                new[]
                {
                    new InputSourceDeclaration("input", null),
                    new InputSourceDeclaration("osc", "{\"stalenessSeconds\":1.0}")
                }
            };
            var profile = new FacialProfile(SystemTextJsonParser.SchemaVersionV2, layers, null, null, layerInputSources);

            var s1 = _parser.SerializeProfile(profile);
            var p2 = _parser.ParseProfile(s1);
            var s2 = _parser.SerializeProfile(p2);

            Assert.AreEqual(s1, s2);

            Assert.AreEqual(2, p2.LayerInputSources.Span[0].Length);
            Assert.AreEqual("input", p2.LayerInputSources.Span[0][0].Id);
            Assert.AreEqual("osc", p2.LayerInputSources.Span[0][1].Id);
            StringAssert.Contains("stalenessSeconds", p2.LayerInputSources.Span[0][1].OptionsJson);
        }

        #endregion

        #region 抑止リスト (HID-531)

        private const string SuppressionProfileJson = @"{
            ""schemaVersion"": ""1.0"",
            ""layers"": [
                {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input""}]}
            ],
            ""expressions"": [
                {""id"":""smile"",""name"":""Smile"",""layer"":""emotion"",""layerOverrideMask"":[""emotion""],
                 ""snapshot"":{""transitionDuration"":0.25,""blendShapes"":[{""rendererPath"":"""",""name"":""Smile"",""value"":1.0}]}},
                {""id"":""wink"",""name"":""Wink"",""layer"":""emotion"",""layerOverrideMask"":[""emotion""],
                 ""suppressedExpressions"":[""smile""],
                 ""snapshot"":{""transitionDuration"":0.25,""blendShapes"":[{""rendererPath"":"""",""name"":""Wink"",""value"":1.0}]}}
            ]
        }";

        [Test]
        public void ParseProfile_SuppressedExpressions_PopulatesExpression()
        {
            var profile = _parser.ParseProfile(SuppressionProfileJson);

            CollectionAssert.AreEqual(new[] { "smile" }, profile.Expressions.Span[1].SuppressedExpressionIds.ToArray());
            Assert.AreEqual(0, profile.Expressions.Span[0].SuppressedExpressionIds.Length, "書いていない Expression は空");
        }

        [Test]
        public void SerializeProfile_SuppressedExpressions_RoundTrips()
        {
            var p1 = _parser.ParseProfile(SuppressionProfileJson);

            string s1 = _parser.SerializeProfile(p1);
            var p2 = _parser.ParseProfile(s1);

            StringAssert.Contains("\"suppressedExpressions\"", s1);
            CollectionAssert.AreEqual(new[] { "smile" }, p2.Expressions.Span[1].SuppressedExpressionIds.ToArray());
            Assert.AreEqual(s1, _parser.SerializeProfile(p2));
        }

        #endregion

        #region BaseExpression

        [Test]
        public void ParseProfileSnapshotV2_BaseExpressionField_PopulatesSnapshotBlendShapes()
        {
            var dto = _parser.ParseProfileSnapshotV2(BuildProfileJsonWithBaseExpression());

            var baseExpression = GetBaseExpression(dto);

            Assert.That(baseExpression.blendShapes, Is.Not.Null);
            Assert.That(baseExpression.blendShapes, Has.Count.EqualTo(2));
            AssertBlendShape(baseExpression.blendShapes[0], "Body", "Brow_Angry", 64.5f);
            AssertBlendShape(baseExpression.blendShapes[1], "Face", "Eye_Narrow", 28.25f);
        }

        [Test]
        public void ParseProfileSnapshotV2_BaseExpressionMissing_CreatesEmptySnapshot()
        {
            var dto = _parser.ParseProfileSnapshotV2(@"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": []
            }");

            var baseExpression = GetBaseExpression(dto);

            Assert.That(baseExpression.blendShapes, Is.Not.Null);
            Assert.That(baseExpression.blendShapes, Is.Empty);
        }

        [Test]
        public void SerializeProfileSnapshot_BaseExpression_EmitsBaseExpressionSchema()
        {
            var dto = CreateProfileSnapshotDto();
            SetBaseExpression(dto, CreateBaseExpressionSnapshot());

            string json = _parser.SerializeProfileSnapshot(dto);

            StringAssert.Contains(@"""baseExpression""", json);
            StringAssert.Contains(@"""blendShapes""", json);
            StringAssert.Contains(@"""Brow_Angry""", json);

            var parsed = _parser.ParseProfileSnapshotV2(json);
            var baseExpression = GetBaseExpression(parsed);

            Assert.That(baseExpression.blendShapes, Has.Count.EqualTo(2));
            AssertBlendShape(baseExpression.blendShapes[0], "Body", "Brow_Angry", 64.5f);
            AssertBlendShape(baseExpression.blendShapes[1], "Face", "Eye_Narrow", 28.25f);
        }

        [Test]
        public void SerializeProfileSnapshot_BaseExpression_DoesNotEmitAnimationClipPath()
        {
            var dto = CreateProfileSnapshotDto();
            SetBaseExpression(dto, CreateBaseExpressionSnapshot());

            string json = _parser.SerializeProfileSnapshot(dto);

            StringAssert.Contains(@"""baseExpression""", json);
            StringAssert.DoesNotContain("animationClip", json);
            StringAssert.DoesNotContain("BaseExpression_RoundTripClip.anim", json);
            StringAssert.DoesNotContain("Assets/BaseExpression_RoundTripClip.anim", json);
        }

        [Test]
        public void ParseProfile_BaseExpressionField_PopulatesProfileBaseExpression()
        {
            var profile = _parser.ParseProfile(BuildProfileJsonWithNormalizedBaseExpression());

            Assert.That(profile.BaseExpression.Length, Is.EqualTo(2),
                "profile.json の baseExpression は FacialProfile まで運ばれる必要がある。");
            Assert.That(profile.BaseExpression.Span[0].RendererPath, Is.EqualTo("Body"));
            Assert.That(profile.BaseExpression.Span[0].Name, Is.EqualTo("Brow_Angry"));
            Assert.That(profile.BaseExpression.Span[0].Value, Is.EqualTo(0.645f).Within(1e-6f));
            Assert.That(profile.BaseExpression.Span[1].Name, Is.EqualTo("Eye_Narrow"));
            Assert.That(profile.BaseExpression.Span[1].Value, Is.EqualTo(0.2825f).Within(1e-6f));
        }

        [Test]
        public void ParseProfile_BaseExpressionMissing_ProfileBaseExpressionIsEmpty()
        {
            var profile = _parser.ParseProfile(@"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": []
            }");

            Assert.That(profile.BaseExpression.Length, Is.EqualTo(0),
                "baseExpression 欠如の既存 profile.json は空 base として読み込まれる（forward compat）。");
        }

        [Test]
        public void SerializeProfile_ProfileWithBaseExpression_RoundTripsBlendShapes()
        {
            var source = _parser.ParseProfile(BuildProfileJsonWithNormalizedBaseExpression());

            string json = _parser.SerializeProfile(source);

            StringAssert.Contains(@"""baseExpression""", json);
            StringAssert.Contains(@"""Brow_Angry""", json);

            var roundTripped = _parser.ParseProfile(json);
            Assert.That(roundTripped.BaseExpression.Length, Is.EqualTo(2));
            Assert.That(roundTripped.BaseExpression.Span[0].Name, Is.EqualTo("Brow_Angry"));
            Assert.That(roundTripped.BaseExpression.Span[0].Value, Is.EqualTo(0.645f).Within(1e-6f));
            Assert.That(roundTripped.BaseExpression.Span[1].Name, Is.EqualTo("Eye_Narrow"));
            Assert.That(roundTripped.BaseExpression.Span[1].Value, Is.EqualTo(0.2825f).Within(1e-6f));
        }

        /// <summary>
        /// ドメイン / JSON の正規化スケール (0..1) でベース表情を含むプロファイル JSON。
        /// </summary>
        private static string BuildProfileJsonWithNormalizedBaseExpression()
        {
            return @"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": [""Body"", ""Face""],
                ""baseExpression"": {
                    ""blendShapes"": [
                        {""rendererPath"": ""Body"", ""name"": ""Brow_Angry"", ""value"": 0.645},
                        {""rendererPath"": ""Face"", ""name"": ""Eye_Narrow"", ""value"": 0.2825}
                    ]
                }
            }";
        }

        private static string BuildProfileJsonWithBaseExpression()
        {
            return @"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": [""Body"", ""Face""],
                ""baseExpression"": {
                    ""blendShapes"": [
                        {""rendererPath"": ""Body"", ""name"": ""Brow_Angry"", ""value"": 64.5},
                        {""rendererPath"": ""Face"", ""name"": ""Eye_Narrow"", ""value"": 28.25}
                    ]
                }
            }";
        }

        private static ProfileSnapshotDto CreateProfileSnapshotDto()
        {
            return new ProfileSnapshotDto
            {
                schemaVersion = SystemTextJsonParser.SchemaVersionV2,
                layers = new List<LayerDefinitionDto>(),
                expressions = new List<ExpressionDto>(),
                rendererPaths = new List<string> { "Body", "Face" },
            };
        }

        private static ExpressionSnapshotDto CreateBaseExpressionSnapshot()
        {
            return new ExpressionSnapshotDto
            {
                blendShapes = new List<BlendShapeSnapshotDto>
                {
                    new BlendShapeSnapshotDto
                    {
                        rendererPath = "Body",
                        name = "Brow_Angry",
                        value = 64.5f,
                    },
                    new BlendShapeSnapshotDto
                    {
                        rendererPath = "Face",
                        name = "Eye_Narrow",
                        value = 28.25f,
                    },
                },
                rendererPaths = new List<string> { "Body", "Face" },
            };
        }

        private static ExpressionSnapshotDto GetBaseExpression(ProfileSnapshotDto dto)
        {
            var value = GetBaseExpressionField().GetValue(dto) as ExpressionSnapshotDto;
            Assert.That(value, Is.Not.Null,
                "ProfileSnapshotDto.baseExpression must be normalized to an empty ExpressionSnapshotDto when the JSON field is missing.");
            return value;
        }

        private static void SetBaseExpression(ProfileSnapshotDto dto, ExpressionSnapshotDto snapshot)
        {
            GetBaseExpressionField().SetValue(dto, snapshot);
        }

        private static FieldInfo GetBaseExpressionField()
        {
            var field = typeof(ProfileSnapshotDto).GetField(
                "baseExpression",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Assert.That(field, Is.Not.Null,
                "ProfileSnapshotDto must expose root baseExpression for profile.json schema round-trip.");
            Assert.That(field.IsPublic, Is.True,
                "ProfileSnapshotDto.baseExpression must be public so JsonUtility can serialize the schema field.");
            Assert.That(field.FieldType, Is.EqualTo(typeof(ExpressionSnapshotDto)),
                "ProfileSnapshotDto.baseExpression must reuse ExpressionSnapshotDto.");
            return field;
        }

        private static void AssertBlendShape(
            BlendShapeSnapshotDto actual,
            string expectedRendererPath,
            string expectedName,
            float expectedValue)
        {
            Assert.That(actual.rendererPath, Is.EqualTo(expectedRendererPath));
            Assert.That(actual.name, Is.EqualTo(expectedName));
            Assert.That(actual.value, Is.EqualTo(expectedValue).Within(1e-6f));
        }

        #endregion

        #region InputSources（空・欠落の契約）

        // layers[].inputSources が空配列・欠落のレイヤーは「手で選んだソースが無い」レイヤーとして読む (HID-536)。
        // InputSystem の Overlay 行や OSC Receiver のように、起動時に自動で宣言されるソースだけで動くレイヤーがあるため。
        // Parser は暗黙に input source を補完せず、他レイヤーの宣言を流用した補完も行わない。

        [Test]
        public void ParseProfile_LayerInputSourcesEmptyArray_ReturnsLayerWithoutDeclarations()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input""}]},
                    {""name"":""overlay"",""priority"":1,""exclusionMode"":""lastWins"",""inputSources"":[]}
                ],
                ""expressions"":[]
            }";

            FacialProfile profile = _parser.ParseProfile(json);

            Assert.AreEqual(2, profile.Layers.Length);
            Assert.AreEqual(1, profile.LayerInputSources.Span[0].Length, "他レイヤーの宣言はそのまま。");
            Assert.AreEqual(0, profile.LayerInputSources.Span[1].Length, "空配列は宣言なし。補完しない。");
        }

        [Test]
        public void ParseProfile_LayerMissingInputSources_ReturnsLayerWithoutDeclarations()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input""}]},
                    {""name"":""lipsync"",""priority"":1,""exclusionMode"":""blend""}
                ],
                ""expressions"":[]
            }";

            FacialProfile profile = _parser.ParseProfile(json);

            Assert.AreEqual(0, profile.LayerInputSources.Span[1].Length, "欠落も宣言なしとして読む。他レイヤーの宣言を流用しない。");
        }

        [Test]
        public void ParseLayerInputSources_LayerMissingInputSources_ReturnsEmptyEntries()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""lipsync"",""priority"":1,""exclusionMode"":""blend""}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(0, result[0].Length);
        }

        [Test]
        public void ParseProfile_ValidInputSources_DoesNotThrow()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            Assert.DoesNotThrow(() => _parser.ParseProfile(json));
        }

        [Test]
        public void ParseLayerInputSources_SingleEntry_ReturnsCorrectArray()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(1, result[0].Length);
            Assert.AreEqual("input", result[0][0].id);
        }

        [Test]
        public void ParseLayerInputSources_MultipleLayers_PreservesLayerOrder()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[{""id"":""input""}]},
                    {""name"":""lipsync"",""priority"":1,""exclusionMode"":""blend"",""inputSources"":[{""id"":""lipsync""}]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(2, result.Length);
            Assert.AreEqual("input", result[0][0].id);
            Assert.AreEqual("lipsync", result[1][0].id);
        }

        [Test]
        public void ParseLayerInputSources_MultipleEntriesPerLayer_PreservesDeclarationOrder()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""},
                        {""id"":""osc""}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(2, result[0].Length);
            Assert.AreEqual("input", result[0][0].id);
            Assert.AreEqual("osc", result[0][1].id);
        }

        #endregion

        #region InputSources（options 抽出）

        [Test]
        public void ParseLayerInputSources_OscOptions_CapturedAsRawJsonString()
        {
            // options は raw JSON 文字列として optionsJson に保持される。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""osc"",""options"":{""stalenessSeconds"":2.5}}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(1, result[0].Length);
            var entry = result[0][0];
            Assert.AreEqual("osc", entry.id);
            Assert.IsNotNull(entry.optionsJson);
            Assert.IsTrue(
                entry.optionsJson.Contains("stalenessSeconds"),
                $"optionsJson が stalenessSeconds を含むべき。実際: {entry.optionsJson}");
            Assert.IsTrue(
                entry.optionsJson.Contains("2.5"),
                $"optionsJson が値 2.5 を含むべき。実際: {entry.optionsJson}");
        }

#if FACIALCONTROL_HAS_OSC_MODULE
        [Test]
        public void ParseLayerInputSources_OptionsJson_CanBeDeserializedToTypedDto()
        {
            // 切り出した raw JSON が JsonUtility で OSC モジュールの DTO に逆シリアライズできること。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""osc"",""options"":{""stalenessSeconds"":2.5}}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);
            var optionsJson = result[0][0].optionsJson;

            var options = JsonUtility.FromJson<OscOptionsDto>(optionsJson);

            Assert.IsNotNull(options);
            Assert.AreEqual(2.5f, options.stalenessSeconds);
        }
#endif

        [Test]
        public void ParseLayerInputSources_NestedOptionsObject_CapturedIncludingNestedBraces()
        {
            // ネストしたオブジェクトを含む options も brace マッチで正しく抽出できる。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""x-custom"",""options"":{""outer"":1,""nested"":{""inner"":42}}}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            var optionsJson = result[0][0].optionsJson;
            Assert.IsTrue(optionsJson.Contains("outer"));
            Assert.IsTrue(optionsJson.Contains("nested"));
            Assert.IsTrue(optionsJson.Contains("inner"));
            Assert.IsTrue(optionsJson.Contains("42"));
        }

        [Test]
        public void ParseLayerInputSources_OptionsAbsent_OptionsJsonIsNullOrEmpty()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.IsTrue(string.IsNullOrEmpty(result[0][0].optionsJson));
        }

        [Test]
        public void ParseLayerInputSources_OptionsWithStringValue_PreservesJsonString()
        {
            // options の値が文字列などの JSON エスケープを含む場合も raw JSON として保持される。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""x-sensor"",""options"":{""label"":""テスト""}}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.IsNotNull(result[0][0].optionsJson);
            Assert.IsTrue(result[0][0].optionsJson.Contains("テスト"));
        }

        #endregion

        #region InputSources 検証エラー（警告 + skip / last-wins）

        // layers[].inputSources[] の不正エントリは例外にせず、警告を出して skip または last-wins を適用し、
        // 他の有効エントリと他レイヤーは正常に返す。
        // - id の regex 違反 ([a-zA-Z0-9_.-]{1,64} 不一致) → 警告 + skip
        // - 予約語 "legacy" (InputSourceId が拒否する識別子) → 警告 + skip
        // - 同一レイヤー内の重複 id → 警告 + 最後の出現を採用 (last-wins)
        // - slug 規約を満たす任意の識別子は parse 段階で受理し、解決失敗は実行時の
        //   InputSourceRegistry.TryResolve 側で処理する

        [Test]
        public void ParseLayerInputSources_IdViolatesRegex_LogsWarningAndSkips()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""invalid id with space""},
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("inputSources.*invalid id with space"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(1, result[0].Length, "regex 違反エントリは skip されること");
            Assert.AreEqual("input", result[0][0].id);
        }

        [Test]
        public void ParseLayerInputSources_IdIsForbiddenReservedWord_LogsWarningAndSkips()
        {
            // InputSourceId は予約語 "legacy" を受理しない。他の有効エントリは保持される。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""legacy""},
                        {""id"":""osc""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("inputSources.*legacy"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result[0].Length);
            Assert.AreEqual("osc", result[0][0].id);
        }

        [Test]
        public void ParseLayerInputSources_OnlyForbiddenReservedWordId_ReturnsEmptyLayerEntries()
        {
            // 予約語 "legacy" だけを宣言した場合、宣言自体は存在するため schema チェックは通り
            // FormatException にはならないが、InputSourceId の検証で弾かれ警告 + skip となる。
            // 有効な input source としては 0 件であり、暗黙のフォールバック実体も生成されない。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""legacy""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("legacy"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result.Length, "レイヤー数は保たれる。");
            Assert.AreEqual(
                0,
                result[0].Length,
                "予約語エントリは無効識別子として skip され、有効 input source としては 0 件となる (暗黙フォールバックなし)。");
        }

        [Test]
        public void InputSourceId_TryParse_ForbiddenReservedWord_ReturnsFalse()
        {
            // 下位レイヤー契約: 予約語 "legacy" は InputSourceId として受理されない。
            // これにより JSON からも `"id": "legacy"` による input source 生成が防がれる。
            bool accepted = InputSourceId.TryParse("legacy", out _);

            Assert.IsFalse(
                accepted,
                "InputSourceId.TryParse は予約語 'legacy' を拒否する必要がある。");
        }

        [Test]
        public void ParseLayerInputSources_IdExceedsMaxLength_LogsWarningAndSkips()
        {
            // 65 文字 ID は regex {1,64} に違反する。
            string tooLong = new string('a', 65);
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""" + tooLong + @"""},
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("inputSources"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(1, result[0].Length);
            Assert.AreEqual("input", result[0][0].id);
        }

        [Test]
        public void ParseLayerInputSources_ArbitrarySlugIds_AreAcceptedWithoutWarning()
        {
            // `osc` / `my-binding` / `x-custom-sensor` のように slug 規約 (regex) を満たす
            // 任意の識別子は parse 段階で skip されない。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""input""},
                        {""id"":""x-custom-sensor""},
                        {""id"":""my-binding""}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(3, result[0].Length);
            Assert.AreEqual("input", result[0][0].id);
            Assert.AreEqual("x-custom-sensor", result[0][1].id);
            Assert.AreEqual("my-binding", result[0][2].id);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ParseLayerInputSources_DuplicateId_LogsWarningAndKeepsLast()
        {
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""osc"",""options"":{""stalenessSeconds"":1.0}},
                        {""id"":""input""},
                        {""id"":""osc"",""options"":{""stalenessSeconds"":2.5}}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("重複.*osc|osc.*重複|duplicate.*osc|osc.*duplicate"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(2, result[0].Length, "重複 id は 1 エントリに畳まれる (last-wins)");

            var oscEntry = result[0].Single(e => e.id == "osc");
            Assert.IsTrue(oscEntry.optionsJson.Contains("2.5"),
                $"最後の出現の options が採用される。実際: {oscEntry.optionsJson}");
        }

        [Test]
        public void ParseLayerInputSources_DuplicateId_PreservesRelativeOrderOfLastOccurrence()
        {
            // 入力: [A1, B, A2, C]  → 出力: [B, A2, C] (A は最後の出現位置で保持)
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""osc""},
                        {""id"":""lipsync""},
                        {""id"":""osc""},
                        {""id"":""input""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("osc"));

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(3, result[0].Length);
            Assert.AreEqual("lipsync", result[0][0].id);
            Assert.AreEqual("osc", result[0][1].id);
            Assert.AreEqual("input", result[0][2].id);
        }

        [Test]
        public void ParseLayerInputSources_DuplicateIdAcrossLayers_NotTreatedAsDuplicate()
        {
            // 異なるレイヤーなら同 id は重複ではない。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""osc""}
                    ]},
                    {""name"":""lipsync"",""priority"":1,""exclusionMode"":""blend"",""inputSources"":[
                        {""id"":""osc""}
                    ]}
                ],
                ""expressions"":[]
            }";

            var result = _parser.ParseLayerInputSources(json);

            Assert.AreEqual(2, result.Length);
            Assert.AreEqual(1, result[0].Length);
            Assert.AreEqual(1, result[1].Length);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ParseLayerInputSources_MixedInvalidEntries_DoesNotAbortLoad()
        {
            // 1 つのレイヤーに regex 違反 / 重複 が混在していても parse は成功する。
            // syntactic に valid な slug (`unknown-thing`) は skip されず保持される。
            var json = @"{
                ""schemaVersion"":""1.0"",
                ""layers"":[
                    {""name"":""emotion"",""priority"":0,""exclusionMode"":""lastWins"",""inputSources"":[
                        {""id"":""bad id""},
                        {""id"":""unknown-thing""},
                        {""id"":""osc""},
                        {""id"":""osc""}
                    ]}
                ],
                ""expressions"":[]
            }";

            LogAssert.Expect(LogType.Warning, new Regex("bad id"));
            LogAssert.Expect(LogType.Warning, new Regex("osc"));

            InputSourceDto[][] result = null;
            Assert.DoesNotThrow(() => result = _parser.ParseLayerInputSources(json));

            Assert.IsNotNull(result);
            Assert.AreEqual(1, result.Length);
            Assert.AreEqual(2, result[0].Length, "regex 違反のみ skip、その他は保持される");
            Assert.AreEqual("unknown-thing", result[0][0].id);
            Assert.AreEqual("osc", result[0][1].id);
        }

        #endregion

        #region phonemeOverrides（リップシンクの口形の差し替え）と廃止した slot フィールド

        [Test]
        public void SerializeParseProfile_PhonemeOverrides_PreservesPhonemeAndExpression()
        {
            var profile = BuildPhonemeOverrideProfile();

            var json = _parser.SerializeProfile(profile);
            StringAssert.Contains(@"""phonemeOverrides""", json);
            StringAssert.DoesNotContain(@"""slots""", json);
            StringAssert.DoesNotContain(@"""defaultOverlays""", json);
            StringAssert.DoesNotContain(@"""overlays""", json);

            var parsed = _parser.ParseProfile(json);

            var smile = parsed.FindExpressionById("smile");
            Assert.IsTrue(smile.HasValue);
            var overrides = smile.Value.PhonemeOverrides.Span;
            Assert.AreEqual(2, overrides.Length);
            Assert.AreEqual(new PhonemeOverride("A", "mouth_a_smile"), overrides[0]);
            Assert.AreEqual(new PhonemeOverride("O", "mouth_o_smile"), overrides[1]);

            var mouth = parsed.FindExpressionById("mouth_a_smile");
            Assert.IsTrue(mouth.HasValue);
            Assert.AreEqual(0, mouth.Value.PhonemeOverrides.Length);
        }

        [Test]
        public void ParseProfile_PhonemeOverrideWithEmptyValues_DropsEmptyEntries()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [{""id"": ""input""}]}
    ],
    ""expressions"": [
        {
            ""id"": ""smile"", ""name"": ""Smile"", ""layer"": ""emotion"",
            ""phonemeOverrides"": [
                {""phoneme"": """", ""expression"": ""mouth_a_smile""},
                {""phoneme"": ""I"", ""expression"": """"},
                {""phoneme"": ""U"", ""expression"": ""mouth_u_smile""}
            ]
        }
    ],
    ""rendererPaths"": []
}";

            var profile = _parser.ParseProfile(json);

            var overrides = profile.FindExpressionById("smile").Value.PhonemeOverrides.Span;
            Assert.AreEqual(1, overrides.Length);
            Assert.AreEqual(new PhonemeOverride("U", "mouth_u_smile"), overrides[0]);
        }

        [Test]
        public void ParseProfile_SampleProfileJson_ReadsPhonemeOverridesAndRoundTrips()
        {
            var profile = _parser.ParseProfile(SampleProfileJson);

            var smile = profile.FindExpressionById("smile");
            Assert.IsTrue(smile.HasValue);
            Assert.IsTrue(smile.Value.TryGetPhonemeOverride("A", out var expressionId));
            Assert.AreEqual("mouth_a_smile", expressionId);
            Assert.IsTrue(profile.FindExpressionById("mouth_a_smile").HasValue,
                "差し替え先の Expression がサンプルに含まれる");

            var reparsed = _parser.ParseProfile(_parser.SerializeProfile(profile));
            Assert.IsTrue(reparsed.FindExpressionById("smile").Value.TryGetPhonemeOverride("a", out var reparsedId));
            Assert.AreEqual("mouth_a_smile", reparsedId);
        }

        [Test]
        public void SerializeParseProfile_OverlayOverrides_PreservesOverlayAndExpression()
        {
            var layers = new[]
            {
                new LayerDefinition("emotion", 0, ExclusionMode.LastWins),
                new LayerDefinition("overlay", 1, ExclusionMode.Blend),
            };
            var expressions = new[]
            {
                new Expression(
                    "jitome", "Jitome", "emotion",
                    blendShapeValues: new[] { new BlendShapeMapping("Eye", 0.5f, "Face") },
                    overlayOverrides: new[] { new OverlayOverride("blink", "blink_jitome") }),
                new Expression("blink", "Blink", "overlay",
                    blendShapeValues: new[] { new BlendShapeMapping("Blink", 1f, "Face") }),
                new Expression("blink_jitome", "BlinkJitome", "overlay",
                    blendShapeValues: new[] { new BlendShapeMapping("BlinkHalf", 1f, "Face") }),
            };
            var profile = new FacialProfile(SystemTextJsonParser.SchemaVersionV2, layers, expressions, rendererPaths: new[] { "Face" });

            var json = _parser.SerializeProfile(profile);
            StringAssert.Contains(@"""overlayOverrides""", json);

            var parsed = _parser.ParseProfile(json);

            var overrides = parsed.FindExpressionById("jitome").Value.OverlayOverrides.Span;
            Assert.AreEqual(1, overrides.Length);
            Assert.AreEqual(new OverlayOverride("blink", "blink_jitome"), overrides[0]);
            Assert.AreEqual(0, parsed.FindExpressionById("blink").Value.OverlayOverrides.Length);
        }

        [Test]
        public void ParseProfile_OverlayOverrideWithEmptyValues_DropsEmptyEntries()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [{""id"": ""input""}]}
    ],
    ""expressions"": [
        {
            ""id"": ""jitome"", ""name"": ""Jitome"", ""layer"": ""emotion"",
            ""overlayOverrides"": [
                {""overlay"": """", ""expression"": ""blink_jitome""},
                {""overlay"": ""smile"", ""expression"": """"},
                {""overlay"": ""blink"", ""expression"": ""blink_jitome""}
            ]
        }
    ],
    ""rendererPaths"": []
}";

            var profile = _parser.ParseProfile(json);

            var overrides = profile.FindExpressionById("jitome").Value.OverlayOverrides.Span;
            Assert.AreEqual(1, overrides.Length);
            Assert.AreEqual(new OverlayOverride("blink", "blink_jitome"), overrides[0]);
        }

        [Test]
        public void ParseProfile_OverlayOverridesMissing_IsEmpty()
        {
            var profile = _parser.ParseProfile(SampleProfileJson);

            Assert.AreEqual(0, profile.FindExpressionById("mouth_a_smile").Value.OverlayOverrides.Length);
        }

        [Test]
        public void ParseProfile_NonEmptyLegacySlotFields_IgnoresThemAndWarnsOnce()
        {
            LogAssert.Expect(LogType.Warning, new Regex("slots"));

            var profile = _parser.ParseProfile(LegacySlotFieldsJson);

            Assert.AreEqual(1, profile.Expressions.Length);
            Assert.AreEqual(0, profile.Expressions.Span[0].PhonemeOverrides.Length);

            // 同じ parser での 2 回目は警告しない（LogAssert.NoUnexpectedReceived で検出される）。
            _parser.ParseProfile(LegacySlotFieldsJson);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ParseProfile_EmptyLegacySlotFields_DoesNotWarn()
        {
            var json = @"{
    ""schemaVersion"": ""1.0"",
    ""slots"": [],
    ""layers"": [],
    ""expressions"": [],
    ""rendererPaths"": [],
    ""defaultOverlays"": []
}";

            var profile = _parser.ParseProfile(json);

            Assert.AreEqual(0, profile.Expressions.Length);
            LogAssert.NoUnexpectedReceived();
        }

        private static FacialProfile BuildPhonemeOverrideProfile()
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
            var expressions = new[]
            {
                new Expression(
                    "smile",
                    "Smile",
                    "emotion",
                    Expression.DefaultTransitionDuration,
                    default,
                    new[] { new BlendShapeMapping("Smile", 1f, "Face") },
                    new[]
                    {
                        new PhonemeOverride("A", "mouth_a_smile"),
                        new PhonemeOverride("O", "mouth_o_smile"),
                    }),
                new Expression(
                    "mouth_a_smile",
                    "MouthASmile",
                    "lipsync",
                    blendShapeValues: new[] { new BlendShapeMapping("MouthA", 1f, "Face") }),
                new Expression(
                    "mouth_o_smile",
                    "MouthOSmile",
                    "lipsync",
                    blendShapeValues: new[] { new BlendShapeMapping("MouthO", 1f, "Face") }),
            };

            return new FacialProfile(
                SystemTextJsonParser.SchemaVersionV2,
                layers,
                expressions,
                rendererPaths: new[] { "Face" },
                layerInputSources: layerInputSources);
        }

        private const string LegacySlotFieldsJson = @"{
    ""schemaVersion"": ""1.0"",
    ""slots"": [""blink""],
    ""layers"": [
        {""name"": ""emotion"", ""priority"": 0, ""exclusionMode"": ""lastWins"", ""inputSources"": [
            {""id"": ""input""}
        ]}
    ],
    ""expressions"": [
        {
            ""id"": ""smile"", ""name"": ""Smile"", ""layer"": ""emotion"",
            ""snapshot"": {
                ""transitionDuration"": 0.1,
                ""transitionCurvePreset"": ""Linear"",
                ""blendShapes"": [],
                ""bones"": [],
                ""rendererPaths"": [],
                ""overlays"": [{""slot"": ""blink"", ""suppress"": true}]
            }
        }
    ],
    ""rendererPaths"": [""Face""],
    ""defaultOverlays"": [{""slot"": ""blink""}]
}";

        #endregion

        #region Gaze セクション

        [Test]
        public void ParseProfileSnapshotV2_GazeChannelWithLegacyKeys_SkipsLegacyKeysAndPreservesValues()
        {
            // 旧キー (useDistinctLeftRight / source id / 初期回転 / 軸) は HID-196 で削除した。残っていても読み飛ばす。
            var json = @"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": [],
                ""gaze"": { ""channels"": [
                    {
                        ""id"": ""eye_look"",
                        ""useDistinctLeftRight"": true,
                        ""sourceIdLeft"": ""input:eye_look.left"",
                        ""sourceIdRight"": ""osc:eye_look.right"",
                        ""leftEyeBonePath"": ""Head/LeftEye"",
                        ""leftEyeInitialRotation"": {""x"":0,""y"":1,""z"":2},
                        ""leftEyeYawAxisLocal"": {""x"":0,""y"":1,""z"":0},
                        ""leftEyePitchAxisLocal"": {""x"":1,""y"":0,""z"":0},
                        ""rightEyeBonePath"": ""Head/RightEye"",
                        ""rightEyeInitialRotation"": {""x"":3,""y"":4,""z"":5},
                        ""rightEyeYawAxisLocal"": {""x"":0,""y"":1,""z"":0},
                        ""rightEyePitchAxisLocal"": {""x"":1,""y"":0,""z"":0},
                        ""lookUpAngle"": 16,
                        ""lookDownAngle"": 8,
                        ""outerYawAngle"": 17,
                        ""innerYawAngle"": 7
                    }
                ] }
            }";

            var dto = _parser.ParseProfileSnapshotV2(json);

            Assert.AreEqual(1, dto.gaze.channels.Count);
            var cfg = dto.gaze.channels[0];
            Assert.AreEqual("eye_look", cfg.id);
            Assert.AreEqual("Head/LeftEye", cfg.leftEyeBonePath);
            Assert.AreEqual("Head/RightEye", cfg.rightEyeBonePath);
            Assert.AreEqual(16f, cfg.lookUpAngle);
            Assert.AreEqual(8f, cfg.lookDownAngle);
            Assert.AreEqual(17f, cfg.outerYawAngle);
            Assert.AreEqual(7f, cfg.innerYawAngle);
        }

        [Test]
        public void ParseProfileSnapshotV2_GazeChannelWithoutDistinctLeftRight_ParsesChannel()
        {
            var dto = _parser.ParseProfileSnapshotV2(GazeChannelWithoutDistinctLeftRightJson);

            Assert.AreEqual(1, dto.gaze.channels.Count);
            Assert.AreEqual("look_left", dto.gaze.channels[0].id);
        }

        [Test]
        public void ParseProfileSnapshotV2_GazeChannelWithLegacyProviderSlug_SkipsLegacyKeys()
        {
            var json = @"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [],
                ""expressions"": [],
                ""rendererPaths"": [],
                ""gaze"": { ""channels"": [{
                    ""id"": ""gaze"",
                    ""providerSlug"": ""osc"",
                    ""useDistinctLeftRight"": true,
                    ""sourceIdLeft"": ""osc:gaze.left"",
                    ""sourceIdRight"": ""osc:gaze.right"",
                    ""leftEyeBonePath"": ""Head/LeftEye"",
                    ""rightEyeBonePath"": ""Head/RightEye"",
                    ""lookUpAngle"": 21,
                    ""lookDownAngle"": 11
                }] }
            }";

            var dto = _parser.ParseProfileSnapshotV2(json);

            Assert.That(dto.gaze, Is.Not.Null);
            Assert.That(dto.gaze.channels, Has.Count.EqualTo(1));
            Assert.That(dto.gaze.channels[0].id, Is.EqualTo("gaze"));
            Assert.That(dto.gaze.channels[0].leftEyeBonePath, Is.EqualTo("Head/LeftEye"));
            Assert.That(dto.gaze.channels[0].rightEyeBonePath, Is.EqualTo("Head/RightEye"));
            Assert.That(dto.gaze.channels[0].lookUpAngle, Is.EqualTo(21f));
            Assert.That(dto.gaze.channels[0].lookDownAngle, Is.EqualTo(11f));
        }

        [Test]
        public void ParseProfileSnapshotV2_MissingGaze_NormalizesSectionAndChannels()
        {
            var dto = _parser.ParseProfileSnapshotV2(@"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [], ""expressions"": [], ""rendererPaths"": []
            }");

            Assert.That(dto.gaze, Is.Not.Null);
            Assert.That(dto.gaze.channels, Is.Not.Null);
            Assert.That(dto.gaze.channels, Is.Empty);
        }

        [Test]
        public void ParseProfileSnapshotV2_ObsoleteGazeConfigsKey_IsIgnoredAndNormalizesGaze()
        {
            // 現行スキーマ外の "gaze_configs" キーは読み捨てられ（警告のみ）、gaze セクションは通常どおり正規化される。
            var json = @"{
                ""schemaVersion"": ""1.0"",
                ""layers"": [], ""expressions"": [], ""rendererPaths"": [],
                ""gaze_configs"": []
            }";

            LogAssert.Expect(LogType.Warning, new Regex("gaze"));

            ProfileSnapshotDto dto = null;
            Assert.DoesNotThrow(() => dto = _parser.ParseProfileSnapshotV2(json));

            Assert.That(dto, Is.Not.Null);
            Assert.That(dto.gaze, Is.Not.Null);
            Assert.That(dto.gaze.channels, Is.Not.Null);
            Assert.That(dto.gaze.channels, Is.Empty);
        }

        private const string GazeChannelWithoutDistinctLeftRightJson = @"{
    ""schemaVersion"": ""1.0"",
    ""layers"": [],
    ""expressions"": [],
    ""rendererPaths"": [],
    ""gaze"": { ""channels"": [
        {
            ""id"": ""look_left"",
            ""leftEyeBonePath"": ""Head/LeftEye"",
            ""leftEyeInitialRotation"": {""x"":0,""y"":0,""z"":0},
            ""leftEyeYawAxisLocal"": {""x"":0,""y"":1,""z"":0},
            ""leftEyePitchAxisLocal"": {""x"":1,""y"":0,""z"":0},
            ""rightEyeBonePath"": ""Head/RightEye"",
            ""rightEyeInitialRotation"": {""x"":0,""y"":0,""z"":0},
            ""rightEyeYawAxisLocal"": {""x"":0,""y"":1,""z"":0},
            ""rightEyePitchAxisLocal"": {""x"":1,""y"":0,""z"":0},
            ""lookUpAngle"": 15,
            ""lookDownAngle"": 9,
            ""outerYawAngle"": 15,
            ""innerYawAngle"": 18
        }
    ] }
}";

        #endregion
    }
}
