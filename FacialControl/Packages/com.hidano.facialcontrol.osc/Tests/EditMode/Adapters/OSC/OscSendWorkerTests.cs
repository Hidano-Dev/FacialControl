using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Testing;
using NUnit.Framework;

namespace Hidano.FacialControl.Osc.Tests.EditMode.Adapters.OSC
{
    /// <summary>
    /// <see cref="OscSendWorker"/>（送信スレッド）の受け渡しを確かめる（HID-421）。
    /// 送信が詰まってもメインスレッドが待たないこと、追いつかないときは古いフレームを捨てて最新を送ること。
    /// 実スレッドを使うので Medium。待ちはすべてイベントで行い、時間の長さには頼らない。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class OscSendWorkerTests : SizedTestFixture
    {
        private const int WaitMilliseconds = 5000;

        private static readonly IPEndPoint Endpoint = new IPEndPoint(IPAddress.Loopback, 9000);

        private readonly List<OscSendWorker> _workers = new List<OscSendWorker>();
        private readonly List<GatedDatagramSender> _senders = new List<GatedDatagramSender>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _senders.Count; i++)
            {
                _senders[i].Open();
            }

            for (int i = 0; i < _workers.Count; i++)
            {
                _workers[i].Dispose();
            }

            _senders.Clear();
            _workers.Clear();
        }

        [Test]
        public void CommitFrame_SenderBlocked_ReturnsWithoutWaitingForSend()
        {
            GatedDatagramSender sender = CreateSender(blocked: true);
            OscSendWorker worker = CreateWorker(sender, out _);

            Commit(worker, 1);
            Assert.That(sender.WaitUntilSendStarted(WaitMilliseconds), Is.True, "送信スレッドが送り始める。");

            // 送信は門で止まったまま。メインスレッドの次のフレームの受け渡しは待たずに戻る。
            Commit(worker, 2);
            Assert.That(sender.CompletedCount, Is.Zero, "送信はまだ終わっていない。");
        }

        [Test]
        public void CommitFrame_WhileSending_DropsOlderPendingFrameAndSendsLatest()
        {
            GatedDatagramSender sender = CreateSender(blocked: true);
            OscSendWorker worker = CreateWorker(sender, out OscSendDiagnostics diagnostics);

            Commit(worker, 1);
            Assert.That(sender.WaitUntilSendStarted(WaitMilliseconds), Is.True);
            Commit(worker, 2);
            Commit(worker, 3);
            Commit(worker, 4);

            sender.Open();
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);

            Assert.That(sender.SentFirstBytes(), Is.EqualTo(new byte[] { 1, 4 }), "送信中のフレームの次は、最新のフレームだけを送る。");
            Assert.That(diagnostics.SubmittedFrameCount, Is.EqualTo(4));
            Assert.That(diagnostics.DroppedFrameCount, Is.EqualTo(2));
            Assert.That(diagnostics.SentFrameCount, Is.EqualTo(2));
        }

        [Test]
        public void CommitFrame_MultiplePackets_SendsAllPacketsOfFrameInOrderToEndpoint()
        {
            GatedDatagramSender sender = CreateSender(blocked: false);
            OscSendWorker worker = CreateWorker(sender, out OscSendDiagnostics diagnostics);

            worker.BeginFrame(Endpoint);
            worker.AddPacket(new byte[] { 10, 11 }, 2);
            worker.AddPacket(new byte[] { 20, 21, 22, 23 }, 3);
            worker.CommitFrame();
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);

            IReadOnlyList<GatedDatagramSender.SentDatagram> sent = sender.Sent;
            Assert.That(sent.Count, Is.EqualTo(2));
            Assert.That(sent[0].Data, Is.EqualTo(new byte[] { 10, 11 }));
            Assert.That(sent[1].Data, Is.EqualTo(new byte[] { 20, 21, 22 }));
            Assert.That(sent[0].Endpoint, Is.SameAs(Endpoint));
            Assert.That(diagnostics.SentDatagramCount, Is.EqualTo(2));
        }

        [Test]
        public void AddPacket_CallerReusesBuffer_SendsCopiedBytes()
        {
            GatedDatagramSender sender = CreateSender(blocked: true);
            OscSendWorker worker = CreateWorker(sender, out _);
            var buffer = new byte[] { 7, 7, 7 };

            worker.BeginFrame(Endpoint);
            worker.AddPacket(buffer, buffer.Length);
            worker.CommitFrame();
            buffer[0] = 99;

            sender.Open();
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);
            Assert.That(sender.Sent[0].Data, Is.EqualTo(new byte[] { 7, 7, 7 }), "渡した後に呼び出し側が書き換えても、渡した時点の内容を送る。");
        }

        [Test]
        public void CommitFrame_NoPackets_DoesNotSubmitFrame()
        {
            GatedDatagramSender sender = CreateSender(blocked: false);
            OscSendWorker worker = CreateWorker(sender, out OscSendDiagnostics diagnostics);

            worker.BeginFrame(Endpoint);
            worker.CommitFrame();
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);

            Assert.That(diagnostics.SubmittedFrameCount, Is.Zero);
            Assert.That(sender.Sent.Count, Is.Zero);
        }

        [Test]
        public void SendFails_RecordsErrorAndKeepsSendingLaterFrames()
        {
            GatedDatagramSender sender = CreateSender(blocked: false);
            sender.FailNextSend = true;
            OscSendWorker worker = CreateWorker(sender, out OscSendDiagnostics diagnostics);

            Commit(worker, 1);
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);
            Commit(worker, 2);
            Assert.That(worker.WaitForIdle(WaitMilliseconds), Is.True);

            Assert.That(diagnostics.SendErrorCount, Is.EqualTo(1));
            Assert.That(sender.SentFirstBytes(), Is.EqualTo(new byte[] { 2 }), "失敗の後も送信スレッドは止まらない。");
        }

        [Test]
        public void IdleWork_NoFrames_RunsPeriodicallyOnSendThread()
        {
            GatedDatagramSender sender = CreateSender(blocked: false);
            using var ran = new CountdownEvent(3);
            int mainThreadId = Thread.CurrentThread.ManagedThreadId;
            int idleThreadId = mainThreadId;
            var worker = new OscSendWorker(
                sender,
                () =>
                {
                    idleThreadId = Thread.CurrentThread.ManagedThreadId;
                    if (!ran.IsSet)
                    {
                        ran.Signal();
                    }
                },
                new OscSendDiagnostics(),
                nameof(OscSendWorkerTests),
                idleIntervalMilliseconds: 1);
            _workers.Add(worker);

            Assert.That(ran.Wait(WaitMilliseconds), Is.True, "フレームが来なくても、あいまの仕事（対応表要求への返信）をする。");
            worker.Stop();
            Assert.That(idleThreadId, Is.Not.EqualTo(mainThreadId));
        }

        [Test]
        public void Stop_ThenCommitFrame_DoesNotSend()
        {
            GatedDatagramSender sender = CreateSender(blocked: false);
            OscSendWorker worker = CreateWorker(sender, out OscSendDiagnostics diagnostics);

            worker.Stop();
            Commit(worker, 1);

            Assert.That(diagnostics.SubmittedFrameCount, Is.Zero);
            Assert.That(sender.Sent.Count, Is.Zero);
        }

        private GatedDatagramSender CreateSender(bool blocked)
        {
            var sender = new GatedDatagramSender(blocked);
            _senders.Add(sender);
            return sender;
        }

        private OscSendWorker CreateWorker(GatedDatagramSender sender, out OscSendDiagnostics diagnostics)
        {
            diagnostics = new OscSendDiagnostics();
            var worker = new OscSendWorker(sender, idleWork: null, diagnostics, nameof(OscSendWorkerTests));
            _workers.Add(worker);
            return worker;
        }

        private static void Commit(OscSendWorker worker, byte marker)
        {
            worker.BeginFrame(Endpoint);
            worker.AddPacket(new[] { marker }, 1);
            worker.CommitFrame();
        }

        /// <summary>
        /// 門が閉じている間は Send の中で止まる <see cref="IDatagramSender"/>。OS の送信が詰まった状態を作る。
        /// 送信スレッドから呼ばれるので、記録はロックの中で行う。
        /// </summary>
        private sealed class GatedDatagramSender : IDatagramSender, IFakeDependency
        {
            private readonly object _lock = new object();
            private readonly ManualResetEventSlim _gate;
            private readonly ManualResetEventSlim _sendStarted = new ManualResetEventSlim(false);
            private readonly List<SentDatagram> _sent = new List<SentDatagram>();

            public GatedDatagramSender(bool blocked)
            {
                _gate = new ManualResetEventSlim(!blocked);
            }

            public bool FailNextSend { get; set; }

            public int CompletedCount
            {
                get
                {
                    lock (_lock)
                    {
                        return _sent.Count;
                    }
                }
            }

            public IReadOnlyList<SentDatagram> Sent
            {
                get
                {
                    lock (_lock)
                    {
                        return _sent.ToArray();
                    }
                }
            }

            public void Send(byte[] buffer, int length, IPEndPoint endpoint)
            {
                _sendStarted.Set();
                _gate.Wait();
                if (FailNextSend)
                {
                    FailNextSend = false;
                    throw new InvalidOperationException("simulated send failure");
                }

                var copy = new byte[length];
                Buffer.BlockCopy(buffer, 0, copy, 0, length);
                lock (_lock)
                {
                    _sent.Add(new SentDatagram(copy, endpoint));
                }
            }

            public bool WaitUntilSendStarted(int timeoutMilliseconds) => _sendStarted.Wait(timeoutMilliseconds);

            public void Open() => _gate.Set();

            public byte[] SentFirstBytes()
            {
                IReadOnlyList<SentDatagram> sent = Sent;
                var bytes = new byte[sent.Count];
                for (int i = 0; i < sent.Count; i++)
                {
                    bytes[i] = sent[i].Data[0];
                }

                return bytes;
            }

            public readonly struct SentDatagram
            {
                public SentDatagram(byte[] data, IPEndPoint endpoint)
                {
                    Data = data;
                    Endpoint = endpoint;
                }

                public byte[] Data { get; }

                public IPEndPoint Endpoint { get; }
            }
        }
    }
}
