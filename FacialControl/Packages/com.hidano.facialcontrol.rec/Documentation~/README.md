# com.hidano.facialcontrol.rec ドキュメント

基本操作は [パッケージ README](../README.md) を参照してください。ここでは `.fcrec` のバイナリ形式、入力源の分類、再生時の遮断契約を記載します。

## `.fcrec` バイナリ形式

すべて little-endian です。定義は `Runtime/Domain/Services/RecBinaryFormat.cs` にあります。

| 区画 | 内容 |
|---|---|
| ヘッダ (16 byte) | magic `FREC` / `formatVersion` (`ushort`, 1) / `flags` (`ushort`) / `startedAtUnixMilliseconds` (`int64`) |
| レコード列 | `IdDefine` → baseline → 時刻付きイベント |
| Footer (13 byte) | `duration` (`double`) / `recordCount` (`uint32`) |

`flags` の bit0（`RecHeaderFlags.FullInputBaseline = 0x0001`）と bit1（`RecHeaderFlags.WeightBaseline = 0x0002`）は必須です。writer は常に設定し、reader は欠落したヘッダをエラーにします。`formatVersion` は 1 据え置きです。本変更以前の構造で書かれたファイルは互換・移行の対象外であり、必須 flags 欠落として拒否されます。再収録してください。

### レコード kind

| kind | 名称 | 説明 |
|---:|---|---|
| 1 | `IdDefine` | source / Expression / レイヤー id と、録画時のホストの BlendShape 名・目線ボーンのパスの定義 |
| 2 / 3 | `TriggerOn` / `TriggerOff` | 入力トリガーの on/off |
| 4 | `AnalogSample` | アナログ・gaze の軸値 |
| 5 / 6 | `BaselineTrigger` / `BaselineAnalog` | 開始時の trigger / analog 基準 |
| 7 | `ValueProviderSample` | 値提供型の時刻付き疎値 |
| 8 | `BaselineValueProvider` | 値提供型の開始時基準 |
| 9 / 10 | `ExpressionActivate` / `ExpressionDeactivate` | 系1 の Expression 操作 |
| 11 | `BaselineExpression` | 系1 の開始時基準 |
| 12 | `LayerWeightSample` | レイヤー weight の時刻付き値 |
| 13 | `LegacyInputSourceWeightSample` | 旧形式の入力源 weight の時刻付き値（17 byte）。書かない。読込時は読み飛ばす |
| 14 | `BaselineLayerWeight` | レイヤー weight の開始時基準 |
| 15 | `LegacyBaselineInputSourceWeight` | 旧形式の入力源 weight の開始時基準（9 byte）。書かない。読込時は読み飛ばす |

入力源ごとの weight は HID-535 で廃止しました。kind 13 / 15 は以前の REC で録ったファイルを読めるように、固定長で読み飛ばします（レコード数には数え、基準は時刻付きレコードより前という並びの検査も従来どおり行います）。値は使いません。kind 値は他の種別へ再利用しません。`formatVersion` は 1 のままです。
| 255 | `Footer` | duration と record count |

値提供型は `ValueCount` と mask byte 列を持ちます。mask は byte 列の LSB-first 表現で、値は mask の立っている index 順に疎に格納されます。mask 外の非ゼロ値はファイルに保存されず、再生でも再現されません。

### IdDefine の id 種別

| id 種別 | 値 | 内容 |
|---:|---|---|
| 1 | `Source` | 入力源 id |
| 2 | `Expression` | Expression id |
| 3 | `Layer` | レイヤー名 |
| 4 | `BlendShape` | 録画時のホスト（FacialController）の BlendShape 名。id index = 値提供型の BlendShape index（mask のビット位置） |
| 5 | `GazeEyeBonePath` | 録画時に解決した目線ボーンの、Animator のルートからの相対パス（`/` 区切り）。id index 0 = 左目、1 = 右目 |

`BlendShape` は録画開始時に index 0 から欠けなく書きます。reader は欠けのある名前表を読込エラーにします。名前がコントローラの BlendShape 数と 1 対 1 に対応しないとき（空白・重複を含むとき）は書きません。名前の無いファイルでは `RecBaselineState.BlendShapeNames` が空になり、timeline の REC Export は値提供型の BlendShape を index で保存します。

