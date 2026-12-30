using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEngine;

namespace Hidano.FacialControl.Tests.PlayMode.Adapters.OSC
{
    /// <summary>
    /// <see cref="OscSender"/> の送信がメインスレッドを止めないことの再発防止テスト（HID-421）。
    /// 実機では、ブロードキャストへの <c>sendto</c> 1 回が約 4ms かかり、メインスレッドの同期送信のせいで
    /// 送信側が 10fps 前後まで落ちた。送信 1 回が数十 ms 詰まる <see cref="IDatagramSender"/> に差し替えても、
    /// メインスレッドの送信呼び出しは待たされないことを確かめる。
    /// </summary>
    [TestFixture]
    [MediumTest]
    public sealed class OscSenderSendThreadTests : SizedTestFixture
    {
        private const int PortBase = 19960;
        private const string Endpoint = "127.0.0.1";
        private const int WaitMilliseconds = 5000;
        private const string StartedAtUnixMs = "1700000000000";

        private static readonly OscMapping[] Mappings =
        {
            new OscMapping("/avatar/parameters/Smile", "Smile", "emotion"),
            new OscMapping("/avatar/parameters/Angry", "Angry", "emotion"),
        };

        private static readonly byte[] SenderUuidBytes = Guid.NewGuid().ToByteArray();
        private static int s_nextPort = PortBase;

        private readonly List<GameObject> _objects = new List<GameObject>();
        private readonly List<SlowDatagramSender> _senders = new List<SlowDatagramSender>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _senders.Count; i++)
            {
                _senders[i].Release();
            }

            for (int i = 0; i < _objects.Count; i++)
            {
                if (_objects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_objects[i]);
                }
            }

            _senders.Clear();
            _objects.Clear();
        }

        [Test]
        public void SendBundle_SenderBlocksUntilReleased_DoesNotBlockMainThread()
        {
            OscSender sender = CreateConfiguredSender();
            SlowDatagramSender datagrams = CreateDatagramSender(blockUntilReleased: true, delayMilliseconds: 0);
            sender.SetBundleSender(datagrams);

            // 送信は門で止まったまま戻らない。同期送信なら、ここで固まる。
            SendFrame(sender, 0.1f);
            Assert.That(datagrams.WaitUntilSendStarted(WaitMilliseconds), Is.True, "送信スレッドが送り始める。");
            SendFrame(sender, 0.2f);
            SendFrame(sender, 0.3f);

            Assert.That(datagrams.CompletedCount, Is.Zero, "送信はまだ終わっていないが、メインスレッドは戻っている。");
            Assert.That(sender.SendDiagnostics.DroppedFrameCount, Is.EqualTo(1), "追いつかないフレームは捨てて最新だけを残す。");

            datagrams.Release();
            Assert.That(sender.WaitForPendingSends(WaitMilliseconds), Is.True);
            Assert.That(datagrams.CompletedCount, Is.EqualTo(2), "送信中だったフレームと、最新のフレーム。");
            Assert.That(sender.SendDiagnostics.SentFrameCount, Is.EqualTo(2));
        }

        [Test]
        public void SendBundle_EachSendTakesTensOfMilliseconds_MainThreadTimeDoesNotGrow()
        {
            const int DelayMilliseconds = 40;
            const int FrameCount = 10;
            OscSender sender = CreateConfiguredSender();
            SlowDatagramSender datagrams = CreateDatagramSender(blockUntilReleased: false, DelayMilliseconds);
            sender.SetBundleSender(datagrams);
            SendFrame(sender, 0f);
            Assert.That(sender.WaitForPendingSends(WaitMilliseconds), Is.True, "送信スレッドを作っておく。");

            var stopwatch = Stopwatch.StartNew();
            for (int frame = 0; frame < FrameCount; frame++)
            {
                SendFrame(sender, frame / (float)FrameCount);
            }

            stopwatch.Stop();

            // 同期送信なら 40ms × 10 フレーム = 400ms 以上かかる。送信スレッドへ渡すだけなら 1 回分にも届かない。
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(DelayMilliseconds * FrameCount / 2),
                "メインスレッドの送信呼び出しが、OS の送信の詰まりに比例して伸びない。");
            Assert.That(sender.WaitForPendingSends(WaitMilliseconds), Is.True);
            Assert.That(sender.SendDiagnostics.DroppedFrameCount, Is.GreaterThan(0));
            Assert.That(sender.SendDiagnostics.MaxFrameSendMilliseconds, Is.GreaterThanOrEqualTo(DelayMilliseconds * 0.5),
                "フレーム 1 つの送信時間を診断値で読める。");
        }

        private OscSender CreateConfiguredSender()
        {
            var obj = new GameObject(nameof(OscSenderSendThreadTests));
            _objects.Add(obj);
            var sender = obj.AddComponent<OscSender>();
            sender.Configure(Endpoint, s_nextPort++, Mappings);
            Assert.That(sender.IsRunning, Is.True, "前提: 送信を開始している。");
            return sender;
        }

        private SlowDatagramSender CreateDatagramSender(bool blockUntilReleased, int delayMilliseconds)
        {
            var datagrams = new SlowDatagramSender(blockUntilReleased, delayMilliseconds);
            _senders.Add(datagrams);
            return datagrams;
        }

        private static void SendFrame(OscSender sender, float value)
        {
            sender.SendBundle(SenderUuidBytes, StartedAtUnixMs, new[] { value, 1f - value }, Mappings.Length);
        }

        /// <summary>
        /// OS の送信が詰まった状態を作る <see cref="IDatagramSender"/>。門が閉じている間、または
        /// 指定の時間だけ Send の中で止まる。送信スレッドから呼ばれる。
        /// </summary>
        private sealed class SlowDatagramSender : IDatagramSender
        {
            private readonly ManualResetEventSlim _gate;
            private readonly ManualResetEventSlim _sendStarted = new ManualResetEventSlim(false);
            private readonly int _delayMilliseconds;
            private int _completed;

            public SlowDatagramSender(bool blockUntilReleased, int delayMilliseconds)
            {
                _gate = new ManualResetEventSlim(!blockUntilReleased);
                _delayMilliseconds = delayMilliseconds;
            }

            public int CompletedCount => Volatile.Read(ref _completed);

            public void Send(byte[] buffer, int length, IPEndPoint endpoint)
            {
                _sendStarted.Set();
                _gate.Wait();
                if (_delayMilliseconds > 0)
                {
                    Thread.Sleep(_delayMilliseconds);
                }

                Interlocked.Increment(ref _completed);
            }

            public bool WaitUntilSendStarted(int timeoutMilliseconds) => _sendStarted.Wait(timeoutMilliseconds);

            public void Release() => _gate.Set();
        }
    }
}
