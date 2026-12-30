using System;

namespace Hidano.FacialControl.Rec.Domain.Services
{
    /// <summary>
    /// <c>.fcrec</c> v2 の読み込み（<see cref="RecFrameFormat.TryRead"/>）と、その展開（再生のカーソル・Timeline への Export）の
    /// 確保量と処理量の上限を 1 か所にまとめたもの（HID-581 / HID-583）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 細工したファイルから、宣言された数で大きな配列を確保させたり、終わらない展開をさせたりしないための上限。
    /// 守り方は次の 5 種類で、各上限の根拠はそれぞれの定数に書く。
    /// </para>
    /// <list type="number">
    /// <item>
    /// 宣言された数 × 1 要素の最小のバイト数が、そのレコードの残りの本体に収まるか（<see cref="RequireFitsPayload"/>）。
    /// 本体が 1 要素につき最低 1 byte を持つので、確保はファイルの大きさに比例する（宣言だけで大きくできない）。
    /// </item>
    /// <item>
    /// 1 つのレコードを読むのに確保する量の見積もり（checked）が上限以下か（<see cref="AddEstimatedBytes"/>。Session・Layout）。
    /// 本体の長さだけでは防げない掛け算（スロット × BlendShape など）を見積もりで抑える。
    /// </item>
    /// <item>
    /// 先頭から展開したときの処理量（フレームごとの要素数の合計。checked）が <see cref="MaxTotalFrameElements"/> 以下か。
    /// 書かれなかったフレームも 1 つずつ展開されるので、ファイルの大きさと比例しない。
    /// </item>
    /// <item>
    /// Export が実際に確保する量（カーブのキー・付随情報のレコード・和集合のレイアウト）の見積もりが
    /// <see cref="MaxExportEstimatedBytes"/> 以下か（<see cref="RecExportBudget"/>）。Export は変化のあったフレームだけを積む。
    /// </item>
    /// <item>
    /// 読み込みが読み終えた後も持ち続ける量（レコードの一覧・Layout・Session・文字列の表）の見積もりが
    /// <see cref="MaxReadRetainedBytes"/> 以下か（<see cref="RecReadBudget"/>）。1 の検査はレコードごとなので、
    /// ファイル 1 byte あたりのメモリが大きいものを読み込み全体で合計して抑える。同じ内容の文字列は 1 つにまとめる。
    /// </item>
    /// </list>
    /// </remarks>
    public static class RecFrameLimits
    {
        /// <summary>
        /// 1 本の録画のフレーム数の上限（24 時間を 120 fps で録った長さ = 10,368,000 フレーム）。
        /// </summary>
        /// <remarks>
        /// 変化の無いフレームは書かないので、Footer のフレーム数やフレーム番号の飛びはファイルの大きさと比例しない。
        /// 読む側（カーソル・Export・長さの集計）はフレームを 1 つずつ進めるため、上限が無いと数百 byte のファイルで
        /// 事実上終わらない処理を起こせる。配信や収録の 1 テイクとして十分に長く、展開しても実用の時間で終わる値にする。
        /// </remarks>
        public const long MaxFrameCount = 24L * 60 * 60 * 120;

        /// <summary>
        /// 録画の長さ（開始オフセット + 全フレームの dt の和、Footer の長さ）の上限（48 時間）。
        /// </summary>
        /// <remarks>
        /// 長さは Timeline の Clip の長さになり、Bake などは長さ × サンプリングレートの回数だけ回る。
        /// dt は 1 フレームごとに float で書かれるので、上限が無いと数フレームで天文学的な長さを作れる。
        /// 1 テイクの上限（24 時間）と、Timeline 上の開始位置（開始オフセット）の余裕 24 時間を足した値にする。
        /// 最大のフレーム数を 60 fps で録った長さ（48 時間）とも一致する。
        /// </remarks>
        public const double MaxDurationSeconds = 48d * 60 * 60;

