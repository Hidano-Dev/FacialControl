using System;
using System.Collections.Generic;
using System.Text;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 読み込んだ <c>.fcrec</c> v2 の文字列を持つ表（HID-581）。同じ内容の文字列は 1 つにまとめる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Frame レコードの文字列（スロットの入力源 id）は、再生中（<see cref="RecFrameCursor"/>）に文字列を作らずに引けるよう、
    /// ファイル内の位置ごとに表へ入れる（<see cref="Resolve"/>）。読み込み時の検証で全レコードを 1 回デコードするので、
    /// そのときに全ての位置が入り、再生中は表を引くだけになる（毎フレームのヒープ確保ゼロ）。
    /// </para>
    /// <para>
    /// Session と Layout の文字列は読み込み時に配列へ入れて持つので、位置では引かない。内容でまとめるだけにする（<see cref="Intern"/>）。
    /// </para>
    /// <para>
    /// 表に入れる前に、持ち続ける量（位置の項目・文字列本体・内容の項目）を <see cref="RecReadBudget"/> で数え、上限を超えたら入れずに拒否する。
    /// 1 つの文字列はファイルでは最小 4 byte（長さ）だが、表では数十 byte になるので、ファイルの大きさだけでは抑えられない。
    /// </para>
    /// </remarks>
    public sealed class RecStringTable
    {
        /// <summary>位置の表の項目 1 つ（Dictionary の項目 24 byte とバケット 4 byte、拡張中に古い配列と並ぶ分）。</summary>
        public const long BytesPerOffsetEntry = 48;

        /// <summary>内容の表の項目 1 つ（位置の表と同じ）。</summary>
        public const long BytesPerContentEntry = 48;

        /// <summary>文字列オブジェクト 1 つの固定分（ヘッダ・長さ・終端。本体は 1 文字 2 byte を足す）。</summary>
        public const long BytesPerStringObject = 32;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly Dictionary<int, string> _stringsByOffset = new Dictionary<int, string>();
        private readonly Dictionary<string, string> _stringsByContent = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly RecReadBudget _budget;

        public RecStringTable()
            : this(new RecReadBudget())
        {
        }

        /// <param name="budget">持ち続ける量を数える先（<see cref="RecFrameFormat"/> の読み込み全体で共有する）。</param>
        public RecStringTable(RecReadBudget budget)
        {
            _budget = budget ?? throw new ArgumentNullException(nameof(budget));
        }

        /// <summary>位置で引ける項目の数。</summary>
        public int OffsetCount => _stringsByOffset.Count;

        /// <summary>内容の異なる文字列の数。</summary>
        public int DistinctCount => _stringsByContent.Count;

        /// <summary>
        /// 位置 <paramref name="absoluteOffset"/> の文字列を返す。無ければ <paramref name="utf8"/> から作り（同じ内容があればそれを使い）、位置で引けるようにする。
        /// </summary>
        public string Resolve(int absoluteOffset, ReadOnlySpan<byte> utf8)
        {
            if (_stringsByOffset.TryGetValue(absoluteOffset, out string value))
            {
                return value;
            }

            _budget.Add(1, BytesPerOffsetEntry, "string positions");
            value = Intern(utf8);
            _stringsByOffset.Add(absoluteOffset, value);
            return value;
        }

        /// <summary><paramref name="utf8"/> の文字列を返す。同じ内容の文字列がすでにあればそれを返す（位置では引けるようにしない）。</summary>
        public string Intern(ReadOnlySpan<byte> utf8)
        {
            string decoded;
            try
            {
                decoded = StrictUtf8.GetString(utf8.ToArray());
            }
            catch (DecoderFallbackException ex)
            {
                throw new RecFormatException($"文字列が UTF-8 として不正です: {ex.Message}");
            }

            if (_stringsByContent.TryGetValue(decoded, out string existing))
            {
                return existing;
            }

            _budget.Add(1, BytesPerContentEntry + BytesPerStringObject + (2L * decoded.Length), "strings");
            _stringsByContent.Add(decoded, decoded);
            return decoded;
        }
    }
}
