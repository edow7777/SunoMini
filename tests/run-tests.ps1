param([string]$OutputDirectory,[switch]$NativeOnly,[switch]$WebViewSmoke)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$nativeTests = @('SharedStartupTests', 'SampleLibraryTests', 'UiCheck', 'WindowsSmokeTests', 'DockedControlsTests', 'WindowLayoutTests', 'QueueUiTests', 'LyricsResponseTests', 'LyricsObservationTests', 'LyricsConsentTests', 'DiagnosticsStateTests', 'ObsOutputTests', 'SunoTabTests', 'LyricsCardWindowTests', 'CoverFadeTests')
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework compiler was not found.' }
if ($WebViewSmoke) { $nativeTests = @('LyricsWebViewSmokeTest','LyricsCardTests') }
$internalTests = @('LyricsCardWindowTests','CoverFadeTests','OfficialMcpLyricsTransportTests','SunoLyricsAuthorizationTests','ConnectedLyricsReaderTests','LyricsCardTests')
if (-not $WebViewSmoke) { $nativeTests += @('OfficialMcpLyricsTransportTests','SunoLyricsAuthorizationTests','ConnectedLyricsReaderTests') }
if (-not $NativeOnly -and -not $WebViewSmoke) { Get-Command node -ErrorAction Stop | Out-Null }
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ('SunoMini-tests-' + [Guid]::NewGuid().ToString('N'))
}
$testRoot = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $testRoot) -and (Get-ChildItem -LiteralPath $testRoot -Force | Select-Object -First 1)) {
    throw 'The output directory must be empty to keep the tests isolated.'
}
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
if (-not $NativeOnly -and -not $WebViewSmoke) { foreach ($test in @('test-queue-off.cjs', 'test-modes.cjs', 'test-playlist-refresh.cjs', 'test-cover.cjs', 'cover-fallback-smoke.js', 'passive-lyrics-tests.cjs', 'auto-lyrics.cjs', 'test-compatibility.cjs', 'playback-row-compatibility.cjs')) {
    & node (Join-Path $PSScriptRoot $test) $testRoot
    if ($LASTEXITCODE -ne 0) { throw ('JavaScript regression failed: ' + $test) }
} }
$sources = @('Player.cs','PlaylistRefresh.cs','LyricsConsentDialog.cs','LyricsTrack.cs','LyricsCardWindow.cs','Skin.cs','CoverWindow.cs','VolumeControls.cs','OfficialLyricsReader.cs','OfficialMcpLyricsClient.cs','SunoLyricsAuthorization.cs','ConnectedLyricsReader.cs','WebViewProcessLoopback.cs')
foreach ($file in $sources + @('initial-library.json','build.ps1','app.manifest','SunoMini.ico','SunoMini.exe.config','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $testRoot
}
if ($WebViewSmoke) {
    foreach ($file in @('media-bridge.js', 'player-bridge.js')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $testRoot
    }
}
foreach ($test in $nativeTests) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot ($test + '.cs')) -Destination $testRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot 'SunoMini.exe.config') -Destination (Join-Path $testRoot ($test + '.exe.config'))
}
Push-Location -LiteralPath $testRoot
try {
    & (Join-Path $testRoot 'build.ps1')
    foreach ($test in $nativeTests) {
        if ($test -in $internalTests) {
            & $compiler /nologo /utf8output /target:exe /platform:x64 "/main:$test" "/out:$test.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll /reference:System.Security.dll /reference:System.Management.dll /reference:Microsoft.Web.WebView2.Core.dll /reference:Microsoft.Web.WebView2.WinForms.dll "$test.cs" @sources
        } elseif ($WebViewSmoke) {
            & $compiler /nologo /utf8output /target:exe /platform:x64 "/out:$test.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:Microsoft.Web.WebView2.Core.dll /reference:Microsoft.Web.WebView2.WinForms.dll /reference:SunoMini.exe "$test.cs"
        } else {
            & $compiler /nologo /utf8output /target:exe /platform:x64 "/out:$test.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:SunoMini.exe "$test.cs"
        }
        if ($LASTEXITCODE -ne 0) { throw ('Native control test build failed: ' + $test) }
        $stdout = Join-Path $testRoot ($test + '.stdout.log')
        $stderr = Join-Path $testRoot ($test + '.stderr.log')
        $testArgument = switch ($test) {
            'SunoLyricsAuthorizationTests' { 'oauth-test-data' }
            'LyricsCardTests' { 'lyrics-card-fixture' }
            'LyricsCardWindowTests' { '.' }
            default { 'ui-qa.json' }
        }
        $nativeCheck = Start-Process -FilePath (Join-Path $testRoot ($test + '.exe')) -ArgumentList $testArgument -WorkingDirectory $testRoot -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        $timeout = if ($WebViewSmoke) { 75000 } else { 30000 }
        if (-not $nativeCheck.WaitForExit($timeout)) { throw ('Native control test timed out: ' + $test + '. See ' + $testRoot) }
        $nativeCheck.WaitForExit()
        if ($nativeCheck.ExitCode -ne 0) {
            Get-Content -LiteralPath $stdout, $stderr
            throw ('Native control test failed: ' + $test + '. See ' + $testRoot)
        }
        Write-Output ('PASS: ' + $test)
    }
    if (-not $WebViewSmoke) {
        $nativeResult = Get-Content -LiteralPath (Join-Path $testRoot 'ui-qa.json') -Raw | ConvertFrom-Json
        if (-not $nativeResult.ok) { throw 'Native control test did not pass.' }
    }
} finally { Pop-Location }
if ($WebViewSmoke) {
    Write-Output ('PASS: offline WebView2 response to timed OBS lyrics and revocation. Results: ' + $testRoot)
} else {
    Write-Output ('PASS: playback, cover recovery, passive lyrics, volume presets, and docked/native controls. Results: ' + $testRoot)
}