        /// <summary>
        /// 書き出し（Timeline / AnimationClip）できる録画の長さ（開始オフセット + 全フレームの dt の和。Timeline 上の長さ）の上限（6 時間。HID-414）。
        /// </summary>
        /// <remarks>
        /// 収録はこの長さに達する前にテイクを閉じて次のテイクへ切り替える（<see cref="TakeRolloverMarginSeconds"/>）ので、
        /// 上限を超える REC は新しく作られない。書き出しの入口の検査（<see cref="RequireExportableDuration"/>）は、
        /// それより前の REC や壊れた Footer を持つ REC を書き出そうとしたときの安全弁。
        /// 読み込み（<see cref="MaxDurationSeconds"/>）は再生のためにこれより長い REC も受け付ける。
        /// </remarks>
        public const double MaxTakeDurationSeconds = 6d * 60 * 60;

        /// <summary>
        /// 収録が 1 テイクを閉じる時点の、<see cref="MaxTakeDurationSeconds"/> までの余裕（1 秒）。
        /// </summary>
        /// <remarks>
        /// テイクの切り替えはフレームの境界で行うので、閉じるまでにもう 1 フレーム分だけ長さが伸びる。
        /// 1 フレームの dt（Unity の <c>Time.maximumDeltaTime</c> の既定は 1/3 秒）がこの余裕に収まる限り、閉じたテイクは書き出しの上限を超えない。
        /// </remarks>
        public const double TakeRolloverMarginSeconds = 1d;

        /// <summary>収録がテイクを閉じる長さ（開始オフセットを含む）の最大値（<see cref="MaxTakeDurationSeconds"/> − <see cref="TakeRolloverMarginSeconds"/>）。</summary>
        public const double MaxTakeRolloverSeconds = MaxTakeDurationSeconds - TakeRolloverMarginSeconds;

        /// <summary>
        /// 書き出しで評価する時刻の数の上限（6 時間を 60 fps で評価した数 = 1,296,000。HID-414）。
        /// </summary>
        /// <remarks>
        /// 数えるのは評価するすべての時刻（等間隔のフレームと、値が跳び得る時刻とその直前の時刻）。
        /// 評価の回数は長さ × 書き出しのフレームレートなので、長さだけでなくフレームレートを上げても増える。
        /// 1 回の評価は全チャネルの合成なので、上限が無いと Editor が固まるか OOM になる。
        /// </remarks>
        public const long MaxExportSampleCount = 6L * 60 * 60 * 60;

        /// <summary>スロット × BlendShape、スロット × Expression、状態入力源 × Expression の配列 1 本の要素数の上限（2^24）。</summary>
        /// <remarks>
        /// 実用の構成（10 レイヤー × 8 入力源 × 2,000 BlendShape × 512 表情）は配列 1 本あたり 16 万要素なので、桁違いの余裕がある。
        /// </remarks>
        public const long MaxLayoutArrayElements = 1L << 24;

        /// <summary>1 つの Layout を読むのに確保する配列の推定バイト数の上限（256 MiB）。</summary>
        /// <remarks>
        /// 実用の構成（上と同じ）は見積もり 4 MiB 程度。細工したファイルで Editor / 実行プロセスを OOM にさせない値にする。
        /// 見積もりは、復元の状態（<see cref="RecFrameState"/>）と再生のフレーム（SourceOutputFrame）が同じ大きさを持つので 2 倍で数え、
        /// Layout のレコード自身（Expression id・目線の配列）も含める。
        /// </remarks>
        public const long MaxLayoutEstimatedBytes = 256L * 1024 * 1024;

        /// <summary>Session を読むのに確保する配列・オブジェクトの推定バイト数の上限（256 MiB）。</summary>
        /// <remarks>
        /// 実用の Session（数千の BlendShape 名・数百の Expression・数十のレイヤーと目線）は 1 MiB に満たない。Layout と同じ値にする。
        /// </remarks>
        public const long MaxSessionEstimatedBytes = 256L * 1024 * 1024;

