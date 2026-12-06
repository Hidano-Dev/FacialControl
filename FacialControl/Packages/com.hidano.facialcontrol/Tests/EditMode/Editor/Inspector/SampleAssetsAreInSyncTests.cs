using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Editor.Inspector
{
    [TestFixture]
    [MediumTest]
    public class SampleAssetsAreInSyncTests : SizedTestFixture
    {
        private const string DevStreamingProfilePath =
            "Assets/StreamingAssets/FacialControl/MultiSourceBlendDemoCharacter/profile.json";

        private const string ImportedSampleAssetPath =
            "Assets/Samples/FacialControl InputSystem/1.0.0/Multi Source Blend Demo/MultiSourceBlendDemoCharacter.asset";

        private const string PackageSampleProfilePath =
            "Packages/com.hidano.facialcontrol.inputsystem/Samples~/MultiSourceBlendDemo/StreamingAssets/FacialControl/MultiSourceBlendDemoCharacter/profile.json";

        private const string PackageSampleAssetPath =
            "Packages/com.hidano.facialcontrol.inputsystem/Samples~/MultiSourceBlendDemo/MultiSourceBlendDemoCharacter.asset";

        // 第 3 コピー: dev プロジェクト側 Sample import 結果。dev 起動時に
        // Assets/StreamingAssets/.. へコピーされる前のテンプレートとして配置されるが、
        // Sample Import 経路の整合性検証では dev StreamingAssets の正本と一致している必要がある。
        private const string ImportedSampleStreamingProfilePath =
            "Assets/Samples/FacialControl InputSystem/1.0.0/Multi Source Blend Demo/StreamingAssets/FacialControl/MultiSourceBlendDemoCharacter/profile.json";

        [Test]
        public void ProfileJson_DevStreamingAssetsAndPackageSample_AreByteIdentical()
        {
            string devPath = ResolveProjectPath(DevStreamingProfilePath);
            string packagePath = ResolveProjectPath(PackageSampleProfilePath);
            AssertFileExists(devPath, DevStreamingProfilePath);
            AssertFileExists(packagePath, PackageSampleProfilePath);

            byte[] devBytes = File.ReadAllBytes(devPath);
            byte[] packageBytes = File.ReadAllBytes(packagePath);

            Assert.That(
                devBytes,
                Is.EqualTo(packageBytes),
                "MultiSourceBlendDemo profile.json drift detected between dev StreamingAssets and package Samples~.\n" +
                $"Dev: {DevStreamingProfilePath}\n" +
                $"Samples~: {PackageSampleProfilePath}");
        }

        [Test]
        public void MultiSourceBlendDemoCharacterAsset_YamlKeySetMatchesPackageSample_WhenPackageAssetExists()
        {
            string importedPath = ResolveProjectPath(ImportedSampleAssetPath);
            string packagePath = ResolveProjectPath(PackageSampleAssetPath);
            if (!File.Exists(importedPath))
            {
                Assert.Pass("Imported sample asset does not exist (Assets/Samples removed); YAML key-set comparison is not applicable.");
            }

            if (!File.Exists(packagePath))
            {
                Assert.Pass("Package Samples~ MultiSourceBlendDemoCharacter.asset does not exist; YAML key-set comparison is not applicable.");
            }

            IReadOnlyCollection<string> importedKeys = ExtractYamlKeySet(File.ReadAllText(importedPath, Encoding.UTF8));
            IReadOnlyCollection<string> packageKeys = ExtractYamlKeySet(File.ReadAllText(packagePath, Encoding.UTF8));

            CollectionAssert.AreEquivalent(
                importedKeys,
                packageKeys,
                "MultiSourceBlendDemoCharacter.asset YAML key set drift detected between imported dev sample and package Samples~.\n" +
                $"Dev sample: {ImportedSampleAssetPath}\n" +
                $"Samples~: {PackageSampleAssetPath}");
        }

        [Test]
        public void ProfileJson_ImportedSampleStreamingAssets_AreByteIdenticalToDev()
        {
            // dev `Assets/StreamingAssets/...` と Sample import 配下の同名 profile.json は
            // 3 点同期 (dev / Samples~ / Sample import 結果) の最後の 1 つ。Assets/Samples が
            // 存在しない場合は Import 経路の検証対象が無いため skip-pass する。
            string devPath = ResolveProjectPath(DevStreamingProfilePath);
            string importedPath = ResolveProjectPath(ImportedSampleStreamingProfilePath);
            AssertFileExists(devPath, DevStreamingProfilePath);
            if (!File.Exists(importedPath))
            {
                Assert.Pass($"Imported sample profile does not exist ({ImportedSampleStreamingProfilePath}); byte-identical comparison skipped.");
            }

            byte[] devBytes = File.ReadAllBytes(devPath);
            byte[] importedBytes = File.ReadAllBytes(importedPath);

            Assert.That(
                devBytes,
                Is.EqualTo(importedBytes),
                "MultiSourceBlendDemo profile.json drift detected between dev StreamingAssets and imported sample copy.\n" +
                $"Dev: {DevStreamingProfilePath}\n" +
                $"Imported sample: {ImportedSampleStreamingProfilePath}");
        }

        [Test]
        public void ProfileJson_AllSampleCopies_DoNotContainRemovedSlotFields()
        {
            // 廃止した overlay slot の仕組み（HID-533）のフィールドがサンプルに残っていると、
            // 読み込みのたびに「読み捨てました」警告が出る。
            AssertProfileJsonHasNoRemovedSlotFields(DevStreamingProfilePath, required: true);
            AssertProfileJsonHasNoRemovedSlotFields(PackageSampleProfilePath, required: true);
            AssertProfileJsonHasNoRemovedSlotFields(ImportedSampleStreamingProfilePath, required: false);
        }

        [Test]
        public void MultiSourceBlendDemoCharacterAsset_AllSampleCopies_DoNotContainRemovedSlotFields()
        {
            AssertAssetHasNoRemovedSlotFields(ImportedSampleAssetPath, required: false);
            AssertAssetHasNoRemovedSlotFields(PackageSampleAssetPath, required: false);
        }

        [Test]
        public void MultiSourceBlendDemoCharacterAsset_PhonemeOverrides_MatchPackageProfileJson()
        {
            // サンプルの .asset と profile.json で、Expression ごとのリップシンクの口形の差し替えが一致すること。
            string assetPath = ResolveProjectPath(PackageSampleAssetPath);
            string profilePath = ResolveProjectPath(PackageSampleProfilePath);
            if (!File.Exists(assetPath))
            {
                Assert.Pass("Package Samples~ MultiSourceBlendDemoCharacter.asset does not exist; phonemeOverrides comparison is not applicable.");
            }

            AssertFileExists(profilePath, PackageSampleProfilePath);

            var dto = new Hidano.FacialControl.Adapters.Json.SystemTextJsonParser()
                .ParseProfileSnapshotV2(File.ReadAllText(profilePath, Encoding.UTF8));
            var fromJson = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < dto.expressions.Count; i++)
            {
                var expression = dto.expressions[i];
                if (expression?.phonemeOverrides == null)
                {
                    continue;
                }

                for (int j = 0; j < expression.phonemeOverrides.Count; j++)
                {
                    var entry = expression.phonemeOverrides[j];
                    fromJson.Add(FormatPhonemeOverride(expression.id, entry.phoneme, entry.expression));
                }
            }

            IReadOnlyCollection<string> fromAsset = ExtractAssetPhonemeOverrides(File.ReadAllText(assetPath, Encoding.UTF8));

            CollectionAssert.AreEquivalent(
                fromJson,
                fromAsset,
                "MultiSourceBlendDemo の phonemeOverrides が .asset と profile.json で一致しません。\n" +
                $"Asset: {PackageSampleAssetPath}\n" +
                $"Profile: {PackageSampleProfilePath}");
        }

        private static void AssertProfileJsonHasNoRemovedSlotFields(string relativePath, bool required)
        {
            string path = ResolveProjectPath(relativePath);
            if (!File.Exists(path))
            {
                if (required)
                {
                    Assert.Fail($"Required sample profile is missing: {relativePath}");
                }

                return;
            }

            string text = File.ReadAllText(path, Encoding.UTF8);
            foreach (string key in new[] { "\"slots\"", "\"defaultOverlays\"", "\"overlays\"" })
            {
                StringAssert.DoesNotContain(key, text, $"{relativePath} still contains the removed field {key}.");
            }
        }

        private static void AssertAssetHasNoRemovedSlotFields(string relativePath, bool required)
        {
            string path = ResolveProjectPath(relativePath);
            if (!File.Exists(path))
            {
                if (required)
                {
                    Assert.Fail($"Required sample asset is missing: {relativePath}");
                }

                return;
            }

            string text = NormalizeLineEndings(File.ReadAllText(path, Encoding.UTF8));
            foreach (string key in new[] { "\n  _slots:", "\n  _defaultOverlays:", " overlays:" })
            {
                StringAssert.DoesNotContain(key, text, $"{relativePath} still contains the removed field '{key.Trim()}'.");
            }
        }

        /// <summary>
        /// .asset の YAML から <c>_expressions[].phonemeOverrides</c> を「expression id / phoneme / 差し替え先」の文字列で集める。
        /// 行単位の簡易読み取りで、本サンプルの書式（Unity が書き出す既定の YAML）に限って有効。
        /// </summary>
        private static IReadOnlyCollection<string> ExtractAssetPhonemeOverrides(string yaml)
        {
            var result = new SortedSet<string>(StringComparer.Ordinal);
            string currentExpressionId = null;
            string pendingPhoneme = null;
            bool inExpressions = false;

            using (var reader = new StringReader(NormalizeLineEndings(yaml)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("  _", StringComparison.Ordinal))
                    {
                        inExpressions = line.StartsWith("  _expressions:", StringComparison.Ordinal);
                        currentExpressionId = null;
                        pendingPhoneme = null;
                        continue;
                    }

                    if (!inExpressions)
                    {
                        continue;
                    }

                    if (line.StartsWith("  - id: ", StringComparison.Ordinal))
                    {
                        currentExpressionId = UnquoteYamlScalar(line.Substring("  - id: ".Length));
                        pendingPhoneme = null;
                        continue;
                    }

                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("- phoneme:", StringComparison.Ordinal))
                    {
                        pendingPhoneme = UnquoteYamlScalar(trimmed.Substring("- phoneme:".Length));
                    }
                    else if (pendingPhoneme != null && trimmed.StartsWith("expressionId:", StringComparison.Ordinal))
                    {
                        result.Add(FormatPhonemeOverride(
                            currentExpressionId,
                            pendingPhoneme,
                            UnquoteYamlScalar(trimmed.Substring("expressionId:".Length))));
                        pendingPhoneme = null;
                    }
                }
            }

            return result;
        }

        private static string UnquoteYamlScalar(string value)
        {
            string trimmed = value.Trim();
            if (trimmed.Length >= 2
                && ((trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')
                    || (trimmed[0] == '\'' && trimmed[trimmed.Length - 1] == '\'')))
            {
                return trimmed.Substring(1, trimmed.Length - 2);
            }

            return trimmed;
        }

        private static string FormatPhonemeOverride(string expressionId, string phoneme, string target)
        {
            return $"{expressionId}: {phoneme} -> {target}";
        }

        private static IReadOnlyCollection<string> ExtractYamlKeySet(string yaml)
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            var stack = new List<YamlKeyFrame>();

            using (var reader = new StringReader(NormalizeLineEndings(yaml)))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("%", StringComparison.Ordinal) ||
                        trimmed.StartsWith("---", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    int indent = CountLeadingSpaces(line);
                    bool sequenceEntry = trimmed.StartsWith("- ", StringComparison.Ordinal);
                    string candidate = sequenceEntry ? trimmed.Substring(2).TrimStart() : trimmed;
                    int colonIndex = candidate.IndexOf(':');
                    if (colonIndex <= 0)
                    {
                        continue;
                    }

                    string key = candidate.Substring(0, colonIndex).Trim();
                    if (!IsYamlKey(key))
                    {
                        continue;
                    }

                    TrimStack(stack, indent, sequenceEntry);

                    string keyPath = stack.Count == 0
                        ? key
                        : string.Join(".", stack.Select(frame => frame.Key).Concat(new[] { key }));
                    keys.Add(keyPath);

                    string value = candidate.Substring(colonIndex + 1).Trim();
                    if (value.Length == 0)
                    {
                        stack.Add(new YamlKeyFrame(indent, key));
                    }
                }
            }

            return keys;
        }

        private static void TrimStack(List<YamlKeyFrame> stack, int indent, bool sequenceEntry)
        {
            while (stack.Count > 0)
            {
                int previousIndent = stack[stack.Count - 1].Indent;
                bool shouldPop = sequenceEntry ? previousIndent > indent : previousIndent >= indent;
                if (!shouldPop)
                {
                    return;
                }

                stack.RemoveAt(stack.Count - 1);
            }
        }

        private static bool IsYamlKey(string key)
        {
            if (key.Length == 0)
            {
                return false;
            }

            return key.IndexOf('"') < 0 &&
                   key.IndexOf('\'') < 0 &&
                   key.IndexOf('{') < 0 &&
                   key.IndexOf('}') < 0;
        }

        private static int CountLeadingSpaces(string line)
        {
            int count = 0;
            while (count < line.Length && line[count] == ' ')
            {
                count++;
            }

            return count;
        }

        private static string ResolveProjectPath(string relativePath)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, ".."));
            string normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
            return Path.GetFullPath(Path.Combine(projectRoot, normalized));
        }

        private static void AssertFileExists(string path, string relativePath)
        {
            Assert.That(File.Exists(path), Is.True, $"Required sample file is missing: {relativePath}");
        }

        private static string NormalizeLineEndings(string value)
        {
            return value.Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private readonly struct YamlKeyFrame
        {
            public YamlKeyFrame(int indent, string key)
            {
                Indent = indent;
                Key = key;
            }

            public int Indent { get; }
            public string Key { get; }
        }
    }
}
