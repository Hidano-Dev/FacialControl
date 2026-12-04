using System.Collections.Generic;
using Hidano.FacialControl.Editor.Inspector;
using NUnit.Framework;
using UnityEngine.UIElements;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.EditMode.Editor.Inspector
{
    /// <summary>
    /// Expression List の折りたたみ (HID-534): Alt 付きの開閉で中の Foldout をまとめて開閉する処理と、
    /// LayerMask と同じ見せ方の「抑止する表情」の表示文字列。
    /// </summary>
    [TestFixture]
    [SmallTest]
    public sealed class ExpressionRowFoldoutTests : SizedTestFixture
    {
        [Test]
        public void SetFoldoutTreeOpen_Open_OpensAllNestedFoldoutsButNotRoot()
        {
            var root = new Foldout { value = false };
            var child = new Foldout { value = false };
            var grandChild = new Foldout { value = false };
            child.Add(grandChild);
            root.Add(child);

            FacialCharacterProfileSOInspector.SetFoldoutTreeOpen(root, true);

            Assert.That(child.value, Is.True);
            Assert.That(grandChild.value, Is.True);
            Assert.That(root.value, Is.False, "root 自身の開閉はユーザー操作に任せる");
        }

        [Test]
        public void SetFoldoutTreeOpen_Close_ClosesAllNestedFoldouts()
        {
            var root = new VisualElement();
            var a = new Foldout { value = true };
            var b = new Foldout { value = true };
            a.Add(b);
            root.Add(a);

            FacialCharacterProfileSOInspector.SetFoldoutTreeOpen(root, false);

            Assert.That(a.value, Is.False);
            Assert.That(b.value, Is.False);
        }

        [Test]
        public void FormatMaskSummary_NoneSelected_ReturnsNothing()
        {
            Assert.That(FacialCharacterProfileSOInspector.FormatMaskSummary(new List<string>(), 3), Is.EqualTo("Nothing"));
        }

        [Test]
        public void FormatMaskSummary_AllSelected_ReturnsEverything()
        {
            Assert.That(FacialCharacterProfileSOInspector.FormatMaskSummary(new[] { "a", "b" }, 2), Is.EqualTo("Everything"));
        }

        [Test]
        public void FormatMaskSummary_SomeSelected_JoinsNames()
        {
            Assert.That(FacialCharacterProfileSOInspector.FormatMaskSummary(new[] { "Blink", "Smile" }, 5), Is.EqualTo("Blink, Smile"));
        }
    }
}
