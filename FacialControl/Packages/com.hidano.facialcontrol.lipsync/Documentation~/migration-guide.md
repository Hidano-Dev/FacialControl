# uLipSyncBlendShape 手結線からの移行ガイド

このガイドは、Character Prefab に `uLipSync.uLipSync`、`uLipSyncBlendShape`、`AudioSource`、`uLipSyncMicrophone` などを直接付けていた構成から、`ULipSyncAdapterBinding` を使う構成へ移行するための手順です。

`ULipSyncAdapterBinding` は再生時に必要な uLipSync 系コンポーネントを Host GameObject へ動的に追加します。移行後の Character Prefab には、uLipSync 系コンポーネントを事前に残さないでください。

## 1. 旧コンポーネントを Prefab から取り外す

移行対象の Character Prefab または Scene 上の Character GameObject を開き、旧手結線で追加していた uLipSync 系コンポーネントを削除します。

削除対象は、主に `uLipSync.uLipSync`、`uLipSyncBlendShape`、`uLipSyncMicrophone`、`uLipSyncAsioInput`、リップシンク専用に追加していた `AudioSource` です。ほかの用途で使っている `AudioSource` まで削除しないように、接続先と参照元を確認してから外してください。

この時点で、Character Prefab は FacialControl の通常コンポーネントとモデル構成だけを持つ状態にします。uLipSync の解析器や入力コンポーネントは、以降 `ULipSyncAdapterBinding` が再生時に追加します。

## 2. Profile にリップシンク用レイヤーと ULipSyncAdapterBinding を追加する

対象キャラクターが参照している `FacialCharacterProfileSO` を Inspector で開き、レイヤータブでリップシンク専用のレイヤー（例: `lipsync`、`blend`）を作ってから、Adapter Bindings に `uLipSync` binding を追加し、**対象レイヤー** でそのレイヤーを選びます。音素ごとのソースは起動時にこのレイヤーへ自動でつながります。

入力デバイスは Inspector のポップアップで選びます。値は PlayerPrefs に保存され、Profile には残りません。空のままにすると先頭のマイクが使われます。ASIO ドライバ名に一致する場合は ASIO 入力として解決され、一致しない場合は `UnityEngine.Microphone.devices` の通常マイクとして解決されます。同名デバイスが複数ある環境では、`Disambiguator Index` に 0 始まりの列挙順インデックスを指定します。

Analyzer Profile は任意です。未指定の場合は、パッケージ同梱の既定 uLipSync Profile が `Resources` 経由で使用されます。

## 3. 音素 entry を Inspector で配線する

旧 `uLipSyncBlendShape` で設定していた A / I / U / E / O などの音素マップを、口形の Expression として Profile の表情ライブラリに登録し、`ULipSyncAdapterBinding` の phoneme entry から参照します。新規追加時は A〜O の entry が 5 件プリセットされます。

1 つの BlendShape だけを動かしていた音素も、その BlendShape だけを持つ AnimationClip から Expression を作って割り当てます。BlendShape 名や AnimationClip を entry に直接指定する形式はありません（[phoneme-entry-format-guide.md](phoneme-entry-format-guide.md)）。

## 4. Scene を再生して動作確認する

Scene を Play し、Console に未解決デバイス、Analyzer Profile 読み込み失敗、未解決の口形 Expression のエラーや警告が出ていないことを確認します。

Hierarchy または Inspector で Host GameObject を確認し、再生中に `AudioSource`、`uLipSync.uLipSync`、`uLipSyncMicrophone` または `uLipSyncAsioInput` が動的に追加されることを確認します。再生を停止すると、`ULipSyncAdapterBinding` が追加した uLipSync 系コンポーネントは取り外されます。

口形状が旧構成と異なる場合は、phoneme entry の `Max Weight`、口形 Expression の BlendShape 値、Analyzer Profile、入力デバイス名を順に確認してください。名前を指定したデバイスが見つからない場合、本パッケージは別のデバイスへ自動フォールバックしません（フォールバックはデバイス名が空のときだけ）。正しいデバイス名を選び直してから再度 Play してください。
