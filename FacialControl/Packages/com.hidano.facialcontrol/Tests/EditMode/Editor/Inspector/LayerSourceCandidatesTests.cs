using System;
using System.Collections.Generic;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Editor.Inspector;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Editor.Inspector
{
    /// <summary>
    /// レイヤーのソース欄に出す候補 (HID-536): binding が公開するソースだけを並べ、
    /// 起動時に自動で宣言されるソースと目線のソース（レイヤーに値を出さない）は出さない。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class LayerSourceCandidatesTests : SizedTestFixture
    {
        [Test]
        public void Build_DeclaredInputs_ListsIdsInBindingOrder()
        {
            var bindings = new List<AdapterBindingBase>
            {
                new DeclaredBinding("input-system", "input-system", "input-system:analog"),
                new DeclaredBinding("osc", "osc"),
            };

            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(bindings, new[] { "emotion" }, null);

            CollectionAssert.AreEqual(new[] { "input-system", "input-system:analog", "osc" }, candidates);
        }

        [Test]
        public void Build_AutoDeclaredTargetLayerInputs_AreExcluded()
        {
            var binding = new DeclaredBinding("input-system", "input-system", "input-system:overlay.overlay");
            binding.TargetInputs.Add(new TargetLayerInput("overlay", "input-system:overlay.overlay"));

            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(
                new List<AdapterBindingBase> { binding }, new[] { "emotion", "overlay" }, null);

            CollectionAssert.AreEqual(new[] { "input-system" }, candidates, "自動で宣言されるソースは選ばせない。");
        }

        [Test]
        public void Build_GazeSources_AreExcluded()
        {
            var binding = new DeclaredBinding(
                "input-system", "input-system", "input-system:gaze", "input-system:eye.left", "input-system:eye.right");
            binding.GazeDeclarations.Add(new GazeSourceDeclaration("gaze", false));
            binding.GazeDeclarations.Add(new GazeSourceDeclaration("eye", true));

            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(
                new List<AdapterBindingBase> { binding }, new[] { "emotion" }, null);

            CollectionAssert.AreEqual(new[] { "input-system" }, candidates, "目線はレイヤーに値を出さない。");
        }

        [Test]
        public void Build_DisabledAndNullBindings_AreIgnored()
        {
            var bindings = new List<AdapterBindingBase>
            {
                null,
                new DeclaredBinding("osc", "osc") { Disabled = true },
                new DeclaredBinding("input-system", "input-system"),
            };

            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(bindings, new[] { "emotion" }, null);

            CollectionAssert.AreEqual(new[] { "input-system" }, candidates);
        }

        [Test]
        public void Build_ReservedPhonemeSlots_AddsCoreOverlaySlotSources()
        {
            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(
                new List<AdapterBindingBase>(), new[] { "overlay" }, new[] { "blink", "a", "i" });

            CollectionAssert.AreEqual(new[] { "overlay:a", "overlay:i" }, candidates,
                "core が登録するのは予約音素 slot の overlay:<slot> だけ。");
        }

        [Test]
        public void Build_DuplicateIds_ListedOnce()
        {
            var bindings = new List<AdapterBindingBase>
            {
                new DeclaredBinding("osc", "osc"),
                new DeclaredBinding("osc", "osc"),
            };

            IReadOnlyList<string> candidates = LayerSourceCandidates.Build(bindings, new[] { "emotion" }, null);

            CollectionAssert.AreEqual(new[] { "osc" }, candidates);
        }

        [Test]
        public void IsAutoDeclared_TargetLayerInputId_ReturnsTrue()
        {
            var binding = new DeclaredBinding("input-system", "input-system");
            binding.TargetInputs.Add(new TargetLayerInput("overlay", "input-system:overlay.overlay"));
            var bindings = new List<AdapterBindingBase> { binding };

            Assert.IsTrue(LayerSourceCandidates.IsAutoDeclared(bindings, "input-system:overlay.overlay"));
            Assert.IsFalse(LayerSourceCandidates.IsAutoDeclared(bindings, "input-system"));
            Assert.IsFalse(LayerSourceCandidates.IsAutoDeclared(null, "input-system"));
        }

        [Serializable]
        private sealed class DeclaredBinding :
            AdapterBindingBase,
            IAdapterBindingDeclaredInputs,
            IAdapterBindingTargetLayerInputs,
            IGazeSourceProvider
        {
            private readonly string[] _ids;

            public DeclaredBinding(string slug, params string[] ids)
            {
                Slug = slug;
                _ids = ids;
            }

            public List<TargetLayerInput> TargetInputs { get; } = new List<TargetLayerInput>();

            public List<GazeSourceDeclaration> GazeDeclarations { get; } = new List<GazeSourceDeclaration>();

            public IEnumerable<string> GetDeclaredInputSourceIds() => _ids;

            public IReadOnlyList<TargetLayerInput> GetTargetLayerInputs(bool configured) => TargetInputs;

            public IEnumerable<GazeSourceDeclaration> GetGazeSourceDeclarations() => GazeDeclarations;
        }
    }
}
