# slot 方式から Expression 方式への移行（HID-533）

HID-533 で、リップシンクの音素 overlay slot の仕組みを撤去し、口形をすべて Expression で扱う方式に変えた。互換読み込みはしない（破壊的変更）。この文書は、人または LLM エージェントが既存プロジェクトを手順どおりに直せるように書いている。各手順は「検出 → 変換 → 確認」の順に並べた。

## 変わったこと

| 旧（slot 方式） | 新（Expression 方式） |
|---|---|
| Profile の `slots: ["a","i","u","e","o"]` | 不要。削除する |
| Profile の `defaultOverlays`（slot ごとの既定口形） | uLipSync binding の音素エントリ（`ExpressionPhonemeEntry`）で、音素ごとに口形 Expression を指定する |
| Expression の `snapshot.overlays[]` で `snapshot` を持つ要素（表情ごとの口形差し替え） | Expression の `phonemeOverrides: [{ "phoneme": "A", "expression": "<口形の id>" }]` |
| Expression の `snapshot.overlays[]` で `"suppress": true` の要素 | Expression の `suppressedExpressions: ["<口形の id>"]` |
| レイヤーのソース `overlay:a` 等（core の OverlayInputSource） | 撤去。レイヤーから削除する |
| レイヤーのソース `lipsync:a` 等を手で列挙 | uLipSync binding の `_targetLayer`（Inspector の **対象レイヤー**）へ起動時に自動で足される。手で列挙していても動くが不要 |
| `BlendShapePhonemeEntry` / `AnimationClipPhonemeEntry` | 撤去。口形を Expression にして `ExpressionPhonemeEntry` で参照する |
| binding の `_targetMeshHint` | 撤去（読み捨て） |

挙動として変わらないもの: 駆動 weight（音素 weight × 音量）、無音時は出力しない、押さえ込み（下位レイヤーの口を閉じる）、1 フレームで切り替わる。

## 検出

リポジトリのルートで次を検索し、ヒットしたファイルが移行対象。

| 対象 | パターン（正規表現） | 対象ファイル |
|---|---|---|
| Profile JSON | `"slots"\s*:` / `"defaultOverlays"\s*:` / `"overlays"\s*:` | `*.json`（StreamingAssets 等の Profile JSON） |
| Profile SO | `_slots:` / `_defaultOverlays:` / `overlays:` | `*.asset`（`FacialCharacterProfileSO`） |
| レイヤーのソース | `overlay:[a-z]` | `*.json` / `*.asset` |
| 廃止 entry | `BlendShapePhonemeEntry` / `AnimationClipPhonemeEntry` | `*.asset` |
| C# | `OverlaySlotBinding` / `PhonemeOverlaySlots` / `OverlayInputSource` / `\.Slots\b` / `DefaultOverlays` / `TryGetOverlay` / `BlendShapePhonemeEntry` / `AnimationClipPhonemeEntry` / `PhonemeSlotInitializer` | `*.cs` |

実行時にも検出できる: 旧フィールドに要素がある JSON を読むと、Console に `slots / defaultOverlays / overlays` を読み捨てた旨の警告が 1 回出る。null の音素エントリ（廃止 entry）は起動時に警告が出る。

## 変換手順

`.asset` の YAML は手で編集せず、Unity Editor の Inspector（または Editor スクリプト）で変更する。Profile JSON は SO から自動書き出しされる場合、SO を直せば JSON も更新される。JSON だけで運用している場合は JSON を直接直す。

### 1. 口形の Expression を用意する

旧 `defaultOverlays[].snapshot` と、各 Expression の `snapshot.overlays[].snapshot`（BlendShape 値の組）を、それぞれ 1 つの Expression にする。

- `id`: 一意な id（例: 既定口形なら `mouth_a`、表情別の差し替えなら `mouth_a_smile`）
- `layer`: リップシンク用レイヤー（例: `lipsync`）
- 値: 旧 overlay の `snapshot.blendShapes`（と `bones`）をそのまま新しい Expression の `snapshot` に移す（値の尺度は同じ 0..1）。Editor では、同じ値を持つ AnimationClip を作って Expression に割り当てる

