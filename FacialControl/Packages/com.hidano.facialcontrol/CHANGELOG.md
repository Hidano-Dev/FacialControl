# Changelog

[Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) の形式に準拠し、[セマンティックバージョニング](https://semver.org/lang/ja/) に従う。

## [Unreleased]

### Added

- Profile Variant（HID-540）— base の `FacialCharacterProfileSO` を継承し、違うところだけを上書きする `FacialCharacterProfileVariantSO` を追加した（`Assets > Create > FacialControl > Facial Character Profile Variant`）。上書きできるのは参照モデル・ベース表情・目線（それぞれ丸ごと）、表情ごとの AnimationClip / 遷移 / 抑止する表情、Adapter Binding のフィールド（リストは丸ごと。有効 / 無効を含む）と Variant だけの binding。レイヤーと表情の構成は base のまま。Variant は合成結果を自分のフィールドに持つので、ランタイム・Timeline・REC・JSON（合成済みの `profile.json` を Variant 名で書き出す）は通常の Profile と同じに扱う。base の保存・Play 突入・ビルド前に base の変更を Variant へ流し込み、profile.json を書き出し直す。合成した Adapter Binding は base と共有しない新しいインスタンスにする。base で id / Slug が変わって紐付かなくなった上書きは値を残し、Variant の Inspector で付け直し・削除できる。`AdapterBindingsListView` に Variant 用の `IAdapterBindingOverrideContext` を渡せるようにした（base の binding はフィールド単位の上書きだけ編集でき、削除・並べ替え・Slug の変更はできない）。詳しくは `Documentation~/profile-variant.md`
- 下の顔から寄せる合成（HID-544）— ソースが BlendShape ごとの補間率を出す `IBlendCoverageSource` を追加した。`LayerInputSourceAggregator` がレイヤーごとに集め（補間率を出さないソースは ContributeMask の BlendShape を 1 とする）、`LayerBlender` が `下 + (値 − 下 × 補間率) × weight` で合成する（`LayerBlender.LayerInput.BlendCoverage`）。補間率を出すソースが無いレイヤーの合成は変わらない。`AnalogExpressionInputSource` に下から寄せるモード（コンストラクタ引数 `blendFromLower`）を追加した。`ValueProviderSample` に `BlendCoverage` を追加し、`ValueProviderObservationSampler` は補間率を出すソースの補間率も publish する（補間率だけが変わったフレームも値の変化として扱う。REC がこれを記録する）
- Overlay の差し替え（HID-544）— `OverlayOverride`、`Expression.OverlayOverrides` / `TryGetOverlayOverride`、JSON `expressions[].overlayOverrides: [{ "overlay", "expression" }]`、SO `ExpressionSerializable.overlayOverrides` を追加した。その表情がレイヤーで一番上にアクティブな間、Overlay で重ねる Expression を差し替え先の形にする（表情の遷移時間でクロスフェード）。Profile Inspector の Expression の詳細設定に「Overlay の差し替え」欄を追加した。自動書き出しの JSON の各 Expression に `overlayOverrides` が加わる
- `FacialController.GetGazeEyeBonePaths` — 目線制御と同じ規則（目線メニューのジョイント名 → Avatar の目線ボーン）で解決した目線ボーンの、Animator のルートからの相対パスを返す。REC が録画開始時に記録する（HID-192）。`GazeEyeBoneResolver.ResolveRelativePath`（相対パスで目線ボーンを引く。見つからなければ警告を 1 回出して null）と `GazeEyeBoneResolver.TryGetRelativePath` を追加した
- `IAdapterBindingTargetLayerInput` / `TargetLayerInputSourceResolver` — adapter binding が登録する入力源を、起動時に既存レイヤーの入力源宣言へ自動で補う契約。`FacialController` は解決結果だけに補い、Profile アセットは書き換えない。入力源 id がどこかのレイヤーに宣言済みなら何もしない。対象レイヤー名が未指定なら先頭レイヤー、プロファイルに無ければ補わず警告を出す。入力源 id が null / 空白の binding（起動しなかった等）は補わない。起動前の経路（ルーティングエディタの表示）は、起動状態に依存しない `ConfiguredTargetLayerInputSourceId` と `TargetLayerInputSourceResolver.ResolveConfigured` で同じ規則を使う
- ルーティングエディタの配線モデル（`RoutingGraphModelBuilder`）が、対象レイヤーへ自動で補われる入力源を配線（`WiringEdgeData.IsAutoDeclared` / `LayerInputData.IsAutoDeclared`）として含めるようにした。手動宣言があるときは手動の配線だけを含める（ランタイムと同じ）
- `IAnalogExpressionBindingDeclaration` — adapter binding が `<slug>:analog-expression` の `AnalogExpressionInputSource` へ渡す binding 構成を、`OnStart` を呼ばずに列挙する契約。Timeline の Edit プレビューが Play と同じ analog 消費者をオフラインに組むために使う
- `IAdapterBindingHeaderSummaryProvider` / `AdapterBindingHeaderSummary` — Adapter Binding の PropertyDrawer が任意で実装すると、Adapter Bindings タブの Foldout ヘッダーに要約（接続先など）とツールチップを表示する拡張ポイント。binding の値を変えるとヘッダーも即座に更新する。実装しない binding は従来どおり表示名と slug だけを出す
- `IGazeChannelOverrideProvider` / `GazeChannelOverride` — adapter binding が Gaze チャネルの目ボーン path・可動範囲を外部から上書きする契約。`FacialController` は上書きの version が変わったときだけ目ボーン provider を作り直す。上書きを使うのは、そのチャネルの入力源を実際に提供している binding（slug が一致するもの）だけ。上書き path のボーンがローカル path と異なる側は、rest 回転・yaw / pitch 軸を Humanoid fallback と同じ規則で導出する。導出に使うのは初期化時の姿勢で、上書き binding があるときだけ初期化時に配下の Transform について記録しておく。上書き path がローカル path と同じボーンを指す場合は、エディタで保存した値をそのまま使う。path が見つからなければ警告を 1 回出してローカルの規則に戻す
- `IGazeChannelSettingsConsumer` — Profile の Gaze チャネル設定（目ボーン path・可動範囲を含む）を adapter binding へ注入する契約。`IGazeChannelConsumer` と同じく rebuild ごと・OnStart 前に呼ばれる
- `FacialCharacterProfileSO` Inspector の Expression List に、参照モデルへ各 Expression を適用した顔のサムネイル（128px 表示、クリックで 512px を拡大表示）を追加した
  - 参照モデル・AnimationClip が未設定のときはプレースホルダを表示する
  - 生成は遅延で行う。キャッシュはメモリと `Library/FacialControl/ExpressionThumbnails/`（コミット対象外、最大 500 件で古い順に削除）に置く
  - Expression の中身（AnimationClip のカーブ値・参照先）や参照モデル（依存するマテリアル・テクスチャを含む）が変わったときだけ作り直す。clip を編集中は変更が落ち着いてから作り直す
  - 「サムネイルを再生成」ボタンでキャッシュを破棄して作り直せる
  - Inspector を閉じたとき・ドメインリロード前に、プレビュー用の一時オブジェクトとテクスチャを破棄する
- Adapter ごとの有効 / 無効 — `AdapterBindingBase.Disabled`（既定 false = 有効。既存アセットはそのまま有効で読み込まれる）を追加し、Adapter Bindings タブの各 Foldout ヘッダーにトグルを置いた。折り畳んだままでも切り替えられ、無効の Adapter はヘッダーをグレーアウトする。無効の Adapter は Play 時に host を作らず `OnStart` / Tick / `Dispose` を呼ばない（入力源を登録しない・ポートを開かない）。設定値は保持するので、有効に戻せば元の設定のまま動く。Adapter Bindings は JSON に含まれないため JSON 側の変更はない。Drawer の無い binding の本文には `Disabled` を出さない（ヘッダーのトグルに集約）
- Adapter の並び替え — Adapter Bindings タブの各 Foldout ヘッダーに ▲ / ▼ ボタンを置き、リスト内の順序を入れ替えられるようにした（先頭の ▲・末尾の ▼ は無効。`SerializedProperty.MoveArrayElement` で書き込むので Undo で戻せる）。Foldout の開閉状態は移動した要素に付いたままになる。並び順は Play 時の `OnStart` / Tick の呼び出し順になる。入力源ごとの合成はレイヤーの入力源宣言と優先度で決まるので並び順に依存しないが、複数の binding が同じ値を書き込む場合は後ろの binding が勝つ（例: 複数の InputSystem binding が同じレイヤーの overlay weight を書く）。Timeline binding が複数ある場合は有効なもののうち先頭を使う。フッターの「− 選択中を削除」の選択は要素に付いて回り、移動や Undo で別の Adapter を指さない
- Editor 共通ユーティリティ `FaceTrackTargetResolver`（`com.hidano.facialcontrol.expression-creator` から移動）、`PreviewRenderCapture`（`PreviewRenderUtility` のオフスクリーン描画 → `Texture2D`）、`PreviewModelBounds`

### Changed

- **（破壊的変更）Overlay slot の仕組みを撤去した（HID-533）。** リップシンクの口形は Expression で扱う
  - データ: `FacialProfile.Slots` / `DefaultOverlays`、`Expression.Overlays`、`OverlaySlotBinding` / `PhonemeOverlaySlots`、JSON の `slots` / `defaultOverlays` / `expressions[].snapshot.overlays`、SO の `_slots` / `_defaultOverlays` / `ExpressionSerializable.overlays` を削除した。旧フィールドに要素がある JSON は読み捨てて警告を 1 回出す
  - 追加: `PhonemeOverride`、`Expression.PhonemeOverrides` / `TryGetPhonemeOverride`、JSON `expressions[].phonemeOverrides: [{ "phoneme", "expression" }]`、SO `ExpressionSerializable.phonemeOverrides`。Profile Inspector の Expression の詳細設定に「リップシンクの口形の差し替え」欄を追加した
  - 撤去: `OverlayInputSource`（`overlay:<slot>` ソース）、`PhonemeOverlayInputSourceRegistration`、`PhonemeSlotInitializer`（「Phoneme slots を初期化」ボタン）、Inspector の Slots / Default Overlays / Overlays 欄。Timeline の Profile 内容ハッシュから slots / default overlays を外し、口形の差し替えを含めた
  - 移行は `com.hidano.facialcontrol.lipsync` の `Documentation~/migration-slots-to-expressions.md`
- **（破壊的変更）ソース id を読みやすい形に改め、表示名を「入力源」から「ソース」にした（HID-536）。** 移行処理は無い
  - Analog 表情のソース id を `<slug>:analog-expression` から `<slug>:analog` にした（`AnalogExpressionInputSource.ReservedId`）
  - 1 つの binding が複数レイヤーへソースを自動で足す契約 `IAdapterBindingTargetLayerInputs` / `TargetLayerInput` を追加した。`TargetLayerInputSourceResolver` は `IAdapterBindingTargetLayerInput`（OSC Receiver 等）と同じ規則で扱う
  - JSON の `layers[].inputSources` が空配列・欠落のレイヤーをエラーにせず、ソースを選んでいないレイヤーとして読む（自動で足されるソースだけで動くレイヤーのため）。暗黙の補完はしない
  - Profile Inspector のレイヤーの「ソース」欄を、Adapter Binding が公開するソースから選ぶだけのメニューにした（id の手入力は不可）。候補に無い既存の値には警告を出す
  - `Templates/default_profile.json` のソース id を `input-system` に揃えた
- **（破壊的変更）レイヤーの入力源ごとの weight を削除した（HID-535）。** レイヤー内の入力源は値をそのまま足し合わせ、0〜1 にクランプする。レイヤー weight（`SetLayerWeight` / Timeline の Layer Weight トラック）は残る。移行処理は無い
  - データ: `InputSourceDeclaration.Weight`・`InputSourceDeclarationSerializable.weight`・JSON の `inputSources[].weight` を削除した。以前の JSON / アセットの `weight` は読み飛ばす
  - 合成: `LayerInputSourceAggregator` の weight の掛け算と Saturated 判定、`LayerInputSourceWeightBuffer`、診断用の `TryWriteSnapshot` / `GetSnapshot` / `SetVerboseLogging` と `LayerSourceWeightEntry` を削除した。コンストラクタは `(registry, blendShapeCount)` になった
  - 公開 API: `FacialController.SetInputSourceWeight` / `BeginInputSourceWeightBatch` / `GetInputSourceWeightsSnapshot`、`IWeightInjectionGate` の入力源 weight 系（`TrySetBaselineInputSourceWeight` / `TryInjectInputSourceWeight` / `CollectInputSourceWeights`）、`ILayerWeightObserver.OnInputSourceWeightSample`、`InputSourceWeightEntry`、`WeightSlotIds` を削除した。`FacialController.TryBindLayerInputSource` と `LayerUseCase.BindLateInputSource` から weight 引数を外した。`IAdapterBindingDefaultLayerInputs.GetDefaultLayerInputSources` は入力源 id だけを返す
  - Editor: ルーティングエディタの入力源 weight 欄と、Inspector の入力源 weight スライダーを削除した
- **（破壊的変更）目線メニューを可動範囲と任意の左右ジョイント名だけにした（HID-191）。** Profile Inspector の目線タブから、チャネル ID・入力ソースのドロップダウン・チャネルの追加削除・上級設定（左右個別指定 / 左右 source ID / 左右初期回転 / yaw・pitch 軸）・参照モデルからの目ボーン自動解決を削除した。`GazeProviderEnumerator` を削除した
  - 目線メニューの可動範囲は、どの目線制御（InputSystem / iFacialMocap / OSC 受信など）にも効く。`GazeChannelResolver` は入力源を規約 id（`{slug}:{channelId}[.left|.right]`）だけで解決し、旧データの `providerSlug` / `useDistinctLeftRight` / `sourceIdLeft` / `sourceIdRight` を読まない
  - 目ボーンはジョイント名があれば名前で探す（`/` を含む値は末尾のセグメント。完全一致を優先し、無ければ名前を含む最初のものを警告付きで使う。それも無ければ警告して Avatar の目線ボーンに戻す）。空なら Avatar の LeftEye / RightEye を使う。既存データの `Armature/.../LeftEye` 形式の path は末尾の名前として読む（アセットは書き換えない）
  - 目の初期回転・yaw / pitch 軸は保存値を読まず、実行時に元のアセットデータ（Avatar の `humanDescription.skeleton` → `SkinnedMeshRenderer` のバインドポーズ。どちらも無ければ初期化時の姿勢）から求める。起動直後に頭部が正面を向いていない場合や、目線の入力が先に掛かっている場合でも正面の向きが変わらない。ジョイント名指定時も Humanoid フォールバックと同じ方法で求める
  - `GazeEyeBoneResolver` を追加した。`GazeBonePoseProvider` のコンストラクタは `(GazeEyeBoneResolver, IReadOnlyList<GazeBoneBinding>)` だけになった（`BoneTransformResolver` / `GazeEyeBoneFallback` を受け取る旧コンストラクタを削除）。同じボーンに解決された目は先の channel だけが駆動する
  - 送信側から目ボーン path・可動範囲を上書きする仕組み（`GazeChannelOverride` / `IGazeChannelOverrideProvider` / `IGazeChannelSettingsConsumer`）を削除した。可動範囲は受信側の目線メニューで決める（OSC パッケージの CHANGELOG を参照）
- `FacialCharacterProfileSO` Inspector の Expression List の行レイアウトを変更した。各行の先頭に背景色付きの名前ヘッダ（Light / Dark 両テーマで読める半透明の背景、Undo を含め名前の変更に追従、空なら「(名前未設定)」、削除ボタンもここへ移動）を置き、パラメータをサムネイルの右に 名前 → Layer → AnimationClip → 遷移時間 の順で並べる。Inspector の幅がサムネイル + パラメータ列の最小幅（300px）に満たないときは、パラメータ列をサムネイルの下へ折り返す。影響する SkinnedMeshRenderer の一覧と Overlays は従来どおり行の全幅で下に置く
- Gaze チャネルの目ボーン path（`leftEyeBonePath` / `rightEyeBonePath`）を任意にした。空欄の側は実行時に Humanoid Avatar の `LeftEye` / `RightEye` を使い、初期回転は初期化時の目ボーンの姿勢、yaw / pitch 軸はキャラクター root の上方向 / 右方向から導出する。path を指定した側の挙動は従来どおり。非 Humanoid（または Eye 未マップ）で path も空の目は駆動せず、初期化ごとに警告を 1 回だけ出す。Humanoid の目ボーン・rest 回転・軸は初期化時に 1 回だけ取得し、入力源の登録変化で provider を作り直しても取り直さない。path 未指定のチャネルが複数ある場合、Humanoid の目ボーンを駆動するのは目ごとに入力源が解決できた先頭のチャネルだけで、path 指定のチャネルが同じボーンを指していればそちらを優先する
- 目線タブの目ボーン欄を「(任意)」表記にし、空欄時の案内を情報表示に変更。参照モデルが Humanoid の目ボーンを持たない場合だけ警告を出す
- `FacialCharacterProfileSO` Inspector の Adapter Bindings タブ — 各 Adapter を折り畳める `Foldout` で包んだ。ヘッダーに表示名と slug を出し、ヘッダーの `−` ボタンから確認のうえその Adapter を削除できる（型が解決できない行の削除もこのボタンに集約）。開閉状態は Adapter ごとに SessionState へ保存し、Inspector の再選択・ドメインリロード・Adapter の追加 / 削除 / 並べ替えの後も同じ Adapter に保持する（Editor 再起動でリセット）。フッターに「すべて展開」「すべて折り畳む」ボタンを追加した

### Fixed

- `LayerInputSourceWeightBuffer` の `SuspendLiveWrites` / `EnsureMaxSourcesPerLayer` が、in-flight の writer を固定回数（64 回）のスピンで待ち切れなくても続行していた。プリエンプトされた writer が REC の baseline 注入後にライブ値で上書きしたり、拡張中に破棄済みの NativeArray へ書き込んだりし得たため、writer が 0 になるまで待つようにした（HID-172）
- `LayerUseCase.BindLateInputSource` で同 id の入力源を差し替えるとき、remove + append ではなく同じスロットでその場置換するようにした（`LayerInputSourceRegistry.TryReplaceSource`）。従来は後続スロットの source だけが詰まり weight 列が詰まらないため、他の入力源の weight が入れ替わって元に戻らなかった（OSC heartbeat の差し替えや REC の注入・復元で発生）。`UnbindLateInputSource` も除去後に weight 列を詰める
- `LayerInputSourceAggregator` が観測フック（`ILayerSourceValueObserver`）に渡す source ID をスロットの同定キー（レイヤー宣言の id / binding slug）にした。従来は入力源自身の `Id`（`OscInputSource` は常に `osc`）だったため、`ifm` 等の slug で登録した OSC 系入力源の REC 記録が基準・注入側のキーと一致しなかった。`ValueProviderObservationSampler` はこの ID をそのまま publish する。あわせて、無効 → 有効への復帰時は値が前回と同じでも mask と値を全量 publish する（無効中に録画を始めたテイクで有効化後の値が欠けないようにする）
- レイヤー内の入力源スロットを `source.Id` ではなく**レイヤー宣言の id**（= registry の登録キー）で同定するようにした（`LayerInputSourceRegistry` の slot id、`LayerUseCase` の宣言 id 付きコンストラクタ / `BindLateInputSource(layerIdx, declaredId, source, weight)`、Aggregator の観測 ID）。従来は同一レイヤーに slug 違いの OSC receiver（どれも `Id == "osc"`）を複数宣言すると、後付けバインド・解除が別の受信元のスロットを取り違えていた

### Removed

破壊的変更（公開 API の削除）を含む。次のリリースでバージョンを上げる際はメジャー更新が必要。

- **（破壊的変更）`GazeChannel` / `GazeChannelDto` から実行時に読まなくなった旧フィールドを削除した（HID-196）。** `providerSlug` / `useDistinctLeftRight` / `sourceIdLeft` / `sourceIdRight` / `leftEyeInitialRotation` / `rightEyeInitialRotation` / `leftEyeYawAxisLocal` / `leftEyePitchAxisLocal` / `rightEyeYawAxisLocal` / `rightEyePitchAxisLocal`（HID-191 以降は読み飛ばしていた）。旧 profile.json のキーと旧アセットに保存された値は読み飛ばし、エラーにならない。JSON の書き出しにも含めない。旧形式 `LegacyGazeConfigEntry` の同名フィールドも削除した。同梱サンプルの profile.json からもキーを外した

- ARKit 検出ツール（Tools → FacialControl → ARKit 検出ツール）と、それが使っていた `ARKitEditorService` / `ARKitUseCase` を削除。ARKit 命名の BlendShape を「グループ内を全部 1.0」にした Expression を自動生成する機能は、Clip ベース + キャプチャ入力の運用では使われていなかった。OSC マッピング生成は `com.hidano.facialcontrol.osc` の heartbeat 自動マッピングと ARKit プリセットで代替できる
- `ARKitDetector.GroupByLayer` / `ARKitDetector.GenerateExpressions` を削除（上記ツール専用だった）。名前表（`ARKit52Names` / `PerfectSyncNames`）・`GetLayerGroup`・完全一致検出（`DetectARKit` / `DetectPerfectSync` / `DetectAll`）は残す

### Fixed

- 同じ目ボーンを複数の Gaze チャネルが駆動していた場合に、`FacialController` の終了時に目ボーンが駆動前の回転へ戻らないことがあった

## [1.0.0] - 2026-09-25

初回リリース。

### Added

- `FacialCharacterProfileSO` — 表情ライブラリ / レイヤー / ベース表情 / 目線 / Adapter Bindings / Debug の 6 タブ UI Toolkit Inspector。編集時・Play 突入時・ビルド時に `StreamingAssets/FacialControl/{SO 名}/profile.json` を自動書き出し
- `FacialController` — レイヤー合成と遷移補間を `LateUpdate` で行い `SkinnedMeshRenderer` へ直接書き込む MonoBehaviour。`Activate` / `Deactivate` / `LoadCharacter` / `ReloadProfile` / `SetLayerWeight` / `SetInputSourceWeight` API。同一 Renderer を複数の Controller が掴んだ場合の自動解決
- レイヤー定義（優先度 / `lastWins` / `blend`）、入力源の重み付き合成、Expression ごとの `layerOverrideMask`、ベース表情
- 表情遷移（0〜1 秒、既定 1/15 秒、Linear / EaseIn / EaseOut / EaseInOut）と遷移中の割り込み
- Overlay slot（Default / Suppress / Override の 3 状態）と音素予約 slot `a / i / u / e / o`
- Gaze チャネル（Vector2 入力 → 目ボーン yaw / pitch、可動角制限、参照モデルからの目ボーン自動解決）
- Adapter Binding 拡張点 — `AdapterBindingBase` + `[FacialAdapterBinding]` + slug 規約 + `IInputSourceRegistry`。VContainer のキャラクターごとの子スコープでライフサイクルを駆動
- `IFacialOutputBus`（合成後の BlendShape / Gaze を出力系 binding へ配信）と `IFacialInputObservationBus`（入力イベントの観測）
- `AdapterRuntimeSettingsCollectionSO` — 環境依存設定を Profile から分離する sub-asset コンテナ
- JSON プロファイル（`schemaVersion "1.0"`）のパーサ / エクスポータと `Templates/default_profile.json`
- Editor ツール — ARKit 52 / PerfectSync 検出ツール、新規プロファイル作成ダイアログ、ルーティングの配線ロジック（`Editor/Windows/Routing/Logic`）と起動点 `RoutingEditorLauncher`。Expression 作成ツールとルーティングエディタ本体は `com.hidano.facialcontrol.expression-creator` / `com.hidano.facialcontrol.routing-editor` として別パッケージ
- サンプル `MultiSourceBlendBasicSample`
- PlayMode gate テスト — 定常状態の GC アロケーション 0、10 体同時制御、NativeArray リーク検出
