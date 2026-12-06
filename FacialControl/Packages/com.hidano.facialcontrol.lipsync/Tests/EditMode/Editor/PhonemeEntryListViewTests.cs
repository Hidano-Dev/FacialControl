using System.Collections.Generic;
using Hidano.FacialControl.LipSync.Adapters.PhonemeEntries;
using Hidano.FacialControl.LipSync.Editor.Inspector;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.LipSync.Tests.EditMode.Editor
{
    /// <summary>
    /// <see cref="PhonemeEntryListView"/> のテスト。
    /// UI ツリーは「生成できる」smoke のみ。残りは公開 API（AddEntry / ReplaceWithExpressionEntry / MoveEntry / RemoveEntryAt）
    /// が SerializedProperty へ正しく書き込むことを SerializedObject 経由で観測する（UI 非依存）。
    /// </summary>
    [SmallTest]
    public class PhonemeEntryListViewTests : SizedTestFixture
    {
        private PhonemeEntryListViewTestAsset _asset;
        private SerializedObject _serializedObject;
        private SerializedProperty _entriesProperty;

        [SetUp]
        public void SetUp()
        {
            Undo.ClearAll();

            _asset = ScriptableObject.CreateInstance<PhonemeEntryListViewTestAsset>();
            _serializedObject = new SerializedObject(_asset);
            _entriesProperty =
                _serializedObject.FindProperty(nameof(PhonemeEntryListViewTestAsset.Entries));
        }

        [TearDown]
        public void TearDown()
        {
            _serializedObject.Dispose();
            UnityEngine.Object.DestroyImmediate(_asset);
            Undo.ClearAll();
        }

        // ====================================================================
        // smoke: 生成できる
        // ====================================================================

        [Test]
        public void Construct_ArrayProperty_BuildsListViewWithoutThrowing()
        {
            _asset.Entries.Add(new ExpressionPhonemeEntry { PhonemeId = "A" });
            _asset.Entries.Add(new ExpressionPhonemeEntry { PhonemeId = "I", ExpressionId = "mouth_i" });
            _serializedObject.Update();

            PhonemeEntryListView view = null;
            Assert.DoesNotThrow(() => view = CreateView());

            Assert.That(view.Q<ListView>(PhonemeEntryListView.ListViewName), Is.Not.Null);
        }

        [Test]
        public void CreateBoundRowForIndex_NullEntry_DoesNotThrow()
        {
            // 廃止した型（BlendShape / AnimationClip 形式）の音素エントリは型が見つからず null で復元される。
            _asset.Entries.Add(null);
            _serializedObject.Update();
            var view = CreateView();

            Assert.DoesNotThrow(() => view.CreateBoundRowForIndex(0));
        }

        // ====================================================================
        // 公開 API → SerializedProperty 書き込み
        // ====================================================================

        [Test]
        public void AddEntry_Twice_AppendsExpressionPhonemeEntries()
        {
            var view = CreateView();

            view.AddEntry();
            view.AddEntry();

            _serializedObject.Update();
            Assert.That(_entriesProperty.arraySize, Is.EqualTo(2));
            for (int i = 0; i < 2; i++)
            {
                SerializedProperty entry = _entriesProperty.GetArrayElementAtIndex(i);
                Assert.That(entry.managedReferenceValue, Is.InstanceOf<ExpressionPhonemeEntry>());
                Assert.That(
                    entry.managedReferenceFullTypename,
                    Does.Contain(typeof(ExpressionPhonemeEntry).FullName));
                Assert.That(
                    entry.FindPropertyRelative(nameof(PhonemeEntryBase.MaxWeight)).floatValue,
                    Is.EqualTo(100f).Within(1e-6f));
            }
        }

        [Test]
        public void ReplaceWithExpressionEntry_NullEntry_ReplacesWithExpressionPhonemeEntry()
        {
            _asset.Entries.Add(null);
            _asset.Entries.Add(new ExpressionPhonemeEntry { PhonemeId = "I", ExpressionId = "mouth_i" });
            _serializedObject.Update();
            var view = CreateView();

            view.ReplaceWithExpressionEntry(0);

            _serializedObject.Update();
            Assert.That(_entriesProperty.arraySize, Is.EqualTo(2));
            Assert.That(
                _entriesProperty.GetArrayElementAtIndex(0).managedReferenceValue,
                Is.InstanceOf<ExpressionPhonemeEntry>());
            Assert.That(
                _entriesProperty.GetArrayElementAtIndex(0)
                    .FindPropertyRelative(nameof(PhonemeEntryBase.MaxWeight)).floatValue,
                Is.EqualTo(100f).Within(1e-6f));
            Assert.That(GetPhonemeId(1), Is.EqualTo("I"), "他のエントリは変えない。");
        }

        [Test]
        public void ReplaceWithExpressionEntry_IndexOutOfRange_DoesNothing()
        {
            var view = CreateView();
            view.AddEntry();

            Assert.DoesNotThrow(() => view.ReplaceWithExpressionEntry(5));

            _serializedObject.Update();
            Assert.That(_entriesProperty.arraySize, Is.EqualTo(1));
        }

        [Test]
        public void MoveEntry_ReordersSerializedArray()
        {
            var view = CreateView();
            view.AddEntry();
            view.AddEntry();

            _serializedObject.Update();
            SetPhonemeId(0, "A");
            SetPhonemeId(1, "I");
            _serializedObject.ApplyModifiedProperties();

            view.MoveEntry(0, 1);

            _serializedObject.Update();
            Assert.That(GetPhonemeId(0), Is.EqualTo("I"));
            Assert.That(GetPhonemeId(1), Is.EqualTo("A"));
        }

        [Test]
        public void RemoveEntryAt_RemovesElement()
        {
            var view = CreateView();
            view.AddEntry();
            view.AddEntry();

            _serializedObject.Update();
            SetPhonemeId(0, "A");
            SetPhonemeId(1, "I");
            _serializedObject.ApplyModifiedProperties();

            view.RemoveEntryAt(0);

            _serializedObject.Update();
            Assert.That(_entriesProperty.arraySize, Is.EqualTo(1));
            Assert.That(GetPhonemeId(0), Is.EqualTo("I"));
        }

        // ====================================================================
        // ヘルパー
        // ====================================================================

        private PhonemeEntryListView CreateView()
        {
            _serializedObject.Update();
            _entriesProperty =
                _serializedObject.FindProperty(nameof(PhonemeEntryListViewTestAsset.Entries));
            return new PhonemeEntryListView(_entriesProperty);
        }

        private void SetPhonemeId(int index, string phonemeId)
        {
            _entriesProperty.GetArrayElementAtIndex(index)
                .FindPropertyRelative(nameof(PhonemeEntryBase.PhonemeId))
                .stringValue = phonemeId;
        }

        private string GetPhonemeId(int index)
        {
            return _entriesProperty.GetArrayElementAtIndex(index)
                .FindPropertyRelative(nameof(PhonemeEntryBase.PhonemeId))
                .stringValue;
        }

        private sealed class PhonemeEntryListViewTestAsset : ScriptableObject
        {
            [SerializeReference]
            public List<PhonemeEntryBase> Entries = new List<PhonemeEntryBase>();
        }
    }
}
