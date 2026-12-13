# 引き継ぎメモ (Mac で続きをする Claude 向け)

Windows の PC で進めていた iPhone 版の試作を、MacBook Air で続けるためのメモ。
このリポジトリは公開されているので、**個人情報 (メールアドレス、Apple ID、キューの中身など) をここやコミットに書かない。**

## 守ること

- 返事は日本語で。
- **Bandcamp に過剰なリクエストを送らない。** 必ず Core の `ThrottledHttpClient` を通す (同時に 1 件・間隔つき)。まとめて先読みしない。確認に使う曲も数曲だけにする。
- **試作品を本体に混ぜない。** 変更はこの `iphone-prototype` ブランチの `iphone/` だけ。`main` と `src/` は変えない。全部やめる可能性がある。
- コミットと push は、頼まれてから。
- 不具合は、推測で直す前に再現させる。
- Windows 版の利用者のキューやデータを壊さない。読み込んだ `queues.json` は書き換えない。

## 決まっていること

- App Store での正式リリースはしない。それが必須だと分かったら、案ごとやめる。
- まず使うのは本人だけ。無料の Apple ID で入れる (7 日で期限切れ)。
- Windows 版の利用者は複数いる。**ほかの人のデータと混ざることは絶対にあってはならない。**
- iPhone 版に「探す」は要らない。Windows のキューを外で聴き、外でしたチェックと、曲の別キューへの移動が Windows に反映されればよい。

## 同期の案 (まだ承認されていない・未着手)

- 共有サーバーは置かず、本人の Dropbox の専用フォルダを使う。QR で渡す鍵で暗号化し、つないだアカウントが変わったら同期しない。
- キューの中身は Windows → iPhone の一方向。iPhone からは「チェックした」「移した」という操作の記録だけを返し、Windows が自分のキューに適用する。
- 無料の Apple ID で入れるアプリでは iCloud は使えない。

## いまの状態

できていること:

- `queues.json` の読み込み、キューの選択、再生 (順番 / ランダム)、ロック画面の操作、「記録」画面。中身は `README.md` を参照。
- PC 上の確認版で、再生、「次へ」、曲が終わったあとの自動の切り替えを確認した。
- テスト 8 件が通る (`iphone` フォルダで `dotnet test Tests`)。
- GitHub の Mac (`xcode-27`) でのビルドが通り、署名なしの ipa ができた (Actions の `iphone-prototype`。成果物は 14 日で消える)。`iphone/` を変えて push すると自動で動く。

**iPhone の実機ではまだ一度も動かしていない。** `App/Platforms/iOS/IosAudioQueue.cs` はコンパイルしか確かめていない。

はまったところ:

- `net10.0-ios` とだけ書くと iOS 26.0 用の部品が選ばれ、Xcode 27.2 ではビルドできない。`net10.0-ios27.2` と書く。
- .NET 11 が入っていると、そちらが選ばれて iOS 27.2 用の部品が見つからない。`iphone/global.json` で .NET 10 に固定してあるので、`dotnet` は必ず `iphone` フォルダで実行する。
- iOS 27 の SDK で作ったアプリは、`UIApplicationSceneManifest` と `SceneDelegate` がないと起動時に落ちる (対応済み)。
- `queues.json` には音声の URL が入っていない。iPhone が作品のページから取る (URL の期限は約 1 日)。

## 次にすること

1. 環境を確かめる: `sw_vers`、`xcodebuild -version` (27.2)、`iphone` フォルダでの `dotnet --version` (10.0.4xx)。iOS 用のツールは `iphone` フォルダで `dotnet workload install maui-ios` (権限のエラーが出たら `sudo` が要る。本人に頼む)。
2. iPhone を USB でつなぎ、アプリを実機に入れる。csproj は署名を切ってある (`EnableCodeSigning=false`) ので、実機に入れるときは有効にする。無料の Apple ID では、同じ Bundle ID の空のアプリを Xcode で一度実機に入れて、プロビジョニング プロファイルを作らせる必要があるかもしれない。Bundle ID はほかの人と重ならないものに変えてよい。Apple ID の入力は本人にしてもらう。
3. 本人に `README.md` の「確かめる」をしてもらう。見るのは次の 3 つ。
   - App Store を通さずに入れられるか
   - 画面を閉じたまま、次の曲へ進み続けるか
   - iPhone から Bandcamp のページを取れるか
4. 3 つとも成り立ったら、同期の作り方を本人と決める。どれかがだめなら、やめるかどうかを聞く。

Windows の `queues.json` は `%APPDATA%\BandcampBenrify\queues.json` にある。本人が iCloud Drive などに**コピー**して iPhone に渡す。リポジトリには入れない。
