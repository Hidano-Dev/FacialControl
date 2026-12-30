using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;
using UnityEngine;
using uOSC;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// BlendShape 値を OSC で送信する。bundle と値フレームは <see cref="OscSendWorker"/>（送信スレッド）へ渡し、
    /// メインスレッドは OS の送信（<c>sendto</c>）を待たない（HID-421）。送信が追いつかなければ古いフレームを捨てる。
    /// 送信用ソケットに届いた対応表要求への返信も送信スレッドで行う。
    /// bundle と値フレームの送信（<see cref="SendBundle(byte[], string, byte[][], float[], int, bool)"/> /
    /// <see cref="SendIndexedFrame"/>）は、1 フレームに 1 回、そのフレームに送るものをまとめて渡す
    /// （名前つきアドレスと値フレームを両方送るなら <c>includeIndexedValues: true</c>）。同じ OscSender に
    /// 1 フレームに 2 回渡すと、送信が追いつかない間は後のほうだけが送られる。
    /// 名前つきアドレスの個別送信（<see cref="SendAll"/> / <see cref="SendSingle"/>）は uOscClient の内部スレッドで送る。
    /// </summary>
    public class OscSender : MonoBehaviour
    {
        private static readonly byte[] SenderIdentityAddressUtf8 =
            Encoding.UTF8.GetBytes(SenderIdentity.OscAddress);

        [SerializeField]
        private string _endpoint = "127.0.0.1";

        [SerializeField]
        private int _port = OscConfiguration.DefaultSendPort;

        [SerializeField]
        private bool _autoStart = true;

        // Play 中のドメインリロード（Recompile And Continue Playing）で Unity は、bool・int・string・配列・
        // UnityEngine.Object への参照など、シリアライズできる型の private フィールドを [SerializeField] が無くても持ち越す。
        // 持ち越すのは次の 4 つだけにし、リロード後の OnEnable（RestoreAfterDomainReload）で残りを作り直して
        // 「送信できる状態」に戻す（HID-603。受信側は HID-506）。
        // - _client: StartSending で同じ GameObject に足した uOscClient。持ち越さないと、誰も破棄しない
        //   uOscClient が孤児として残る。
        // - _initialized / _configured / _oscAddresses: Initialize / Configure 済みの印とアドレス表。
        //   ここから UTF-8 のアドレス表と bundle の組み立て器を作り直す。
        // それ以外の実行時状態には、すべて [NonSerialized] を付ける。付けないと、bundle の組み立て器などが
        // null に戻ったまま「初期化済み」の印だけが残り、SendBundle が NullReferenceException を出す。
        // 値フレーム（ConfigureIndexedFrame）の設定は作り直さない。必要なら作った側が設定し直す。
        private uOSC.uOscClient _client;
        private bool _initialized;
        private bool _configured;

        [NonSerialized] private UdpDatagramSender _udpBundleSender;
        [NonSerialized] private IDatagramSender _bundleSenderOverride;
        [NonSerialized] private IPEndPoint _bundleEndpoint;
        [NonSerialized] private string _bundleEndpointAddress;
        [NonSerialized] private int _bundleEndpointPort;
        [NonSerialized] private OscBundleBuilder _bundleBuilder;
        [NonSerialized] private bool _sending;

        // マッピング情報: インデックス → OSC アドレス
        private string[] _oscAddresses;
        [NonSerialized] private byte[][] _oscAddressUtf8;

        // マッピング情報を保持
        [NonSerialized] private OscMapping[] _mappings;

        // 値フレーム（/_facialcontrol/values）と対応表要求への返信。ConfigureIndexedFrame で設定する。
        [NonSerialized] private OscFrameLayout _indexedLayout;
        [NonSerialized] private float[] _indexedSlotValues;
        [NonSerialized] private readonly OscLayoutReplier _layoutReplier = new OscLayoutReplier();

        // 送信スレッド。送信先のソケット（または差し替えた IDatagramSender）ごとに 1 つ。最初の送信で作る。
        [NonSerialized] private OscSendWorker _sendWorker;
        [NonSerialized] private readonly OscSendDiagnostics _sendDiagnostics = new OscSendDiagnostics();

        /// <summary>
        /// 送信先エンドポイント（IP アドレス / host）。
        /// </summary>
        public string Endpoint
        {
            get => _endpoint;
            set => _endpoint = value;
        }

        /// <summary>
        /// 送信先ポート番号。
        /// </summary>
        public int Port
        {
            get => _port;
            set => _port = value;
        }

        /// <summary>
        /// クライアントが稼働中かどうか。
        /// </summary>
        public bool IsRunning => _client != null && _client.isRunning;

        /// <summary>uOSC client owned by this sender after StartSending.</summary>
        public uOSC.uOscClient Client => _client;

        /// <summary>
        /// 初期化済みかどうか。
        /// </summary>
        public bool IsInitialized => _initialized;

        /// <summary>
        /// <see cref="Configure(string, int, OscMapping[])"/> が呼ばれて送信開始済みなら true。
        /// </summary>
        public bool IsConfigured => _configured;

        /// <summary>
        /// マッピング数（送信対象の BlendShape 数）。
        /// </summary>
        public int MappingCount => _oscAddresses != null ? _oscAddresses.Length : 0;

        /// <summary>
        /// 送信スレッドの診断値（捨てたフレーム数・フレーム 1 つの送信時間など）。
        /// 捨てたフレームが増える、送信時間が長いときは OS の送信が詰まっている。
        /// </summary>
        public OscSendDiagnostics SendDiagnostics => _sendDiagnostics;

        /// <summary><see cref="ConfigureIndexedFrame"/> で設定した対応表（未設定なら null）。テスト/診断用。</summary>
        internal OscFrameLayout IndexedLayout => _indexedLayout;

        /// <summary>
        /// 値フレーム（<c>/_facialcontrol/values</c>）で送る対応表と slot の値の置き場を設定する。
        /// <paramref name="slotValues"/> は参照を保持し、送信のたびに先頭 <see cref="OscFrameLayout.SlotCount"/> 個を送る
        /// （呼び出し側が毎フレーム書き換える）。対応表はここで 1 回だけチャンクのメッセージに変換し、
        /// <paramref name="senderUuid"/> 宛ての対応表要求に返す。
        /// </summary>
        public void ConfigureIndexedFrame(Guid senderUuid, OscFrameLayout layout, float[] slotValues)
        {
            if (layout == null)
                throw new ArgumentNullException(nameof(layout));
            if (slotValues == null)
                throw new ArgumentNullException(nameof(slotValues));
            if (slotValues.Length < layout.SlotCount)
                throw new ArgumentException("Slot value buffer is shorter than the layout slot count.", nameof(slotValues));

            OscFrameLayoutEntry[] entries = layout.ToEntries();
            OscFrameLayoutChunk[] chunks = OscIndexedFrameCodec.SplitLayout(entries, OscIndexedFrameCodec.DefaultMaxMessageBytes);
            if (chunks.Length > OscIndexedFrameCodec.MaxLayoutChunkCount)
            {
                Debug.LogWarning(
                    $"[OscSender] 対応表のチャンク数 {chunks.Length} が上限 {OscIndexedFrameCodec.MaxLayoutChunkCount} を超えるため、値フレームを送りません。");
                ClearIndexedFrame();
                return;
            }

            var messages = new byte[chunks.Length][];
            for (int i = 0; i < chunks.Length; i++)
            {
                messages[i] = OscIndexedFrameCodec.WriteLayoutMessage(layout.Version, i, chunks.Length, entries, chunks[i]);
            }

            _indexedLayout = layout;
            _indexedSlotValues = slotValues;
            _layoutReplier.Configure(senderUuid, layout.Version, messages);
        }

        /// <summary>値フレームの送信と対応表要求への返信をやめる。</summary>
        public void ClearIndexedFrame()
        {
            _indexedLayout = null;
            _indexedSlotValues = null;
            _layoutReplier.Clear();
        }

        /// <summary>
        /// 送信元識別と値フレーム（<c>/_facialcontrol/values</c>）だけを同じ timestamp で組み立て、送信スレッドへ渡す。
        /// 送信を待たずに戻る。対応表要求への返信は送信スレッドが行う。
        /// <see cref="ConfigureIndexedFrame"/> の前、または送信を開始していなければ何もしない。ヒープ確保をしない
        /// （送信スレッドを作る最初の 1 回と、パケットの置き場を広げるときを除く）。
        /// </summary>
        public void SendIndexedFrame(byte[] senderUuidBytes, string startedAtUnixMs)
        {
            if (!_initialized || _client == null || !_client.isRunning || _indexedLayout == null)
                return;

            if (senderUuidBytes == null || senderUuidBytes.Length != SenderIdentity.UuidByteLength)
                return;

            if (string.IsNullOrEmpty(startedAtUnixMs))
                return;

            ulong timestamp = Timestamp.Now.value;
            int packetCount = _bundleBuilder.BuildIndexedValuesPackets(
                timestamp,
                SenderIdentityAddressUtf8,
                senderUuidBytes,
                startedAtUnixMs,
                _indexedLayout.Version,
                new ReadOnlySpan<float>(_indexedSlotValues, 0, _indexedLayout.SlotCount));

            SubmitPackets(packetCount);
        }

        /// <summary>
        /// OscSender を初期化する。
        /// マッピング情報から OSC アドレスのルックアップテーブルを構築する。
        /// </summary>
        /// <param name="mappings">OSC アドレスマッピング配列。</param>
        public void Initialize(OscMapping[] mappings)
        {
            Initialize(mappings, addressUtf8: null);
        }

        public void Initialize(OscMapping[] mappings, byte[][] addressUtf8)
        {
            if (mappings == null)
                throw new ArgumentNullException(nameof(mappings));

            if (addressUtf8 != null && addressUtf8.Length != mappings.Length)
                throw new ArgumentException("Address byte table length must match mapping length.", nameof(addressUtf8));

            _mappings = mappings;
            _oscAddresses = new string[mappings.Length];
            _oscAddressUtf8 = new byte[mappings.Length][];
            for (int i = 0; i < mappings.Length; i++)
            {
                _oscAddresses[i] = mappings[i].OscAddress;
                _oscAddressUtf8[i] = addressUtf8 != null && addressUtf8[i] != null
                    ? addressUtf8[i]
                    : Encoding.UTF8.GetBytes(_oscAddresses[i]);
            }

            if (_bundleBuilder == null)
            {
                _bundleBuilder = new OscBundleBuilder();
            }

            _initialized = true;
        }

        /// <summary>
        /// OscConfiguration から初期化する。
        /// </summary>
        /// <param name="config">OSC 設定（ポート番号・マッピング含む）。</param>
        public void Initialize(OscConfiguration config)
        {
            _port = config.SendPort;
            var mappingSpan = config.Mapping.Span;
            var mappings = new OscMapping[mappingSpan.Length];
            for (int i = 0; i < mappingSpan.Length; i++)
            {
                mappings[i] = mappingSpan[i];
            }
            Initialize(mappings);
        }

        /// <summary>
        /// エンドポイント・ポート・マッピングをまとめて設定し、送信を開始する。
        /// AdapterBinding 経路から <c>ctx.HostGameObject.AddComponent&lt;OscSender&gt;()</c> 後に呼び出す統合 API。
        /// </summary>
        public void Configure(string endpoint, int port, OscMapping[] mappings)
        {
            Configure(endpoint, port, mappings, addressUtf8: null);
        }

        /// <summary>
        /// エンドポイント・ポート・マッピング（+ 事前構築済み UTF-8 アドレス table）をまとめて設定し、送信を開始する。
        /// </summary>
        public void Configure(string endpoint, int port, OscMapping[] mappings, byte[][] addressUtf8)
        {
            if (mappings == null) throw new ArgumentNullException(nameof(mappings));

            _endpoint = endpoint;
            _port = port;
            Initialize(mappings, addressUtf8);
            StartSending();
            _configured = true;
        }

        /// <summary>
        /// 送信を開始する。uOscClient を起動する。
        /// </summary>
        public void StartSending()
        {
            if (!_initialized)
            {
                Debug.LogError("[FacialControl] OscSender が初期化されていません。Initialize() を先に呼び出してください。");
                return;
            }

            if (_sending)
                return;

            EnsureClient();
            EnsureBundleClient();
            _client.address = _endpoint;
            _client.port = _port;

            // uOscClient は OnEnable で自動的に StartClient を呼ぶため、
            // enabled を制御してライフサイクルを管理する
            if (!_client.isRunning)
            {
                _client.StartClient();
            }
            _sending = true;
        }

        /// <summary>
        /// 送信を停止する。uOscClient を停止する。
        /// </summary>
        public void StopSending()
        {
            if (_client != null && _client.isRunning)
            {
                _client.StopClient();
            }

            CloseBundleClient();
            _sending = false;
        }

        /// <summary>
        /// 全 BlendShape 値を OSC メッセージとして送信する。
        /// 各マッピングに対応する OSC アドレスに float 値を送信する。
        /// uOscClient の内部キューに追加され、別スレッドで非同期送信される。
        /// </summary>
        /// <param name="values">送信する BlendShape 値の配列。マッピングと同じ長さが必要。</param>
        public void SendAll(float[] values)
        {
            if (!_initialized || _client == null || !_client.isRunning)
                return;

            if (values == null)
                return;

            int count = Math.Min(values.Length, _oscAddresses.Length);
            for (int i = 0; i < count; i++)
            {
                _client.Send(_oscAddresses[i], values[i]);
            }
        }

        /// <summary>
        /// 送信元識別ヘッダと BlendShape 値群を 1 つの OSC bundle として送信する。
        /// </summary>
        public void SendBundle(SenderIdentity identity, float[] values, int count)
        {
            SendBundle(
                identity.Uuid.ToByteArray(),
                identity.StartedAtUnixMs.ToString(CultureInfo.InvariantCulture),
                values,
                count);
        }

        /// <summary>
        /// 事前構築済みの送信元識別 payload と BlendShape 値群を 1 つの OSC bundle として送信する。
        /// </summary>
        public void SendBundle(
            byte[] senderUuidBytes,
            string startedAtUnixMs,
            float[] values,
            int count)
        {
            SendBundle(
                senderUuidBytes,
                startedAtUnixMs,
                _oscAddressUtf8,
                values,
                count);
        }

        /// <summary>
        /// Sends a frame bundle using a caller-provided address table. This is used when the
        /// current frame contains a compact subset of the configured sender mappings.
        /// </summary>
        public void SendBundle(
            byte[] senderUuidBytes,
            string startedAtUnixMs,
            byte[][] addressUtf8,
            float[] values,
            int count)
        {
            SendBundle(
                senderUuidBytes,
                startedAtUnixMs,
                addressUtf8,
                values,
                count,
                includeIndexedValues: false);
        }

        /// <summary>
        /// frame bundle を組み立て、送信スレッドへ渡す。<paramref name="includeIndexedValues"/> が true で
        /// <see cref="ConfigureIndexedFrame"/> 済みなら、同じ timestamp の値フレームのパケットを後ろに足す。
        /// </summary>
        public void SendBundle(
            byte[] senderUuidBytes,
            string startedAtUnixMs,
            byte[][] addressUtf8,
            float[] values,
            int count,
            bool includeIndexedValues)
        {
            if (!_initialized || _client == null || !_client.isRunning)
                return;

            if (senderUuidBytes == null || senderUuidBytes.Length != SenderIdentity.UuidByteLength)
                return;

            if (string.IsNullOrEmpty(startedAtUnixMs) || addressUtf8 == null || values == null)
                return;

            int messageCount = Math.Min(Math.Min(Math.Max(count, 0), values.Length), addressUtf8.Length);
            ulong timestamp = Timestamp.Now.value;
            int packetCount = _bundleBuilder.BuildFrameBundle(
                timestamp,
                SenderIdentityAddressUtf8,
                senderUuidBytes,
                startedAtUnixMs,
                addressUtf8,
                values,
                messageCount);

            SendFramePackets(packetCount, timestamp, senderUuidBytes, startedAtUnixMs, includeIndexedValues);
        }

        private void SendFramePackets(
            int packetCount,
            ulong timestamp,
            byte[] senderUuidBytes,
            string startedAtUnixMs,
            bool includeIndexedValues)
        {
            bool sendIndexed = includeIndexedValues && _indexedLayout != null;
            if (sendIndexed)
            {
                packetCount = _bundleBuilder.AppendIndexedValuesPackets(
                    timestamp,
                    SenderIdentityAddressUtf8,
                    senderUuidBytes,
                    startedAtUnixMs,
                    _indexedLayout.Version,
                    new ReadOnlySpan<float>(_indexedSlotValues, 0, _indexedLayout.SlotCount));
            }

            SubmitPackets(packetCount);
        }

        /// <summary>
        /// 組み立てたパケットを送信スレッドの置き場へ写して渡す。OS の送信は待たない。
        /// </summary>
        private void SubmitPackets(int packetCount)
        {
            EnsureBundleClient();
            OscSendWorker worker = EnsureSendWorker();
            worker.BeginFrame(_bundleEndpoint);
            for (int i = 0; i < packetCount; i++)
            {
                OscBundlePacket packet = _bundleBuilder.GetPacket(i);
                worker.AddPacket(packet.Buffer, packet.Length);
            }

            worker.CommitFrame();
        }

        /// <summary>
        /// 指定インデックスの BlendShape 値を単一の OSC メッセージとして送信する。
        /// </summary>
        /// <param name="index">マッピングインデックス。</param>
        /// <param name="value">送信する値。</param>
        public void SendSingle(int index, float value)
        {
            if (!_initialized || _client == null || !_client.isRunning)
                return;

            if (index < 0 || index >= _oscAddresses.Length)
                return;

            _client.Send(_oscAddresses[index], value);
        }

        private void OnEnable()
        {
            if (!_initialized)
                return;

            RestoreAfterDomainReload();
            if (_autoStart)
            {
                StartSending();
            }
        }

        /// <summary>
        /// Play 中のドメインリロードで null に戻った派生状態を、持ち越したアドレス表から作り直す。
        /// リロードでなければ（通常の無効化 → 有効化）何もしない。
        /// </summary>
        private void RestoreAfterDomainReload()
        {
            if (_oscAddresses == null)
            {
                _initialized = false;
                _configured = false;
                return;
            }

            if (_oscAddressUtf8 == null || _oscAddressUtf8.Length != _oscAddresses.Length)
            {
                _oscAddressUtf8 = new byte[_oscAddresses.Length][];
                for (int i = 0; i < _oscAddresses.Length; i++)
                {
                    _oscAddressUtf8[i] = Encoding.UTF8.GetBytes(_oscAddresses[i] ?? string.Empty);
                }
            }

            if (_bundleBuilder == null)
            {
                _bundleBuilder = new OscBundleBuilder();
            }
        }

        private void OnDisable()
        {
            StopSending();
        }

        private void EnsureClient()
        {
            if (_client != null)
                return;

            // Each OscSender owns a client so multiple sender hosts on one GameObject stay independent.
            _client = gameObject.AddComponent<uOSC.uOscClient>();
            _client.StopClient();
        }

        private void EnsureBundleClient()
        {
            if (_bundleEndpoint == null ||
                _bundleEndpointPort != _port ||
                !string.Equals(_bundleEndpointAddress, _endpoint, StringComparison.Ordinal))
            {
                IPAddress ipAddress = ResolveIpAddress(_endpoint);
                IPEndPoint endpoint = new IPEndPoint(ipAddress, _port);

                if (_udpBundleSender != null && _udpBundleSender.AddressFamily != ipAddress.AddressFamily)
                {
                    CloseBundleClient();
                }

                _bundleEndpoint = endpoint;
                _bundleEndpointAddress = _endpoint;
                _bundleEndpointPort = _port;
            }

            if (_bundleSenderOverride == null && _udpBundleSender == null)
            {
                _udpBundleSender = new UdpDatagramSender(_bundleEndpoint.AddressFamily);
            }
        }

        /// <summary>
        /// bundle 送信に使う <see cref="IDatagramSender"/> を差し替える（テスト用）。
        /// 差し替え中は UDP ソケットを開かない。<c>null</c> を渡すと既定の <see cref="UdpDatagramSender"/> に戻る。
        /// 送信先エンドポイントの解決（<see cref="EnsureBundleClient"/>）は差し替え後も同じ経路で行われる。
        /// </summary>
        internal void SetBundleSender(IDatagramSender sender)
        {
            StopSendWorker();
            _bundleSenderOverride = sender;
            if (sender != null && _udpBundleSender != null)
            {
                _udpBundleSender.Dispose();
                _udpBundleSender = null;
            }
        }

        /// <summary>
        /// 渡したフレームを送信スレッドが送り終えるまで待つ（テスト用）。送信スレッドが無ければすぐ true。
        /// </summary>
        internal bool WaitForPendingSends(int timeoutMilliseconds)
        {
            OscSendWorker worker = _sendWorker;
            return worker == null || worker.WaitForIdle(timeoutMilliseconds);
        }

        /// <summary>
        /// 今の送信先（<see cref="UdpDatagramSender"/> か、<see cref="SetBundleSender"/> で差し替えたもの）で送る
        /// 送信スレッドを返す。送信先が変わっていれば作り直す。対応表要求への返信は、自分のソケットで送るときだけ行う
        /// （差し替え中はソケットが無い）。
        /// </summary>
        private OscSendWorker EnsureSendWorker()
        {
            IDatagramSender sender = _bundleSenderOverride ?? (IDatagramSender)_udpBundleSender;
            if (_sendWorker != null && ReferenceEquals(_sendWorker.Sender, sender))
            {
                return _sendWorker;
            }

            StopSendWorker();
            UdpDatagramSender socket = _bundleSenderOverride == null ? _udpBundleSender : null;
            OscLayoutReplier replier = _layoutReplier;
            OscSendDiagnostics diagnostics = _sendDiagnostics;
            Action idleWork = null;
            if (socket != null)
            {
                idleWork = () => replier.Pump(socket, diagnostics);
            }

            _sendWorker = new OscSendWorker(sender, idleWork, diagnostics, $"OscSender {_endpoint}:{_port}");
            return _sendWorker;
        }

        private void StopSendWorker()
        {
            OscSendWorker worker = _sendWorker;
            _sendWorker = null;
            worker?.Stop();
        }

        private static IPAddress ResolveIpAddress(string address)
        {
            if (IPAddress.TryParse(address, out IPAddress parsed))
            {
                return parsed;
            }

            IPAddress[] addresses = Dns.GetHostAddresses(address);
            for (int i = 0; i < addresses.Length; i++)
            {
                if (addresses[i].AddressFamily == AddressFamily.InterNetwork)
                {
                    return addresses[i];
                }
            }

            if (addresses.Length > 0)
            {
                return addresses[0];
            }

            throw new ArgumentException($"OSC endpoint address '{address}' could not be resolved.", nameof(address));
        }

        private void CloseBundleClient()
        {
            // 送信スレッドがソケットを使い終えてから閉じる。
            StopSendWorker();
            if (_udpBundleSender != null)
            {
                _udpBundleSender.Dispose();
                _udpBundleSender = null;
            }

            _bundleEndpoint = null;
            _bundleEndpointAddress = null;
            _bundleEndpointPort = 0;
        }

        private void OnDestroy()
        {
            StopSending();
            if (_bundleBuilder != null)
            {
                _bundleBuilder.Dispose();
                _bundleBuilder = null;
            }

            // OscSenderHost 統合に伴い、本クラスが gameObject.AddComponent で生やした
            // uOscClient のライフサイクル管理も担う。同 GameObject 上に追加した uOscClient を破棄して
            // socket close を保証する。
            if (_client != null)
            {
                if (UnityEngine.Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(_client);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(_client);
                }
                _client = null;
            }

            _configured = false;
        }
    }
}