        /// <summary>
        /// 読み込んだ録画を先頭から展開するときの総量（各フレームの 1 フレームあたりの要素数の合計。<see cref="RecFrameFormat.FrameElementCount(Hidano.FacialControl.Rec.Domain.Models.RecFrameLayout, int)"/>）
        /// の上限（2^36）。
        /// </summary>
        /// <remarks>
        /// 再生・書き出しは、書かれなかったフレームも 1 つずつ進める。寸法とフレーム数をそれぞれ制限しても、
        /// 掛け合わせると約 1.36 兆回（65,535 レイヤー × 最大フレーム数）になるので、積も制限する。
        /// 1 フレームの要素数は Layout の寸法・そのフレームの状態入力源 × (Expression + 1)・Export が毎フレーム書く
        /// Session のレイヤーの参加（32 レイヤーで 1 要素）を含む（状態入力源の数は Frame レコードで変わるので、Frame レコードごとに数え直し、
        /// 書かれなかったフレームは直前の数で数える）。
        /// 2^36（約 687 億）は、最大の長さ（24 時間 × 120 fps）で 1 フレーム約 6,600 要素（例: 3 レイヤー × 4 入力源 × 500 BlendShape と
        /// 40 表情で約 6,540 要素）、1 時間 × 60 fps なら約 31 万要素まで読める。
        /// 上限ちょうどの展開でも単純な書き込みの繰り返しで、デスクトップで数分程度に収まる。
        /// </remarks>
        public const long MaxTotalFrameElements = 1L << 36;

        /// <summary>
        /// Timeline への Export が確保する量（カーブのキー・カーブの入れ物・付随情報のレコード・和集合のレイアウト・再生用のフレーム）の
        /// 見積もりの上限（1 GiB）。
        /// </summary>
        /// <remarks>
        /// Export は値が変わったフレームにだけキーを置くので、キーの数はファイルに書かれた変化の数に比例する。ただし 1 byte の変化
        /// （ContributeMask の 1 bit 等）が 1 キー（数十 byte）になるので、ファイルの大きさとは桁で比例しない。
        /// 実用の最大級（1 時間 × 60 fps で 52 BlendShape の顔のキャプチャが毎フレーム変わり、目線も毎フレーム変わる）は
        /// 約 1,200 万キー（約 750 MiB の見積もり）で収まる。それを超える Export は Timeline のアセット自体が扱えない大きさになる。
        /// </remarks>
        public const long MaxExportEstimatedBytes = 1L << 30;

        /// <summary>
        /// 読み込みが読み終えた後も持ち続ける量（レコードの一覧・Layout のレコード・Session の配列・文字列の表）の見積もりの上限（1 GiB）。
        /// ファイルの写し（ファイルと同じ大きさ）は含めない（<see cref="RecReadBudget"/>）。
        /// </summary>
        /// <remarks>
        /// これらはファイルの大きさに比例するが、1 byte あたりのメモリが大きい（長さ 4 byte の空の文字列 1 つが、文字列の表では数十 byte に、
        /// 十数 byte の Frame レコード 1 つが、レコードの一覧では 64 byte になる）。1 レコード・1 要素ごとの検査（上の 1 と 2）だけでは、
        /// 数十 MiB のファイルから数 GiB を持たせられるので、読み込み全体で合計して抑える。
        /// 実用の最大級（24 時間 × 120 fps の全フレームを書いた録画のレコードの一覧で約 660 MiB、入力源 id は数十種類）でも収まる。
        /// 1 時間 × 60 fps の録画なら 20 MiB 程度。
        /// </remarks>
        public const long MaxReadRetainedBytes = 1L << 30;

        /// <summary>
        /// 宣言された数 <paramref name="count"/> × 1 要素の最小のバイト数 <paramref name="minimumBytesEach"/> が、
        /// 残りの本体 <paramref name="remaining"/> に収まらなければ <see cref="RecFormatException"/>（確保の前に呼ぶ）。
        /// </summary>
        /// <param name="what">要素の名前（エラーの文言。例: "gaze entries"）。</param>
        /// <param name="record">レコードの名前（エラーの文言。例: "layout"）。</param>
        public static void RequireFitsPayload(long count, int minimumBytesEach, int remaining, string what, string record)
        {
            if (count < 0 || count * (long)minimumBytesEach > remaining)
            {
                throw new RecFormatException(
                    $"{count} {what} do not fit the {record} record ({remaining} bytes left, at least {minimumBytesEach} bytes each).");
            }
        }

