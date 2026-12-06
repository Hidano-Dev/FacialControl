# Phoneme Entry ガイド

`ULipSyncAdapterBinding` の phoneme entry は、A / I / U / E / O などの音素ごとに **既定の口形** を決める設定です。口形は Profile の Expression で指定します（`ExpressionPhonemeEntry`）。

| 項目 | 内容 |
|---|---|
| `PhonemeId` | uLipSync の Analyzer Profile の音素名。ソース id は `<binding の slug>:<PhonemeId の小文字>`（既定なら `lipsync:a`） |
| `ExpressionId` | 既定の口形を持つ Expression の id。空で `PhonemeId` が A〜O なら、id / 名前が `PhonemeId` と一致する Expression を自動で使う |
| `MaxWeight` | 0〜100。`Max Weight Scale` を掛けたうえで 0〜1 に正規化し、口形の BlendShape 値に掛ける。表情ごとの差し替え先の口形にも同じ値を掛ける |

参照先の Expression が見つからない、または BlendShape 値を持たない場合は警告が出て、その音素はスキップされます。

## 口形 Expression の作り方

1. 口形ごとの AnimationClip を用意する（各 BlendShape の値をキーにした Clip。表情ライブラリはサンプリングした値を使う）
2. Profile の **表情ライブラリ** で Expression を追加し、Clip を割り当てる。レイヤーはリップシンク用のもの（例: `lipsync`）にする
3. phoneme entry の **Expression** で、その Expression を選ぶ

単一の BlendShape だけを動かす口形も、その BlendShape だけを持つ Clip から Expression を作ります。

## 廃止した形式（HID-533）

`BlendShapePhonemeEntry`（BlendShape 名を直接指定）と `AnimationClipPhonemeEntry`（Clip を直接指定）は廃止しました。表情ごとの差し替えと抑止を、すべて Expression の単位で扱うためです（抑止リストは Expression に対してだけ働きます）。

保存済みのアセットにこれらの entry が残っている場合、型が見つからないため null として読み込まれ、Inspector に「使えない形式」と表示されます。起動時はその entry をスキップして警告を出します。置き換え手順は [migration-slots-to-expressions.md](migration-slots-to-expressions.md) を参照してください。

## サンプル方針

- `MicLipSyncDemo`: `A / I / U / E / O` の口形 Expression を Profile に持ち、各 phoneme entry から参照する最小構成
- `MicLipSyncDemo` の Expression `smile` は、笑顔中の「あ」の口形を `mouth_a_smile` に差し替える例（`phonemeOverrides`）
- `AnimationClipLipSyncDemo`: 口形 Expression の一部（I / U / O）を AnimationClip から作る例
