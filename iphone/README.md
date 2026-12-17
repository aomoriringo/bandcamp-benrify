# iPhone 版の試作品

Windows 版のキューを iPhone で聴けるかを確かめるための、使い捨ての試作品です。
`iphone-prototype` ブランチにだけあり、`main` (Windows 版の本体) には入れていません。

確かめたいことは 3 つだけです。

1. App Store を通さずに iPhone に入れられるか
2. 画面を閉じたまま、次の曲へ進み続けるか
3. iPhone から Bandcamp のページを取れるか

3 つとも成り立ったので (2026-12-14)、家の Wi-Fi で Windows とチェックやキューの移動を同期する機能を作っている途中です。iPhone 側と Windows 側ができていて、実機の iPhone と Windows をつなぐ確認がまだです。決めたことは [設計書](docs/2026-12-13-sync-design.md)、進み具合は [手順書](docs/2026-12-13-sync-plan.md) にあります。

「読み込む」で入れたキューは見るだけで、元のファイルは書き換えません。

## iPhone に入れる

必要なもの: Windows PC、USB ケーブル、iTunes、[iloader](https://github.com/nab138/iloader) (公式の配布元は、このリポジトリと iloader.app だけ)、Apple ID。

1. GitHub の Actions →「iphone-prototype」の実行結果から `BenrifyPrototype-ipa` をダウンロードして展開する
2. iPhone を USB でつなぎ、iloader で Apple ID にサインインして、ipa を選んで入れる
3. iPhone の 設定 → 一般 → VPN とデバイス管理 で、自分の Apple ID の開発元を信頼する
4. 設定 → プライバシーとセキュリティ → デベロッパモード をオンにする (再起動する)

無料の Apple ID だと 7 日で起動できなくなります。続けて試すときは、同じ手順で入れ直します。

### Mac から iPhone に入れる

Xcode 27.2 があれば、iloader を使わずに入れられます。

1. iPhone を USB でつないで「信頼」を選び、デベロッパモードをオンにする
2. Xcode の Settings →「Apple Accounts」で Apple ID にサインインする
3. Xcode で、Bundle ID が `io.github.aomoriringo.benrify.prototype` の空の iOS アプリを作り (リポジトリの外に置く)、「Signing & Capabilities」で自分の Team を選び、つないだ iPhone を実行先にしてビルドする。証明書と 7 日間のプロファイルができる。期限が切れたら、もう一度ビルドすれば作り直せるはず (まだ試していない)
4. 署名を指定してビルドし、入れる。値は自分のものに置き換え、リポジトリには書かない

```bash
export DEVELOPER_DIR=/Applications/Xcode-27.2.0.app/Contents/Developer DOTNET_ROOT="$PWD/.dotnet" PATH="$PWD/.dotnet:$PATH"
security find-identity -v -p codesigning   # 証明書の 40 桁の値
ls ~/Library/Developer/Xcode/UserData/Provisioning\ Profiles   # プロファイルの UUID
dotnet build App -f net10.0-ios27.2 -c Release -p:RuntimeIdentifier=ios-arm64 -p:EnableCodeSigning=true -p:CodesignRequireProvisioningProfile=true -p:CodesignKey=<証明書> -p:CodesignProvision=<UUID>
xcrun devicectl list devices   # iPhone の Identifier
xcrun devicectl device install app --device <Identifier> App/bin/Release/net10.0-ios27.2/ios-arm64/BandcampBenrify.Phone.app
```

初回は、iPhone の 設定 → 一般 → VPN とデバイス管理 で開発元を信頼するまで起動できません。

つないであれば、アプリの記録を Mac から読めます (曲名が含まれるので、リポジトリの外に写します)。

```bash
xcrun devicectl device copy from --device <Identifier> --domain-type appDataContainer --domain-identifier io.github.aomoriringo.benrify.prototype --source Library/journal.txt --destination <写す先>
```

## キューを渡す

Windows の `%APPDATA%\BandcampBenrify\queues.json` を、iCloud Drive や Dropbox などで iPhone の「ファイル」から見える場所に**コピー**し、アプリの「読み込む」で選びます。

## 画面

- **キュー**: 上でキューを選び、曲を押すと再生が始まって「再生中の画面」が開きます。一覧の下には、再生中の曲と 5 つのボタン (ランダム・前へ・再生/一時停止・次へ・1 曲リピート) が出ます。曲名を押すと再生中の画面がまた開きます。右上の歯車で「設定」を開きます。
- **再生中の画面**: ジャケットを大きく出し、背景にぼかしたジャケットを敷きます。ボタンはアイコンで、左から ランダム・前へ・再生/一時停止・次へ・1 曲リピート。PC と連携していれば「チェックして次へ」「別のキューへ」もここにあります。下に払うか「⌄」で閉じても、再生は続きます。
- **設定**: 「同期」(連携の状態と「同期」のボタン)、「表示」(チェック済みの曲を一覧に出さない)、「そのほか」(ログ)。同期すると Windows のデータが変わるので、まだ送っていない操作があれば、件数を出して確かめてから送ります。
- **ログ** (設定 → ログ): 再生とページ取得の記録。

## 確かめる

1. 曲を再生して画面をロックし、3 曲以上そのまま聴く (途中でロック画面の「次へ」も押してみる)
2. Wi-Fi を切って、モバイル通信でも同じように聴く
3. 「設定」→「ログ」を開く。「画面を閉じたまま次の曲へ進んだ」の回数が増えていて、ページ取得の失敗が 0 ならよい
4. うまくいかないときは「ログをコピー」で内容を渡す (曲名が含まれます)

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

## Mac のシミュレータで動かす

Xcode 27.2 と ffmpeg が要ります。初回だけ、iOS 用のツールを入れた .NET を `iphone/.dotnet` に作ります (約 3 GB、git の対象外、`sudo` は不要)。

```bash
cd iphone
mkdir -p .dotnet && cp -R /usr/local/share/dotnet/. .dotnet/
.dotnet/dotnet workload install maui-ios
```

ビルドしてシミュレータに入れます。

```bash
export DEVELOPER_DIR=/Applications/Xcode-27.2.0.app/Contents/Developer DOTNET_ROOT="$PWD/.dotnet" PATH="$PWD/.dotnet:$PATH"
dotnet test Tests
dotnet build App -f net10.0-ios27.2 -p:RuntimeIdentifier=iossimulator-arm64
xcrun simctl install booted App/bin/Debug/net10.0-ios27.2/iossimulator-arm64/BandcampBenrify.Phone.app
```

Bandcamp につながずに再生を試すためのデータ (20 秒の音 5 曲と、わざと失敗する 2 曲) を作って渡します。期限は 2 日なので、切れたら作り直します。

```bash
python3 make-devdata.py
data="$(xcrun simctl get_app_container booted io.github.aomoriringo.benrify.prototype data)/Library"
cp devdata/queues.json "$data/" && cp -R devdata/cache "$data/"
xcrun simctl launch --terminate-running-process booted io.github.aomoriringo.benrify.prototype
python3 -m http.server 8765 --bind 127.0.0.1 --directory devdata/audio
```

`Info.plist` を変えたときは、`dotnet build` に `--no-incremental` を付けます。付けないと、古いままの `Info.plist` が入ることがあります。

## Windows なしで同期を試す

`FakePc` は、Windows の Benrify の代わりに同期の相手をする確認用のプログラムです。`--dir` で渡したフォルダのデータだけを読み書きします。**普段のデータのフォルダは渡さないでください。** 環境変数は上と同じです。

```bash
python3 make-devdata.py   # devdata/pc に、自作の音のキュー 3 つとチェック 1 件を作る
dotnet run --project FakePc -- --dir devdata/pc
```

出てきた `benrify-sync://` のリンクを、別のターミナルからシミュレータで開くと、連携する確認が出ます。リンクには合言葉が入っているので、リポジトリに書きません。

```bash
xcrun simctl openurl booted '<リンク>'
```

動かしているあいだに打てる命令: `show` (キューとチェックを見る)、`unpair` (連携を解除して新しいリンクを出す)、`fail` (次の保存を失敗させる)、`drop` (次の返事を送らずに切る)、`quit`。

普通は Mac の中からしかつなげません。実機とつなぐときだけ `--lan` を付けます (まだ試していません)。

## やめるとき

```powershell
git -C D:\claude\bandcamp-benrify worktree remove --force D:\claude\bandcamp-benrify-iphone
git -C D:\claude\bandcamp-benrify branch -D iphone-prototype
git -C D:\claude\bandcamp-benrify push origin --delete iphone-prototype   # push した場合だけ
```
