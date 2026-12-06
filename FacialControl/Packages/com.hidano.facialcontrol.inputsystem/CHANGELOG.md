# Changelog

[Keep a Changelog](https://keepachangelog.com/ja/1.1.0/) の形式に準拠し、[セマンティックバージョニング](https://semver.org/lang/ja/) に従う。

## [Unreleased]

### Added

- `InputSystemAdapterBinding` が `IAnalogExpressionBindingDeclaration` を実装した。Analog モードのキーバインディング行を、`OnStart` と同じ規則（InputActionAsset と Slug が揃っているときだけ）で列挙する。Timeline の Edit プレビューで analog expression が反映される

### Changed

- **Overlay 行を、下の顔から Expression へ寄せる合成に変えた（HID-544）。** これまでは重ね先レイヤーの BlendShape を「Expression × 押し込み量」で置き換えていたため、押し込みが浅いと下の表情（笑顔の目など）が消えていた。今は BlendShape ごとに `下 + (Expression − 下) × 押し込み量` で寄せる（1.0.0 より前の、レイヤー重みで寄せていた見た目に戻る。レイヤー重みには触れないので、同じレイヤーに複数の Overlay 行を重ねても奪い合わない）。Analog 行は変わらない
- アクティブな表情の「Overlay の差し替え」（core の `Expression.OverlayOverrides`、HID-544）で、Overlay 行の Expression を差し替えるようにした（例: ジト目の間はまばたきをジト目用にする）。表情の遷移時間でクロスフェードする
- **（破壊的変更）ソース id を改めた（HID-536）。** 移行処理は無い
  - Analog 表情: `<slug>:analog-expression` → `<slug>:analog`
  - Overlay 行: `<slug>:overlay:<重ね先レイヤー名>` → `<slug>:overlay.<重ね先レイヤー名>`。Profile には書かず、起動時に重ね先レイヤーへ自動で足す（`IAdapterBindingTargetLayerInputs`）。同梱サンプルの overlay レイヤーの宣言も外した

## [1.0.0] - 2026-09-25

初回リリース。

### Added

- `InputSystemAdapterBinding`（"Input System"、既定 slug `input-system`）— InputActionAsset / ActionMap / キーバインディング行だけで、表情トリガー（Hold / Toggle）、アナログ駆動、Overlay 重み、Gaze（左右別対応）を結線する
- 入力源 id `<slug>` / `<slug>:analog-expression` / `<slug>:overlay:<slot>` / `<slug>:<channelId>` / `<slug>:<actionName>` の登録と、Add 時の既定レイヤー自動追加
- `ExpressionInputSourceAdapter`（キーボード / コントローラの Action を自動分類して購読する MonoBehaviour。binding が動的に付与）
- 6 種の float InputProcessor（`analogDeadZone` / `analogScale` / `analogOffset` / `analogClamp` / `analogCurve` / `analogInvert`）
- UI Toolkit の `InputSystemAdapterBindingDrawer`（Overlay slot は Profile の Slots からドロップダウン）
- サンプル `Multi Source Blend Demo`（Scene / Profile / InputActionAsset / AnimationClip / HUD）
