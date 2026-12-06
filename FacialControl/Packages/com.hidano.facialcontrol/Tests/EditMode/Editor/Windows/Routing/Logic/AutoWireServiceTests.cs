using System.Linq;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Editor.Windows.Routing.Logic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Hidano.FacialControl.Testing;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Tests.EditMode.Editor.Windows.Routing.Logic
{
    [TestFixture]
    [SmallTest]
    public class AutoWireServiceTests : SizedTestFixture
    {
        private FacialCharacterProfileSO _profile;

        [SetUp]
        public void SetUp()
        {
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearAll();
            if (_profile != null)
            {
                Object.DestroyImmediate(_profile);
                _profile = null;
            }
        }

        [Test]
        public void AutoWire_DefaultLayerInputsBinding_AddsMissingSourcesKeepingExistingInSingleUndo()
        {
            _profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            _profile.Layers.Add(new LayerDefinitionSerializable
            {
                name = "overlay",
                inputSources =
                {
                    new InputSourceDeclarationSerializable
                    {
                        id = "lipsync:a",
                        optionsJson = "{\"keep\":true}",
                    },
                },
            });
            _profile.Layers.Add(new LayerDefinitionSerializable
            {
                name = "emotion",
            });

            var service = new AutoWireService();
            var binding = new PhonemeSourcesBindingStub();
            var serializedObject = new SerializedObject(_profile);

            service.AutoWire(serializedObject, binding, _profile.Layers.Select(layer => layer.name).ToArray());

            CollectionAssert.AreEqual(
                new[]
                {
                    "lipsync:a",
                    "lipsync:i",
                    "lipsync:u",
                    "lipsync:e",
                    "lipsync:o",
                },
                _profile.Layers[0].inputSources.Select(source => source.id).ToArray());
            Assert.That(_profile.Layers[0].inputSources[0].optionsJson, Is.EqualTo("{\"keep\":true}"));
            Assert.That(_profile.Layers[1].inputSources, Is.Empty);

            Undo.PerformUndo();

            Assert.That(_profile.Layers[0].inputSources, Has.Count.EqualTo(1));
            Assert.That(_profile.Layers[0].inputSources[0].id, Is.EqualTo("lipsync:a"));
        }

        [Test]
        public void AutoWire_NonDefaultLayerInputsBinding_DoesNothing()
        {
            _profile = ScriptableObject.CreateInstance<FacialCharacterProfileSO>();
            _profile.Layers.Add(new LayerDefinitionSerializable
            {
                name = "overlay",
            });

            var service = new AutoWireService();
            var binding = new LegacyOnlyBindingStub { Slug = "legacy-binding" };
            var serializedObject = new SerializedObject(_profile);

            service.AutoWire(serializedObject, binding, new[] { "overlay" });

            Assert.That(_profile.Layers[0].inputSources, Is.Empty);
        }
    }
}
