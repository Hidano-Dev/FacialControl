# テストサイズ（Small / Medium / Large）

Google の「Test size」の考え方をこのリポジトリに導入したときの決まり。**何を守るテストを残すか**は `docs/test-policy.md`、導入時の全テストの分類と阻害要因の調査は `docs/test-size-migration.md` を参照。

## サイズの定義

サイズは「テストが依存してよい実行環境の範囲」を表す。EditMode / PlayMode の別（実行時要件）とは独立した軸で、NUnit の Category（`Small` / `Medium` / `Large`）として宣言する。

| サイズ | 実行モード | 使ってよいもの | 禁止 | 既定 Timeout |
|---|---|---|---|---|
| **Small** | EditMode（同期） | 純粋な C#、インメモリの `ScriptableObject.CreateInstance`、`new GameObject()` とエンジン組み込みコンポーネント（`SkinnedMeshRenderer` 等）、Fake（`ManualTimeProvider` / `InMemorySaveStorage` / `FakeDatagramSender`）、`LogAssert` | シーンロード、MonoBehaviour のライフサイクル（`AddComponent<FacialController>` 等）、`UnityWebRequest`、`PlayerPrefs` / `EditorPrefs`、ファイル I/O、`Resources.*`（`FindObjectsOfTypeAll` を含む）/ `AssetDatabase`、`WaitForSeconds`・`[UnityTest]`、`Time.time` 等の直接参照、`DateTime.Now` / `Stopwatch` / `Thread.Sleep`、`EditorWindow`（`RecTimelineExportWindow` 等の派生型の生成を含む）、`InputSystem` / `PlayerLoop` のグローバル状態、ソケット、実デバイス（`Microphone.devices` を読む `DefaultMicrophoneDeviceEnumerator` 等） | 60 秒 |
| **Medium** | PlayMode（エディタ上）、または EditMode でローカル資源を使うもの | シーン、コルーチン、フレーム待ち、Physics、ローカルアセット読み込み（AssetDatabase）、ファイル I/O、PlayerPrefs、MonoBehaviour、ループバック UDP（`127.0.0.1`）、性能・GC 計測 | 外部ネットワーク通信、実デバイス、実機ビルド | 300 秒 |
| **Large** | 実機ビルド、または実サーバー・実デバイス等の外部システム接続 | すべて | — | 900 秒 |

補足:

- EditMode でも AssetDatabase やファイルを触るテストは **Medium**。「EditMode = Small」ではない。
- Small の禁止 API 一覧は `scripts/check-test-sizes.ps1` の `$smallBannedPatterns` と同期させる。表を変えたらスクリプトも変える。
- 現在 Large に分類されたテストはない。属性と CI ジョブだけ用意してある。

## 書き方

### 1. fixture クラスにサイズ属性を付け、`SizedTestFixture` を継承する

```csharp
using Hidano.FacialControl.Testing;
using NUnit.Framework;

[SmallTest]                                   // Category("Small") + Timeout(60_000) を一括付与
public sealed class TransitionCalculatorTests : SizedTestFixture
{
    [Test]
    public void Evaluate_HalfDuration_ReturnsMidpoint() { /* ... */ }
}
```

- 属性は `Hidano.FacialControl.Testing` アセンブリの `[SmallTest]` / `[MediumTest]` / `[LargeTest]`。`[Timeout]` を継承しているので Timeout も同時に効く。短くしたいときは `[SmallTest(5_000)]`。
- 原則 **クラスに 1 つ**。メソッド単位で付けることもできるが、クラスとメソッドで違うサイズを宣言すると SetUp で失敗する（1 テスト = 1 サイズ）。
- 基底クラスのない fixture は `SizedTestFixture` を継承する。`InputTestFixture` など別の基底が必要なら属性だけ付ける。
- `SizedTestFixture` の SetUp メソッド名は `SizedTestFixtureSetUp` なので、派生側で `SetUp()` を定義しても衝突しない。NUnit は基底の SetUp を先に実行する。

### 2. 外部依存は Fake を注入し、`Dependencies` に登録する

