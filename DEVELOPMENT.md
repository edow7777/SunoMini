# SunoMiniの開発

このリポジトリは、2026-09-07時点のv0.6.0を初回コミットとして保存したものです。過去の作業をGitのコミット履歴として再現したものではありません。各版での機能追加・修正・実機検証の記録はREADMEと `verification.json` にあります。

## ビルド

Windows x64、.NET Framework 4.8、Microsoft Edge WebView2 Runtimeを利用します。WebView2 SDKの必要なDLLはライセンスと一緒に管理しているため、このリポジトリを取得した後、そのままビルドできます。

```powershell
.\build.ps1
.\SunoMini.exe
```

ビルド先のexeが実行中の場合は、終了してからビルドしてください。実行ファイルは生成物としてGitから除外しています。アイコンのICO・PNG・SVGはソースと一緒に管理します。

## 回帰テスト

Node.jsが必要です。次のコマンドでJavaScriptの再生順・動画復帰処理と、WinFormsの設定移行・アイコン操作を確認します。

```powershell
.\tests\run-tests.ps1
```

テストは一時フォルダーで実行し、普段使う `data` やSUNOのログイン情報にはアクセスしません。保存先を指定する場合は、`-OutputDirectory <空の作業フォルダー>` を渡します。音源の通信やOBS実機を使う試験ではありません。

個別のJavaScriptテストは次のように実行できます。

```powershell
node .\tests\test-modes.cjs
node .\tests\test-cover.cjs
```

実音源での確認項目と制限はREADMEの「検証状況と制限」を参照してください。`verification.json` は配布したv0.6.0の検証記録で、そこにあるハッシュは当時の配布ファイルのものです。

## 構成

| ファイル | 役割 |
| --- | --- |
| `Player.cs` | 本体UI、設定保存、SUNOとの連携、OBS表示サーバー |
| `Skin.cs` | アイコンとカスタムUI、プレイリスト選択メニュー |
| `CoverWindow.cs` | 歌詞カバーのウィンドウと操作バー |
| `player-bridge.js` | 再生順、ランダム、リピート、曲送り |
| `media-bridge.js` | カバー動画と同期歌詞の取得 |
| `web/` | OBS表示と歌詞カバーの描画 |
| `tests/` | オフラインで実行できる回帰テスト |

## Gitに保存する範囲

ソース、アイコン、ビルド手順、回帰テスト、検証記録、必要なWebView2 SDKのDLLとライセンスを管理します。

`data/` 全体、ログインセッション、個人設定、生成されたexe、ショートカット、ログ、作業用ファイルは `.gitignore` で除外します。`data` を削除しないでください。SUNOへのログイン状態と登録内容は、このGitリポジトリとは別にローカルで保持されます。

GitHubの公開リポジトリは [edow7777/SunoMini](https://github.com/edow7777/SunoMini) です。ローカルのコミットは `git push origin main` で反映します。コミット前に `git diff --cached` で保存対象を確認してください。
