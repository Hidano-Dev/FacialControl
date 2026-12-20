using System.Collections.Generic;
using Hidano.FacialControl.Adapters;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.EditMode.Adapters
{
    [TestFixture]
    [SmallTest]
    public sealed class UnityObjectIdTests : SizedTestFixture
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }

            _created.Clear();
        }

        [Test]
        public void Of_Null_ReturnsNone()
        {
            Assert.That(UnityObjectId.Of(null), Is.EqualTo(UnityObjectId.None));
        }

        [Test]
        public void Of_LiveObject_ReturnsValueOtherThanNone()
        {
            GameObject gameObject = Create("a");

            Assert.That(UnityObjectId.Of(gameObject), Is.Not.EqualTo(UnityObjectId.None));
        }

        [Test]
        public void Of_SameObject_ReturnsSameValue()
        {
            GameObject gameObject = Create("a");

            Assert.That(UnityObjectId.Of(gameObject), Is.EqualTo(UnityObjectId.Of(gameObject)));
        }

        [Test]
        public void Of_DifferentObjects_ReturnsDifferentValues()
        {
            GameObject first = Create("a");
            GameObject second = Create("b");

            Assert.That(UnityObjectId.Of(first), Is.Not.EqualTo(UnityObjectId.Of(second)));
        }

        [Test]
        public void Of_GameObjectAndItsComponent_ReturnsDifferentValues()
        {
            GameObject gameObject = Create("a");

            Assert.That(UnityObjectId.Of(gameObject), Is.Not.EqualTo(UnityObjectId.Of(gameObject.transform)));
        }

        [Test]
        public void Of_ManyObjects_ReturnsDistinctValues()
        {
            var seen = new HashSet<long>();
            for (int i = 0; i < 64; i++)
            {
                seen.Add(UnityObjectId.Of(Create("object " + i)));
            }

            Assert.That(seen, Has.Count.EqualTo(64));
        }

        [Test]
        public void Of_DestroyedObject_ReturnsValueFromBeforeDestroy()
        {
            GameObject gameObject = Create("a");
            long before = UnityObjectId.Of(gameObject);

            Object.DestroyImmediate(gameObject);

            Assert.That(UnityObjectId.Of(gameObject), Is.EqualTo(before));
        }

        private GameObject Create(string name)
        {
            var gameObject = new GameObject(name);
            _created.Add(gameObject);
            return gameObject;
        }
    }
}
