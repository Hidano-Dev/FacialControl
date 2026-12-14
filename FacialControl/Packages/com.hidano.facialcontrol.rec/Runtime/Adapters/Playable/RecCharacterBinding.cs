using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Hidano.FacialControl.Adapters.InputSources;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Adapters.ScriptableObject.Serializable;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.FileSystem;
using Hidano.FacialControl.Rec.Adapters.Playback;
using Hidano.FacialControl.Rec.Adapters.Recording;
using Hidano.FacialControl.Rec.Application.UseCases;
using Hidano.FacialControl.Rec.Domain.Interfaces;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using UnityEngine;

namespace Hidano.FacialControl.Rec.Adapters.Playable
{
    /// <summary>
    /// MonoBehaviour facade that wires REC recording and playback to a FacialController instance.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("FacialControl/REC Character Binding")]
    public sealed class RecCharacterBinding : MonoBehaviour
    {
        [SerializeField]
        private FacialController _facialController;

        [SerializeField]
        [Tooltip("Recording Name を省略したときの既定名。空のままなら take-yyyyMMdd-HHmmss で命名する。")]
        private string _defaultRecordingName = string.Empty;

        [SerializeField]
        [Tooltip("記録タイムスタンプに加算する開始オフセット（秒、0 以上）。録画長にも加算されるため、再生時はこの秒数の先頭待ちが入る。次の録画開始から反映される。")]
        private double _recordingStartOffsetSeconds;

        [SerializeField]
        [Tooltip("再生でフレームの間を補間する。オフなら記録のフレームの値で保つ（同じフレームレートなら記録時と同じ出力になる）。")]
        private bool _interpolatePlayback;

        private RecordingUseCase _recordingUseCase;
        private RecFramePlayer _player;
        private FacialController _playbackController;
        private FacialController _recordingController;
        private RecStreamWriter _streamWriter;
        private RecFrameRecording _loadedRecording;
        private string _loadedRecordingName;
        private string _loadedRecordingPath;
        private string _lastRecordingName;
        private string _lastRecordingPath;
        private string _lastRequestedRecordingName;
        private string _requestedRecordingName;
        private string _requestedRecordingPath;
        private DateTime _recordingStartedUtc;

        /// <summary>ファイルシステムのタイムスタンプ分解能（FAT 系は 2 秒）を見込んだ許容幅。</summary>
        private const double RecordingStartTimestampToleranceSeconds = 2d;

        public bool IsRecording => _recordingUseCase != null && _recordingUseCase.IsRecording;

        public RecordingState RecordingState => _recordingUseCase?.State ?? RecordingState.Idle;

        /// <summary>
        /// 再生の状態。再生中は <see cref="RecPlaybackState.Playing"/>、最後まで進んだ後（<see cref="StopPlayback"/> まで
        /// 最後のフレームを保ち、ライブの出力は止めたまま）は <see cref="RecPlaybackState.Completed"/>。
        /// </summary>
        public RecPlaybackState PlaybackState
        {
            get
            {
                if (_player == null)
                {
                    return RecPlaybackState.Idle;
                }

                return _player.IsCompleted ? RecPlaybackState.Completed : RecPlaybackState.Playing;
            }
        }

        /// <summary>
        /// 録画中は記録したフレームの dt の合計（<see cref="RecordingStartOffsetSeconds"/> を含む）。
        /// 再生中は再生の経過時間（開始位置を含む）。それ以外は 0。
        /// </summary>
        public double ElapsedSeconds
        {
            get
            {
                if (_recordingUseCase != null && _recordingUseCase.IsRecording)
                {
                    return _recordingUseCase.ElapsedSeconds;
                }

                if (_player != null)
                {
                    return _player.ElapsedSeconds;
                }

                return 0d;
            }
        }

        /// <summary>
        /// 再生でフレームの間を補間するか。false（既定）なら記録のフレームの値で保つ（同じフレームレートならビット単位で一致する）。
        /// <see cref="StartPlayback(double)"/> 時に読まれる。
        /// </summary>
        public bool InterpolatePlayback
        {
            get => _interpolatePlayback;
            set => _interpolatePlayback = value;
        }