`SizedTestFixture` は SetUp でサイズを読み、**Small のテストに Fake 以外が注入されていれば `Assert.Fail`** する。Fake は `IFakeDependency` マーカーを実装したもの（core の Tests/Shared の `ManualTimeProvider`、lipsync の Tests/Shared の `InMemorySaveStorage` と `FakePlayerPrefsBackend`、osc の Tests/EditMode/Testing の `FakeDatagramSender`）。

```csharp
[SmallTest]
public sealed class StalenessMonitorTests : SizedTestFixture
{
    private ManualTimeProvider _time;

    protected override void RegisterDependencies(TestDependencyRegistry registry)
    {
        _time = registry.Register(new ManualTimeProvider(), "ITimeProvider");
        // registry.Register(new UnityTimeProvider()) は Small では失敗する
    }
}
```

派生側の `[SetUp]` の中で `UseDependency(new InMemorySaveStorage())` と書いてもよい。

| 依存 | インターフェース（置き場所） | 本番実装（Adapters） | Fake（置き場所） |
|---|---|---|---|
| 時間 | `ITimeProvider`（core の Domain） | `UnityTimeProvider` | `ManualTimeProvider`（core の Tests/Shared） |
| 保存 | `ISaveStorage`（lipsync の Adapters） | lipsync `DefaultPlayerPrefsBackend`（`IPlayerPrefsBackend : ISaveStorage`） | `InMemorySaveStorage`、`FakePlayerPrefsBackend`（lipsync の Tests/Shared） |
| 通信 | `IDatagramSender`（osc の Adapters） | `UdpDatagramSender`（`OscSender.SetBundleSender` で差し替え） | `FakeDatagramSender`（osc の Tests/EditMode/Testing） |

### 3. 置き場所

- **`Tests/Small/`（`Hidano.FacialControl.Tests.Small`）**: core パッケージの Small テストのうち Domain / Application だけに依存するもの。asmdef の参照は Domain / Application / Tests.Shared / Testing / Unity.Collections / TestRunner に限定しており、Adapters・Editor・OSC・InputSystem・VContainer・UnityEditor はコンパイル時に使えない。新しい Domain / Application のテストはここに置く。
- **`Tests/EditMode/`**: Adapters / Editor 層を対象にする Small と、EditMode の Medium。
- **`Tests/PlayMode/`**: Medium（と将来の Large）。
- asmdef ではエンジンモジュール単位の除外（`UnityEngine.Networking` だけを外す等）ができないため、Small の禁止 API は静的チェックと `SizedTestFixture` のガードで守る。

## CI での回し方

Unity のジョブはオンプレの Ubuntu 機に登録したセルフホストランナー（`unity-ci-ubuntu-facialcontrol`、ラベル `linux-unity`。`docs/backlog.md` S-22）で動く。Unity 6000.3.19f1（Personal ライセンス）を Xvfb の仮想ディスプレイ上で batchmode 実行し、`.github/actions/run-unity-tests` が `ProjectVersion.txt` とエディタのバージョン一致を確認してから起動する。ランナーは 1 台なのでジョブは直列に走り、`FacialControl/Library` は作業ディレクトリに残して再利用する（初回だけ全 import が走る）。fork からの PR ではセルフホストのジョブを起動しない。Unity なしの検査（`dotnet-and-structure`）だけは GitHub のランナーで動き、Unity のジョブとは独立に走る。手動実行（Run workflow）時は `include_medium` で Medium ジョブの有無を選べる。

Windows 固有の挙動（パス区切り等）はこの CI では検出できないため、Windows でのみ再現する不具合は従来どおりローカルの batchmode 実行で確認する。

| ジョブ | 内容 | タイミング |
|---|---|---|
| `dotnet-and-structure` | GitHub のランナー（`ubuntu-latest`）で `dotnet test dotnet/`（Domain / Application の Small テストと公開 API の一覧）、`python3 scripts/check_structure.py`、`python3 -m unittest discover -s scripts/tests`。Unity 不要で、オンプレのランナーが止まっていても走る | すべての push / PR |
| `test-size-check` | `scripts/check-test-sizes.ps1`（Unity 不要）。サイズ未宣言 fixture、Small ファイルの禁止 API、Small asmdef の参照逸脱を検出 | すべての push / PR |
| `small-tests` / `lipsync-small-tests` | EditMode `-testCategory Small` | すべての push / PR |
| `medium-tests` / `lipsync-medium-tests` | EditMode + PlayMode `-testCategory Medium` | PR（マージ前ゲート）と main への push |
| `ci-large.yml` | EditMode + PlayMode `-testCategory Large`（REC → Timeline 往復検証の全シナリオ調査を含む） | 手動（workflow_dispatch）と夜間 03:00 JST |

