# uLipSync Adapter 使用手順

## 1. レイヤー

uLipSync の出力は、音素ごとのソース `<binding の slug>:<音素 id の小文字>`（既定 slug `lipsync` なら `lipsync:a` 〜 `lipsync:o`）として流れる。ソースは binding の **対象レイヤー** へ起動時に自動でつながるので、レイヤーのソース欄で選ぶ必要はない。

1. `FacialCharacterProfileSO` の **レイヤー** タブで、リップシンク専用のレイヤー（例: `lipsync`、`exclusionMode` は `blend`）を作る。キャプチャ（iFacialMocap / OSC）より高い priority にする
2. **Adapter Bindings** で **uLipSync** を Add し、**対象レイヤー** で 1 のレイヤーを選ぶ（既定値は `lipsync`。未指定なら先頭レイヤー）

対象レイヤーに uLipSync のソースだけがつながっている場合、発話ゲートはそのレイヤーの weight を書く。他のソースが同居するレイヤーでは、ソースの有効 / 無効だけで制御する。

Analyzer Profile に存在しない音素、ソース id に使えない文字（英数字と `_ . -` 以外）を含む音素は登録されない。1 件も登録できない場合は警告が出る。

## 2. 音素エントリ（既定の口形）

音素エントリは、音素ごとに **既定の口形** を Expression で指定する（`ExpressionPhonemeEntry`）。

| 項目 | 内容 |
|---|---|
| 音素 ID | uLipSync の Analyzer Profile の音素名（A / I / U / E / O 等） |
| Expression | 既定の口形を持つ Expression。未割り当てで音素 ID が A〜O なら、id / 名前が音素 ID と一致する Expression を自動で使う |
| Max Weight | 0〜100。`Max Weight Scale` を掛けたうえで 0〜1 に正規化し、口形の BlendShape 値に掛ける |

口形は Expression で作る（AnimationClip を Expression に割り当てて Profile の表情ライブラリに登録する）。BlendShape / AnimationClip を直接指定する形式は廃止した。詳しくは [phoneme-entry-format-guide.md](phoneme-entry-format-guide.md)。

## 3. 表情ごとの口形の差し替えと抑止

表情によって口の形を変えたい場合は、表情側で指定する。

| やりたいこと | 設定 |
|---|---|
| 笑顔の間だけ「あ」の口形を別の形にする（Override） | 笑顔の Expression の **詳細設定 → リップシンクの口形の差し替え** で、音素 `A` → 差し替え先の Expression を追加する。JSON では `expressions[].phonemeOverrides: [{ "phoneme": "A", "expression": "<差し替え先の id>" }]` |
| 口を開けている表情の間は「お」の口形を出さない（Suppress） | その表情の **抑止する表情** に、「お」の口形の Expression を入れる。JSON では `expressions[].suppressedExpressions: ["<口形の id>"]` |

- 差し替えは、差し替えを持つ表情がそのレイヤーで一番上にアクティブな間だけ効く。駆動 weight（音素 weight × 音量）は既定の口形と同じなので、無音時は何も出力しない
- 抑止は、口形として使っている Expression（差し替え中なら差し替え先、そうでなければ既定の口形）に効く。抑止元の表情の適用度に比例して弱まり、完全に適用されている間は出力しない
- 差し替え先の口形にも、その音素エントリの Max Weight と `Max Weight Scale` を掛ける
- 合計 weight が閾値（1e-4）未満のフレームは出力せず、下位レイヤーを上書きしない

slot 方式（`slots` / `defaultOverlays` / Expression の `overlays`、`overlay:{slot}` ソース）からの移行は [migration-slots-to-expressions.md](migration-slots-to-expressions.md) を参照。

## 4. 入力デバイス

- デバイス名は Inspector のポップアップで選ぶ。値は PlayerPrefs（`Hidano.FacialControl.LipSync.MicDevice.Name` / `.Disambiguator`）に保存され、アセットには残らない
- 空のままにすると `Microphone.devices` の先頭を使い、使用デバイスを `Debug.Log` で通知する。マイクが 1 台も無い場合はエラー
- 名前を指定した場合は ASIO ドライバ一覧 → マイク一覧の順で完全一致を探す。見つからなければエラーで起動を中止する（別デバイスへのフォールバックはしない）
- 同名デバイスが複数ある場合は **Disambiguator Index**（0 始まり）で区別する
- 実行中の切り替えは `ULipSyncAdapterBinding.SwapDevice(deviceName, disambiguatorIndex)`

### ASIO

ASIO / マイクの切替トグルはなく、名前が ASIO ドライバ一覧に一致すれば `uLipSyncAsioInput` が使われる。

1. オーディオインターフェース公式の ASIO ドライバ（無ければ ASIO4ALL 等）をインストールする
2. Inspector のデバイスポップアップで ASIO ドライバ名を選ぶ。候補に出ない場合は手動入力欄に名前を入れる
3. Play して Console に未解決デバイスのエラーが出ないことを確認する

ドライバ名は環境ごとに異なるため、ASIO 用サンプルは同梱しない。

## 5. Analyzer Profile

`_analyzerProfile` が未指定のときは `Resources.Load("FacialControl/LipSync/Default uLipSync Profile")` で同梱 Profile（mfcc 12、16 kHz、音素 A / I / U / E / O / `-`）を使う。独自に学習させた Profile を使う場合だけ割り当てる。

## 6. 音量

音量の正規化と平滑化は uLipSync 本体（`uLipSyncBlendShape` 派生の `FacialControlULipSyncBlendShape`）に委ね、本パッケージでは再加工しない。声が小さい・大きい場合はマイク gain や uLipSync の Profile 側で調整する。
