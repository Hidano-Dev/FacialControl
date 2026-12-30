using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Adapters.AdapterBindings;
using Hidano.FacialControl.Adapters.OSC;
using Hidano.FacialControl.Adapters.Playable;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Hidano.FacialControl.Osc.Tests.EditMode.Adapters.OSC
{
    /// <summary>
    /// Play 中にスクリプトを読み込み直しても（Recompile And Continue Playing）、OSC 受信が壊れないことを、
    /// 本物のドメインリロードで確かめる（HID-604。修正は HID-506）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 送信側と受信側の FacialController を Play 中に置き、実 UDP（127.0.0.1）で値を流した状態で、
    /// テストから Play 中のドメインリロードを 2 回起こす。リロードのたびに次を確かめる。
    /// </para>
    /// <list type="number">
    /// <item>例外（<c>OscReceiver.OnEnable → StartReceiving</c> の NullReferenceException 等）と、受信ポートが「使用中」の警告が出ない。</item>
    /// <item>受信が再開し、送信側の新しい値が受信側の Renderer に届く。</item>
    /// <item><see cref="OscReceiverHost"/> / <see cref="OscReceiver"/> が増えていかない。</item>
    /// </list>
    /// <para>
    /// リロードを越えるとテストの局所変数とフィールドは消えるので、引き継ぐ値は <see cref="SessionState"/> に置き、
    /// シーンのオブジェクトは名前で探し直す。リロードを起こす <c>yield</c> はテスト本体の直下にだけ置く
    /// （テストランナーが続きから再開できるのは、テスト本体の列挙だけのため）。
    /// </para>
    /// <para>
    /// ログはリロードの途中（テストの外）でも出るので、Editor のログファイルを読んで判定する。
    /// </para>
    /// </remarks>
    [TestFixture]
    [MediumTest(600_000)]
    public class OscReceiverRecompileDuringPlayTests : SizedTestFixture
    {
        private const int Port = 19990;
        private const string Endpoint = "127.0.0.1";
        private const string SenderRootName = "OscRecompileDuringPlay_Sender";
        private const string ReceiverRootName = "OscRecompileDuringPlay_Receiver";
        private const string AssetNamePrefix = "OscRecompileDuringPlay_";
        private const string SenderSlug = "osc-sender-recompile";
        private const string ReceiverSlug = "osc-receiver-recompile";
        private const float ValueTolerance = 0.08f;
        private const double ValueTimeoutSeconds = 10.0;

        // Preferences > General > Script Changes While Playing。0 = Recompile And Continue Playing。
        private const string ScriptCompilationDuringPlayPref = "ScriptCompilationDuringPlay";
        private const int RecompileAndContinuePlaying = 0;

        private const string StatePrefix = "Hidano.FacialControl.Osc.Tests.RecompileDuringPlay.";
        private const string StateSavedPref = StatePrefix + "SavedPref";
        private const string StateHadPref = StatePrefix + "HadPref";
        private const string StateLogPath = StatePrefix + "LogPath";
        private const string StateLogOffset = StatePrefix + "LogOffset";
        private const string StateHostCount = StatePrefix + "HostCount";
        private const string StateReceiverCount = StatePrefix + "ReceiverCount";

        // リロードの止めを外したままか。static はドメインリロードで false に戻る（リロード後はテストランナーが止めを掛け直す）ので、
        // 同じドメインで外したまま打ち切られたときだけ true が残る。
        private static bool s_reloadUnlocked;

        [UnityTest]
        public IEnumerator RecompileDuringPlay_Twice_ReceivingResumesWithoutErrorsOrLeftoverComponents()
        {
            SavePreferenceAndAllowRecompileDuringPlay();
            yield return new EnterPlayMode();

            CreateSenderAndReceiver();
            yield return WaitForReceivedValue(phase: 0);
            RecordComponentCountsAndLogOffset();

            yield return new ReloadScriptsDuringPlay();
            yield return WaitForReceivedValue(phase: 1);
            AssertAfterReload(reloadNumber: 1);

            yield return new ReloadScriptsDuringPlay();
            yield return WaitForReceivedValue(phase: 2);
            AssertAfterReload(reloadNumber: 2);
        }

        [UnityTearDown]
        public IEnumerator UnityTearDown()
        {
            // リロードを待つ途中でテストが打ち切られたら、外した止めを戻す（後続のテスト中にリロードが入らないように）。
            if (s_reloadUnlocked)
            {
                s_reloadUnlocked = false;
                EditorApplication.LockReloadAssemblies();
            }

            if (Application.isPlaying)
            {
                yield return new ExitPlayMode();
            }

            foreach (Object leftover in Resources.FindObjectsOfTypeAll<Object>())
            {
                if (leftover != null
                    && leftover.name.StartsWith(AssetNamePrefix, StringComparison.Ordinal)
                    && !EditorUtility.IsPersistent(leftover)
                    && (leftover is Mesh || leftover is ScriptableObject))
                {
                    Object.DestroyImmediate(leftover);
                }
            }

            RestorePreference();
            foreach (string key in new[]
                     {
                         StateSavedPref, StateHadPref, StateLogPath, StateLogOffset, StateHostCount, StateReceiverCount,
                     })
            {
                SessionState.EraseString(key);
                SessionState.EraseInt(key);
                SessionState.EraseBool(key);
            }
        }

        // ---------------------------------------------------------------
        // 準備
        // ---------------------------------------------------------------

        private static void SavePreferenceAndAllowRecompileDuringPlay()
        {
            SessionState.SetBool(StateHadPref, EditorPrefs.HasKey(ScriptCompilationDuringPlayPref));
            SessionState.SetInt(StateSavedPref, EditorPrefs.GetInt(ScriptCompilationDuringPlayPref, RecompileAndContinuePlaying));
            EditorPrefs.SetInt(ScriptCompilationDuringPlayPref, RecompileAndContinuePlaying);
        }

        private static void RestorePreference()
        {
            const int NotSaved = int.MinValue;
            int saved = SessionState.GetInt(StateSavedPref, NotSaved);
            if (saved == NotSaved)
            {
                return;
            }
            if (!SessionState.GetBool(StateHadPref, true))
            {
                EditorPrefs.DeleteKey(ScriptCompilationDuringPlayPref);
                return;
            }
            EditorPrefs.SetInt(ScriptCompilationDuringPlayPref, saved);
        }

        private static void CreateSenderAndReceiver()
        {
            var senderBinding = new OscSenderAdapterBinding
            {
                Slug = SenderSlug,
                SuppressLoopback = false,
            };
            senderBinding.Configure(Endpoint, Port, new[] { OscDomainReloadTestProfileSO.BlendShapeName });

            var receiverBinding = new OscReceiverAdapterBinding
            {
                Slug = ReceiverSlug,
                BundleMode = BundleInterpretationMode.AtomicSwap,
                TargetLayer = OscDomainReloadTestProfileSO.TargetLayerName,
            };
            receiverBinding.Port = Port;

            FacialController sender = CreateController(SenderRootName, isSender: true, senderBinding);
            FacialController receiver = CreateController(ReceiverRootName, isSender: false, receiverBinding);
            sender.Initialize();
            receiver.Initialize();

            Assert.That(sender.IsInitialized, Is.True, "前提: 送信側の FacialController が初期化される。");
            Assert.That(receiver.IsInitialized, Is.True, "前提: 受信側の FacialController が初期化される。");
            Assert.That(receiverBinding.IsStarted, Is.True, "前提: 受信の binding が起動している。");
        }

        private static FacialController CreateController(
            string rootName,
            bool isSender,
            Hidano.FacialControl.Domain.Adapters.AdapterBindingBase binding)
        {
            var profileSo = ScriptableObject.CreateInstance<OscDomainReloadTestProfileSO>();
            profileSo.name = AssetNamePrefix + rootName + "_Profile";
            profileSo.IsSender = isSender;
            profileSo.WritableAdapterBindings.Add(binding);

            var mesh = new Mesh { name = AssetNamePrefix + rootName + "_Mesh" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.AddBlendShapeFrame(
                OscDomainReloadTestProfileSO.BlendShapeName,
                100f,
                new[] { Vector3.zero, Vector3.zero, Vector3.zero },
                null,
                null);

            var root = new GameObject(rootName);
            root.AddComponent<Animator>();
            var meshObject = new GameObject("Mesh");
            meshObject.transform.SetParent(root.transform);
            var renderer = meshObject.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh;

            var controller = root.AddComponent<FacialController>();
            controller.CharacterSO = profileSo;
            controller.SkinnedMeshRenderers = new[] { renderer };
            return controller;
        }

        // ---------------------------------------------------------------
        // 受信の確認
        // ---------------------------------------------------------------

        /// <summary>
        /// 送信側でその段階の表情を出し、受信側の Renderer にその値が届くまで待つ。
        /// 段階ごとに値を変えるので、リロード前に届いた値が残っているだけでは通らない。
        /// </summary>
        private static IEnumerator WaitForReceivedValue(int phase)
        {
            float expected = OscDomainReloadTestProfileSO.PhaseValues[phase];
            FacialController sender = FindController(SenderRootName);
            Assert.That(sender.IsInitialized, Is.True, $"段階 {phase}: 送信側の FacialController が初期化されている。");
            sender.Activate(OscDomainReloadTestProfileSO.CreatePhaseExpression(phase));

            SkinnedMeshRenderer receiverRenderer = FindController(ReceiverRootName).SkinnedMeshRenderers[0];
            double deadline = EditorApplication.timeSinceStartup + ValueTimeoutSeconds;
            float actual = ReadValue(receiverRenderer);
            while (Mathf.Abs(actual - expected) > ValueTolerance && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
                actual = ReadValue(receiverRenderer);
            }

            Assert.That(actual, Is.EqualTo(expected).Within(ValueTolerance),
                $"段階 {phase}: 送信側の値 {expected} が {ValueTimeoutSeconds} 秒以内に受信側の Renderer に届く（受信している）。"
                + DescribeReceivers());
        }

        private static float ReadValue(SkinnedMeshRenderer renderer)
        {
            return renderer.GetBlendShapeWeight(0) / 100f;
        }

        private static void RecordComponentCountsAndLogOffset()
        {
            SessionState.SetInt(StateHostCount, CountAll<OscReceiverHost>());
            SessionState.SetInt(StateReceiverCount, CountAll<OscReceiver>());
            Assert.That(SessionState.GetInt(StateHostCount, 0), Is.GreaterThan(0), "前提: OscReceiverHost がある。");

            string logPath = ResolveEditorLogPath();
            Assert.That(logPath, Is.Not.Null.And.Not.Empty,
                "Editor のログファイルが見つからない（-logFile も Application.consoleLogPath も無い）。リロード中のログを確かめられない。");
            SessionState.SetString(StateLogPath, logPath);
            SessionState.SetString(StateLogOffset, new FileInfo(logPath).Length.ToString());
        }

        private static void AssertAfterReload(int reloadNumber)
        {
            OscReceiverHost host = FindController(ReceiverRootName).GetComponentInChildren<OscReceiverHost>(true);
            Assert.That(host, Is.Not.Null, $"{reloadNumber} 回目のリロード後: 受信側に OscReceiverHost がある。");
            Assert.That(host.Receiver, Is.Not.Null, $"{reloadNumber} 回目のリロード後: OscReceiverHost が OscReceiver を持つ。");
            Assert.That(host.Receiver.IsRunning, Is.True, $"{reloadNumber} 回目のリロード後: 受信している。");
            Assert.That(host.Receiver.ActivePort, Is.EqualTo(Port), $"{reloadNumber} 回目のリロード後: 同じポートで受信している。");

            Assert.That(CountAll<OscReceiverHost>(), Is.EqualTo(SessionState.GetInt(StateHostCount, -1)),
                $"{reloadNumber} 回目のリロード後: OscReceiverHost が増えていない（リロード前の古いものが破棄されている）。" + DescribeReceivers());
            Assert.That(CountAll<OscReceiver>(), Is.EqualTo(SessionState.GetInt(StateReceiverCount, -1)),
                $"{reloadNumber} 回目のリロード後: OscReceiver が増えていない。" + DescribeReceivers());

            List<string> problems = ReadProblemLinesSinceFirstReload();
            Assert.That(problems, Is.Empty,
                $"{reloadNumber} 回目のリロードまでに、例外や受信ポートの警告がログに出ていない:\n" + string.Join("\n", problems));
        }

        // ---------------------------------------------------------------
        // ログ
        // ---------------------------------------------------------------

        private static string ResolveEditorLogPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "-logFile", StringComparison.OrdinalIgnoreCase)
                    && args[i + 1] != "-"
                    && File.Exists(args[i + 1]))
                {
                    return Path.GetFullPath(args[i + 1]);
                }
            }

            string consoleLogPath = Application.consoleLogPath;
            return !string.IsNullOrEmpty(consoleLogPath) && File.Exists(consoleLogPath) ? consoleLogPath : null;
        }

        private static List<string> ReadProblemLinesSinceFirstReload()
        {
            string path = SessionState.GetString(StateLogPath, null);
            long offset = long.Parse(SessionState.GetString(StateLogOffset, "0"));
            var lines = new List<string>();

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                stream.Seek(Math.Min(offset, stream.Length), SeekOrigin.Begin);
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        lines.Add(line);
                    }
                }
            }

            var problems = new List<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                if (IsProblemLine(lines, i, out string origin))
                {
                    problems.Add(origin == null ? lines[i] : lines[i] + "  <- " + origin);
                }
            }
            return problems;
        }

        // FacialControl 自身が出す、受信を壊す兆候の文言（データグラムの破棄などの診断の警告は見ない）。
        private static readonly string[] OwnProblemMarkers =
        {
            "は使用中です",
            "UDP bind failed",
            "OscReceiver が初期化されていません",
            "の受信スレッドで例外が発生しました",
        };

        // 例外の見出し行（"NullReferenceException: ..." のように、行頭が例外の型名とコロン）。スタックの行は含まない。
        private static readonly Regex ExceptionHeader =
            new Regex(@"^(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*Exception(?::|$)", RegexOptions.CultureInvariant);

        // 受信を壊したときに出る型。スタックが付いていなければ、出どころが分からなくても問題として数える。
        private static readonly string[] SuspectExceptionTypes =
        {
            "NullReferenceException",
            "ObjectDisposedException",
            "MissingReferenceException",
            "SocketException",
        };

        private const string OwnStackFrameMarker = "Hidano.FacialControl";
        private const string LogEntryTerminator = "(Filename:";
        private const int StackTraceLookahead = 200;

        /// <summary>
        /// FacialControl に関わる問題の行なら true。例外は、その記録（"(Filename:" の行まで）のスタックに
        /// FacialControl の型があるものと、スタックの無い受信を壊す型のものを数える
        /// （リロード中に他のパッケージや Editor 自身が出す例外では落とさない）。
        /// </summary>
        private static bool IsProblemLine(List<string> lines, int index, out string origin)
        {
            origin = null;
            string line = lines[index];
            for (int i = 0; i < OwnProblemMarkers.Length; i++)
            {
                if (line.IndexOf(OwnProblemMarkers[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            if (!ExceptionHeader.IsMatch(line))
            {
                return false;
            }

            bool hasStack = false;
            int end = Math.Min(lines.Count, index + 1 + StackTraceLookahead);
            for (int i = index + 1; i < end; i++)
            {
                string next = lines[i];
                if (next.StartsWith(LogEntryTerminator, StringComparison.Ordinal) || ExceptionHeader.IsMatch(next))
                {
                    break;
                }
                if (next.Trim().Length > 0)
                {
                    hasStack = true;
                }
                if (next.IndexOf(OwnStackFrameMarker, StringComparison.Ordinal) >= 0)
                {
                    origin = next.Trim();
                    return true;
                }
            }

            if (!hasStack)
            {
                for (int i = 0; i < SuspectExceptionTypes.Length; i++)
                {
                    if (line.IndexOf(SuspectExceptionTypes[i], StringComparison.Ordinal) >= 0)
                    {
                        origin = "スタックなし";
                        return true;
                    }
                }
            }
            return false;
        }

        // ---------------------------------------------------------------
        // シーン
        // ---------------------------------------------------------------

        private static FacialController FindController(string rootName)
        {
            GameObject root = GameObject.Find(rootName);
            Assert.That(root, Is.Not.Null, $"{rootName} がシーンにある。");
            FacialController controller = root.GetComponent<FacialController>();
            Assert.That(controller, Is.Not.Null, $"{rootName} に FacialController がある。");
            return controller;
        }

        private static int CountAll<T>() where T : Component
        {
            return Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
        }

        private static string DescribeReceivers()
        {
            var builder = new StringBuilder("\n受信側の状態:");
            foreach (OscReceiver receiver in Object.FindObjectsByType<OscReceiver>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                OscReceiveDiagnostics diagnostics = receiver.Diagnostics;
                builder.Append("\n  ").Append(receiver.gameObject.name)
                    .Append(" running=").Append(receiver.IsRunning)
                    .Append(" activePort=").Append(receiver.ActivePort)
                    .Append(" received=").Append(diagnostics != null ? diagnostics.ReceivedDatagramCount : -1)
                    .Append(" applied=").Append(diagnostics != null ? diagnostics.AppliedDatagramCount : -1);
            }
            return builder.ToString();
        }

        /// <summary>
        /// Play を続けたままドメインリロードを起こす。リロードが起きるとこの列挙は打ち切られ、
        /// テスト本体は Play 中のまま次の行から続く（<c>ExpectedPlaymodeState</c> が true）。
        /// </summary>
        /// <remarks>
        /// テストランナーは実行中のリロードを止めている（<c>LockReloadAssemblies</c>）ので、
        /// テストフレームワークの <c>WaitForDomainReload</c> と同じく、待つ間だけ止めを外し、
        /// 読み込み直しの要求が片付くまで待つ。片付いたのに続いていれば、リロードは起きなかった。
        /// </remarks>
        private sealed class ReloadScriptsDuringPlay : IEditModeTestYieldInstruction
        {
            // 要求の印が立つ前・消えた直後にリロードが始まる場合に備え、印が無くてもこの間は待つ。
            private const double MinimumWaitSeconds = 15.0;
            private const double ReloadWaitSeconds = 120.0;

            public bool ExpectDomainReload => true;

            public bool ExpectedPlaymodeState => true;

            public IEnumerator Perform()
            {
                s_reloadUnlocked = true;
                EditorApplication.UnlockReloadAssemblies();
                try
                {
                    EditorUtility.RequestScriptReload();
                    double start = EditorApplication.timeSinceStartup;
                    while (EditorApplication.timeSinceStartup < start + ReloadWaitSeconds
                           && (EditorApplication.timeSinceStartup < start + MinimumWaitSeconds
                               || InternalEditorUtility.IsScriptReloadRequested()
                               || EditorApplication.isCompiling))
                    {
                        yield return null;
                    }
                }
                finally
                {
                    // ここに来るのはリロードが起きなかったとき（起きればこの列挙ごとドメインが捨てられる）。
                    if (s_reloadUnlocked)
                    {
                        s_reloadUnlocked = false;
                        EditorApplication.LockReloadAssemblies();
                    }
                }

                throw new AssertionException(
                    "Play 中のドメインリロードが起きなかった（EditorUtility.RequestScriptReload が効かない）。"
                    + " isPlaying=" + Application.isPlaying
                    + " isCompiling=" + EditorApplication.isCompiling
                    + " reloadRequested=" + InternalEditorUtility.IsScriptReloadRequested()
                    + " scriptCompilationFailed=" + EditorUtility.scriptCompilationFailed);
            }
        }
    }
}
