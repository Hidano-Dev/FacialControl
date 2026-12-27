using System;
using System.Collections.Generic;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain.Services
{
    /// <summary>
    /// <see cref="ExpressionResolver"/> のテスト。
    /// SnapshotId → BlendShape 値の preallocated 解決の振る舞いを検証する。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class ExpressionResolverTests : SizedTestFixture
    {
        private static ExpressionSnapshot BuildSnapshot(
            string id,
            BlendShapeSnapshot[] blendShapes)
        {
            return new ExpressionSnapshot(
                id: id,
                transitionDuration: 0.25f,
                transitionCurvePreset: TransitionCurvePreset.Linear,
                blendShapes: blendShapes,
                rendererPaths: new[] { "Body" });
        }

        [Test]
        public void TryResolve_KnownId_FillsOutputs()
        {
            var blendShapes = new[]
            {
                new BlendShapeSnapshot("Body", "Smile", 0.5f),
                new BlendShapeSnapshot("Body", "Anger", 0.25f),
            };
            var snapshot = BuildSnapshot("expr-known", blendShapes);

            var dict = new Dictionary<string, ExpressionSnapshot>(StringComparer.Ordinal)
            {
                { "expr-known", snapshot },
            };
            var resolver = new ExpressionResolver(dict);

            var bsBuffer = new float[2];

            bool ok = resolver.TryResolve("expr-known", bsBuffer);

            Assert.IsTrue(ok);
            Assert.AreEqual(0.5f, bsBuffer[0]);
            Assert.AreEqual(0.25f, bsBuffer[1]);
            Assert.AreEqual(1, resolver.SnapshotCount);
        }

        [Test]
        public void TryResolve_UnknownId_ReturnsFalse()
        {
            var snapshot = BuildSnapshot(
                "expr-1",
                new[] { new BlendShapeSnapshot("Body", "Smile", 1f) });

            var dict = new Dictionary<string, ExpressionSnapshot>(StringComparer.Ordinal)
            {
                { "expr-1", snapshot },
            };
            var resolver = new ExpressionResolver(dict);

            var bsBuffer = new float[4];

            bool ok = resolver.TryResolve("expr-unknown", bsBuffer);

            Assert.IsFalse(ok);
            // 出力バッファは未変更（default のまま）
            Assert.AreEqual(0f, bsBuffer[0]);
        }

        [Test]
        public void TryResolve_OutputBufferTooSmall_ReturnsFalse()
        {
            var blendShapes = new[]
            {
                new BlendShapeSnapshot("Body", "A", 0.1f),
                new BlendShapeSnapshot("Body", "B", 0.2f),
                new BlendShapeSnapshot("Body", "C", 0.3f),
            };
            var snapshot = BuildSnapshot("expr-big", blendShapes);
            var dict = new Dictionary<string, ExpressionSnapshot>(StringComparer.Ordinal)
            {
                { "expr-big", snapshot },
            };
            var resolver = new ExpressionResolver(dict);

            var smallBs = new float[2];
            Assert.IsFalse(resolver.TryResolve("expr-big", smallBs));
            // 部分書込みされていないこと（Span への書込み前に false 復帰）
            Assert.AreEqual(0f, smallBs[0]);
            Assert.AreEqual(0f, smallBs[1]);
        }

        [Test]
        public void TryResolve_NullSnapshotId_ReturnsFalse()
        {
            var resolver = new ExpressionResolver(new Dictionary<string, ExpressionSnapshot>());

            bool ok = resolver.TryResolve(null, new float[1]);

            Assert.IsFalse(ok);
        }

        [Test]
        public void Ctor_NullDictionary_BehavesAsEmpty()
        {
            var resolver = new ExpressionResolver(null);

            Assert.AreEqual(0, resolver.SnapshotCount);
            Assert.IsFalse(resolver.TryResolve("any", new float[1]));
        }

        [Test]
        public void TryGetSnapshot_KnownId_ReturnsSnapshot()
        {
            var snapshot = BuildSnapshot(
                "expr-x",
                new[] { new BlendShapeSnapshot("Body", "Smile", 0.75f) });
            var resolver = new ExpressionResolver(new Dictionary<string, ExpressionSnapshot>(StringComparer.Ordinal)
            {
                { "expr-x", snapshot },
            });

            bool ok = resolver.TryGetSnapshot("expr-x", out var resolved);

            Assert.IsTrue(ok);
            Assert.AreEqual("expr-x", resolved.Id);
            Assert.AreEqual(0.25f, resolved.TransitionDuration);
            Assert.AreEqual(1, resolved.BlendShapes.Length);
            Assert.AreEqual(0.75f, resolved.BlendShapes.Span[0].Value);
        }
    }
}