既定口形が AIUEO で、Expression の id か名前が音素 id（`A` / `I` / `U` / `E` / `O`）と一致する場合は、手順 2 の割り当てを省略できる（自動検出）。

### 2. 音素エントリを Expression 形式にする

uLipSync binding の `_phonemeEntries` の各要素を `ExpressionPhonemeEntry` にし、`ExpressionId` に手順 1 の既定口形の id を入れる。`PhonemeId` と `MaxWeight` は旧 entry の値を引き継ぐ。

- 廃止 entry は Inspector で「使えない形式」と表示される。**Expression 形式に置き換える** ボタンで空の Expression entry にした後、音素 ID・Expression・Max Weight を設定し直す（旧値は読めないので、移行前に控えておく）
- `BlendShapePhonemeEntry`（BlendShape 名 + MaxWeight）だった音素: その BlendShape だけを 1.0 にした口形 Expression を作って参照する。MaxWeight はそのまま
- `AnimationClipPhonemeEntry` だった音素: その Clip を割り当てた Expression を作って参照する

### 3. 表情ごとの差し替え（Override）を移す

旧 JSON:

```json
{ "id": "smile", "snapshot": { "overlays": [
  { "slot": "a", "suppress": false, "snapshot": { "blendShapes": [ { "rendererPath": "Body", "name": "mouth_a_wide", "value": 1.0 } ] } }
] } }
```

新 JSON:

```json
{ "id": "smile", "phonemeOverrides": [ { "phoneme": "A", "expression": "mouth_a_smile" } ] }
```

`mouth_a_smile` は手順 1 で作った口形の Expression。`phoneme` は uLipSync の音素 id（大文字小文字は区別しない）。旧 `slot` の小文字 `a` は音素 `A` に対応する。Inspector では、表情の **詳細設定 → リップシンクの口形の差し替え** で追加する。

### 4. 表情ごとの抑止（Suppress）を移す

旧 `{ "slot": "o", "suppress": true }` は、その音素の口形 Expression を抑止リストに入れる。

```json
{ "id": "smile_closed_eye", "suppressedExpressions": [ "mouth_o" ] }
```

抑止は、口形として使われている Expression（その表情で差し替えがあれば差し替え先、無ければ既定口形）に効く。差し替え先も抑止したい場合は、その id も入れる。

### 5. 旧フィールドとソースを消す

- Profile の `slots` / `defaultOverlays` と、各 Expression の `snapshot.overlays` を削除する（SO は Inspector に欄が無いので、JSON 再インポートまたは Editor スクリプトで消す。残っていても読み捨てられ警告が出るだけ）
- レイヤーの `inputSources` から `overlay:*` を削除する
- `lipsync:*` を手で列挙していたレイヤーは、binding の **対象レイヤー** をそのレイヤーにすれば列挙は不要（残しても動く）

### 6. 対象レイヤーを設定する

uLipSync binding の **対象レイヤー**（`_targetLayer`。既定 `lipsync`）を、旧 `overlay` レイヤーまたはリップシンク用レイヤーの名前にする。空なら先頭レイヤー。Profile にそのレイヤーが無ければ作る（`exclusionMode: "blend"`、キャプチャより高い priority）。

### 7. C# を直す

| 旧 API | 置き換え |
|---|---|
| `Expression.Overlays` / `TryGetOverlay` | `Expression.PhonemeOverrides` / `TryGetPhonemeOverride(phoneme, out expressionId)` |
| `FacialProfile.Slots` / `DefaultOverlays` | 無し（音素ごとの既定口形は binding の音素エントリ） |
| `new FacialProfile(..., defaultOverlays:, slots:)` | 引数を削除 |
| `OverlayInputSource` / `overlay:<slot>` | 無し |
| `BlendShapePhonemeEntry` / `AnimationClipPhonemeEntry` | `ExpressionPhonemeEntry { PhonemeId, ExpressionId, MaxWeight }` |

## 確認

1. 検出の検索で、手順 7 の C# と `overlay:[a-z]` のヒットが 0 件になったこと
2. Play して、Console に旧フィールド読み捨ての警告・null 音素エントリの警告・口形 Expression 未解決の警告が出ないこと
3. 発話で口が動き、無音で口が閉じること。差し替えを設定した表情で口形が変わり、抑止を設定した表情でその口形が出ないこと
