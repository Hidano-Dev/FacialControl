#if FACIALCONTROL_HAS_LIPSYNC_MODULE
using System.Collections.Generic;
using System.Linq;
using Hidano.FacialControl.Domain.Adapters;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.LipSync.Adapters;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    [TestFixture]
    [SmallTest]
    public class IAdapterBindingDefaultLayerInputsContractTests : SizedTestFixture
    {
        [Test]
        public void GetDefaultLayerInputSources_OverlayLayer_ReturnsPhonemeSlotIds()
        {
            var binding = new DummyDefaultLayerInputs();

            var sources = binding.GetDefaultLayerInputSources("overlay").ToArray();

            Assert.AreEqual(5, sources.Length);
            Assert.AreEqual("overlay:a", sources[0]);
            Assert.AreEqual("overlay:i", sources[1]);
            Assert.AreEqual("overlay:u", sources[2]);
            Assert.AreEqual("overlay:e", sources[3]);
            Assert.AreEqual("overlay:o", sources[4]);
        }

        [Test]
        public void ULipSyncAdapterBinding_OverlayLayer_ReturnsLipSyncOverlaySlotIds()
        {
            var binding = new ULipSyncAdapterBinding();

            Assert.That(binding, Is.InstanceOf<IAdapterBindingDefaultLayerInputs>());

            var sources = ((IAdapterBindingDefaultLayerInputs)binding)
                .GetDefaultLayerInputSources("overlay")
                .ToArray();

            Assert.AreEqual(5, sources.Length);
            Assert.AreEqual("lipsync:a", sources[0]);
            Assert.AreEqual("lipsync:i", sources[1]);
            Assert.AreEqual("lipsync:u", sources[2]);
            Assert.AreEqual("lipsync:e", sources[3]);
            Assert.AreEqual("lipsync:o", sources[4]);
        }

        private sealed class DummyDefaultLayerInputs : IAdapterBindingDefaultLayerInputs
        {
            public IEnumerable<string> GetDefaultLayerInputSources(string layerName)
            {
                if (layerName != "overlay")
                {
                    return Enumerable.Empty<string>();
                }

                return new[]
                {
                    $"overlay:{PhonemeOverlaySlots.A}",
                    $"overlay:{PhonemeOverlaySlots.I}",
                    $"overlay:{PhonemeOverlaySlots.U}",
                    $"overlay:{PhonemeOverlaySlots.E}",
                    $"overlay:{PhonemeOverlaySlots.O}"
                };
            }
        }
    }
}
#endif
