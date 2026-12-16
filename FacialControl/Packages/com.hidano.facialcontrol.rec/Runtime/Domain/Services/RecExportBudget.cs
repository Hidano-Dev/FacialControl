using System;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// REC の Export（Timeline / AnimationClip への書き出し）が確保する量の見積もりを数え、上限を超えたら止める（HID-583）。
    /// </summary>
    /// <remarks>
    /// Export の各段（カーブの組み立て・付随情報のエンコード）が、確保する前に <see cref="Add"/> で数える。
    /// 上限は既定で <see cref="RecFrameLimits.MaxExportEstimatedBytes"/>。メインスレッド専用。
    /// </remarks>
    public sealed class RecExportBudget
    {
        /// <summary>カーブのキー 1 つの見積もり（Keyframe 28 byte と段差の印、List の伸び代、AnimationCurve への写し）。</summary>
        public const long BytesPerCurveKey = 64;

        /// <summary>カーブを貯める入れ物 1 つ（キーのリスト 2 本と状態）の見積もり。</summary>
        public const long BytesPerCurve = 160;

        /// <summary>入力源・目線・レイヤーの入れ物 1 つ（辞書の項目と状態）の見積もり。</summary>
        public const long BytesPerEntry = 128;

        /// <summary>付随情報のレコードの整数・実数 1 つ（List の伸び代と最終の配列への写し）。</summary>
        public const long BytesPerSideInfoElement = 12;

        public RecExportBudget()
            : this(RecFrameLimits.MaxExportEstimatedBytes)
        {
        }

        /// <param name="limitBytes">上限（テストで小さくする）。</param>
        public RecExportBudget(long limitBytes)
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
        /// <paramref name="count"/> × <paramref name="bytesEach"/> を数える（checked）。上限を超えたら <see cref="RecExportLimitException"/>。
        /// </summary>
        /// <param name="what">何を確保するか（エラーの文言）。</param>
        public void Add(long count, long bytesEach, string what)
        {
            EstimatedBytes = RecFrameLimits.SaturatingAdd(EstimatedBytes, count, bytesEach);
            if (EstimatedBytes > LimitBytes)
            {
                throw new RecExportLimitException(
                    $"Exporting this REC would need about {EstimatedBytes / (1024 * 1024)} MiB ({what}), "
                    + $"which exceeds the limit of {LimitBytes / (1024 * 1024)} MiB. Export a shorter range or fewer sources.");
            }
        }
    }

    /// <summary>REC の Export が確保量の上限（<see cref="RecExportBudget"/>）を超えた。</summary>
    public sealed class RecExportLimitException : InvalidOperationException
    {
        public RecExportLimitException(string message)
            : base(message)
        {
        }
    }
}