サイズ未宣言のテストは、`test-size-check` に加えて Small ジョブ内の `TestSizeDeclarationTests`（全テストアセンブリを reflection で走査）でも失敗する。`-testCategory` で絞ったジョブは未宣言テストを実行しないため、この二重の検査が必要。

テストが失敗したジョブは、ログの「失敗したテスト:」に fullname を、「失敗の内容(先頭):」に各テストの失敗メッセージの先頭 15 行を出す（最大 20 テスト）。全文は成果物 `*-test-results` の結果 XML で読む。

ローカルでの実行例（Unity Editor は `AGENTS.md` のバージョン固定に従う）:

```powershell
# 静的チェック
pwsh ./scripts/check-test-sizes.ps1

# Small だけ
& "D:/UnityEditors/6000.3.19f1/Editor/Unity.exe" -batchmode -nographics -projectPath ./FacialControl `
    -runTests -testPlatform EditMode -testCategory Small -testResults ./test-results/small.xml

# Medium（EditMode と PlayMode を別々に）
& "D:/UnityEditors/6000.3.19f1/Editor/Unity.exe" -batchmode -nographics -projectPath ./FacialControl `
    -runTests -testPlatform PlayMode -testCategory Medium -testResults ./test-results/medium-playmode.xml
```

## Unity なしで Small を回す（dotnet test）

Domain / Application と、その Small テスト（`Tests/Small`・`Tests/Shared`・`Tests/Testing`）は Unity を起動せずに .NET 8 SDK で回せる。push の前に数秒で確かめるための経路で、Unity 側の Small ジョブの代わりではない（Unity 側の CI はこれまでどおり回す）。

```bash
# リポジトリ直下から（.NET 8 SDK が必要）
dotnet test dotnet/
```

- 構成: リポジトリ直下の `dotnet/` に 2 つのプロジェクトがある。ソースはパッケージの場所から glob で取り込み、コピーしない。`dotnet/` は Unity プロジェクト（`FacialControl/`）の外なので Unity には読み込まれず、`.meta` も要らない。
  - `FacialControl.Core`（`netstandard2.1`、C# 9）: `Runtime/Domain/**` と `Runtime/Application/**` を 1 つのアセンブリ `Hidano.FacialControl.Core` にまとめる。
  - `FacialControl.Tests.Small`（`net8.0`、NUnit 3.14）: テストのアセンブリ名は Domain の `InternalsVisibleTo` に合わせて `Hidano.FacialControl.Tests.Small`。`Tests/Shared/ManagedAllocationProbe.cs`（`Unity.Profiling` を使う）は取り込まず、`GC.GetAllocatedBytesForCurrentThread` を使う代わりを `Harness/` に置く。
- Unity の型の代わり: `UnityEngine.Debug`・`UnityEngine.LogType`・空の `UnityEngine.GameObject` は `dotnet/FacialControl.Core/UnityStubs/`、`UnityEngine.TestTools.LogAssert` は `dotnet/FacialControl.Tests.Small/Harness/` にある。本体とテストのコードは変えない。
- `LogAssert` の代わりは Unity Test Framework と同じ厳しさにしてある。期待していない Error / Assert / Exception のログが出たテスト、`LogAssert.Expect` したログが出なかったテストは失敗する。期待は登録順に照合し、Warning / Log は `NoUnexpectedReceived` でだけ問われる。この挙動は `Harness/Tests/UnityLogScopeTests.cs` で確かめている。
- 外したテスト: Unity でしか意味のないテストは `dotnet/FacialControl.Tests.Small/small.runsettings` の NUnit フィルタで外し、同じファイルに 1 件ごとの理由を書く。いまは `TestSizeDeclarationTests.ProductAssemblies_AreDiscoverableAndSorted` の 1 件（Domain を別アセンブリとして探すが、dotnet 側は Domain と Application を 1 つにまとめている）。
- Domain / Application や Small テストが新しく Unity の型を使うと、dotnet 側のビルドが失敗する。代わりの型を `UnityStubs/` に最小限で足すか、そのファイルを取り込みから外す（外したら理由を csproj のコメントに書く）。

