using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Hidano.FacialControl.Tests.Small.Harness
{
    /// <summary>
    /// 1 テスト分のログを集め、Unity Test Framework（UTF）の LogScope と同じ基準で成否を決める。
    /// </summary>
    /// <remarks>
    /// UTF と同じ規則:
    /// <list type="bullet">
    /// <item>期待（<see cref="UnityEngine.TestTools.LogAssert.Expect(LogType, string)"/>）は登録順に照合する。
    /// 先頭の期待に合うログが見つかるまで、それより後の期待は照合しない。</item>
    /// <item>期待に合わなかった Error / Assert / Exception のログが 1 件でもあれば失敗。</item>
    /// <item>テストの終わりに、合うログが出なかった期待が残っていれば失敗。</item>
    /// <item><see cref="UnityEngine.TestTools.LogAssert.NoUnexpectedReceived"/> は、その時点で期待に合っていない
    /// ログ（Warning / Log を含む）があれば失敗。</item>
    /// </list>
    /// </remarks>
    public sealed class LogScope
    {
        private readonly object _lock = new object();
        private readonly List<LogEntry> _logs = new List<LogEntry>();
        private readonly Queue<LogMatch> _expected = new Queue<LogMatch>();

        /// <summary>Error / Assert / Exception のログで失敗させないか（UTF の <c>LogAssert.ignoreFailingMessages</c>）。</summary>
        public bool IgnoreFailingMessages { get; set; }

        public void AddLog(string message, LogType type)
        {
            lock (_lock)
            {
                _logs.Add(new LogEntry(message, type));
            }
        }

        public void Expect(LogType type, string message)
        {
            lock (_lock)
            {
                _expected.Enqueue(new LogMatch(type, message, null));
            }
        }

        public void Expect(LogType type, Regex message)
        {
            lock (_lock)
            {
                _expected.Enqueue(new LogMatch(type, null, message));
            }
        }

        /// <summary>期待に合っていないログがあれば、その説明を返す。無ければ null。</summary>
        public string FindUnexpected()
        {
            lock (_lock)
            {
                ProcessExpected();
                foreach (var log in _logs)
                {
                    if (!log.IsHandled)
                    {
                        return "Unhandled log message: " + log;
                    }
                }

                return null;
            }
        }

        /// <summary>テストの終わりの検査。失敗なら理由を返す。成功なら null。</summary>
        public string Verify()
        {
            lock (_lock)
            {
                ProcessExpected();
                var failure = new StringBuilder();

                if (!IgnoreFailingMessages)
                {
                    foreach (var log in _logs)
                    {
                        if (!log.IsHandled && IsFailing(log.Type))
                        {
                            failure.AppendLine("Unhandled log message: " + log
                                + ". Use UnityEngine.TestTools.LogAssert.Expect");
                        }
                    }
                }

                foreach (var expected in _expected)
                {
                    failure.AppendLine("Expected log did not appear: " + expected);
                }

                return failure.Length == 0 ? null : failure.ToString().TrimEnd();
            }
        }

        private void ProcessExpected()
        {
            if (_expected.Count == 0)
            {
                return;
            }

            foreach (var log in _logs)
            {
                if (_expected.Count == 0)
                {
                    break;
                }

                if (log.IsHandled)
                {
                    continue;
                }

                if (_expected.Peek().Matches(log))
                {
                    _expected.Dequeue();
                    log.IsHandled = true;
                }
            }
        }

        private static bool IsFailing(LogType type)
        {
            return type == LogType.Error || type == LogType.Assert || type == LogType.Exception;
        }

        private sealed class LogEntry
        {
            public LogEntry(string message, LogType type)
            {
                Message = message;
                Type = type;
            }

            public string Message { get; }

            public LogType Type { get; }

            public bool IsHandled { get; set; }

            public override string ToString() => "[" + Type + "] " + Message;
        }

        private sealed class LogMatch
        {
            private readonly LogType _type;
            private readonly string _message;
            private readonly Regex _regex;

            public LogMatch(LogType type, string message, Regex regex)
            {
                _type = type;
                _message = message;
                _regex = regex;
            }

            public bool Matches(LogEntry log)
            {
                if (log.Type != _type)
                {
                    return false;
                }

                return _regex != null ? _regex.IsMatch(log.Message) : log.Message == _message;
            }

            public override string ToString()
            {
                return "[" + _type + "] " + (_regex != null ? "Regex: " + _regex : _message);
            }
        }
    }
}
