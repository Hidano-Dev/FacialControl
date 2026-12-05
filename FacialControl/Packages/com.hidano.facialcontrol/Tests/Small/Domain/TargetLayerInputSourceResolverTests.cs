using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// <see cref="TargetLayerInputSourceResolver"/> が binding の入力源を既存レイヤーへ補う規則を守る
    /// （手動宣言の優先・二重合成の防止・未指定時の既定・存在しないレイヤーの警告・Profile 非破壊）。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class TargetLayerInputSourceResolverTests : SizedTestFixture
    {
        /// <summary>起動していない binding（ランタイムの id が null）を表す目印。</summary>
        private const string NotStarted = "<not-started>";

        [Test]
        public void Resolve_TargetLayerNamed_AppendsSlugToThatLayer()
        {
            FacialProfile profile = CreateProfile(
                new[] { "emotion", "lipsync" },
                new[] { new[] { Decl("input") }, new[] { Decl("lipsync") } });
            var bindings = new List<AdapterBindingBase> { new TargetBinding("osc", "lipsync") };

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(profile, bindings, new List<string>());

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]));
            CollectionAssert.AreEqual(new[] { "lipsync", "osc" }, Ids(result[1]));
            Assert.IsNull(result[1][1].OptionsJson);
        }

        [Test]
        public void Resolve_TargetLayerUnspecified_AppendsSlugToFirstLayer()
        {
            FacialProfile profile = CreateProfile(
                new[] { "emotion", "eye" },
                new[] { new[] { Decl("input") }, new[] { Decl("input") } });
            var warnings = new List<string>();

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", null), },
                warnings);

            CollectionAssert.AreEqual(new[] { "input", "osc" }, Ids(result[0]));
            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[1]));
            Assert.IsEmpty(warnings, "未指定は既定（先頭レイヤー）で動くので警告しない。");
        }

        [Test]
        public void Resolve_SlugAlreadyDeclaredOnAnotherLayer_KeepsManualDeclarationOnly()
        {
            FacialProfile profile = CreateProfile(
                new[] { "emotion", "eye" },
                new[] { new[] { Decl("input") }, new[] { Decl("osc", "{\"manual\":true}") } });
            var warnings = new List<string>();

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "emotion") },
                warnings);

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]), "手動宣言があれば別レイヤーへ二重に足さない。");
            CollectionAssert.AreEqual(new[] { "osc" }, Ids(result[1]));
            Assert.AreEqual("{\"manual\":true}", result[1][0].OptionsJson, "手動宣言の options を変えない。");
            Assert.IsEmpty(warnings);
        }

        [Test]
        public void Resolve_TargetLayerMissing_DoesNotAppendAndWarns()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion" }, new[] { new[] { Decl("input") } });
            var warnings = new List<string>();

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "face") },
                warnings);

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]));
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("'face'", warnings[0]);
            StringAssert.Contains("'osc'", warnings[0]);
        }

        [Test]
        public void Resolve_NoLayers_WarnsAndReturnsEmpty()
        {
            FacialProfile profile = CreateProfile(new string[0], new InputSourceDeclaration[0][]);
            var warnings = new List<string>();

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", null) },
                warnings);

            Assert.AreEqual(0, result.Length);
            Assert.AreEqual(1, warnings.Count);
        }

        [Test]
        public void Resolve_SameSlugFromTwoBindings_AppendsOnce()
        {
            FacialProfile profile = CreateProfile(
                new[] { "emotion", "eye" },
                new[] { new[] { Decl("input") }, new[] { Decl("input") } });

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "emotion"), new TargetBinding("osc", "eye") },
                new List<string>());

            CollectionAssert.AreEqual(new[] { "input", "osc" }, Ids(result[0]));
            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[1]));
        }

        [Test]
        public void Resolve_DisabledNullOrPlainBindings_AreIgnored()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion" }, new[] { new[] { Decl("input") } });
            var bindings = new List<AdapterBindingBase>
            {
                null,
                new TargetBinding("osc", "emotion") { Disabled = true },
                new PlainBinding { Slug = "plain" },
                new TargetBinding(" ", "emotion"),
            };

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(profile, bindings, new List<string>());

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]));
        }

        [Test]
        public void Resolve_DeclarationsShorterThanLayers_PadsAndAppends()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion", "eye" }, new[] { new[] { Decl("input") } });

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "eye") },
                new List<string>());

            Assert.AreEqual(2, result.Length);
            CollectionAssert.AreEqual(new[] { "osc" }, Ids(result[1]));
        }

        [Test]
        public void Resolve_Appended_DoesNotModifyProfile()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion" }, new[] { new[] { Decl("input") } });

            TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "emotion") },
                new List<string>());

            CollectionAssert.AreEqual(new[] { "input" }, Ids(profile.LayerInputSources.Span[0]));
        }

        [Test]
        public void Resolve_NullBindingsAndWarnings_ReturnsProfileDeclarations()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion" }, new[] { new[] { Decl("input") } });

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(profile, null, null);

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]));
            Assert.DoesNotThrow(() => TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new TargetBinding("osc", "missing") },
                null));
        }

        [Test]
        public void ResolveConfigured_NotStartedBinding_UsesConfiguredId()
        {
            var bindings = new List<AdapterBindingBase>
            {
                new TargetBinding("osc", "lipsync") { RuntimeIdOverride = NotStarted },
            };

            IReadOnlyList<TargetLayerInputAssignment> result = TargetLayerInputSourceResolver.ResolveConfigured(
                new[] { "emotion", "lipsync" },
                new[] { "input" },
                bindings,
                new List<string>());

            Assert.AreEqual(1, result.Count, "Editor 表示は起動状態に依存せず設定上の id で補う。");
            Assert.AreEqual(1, result[0].LayerIndex);
            Assert.AreEqual("osc", result[0].InputSourceId);
        }

        [Test]
        public void ResolveConfigured_TargetLayerUnspecified_AssignsFirstLayer()
        {
            IReadOnlyList<TargetLayerInputAssignment> result = ResolveConfigured(new TargetBinding("osc", null));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(0, result[0].LayerIndex);
        }

        [Test]
        public void ResolveConfigured_AlreadyDeclared_AssignsNothing()
        {
            IReadOnlyList<TargetLayerInputAssignment> result = ResolveConfigured(new TargetBinding("input", "eye"));

            Assert.AreEqual(0, result.Count, "手動宣言を優先する。");
        }

        [Test]
        public void ResolveConfigured_TargetLayerMissing_AssignsNothingAndWarns()
        {
            var warnings = new List<string>();

            IReadOnlyList<TargetLayerInputAssignment> result = TargetLayerInputSourceResolver.ResolveConfigured(
                new[] { "emotion", "eye" },
                new[] { "input" },
                new List<AdapterBindingBase> { new TargetBinding("osc", "face") },
                warnings);

            Assert.AreEqual(0, result.Count);
            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("'face'", warnings[0]);
        }

        [Test]
        public void ResolveConfigured_DisabledBinding_AssignsNothing()
        {
            IReadOnlyList<TargetLayerInputAssignment> result =
                ResolveConfigured(new TargetBinding("osc", "eye") { Disabled = true });

            Assert.AreEqual(0, result.Count);
        }

        [Test]
        public void ResolveConfigured_SameIdFromTwoBindings_AssignsFirstOnly()
        {
            IReadOnlyList<TargetLayerInputAssignment> result =
                ResolveConfigured(new TargetBinding("osc", "emotion"), new TargetBinding("osc", "eye"));

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(0, result[0].LayerIndex);
        }

        [Test]
        public void ResolveConfigured_NullArguments_ReturnsEmptyAndWarnsWithoutLayers()
        {
            Assert.AreEqual(0, TargetLayerInputSourceResolver.ResolveConfigured(new[] { "emotion" }, null, null, null).Count);

            var warnings = new List<string>();
            IReadOnlyList<TargetLayerInputAssignment> result = TargetLayerInputSourceResolver.ResolveConfigured(
                null,
                null,
                new List<AdapterBindingBase> { new TargetBinding("osc", null) },
                warnings);

            Assert.AreEqual(0, result.Count);
            Assert.AreEqual(1, warnings.Count, "レイヤーが無ければ補わず警告する。");
        }

        [Test]
        public void Resolve_MultiTargetBinding_AppendsEachIdToItsLayer()
        {
            FacialProfile profile = CreateProfile(
                new[] { "emotion", "overlay", "eye" },
                new[] { new[] { Decl("input") }, new InputSourceDeclaration[0], new InputSourceDeclaration[0] });
            var binding = new MultiTargetBinding("input")
                .Add("overlay", "input:overlay.overlay")
                .Add("eye", "input:overlay.eye");

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { binding },
                new List<string>());

            CollectionAssert.AreEqual(new[] { "input" }, Ids(result[0]));
            CollectionAssert.AreEqual(new[] { "input:overlay.overlay" }, Ids(result[1]));
            CollectionAssert.AreEqual(new[] { "input:overlay.eye" }, Ids(result[2]));
        }

        [Test]
        public void Resolve_MultiTargetBindingNotStarted_AppendsNothing()
        {
            FacialProfile profile = CreateProfile(new[] { "overlay" }, new[] { new InputSourceDeclaration[0] });
            var binding = new MultiTargetBinding("input") { Started = false }.Add("overlay", "input:overlay.overlay");

            InputSourceDeclaration[][] result = TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { binding },
                new List<string>());

            Assert.AreEqual(0, result[0].Length, "起動していない binding のソースは補わない。");
        }

        [Test]
        public void Resolve_MultiTargetLayerMissing_WarnsWithLayerAndId()
        {
            FacialProfile profile = CreateProfile(new[] { "emotion" }, new[] { new[] { Decl("input") } });
            var warnings = new List<string>();

            TargetLayerInputSourceResolver.Resolve(
                profile,
                new List<AdapterBindingBase> { new MultiTargetBinding("input").Add("overlay", "input:overlay.overlay") },
                warnings);

            Assert.AreEqual(1, warnings.Count);
            StringAssert.Contains("'overlay'", warnings[0]);
            StringAssert.Contains("'input:overlay.overlay'", warnings[0]);
        }

        [Test]
        public void ResolveConfigured_MultiTargetBindingNotStarted_UsesConfiguredInputs()
        {
            var binding = new MultiTargetBinding("input") { Started = false }.Add("eye", "input:overlay.eye");

            IReadOnlyList<TargetLayerInputAssignment> result = ResolveConfigured(binding);

            Assert.AreEqual(1, result.Count);
            Assert.AreEqual(1, result[0].LayerIndex);
            Assert.AreEqual("input:overlay.eye", result[0].InputSourceId);
        }

        private static IReadOnlyList<TargetLayerInputAssignment> ResolveConfigured(params AdapterBindingBase[] bindings)
        {
            return TargetLayerInputSourceResolver.ResolveConfigured(
                new[] { "emotion", "eye" },
                new[] { "input" },
                bindings,
                new List<string>());
        }

        private static FacialProfile CreateProfile(string[] layerNames, InputSourceDeclaration[][] declarations)
        {
            var layers = new LayerDefinition[layerNames.Length];
            for (int i = 0; i < layerNames.Length; i++)
            {
                layers[i] = new LayerDefinition(layerNames[i], i, ExclusionMode.LastWins);
            }

            return new FacialProfile("1.0.0", layers, layerInputSources: declarations);
        }

        private static InputSourceDeclaration Decl(string id, string optionsJson = null)
        {
            return new InputSourceDeclaration(id, optionsJson);
        }

        private static string[] Ids(InputSourceDeclaration[] declarations)
        {
            var ids = new string[declarations.Length];
            for (int i = 0; i < declarations.Length; i++)
            {
                ids[i] = declarations[i].Id;
            }

            return ids;
        }

        private sealed class TargetBinding : AdapterBindingBase, IAdapterBindingTargetLayerInput
        {
            private readonly string _targetLayer;

            public TargetBinding(string slug, string targetLayer)
            {
                Slug = slug;
                _targetLayer = targetLayer;
            }

            /// <summary>ランタイムの id を Slug 以外にしたいときに設定する（<see cref="NotStarted"/> で null）。</summary>
            public string RuntimeIdOverride { get; set; }

            public string TargetLayerName => _targetLayer;

            public string TargetLayerInputSourceId =>
                RuntimeIdOverride == null ? Slug : RuntimeIdOverride == NotStarted ? null : RuntimeIdOverride;

            public string ConfiguredTargetLayerInputSourceId => Slug;
        }

        private sealed class PlainBinding : AdapterBindingBase
        {
        }

        private sealed class MultiTargetBinding : AdapterBindingBase, IAdapterBindingTargetLayerInputs
        {
            private readonly List<TargetLayerInput> _inputs = new List<TargetLayerInput>();

            public MultiTargetBinding(string slug)
            {
                Slug = slug;
            }

            /// <summary>false ならランタイム経路では何も補わない（起動していない binding）。</summary>
            public bool Started { get; set; } = true;

            public MultiTargetBinding Add(string layerName, string inputSourceId)
            {
                _inputs.Add(new TargetLayerInput(layerName, inputSourceId));
                return this;
            }

            public IReadOnlyList<TargetLayerInput> GetTargetLayerInputs(bool configured)
            {
                return configured || Started ? _inputs : new List<TargetLayerInput>();
            }
        }
    }
}
