using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Debug = UnityEngine.Debug;

namespace Hidano.FacialControl.Adapters.OSC
{
    /// <summary>
    /// 送信用ソケットに届いた対応表要求（<c>/_facialcontrol/layout_request</c>）に、対応表のチャンクを返す。
    /// <see cref="Pump"/> は送信スレッド（<see cref="OscSendWorker"/> のあいまの仕事）だけが呼ぶ。
    /// 返す対応表はメインスレッドが <see cref="Configure"/> / <see cref="Clear"/> で差し替える
    /// （書き換えない値の組をまるごと入れ替えるので、送信スレッドは読み始めた組を最後まで使う）。
    /// </summary>
    internal sealed class OscLayoutReplier
    {
        // チャンク番号を上限（MaxLayoutChunkCount）まで並べた要求も読める大きさ。
        private const int RequestBufferBytes = 24 * 1024;
        private const int MaxRequestsPerPump = 16;

        private readonly List<int> _requestChunkIndices = new List<int>();
        private byte[] _requestBuffer;
        private Layout _layout;
        private int _chunkSendBudget;

        /// <summary>
        /// 返す対応表を設定する（メインスレッド）。<paramref name="chunkMessages"/> は書き換えないこと。
        /// </summary>
        public void Configure(Guid senderUuid, int version, byte[][] chunkMessages)
        {
            if (chunkMessages == null)
            {
                throw new ArgumentNullException(nameof(chunkMessages));
            }

            Volatile.Write(ref _layout, new Layout(senderUuid, version, chunkMessages));
        }

        /// <summary>対応表要求に返すのをやめる（メインスレッド）。</summary>
        public void Clear()
        {
            Volatile.Write(ref _layout, null);
        }

        /// <summary>
        /// <paramref name="socket"/> に届いた対応表要求を読み、要求元へ対応表のチャンクを返す。返信した要求の数を返す。
        /// 自分の送信元 UUID 宛てで、バージョンが今の対応表と一致するか未知（0）の要求だけに返す
        /// （違うバージョンの要求は、受信側が新しい値フレームを見て要求し直す）。
        /// 1 回で読む要求は <see cref="MaxRequestsPerPump"/> 件まで、返すチャンクは合計で対応表 1 つ分まで
        /// （同じ要求内の重複したチャンク番号は 1 回だけ返す）。返しきれなかった要求は、受信側の再要求で拾う。
        /// 要求が届いていなければヒープ確保をしない。
        /// </summary>
        public int Pump(UdpDatagramSender socket, OscSendDiagnostics diagnostics)
        {
            Layout layout = Volatile.Read(ref _layout);
            if (layout == null || socket == null)
            {
                return 0;
            }

            _requestBuffer ??= new byte[RequestBufferBytes];
            _chunkSendBudget = layout.ChunkMessages.Length;
            int answered = 0;
            for (int i = 0; i < MaxRequestsPerPump && _chunkSendBudget > 0; i++)
            {
                if (!socket.TryReceive(_requestBuffer, out int length, out IPEndPoint remote))
                {
                    break;
                }

                if (TryAnswer(layout, new ReadOnlySpan<byte>(_requestBuffer, 0, length), remote, socket, diagnostics))
                {
                    answered++;
                }
            }

            return answered;
        }

        private bool TryAnswer(
            Layout layout,
            ReadOnlySpan<byte> datagram,
            IPEndPoint remote,
            UdpDatagramSender socket,
            OscSendDiagnostics diagnostics)
        {
            var reader = new OscPacketReader(datagram);
            bool answered = false;
            while (reader.TryReadNext(out OscMessageView message))
            {
                if (!OscIndexedFrameCodec.IsLayoutRequestAddress(message.Address))
                {
                    continue;
                }

                if (!OscIndexedFrameCodec.TryReadLayoutRequestMessage(
                        in message, out Guid senderUuid, out int version, _requestChunkIndices))
                {
                    continue;
                }

                if (senderUuid != layout.SenderUuid)
                {
                    continue;
                }

                if (version != OscFrameLayoutVersion.Unknown && version != layout.Version)
                {
                    continue;
                }

                SendChunks(layout, remote, socket, diagnostics);
                answered = true;
            }

            return answered;
        }

        private void SendChunks(Layout layout, IPEndPoint remote, UdpDatagramSender socket, OscSendDiagnostics diagnostics)
        {
            byte[][] messages = layout.ChunkMessages;
            if (_requestChunkIndices.Count == 0)
            {
                for (int i = 0; i < messages.Length && _chunkSendBudget > 0; i++)
                {
                    SendChunk(messages[i], remote, socket, diagnostics);
                }

                return;
            }

            bool[] sent = layout.SentInPump;
            Array.Clear(sent, 0, sent.Length);
            for (int i = 0; i < _requestChunkIndices.Count && _chunkSendBudget > 0; i++)
            {
                int chunkIndex = _requestChunkIndices[i];
                if (chunkIndex < 0 || chunkIndex >= messages.Length || sent[chunkIndex])
                {
                    continue;
                }

                sent[chunkIndex] = true;
                SendChunk(messages[chunkIndex], remote, socket, diagnostics);
            }
        }

        private void SendChunk(byte[] message, IPEndPoint remote, UdpDatagramSender socket, OscSendDiagnostics diagnostics)
        {
            _chunkSendBudget--;
            try
            {
                socket.Send(message, message.Length, remote);
                diagnostics?.IncrementSentDatagrams();
            }
            catch (SocketException ex)
            {
                diagnostics?.IncrementSendErrors();
                Debug.LogWarning($"[OscSender] 対応表を {remote} へ返せませんでした: {ex.Message}");
            }
        }

        /// <summary>返す対応表 1 つ。<see cref="SentInPump"/> は送信スレッドだけが使う作業用の印。</summary>
        private sealed class Layout
        {
            public Layout(Guid senderUuid, int version, byte[][] chunkMessages)
            {
                SenderUuid = senderUuid;
                Version = version;
                ChunkMessages = chunkMessages;
                SentInPump = new bool[chunkMessages.Length];
            }

            public Guid SenderUuid { get; }

            public int Version { get; }

            public byte[][] ChunkMessages { get; }

            public bool[] SentInPump { get; }
        }
    }
}
