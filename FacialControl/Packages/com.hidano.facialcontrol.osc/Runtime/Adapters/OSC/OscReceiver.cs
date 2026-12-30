using System;
using System.Collections.Generic;
using System.Net;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// 自前 UDP 受信ループ・データグラムリング・アドレス解決テーブルを所有し、
    /// 受信した OSC メッセージをメインスレッドで OscDoubleBuffer に書き込む。
    /// VRChat アドレスパターンを解析し、マッピングテーブルに基づいてバッファインデックスに変換する。
    /// </summary>
    /// <remarks>
    /// 初期化した状態は、Play 中のドメインリロード（Recompile And Continue Playing）を越えて残らない。
    /// リロード後は未初期化に戻り、<c>Initialize</c> と <see cref="StartReceiving"/> を呼び直すまで受信しない
    /// （エラーも出さない）。FacialController 経由の受信は、FacialController が有効化のたびに受信側を作り直すので
    /// 何もしなくてよい。このコンポーネントを単体で使う場合、Awake / Start はリロードで呼ばれ直さないので、
    /// 利用側のスクリプトの OnEnable で初期化する。
    /// </remarks>
    public class OscReceiver : MonoBehaviour
    {
        /// <summary>
        /// VRChat OSC アドレスプレフィックス
        /// </summary>
        public const string VRChatAddressPrefix = "/avatar/parameters/";

        [SerializeField]
        private int _port = OscConfiguration.DefaultReceivePort;

        [SerializeField]
        private bool _autoStart = true;

        // ここから下の実行時状態には、すべて [NonSerialized] を付ける。
        // Play 中のドメインリロード（Recompile And Continue Playing）で Unity は、bool・int・配列など
        // シリアライズできる型の private フィールドを [SerializeField] が無くても持ち越す。
        // 受信ループやリングは持ち越されないので、付けないと「初期化済みなのに受信ループが null」という
        // 中途半端な状態で OnEnable が走り、StartReceiving が NullReferenceException を出す（HID-506）。
        // リロード後は作りたてと同じ未初期化に戻す。初期化し直すのは作った側の役目（クラスの remarks を参照）。
        [NonSerialized] private OscUdpReceiveLoop _receiveLoop;
        [NonSerialized] private OscDatagramRing _ring;
        [NonSerialized] private OscDrainBuffer _drainBuffer;
        [NonSerialized] private OscReceiveDiagnostics _diagnostics;
        [NonSerialized] private OscReceiveOptions _receiveOptions = OscReceiveOptions.Default;
        [NonSerialized] private OscAddressKeyTable _table = OscAddressKeyTable.Empty;
        private readonly Dictionary<string, byte[]> _utf8Pool = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        // facade 用: 1 件の uOSC.Message は高々 1 要素のワイヤ形式に直列化される。
        private const int FacadeRecordCapacity = 4;
        [NonSerialized] private byte[] _facadeScratch;
        [NonSerialized] private OscResolvedMessage[] _facadeRecords;
        [NonSerialized] private IOscResolvedMessageHandler _resolvedMessageHandler;
        [NonSerialized] private Action<float>[] _listenerSlots = Array.Empty<Action<float>>();
        [NonSerialized] private string[] _listenerAddresses = Array.Empty<string>();
        [NonSerialized] private IReadOnlyList<string> _gazeAddresses;
        [NonSerialized] private int _activePort = -1;
        [NonSerialized] private bool _captureRemoteEndPoints;
        [NonSerialized] private EndPoint _currentRemoteEndPoint;
        [NonSerialized] private OscDoubleBuffer _buffer;
        [NonSerialized] private OscBundleAccumulator _bundleAccumulator;
        [NonSerialized] private BundleInterpretationMode _bundleMode;
        [NonSerialized] private ITimeProvider _timeProvider;
        [NonSerialized] private bool _initialized;

        // マッピング情報を保持（レイヤー分配のため）
        [NonSerialized] private OscMapping[] _mappings;

        // binding 統合用: sender_id / heartbeat / Gaze など、float routing 前のメッセージ判定。
        [NonSerialized] private Func<uOSC.Message, bool> _messageFilter;

        // analog-input-binding 用: 任意 OSC アドレスごとの float リスナー (加算的拡張)
        private readonly object _analogListenersLock = new object();
        [NonSerialized] private Dictionary<string, Action<float>> _analogListeners;

        /// <summary>
        /// 受信ポート番号。
        /// </summary>
        public int Port
        {
            get => _port;
            set => _port = value;
        }

        /// <summary>
        /// サーバーが稼働中かどうか。
        /// </summary>
        public bool IsRunning => _receiveLoop != null && _receiveLoop.IsRunning;

        /// <summary>
        /// 実際に待ち受けているポート番号。自動繰り上げはしないので、開始後は <see cref="Port"/> と同じ。
        /// <see cref="StartReceiving"/> 前は -1。
        /// </summary>
        public int ActivePort => _activePort;

        /// <summary>
        /// 受信バッファへの参照。
        /// </summary>
        public OscDoubleBuffer Buffer => _buffer;

        public OscBundleAccumulator BundleAccumulator => _bundleAccumulator;

        public OscReceiveDiagnostics Diagnostics => _diagnostics;

        /// <summary>
        /// true の間、受信したデータグラムの送信元を記録し、<see cref="CurrentRemoteEndPoint"/> で読めるようにする。
        /// 送信元ごとにヒープ確保が起きるので、対応表を要求する必要がある間だけ有効にする。
        /// </summary>
        public bool CaptureRemoteEndPoints
        {
            get => _captureRemoteEndPoints;
            set
            {
                _captureRemoteEndPoints = value;
                if (_receiveLoop != null)
                {
                    _receiveLoop.CaptureRemoteEndPoints = value;
                }
            }
        }

        /// <summary>
        /// 今 <see cref="IOscResolvedMessageHandler"/> に渡しているメッセージが入っていたデータグラムの送信元。
        /// ハンドラの呼び出し中だけ有効で、送信元を記録していなかったときは null。
        /// </summary>
        public EndPoint CurrentRemoteEndPoint => _currentRemoteEndPoint;

        /// <summary>受信ソケットから <paramref name="remote"/> へデータグラムを送る。受信中でない、または送れなければ false。</summary>
        public bool TrySendDatagram(byte[] buffer, int length, EndPoint remote)
        {
            return _receiveLoop != null && _receiveLoop.IsRunning && _receiveLoop.TrySendTo(buffer, length, remote);
        }
        public OscReceiveOptions ReceiveOptions { get => _receiveOptions; set => _receiveOptions = value; }

        public void SetResolvedMessageHandler(IOscResolvedMessageHandler handler)
        {
            _resolvedMessageHandler = handler;
            if (handler != null && _messageFilter != null)
                Debug.LogWarning("[OscReceiver] resolved handler is set; the legacy message filter is ignored.");
        }

        public void SetGazeAddresses(IReadOnlyList<string> addresses)
        {
            _gazeAddresses = addresses;
            RebuildTable();
        }

        public void SetMessageFilter(Func<uOSC.Message, bool> filter)
        {
            _messageFilter = filter;
        }

        /// <summary>
        /// OscReceiver を初期化する。
        /// OscDoubleBuffer とマッピング情報を設定する。
        /// </summary>
        /// <param name="buffer">受信データ書き込み先のダブルバッファ。</param>
        /// <param name="mappings">OSC アドレスマッピング配列。</param>
        public void Initialize(
            OscDoubleBuffer buffer,
            OscMapping[] mappings,
            OscBundleAccumulator bundleAccumulator = null,
            BundleInterpretationMode bundleMode = BundleInterpretationMode.IndividualMessage,
            ITimeProvider timeProvider = null)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (mappings == null)
                throw new ArgumentNullException(nameof(mappings));

            _buffer = buffer;
            _bundleAccumulator = bundleAccumulator;
            _bundleMode = bundleMode;
            _timeProvider = timeProvider;
            _mappings = mappings;
            RebuildTable();
            _diagnostics = _diagnostics ?? new OscReceiveDiagnostics();
            if (_ring == null || _ring.SlotBytes != _receiveOptions.DatagramSlotBytes || _ring.SlotCount != _receiveOptions.DatagramSlotCount)
            {
                _ring = new OscDatagramRing(_receiveOptions, _diagnostics);
                _drainBuffer = new OscDrainBuffer(_receiveOptions);
                _receiveLoop = new OscUdpReceiveLoop(_ring, _diagnostics)
                {
                    TableProvider = GetTable,
                    CaptureRemoteEndPoints = _captureRemoteEndPoints
                };
            }
            _initialized = true;
        }

        /// <summary>
        /// OscConfiguration からマッピングを取得して初期化する。
        /// </summary>
        /// <param name="buffer">受信データ書き込み先のダブルバッファ。</param>
        /// <param name="config">OSC 設定（ポート番号・マッピング含む）。</param>
        public void Initialize(OscDoubleBuffer buffer, OscConfiguration config)
        {
            _port = config.ReceivePort;
            var mappingSpan = config.Mapping.Span;
            var mappings = new OscMapping[mappingSpan.Length];
            for (int i = 0; i < mappingSpan.Length; i++)
            {
                mappings[i] = mappingSpan[i];
            }
            Initialize(buffer, mappings);
        }

        /// <summary>
        /// 受信サーバーを開始する。
        /// 設定ポートが使用中の場合は警告ログで通知し、設定ポートのまま待ち受けを試みる。
        /// 別のポートへの自動繰り上げはしない（送信側が知らないポートで黙って待ち受ける事故を防ぐため。HID-426）。
        /// </summary>
        public void StartReceiving()
        {
            if (!_initialized)
            {
                Debug.LogError("[FacialControl] OscReceiver が初期化されていません。Initialize() を先に呼び出してください。");
                return;
            }

            // 稼働中の再呼び出しで自分自身の bind を「使用中」と誤検知し、ポートが移動してしまうのを防ぐ。
            if (IsRunning)
            {
                return;
            }

            // このアプリ内の別の受信が同じポートを開いていれば、ソケットを共有して全員が受ける（HID-420）。
            if (!OscUdpPortHub.IsPortOpen(_port) && !OscPortResolver.IsPortAvailable(_port))
            {
                Debug.LogWarning(
                    $"[FacialControl] OSC 受信ポート {_port} は使用中です。他のアプリが" +
                    $"占有している間は受信できません。占有しているものを止めるか、送信側と受信側のポートを別の番号に変えてください。");
            }

            _activePort = _port;
            _receiveLoop.Start(_port, _receiveOptions);
        }

        /// <summary>
        /// 受信サーバーを停止する。
        /// </summary>
        public void StopReceiving()
        {
            _receiveLoop?.Stop();
        }

        /// <summary>
        /// 受信スレッドがコミットしたデータグラムをメインスレッドでドレインし、適用する。
        /// <see cref="Update"/> から毎フレーム呼ばれる。テストから直接呼んでもよい。
        /// </summary>
        public void PumpReceived()
        {
            if (!_initialized || _ring == null || _drainBuffer == null) return;
            _ring.Drain(_drainBuffer);
            if (_drainBuffer.DatagramCount != 0)
                _diagnostics.IncrementAppliedDatagramsBy(_drainBuffer.DatagramCount);
            for (int i = 0; i < _drainBuffer.RecordCount; i++)
            {
                ref readonly OscResolvedMessage resolved = ref _drainBuffer.GetRecord(i);
                _currentRemoteEndPoint = _drainBuffer.GetRemoteEndPoint(i);
                try
                {
                    Apply(_drainBuffer.GetView(i), in resolved);
                }
                finally
                {
                    _currentRemoteEndPoint = null;
                }
            }
            WarnDiagnostics();
            ReportReceiveLoopFault();
        }

        private void Update()
        {
            PumpReceived();
        }

        private void ReportReceiveLoopFault()
        {
            if (_receiveLoop != null && _receiveLoop.TryTakeFault(out Exception fault))
            {
                Debug.LogError("[OscReceiver] OSC 受信ポート " + _activePort + " の受信スレッドで例外が発生しました: " + fault);
            }
        }

        private OscAddressKeyTable GetTable() => System.Threading.Volatile.Read(ref _table);

        private void Apply(in OscMessageView view, in OscResolvedMessage resolved)
        {
            OscAddressKeyTable table = GetTable();
            if (resolved.TableVersion != table.Version)
            {
                _diagnostics.IncrementStaleRecords();
                return;
            }

            if (_resolvedMessageHandler != null)
            {
                if (!_resolvedMessageHandler.HandleIncomingOscMessage(in view, in resolved)) return;
            }
            if (!resolved.HasFloat) return;
            if (resolved.MappingIndex >= 0)
            {
                if (_bundleMode == BundleInterpretationMode.AtomicSwap && _bundleAccumulator != null)
                    _bundleAccumulator.RecordBundleMessage(resolved.TimestampKey, resolved.MappingIndex,
                        resolved.FloatValue, GetCurrentTimeSeconds());
                else
                    _buffer.Write(resolved.MappingIndex, resolved.FloatValue);
            }
            if (resolved.ListenerSlot >= 0 && resolved.ListenerSlot < _listenerSlots.Length)
            {
                try { _listenerSlots[resolved.ListenerSlot]?.Invoke(resolved.FloatValue); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        private void WarnDiagnostics()
        {
            if (_diagnostics.DroppedDatagramCount != 0 && _diagnostics.TryMarkWarning(OscDiagnosticWarning.DroppedDatagram))
                Debug.LogWarning("[OscReceiver] OSC 受信ポート " + _activePort + " でデータグラムを破棄しました。件数: " + _diagnostics.DroppedDatagramCount);
            if (_diagnostics.OversizedDatagramCount != 0 && _diagnostics.TryMarkWarning(OscDiagnosticWarning.OversizedDatagram))
                Debug.LogWarning("[OscReceiver] OSC 受信ポート " + _activePort + " で oversized データグラムを破棄しました。件数: " + _diagnostics.OversizedDatagramCount);
            if (_diagnostics.TruncatedDatagramCount != 0 && _diagnostics.TryMarkWarning(OscDiagnosticWarning.TruncatedDatagram))
                Debug.LogWarning("[OscReceiver] OSC 受信ポート " + _activePort + " で要素を切り捨てました。件数: " + _diagnostics.TruncatedDatagramCount);
            if (_diagnostics.MalformedElementCount != 0 && _diagnostics.TryMarkWarning(OscDiagnosticWarning.MalformedElement))
                Debug.LogWarning("[OscReceiver] OSC 受信ポート " + _activePort + " で不正要素をスキップしました。件数: " + _diagnostics.MalformedElementCount);
        }

        /// <summary>
        /// uOSC 互換 facade。<see cref="uOSC.Message"/> をワイヤ形式へ直列化し、
        /// UDP 経路と同じパーサー・分類器・適用処理を同期的に通す。
        /// テスト用にも public として公開。
        /// </summary>
        /// <remarks>
        /// リングは受信スレッドが <c>Socket.Receive</c> 中もスロットを予約し続ける SPSC 構造のため、
        /// メインスレッドから <see cref="OscDatagramRing.CommitExternal"/> しても予約競合で破棄される。
        /// facade はリングを経由せず、メインスレッド所有の scratch 上で解析・分類して直接適用する。
        /// </remarks>
        /// <param name="message">受信した OSC メッセージ。</param>
        public void HandleOscMessage(uOSC.Message message)
        {
            if (!_initialized || _buffer == null)
                return;

            if (string.IsNullOrEmpty(message.address))
                return;

            if (_messageFilter != null)
            {
                bool shouldContinue;
                try
                {
                    shouldContinue = _messageFilter.Invoke(message);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    return;
                }

                if (!shouldContinue)
                {
                    return;
                }
            }

            int requiredLength = OscMessageSerializer.GetRequiredLength(message);
            if (requiredLength <= 0 || requiredLength > ushort.MaxValue)
                return;

            _facadeScratch ??= new byte[ushort.MaxValue];
            _facadeRecords ??= new OscResolvedMessage[FacadeRecordCapacity];
            if (!OscMessageSerializer.TryWrite(message, _facadeScratch, out int length))
                return;

            OscAddressKeyTable table = GetTable();
            int count = OscMessageClassifier.ParseAndClassify(
                new ReadOnlySpan<byte>(_facadeScratch, 0, length), table, _facadeRecords, _diagnostics);
            for (int i = 0; i < count; i++)
            {
                ref readonly OscResolvedMessage resolved = ref _facadeRecords[i];
                var reader = new OscPacketReader(
                    new ReadOnlySpan<byte>(_facadeScratch, resolved.ElementOffset, resolved.ElementLength));
                if (!reader.TryReadNext(out OscMessageView element))
                    continue;

                var view = new OscMessageView(element.Address, element.TypeTags, element.Arguments,
                    element.Element, resolved.TimestampKey, resolved.ElementOffset);
                Apply(in view, in resolved);
            }

            WarnDiagnostics();
        }

        /// <summary>
        /// 任意 OSC アドレスに対する float リスナーを登録する。
        /// 受信スレッドからコールバックされるため、ハンドラ側でスレッドセーフな書込みを行うこと。
        /// 同一 (address, listener) を重複登録した場合は multicast 結合される。
        /// </summary>
        /// <param name="address">購読する OSC アドレス（完全一致）。</param>
        /// <param name="listener">受信時に invoke される delegate。</param>
        /// <exception cref="ArgumentException"><paramref name="address"/> が null/空。</exception>
        /// <exception cref="ArgumentNullException"><paramref name="listener"/> が null。</exception>
        public void RegisterAnalogListener(string address, Action<float> listener)
        {
            if (string.IsNullOrEmpty(address))
                throw new ArgumentException("address は null/空にできません。", nameof(address));
            if (listener == null)
                throw new ArgumentNullException(nameof(listener));

            lock (_analogListenersLock)
            {
                if (_analogListeners == null)
                {
                    _analogListeners = new Dictionary<string, Action<float>>(StringComparer.Ordinal);
                }

                if (_analogListeners.TryGetValue(address, out var existing))
                {
                    _analogListeners[address] = (Action<float>)Delegate.Combine(existing, listener);
                }
                else
                {
                    _analogListeners[address] = listener;
                }
            }
            RebuildListenerSlotsAndTable();
        }

        /// <summary>
        /// 登録済みの analog listener を解除する。
        /// 未登録または既に解除済みの (address, listener) を渡しても例外にはならない。
        /// </summary>
        /// <param name="address">登録時と同じ OSC アドレス。</param>
        /// <param name="listener">登録時と同じ delegate 参照。</param>
        public void UnregisterAnalogListener(string address, Action<float> listener)
        {
            if (string.IsNullOrEmpty(address) || listener == null)
                return;

            lock (_analogListenersLock)
            {
                if (_analogListeners == null)
                    return;

                if (_analogListeners.TryGetValue(address, out var existing))
                {
                    var updated = (Action<float>)Delegate.Remove(existing, listener);
                    if (updated == null)
                    {
                        _analogListeners.Remove(address);
                    }
                    else
                    {
                        _analogListeners[address] = updated;
                    }
                }
            }
            RebuildListenerSlotsAndTable();
        }

        private double GetCurrentTimeSeconds()
        {
            return _timeProvider != null ? _timeProvider.UnscaledTimeSeconds : Time.unscaledTimeAsDouble;
        }

        /// <summary>
        /// OSC アドレスから BlendShape 名を抽出する。
        /// VRChat 形式（/avatar/parameters/{name}）に対応。
        /// </summary>
        /// <param name="address">OSC アドレス。</param>
        /// <returns>抽出された BlendShape 名。パターンに一致しない場合は null。</returns>
        public static string ExtractBlendShapeName(string address)
        {
            if (string.IsNullOrEmpty(address))
                return null;

            if (address.StartsWith(VRChatAddressPrefix, StringComparison.Ordinal))
            {
                string name = address.Substring(VRChatAddressPrefix.Length);
                return name.Length > 0 ? name : null;
            }

            return null;
        }

        private void OnEnable()
        {
            if (_autoStart && _initialized)
            {
                StartReceiving();
            }
        }

        private void OnDisable()
        {
            StopReceiving();
        }

        private void RebuildTable()
        {
            if (_mappings == null) return;
            int version = GetTable().Version + 1;
            var builder = new OscAddressKeyTable.Builder(_utf8Pool)
                .SetMappings(_mappings)
                .SetGazeAddresses(_gazeAddresses)
                .SetListenerAddresses(_listenerAddresses);
            OscAddressKeyTable newTable = builder.Build(version);
            System.Threading.Volatile.Write(ref _table, newTable);
        }

        private void RebuildListenerSlotsAndTable()
        {
            lock (_analogListenersLock)
            {
                _listenerAddresses = new string[_analogListeners?.Count ?? 0];
                _listenerSlots = new Action<float>[_listenerAddresses.Length];
                if (_analogListeners != null)
                {
                    int i = 0;
                    foreach (var pair in _analogListeners)
                    {
                        _listenerAddresses[i] = pair.Key;
                        _listenerSlots[i++] = pair.Value;
                    }
                }
            }
            RebuildTable();
        }

        private void OnDestroy()
        {
            _receiveLoop?.Dispose();
            _receiveLoop = null;
        }
    }
}
