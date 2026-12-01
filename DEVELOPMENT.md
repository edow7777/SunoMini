# SunoMini の開発

この手順は v0.7.14 のソースを対象にしています。以前の [検証記録](verification.json) は初回公開版 v0.6.0 のものです。

## ビルド

Windows x64、.NET Framework 4.8、Microsoft Edge WebView2 Runtime が必要です。`build.ps1` は .NET Framework の x64 C# コンパイラーを使い、同梱の WebView2 DLL と `SunoMini.ico` を参照します。

```powershell
.\build.ps1
.\SunoMini.exe
```

ビルド先の EXE が実行中の場合は終了してからビルドしてください。実行には DLL、`player-bridge.js`、`media-bridge.js`、`web/` などの同梱ファイルが必要です。EXE は生成物として Git から除外します。

バージョンは本体左上、EXE の製品バージョン、または起動中の `http://127.0.0.1:9865/health` で確認できます。

## 回帰テスト

Node.js と上記の C# コンパイラーが必要です。

```powershell
.\tests\run-tests.ps1
```

テストは既定では一時フォルダーに作業ファイルを作成します。保存先を指定する場合は `-OutputDirectory <空の作業フォルダー>` を渡してください。JavaScript の回帰テストと Windows のコントロール等のテストを実行します。これらの結果だけで実際の Suno 音源、受取先のログインや OBS 本体での動作を保証するものではありません。

WebView2 が実際に受け取ったテスト用の同期歌詞を OBS 向けの状態に渡し、同意の取り消しで消去する経路は、次のコマンドで個別に検証できます。一時フォルダー内でページと応答を用意して実行します。Node.js や Suno へのログインは不要です。

```powershell
& .\tests\run-tests.ps1 -WebViewSmoke
```

## 構成

| ファイル | 役割 |
| --- | --- |
| `Player.cs` | 本体 UI、設定保存、Suno 連携、OBS 表示サーバー |
| `PlaylistRefresh.cs` | 選択中のリストの読み直しと再生キューの更新 |
| `LyricsTrack.cs`、`LyricsConsentDialog.cs` | 本体の歌詞状態、曲ごとの再取得、歌詞同期の許可画面 |
| `Skin.cs` | カスタム UI と選択メニュー |
| `CoverWindow.cs` | 歌詞カバーのウィンドウと操作 |
| `VolumeControls.cs` | 音量操作の UI |
| `player-bridge.js` | 再生順や曲送り |
| `media-bridge.js` | カバー画像・動画の取得と、内蔵画面が受信した同期歌詞の整理 |
| `OfficialLyricsReader.cs` | 同意後に再生中の曲の公式ページを開く無音の WebView2 |
| `SunoLyricsAuthorization.cs` | Suno のブラウザー認可、接続の維持、権限変更と接続解除 |
| `OfficialMcpLyricsClient.cs` | 公式 MCP が公開する歌詞取得ツールの確認と呼び出し |
| `ConnectedLyricsReader.cs` | 再生中の曲への取得要求、準備中の再試行、曲替わりと同意取り消し時の中断 |
| `initial-library.json` | 初回起動時の公開サンプル |
| `web/` | OBS 表示と歌詞カバー |
| `tests/` | 回帰テスト |

## 公開時の注意

`data/` には個人設定やログインセッション、ブラウザーのキャッシュが入るため共有しません。生成された EXE、ログ、一時ファイルも Git の管理対象外です。コミット前に `git diff --cached` で対象を確認してください。`data` を削除する必要はありません。

WebView2 のライセンスは [WebView2-LICENSE.txt](WebView2-LICENSE.txt)、プロジェクトのライセンスは [LICENSE](LICENSE) を参照してください。
