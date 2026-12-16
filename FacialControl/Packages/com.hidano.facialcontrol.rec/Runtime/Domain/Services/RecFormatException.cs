using System;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary><c>.fcrec</c> v2 の内容が不正なときの例外（HID-581）。読み込みの中で捕まえてエラーの文言にする。</summary>
    public sealed class RecFormatException : Exception
    {
        public RecFormatException(string message)
            : base(message)
        {
        }
    }
}
