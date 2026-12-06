# Profile Variant

衣装違いのモデルなどで、ほとんど同じ `FacialCharacterProfileSO` を複数使い分けるための仕組み。Material Variant と同じく、base の Profile を継承し、違うところだけを Variant に持たせる。base を直すと Variant にも反映されるので、Profile を全部直して回る必要がなくなる。

## 作り方

1. Project ウィンドウで base にする Profile を選ぶ。
2. `Assets > Create > FacialControl > Facial Character Profile Variant` を選ぶ。
3. base と同じフォルダに「{base 名} Variant」ができる（base がパッケージ内にあるときは `Assets` 直下）。

Variant の Inspector の上部「Profile Variant」欄で、base を後から差し替えられる。

## 上書きできるもの

| 対象 | 単位 |
|------|------|
| 参照モデル | 欄の左のトグルで上書き |
| ベース表情 | タブ単位（「ベース表情を上書きする」） |
| 目線 | タブ単位（目線を下げる表情を含む） |
| 表情 | 表情ごとに AnimationClip / 遷移時間 / 抑止する表情 |
| Adapter Binding | フィールド単位（各 binding の「Variant の上書き」）。リストのフィールドはリスト丸ごと。有効 / 無効も上書きできる |
| Variant だけの Adapter Binding | 「+ Adapter Binding を追加」で追加できる（base の binding の後ろに並ぶ） |

上書きしていない欄は灰色で、base の値を表示する。トグルをオフにすると base の値に戻る。

次のものは base のまま変えられない。

- レイヤー（追加・削除・名前・優先度などすべて）
- 表情の構成（追加・削除・並び・id・名前・所属レイヤー・layerOverrideMask）、リップシンクの口形の差し替え、Overlay の差し替え
- base の Adapter Binding の削除・並べ替え・Slug（使わない binding は有効 / 無効を上書きして無効にする）
- Variant の Variant（base に Variant は指定できない）

## base の変更の反映

Variant は base と上書きを合成した結果を自分のフィールドに持つ。ランタイム・Timeline・REC は Variant を通常の Profile と同じに扱う。

base の変更は次のタイミングで Variant に流し込まれる。

- base の .asset が保存されたとき（Inspector の自動保存を含む）
- Play に入る直前とビルドの直前
- Variant の Inspector の自動保存

流し込んだ Variant は `StreamingAssets/FacialControl/{Variant 名}/profile.json` を書き出し直す（Timeline のベイクもこれで更新対象になる）。profile.json は合成済みの内容で、スキーマは通常の Profile と同じ。ビルド後に base の profile.json を差し替えても Variant には反映されない。

## 紐付かなくなった上書き

上書きは表情の id と binding の Slug で base と紐付ける。base で id や Slug を変えたり、表情・binding を消したりすると、その上書きは紐付かなくなる。上書きの値は残り、Variant の Inspector の上部に一覧で出る。「付け直す」で base の別の表情・binding に付け直すか、「削除」で消す。

ほかにも Inspector の上部に次の警告が出る。

- 上書きした「抑止する表情」に、base に無い表情 id がある
- base の binding と Variant だけの binding で Slug が重複している（重複したままでは保存できない）

## 他のツール

- **ルーティングエディタ**: Variant から開くと、注意書きを出して base を編集する（レイヤーの構成は base のもの）。base が書き込めない場所（Registry / Git から入れたパッケージ）にあるときは開かない。
- **Expression 作成ツール**: 表情の一覧は Variant のもの（AnimationClip を上書きした表情は Variant の clip）。上書きしていない表情の clip は base と共有なので、編集は base と、その clip を上書きしていないすべての Variant に効く。Variant のときは注意書きを出す。
