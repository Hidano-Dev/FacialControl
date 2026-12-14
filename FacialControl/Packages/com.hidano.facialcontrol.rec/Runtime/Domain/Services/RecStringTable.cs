using System;
using System.Collections.Generic;
using System.Text;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// 読み込んだ <c>.fcrec</c> v2 の文字列を、ファイル内の位置ごとに 1 回だけ作って持つ表（HID-581）。
    /// </summary>
    /// <remarks>
    /// 読み込み時の検証で全レコードを 1 回デコードするので、そのときに全ての文字列がここに入る。
    /// 再生中（<see cref="RecFrameCursor"/>）は表を引くだけで、文字列を作らない（毎フレームのヒープ確保ゼロ）。
    /// </remarks>
    public sealed class RecStringTable
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly Dictionary<int, string> _stringsByOffset = new Dictionary<int, string>();

        /// <summary>位置 <paramref name="absoluteOffset"/> の文字列を返す。無ければ <paramref name="utf8"/> から作って持つ。</summary>
        public string Resolve(int absoluteOffset, ReadOnlySpan<byte> utf8)
        {
            if (_stringsByOffset.TryGetValue(absoluteOffset, out string value))
            {
                return value;
            }

            try
            {
                value = StrictUtf8.GetString(utf8.ToArray());
            }
            catch (DecoderFallbackException ex)
            {
                throw new RecFormatException($"文字列が UTF-8 として不正です: {ex.Message}");
            }

            _stringsByOffset.Add(absoluteOffset, value);
            return value;
        }
    }
}
