using System;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.Json;
using Hidano.FacialControl.Adapters.Json.Dto;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Editor.AutoExport;
using Hidano.FacialControl.Editor.Sampling;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Hidano.FacialControl.Testing;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Tests.EditMode.Editor.AutoExport
{
    /// <summary>
    /// <see cref="FacialCharacterProfileExporter"/> のテスト。
    /// SampleAnimationClipsIntoCachedSnapshots によるベース表情の cachedSnapshot ベイク（注入サンプラ経由・clip null 時の空化）と、
    /// ExportProfileJson が cachedSnapshot / transitionDuration / phonemeOverrides を profile.json へ正しく書き出すことを検証する。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public class FacialCharacterProfileExporterTests : SizedTestFixture
    {
        // ---- SampleAnimationClipsIntoCachedSnapshots: ベース表情 ----

        [Test]
        public void SampleAnimationClipsIntoCachedSnapshots_BaseExpressionClip_BakesCachedSnapshot()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            var clip = new AnimationClip { name = "BaseExpression_BakeClip" };
            var sampler = new FixedSnapshotRecordingSampler(CreateSnapshot(
                "base-expression",
                new BlendShapeSnapshot("Body/Face", "Brow_Angry", 64.5f),
                new BlendShapeSnapshot("Body/Face", "Mouth_Frown", 22.0f)));

            try
            {
                so.BaseExpression.animationClip = clip;
                so.BaseExpression.cachedSnapshot = BaseExpressionSerializable.CreateEmptySnapshot();

                FacialCharacterProfileExporter.SampleAnimationClipsIntoCachedSnapshots(so, sampler);

                ExpressionSnapshotDto snapshot = so.BaseExpression.cachedSnapshot;
                Assert.That(snapshot, Is.Not.Null);
                Assert.That(snapshot.blendShapes, Has.Count.EqualTo(2));
                Assert.That(snapshot.blendShapes[0].rendererPath, Is.EqualTo("Body/Face"));
                Assert.That(snapshot.blendShapes[0].name, Is.EqualTo("Brow_Angry"));
                Assert.That(snapshot.blendShapes[0].value, Is.EqualTo(64.5f).Within(1e-6f));
                Assert.That(snapshot.blendShapes[1].name, Is.EqualTo("Mouth_Frown"));
                Assert.That(snapshot.blendShapes[1].value, Is.EqualTo(22.0f).Within(1e-6f));
            }
            finally
            {
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(so);
            }
        }

        [Test]
        public void SampleAnimationClipsIntoCachedSnapshots_BaseExpressionClipNull_RegeneratesEmptySnapshot()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            var sampler = new FixedSnapshotRecordingSampler(CreateSnapshot(
                "unused",
                new BlendShapeSnapshot("Body/Face", "ShouldNotBeSampled", 100f)));

            try
            {
                so.BaseExpression.animationClip = null;
                so.BaseExpression.cachedSnapshot = new ExpressionSnapshotDto
                {
                    blendShapes = new List<BlendShapeSnapshotDto>
                    {
                        new BlendShapeSnapshotDto
                        {
                            rendererPath = "Body/Face",
                            name = "StaleSmile",
                            value = 100f,
                        },
                    },
                    bones = new List<BoneSnapshotDto>(),
                    rendererPaths = new List<string> { "Body/Face" },
                };

                FacialCharacterProfileExporter.SampleAnimationClipsIntoCachedSnapshots(so, sampler);

                Assert.That(sampler.SampleSnapshotCallCount, Is.EqualTo(0));
                Assert.That(so.BaseExpression.cachedSnapshot, Is.Not.Null);
                Assert.That(so.BaseExpression.cachedSnapshot.blendShapes, Is.Not.Null);
                Assert.That(so.BaseExpression.cachedSnapshot.blendShapes, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(so);
            }
        }

        [Test]
        public void SampleAnimationClipsIntoCachedSnapshots_BaseExpressionClip_UsesInjectedSampler()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            var clip = new AnimationClip { name = "BaseExpression_InjectedSamplerClip" };
            var sampler = new FixedSnapshotRecordingSampler(CreateSnapshot(
                "base-expression",
                new BlendShapeSnapshot("Body/Face", "SamplerOnlyShape", 12.5f)));

            try
            {
                so.BaseExpression.animationClip = clip;
                so.BaseExpression.cachedSnapshot = BaseExpressionSerializable.CreateEmptySnapshot();

                FacialCharacterProfileExporter.SampleAnimationClipsIntoCachedSnapshots(so, sampler);

                Assert.That(sampler.SampleSnapshotCallCount, Is.EqualTo(1));
                Assert.That(sampler.LastClip, Is.SameAs(clip));
                Assert.That(so.BaseExpression.cachedSnapshot.blendShapes, Has.Count.EqualTo(1));
                Assert.That(so.BaseExpression.cachedSnapshot.blendShapes[0].name, Is.EqualTo("SamplerOnlyShape"));
                Assert.That(so.BaseExpression.cachedSnapshot.blendShapes[0].value, Is.EqualTo(12.5f).Within(1e-6f));
            }
            finally
            {
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(so);
            }
        }

        // ---- ExportProfileJson ----

        [Test]
        public void ExportProfileJson_ExpressionCachedSnapshotTransitionDuration_UsesInspectorSliderValue()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            string assetName = "ExporterTransitionDuration_" + Guid.NewGuid().ToString("N");
            string profilePath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(assetName);
            string profileDirectory = Path.GetDirectoryName(profilePath);

            try
            {
                so.name = assetName;
                so.Expressions.Add(new ExpressionSerializable
                {
                    id = "smile",
                    name = "Smile",
                    layer = "emotion",
                    transitionDuration = 0.6f,
                    cachedSnapshot = new ExpressionSnapshotDto
                    {
                        transitionDuration = 0.25f,
                        transitionCurvePreset = TransitionCurvePreset.Linear.ToString(),
                        blendShapes = new List<BlendShapeSnapshotDto>
                        {
                            new BlendShapeSnapshotDto
                            {
                                rendererPath = "Body/Face",
                                name = "Smile",
                                value = 72f,
                            },
                        },
                        bones = new List<BoneSnapshotDto>(),
                        rendererPaths = new List<string> { "Body/Face" },
                    },
                });

                bool exported = FacialCharacterProfileExporter.ExportProfileJson(so);

                Assert.That(exported, Is.True);
                Assert.That(File.Exists(profilePath), Is.True);

                string json = File.ReadAllText(profilePath);
                var dto = new SystemTextJsonParser().ParseProfileSnapshotV2(json);
                Assert.That(dto.expressions, Has.Count.EqualTo(1));
                Assert.That(dto.expressions[0].snapshot.transitionDuration, Is.EqualTo(0.6f).Within(1e-6f),
                    "Inspector スライダー値 (ExpressionSerializable.transitionDuration) が JSON 出力 DTO の真値であるべき。");
                Assert.That(dto.expressions[0].snapshot.blendShapes, Has.Count.EqualTo(1));
                Assert.That(dto.expressions[0].snapshot.blendShapes[0].name, Is.EqualTo("Smile"));
            }
            finally
            {
                if (Directory.Exists(profileDirectory))
                {
                    Directory.Delete(profileDirectory, true);
                }

                Object.DestroyImmediate(so);
            }
        }

        [Test]
        public void ExportProfileJson_BaseExpressionCachedSnapshot_EmitsBaseExpressionToJson()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            string assetName = "ExporterBaseExpression_" + Guid.NewGuid().ToString("N");
            string profilePath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(assetName);
            string profileDirectory = Path.GetDirectoryName(profilePath);

            try
            {
                so.name = assetName;
                so.BaseExpression.cachedSnapshot = new ExpressionSnapshotDto
                {
                    blendShapes = new List<BlendShapeSnapshotDto>
                    {
                        new BlendShapeSnapshotDto
                        {
                            rendererPath = "Body/Face",
                            name = "Brow_Angry",
                            value = 0.645f,
                        },
                    },
                    bones = new List<BoneSnapshotDto>(),
                    rendererPaths = new List<string> { "Body/Face" },
                };

                bool exported = FacialCharacterProfileExporter.ExportProfileJson(so);

                Assert.That(exported, Is.True);

                string json = File.ReadAllText(profilePath);
                var dto = new SystemTextJsonParser().ParseProfileSnapshotV2(json);

                Assert.That(dto.baseExpression, Is.Not.Null,
                    "SO でベイクしたベース表情は profile.json へ書き出される必要がある。");
                Assert.That(dto.baseExpression.blendShapes, Has.Count.EqualTo(1));
                Assert.That(dto.baseExpression.blendShapes[0].name, Is.EqualTo("Brow_Angry"));
                Assert.That(dto.baseExpression.blendShapes[0].value, Is.EqualTo(0.645f).Within(1e-6f));
                Assert.That(dto.rendererPaths, Contains.Item("Body/Face"),
                    "ベース表情の rendererPath は top-level rendererPaths にマージされる。");
            }
            finally
            {
                if (Directory.Exists(profileDirectory))
                {
                    Directory.Delete(profileDirectory, true);
                }

                Object.DestroyImmediate(so);
            }
        }

        [Test]
        public void ExportProfileJson_BaseExpressionEmpty_EmitsEmptyBaseExpression()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            string assetName = "ExporterBaseExpressionEmpty_" + Guid.NewGuid().ToString("N");
            string profilePath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(assetName);
            string profileDirectory = Path.GetDirectoryName(profilePath);

            try
            {
                so.name = assetName;

                bool exported = FacialCharacterProfileExporter.ExportProfileJson(so);

                Assert.That(exported, Is.True);

                string json = File.ReadAllText(profilePath);
                var dto = new SystemTextJsonParser().ParseProfileSnapshotV2(json);

                Assert.That(dto.baseExpression, Is.Not.Null);
                Assert.That(dto.baseExpression.blendShapes, Is.Empty);
            }
            finally
            {
                if (Directory.Exists(profileDirectory))
                {
                    Directory.Delete(profileDirectory, true);
                }

                Object.DestroyImmediate(so);
            }
        }

        [Test]
        public void ExportProfileJson_PhonemeOverrides_WritesEntriesAndSkipsEmptyRows()
        {
            var so = UnityEngine.ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            string assetName = "ExporterPhonemeOverrides_" + Guid.NewGuid().ToString("N");
            string profilePath = FacialCharacterProfileSO.GetStreamingAssetsProfilePath(assetName);
            string profileDirectory = Path.GetDirectoryName(profilePath);

            try
            {
                so.name = assetName;
                so.Expressions.Add(new ExpressionSerializable
                {
                    id = "smile",
                    name = "Smile",
                    layer = "emotion",
                    phonemeOverrides = new List<PhonemeOverrideSerializable>
                    {
                        new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" },
                        new PhonemeOverrideSerializable { phoneme = "I", expressionId = string.Empty },
                        new PhonemeOverrideSerializable { phoneme = "O", expressionId = "mouth_o_smile" },
                    },
                });

                bool exported = FacialCharacterProfileExporter.ExportProfileJson(so);

                Assert.That(exported, Is.True);
                Assert.That(File.Exists(profilePath), Is.True);

                string json = File.ReadAllText(profilePath);
                StringAssert.Contains("\"phonemeOverrides\"", json);
                StringAssert.DoesNotContain("\"slots\"", json);
                StringAssert.DoesNotContain("\"defaultOverlays\"", json);

                var dto = new SystemTextJsonParser().ParseProfileSnapshotV2(json);
                var overrides = dto.expressions[0].phonemeOverrides;
                Assert.That(overrides, Has.Count.EqualTo(2), "表情が未選択の行は書き出さない。");
                Assert.That(overrides[0].phoneme, Is.EqualTo("A"));
                Assert.That(overrides[0].expression, Is.EqualTo("mouth_a_smile"));
                Assert.That(overrides[1].phoneme, Is.EqualTo("O"));
                Assert.That(overrides[1].expression, Is.EqualTo("mouth_o_smile"));
            }
            finally
            {
                if (!string.IsNullOrEmpty(profileDirectory) && Directory.Exists(profileDirectory))
                {
                    Directory.Delete(profileDirectory, true);
                }

                Object.DestroyImmediate(so);
            }
        }

        // ---- ヘルパー: ベース表情 ----

        private static ExpressionSnapshot CreateSnapshot(string id, params BlendShapeSnapshot[] blendShapes)
        {
            return new ExpressionSnapshot(
                id,
                Expression.DefaultTransitionDuration,
                TransitionCurvePreset.Linear,
                blendShapes,
                Array.Empty<BoneSnapshot>(),
                CollectRendererPaths(blendShapes));
        }

        private static string[] CollectRendererPaths(IReadOnlyList<BlendShapeSnapshot> blendShapes)
        {
            var paths = new List<string>();
            for (int i = 0; i < blendShapes.Count; i++)
            {
                string path = blendShapes[i].RendererPath ?? string.Empty;
                if (!paths.Contains(path))
                {
                    paths.Add(path);
                }
            }

            return paths.ToArray();
        }

        // ---- Fake サンプラ ----

        /// <summary>
        /// コンストラクタで与えた固定 snapshot を常に返す Fake。呼び出し回数と最後に渡された clip を記録する。
        /// ベース表情ベイクのテストで使用。
        /// </summary>
        private sealed class FixedSnapshotRecordingSampler : IExpressionAnimationClipSampler
        {
            private readonly ExpressionSnapshot _snapshot;

            public int SampleSnapshotCallCount { get; private set; }
            public AnimationClip LastClip { get; private set; }

            public FixedSnapshotRecordingSampler(ExpressionSnapshot snapshot)
            {
                _snapshot = snapshot;
            }

            public ExpressionSnapshot SampleSnapshot(string snapshotId, AnimationClip clip)
            {
                SampleSnapshotCallCount++;
                LastClip = clip;
                return _snapshot;
            }

            public ClipSummary SampleSummary(AnimationClip clip)
            {
                return new ClipSummary(
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Expression.DefaultTransitionDuration,
                    TransitionCurvePreset.Linear);
            }
        }
    }
}
