$ErrorActionPreference = 'Stop'
$playerRoot = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework compiler was not found.' }
Push-Location -LiteralPath $playerRoot
try {
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /utf8output /out:SunoMini.exe /win32manifest:app.manifest /win32icon:SunoMini.ico /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /reference:System.Security.dll /reference:System.Management.dll /reference:Microsoft.Web.WebView2.Core.dll /reference:Microsoft.Web.WebView2.WinForms.dll Player.cs PlaylistRefresh.cs LyricsConsentDialog.cs LyricsTrack.cs LyricsCardWindow.cs Skin.cs CoverWindow.cs VolumeControls.cs OfficialLyricsReader.cs OfficialMcpLyricsClient.cs SunoLyricsAuthorization.cs ConnectedLyricsReader.cs WebViewProcessLoopback.cs
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally { Pop-Location }
