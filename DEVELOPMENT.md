# SunoMini の開発

このリポジトリは v0.6.0 を初回コミットとして保存したもので、それ以前の作業を Git 履歴として再現したものではありません。この手順は v0.7.9 のソースを対象にしています。以前の [検証記録](verification.json) は初回公開版 v0.6.0 のものです。

## ビルド

Windows x64、.NET Framework 4.8、Microsoft Edge WebView2 Runtime が必要です。`build.ps1` は .NET Framework の x64 C# コンパイラーを使い、同梱の WebView2 DLL と `SunoMini.ico` を参照します。

```powershell
.\build.ps1
.\SunoMini.exe
```

ビルド先の EXE が実行中の場合は終了してからビルドしてください。実行には DLL、`player-bridge.js`、`media-bridge.js`、`web/` などの同梱ファイルが必要です。EXE は生成物として Git から除外します。

バージョンは本体左上または EXE の製品バージョンで確認できます。v0.7.9 配布版では `/health` とカバーフェード検証結果が v0.7.8、Windows のアプリケーションマニフェストが 0.6.0.0 の表記です。

## 回帰テスト

Node.js と上記の C# コンパイラーが必要です。

```powershell
.\tests\run-tests.ps1
```

テストは既定では一時フォルダーに作業ファイルを作成します。保存先を指定する場合は `-OutputDirectory <空の作業フォルダー>` を渡してください。JavaScript の回帰テストと Windows のコントロール等のテストを実行します。これらの結果だけで実際の Suno 音源、受取先のログインや OBS 本体での動作を保証するものではありません。

## 構成

| ファイル | 役割 |
| --- | --- |
| `Player.cs` | 本体 UI、設定保存、Suno 連携、OBS 表示サーバー |
| `Skin.cs` | カスタム UI と選択メニュー |
| `CoverWindow.cs` | 歌詞カバーのウィンドウと操作 |
| `VolumeControls.cs` | 音量操作の UI |
| `player-bridge.js` | 再生順や曲送り |
| `media-bridge.js` | カバー動画と歌詞の取得 |
| `initial-library.json` | 初回起動時の公開サンプル |
| `web/` | OBS 表示と歌詞カバー |
| `tests/` | 回帰テスト |

## 公開時の注意

`data/` には個人設定やログインセッション、ブラウザーのキャッシュが入るため共有しません。生成された EXE、ログ、一時ファイルも Git の管理対象外です。コミット前に `git diff --cached` で対象を確認してください。`data` を削除する必要はありません。

WebView2 のライセンスは [WebView2-LICENSE.txt](WebView2-LICENSE.txt)、プロジェクトのライセンスは [LICENSE](LICENSE) を参照してください。
