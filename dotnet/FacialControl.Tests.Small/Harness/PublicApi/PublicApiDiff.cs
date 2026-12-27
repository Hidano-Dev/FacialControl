using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Hidano.FacialControl.Tests.Small.Harness.PublicApi
{
    /// <summary>
    /// <see cref="PublicApiSnapshot"/> の一覧どうしを比べ、消えた行と増えた行を返す。
    /// </summary>
    /// <remarks>
    /// メンバー行はそれだけでは何の型のものか分からないので、直前の型の宣言行と組にして比べる
    /// （「<c>型の宣言行 :: メンバー行</c>」）。改行コードの違い（CRLF / LF）と末尾の空行は差分にしない。
    /// </remarks>
    public static class PublicApiDiff
    {
        public sealed class Result
        {
            public Result(IReadOnlyList<string> removed, IReadOnlyList<string> added)
            {
                Removed = removed;
                Added = added;
            }

            /// <summary>期待した一覧にあって、実際の一覧に無い行。</summary>
            public IReadOnlyList<string> Removed { get; }

            /// <summary>実際の一覧にあって、期待した一覧に無い行。</summary>
            public IReadOnlyList<string> Added { get; }

            public bool IsEmpty => Removed.Count == 0 && Added.Count == 0;

            /// <summary>失敗メッセージ用。消えた行に <c>-</c>、増えた行に <c>+</c> を付ける。</summary>
            public string Describe()
            {
                var builder = new StringBuilder();
                foreach (var line in Removed) builder.Append("- ").Append(line).Append('\n');
                foreach (var line in Added) builder.Append("+ ").Append(line).Append('\n');
                return builder.ToString();
            }
        }

        public static Result Compare(string expected, string actual)
        {
            if (expected == null) throw new ArgumentNullException(nameof(expected));
            if (actual == null) throw new ArgumentNullException(nameof(actual));

            var before = Flatten(expected);
            var after = Flatten(actual);
            var removed = before.Except(after, StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal).ToList();
            var added = after.Except(before, StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal).ToList();
            return new Result(removed, added);
        }

        /// <summary>改行を LF にそろえる。比較の前と、ファイルを読んだ直後に使う。</summary>
        public static string NormalizeNewlines(string text)
        {
            return text.Replace("\r\n", "\n").Replace('\r', '\n');
        }

        private static List<string> Flatten(string snapshot)
        {
            var lines = new List<string>();
            string header = null;
            foreach (var raw in NormalizeNewlines(snapshot).Split('\n'))
            {
                if (raw.Length == 0)
                {
                    continue;
                }

                if (raw.StartsWith(PublicApiSnapshot.MemberIndent, StringComparison.Ordinal))
                {
                    var member = raw.Substring(PublicApiSnapshot.MemberIndent.Length);
                    lines.Add((header ?? "(型の宣言なし)") + " :: " + member);
                    continue;
                }

                header = raw;
                lines.Add(header);
            }

            return lines;
        }
    }
}