`GazeEyeBonePath` は録画開始時に 1 回だけ書きます（録画中の変更は想定しません）。目線ボーンは目線制御と同じ規則（目線メニューのジョイント名 → Avatar の目線ボーン）で解決したもので、解決できない目は書きません。左右が同じパスでも構いません。id index が 0 / 1 以外なら読込エラーです。パスの無いファイルでは `RecBaselineState.LeftEyeBonePath` / `RightEyeBonePath` が null になり、timeline の REC Export は目線トラックを書き出しません。

## 記録対象と明示的除外

観測対象はトリガー、アナログ・gaze、値提供型、系1 の 4 系統です。入力源分類カタログと 1:1 に対応する明示的除外は次の 8 型です。

| 型 | 区分 | 理由 |
|---|---|---|
| `TimelineGazeInputSource` | InjectionSource | 他注入者の注入ソースで、REC と排他 |
| `TimelineValueProviderInputSource` | InjectionSource | 他注入者（Timeline 再生）の値提供型の注入ソースで、REC と排他 |
| `RecPlaybackAnalogSource` | InjectionSource | REC の再生注入用内部ソース |
| `RecPlaybackValueProviderSource` | InjectionSource | REC の値提供型再生注入用内部ソース |
| `InputActionAnalogSource` | WrappedByObservedSource | 観測対象 wrapper 経由で registry に登録される |
| `ArKitOscAnalogSource` | NotRegisteredAtRuntime | runtime registry に登録されない |
| `OscFloatAnalogSource` | NotRegisteredAtRuntime | runtime の合成パイプラインに到達しない |
| `OfflineExpressionSource` | EditorOnly | Editor ベイク専用で runtime に登録されない |

## 再生中の入力遮断

遮断対象は再生開始時の registry スナップショットで決まります。

### トリガー

対象 source を suspend し、baseline の stack を確立してから REC の on/off を注入します。停止時に suspend を解除します。

### アナログ・gaze

baseline 値を seed にした再生用 source に置換し、その他の source は 0 seed にします。停止時は元の source を復元します。

### 値提供型

`BaselineValueProvider` の有効状態、mask、疎な値を再生用 source に設定します。無効な値提供型も無効 seed として置換するため、再生中に live の値提供型が混入しません。

### 系1

`ExpressionUseCase` を Suspend し、`BaselineExpression` から基準を確立してから REC の `ExpressionActivate` / `ExpressionDeactivate` を注入します。

### weight

ライブの weight 書込を遮断し、宣言値へリセットしてから基準を確立し、REC のレイヤー weight を注入します。停止時は停止時点の値を維持し、その後のライブ書込を受け付けます。

## 保存先

既定の保存先は `StreamingAssets/FacialControl/{キャラクター名}/recordings/{名前}.fcrec` です。同名の場合は `{名前}-2` 以降になります。

## 既知制限

- 開始時スナップショット方式は値提供型・系1・weight のスロットにも適用されます。再生開始後に登録された入力源は遮断対象外です。
- プロファイル内のレイヤー名は一意であることが前提です。
- 値提供型の mask 外非ゼロ値は記録・再現されません。
- 値提供型の基準捕捉は `StartRecording` の Update 時点の読取です。同一フレームの LateUpdate までに届いた値は t≈0 のイベントとして記録されます。
- 再生中の記録には REC の注入イベント（系1 を含む）が残ります。

## Timeline への書き出し（REC Export）

Timeline REC Export（`com.hidano.facialcontrol.timeline`）が書き出す kind と扱いは次のとおりです。

| kind | 扱い |
|---|---|
| 2 / 3（トリガー） | Expression ごとの Clip |
| 4（アナログ・gaze） | 入力源 id ごとの Value トラック（Analog / Gaze） |
| 7 / 8（値提供型） | 入力源 id ごとの Value トラック（ValueProvider）。kind 8 の基準を t=0 の状態とし、kind 7 の差分を REC 再生と同じ規則で積み上げて、BlendShape ごとの値・寄与 mask・有効状態の階段カーブにする。BlendShape は Profile の参照モデルの名前が記録の mask 長と矛盾しなければ名前、そうでなければ記録時の index で保存する |
| 9 / 10（系1） | Export 対象外。時刻付きレコードがあれば Export 1 回につき 1 回、件数付きの Warning |
| 12 / 14（レイヤー weight） | レイヤーごとの Layer Weight トラック。kind 14 の基準を t=0 の状態とし、kind 12 を次のサンプルまで保持する階段カーブにする |
| 5 / 6 / 11（トリガー・アナログ・系1 の基準） | 変換しない |

Timeline に系1 を表すトラックは無いため、書き出した Timeline の再生では録画中の系1 の変化は再現されません。再現したい場合は REC の再生を使ってください。
