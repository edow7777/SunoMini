param([string]$OutputDirectory,[switch]$NativeOnly)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework compiler was not found.' }
Get-Command node -ErrorAction Stop | Out-Null
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path ([IO.Path]::GetTempPath()) ('SunoMini-tests-' + [Guid]::NewGuid().ToString('N'))
}
$testRoot = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $testRoot) -and (Get-ChildItem -LiteralPath $testRoot -Force | Select-Object -First 1)) {
    throw 'The output directory must be empty to keep the tests isolated.'
}
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
if (-not $NativeOnly) { foreach ($test in @('test-queue-off.cjs', 'test-modes.cjs', 'test-cover.cjs', 'cover-fallback-smoke.js', 'lyrics-recovery-tests.js', 'test-compatibility.cjs', 'native-auth-tests.cjs', 'playback-row-compatibility.cjs', 'api-route-auth.cjs')) {
    & node (Join-Path $PSScriptRoot $test) $testRoot
    if ($LASTEXITCODE -ne 0) { throw ('JavaScript regression failed: ' + $test) }
} }
foreach ($file in @('Player.cs','Skin.cs','CoverWindow.cs','VolumeControls.cs','initial-library.json','build.ps1','app.manifest','SunoMini.ico','SunoMini.exe.config','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $testRoot
}
foreach ($test in @('SharedStartupTests', 'SampleLibraryTests', 'UiCheck', 'WindowsSmokeTests', 'DockedControlsTests', 'WindowLayoutTests', 'QueueUiTests', 'LyricsResponseTests', 'LyricsObservationTests', 'DiagnosticsStateTests', 'ObsOutputTests', 'SunoTabTests', 'CoverFadeTests')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot ($test + '.cs')) -Destination $testRoot
    Copy-Item -LiteralPath (Join-Path $repoRoot 'SunoMini.exe.config') -Destination (Join-Path $testRoot ($test + '.exe.config'))
}
Push-Location -LiteralPath $testRoot
try {
    & (Join-Path $testRoot 'build.ps1')
    foreach ($test in @('SharedStartupTests', 'SampleLibraryTests', 'UiCheck', 'WindowsSmokeTests', 'DockedControlsTests', 'WindowLayoutTests', 'QueueUiTests', 'LyricsResponseTests', 'LyricsObservationTests', 'DiagnosticsStateTests', 'ObsOutputTests', 'SunoTabTests', 'CoverFadeTests')) {
        if ($test -eq 'CoverFadeTests') {
            & $compiler /nologo /utf8output /target:exe /platform:x64 /main:CoverFadeTests "/out:$test.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:Microsoft.Web.WebView2.Core.dll /reference:Microsoft.Web.WebView2.WinForms.dll "$test.cs" Player.cs Skin.cs CoverWindow.cs VolumeControls.cs
        } else {
            & $compiler /nologo /utf8output /target:exe /platform:x64 "/out:$test.exe" /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:SunoMini.exe "$test.cs"
        }
        if ($LASTEXITCODE -ne 0) { throw ('Native control test build failed: ' + $test) }
        $stdout = Join-Path $testRoot ($test + '.stdout.log')
        $stderr = Join-Path $testRoot ($test + '.stderr.log')
        $nativeCheck = Start-Process -FilePath (Join-Path $testRoot ($test + '.exe')) -ArgumentList 'ui-qa.json' -WorkingDirectory $testRoot -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
        if (-not $nativeCheck.WaitForExit(30000)) { throw ('Native control test timed out: ' + $test) }
        $nativeCheck.WaitForExit()
        if ($nativeCheck.ExitCode -ne 0) {
            Get-Content -LiteralPath $stdout, $stderr
            throw ('Native control test failed: ' + $test + '. See ' + $testRoot)
        }
        Write-Output ('PASS: ' + $test)
    }
    $nativeResult = Get-Content -LiteralPath (Join-Path $testRoot 'ui-qa.json') -Raw | ConvertFrom-Json
    if (-not $nativeResult.ok) { throw 'Native control test did not pass.' }
} finally { Pop-Location }
Write-Output ('PASS: playback, cover recovery, lyrics recovery, volume presets, and docked/native controls. Results: ' + $testRoot)
