using System.Collections.Generic;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.EditMode.Adapters.ScriptableObjectTests.AdapterBindings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using GazeChannel = Hidano.FacialControl.Adapters.ScriptableObject.GazeChannel;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Tests.EditMode.Adapters.ScriptableObjectTests
{
    /// <summary>
    /// <see cref="FacialCharacterProfileSO"/> の既定値補完の置き場所を守る (HID-539)。
    /// getter は読むだけでシリアライズ対象を書き換えず、補完は読み込み時
    /// (<see cref="FacialCharacterProfileSO.OnAfterDeserialize"/>) に行う。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class FacialCharacterProfileSONormalizationTests : SizedTestFixture
    {
        private TestFacialCharacterProfileSO _so;

        [SetUp]
        public void SetUp()
        {
            _so = ScriptableObject.CreateInstance<TestFacialCharacterProfileSO>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_so != null) Object.DestroyImmediate(_so);
        }

        [Test]
        public void GazeChannels_EmptyField_ReturnsDefaultWithoutWritingField()
        {
            var empty = new List<GazeChannel>();
            _so.OverrideGazeChannelsField(empty);

            var channels = _so.GazeChannels;

            Assert.That(channels, Has.Count.EqualTo(1));
            Assert.That(channels[0].id, Is.EqualTo("gaze"));
            Assert.That(_so.RawGazeChannelsField, Is.SameAs(empty), "getter がフィールドを差し替えてはいけません。");
            Assert.That(empty, Is.Empty, "getter がフィールドへ既定チャネルを書き込んではいけません。");
        }

        [Test]
        public void GazeChannels_NullHeadWithSecondaryChannel_KeepsSecondaryWithoutWritingField()
        {
            var camera = new GazeChannel { id = "camera" };
            var source = new List<GazeChannel> { null, camera };
            _so.OverrideGazeChannelsField(source);

            var channels = _so.GazeChannels;

            Assert.That(channels, Has.Count.EqualTo(2));
            Assert.That(channels[0].id, Is.EqualTo("gaze"));
            Assert.That(channels[1], Is.SameAs(camera), "2 本目以降のチャネルが消えてはいけません。");
            Assert.That(source[0], Is.Null, "getter がフィールドを書き換えてはいけません。");
            Assert.That(_so.GazeChannels, Is.SameAs(channels), "補正ビューは読むたびに作り直さないこと。");
        }

        [Test]
        public void GazeChannels_HeadWithOtherId_ReturnsHeadAsGazeWithoutWritingField()
        {
            var head = new GazeChannel { id = "eye", lookUpAngle = 30f };
            _so.OverrideGazeChannelsField(new List<GazeChannel> { head });

            var channels = _so.GazeChannels;

            Assert.That(channels[0].id, Is.EqualTo("gaze"));
            Assert.That(channels[0].lookUpAngle, Is.EqualTo(30f), "先頭チャネルの設定は保つこと。");
            Assert.That(head.id, Is.EqualTo("eye"), "getter がフィールドを書き換えてはいけません。");
        }

        [Test]
        public void BaseExpression_NullField_ReturnsEmptyWithoutWritingField()
        {
            _so.OverrideBaseExpressionField(null);

            var baseExpression = _so.BaseExpression;

            Assert.That(baseExpression, Is.Not.Null);
            Assert.That(baseExpression.cachedSnapshot.blendShapes, Is.Empty);
            Assert.That(_so.RawBaseExpressionField, Is.Null, "getter がフィールドへ既定値を書き込んではいけません。");
        }

        [Test]
        public void OnAfterDeserialize_GazeChannelWithOtherId_RestoresDefaultId()
        {
            var serialized = new SerializedObject(_so);
            serialized.FindProperty("_gazeChannels").GetArrayElementAtIndex(0).FindPropertyRelative("id").stringValue = "eye";
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_so.RawGazeChannelsField[0].id, Is.EqualTo("gaze"));
        }

        [Test]
        public void OnAfterDeserialize_DefaultOverlaySuppressed_ClearsSuppress()
        {
            // Default Overlays に Suppress は無い。旧データの suppress=true は読み込み時に落とす
            // （以前は Inspector が行の描画のたびに書き換えていた）。
            _so.DefaultOverlays.Add(new OverlaySlotBindingSerializable { slot = "blink" });
            var serialized = new SerializedObject(_so);
            serialized.FindProperty("_defaultOverlays").GetArrayElementAtIndex(0).FindPropertyRelative("suppress").boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(_so.DefaultOverlays[0].suppress, Is.False);
        }
    }
}