        /// <summary>
        /// 直近に <see cref="LoadRecording"/> で読み込んだ録画（<c>.fcrec</c> v2）。読み込んでいなければ null。
        /// </summary>
        public RecFrameRecording LoadedRecording => _loadedRecording;

        /// <summary>
        /// 直近の録画で実際に保存したテイク名（同名衝突時の連番付与後）。<see cref="LoadRecording"/> にそのまま渡せる。
        /// 出力ファイルはライタースレッドが開くため、<see cref="StartRecording"/> 直後はまだ前回の値のことがある
        /// （開いた後の Update か <see cref="StopRecording"/> で反映される）。
        /// </summary>
        public string LastRecordingName => _lastRecordingName;

        /// <summary>直近の録画で実際に保存したファイルパス（同名衝突時の連番付与後）。反映タイミングは <see cref="LastRecordingName"/> と同じ。</summary>
        public string LastRecordingPath => _lastRecordingPath;

        /// <summary>録画中のテイクの出力ファイルパス。録画中でない、またはライタースレッドがまだファイルを開いていなければ null。</summary>
        public string CurrentRecordingPath => IsRecording ? _streamWriter?.OutputFilePath : null;

        public string LoadedRecordingPath => _loadedRecordingPath;

        /// <summary>
        /// 再生が最後まで進んだときに 1 回発火する。発火後も <see cref="StopPlayback"/> まで最後のフレームを保ち、
        /// ライブの出力は止めたまま。
        /// </summary>
        public event Action Completed;

        public FacialController FacialController
        {
            get => _facialController;
            set => _facialController = value;
        }

        /// <summary>
        /// 実時刻での録画の長さ（ファイルのメタデータ）を測る時計。null（既定）なら <see cref="RecStopwatchClock"/> を使う。
        /// 記録の時刻そのものはフレーム番号とそのフレームの dt で持つ（HID-581）ので、この時計は再生に影響しない。
        /// <see cref="StartRecording"/> 時に読まれ、録画開始ごとに <see cref="IRecClock.Reset"/> が呼ばれるため、
        /// 同時に録画する複数の binding で 1 つのインスタンスを共有しないこと。
        /// </summary>
        public IRecClock RecordingClock { get; set; }

