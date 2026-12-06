using System.Collections.Generic;
using System.Linq;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.LipSync.Adapters;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.EditMode.Adapters
{
    /// <summary>
    /// <see cref="ULipSyncAdapterBinding"/> の EditMode 単体テスト。
    /// 起動しなくても決まる振る舞い（音素ソースを対象レイヤーへ自動でつなぐ設定上の一覧、初期プリセット）を検証する。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class ULipSyncAdapterBindingTests : SizedTestFixture
    {
        [Test]
        public void TargetLayer_NewBinding_IsDefaultTargetLayer()
        {
            var binding = new ULipSyncAdapterBinding();

            Assert.That(binding.TargetLayer, Is.EqualTo(ULipSyncAdapterBinding.DefaultTargetLayer));
            Assert.That(binding.Slug, Is.EqualTo(ULipSyncAdapterBinding.DefaultSlug));
        }

        [Test]
        public void GetTargetLayerInputs_ConfiguredWithPhonemeEntries_ReturnsSlugAndLowercasePhonemeOnTargetLayer()
        {
            var binding = CreateBinding(Entry("A"), Entry("I"));

            IReadOnlyList<TargetLayerInput> inputs = binding.GetTargetLayerInputs(true);

            CollectionAssert.AreEqual(
                new[] { "lipsync:a", "lipsync:i" },
                inputs.Select(input => input.InputSourceId).ToArray());
            CollectionAssert.AreEqual(
                new[] { ULipSyncAdapterBinding.DefaultTargetLayer, ULipSyncAdapterBinding.DefaultTargetLayer },
                inputs.Select(input => input.LayerName).ToArray());
        }

        [Test]
        public void GetTargetLayerInputs_CustomSlugAndTargetLayer_UsesThem()
        {
            var binding = CreateBinding(Entry("O"));
            binding.Slug = "mic";
            binding.TargetLayer = "mouth";

            IReadOnlyList<TargetLayerInput> inputs = binding.GetTargetLayerInputs(true);

            Assert.That(inputs, Has.Count.EqualTo(1));
            Assert.That(inputs[0].InputSourceId, Is.EqualTo("mic:o"));
            Assert.That(inputs[0].LayerName, Is.EqualTo("mouth"));
        }

        [Test]
        public void GetTargetLayerInputs_EmptyTargetLayer_ReturnsEmptyLayerNameForFirstLayer()
        {
            var binding = CreateBinding(Entry("A"));
            binding.TargetLayer = string.Empty;

            IReadOnlyList<TargetLayerInput> inputs = binding.GetTargetLayerInputs(true);

            Assert.That(inputs, Has.Count.EqualTo(1));
            Assert.That(inputs[0].LayerName, Is.Empty, "空のレイヤー名は先頭レイヤーを意味する。");
        }

        [Test]
        public void GetTargetLayerInputs_DuplicatePhonemeIgnoringCaseAndEmptyPhoneme_ReturnsOncePerSource()
        {
            var binding = CreateBinding(Entry("A"), Entry("a"), Entry(string.Empty), null);

            IReadOnlyList<TargetLayerInput> inputs = binding.GetTargetLayerInputs(true);

            CollectionAssert.AreEqual(
                new[] { "lipsync:a" },
                inputs.Select(input => input.InputSourceId).ToArray());
        }

        [Test]
        public void GetTargetLayerInputs_NotStarted_RuntimeListIsEmpty()
        {
            var binding = CreateBinding(Entry("A"));

            Assert.That(binding.GetTargetLayerInputs(false), Is.Empty);
        }

        [Test]
        public void ApplyInitialDefaults_NoEntries_PresetsAiueoExpressionEntries()
        {
            var binding = new ULipSyncAdapterBinding();

            binding.ApplyInitialDefaults();

            CollectionAssert.AreEqual(
                new[] { "lipsync:a", "lipsync:i", "lipsync:u", "lipsync:e", "lipsync:o" },
                binding.GetTargetLayerInputs(true).Select(input => input.InputSourceId).ToArray());
        }

        private static ULipSyncAdapterBinding CreateBinding(params PhonemeEntryBase[] entries)
        {
            var binding = new ULipSyncAdapterBinding();
            binding.Configure(null, entries);
            return binding;
        }

        private static ExpressionPhonemeEntry Entry(string phonemeId)
        {
            return new ExpressionPhonemeEntry
            {
                PhonemeId = phonemeId,
                MaxWeight = 100f,
            };
        }
    }
}
