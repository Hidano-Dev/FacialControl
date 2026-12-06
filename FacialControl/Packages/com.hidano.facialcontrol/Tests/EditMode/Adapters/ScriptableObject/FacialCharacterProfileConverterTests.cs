using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Domain.Models;

namespace Hidano.FacialControl.Tests.EditMode.Adapters.ScriptableObjectTests
{
    [TestFixture]
    [SmallTest]
    public class FacialCharacterProfileConverterTests : SizedTestFixture
    {
        [Test]
        public void ToFacialProfile_DuplicateLayerNames_KeepsFirstAndWarns()
        {
            LogAssert.Expect(LogType.Warning, new Regex("重複|duplicate", RegexOptions.IgnoreCase));

            var profile = FacialCharacterProfileConverter.ToFacialProfile(
                "1.0",
                new[]
                {
                    CreateLayer("emotion", 0),
                    CreateLayer("emotion", 1),
                    CreateLayer("eye", 2),
                },
                Array.Empty<ExpressionSerializable>(),
                new List<string>());

            Assert.That(profile.Layers.Length, Is.EqualTo(2));
            Assert.That(profile.Layers.Span[0].Name, Is.EqualTo("emotion"));
            Assert.That(profile.Layers.Span[1].Name, Is.EqualTo("eye"));
        }

        [Test]
        public void ToFacialProfile_SuppressedExpressions_CopiedToDomain()
        {
            var profile = FacialCharacterProfileConverter.ToFacialProfile(
                "1.0",
                new[] { CreateLayer("emotion", 0) },
                new[]
                {
                    new ExpressionSerializable { id = "smile", name = "Smile", layer = "emotion" },
                    new ExpressionSerializable
                    {
                        id = "wink", name = "Wink", layer = "emotion",
                        suppressedExpressions = new List<string> { "smile" },
                    },
                },
                new List<string>());

            Assert.That(profile.Expressions.Span[0].SuppressedExpressionIds.Length, Is.EqualTo(0));
            Assert.That(profile.Expressions.Span[1].Suppresses("smile"), Is.True);
        }

        [Test]
        public void ToFacialProfile_PhonemeOverrides_CopiedToDomainWithoutEmptyEntries()
        {
            var profile = FacialCharacterProfileConverter.ToFacialProfile(
                "1.0",
                new[] { CreateLayer("emotion", 0) },
                new[]
                {
                    new ExpressionSerializable
                    {
                        id = "smile", name = "Smile", layer = "emotion",
                        phonemeOverrides = new List<PhonemeOverrideSerializable>
                        {
                            new PhonemeOverrideSerializable { phoneme = "A", expressionId = "mouth_a_smile" },
                            new PhonemeOverrideSerializable { phoneme = string.Empty, expressionId = "mouth_i_smile" },
                            new PhonemeOverrideSerializable { phoneme = "U", expressionId = "mouth_u_smile" },
                        },
                    },
                },
                new List<string>());

            var overrides = profile.Expressions.Span[0].PhonemeOverrides.Span;
            Assert.That(overrides.Length, Is.EqualTo(2), "音素が空の要素は取り除かれる。");
            Assert.That(overrides[0], Is.EqualTo(new PhonemeOverride("A", "mouth_a_smile")));
            Assert.That(overrides[1], Is.EqualTo(new PhonemeOverride("U", "mouth_u_smile")));
        }

        [Test]
        public void ToFacialProfile_OverlayOverrides_CopiedToDomainWithoutEmptyEntries()
        {
            var profile = FacialCharacterProfileConverter.ToFacialProfile(
                "1.0",
                new[] { CreateLayer("emotion", 0) },
                new[]
                {
                    new ExpressionSerializable
                    {
                        id = "jitome", name = "Jitome", layer = "emotion",
                        overlayOverrides = new List<OverlayOverrideSerializable>
                        {
                            new OverlayOverrideSerializable { overlayExpressionId = "blink", expressionId = "blink_jitome" },
                            new OverlayOverrideSerializable { overlayExpressionId = "smile", expressionId = string.Empty },
                            new OverlayOverrideSerializable { overlayExpressionId = "smile", expressionId = "smile_jitome" },
                        },
                    },
                },
                new List<string>());

            var overrides = profile.Expressions.Span[0].OverlayOverrides.Span;
            Assert.That(overrides.Length, Is.EqualTo(2), "差し替え先が空の要素は取り除かれる。");
            Assert.That(overrides[0], Is.EqualTo(new OverlayOverride("blink", "blink_jitome")));
            Assert.That(overrides[1], Is.EqualTo(new OverlayOverride("smile", "smile_jitome")));
        }

        private static LayerDefinitionSerializable CreateLayer(string name, int priority)
        {
            return new LayerDefinitionSerializable
            {
                name = name,
                priority = priority,
                inputSources = new List<InputSourceDeclarationSerializable>
                {
                    new InputSourceDeclarationSerializable { id = "input" },
                },
            };
        }
    }
}