        /// <summary>
        /// 記録タイムスタンプ（と録画長）に加算する開始オフセット（秒）。有限かつ 0 以上。
        /// <see cref="StartRecording"/> 時に読まれ、録画中に変更しても次の録画から反映される。
        /// </summary>
        public double RecordingStartOffsetSeconds
        {
            get => _recordingStartOffsetSeconds;
            set
            {
                if (!RecordingUseCase.IsValidStartOffset(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Recording start offset must be a finite, non-negative number of seconds.");
                }

                _recordingStartOffsetSeconds = value;
            }
        }

        /// <summary>
        /// Inspector の Default Recording Name。<see cref="Record()"/> / <see cref="Load()"/> などの引数なし操作が読むテイク名。
        /// uGUI の InputField などから UnityEvent で直接設定できる。null は空文字として扱う。
        /// </summary>
        public string RecordingName
        {
            get => _defaultRecordingName;
            set => _defaultRecordingName = value ?? string.Empty;
        }

        /// <summary>
        /// UnityEvent（uGUI Button の OnClick 等）向けの void 版 <see cref="StartRecording"/>。
        /// <see cref="RecordingName"/>、それも空なら take-yyyyMMdd-HHmmss で命名する。
        /// </summary>
        public void Record()
        {
            StartRecording();
        }

        /// <summary>UnityEvent 向けの void 版 <see cref="StartRecording"/>。空の名前は <see cref="Record()"/> と同じ扱い。</summary>
        public void Record(string recordingName)
        {
            StartRecording(recordingName);
        }

        /// <summary>
        /// UnityEvent 向けの void 版 <see cref="LoadRecording"/>。<see cref="RecordingName"/> で直近に録画したテイク
        /// （同名衝突で連番付きになったならその連番付きの名前）を読み込む。<see cref="RecordingName"/> が空なら直近に録画したテイクを読み込む。
        /// </summary>
        public void Load()
        {
            Load(null);
        }

        /// <summary>
        /// UnityEvent 向けの void 版 <see cref="LoadRecording"/>。名前を指定すればそのテイクをそのまま読み込み、
        /// 空なら <see cref="Load()"/> と同じ扱い（<see cref="Record(string)"/> の空の名前と揃える）。
        /// 読み込みに失敗すると前に読み込んだテイクも破棄するため、続く <see cref="Play"/> は古いテイクを再生しない。
        /// </summary>
        public void Load(string recordingName)
        {
            // 録画中のテイクを確定させてから、RecordingName に対応する実際の保存名を解決する。
            StopRecording();
            LoadRecording(string.IsNullOrWhiteSpace(recordingName) ? ResolveNameForLoad() : recordingName);
        }

        /// <summary>UnityEvent 向けの void 版 <see cref="StartPlayback"/>。</summary>
        public void Play()
        {
            StartPlayback();
        }

        public bool StartRecording(string recordingName = null)
        {
            if (!TryEnsureReady(out FacialController controller, out FacialProfile profile))
            {
                return false;
            }

            if (IsRecording)
            {
                UnityEngine.Debug.LogWarning("Recording is already active. StartRecording was ignored.");
                return false;
            }

            if (controller.IsCapturingSourceOutput)
            {
                UnityEngine.Debug.LogWarning("REC recording was ignored because the FacialController is already capturing its source output.");
                return false;
            }

            StopPlayback();

            string assetName = ResolveAssetName(controller);
            string resolvedRecordingName = RecRecordingNaming.Resolve(recordingName, _defaultRecordingName, DateTime.Now);
            if (!RecSidecarPath.TryBuildRecordingFilePath(assetName, resolvedRecordingName, out string requestedFilePath, out string error))
            {
                UnityEngine.Debug.LogWarning($"REC recording start was ignored because the output path was invalid: {error}");
                return false;
            }

            _requestedRecordingName = resolvedRecordingName;

            // 目線ボーンのパス（Animator のルート相対）をメタデータとして記録する。Export 側は Generic のモデルで
            // Avatar から目線ボーンを引けないことがあるため、録画時に解決したボーンをパスで渡す（HID-192）。
            controller.GetGazeEyeBonePaths(out string leftEyeBonePath, out string rightEyeBonePath);

            // 出力先の予約（同名衝突時の連番付与）とファイルのオープンは RecStreamWriter がライタースレッドで行う。
            // 結果（実際のパス / オープン失敗）は Update と StopRecording で SyncRecordingOutput が拾う。
            _requestedRecordingPath = requestedFilePath;
            _recordingStartedUtc = DateTime.UtcNow;
            _streamWriter = new RecStreamWriter(requestedFilePath);
            _recordingUseCase = new RecordingUseCase(
                _streamWriter,
                RecordingClock ?? new RecStopwatchClock(),
                ResolveStartOffsetSeconds(),
                leftEyeBonePath,
                rightEyeBonePath);

            // 入力源ごとの出力の記録点（HID-580）につなぐ。記録は次の LateUpdate（フレーム境界）から始まる。
            if (!controller.TryStartSourceOutputCapture(_recordingUseCase))
            {
                UnityEngine.Debug.LogWarning("REC recording start was ignored because the FacialController could not start capturing its source output.");
                _recordingUseCase.Dispose();
                _recordingUseCase = null;
                _streamWriter.Dispose();
                _streamWriter = null;
                _requestedRecordingName = null;
                _requestedRecordingPath = null;
                return false;
            }

            _recordingController = controller;
            return true;
        }

        public void StopRecording()
        {
            DisposeRecordingSession();
        }

        /// <summary>
        /// 指定したテイクを読み込む。<paramref name="recordingName"/> が空なら直近に録画したテイク
        /// （<see cref="LastRecordingName"/>。連番付与後の名前）を読み込む。
        /// </summary>
        public bool LoadRecording(string recordingName = null)
        {
            if (!TryEnsureReady(out FacialController controller, out FacialProfile profile))
            {
                return false;
            }

            // 録画中なら先に止めて、今のテイクを直近のテイクとして確定させてから名前を解決する。
            StopRecording();

            if (string.IsNullOrWhiteSpace(recordingName))
            {
                recordingName = _lastRecordingName;
                if (string.IsNullOrWhiteSpace(recordingName))
                {
                    UnityEngine.Debug.LogWarning("REC load was ignored because no recording name was given and nothing has been recorded yet.");
                    return false;
                }
            }

            StopPlayback();

            string assetName = ResolveAssetName(controller);
            if (!RecSidecarPath.TryBuildRecordingFilePath(assetName, recordingName, out string filePath, out string error))
            {
                UnityEngine.Debug.LogWarning($"REC load was ignored because the input path was invalid: {error}");
                DiscardLoadedRecording();
                return false;
            }

            if (!RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording))
            {
                DiscardLoadedRecording();
                return false;
            }

            _loadedRecording = recording;
            _loadedRecordingName = recordingName;
            _loadedRecordingPath = filePath;
            return true;
        }