        /// <summary>
        /// 確保の見積もり <paramref name="estimatedBytes"/> に <paramref name="count"/> × <paramref name="bytesEach"/> を足し（checked。
        /// 溢れたら <see cref="long.MaxValue"/>）、<paramref name="limit"/> を超えれば <see cref="RecFormatException"/>。
        /// </summary>
        /// <param name="record">レコードの名前（エラーの文言）。</param>
        public static void AddEstimatedBytes(ref long estimatedBytes, long count, long bytesEach, long limit, string record)
        {
            estimatedBytes = SaturatingAdd(estimatedBytes, count, bytesEach);
            if (estimatedBytes > limit)
            {
                throw new RecFormatException(
                    $"The {record} record would need about {estimatedBytes / (1024 * 1024)} MiB to read (limit {limit / (1024 * 1024)} MiB).");
            }
        }

        /// <summary><paramref name="total"/> + <paramref name="count"/> × <paramref name="each"/>（checked。溢れたら <see cref="long.MaxValue"/>）。</summary>
        public static long SaturatingAdd(long total, long count, long each)
        {
            try
            {
                checked
                {
                    return total + (count * each);
                }
            }
            catch (OverflowException)
            {
                return long.MaxValue;
            }
        }

        /// <summary>
        /// 書き出す長さ <paramref name="durationSeconds"/>（秒）が <see cref="MaxTakeDurationSeconds"/> 以下でなければ（非有限を含む）
        /// <see cref="RecExportLimitException"/>（HID-414）。確保・評価の前に呼ぶ。
        /// </summary>
        /// <param name="what">何の長さか（エラーの文言。例: "The REC"）。</param>
        public static void RequireExportableDuration(double durationSeconds, string what)
        {
            if (double.IsNaN(durationSeconds) || durationSeconds > MaxTakeDurationSeconds)
            {
                throw new RecExportLimitException(
                    $"{what} is {FormatSeconds(durationSeconds)} long, which exceeds the export limit of "
                    + $"{FormatSeconds(MaxTakeDurationSeconds)} ({MaxTakeDurationSeconds} seconds). Export a shorter recording.");
            }
        }

        /// <summary>
        /// 長さ <paramref name="durationSeconds"/> を <paramref name="frameRate"/> で評価する時刻の数（0 秒も含めた
        /// <c>ceil(長さ × フレームレート) + 1</c>）が <see cref="MaxExportSampleCount"/> 以下でなければ <see cref="RecExportLimitException"/>（HID-414）。
        /// 長さの検査（<see cref="RequireExportableDuration"/>）も行う。
        /// </summary>
        public static void RequireExportableSampleCount(double durationSeconds, double frameRate)
        {
            RequireExportableDuration(durationSeconds, "The range to export");
            double samples = Math.Ceiling(Math.Max(0d, durationSeconds) * frameRate) + 1d;
            if (double.IsNaN(frameRate) || frameRate <= 0d || double.IsNaN(samples))
            {
                samples = double.PositiveInfinity;
            }

            RequireExportableSampleCount(samples, durationSeconds, frameRate);
        }

        /// <summary>
        /// 評価する時刻の数 <paramref name="samples"/> が <see cref="MaxExportSampleCount"/> を超えれば <see cref="RecExportLimitException"/>（HID-414）。
        /// 値が跳び得る時刻を足した後の数を確かめるのに使う。
        /// </summary>
        public static void RequireExportableSampleCount(double samples, double durationSeconds, double frameRate)
        {
            if (!(samples <= MaxExportSampleCount))
            {
                throw new RecExportLimitException(
                    $"Exporting {FormatSeconds(durationSeconds)} at {frameRate} fps would evaluate {samples} samples, "
                    + $"which exceeds the limit of {MaxExportSampleCount}. Lower the frame rate or export a shorter range.");
            }
        }

        private static string FormatSeconds(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0d || seconds > TimeSpan.MaxValue.TotalSeconds)
            {
                return seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " s";
            }

            return TimeSpan.FromSeconds(seconds).ToString(@"d\.hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>長さ（秒）が有限・0 以上・<see cref="MaxDurationSeconds"/> 以下か。</summary>
        public static bool IsValidDuration(double seconds)
        {
            return !double.IsNaN(seconds) && seconds >= 0d && seconds <= MaxDurationSeconds;
        }
    }
}