### 公開 API の一覧（Domain / Application）

`dotnet test dotnet/` の中で、Domain と Application の公開 API が `dotnet/api/core-public-api.txt` と一致するかを確かめる（`Harness/Tests/CorePublicApiTests.cs`）。構造だけを変える PR で、公開 API が意図せず変わっていないことを PR の差分で分かるようにするため。

- 中身: `Hidano.FacialControl` 名前空間の public な型（入れ子は public / protected）と、その public / protected なメンバー（コンストラクタ・フィールド・定数・プロパティ・イベント・メソッド・演算子）の宣言。型の宣言を 1 行、その下にメンバーを 1 行ずつ（空白 4 つで字下げ）書く。引数名と既定値も API として扱う。デストラクタとコンパイラが作る名前（`<Clone>$` 等）は含めない。Unity の代わりの型（`UnityStubs/` の `UnityEngine.*`）も含めない。
- 並び: 型は完全名、メンバーは行の文字列の序数順。改行は LF。型名はリフレクションの表記に頼らず組み立て、数値は InvariantCulture で書くので、Windows と Linux で同じ一覧になる（`.gitattributes` で `dotnet/api/*.txt` を `eol=lf` にしてある。CRLF で取り出しても比較は改行コードを無視する）。
- 失敗したとき: 一覧にあって実際に無い行を `-`、実際にあって一覧に無い行を `+` で出す（メンバー行は「型の宣言行 :: メンバー行」の形）。
- 意図して API を変えたとき: 一覧を書き直して、差分をコミットする。

```bash
# リポジトリ直下から
FACIALCONTROL_UPDATE_PUBLIC_API=1 dotnet test dotnet/
```

```powershell
$env:FACIALCONTROL_UPDATE_PUBLIC_API = "1"; dotnet test dotnet/; Remove-Item Env:FACIALCONTROL_UPDATE_PUBLIC_API
```

- 比較と書式のテストは `Harness/Tests/PublicApiSnapshotTests.cs`（メンバーを足す・消す・型を変える・引数名を変えると失敗すること、改行コードと入力の順で結果が変わらないこと）。
- 範囲外: Adapters と Editor の公開 API（Unity なしではビルドできない）。
- CI では `dotnet-and-structure` ジョブ（「CI での回し方」）がすべての push / PR で回す。push の前にも手元で `dotnet test dotnet/` を回して確かめる。

## 構造チェック（ファイルの大きさ・消した型の復活）

リファクタリングが計画どおりの形に進んでいることを、Unity なしで機械的に確かめる（python3 の標準ライブラリだけで動く）。

```bash
# リポジトリ直下から
python3 scripts/check_structure.py            # 検査（失敗なら終了コード 1）
python3 scripts/check_structure.py --update   # ファイルを小さくしたあと、一覧の行数を下げる
python3 -m unittest discover -s scripts/tests # スクリプト自体のテスト
```

- **ファイルの大きさ（減る方向だけ許す）**: `FacialControl/Packages/com.hidano.facialcontrol*/` の `Runtime/` と `Editor/` にあるテスト以外の `.cs`（`Tests/` フォルダの中は除く）は 1 ファイル 500 行まで（空行を含む。改行コードによらない）。いま超えているファイルは `scripts/structure/oversize-files.txt` に「パス 許す行数」で載っている。一覧に無いファイルが 500 行を超える、または一覧のファイルが許す行数を超えると失敗する。超えたらファイルを分ける（一覧の行数を手で上げない）。
- **`--update`**: 一覧のファイルの許す行数を現在の行数まで下げ、500 行以下になったファイルと無くなったファイルを一覧から消す。行数を上げることも、一覧に無いファイルを足すこともしない。ファイルを小さくした PR では `--update` の結果も一緒にコミットする（一覧が緩いままだと、また大きくできてしまう。検査は「注意」として知らせる）。新しく 500 行を超えるファイルを意図して一覧に足すときだけ `--update --accept-new` を使い、PR で理由を説明する。
- **消した型の復活**: `scripts/structure/removed-types.txt` に載せた名前の `class` / `struct` / `interface` / `enum` / `record` が `FacialControl/Packages/` のどこか（テスト・サンプルを含む）で宣言されていたら失敗する。コメントと文字列リテラルの中は見ない。型を消す Issue は、消した型の名前（名前空間なし）を 1 行に 1 つ足す。
- 一覧のパスは `/` 区切りで書く（Windows と Linux で同じ結果になる）。