        /// <summary>
        /// このキャラクターの保存済み録画を、更新日時の新しい順に列挙する（録画中のテイクは含めない）。
        /// 各要素の <see cref="RecRecordingEntry.Name"/> はそのまま <see cref="LoadRecording"/> に渡せる。
        /// Play モード外でも呼べる。ファイル I/O と GC 確保を伴うため、毎フレームではなく一覧の更新が必要なとき
        /// （画面を開いた・録画を止めた等）だけ呼ぶこと。
        /// </summary>
        public IReadOnlyList<RecRecordingEntry> GetRecordings()
        {
            FacialController controller = _facialController != null
                ? _facialController
                : GetComponent<FacialController>();
            if (controller == null)
            {
                return Array.Empty<RecRecordingEntry>();
            }

            // フォルダ名にできないキャラクター名なら空の一覧を返す（警告は録画・読み込みを実際に試みたときに出る）。
            RecSidecarPath.TryListRecordings(
                ResolveAssetName(controller),
                CurrentRecordingPath,
                out IReadOnlyList<RecRecordingEntry> recordings,
                out _);

            if (!IsRecording)
            {
                return recordings;
            }

            // ライタースレッドはファイルを作ってから OutputFilePath を公開するので、列挙中にオープンが進むと
            // 上の除外をすり抜けることがある。列挙後に読み直したパスで除外し、まだ公開前なら録画開始以降に
            // 書かれたファイルを除外して、録画中のテイクを一覧に出さない。
            string currentRecordingPath = CurrentRecordingPath;
            string currentRecordingFullPath = currentRecordingPath != null ? Path.GetFullPath(currentRecordingPath) : null;
            DateTime recordingStartedUtc = _recordingStartedUtc.AddSeconds(-RecordingStartTimestampToleranceSeconds);
            var settled = new List<RecRecordingEntry>(recordings.Count);
            for (int i = 0; i < recordings.Count; i++)
            {
                bool isInProgress = currentRecordingFullPath != null
                    ? string.Equals(Path.GetFullPath(recordings[i].FilePath), currentRecordingFullPath, StringComparison.Ordinal)
                    : recordings[i].LastWriteTimeUtc >= recordingStartedUtc;
                if (!isInProgress)
                {
                    settled.Add(recordings[i]);
                }
            }

            return settled;
        }

        /// <summary>
        /// <see cref="GetRecordings"/> のテイク名だけを同じ順で返す。uGUI の Dropdown 等の選択肢にそのまま使える。
        /// </summary>
        public IReadOnlyList<string> GetRecordingNames()
        {
            IReadOnlyList<RecRecordingEntry> recordings = GetRecordings();
            var names = new string[recordings.Count];
            for (int i = 0; i < names.Length; i++)
            {
                names[i] = recordings[i].Name;
            }

            return names;
        }

        public bool StartPlayback()
        {
            return StartPlayback(0d);
        }

