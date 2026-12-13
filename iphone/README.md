# iPhone 版の試作品

Windows 版のキューを iPhone で聴けるかを確かめるための、使い捨ての試作品です。
`iphone-prototype` ブランチにだけあり、`main` (Windows 版の本体) には入れていません。

確かめたいことは 3 つだけです。

1. App Store を通さずに iPhone に入れられるか
2. 画面を閉じたまま、次の曲へ進み続けるか
3. iPhone から Bandcamp のページを取れるか

同期・チェック・キューの移動はまだありません。読み込んだキューは見るだけで、元のファイルは書き換えません。

## iPhone に入れる

必要なもの: Windows PC、USB ケーブル、iTunes、[iloader](https://github.com/nab138/iloader) (公式の配布元は、このリポジトリと iloader.app だけ)、Apple ID。

1. GitHub の Actions →「iphone-prototype」の実行結果から `BenrifyPrototype-ipa` をダウンロードして展開する
2. iPhone を USB でつなぎ、iloader で Apple ID にサインインして、ipa を選んで入れる
3. iPhone の 設定 → 一般 → VPN とデバイス管理 で、自分の Apple ID の開発元を信頼する
4. 設定 → プライバシーとセキュリティ → デベロッパモード をオンにする (再起動する)

無料の Apple ID だと 7 日で起動できなくなります。続けて試すときは、同じ手順で入れ直します。

## キューを渡す

Windows の `%APPDATA%\BandcampBenrify\queues.json` を、iCloud Drive や Dropbox などで iPhone の「ファイル」から見える場所に**コピー**し、アプリの「読み込む」で選びます。

## 確かめる

1. 曲を再生して画面をロックし、3 曲以上そのまま聴く (途中でロック画面の「次へ」も押してみる)
2. Wi-Fi を切って、モバイル通信でも同じように聴く
3. 「記録」を開く。「画面を閉じたまま次の曲へ進んだ」の回数が増えていて、ページ取得の失敗が 0 ならよい
4. うまくいかないときは「記録をコピー」で内容を渡す (曲名が含まれます)

## Bandcamp への負荷

Windows 版と同じ仕組み (同時に 1 件・5 秒以上の間隔・制限応答で停止) を通ります。ページを取るのは、再生する曲と次の 1 曲だけです。3 曲続けて失敗したら止まります。

## PC で動かす

iPhone 用のツールを入れた .NET SDK が `iphone/.dotnet` に入っています (約 3 GB、git の対象外)。PC 版は画面と再生の流れを確かめるためだけのものです。

```powershell
cd iphone   # global.json で .NET 10 に固定しているので、このフォルダで実行する
$env:DOTNET_ROOT = "$PWD\.dotnet"; $env:BENRIFY_DATA_DIR = "$PWD\devdata"
.\.dotnet\dotnet.exe test Tests
.\.dotnet\dotnet.exe build App -f net10.0-windows10.0.19041.0   # PC で動かす版
.\.dotnet\dotnet.exe build App -f net10.0-ios27.2               # iPhone 用のコンパイルの確認
```

## やめるとき

```powershell
git -C D:\claude\bandcamp-benrify worktree remove --force D:\claude\bandcamp-benrify-iphone
git -C D:\claude\bandcamp-benrify branch -D iphone-prototype
git -C D:\claude\bandcamp-benrify push origin --delete iphone-prototype   # push した場合だけ
```
