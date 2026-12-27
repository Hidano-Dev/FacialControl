using System.Text.RegularExpressions;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Small.Harness;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hidano.FacialControl.Tests.Small.HarnessTests
{
    /// <summary>
    /// dotnet 側の LogAssert の代わりが Unity Test Framework と同じ厳しさであることを確かめる。
    /// テストの成否そのものはテストの中から観測できないので、テスト後の検査（<see cref="UnityLogScopeAttribute.AfterTest"/>）を
    /// 別のスコープに対して直接呼んで確かめる。
    /// </summary>
    [SmallTest]
    public sealed class UnityLogScopeTests : SizedTestFixture
    {
        private LogScope _outer;
        private UnityLogScopeAttribute _action;

        [SetUp]
        public void SwapScope()
        {
            _outer = UnityLogScopeAttribute.Current;
            _action = new UnityLogScopeAttribute();
            _action.BeforeTest(null);
        }

        [TearDown]
        public void RestoreScope()
        {
            UnityLogScopeAttribute.Replace(_outer);
        }

        [Test]
        public void AfterTest_UnexpectedError_Fails()
        {
            UnityEngine.Debug.LogError("boom");

            var ex = Assert.Throws<AssertionException>(() => _action.AfterTest(null));
            StringAssert.Contains("[Error] boom", ex.Message);
        }

        [Test]
        public void AfterTest_UnexpectedException_Fails()
        {
            UnityEngine.Debug.LogException(new System.InvalidOperationException("bad"));

            var ex = Assert.Throws<AssertionException>(() => _action.AfterTest(null));
            StringAssert.Contains("[Exception] InvalidOperationException: bad", ex.Message);
        }

        [Test]
        public void AfterTest_ExpectNotMet_Fails()
        {
            LogAssert.Expect(LogType.Warning, new Regex("never"));

            var ex = Assert.Throws<AssertionException>(() => _action.AfterTest(null));
            StringAssert.Contains("Expected log did not appear", ex.Message);
        }

        [Test]
        public void AfterTest_ExpectedError_Passes()
        {
            LogAssert.Expect(LogType.Error, "boom");
            UnityEngine.Debug.LogError("boom");

            Assert.DoesNotThrow(() => _action.AfterTest(null));
        }

        [Test]
        public void AfterTest_UnexpectedWarning_Passes()
        {
            UnityEngine.Debug.LogWarning("just a warning");

            Assert.DoesNotThrow(() => _action.AfterTest(null));
        }

        [Test]
        public void AfterTest_IgnoreFailingMessages_PassesOnError()
        {
            LogAssert.ignoreFailingMessages = true;
            UnityEngine.Debug.LogError("boom");

            Assert.DoesNotThrow(() => _action.AfterTest(null));
        }

        [Test]
        public void Expect_WrongType_DoesNotMatch()
        {
            LogAssert.Expect(LogType.Error, "same text");
            UnityEngine.Debug.LogWarning("same text");

            var ex = Assert.Throws<AssertionException>(() => _action.AfterTest(null));
            StringAssert.Contains("Expected log did not appear", ex.Message);
        }

        [Test]
        public void Expect_MatchesInRegistrationOrder()
        {
            LogAssert.Expect(LogType.Warning, "first");
            LogAssert.Expect(LogType.Warning, "second");
            UnityEngine.Debug.LogWarning("second");
            UnityEngine.Debug.LogWarning("first");

            // Unity と同じく、先頭の期待 "first" に合うまで "second" は照合しない。"second" のログは先に出たので取り残される
            var ex = Assert.Throws<AssertionException>(() => _action.AfterTest(null));
            StringAssert.Contains("[Warning] second", ex.Message);
        }

        [Test]
        public void NoUnexpectedReceived_UnexpectedWarning_Fails()
        {
            UnityEngine.Debug.LogWarning("stray");

            var ex = Assert.Throws<AssertionException>(() => LogAssert.NoUnexpectedReceived());
            StringAssert.Contains("[Warning] stray", ex.Message);
        }

        [Test]
        public void NoUnexpectedReceived_AllExpected_Passes()
        {
            LogAssert.Expect(LogType.Warning, new Regex("^str"));
            UnityEngine.Debug.LogWarning("stray");

            Assert.DoesNotThrow(() => LogAssert.NoUnexpectedReceived());
        }

        [Test]
        public void BeforeTest_StartsFreshScope()
        {
            UnityEngine.Debug.LogError("left over");
            _action.BeforeTest(null);

            Assert.DoesNotThrow(() => _action.AfterTest(null));
        }
    }
}