        /// <summary>
        /// 録画の先頭から <paramref name="startOffsetSeconds"/> 秒の位置から再生する。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 読み込んだ <c>.fcrec</c> v2（入力源ごとの出力。HID-581）を、FacialController の合成の同じ点へ流して再生する（HID-582）。
        /// 下流（合成・OverrideMask・抑止・目線のボーン）は録画の開始時の設定で計算し直し、今の Profile は読まない。
        /// 再生は次の LateUpdate（フレーム境界）から始まる。ライブの入力源は差し替えず回したまま、出力だけを止める。
        /// </para>
        /// <para>
        /// 最後まで進むと <see cref="Completed"/> を発火し、<see cref="StopPlayback"/> まで最後のフレームを保つ。
        /// 負値・NaN・無限大、未読み込みは警告して false を返す。
        /// </para>
        /// </remarks>
        public bool StartPlayback(double startOffsetSeconds)
        {
            // 録画停止などの副作用より前に弾く。
            if (!RecPlaybackScheduler.IsValidStartOffset(startOffsetSeconds))
            {
                UnityEngine.Debug.LogWarning($"REC playback start was ignored because startOffsetSeconds ({startOffsetSeconds}) must be a finite, non-negative number.");
                return false;
            }

            if (!TryEnsureReady(out FacialController controller, out _))
            {
                return false;
            }

            StopRecording();
            StopPlayback();

            RecFrameRecording recording = _loadedRecording;
            if (recording == null)
            {
                UnityEngine.Debug.LogWarning("REC playback was ignored because no recording has been loaded. Call LoadRecording first.");
                return false;
            }

            if (controller.IsReplayingSourceOutput)
            {
                UnityEngine.Debug.LogWarning("REC playback was ignored because the FacialController is already replaying a recording.");
                return false;
            }

            var player = new RecFramePlayer(recording, startOffsetSeconds, _interpolatePlayback);
            player.Completed += OnPlayerCompleted;
            player.Stopped += OnPlayerStopped;
            _player = player;
            _playbackController = controller;
            if (!controller.TryStartSourceOutputReplay(recording.Snapshot, player))
            {
                UnityEngine.Debug.LogWarning("REC playback start was ignored because the FacialController could not start replaying.");
                DetachPlayer();
                return false;
            }

            return true;
        }

        /// <summary>再生を止めてライブの出力に戻す。再生していなければ何もしない。</summary>
        public void StopPlayback()
        {
            RecFramePlayer player = _player;
            if (player == null)
            {
                return;
            }

            FacialController controller = _playbackController;
            DetachPlayer();
            if (controller != null && !player.IsStopped)
            {
                controller.StopSourceOutputReplay();
            }
        }

        private void DetachPlayer()
        {
            if (_player != null)
            {
                _player.Completed -= OnPlayerCompleted;
                _player.Stopped -= OnPlayerStopped;
            }

            _player = null;
            _playbackController = null;
        }

        private void OnPlayerCompleted()
        {
            Completed?.Invoke();
        }

        // FacialController の再初期化・無効化・破棄で再生が止められたとき。
        private void OnPlayerStopped()
        {
            DetachPlayer();
        }

        /// <summary>
        /// 引数なしの Load が読むテイク名。<see cref="RecordingName"/> が直近の録画で要求した名前と同じなら、
        /// 実際に保存した名前（連番付与後）を返す。<see cref="RecordingName"/> が空なら null（直近のテイク）。
        /// </summary>
        private string ResolveNameForLoad()
        {
            if (string.IsNullOrWhiteSpace(_defaultRecordingName))
            {
                return null;
            }

            string name = _defaultRecordingName.Trim();
            return string.Equals(name, _lastRequestedRecordingName, StringComparison.Ordinal)
                ? _lastRecordingName
                : name;
        }

        /// <summary>
        /// 読み込みに失敗したとき、前に読み込んだテイクを捨てる。再生セッションごと破棄するので、
        /// 次の <see cref="StartPlayback"/> は「未読み込み」として警告し、古いテイクを再生しない。
        /// </summary>
        private void DiscardLoadedRecording()
        {
            _loadedRecording = null;
            _loadedRecordingName = null;
            _loadedRecordingPath = null;
        }

        private void Update()
        {
            // オープン失敗はライタースレッドで判明するので、気づいた時点で録画を止めて警告する。
            if (_streamWriter != null && !SyncRecordingOutput())
            {
                DisposeRecordingSession();
            }
        }

