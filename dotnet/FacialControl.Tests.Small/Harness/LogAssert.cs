using System.Text.RegularExpressions;
using Hidano.FacialControl.Tests.Small.Harness;
using NUnit.Framework;

namespace UnityEngine.TestTools
{
    /// <summary>
    /// Unity Test Framework の <c>UnityEngine.TestTools.LogAssert</c> の代わり（dotnet ビルド専用）。
    /// 判定は <see cref="LogScope"/>、テストごとの切り替えは <see cref="UnityLogScopeAttribute"/> が行う。
    /// </summary>
    public static class LogAssert
    {
        /// <summary>Error / Assert / Exception のログでテストを失敗させないか。テストごとに false へ戻る。</summary>
        public static bool ignoreFailingMessages
        {
            get => UnityLogScopeAttribute.Current.IgnoreFailingMessages;
            set => UnityLogScopeAttribute.Current.IgnoreFailingMessages = value;
        }

        public static void Expect(LogType type, string message)
        {
            UnityLogScopeAttribute.Current.Expect(type, message);
        }

        public static void Expect(LogType type, Regex message)
        {
            UnityLogScopeAttribute.Current.Expect(type, message);
        }

        public static void NoUnexpectedReceived()
        {
            var unexpected = UnityLogScopeAttribute.Current.FindUnexpected();
            if (unexpected != null)
            {
                Assert.Fail(unexpected);
            }
        }
    }
}
