using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.Json;
using Hidano.FacialControl.Domain.Models;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.InputSystem.Tests.EditMode.Adapters.Json
{
    /// <summary>
    /// <see cref="AnalogInputBindingJsonLoader"/> のテスト。
    /// 旧版のボーン姿勢ターゲット（"bonepose"、v1 で削除）を含む JSON も、エラーなく読めることを守る。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public class AnalogInputBindingJsonLoaderTests : SizedTestFixture
    {
        [Test]
        public void Load_LegacyBonePoseEntry_SkipsItWithWarningAndKeepsBlendShapeEntries()
        {
            const string json =
                "{\"version\":\"1.0\",\"bindings\":[" +
                "{\"sourceId\":\"ifm\",\"sourceAxis\":0,\"targetKind\":\"bonepose\",\"targetIdentifier\":\"Head\",\"targetAxis\":\"Y\"}," +
                "{\"sourceId\":\"ifm\",\"sourceAxis\":1,\"targetKind\":\"blendshape\",\"targetIdentifier\":\"JawOpen\",\"targetAxis\":\"\"}" +
                "]}";

            LogAssert.Expect(LogType.Warning, new Regex("bindings\\[0\\].*bonepose.*v1 で削除"));
            var profile = AnalogInputBindingJsonLoader.Load(json);

            Assert.AreEqual("1.0", profile.Version);
            Assert.AreEqual(1, profile.Bindings.Length);
            var entry = profile.Bindings.Span[0];
            Assert.AreEqual(AnalogBindingTargetKind.BlendShape, entry.TargetKind);
            Assert.AreEqual("JawOpen", entry.TargetIdentifier);
            Assert.AreEqual(1, entry.SourceAxis);
        }

        [Test]
        public void SaveThenLoad_BlendShapeEntry_RoundTrips()
        {
            var source = new AnalogInputBindingProfile("1.0", new[]
            {
                new AnalogBindingEntry("ifm", 2, AnalogBindingTargetKind.BlendShape, "MouthSmile", AnalogTargetAxis.X),
            });

            var loaded = AnalogInputBindingJsonLoader.Load(AnalogInputBindingJsonLoader.Save(source));

            Assert.AreEqual(1, loaded.Bindings.Length);
            var entry = loaded.Bindings.Span[0];
            Assert.AreEqual(AnalogBindingTargetKind.BlendShape, entry.TargetKind);
            Assert.AreEqual("MouthSmile", entry.TargetIdentifier);
            Assert.AreEqual(2, entry.SourceAxis);
        }
    }
}
