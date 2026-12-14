using System;
using System.IO;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Rec.Adapters.FileSystem
{
    /// <summary>
    /// Reads REC sidecar files from disk and reports recovery or failure through Unity logs.
    /// </summary>
    public static class RecFileReader
    {
        /// <summary>
        /// <c>.fcrec</c> v2（HID-581。入力源ごとの出力をフレーム単位で持つ）を読む。
        /// v1 のファイルは読まず、理由の分かるエラーを出して false を返す。
        /// Footer の無いファイルは最後の完全なフレームまで読み、警告を出す。
        /// </summary>
        public static bool TryReadRecording(string filePath, out RecFrameRecording recording)
        {
            return TryReadRecording(filePath, out recording, out _);
        }

        /// <summary>
        /// <see cref="TryReadRecording(string, out RecFrameRecording)"/> と同じく読み込み、読んだバイト列も返す
        /// （読み込んだ REC の同一性を内容から判定する用途。読めなかったときは null）。
        /// </summary>
        public static bool TryReadRecording(string filePath, out RecFrameRecording recording, out byte[] bytes)
        {
            recording = null;
            if (!TryReadBytes(filePath, out bytes))
            {
                return false;
            }

            if (!RecFrameFormat.TryRead(bytes, out recording, out string error))
            {
                Debug.LogError($"REC load failed for '{filePath}': {error}");
                bytes = null;
                return false;
            }

            if (recording.RecoveredFromTruncatedTail)
            {
                Debug.LogWarning($"REC load recovered a truncated tail for '{filePath}' ({recording.FrameCount} frames).");
            }

            return true;
        }

        /// <summary>
        /// 旧形式 v1（操作のイベント列）を読む。録画は v2 で保存するので、REC の録画・再生では使わない。
        /// v1 を前提にした Timeline / AnimationClip への書き出し（HID-583 で v2 に作り替える）のためだけに残している。
        /// </summary>
        public static bool TryRead(string filePath, out RecBinaryFormat.ReadResult result)
        {
            return TryRead(filePath, out result, out _);
        }

        /// <summary>
        /// <see cref="TryRead(string, out RecBinaryFormat.ReadResult)"/> と同じく読み込み、読んだバイト列も返す
        /// （読み込んだ REC の同一性を内容から判定する用途。読めなかったときは null）。
        /// </summary>
        public static bool TryRead(string filePath, out RecBinaryFormat.ReadResult result, out byte[] bytes)
        {
            result = null;
            if (!TryReadBytes(filePath, out bytes))
            {
                return false;
            }

            if (!RecBinaryFormat.TryRead(bytes, out result, out string error))
            {
                Debug.LogError($"REC load failed for '{filePath}': {error}");
                bytes = null;
                return false;
            }

            if (result.RecoveredFromTruncatedTail)
            {
                Debug.LogWarning($"REC load recovered a truncated tail for '{filePath}'.");
            }

            return true;
        }

        private static bool TryReadBytes(string filePath, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                Debug.LogError("REC load failed because filePath was null or empty.");
                return false;
            }

            if (!File.Exists(filePath))
            {
                Debug.LogError($"REC load failed because file '{filePath}' did not exist.");
                return false;
            }

            try
            {
                bytes = File.ReadAllBytes(filePath);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                Debug.LogError($"REC load failed while reading '{filePath}': {ex.Message}");
                bytes = null;
                return false;
            }
        }
    }
}
