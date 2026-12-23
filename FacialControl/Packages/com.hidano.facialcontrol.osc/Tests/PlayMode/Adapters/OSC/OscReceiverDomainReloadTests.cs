using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Domain.Models;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Tests.PlayMode.Adapters.OSC
{
    /// <summary>
    /// Play 中のドメインリロード（Recompile And Continue Playing）を越えた <see cref="OscReceiver"/> の再発防止テスト。
    /// </summary>
    /// <remarks>
    /// 実機の症状（HID-506）: Play 中に define を変えて再コンパイルさせると、
    /// <c>OscReceiver.OnEnable → StartReceiving</c> で NullReferenceException が出た。
    /// Unity はリロードのとき、シリアライズできる型の private フィールドを <c>[SerializeField]</c> が無くても持ち越すので、
    /// 「初期化済み」の印だけが残り、受信ループ（シリアライズできない）は null に戻っていた。
    /// テストからは本物のリロードを起こせないので、作りたてのコンポーネントへ
    /// 「Unity が持ち越すフィールド」だけを写して同じ状態を作る。
    /// </remarks>
    [TestFixture]
    [MediumTest]
    public class OscReceiverDomainReloadTests : SizedTestFixture
    {
        private const int PortBase = 19840;
        private static int s_nextPort = PortBase;

        private readonly List<GameObject> _objects = new List<GameObject>();
        private OscDoubleBuffer _buffer;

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

            if (_buffer != null)
            {
                _buffer.Dispose();
                _buffer = null;
            }
        }

        [Test]
        public void OnEnable_AfterDomainReload_StaysStoppedWithoutError()
        {
            int port = s_nextPort++;
            OscReceiver original = CreateRunningReceiver(port);

            OscReceiver reloaded = SimulateDomainReload(original);

            // 例外は Unity が握ってログにするので、ログで判定する。
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(port, reloaded.Port, "[SerializeField] のポートはリロードを越えて残る。");
            Assert.IsFalse(reloaded.IsRunning, "初期化し直されるまで受信を始めない。");
        }

        [Test]
        public void Initialize_AfterDomainReload_RestartsReceiving()
        {
            int port = s_nextPort++;
            OscReceiver original = CreateRunningReceiver(port);
            OscReceiver reloaded = SimulateDomainReload(original);

            // リロード後は、持ち主（OscReceiverHost や利用側のスクリプト）が初期化し直す。
            reloaded.Initialize(_buffer, Array.Empty<OscMapping>());
            reloaded.StartReceiving();

            LogAssert.NoUnexpectedReceived();
            Assert.IsTrue(reloaded.IsRunning);
            Assert.AreEqual(port, reloaded.ActivePort);
        }

        private OscReceiver CreateRunningReceiver(int port)
        {
            var obj = new GameObject("OscReceiverDomainReloadTest");
            _objects.Add(obj);
            var receiver = obj.AddComponent<OscReceiver>();
            receiver.Port = port;
            _buffer = new OscDoubleBuffer(0);
            receiver.Initialize(_buffer, Array.Empty<OscMapping>());
            receiver.StartReceiving();
            Assert.IsTrue(receiver.IsRunning, "前提: リロード前は受信中。");
            return receiver;
        }

        /// <summary>
        /// ドメインリロードを模擬する。Unity と同じ順に、OnDisable → 作り直し（フィールド初期化子が走る）→
        /// 持ち越すフィールドの復元 → OnEnable を起こし、リロード後のコンポーネントを返す。
        /// </summary>
        private OscReceiver SimulateDomainReload(OscReceiver original)
        {
            original.gameObject.SetActive(false);

            // 非アクティブな GameObject に足すと、アクティブにするまで OnEnable が呼ばれない。
            var reloadedObj = new GameObject("OscReceiverDomainReloadTest(Reloaded)");
            _objects.Add(reloadedObj);
            reloadedObj.SetActive(false);
            var reloaded = reloadedObj.AddComponent<OscReceiver>();
            CopyFieldsCarriedAcrossDomainReload(original, reloaded);

            UnityEngine.Object.DestroyImmediate(original.gameObject);
            reloadedObj.SetActive(true);
            return reloaded;
        }

        // private フィールドを reflection で読むのは、リロード後の状態を作る準備のためだけ。
        // 名前では掴まず Unity の持ち越し規則で選ぶので、フィールドの改名や追加で書き直す必要は無い。
        private static void CopyFieldsCarriedAcrossDomainReload(OscReceiver from, OscReceiver to)
        {
            const BindingFlags Flags =
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (FieldInfo field in typeof(OscReceiver).GetFields(Flags))
            {
                if (IsCarriedAcrossDomainReload(field))
                {
                    // Unity は値を複製して戻すが、ここでは参照を写すだけで足りる。
                    field.SetValue(to, field.GetValue(from));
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
