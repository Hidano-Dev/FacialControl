using System;
using System.IO;
using System.Threading;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Rec.Adapters.Recording
{
    /// <summary>
    /// <c>.fcrec</c> v2 のレコードを専用スレッドでファイルへ書き出す（HID-581）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// メインスレッドは <see cref="AppendRecords"/> でレコードの byte 列をキュー（<see cref="RecEventChunkQueue"/>。SPSC、
    /// セグメントを再利用）へ複製するだけで、I/O を待たない。書き出しスレッドが Header・レコード・Footer を書く。
    /// </para>
    /// <para>
    /// 毎フレームのヒープ確保はしない。キューのセグメントは <see cref="Open"/> で 1 フレームの見込みの数倍の大きさで用意し、
    /// 書き出しが追いつかないときだけ捨てずにセグメントを足す（そのときだけ確保する）。
    /// </para>
    /// </remarks>
    public sealed class RecStreamWriter : IRecRecordSink, IDisposable
    {
        private const int SegmentEntryCapacity = 64;
        private const int InitialSegments = 4;
        private const int MinSegmentByteCapacity = 64 * 1024;
        private const int RecordsPerSegmentHint = 8;
        private const double ErrorLogThrottleSeconds = 5d;
        private const int ThreadJoinTimeoutMs = 2000;
        private const int OpenWaitTimeoutMs = 5000;
        private const int MaxOpenAttempts = 16;

        private readonly string _filePath;
        private readonly Func<string, Stream> _streamFactory;
        private readonly Action _postFinalizeAction;
        private readonly object _gate = new object();
        private readonly ManualResetEventSlim _openAttempted = new ManualResetEventSlim(false);

        private RecEventChunkQueue _queue;
        private int _segmentByteCapacity;
        private Thread _thread;
        private long _startedAtUnixMilliseconds;
        private long _frameCount;
        private double _durationSeconds;
        private double _wallClockSeconds;
        private uint _recordCount;
        private volatile bool _accepting;
        private volatile bool _stopRequested;
        private volatile string _outputFilePath;
        private volatile bool _outputFailed;
        private string _outputFailureMessage;
        private volatile bool _completeAbandoned;
        private int _failureReported;
        private bool _sessionOpen;
        private bool _disposed;

        public RecStreamWriter(string filePath)
            : this(filePath, CreateFileStream, CreatePostFinalizeAction())
        {
        }

        public RecStreamWriter(string filePath, Func<string, Stream> streamFactory, Action postFinalizeAction)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("A recording file path is required.", nameof(filePath));
            }

            _filePath = filePath;
            _streamFactory = streamFactory ?? throw new ArgumentNullException(nameof(streamFactory));
            _postFinalizeAction = postFinalizeAction;
        }

        /// <summary>
        /// 直近のセッションで実際に開いた出力ファイルのパス（同名衝突時は連番付与後）。
        /// ライタースレッドがファイルを開くまでは null。
        /// </summary>
        public string OutputFilePath => _outputFilePath;

        /// <summary>
        /// 直近のセッションで出力ファイルを開けなかったか。ライタースレッドが判定するため
        /// <see cref="Open"/> 直後は false のことがある。true になったセッションではレコードを書き出さない。
        /// </summary>
        public bool HasOutputFailed => _outputFailed;

        /// <summary>キューが足りずにセグメントを足した回数（書き出しが追いつかなかった目安）。</summary>
        public int QueueGrowthCount => _queue?.GrowthCount ?? 0;

        /// <summary>書き出しスレッドが、ここまでに積まれたレコードを全て書き終えたか（テスト用）。</summary>
        public bool IsDrained => _queue == null || _queue.IsEmpty;

        public void Open(int maxRecordBytes)
        {
            ThrowIfDisposed();

            lock (_gate)
            {
                if (_sessionOpen)
                {
                    Debug.LogWarning($"REC writer ignored Open because a session was already active for '{_filePath}'.");
                    return;
                }

                int segmentBytes = (int)Math.Min(int.MaxValue / 2, Math.Max(MinSegmentByteCapacity, (long)Math.Max(0, maxRecordBytes) * RecordsPerSegmentHint));
                if (_queue == null || _segmentByteCapacity < segmentBytes)
                {
                    _queue = new RecEventChunkQueue(SegmentEntryCapacity, InitialSegments, 1, segmentBytes);
                    _segmentByteCapacity = segmentBytes;
                }

                _startedAtUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _frameCount = 0;
                _durationSeconds = 0d;
                _wallClockSeconds = 0d;
                _recordCount = 0;
                _stopRequested = false;
                _outputFilePath = null;
                _outputFailed = false;
                _outputFailureMessage = null;
                _completeAbandoned = false;
                _failureReported = 0;
                _openAttempted.Reset();
                _sessionOpen = true;
                _accepting = true;

                // 出力先の予約（連番付与）とファイルのオープンはライタースレッドで行い、呼び出し元
                // （通常は Unity メインスレッド）をストレージ I/O 待ちでブロックしない。
                // 開くまでに届いたレコードはキューに溜まり、オープン後にまとめて書き出される。
                _thread = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Name = "RecStreamWriter",
                };
                _thread.Start();
            }
        }

        public void AppendRecords(ReadOnlySpan<byte> records, int recordCount)
        {
            if (!_accepting || records.IsEmpty || recordCount <= 0)
            {
                return;
            }

            _queue.EnqueueRecord(records);
            _recordCount += (uint)recordCount;
        }

        public void Complete(long frameCount, double durationSeconds, double wallClockSeconds)
        {
            Thread threadToJoin;
            lock (_gate)
            {
                if (!_sessionOpen)
                {
                    return;
                }

                _accepting = false;
                _frameCount = frameCount;
                _durationSeconds = durationSeconds;
                _wallClockSeconds = wallClockSeconds;
                _stopRequested = true;
                threadToJoin = _thread;
                _thread = null;
                _sessionOpen = false;
            }

            // オープンが遅いストレージでも結果（実パス / 失敗）を確定させてから終了処理に入るため、
            // 書き出しの Join とは別枠でオープン完了を待つ。
            if (threadToJoin != null
                && (!_openAttempted.Wait(OpenWaitTimeoutMs) || (threadToJoin.IsAlive && !threadToJoin.Join(ThreadJoinTimeoutMs))))
            {
                _completeAbandoned = true;
                Thread.MemoryBarrier();
                Debug.LogError($"REC writer timed out while finalizing '{_filePath}'.");
                ReportOutputFailureOnce();
                return;
            }

            if (_outputFailed)
            {
                ReportOutputFailureOnce();
                return;
            }

            Debug.Log($"REC writer finalized '{_outputFilePath}' with {frameCount} frames and {_recordCount} records. QueueGrowthCount={_queue.GrowthCount}.");
            _postFinalizeAction?.Invoke();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Complete(_frameCount, _durationSeconds, _wallClockSeconds);
            _disposed = true;
        }

        private void WriterLoop()
        {
            Stream stream = null;
            byte[] buffer = new byte[Math.Max(RecFrameFormat.HeaderSize, RecFrameFormat.FooterRecordSize)];
            DateTime startedAtUtc = DateTime.UtcNow;
            double nextErrorLogSeconds = 0d;
            RecEventChunkQueue queue = _queue;

            try
            {
                stream = TryCreateStream(out string outputFilePath);
                if (stream == null)
                {
                    _accepting = false;
                    _outputFailed = true;
                }
                else
                {
                    _outputFilePath = outputFilePath;
                }

                _openAttempted.Set();

                // Complete が待ちきれずに戻った後で失敗が判明した場合は、ここでログを出す
                // （Complete 側と二重にならないよう ReportOutputFailureOnce で 1 回に絞る）。
                Thread.MemoryBarrier();
                if (stream == null && _completeAbandoned)
                {
                    ReportOutputFailureOnce();
                }

                if (stream != null)
                {
                    try
                    {
                        int headerSize = RecFrameFormat.WriteHeader(buffer, _startedAtUnixMilliseconds);
                        stream.Write(buffer, 0, headerSize);
                    }
                    catch (Exception ex)
                    {
                        LogThrottledError(ex, startedAtUtc, ref nextErrorLogSeconds);
                        stream.Dispose();
                        stream = null;
                    }
                }

                while (!_stopRequested || !queue.IsEmpty)
                {
                    if (!queue.TryDequeueRecord(out ReadOnlySpan<byte> record))
                    {
                        Thread.Yield();
                        continue;
                    }

                    if (stream == null)
                    {
                        continue;
                    }

                    try
                    {
                        // Stream.Write(ReadOnlySpan) は実装によってプールの配列を借りるので、自前のバッファに写して書く。
                        if (buffer.Length < record.Length)
                        {
                            Array.Resize(ref buffer, Math.Max(record.Length, buffer.Length * 2));
                        }

                        record.CopyTo(buffer);
                        stream.Write(buffer, 0, record.Length);
                    }
                    catch (Exception ex)
                    {
                        LogThrottledError(ex, startedAtUtc, ref nextErrorLogSeconds);
                        stream.Dispose();
                        stream = null;
                    }
                }

                if (stream != null)
                {
                    try
                    {
                        int footerSize = RecFrameFormat.WriteFooterRecord(
                            buffer, _frameCount, _durationSeconds, _wallClockSeconds, _recordCount);
                        stream.Write(buffer, 0, footerSize);
                        stream.Flush();
                    }
                    catch (Exception ex)
                    {
                        LogThrottledError(ex, startedAtUtc, ref nextErrorLogSeconds);
                    }
                }
            }
            finally
            {
                stream?.Dispose();
            }
        }

        private Stream TryCreateStream(out string outputFilePath)
        {
            outputFilePath = null;
            try
            {
                string directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                // 同名テイクは上書きせず連番を付与して保存する（REC データは代替が効かない）。
                // 同じパスへ同時に録画を始めた別ライターに先を越された場合は、連番を取り直して再試行する。
                for (int attempt = 1; ; attempt++)
                {
                    string resolvedFilePath = RecSidecarPath.ResolveUniqueFilePath(_filePath);
                    try
                    {
                        Stream stream = _streamFactory(resolvedFilePath);
                        outputFilePath = resolvedFilePath;
                        return stream;
                    }
                    catch (IOException) when (attempt < MaxOpenAttempts && File.Exists(resolvedFilePath))
                    {
                    }
                }
            }
            catch (Exception ex)
            {
                // ログは Complete で出す。_outputFailed（volatile）より先に書くので、失敗を観測した側から読める。
                _outputFailureMessage = ex.Message;
                return null;
            }
        }

        private void ReportOutputFailureOnce()
        {
            if (!_outputFailed || Interlocked.Exchange(ref _failureReported, 1) != 0)
            {
                return;
            }

            Debug.LogError($"REC writer could not open '{_filePath}': {_outputFailureMessage}");
        }

        private static Stream CreateFileStream(string filePath)
        {
            // 既存の録画を絶対に上書きしない。TryCreateStream が RecSidecarPath.ResolveUniqueFilePath で
            // 衝突を避けている前提だが、競合した場合も CreateNew が失敗してファイルを守る。
            return new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }

        private static Action CreatePostFinalizeAction()
        {
            #if UNITY_EDITOR
            return RefreshAssetDatabase;
            #else
            return null;
            #endif
        }

        #if UNITY_EDITOR
        private static void RefreshAssetDatabase()
        {
            Type assetDatabaseType = Type.GetType("UnityEditor.AssetDatabase, UnityEditor");
            assetDatabaseType?.GetMethod("Refresh", Type.EmptyTypes)?.Invoke(null, null);
        }
        #endif

        private static void LogThrottledError(Exception exception, DateTime startedAtUtc, ref double nextErrorLogSeconds)
        {
            double elapsedSeconds = (DateTime.UtcNow - startedAtUtc).TotalSeconds;
            if (elapsedSeconds < nextErrorLogSeconds)
            {
                return;
            }

            Debug.LogError($"REC writer I/O failed: {exception.Message}");
            nextErrorLogSeconds = elapsedSeconds + ErrorLogThrottleSeconds;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(RecStreamWriter));
            }
        }
    }
}
