using System;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 の読み込み（<see cref="RecFrameFormat.TryRead(ReadOnlySpan{byte}, out Hidano.FacialControl.Rec.Domain.Models.RecFrameRecording, out string)"/>）
    /// が読み終えた後も持ち続ける量の見積もりを数え、上限を超えたら止める（HID-581）。
    /// </summary>
    /// <remarks>
    /// 数えるのは、ファイルの大きさに比例はするが 1 byte あたりのメモリが大きいもの: レコードの一覧・Layout のレコード・
    /// Session の配列・文字列の表（<see cref="RecStringTable"/>）。どれも確保する前（表に入れる前）に <see cref="Add"/> で数える。
    /// ファイルの写し（ファイルと同じ大きさ）は数えない。上限は既定で <see cref="RecFrameLimits.MaxReadRetainedBytes"/>。
    /// Layout が変わるたびに作り直す配列（復元の状態を広げる分と、再生のフレーム 1 組）も、作り直す前に同じ合計へ数える
    /// （持ち続けはしないが、寸法が交互に変わる Layout を並べると確保の累計がファイルの大きさと釣り合わなくなるため）。
    /// </remarks>
    public sealed class RecReadBudget
    {
        public RecReadBudget()
            : this(RecFrameLimits.MaxReadRetainedBytes)
        {
        }

        /// <param name="limitBytes">上限（テストやメモリの少ない環境で小さくする）。</param>
        public RecReadBudget(long limitBytes)
        {
            if (limitBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(limitBytes));
            }

            LimitBytes = limitBytes;
        }

        /// <summary>上限（バイト）。</summary>
        public long LimitBytes { get; }

        /// <summary>今までに数えた見積もり（バイト）。</summary>
        public long EstimatedBytes { get; private set; }

        /// <summary>
        /// <paramref name="count"/> × <paramref name="bytesEach"/> を数える（checked）。上限を超えたら <see cref="RecFormatException"/>。
        /// </summary>
        /// <param name="what">何を持つか（エラーの文言）。</param>
        public void Add(long count, long bytesEach, string what)
        {
            EstimatedBytes = RecFrameLimits.SaturatingAdd(EstimatedBytes, count, bytesEach);
            if (EstimatedBytes > LimitBytes)
            {
                throw new RecFormatException(
                    $"Reading this REC would keep about {EstimatedBytes / (1024 * 1024)} MiB in memory ({what}), "
                    + $"which exceeds the limit of {LimitBytes / (1024 * 1024)} MiB.");
            }
        }
    }
}
