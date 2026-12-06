using System;
using NUnit.Framework;
using Hidano.FacialControl.Domain.Models;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Domain
{
    /// <summary>
    /// ExpressionTests。
    /// スキーマ (Id / Name / Layer / OverrideMask: LayerOverrideMask / SnapshotId: string) を中心に検証する。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public class ExpressionTests : SizedTestFixture
    {
        // --- 新スキーマ: Ctor_StoresAllFields ---

        [Test]
        public void Ctor_StoresAllFields()
        {
            var expression = new Expression(
                id: "expr-id-001",
                name: "smile",
                layer: "emotion",
                overrideMask: LayerOverrideMask.Bit0 | LayerOverrideMask.Bit2,
                snapshotId: "snap-id-001");

            Assert.AreEqual("expr-id-001", expression.Id);
            Assert.AreEqual("smile", expression.Name);
            Assert.AreEqual("emotion", expression.Layer);
            Assert.AreEqual(LayerOverrideMask.Bit0 | LayerOverrideMask.Bit2, expression.OverrideMask);
            Assert.AreEqual("snap-id-001", expression.SnapshotId);
        }

        // --- 新スキーマ: OverrideMask は None でも Domain 上は許容（zero-mask validation は Adapters/Editor 層で実施） ---

        [Test]
        public void OverrideMask_DefaultsToNone_AllowedByDomain()
        {
            var expression = new Expression(
                id: "expr-id-002",
                name: "neutral",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap-id-002");

            Assert.AreEqual(LayerOverrideMask.None, expression.OverrideMask);
        }

        // --- 新スキーマ: SnapshotId は非空必須 ---

        [Test]
        public void SnapshotId_NonEmpty()
        {
            Assert.Throws<ArgumentException>(() => new Expression(
                id: "expr-id-003",
                name: "broken",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: ""));
        }

        [Test]
        public void SnapshotId_Whitespace_Throws()
        {
            Assert.Throws<ArgumentException>(() => new Expression(
                id: "expr-id-004",
                name: "broken-ws",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "   "));
        }

        [Test]
        public void SnapshotId_Null_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => new Expression(
                id: "expr-id-005",
                name: "broken-null",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: null));
        }

        // --- 新スキーマ: 既存 Id/Name/Layer バリデーションも維持 ---

        [Test]
        public void Ctor_NullId_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => new Expression(
                id: null,
                name: "smile",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap"));
        }

        [Test]
        public void Ctor_EmptyId_ThrowsArgumentException()
        {
            Assert.Throws<ArgumentException>(() => new Expression(
                id: "",
                name: "smile",
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap"));
        }

        [Test]
        public void Ctor_NullName_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => new Expression(
                id: "expr-id-x",
                name: null,
                layer: "emotion",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap"));
        }

        [Test]
        public void Ctor_EmptyLayer_ThrowsArgumentException()
        {
            Assert.Throws<ArgumentException>(() => new Expression(
                id: "expr-id-x",
                name: "smile",
                layer: "",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap"));
        }

        // --- Refactor: ToString() フォーマット ---

        [Test]
        public void ToString_ReturnsIdNameLayerFormat()
        {
            var expression = new Expression(
                id: "expr-007",
                name: "wink",
                layer: "eye",
                overrideMask: LayerOverrideMask.None,
                snapshotId: "snap-007");

            Assert.AreEqual("expr-007:wink@eye", expression.ToString());
        }

        // --- 新スキーマ: 多 bit OverrideMask の保持 ---

        [Test]
        public void OverrideMask_MultipleBits_Preserved()
        {
            var mask = LayerOverrideMask.Bit0 | LayerOverrideMask.Bit3 | LayerOverrideMask.Bit7;
            var expression = new Expression(
                id: "expr-008",
                name: "complex",
                layer: "emotion",
                overrideMask: mask,
                snapshotId: "snap-008");

            Assert.AreEqual(mask, expression.OverrideMask);
            Assert.IsTrue((expression.OverrideMask & LayerOverrideMask.Bit0) != 0);
            Assert.IsTrue((expression.OverrideMask & LayerOverrideMask.Bit3) != 0);
            Assert.IsTrue((expression.OverrideMask & LayerOverrideMask.Bit7) != 0);
        }

        // --- 抑止リスト (HID-531) ---

        [Test]
        public void Ctor_SuppressedIds_DropsBlankAndDuplicateEntries()
        {
            var expression = new Expression(
                "wink", "wink", "overlay", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("eye", 1f) },
                suppressedExpressionIds: new[] { "blink", "", null, " ", "blink", "smile" });

            CollectionAssert.AreEqual(new[] { "blink", "smile" }, expression.SuppressedExpressionIds.ToArray());
            Assert.IsTrue(expression.Suppresses("blink"));
            Assert.IsFalse(expression.Suppresses("angry"));
            Assert.IsFalse(expression.Suppresses(null));
        }

        [Test]
        public void Ctor_SuppressedIdsOmitted_IsEmpty()
        {
            var expression = new Expression(
                "smile", "smile", "emotion", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("smile", 1f) });

            Assert.AreEqual(0, expression.SuppressedExpressionIds.Length);
        }

        [Test]
        public void Ctor_SuppressedIds_CallerArrayChangeDoesNotLeak()
        {
            var ids = new[] { "blink" };
            var expression = new Expression(
                "wink", "wink", "overlay", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("eye", 1f) },
                suppressedExpressionIds: ids);

            ids[0] = "smile";

            Assert.IsTrue(expression.Suppresses("blink"), "防御コピーされている");
        }

        // --- 音素 Override 表 (HID-533) ---

        [Test]
        public void Ctor_PhonemeOverrides_DropsBlankEntriesAndKeepsFirstOfDuplicatePhoneme()
        {
            var expression = new Expression(
                "smile", "smile", "emotion", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("smile", 1f) },
                phonemeOverrides: new[]
                {
                    new PhonemeOverride("A", "mouth_a_smile"),
                    new PhonemeOverride("", "mouth_x"),
                    new PhonemeOverride("I", ""),
                    new PhonemeOverride(null, null),
                    new PhonemeOverride("a", "mouth_a_other"),
                    new PhonemeOverride("O", "mouth_o_smile"),
                });

            CollectionAssert.AreEqual(
                new[] { new PhonemeOverride("A", "mouth_a_smile"), new PhonemeOverride("O", "mouth_o_smile") },
                expression.PhonemeOverrides.ToArray());
        }

        [Test]
        public void TryGetPhonemeOverride_IgnoresPhonemeCase()
        {
            var expression = new Expression(
                "smile", "smile", "emotion", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("smile", 1f) },
                phonemeOverrides: new[] { new PhonemeOverride("A", "mouth_a_smile") });

            Assert.IsTrue(expression.TryGetPhonemeOverride("a", out string upperHit));
            Assert.AreEqual("mouth_a_smile", upperHit);
            Assert.IsTrue(expression.TryGetPhonemeOverride("A", out _));
            Assert.IsFalse(expression.TryGetPhonemeOverride("I", out string miss));
            Assert.IsNull(miss);
            Assert.IsFalse(expression.TryGetPhonemeOverride(null, out _));
        }

        [Test]
        public void Ctor_PhonemeOverridesOmitted_IsEmpty()
        {
            var expression = new Expression("smile", "smile", "emotion", LayerOverrideMask.None, "smile");

            Assert.AreEqual(0, expression.PhonemeOverrides.Length);
        }

        [Test]
        public void Ctor_PhonemeOverrides_CallerArrayChangeDoesNotLeak()
        {
            var overrides = new[] { new PhonemeOverride("A", "mouth_a_smile") };
            var expression = new Expression(
                "smile", "smile", "emotion", LayerOverrideMask.None, "smile",
                phonemeOverrides: overrides);

            overrides[0] = new PhonemeOverride("A", "changed");

            Assert.IsTrue(expression.TryGetPhonemeOverride("A", out string id));
            Assert.AreEqual("mouth_a_smile", id, "防御コピーされている");
        }

        // --- Overlay の差し替え表 (HID-544) ---

        [Test]
        public void Ctor_OverlayOverrides_DropsBlankEntriesAndKeepsFirstOfDuplicateOverlay()
        {
            var expression = new Expression(
                "jitome", "jitome", "emotion", 0.1f, TransitionCurve.Linear,
                new[] { new BlendShapeMapping("eye", 0.5f) },
                overlayOverrides: new[]
                {
                    new OverlayOverride("blink", "blink_jitome"),
                    new OverlayOverride("", "x"),
                    new OverlayOverride("smile", ""),
                    new OverlayOverride(null, null),
                    new OverlayOverride("blink", "blink_other"),
                    new OverlayOverride("smile", "smile_jitome"),
                });

            CollectionAssert.AreEqual(
                new[] { new OverlayOverride("blink", "blink_jitome"), new OverlayOverride("smile", "smile_jitome") },
                expression.OverlayOverrides.ToArray());
        }

        [Test]
        public void TryGetOverlayOverride_MatchesOverlayExpressionIdOrdinal()
        {
            var expression = new Expression(
                "jitome", "jitome", "emotion", LayerOverrideMask.None, "jitome",
                overlayOverrides: new[] { new OverlayOverride("blink", "blink_jitome") });

            Assert.IsTrue(expression.TryGetOverlayOverride("blink", out string hit));
            Assert.AreEqual("blink_jitome", hit);
            Assert.IsFalse(expression.TryGetOverlayOverride("Blink", out string miss), "Expression id は大文字小文字を区別する");
            Assert.IsNull(miss);
            Assert.IsFalse(expression.TryGetOverlayOverride(null, out _));
        }

        [Test]
        public void Ctor_OverlayOverridesOmitted_IsEmpty()
        {
            var expression = new Expression("smile", "smile", "emotion", LayerOverrideMask.None, "smile");

            Assert.AreEqual(0, expression.OverlayOverrides.Length);
        }

        [Test]
        public void Ctor_OverlayOverrides_CallerArrayChangeDoesNotLeak()
        {
            var overrides = new[] { new OverlayOverride("blink", "blink_jitome") };
            var expression = new Expression(
                "jitome", "jitome", "emotion", LayerOverrideMask.None, "jitome",
                overlayOverrides: overrides);

            overrides[0] = new OverlayOverride("blink", "changed");

            Assert.IsTrue(expression.TryGetOverlayOverride("blink", out string id));
            Assert.AreEqual("blink_jitome", id, "防御コピーされている");
        }
    }
}