## REC → Timeline 往復検証

REC（`.fcrec`）を Timeline に書き出して再生したとき、収録時と同じ顔の動きになるかを人の目視なしで確かめる仕組み（HID-316。目的と進め方は HID-290）。コードは `com.hidano.facialcontrol.timeline/Tests/*/Equivalence/` にある。

- **正解**: 同じ `.fcrec` を REC 再生（`RecCharacterBinding`）で実ランタイムに流したときの、毎フレームの出力
- **比べるもの**: SkinnedMeshRenderer の全 BlendShape と左右の目ボーンの localRotation を、全フレームで比べる。許容誤差は BlendShape 0.01（0〜100）、目線 0.01°（`EquivalenceComparer`）
- **フレームの刻み**: 1/60 秒、1/120 秒、1/144〜1/40 秒でフレームごとに揺らす（シード付き）の 3 通り

| 層 | テスト | サイズ | 内容 |
|---|---|---|---|
| 全経路 | `RecTimelineEquivalenceTests` | Medium（PlayMode） | REC 再生のキャラクターと Timeline 再生のキャラクターを同じ Profile・メッシュ・目ボーンで作り、毎フレームの出力を比べる |
| 録画中のライブ出力 | `RecLiveEquivalenceTests` | Medium（PlayMode） | シナリオの入力を実際の入力源（Fake binding が registry に登録した trigger / Analog / 目線 / 値提供型と、レイヤー weight）へ流して録画し、録画中の出力を正解にして、そのテイクの REC 再生と Export した Timeline の再生を比べる（HID-549） |
| 遷移計算 | `ExpressionTransitionEquivalenceTests` | Small（EditMode） | シーンを使わず、REC 再生と同じ順序で回した trigger 入力源と、Export → Bake したカーブを比べる（全経路の近似。食い違ったら Medium が正しい） |
| 仕組み自体 | `EquivalenceHarnessSelfTests`（Small）、`RecTimelineEquivalenceTests.Harness_*`（Medium） | | 1 フレームずらした入力を不一致と判定できること、REC 再生・Timeline 再生が決定的であること |
| 現状調査 | `RecTimelineEquivalenceSurveyTests`（PlayMode）、`ExpressionTransitionEquivalenceSurveyTests`（EditMode） | Large | 全シナリオを回して差分レポートと一覧（`survey-medium.md` / `survey-small.md`）を書く。不一致では失敗しない |

**シナリオ**は `RecEquivalenceScenarios` に並べる。`RecEquivalenceScenarioBuilder` で表情の on/off・目線・Analog・値提供型・レイヤー weight・録画開始時の表情を時刻付きで積み、時刻は `OffGrid` で 1/60・1/120 秒の格子から外す（どのフレームでイベントが効くかが浮動小数点の誤差で揺れないように）。乱数を使うものはシードを固定する。キャラクターの構成（BlendShape・Expression・遷移時間・入力源 id）は `RecEquivalenceSpec` にあり、Small と Medium が同じ定義を使う。

**録画中のライブ出力との比較**（`RecLiveEquivalenceTests`）は、シナリオの `.fcrec` を書かず、シナリオを入力の台本として `RecEquivalenceLiveInputDriver` が入力源へ流し、`RecCharacterBinding` で実際に録画する。記録クロックは REC 再生の経過時間と同じ足し方（フレームの dt の和）で進め、フレームの時刻より 0.4 ms 手前の値を返す（Timeline の Clip の境界をフレームの時刻ちょうどに乗せないため）。録画の前に基準の入力を流して 60 フレーム待ち、遷移の途中から録画を始めない。差分レポートの Tier は `Live-REC` / `Live-Timeline`。

**必須にするシナリオ**は `RecEquivalenceScenarios.EnabledInSmall` / `EnabledInMedium` / `EnabledInLive` に名前を載せる。載せたシナリオだけを Small / Medium のジョブが回し、1 件でも食い違えば失敗する。既知の差を直す Issue は、自分の差に当たるシナリオ（タグで探す）をここに足して一致させるところまでを完了条件にする。

