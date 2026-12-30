using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Domain.Interfaces;
using Hidano.FacialControl.Domain.Models;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Adapters.OSC
{
    /// <summary>
    /// Play 中のドメインリロード（Recompile And Continue Playing）を越えた <see cref="OscSender"/> の再発防止テスト（HID-603）。
    /// </summary>
    /// <remarks>
    /// Unity はリロードのとき、シリアライズできる型の private フィールドを <c>[SerializeField]</c> が無くても持ち越す。
    /// 直す前は「初期化済み」の印と uOscClient への参照だけが残り、bundle の組み立て器（シリアライズできない）は
    /// null に戻っていたので、リロード後の OnEnable で送信を再開し、アドレス表付きの SendBundle が
    /// NullReferenceException を出していた。直した後は、持ち越したアドレス表から作り直して送信できる状態に戻る。
    /// テストからは本物のリロードを起こせないので、<see cref="OscReceiverDomainReloadTests"/> と同じく
    /// 「Unity が持ち越すフィールド」だけを作りたてのコンポーネントへ写して同じ状態を作る。
    /// 本物のリロードでは GameObject と uOscClient はそのまま残り、古い OscSender の OnDestroy は呼ばれないので、
    /// 写し先は同じ GameObject に足し、写し元は後始末をさせずに消す。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class OscSenderDomainReloadTests : SizedTestFixture
    {
        private const int PortBase = 19880;
        private const string Endpoint = "127.0.0.1";
        private static int s_nextPort = PortBase;

        private static readonly OscMapping[] Mappings =
        {
            new OscMapping("/avatar/parameters/Smile", "Smile", "emotion"),
        };

        private static readonly byte[] SenderUuidBytes = Guid.NewGuid().ToByteArray();
        private const string StartedAtUnixMs = "1700000000000";

        private readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _objects.Count; i++)
            {
                if (_objects[i] != null)
                {
                    UnityEngine.Object.DestroyImmediate(_objects[i]);
                }
            }
            _objects.Clear();
        }

        [Test]
        public void OnEnable_AfterDomainReload_RestoresSendableState()
        {
            int port = s_nextPort++;
            OscSender original = CreateConfiguredSender(port);

            OscSender reloaded = SimulateDomainReload(original);

            LogAssert.NoUnexpectedReceived();
            Assert.IsTrue(reloaded.IsInitialized, "設定し直さなくても送信できる状態に戻る。");
            Assert.IsTrue(reloaded.IsConfigured);
            Assert.AreEqual(Mappings.Length, reloaded.MappingCount);
            Assert.IsTrue(reloaded.IsRunning);
            Assert.AreEqual(port, reloaded.Port, "[SerializeField] のポートはリロードを越えて残る。");
        }

        [Test]
        public void SendBundle_AfterDomainReload_SendsWithoutError()
        {
            OscSender original = CreateConfiguredSender(s_nextPort++);
            OscSender reloaded = SimulateDomainReload(original);
            var datagrams = new CountingDatagramSender();
            reloaded.SetBundleSender(datagrams);

            byte[][] addressUtf8 = { System.Text.Encoding.UTF8.GetBytes(Mappings[0].OscAddress) };
            // 送信は送信スレッドが行い、追いつかないフレームは捨てるので、1 つずつ送り終えるのを待つ（HID-421）。
            Assert.DoesNotThrow(() => reloaded.SendBundle(
                SenderUuidBytes, StartedAtUnixMs, new[] { 0.5f }, 1), "設定時のアドレス表で送る。");
            Assert.IsTrue(reloaded.WaitForPendingSends(5000));
            Assert.DoesNotThrow(() => reloaded.SendBundle(
                SenderUuidBytes, StartedAtUnixMs, addressUtf8, new[] { 0.5f }, 1), "呼び出し側のアドレス表で送る。");
            Assert.IsTrue(reloaded.WaitForPendingSends(5000));

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(2, datagrams.SendCount, "bundle 1 つが 1 datagram に収まる。");
        }

        [Test]
        public void Configure_AfterDomainReload_ReusesCarriedClient()
        {
            int port = s_nextPort++;
            OscSender original = CreateConfiguredSender(port);
            OscSender reloaded = SimulateDomainReload(original);

            // 持ち主（OscSenderAdapterBinding や利用側のスクリプト）がリロード後に設定し直す場合。
            reloaded.Configure(Endpoint, port, Mappings);

            LogAssert.NoUnexpectedReceived();
            Assert.IsTrue(reloaded.IsRunning);
            Assert.AreEqual(1, reloaded.GetComponents<uOSC.uOscClient>().Length,
                "持ち越した uOscClient を使い直し、新しく足さない。");
            Assert.DoesNotThrow(() => reloaded.SendBundle(
                SenderUuidBytes, StartedAtUnixMs, new[] { 0.5f }, 1));
        }

        [UnityTest]
        public IEnumerator OnDestroy_AfterDomainReload_DestroysCarriedClient()
        {
            OscSender original = CreateConfiguredSender(s_nextPort++);
            OscSender reloaded = SimulateDomainReload(original);
            GameObject host = reloaded.gameObject;

            UnityEngine.Object.DestroyImmediate(reloaded);
            // Play 中の OnDestroy は uOscClient を Object.Destroy で消すので、破棄はフレームの終わりに起きる。
            yield return null;

            Assert.AreEqual(0, host.GetComponents<uOSC.uOscClient>().Length,
                "リロード前に作った uOscClient が孤児として残らない。");
        }

        private sealed class CountingDatagramSender : IDatagramSender
        {
            private int _sendCount;

            // 送信スレッドから呼ばれる。
            public int SendCount => System.Threading.Volatile.Read(ref _sendCount);

            public void Send(byte[] buffer, int length, IPEndPoint endpoint)
            {
                System.Threading.Interlocked.Increment(ref _sendCount);
            }
        }

        private OscSender CreateConfiguredSender(int port)
        {
            var obj = new GameObject("OscSenderDomainReloadTest");
            _objects.Add(obj);
            var sender = obj.AddComponent<OscSender>();
            sender.Configure(Endpoint, port, Mappings);
            Assert.IsTrue(sender.IsRunning, "前提: リロード前は送信中。");
            Assert.AreEqual(1, obj.GetComponents<uOSC.uOscClient>().Length, "前提: uOscClient は 1 つ。");
            return sender;
        }

        /// <summary>
        /// ドメインリロードを模擬する。Unity と同じ順に、OnDisable → 作り直し（フィールド初期化子が走る）→
        /// 持ち越すフィールドの復元 → OnEnable を起こし、リロード後のコンポーネントを返す。
        /// </summary>
        private static OscSender SimulateDomainReload(OscSender original)
        {
            GameObject host = original.gameObject;
            host.SetActive(false);

            // 非アクティブな GameObject に足すと、アクティブにするまで OnEnable が呼ばれない。
            var reloaded = host.AddComponent<OscSender>();
            CopyFieldsCarriedAcrossDomainReload(original, reloaded);

            // 古い managed インスタンスはリロードで消えるだけで、OnDestroy の後始末（uOscClient の破棄）は走らない。
            DetachUnityObjectReferences(original);
            UnityEngine.Object.DestroyImmediate(original);

            host.SetActive(true);
            return reloaded;
        }

        private const BindingFlags InstanceFields =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        // private フィールドを reflection で読むのは、リロード後の状態を作る準備のためだけ。
        // 名前では掴まず Unity の持ち越し規則で選ぶので、フィールドの改名や追加で書き直す必要は無い。
        private static void CopyFieldsCarriedAcrossDomainReload(OscSender from, OscSender to)
        {
            foreach (FieldInfo field in typeof(OscSender).GetFields(InstanceFields))
            {
                if (IsCarriedAcrossDomainReload(field))
                {
                    // Unity は値を複製して戻すが、ここでは参照を写すだけで足りる。
                    field.SetValue(to, field.GetValue(from));
                }
            }
        }

        private static void DetachUnityObjectReferences(OscSender sender)
        {
            foreach (FieldInfo field in typeof(OscSender).GetFields(InstanceFields))
            {
                if (!field.IsStatic && !field.IsInitOnly && typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                {
                    field.SetValue(sender, null);
                }
            }
        }

        // Unity がリロードで持ち越すのは、static / readonly / [NonSerialized] でなく、型がシリアライズできるフィールド。
        private static bool IsCarriedAcrossDomainReload(FieldInfo field)
        {
            if (field.IsStatic || field.IsInitOnly || field.IsLiteral || field.IsNotSerialized)
            {
                return false;
            }

            Type type = field.FieldType;
            if (type.IsArray)
            {
                return type.GetArrayRank() == 1 && IsSerializableElement(type.GetElementType());
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                return IsSerializableElement(type.GetGenericArguments()[0]);
            }
            return IsSerializableElement(type);
        }

        private static bool IsSerializableElement(Type type)
        {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string))
            {
                return true;
            }
            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
            {
                return true;
            }

            // 残りは [Serializable] の付いた自作の class / struct だけ（System.* の型・delegate・interface・ジェネリックは対象外）。
            bool isSystemType = type.Namespace != null
                && (type.Namespace == "System" || type.Namespace.StartsWith("System.", StringComparison.Ordinal));
            return type.IsSerializable
                && !isSystemType
                && !type.IsAbstract
                && !type.IsInterface
                && !type.IsGenericType
                && !typeof(Delegate).IsAssignableFrom(type);
        }
    }
}