        private void OnValidate()
        {
            if (!RecordingUseCase.IsValidStartOffset(_recordingStartOffsetSeconds))
            {
                _recordingStartOffsetSeconds = 0d;
            }
        }

        private void OnDisable()
        {
            StopSession();
        }

        private void OnDestroy()
        {
            StopSession();
        }

        private double ResolveStartOffsetSeconds()
        {
            double offsetSeconds = _recordingStartOffsetSeconds;
            if (RecordingUseCase.IsValidStartOffset(offsetSeconds))
            {
                return offsetSeconds;
            }

            // シリアライズ値を直接書き換えた場合など、setter / OnValidate を通らない不正値だけがここに来る。
            UnityEngine.Debug.LogWarning($"REC recording start offset {offsetSeconds} was invalid and was treated as 0.");
            return 0d;
        }

        private void StopSession()
        {
            StopRecording();
            StopPlayback();
        }

        private void DisposeRecordingSession()
        {
            if (_recordingUseCase != null)
            {
                // 記録点を先に止める（フレーム境界。止めると OnCaptureStopped で Footer が書かれる）。
                // FacialController の再初期化・無効化で既に止まっていれば、録画もそこで終わっている。
                if (_recordingController != null && _recordingController.IsCapturingSourceOutput && _recordingUseCase.IsRecording)
                {
                    _recordingController.StopSourceOutputCapture();
                }

                _recordingUseCase.StopRecording();
                _recordingUseCase.Dispose();
                _recordingUseCase = null;
            }

            _recordingController = null;

            if (_streamWriter != null)
            {
                _streamWriter.Dispose();
                if (!SyncRecordingOutput())
                {
                    UnityEngine.Debug.LogWarning($"REC recording was discarded because the output file could not be created: {_requestedRecordingPath}");
                }

                _streamWriter = null;
            }

            _requestedRecordingName = null;
            _requestedRecordingPath = null;
        }

        /// <summary>
        /// ライタースレッドが開いた出力ファイルのパスを <see cref="LastRecordingName"/> / <see cref="LastRecordingPath"/>
        /// に反映する。出力ファイルを開けなかったセッションなら false を返す（前回のテイクの値は残す）。
        /// </summary>
        private bool SyncRecordingOutput()
        {
            if (_streamWriter.HasOutputFailed)
            {
                return false;
            }

            string outputFilePath = _streamWriter.OutputFilePath;
            if (outputFilePath == null || string.Equals(outputFilePath, _lastRecordingPath, StringComparison.Ordinal))
            {
                return true;
            }

            _lastRecordingPath = outputFilePath;
            _lastRecordingName = Path.GetFileNameWithoutExtension(outputFilePath);
            _lastRequestedRecordingName = _requestedRecordingName;
            if (!string.Equals(outputFilePath, _requestedRecordingPath, StringComparison.Ordinal))
            {
                UnityEngine.Debug.Log($"REC recording '{Path.GetFileNameWithoutExtension(_requestedRecordingPath)}' already exists. Saving as '{_lastRecordingName}' instead.");
            }

            return true;
        }

        private bool TryEnsureReady(out FacialController controller, out FacialProfile profile)
        {
            controller = _facialController != null
                ? _facialController
                : GetComponent<FacialController>();
            profile = default;

            if (controller == null)
            {
                UnityEngine.Debug.LogWarning("REC operation was ignored because FacialController was not assigned.");
                return false;
            }

            _facialController = controller;

            if (!controller.IsInitialized || !controller.CurrentProfile.HasValue)
            {
                UnityEngine.Debug.LogWarning("REC operation was ignored because FacialController was not initialized.");
                return false;
            }

            profile = controller.CurrentProfile.Value;
            return true;
        }

        private static string ResolveAssetName(FacialController controller)
        {
            FacialCharacterProfileSO character = controller.CharacterSO;
            if (character != null && !string.IsNullOrWhiteSpace(character.CharacterAssetName))
            {
                return character.CharacterAssetName;
            }

            return controller.gameObject.name;
        }
    }
}
