# AnimationClipLipSyncDemo

`ULipSyncAdapterBinding` の口形 Expression を、AnimationClip から作るサンプル。

## 使い方

1. Package Manager から `AnimationClipLipSyncDemo` を Import する
2. `Scenes/AnimationClipLipSyncDemo.unity` を開く
3. `Character` GameObject の下へ自分のモデルを配置する
4. BlendShape 名が異なる場合は、`Animations/` 内の I / U / O 用 AnimationClip の BlendShape カーブ名と、表情ライブラリの `mouth_a` / `mouth_e` の BlendShape を合わせる。Clip を直したら Profile の Inspector でベイクし直す
5. **Adapter Bindings → uLipSync** の入力デバイスを選び、Play

## 構成

- リップシンク用の `lipsync` レイヤー（`blend`）。uLipSync binding の **対象レイヤー** が `lipsync` なので、音素ソース `lipsync:a` 〜 `lipsync:o` は起動時に自動でつながる
- 口形 Expression `mouth_a` 〜 `mouth_o`。`mouth_i` / `mouth_u` / `mouth_o` は AnimationClip（時刻 0 の BlendShape 値をベイクしたもの）、`mouth_a` / `mouth_e` は BlendShape 値を直接持つ
- 音素エントリ `A`〜`O` が、それぞれの口形 Expression を参照する
- Analyzer Profile は同梱しない。未指定のまま再生すると、パッケージ同梱の既定 Profile が `Resources.Load` で使われる