**レポートの読み方**: 不一致のテストは、失敗メッセージの先頭に次の要約を出す（CI のジョブログの「失敗の内容(先頭):」に出る）。

```
[REC⇔Timeline Medium] scenario=expr-switch-basic seed=0 step=Fixed60 tags=expression-transition
最初の不一致: frame 13 t=0.21667 channel=Smile expected(REC)=5.556 actual(Timeline)=0 diff=5.556 (許容 0.01)
不一致フレーム数: 40 / 193
差の大きいチャンネル: Smile 5.556@t=0.217, ...
```

続けて、Markdown の差分レポート（チャンネルごとの最大差、最初の不一致の前後 0.15 秒の REC イベント、Timeline のトラックと Clip）を出す。同じ内容を `test-results/rec-timeline-equivalence/{層}_{シナリオ}_{刻み}.md` / `.json` にも書き、CI は Medium と Large の成果物に含める。出力先は環境変数 `FACIALCONTROL_EQUIVALENCE_REPORT_DIR` で変えられる。

**全シナリオを回す**: GitHub Actions の `CI (Large)` を手動実行する（夜間にも回る）。成果物 `large-test-results` の `rec-timeline-equivalence/survey-medium.md` が全シナリオの一覧になる。同じ一覧（`survey-*.md`）はジョブログにも出す（成果物をダウンロードできないクラウドセッションのエージェントでも読めるように）。ローカルでは `-testCategory Large` で同じテストを回せる。

## Small で書けないとき（Humble Object パターン）

Small にしたいのに MonoBehaviour・ファイル・ソケット・時刻が必要になったら、**ロジックを Unity 非依存の型に出し、Unity に触る部分を「判断を持たない薄い層（Humble Object）」に残す**。薄い層は Medium で smoke だけ、ロジックは Small で網羅する。

1. **MonoBehaviour に埋まったロジック**: `Update()` の中身を Domain / Application のクラス（例: `LayerUseCase.UpdateWeights(deltaTime)`）へ移し、MonoBehaviour は `Time.deltaTime` を渡すだけにする。`AdapterBindingHost` と各 `AdapterBindingBase` がこの形。
2. **時間**: `Time.unscaledTime` を直接読まず、`ITimeProvider` を受け取る。テストでは `ManualTimeProvider.UnscaledTimeSeconds` を進める。
3. **保存**: `PlayerPrefs` を直接呼ばず `ISaveStorage` を受け取る。テストでは `InMemorySaveStorage`。
4. **通信**: ソケット送信は `IDatagramSender`。受信側はメッセージ単位のハンドラ（`IOscResolvedMessageHandler` など）に直接メッセージを渡してテストする。
5. **ファイル**: `RecStreamWriter` のように `Func<string, Stream>` を受け取り、テストでは `MemoryStream` を返す。
6. **AssetDatabase / EditorWindow**: SO は `ScriptableObject.CreateInstance` で作って渡し、アセット保存・ウィンドウ表示は Editor 側の薄いメソッドに寄せて Medium の smoke で守る（`docs/test-policy.md`「Editor UI テストは最小限」）。

どうしても分離できないものは **Medium にして理由をコメントに書く**。Small に偽装するために禁止 API を隠すことはしない。静的チェックはファイル単位で見ているため、同じ対象クラスでも Small の fixture と Medium の fixture（実デバイスの smoke 等）は別ファイルに分ける（例: `DefaultDeviceEnumeratorTests.cs` と `DefaultMicrophoneDeviceEnumeratorTests.cs`）。

## 新しくテストを書くときのチェックリスト

- [ ] fixture クラスに `[SmallTest]` / `[MediumTest]` / `[LargeTest]` を 1 つ付けた
- [ ] 基底クラスがなければ `SizedTestFixture` を継承した
- [ ] Small なら禁止 API を使っていない（`pwsh ./scripts/check-test-sizes.ps1` が通る）
- [ ] 外部依存は Fake を `Dependencies` に登録した
- [ ] Domain / Application だけに依存する Small は `Tests/Small/` に置いた
- [ ] テスト名は `{Method}_{Condition}_{Expected}`（`docs/test-policy.md`）
