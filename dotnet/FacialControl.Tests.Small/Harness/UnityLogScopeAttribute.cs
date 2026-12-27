using System;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using UnityEngine;

[assembly: Hidano.FacialControl.Tests.Small.Harness.UnityLogScope]

namespace Hidano.FacialControl.Tests.Small.Harness
{
    /// <summary>
    /// テストごとに <see cref="LogScope"/> を作り直し、テストの後で Unity Test Framework と同じ基準の検査をする
    /// （期待外の Error / Assert / Exception、出なかった期待で失敗）。テストアセンブリ全体に付ける。
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
    public sealed class UnityLogScopeAttribute : Attribute, ITestAction
    {
        private static readonly object Gate = new object();
        private static LogScope _current = new LogScope();

        static UnityLogScopeAttribute()
        {
            UnityEngine.Debug.LogMessageReceived += OnLogMessageReceived;
        }

        /// <summary>いま有効なスコープ。<see cref="UnityEngine.Debug"/> のログはここに入る。</summary>
        public static LogScope Current
        {
            get
            {
                lock (Gate)
                {
                    return _current;
                }
            }
        }

        public ActionTargets Targets => ActionTargets.Test;

        /// <summary>新しいスコープに切り替え、それまでのスコープを返す（ハーネス自身のテスト用）。</summary>
        public static LogScope Replace(LogScope scope)
        {
            if (scope == null)
            {
                throw new ArgumentNullException(nameof(scope));
            }

            lock (Gate)
            {
                var previous = _current;
                _current = scope;
                return previous;
            }
        }

        public void BeforeTest(ITest test)
        {
            Replace(new LogScope());
        }

        public void AfterTest(ITest test)
        {
            var finished = Replace(new LogScope());
            var failure = finished.Verify();
            if (failure != null)
            {
                Assert.Fail(failure);
            }
        }

        private static void OnLogMessageReceived(string message, LogType type)
        {
            Current.AddLog(message, type);
        }
    }
}
