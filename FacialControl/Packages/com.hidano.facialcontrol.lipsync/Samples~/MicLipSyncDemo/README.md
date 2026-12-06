# MicLipSyncDemo

`ULipSyncAdapterBinding` をマイク入力で使う最小サンプル。

## 使い方

1. Package Manager から `MicLipSyncDemo` を Import する
2. `Scenes/MicLipSyncDemo.unity` を開く
3. `Character` GameObject の下へ自分のモデルを配置する
4. `Profiles/MicLipSyncDemoProfile.asset` の **Adapter Bindings → uLipSync** で、入力デバイスのポップアップから使用するマイクを選ぶ（選択は PlayerPrefs に保存される。空のままなら先頭のマイクが使われる）
5. モデルの口 BlendShape 名が `A / I / U / E / O` でない場合は、表情ライブラリの口形 Expression（`mouth_a` 〜 `mouth_o`）の BlendShape を合わせる。口形を複数 BlendShape で作りたい場合は、Expression に AnimationClip を割り当てる
6. Play

## 構成

- リップシンク用の `lipsync` レイヤー（`blend`）。uLipSync binding の **対象レイヤー** が `lipsync` なので、音素ソース `lipsync:a` 〜 `lipsync:o` は起動時に自動でつながる（レイヤーのソース欄は空）
- 口形 Expression `mouth_a` 〜 `mouth_o`（`Face` の BlendShape `A`〜`O` を 1 にする）と、それを参照する音素エントリ `A`〜`O`
- Expression `smile` は **リップシンクの口形の差し替え** で、笑顔中の「あ」の口形を `mouth_a_smile`（`Face` の BlendShape `A_smile`）に差し替える例。モデルにその BlendShape が無ければ差し替えを消すか、名前を合わせる
- Scene 上の `Character` には `FacialController` と `Animator` だけが付いており、`uLipSync` / `uLipSyncMicrophone` / `AudioSource` は再生時に binding が動的に追加し、停止時に取り外す
- Analyzer Profile は同梱しない。未指定のまま再生すると、パッケージ同梱の既定 Profile が `Resources.Load` で使われる
