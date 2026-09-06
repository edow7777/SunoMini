param([string]$OutputDirectory)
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
foreach ($test in @('test-modes.cjs', 'test-cover.cjs')) {
    & node (Join-Path $PSScriptRoot $test) $testRoot
    if ($LASTEXITCODE -ne 0) { throw ('JavaScript regression failed: ' + $test) }
}
foreach ($file in @('Player.cs','Skin.cs','CoverWindow.cs','app.manifest','SunoMini.ico','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $file) -Destination $testRoot
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UiCheck.cs') -Destination $testRoot
Copy-Item -LiteralPath (Join-Path $repoRoot 'SunoMini.exe.config') -Destination (Join-Path $testRoot 'UiCheck.exe.config')
Push-Location -LiteralPath $testRoot
try {
    & $compiler /nologo /utf8output /target:winexe /platform:x64 /out:UiCheck.exe /main:UiCheck /win32manifest:app.manifest /win32icon:SunoMini.ico /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:Microsoft.Web.WebView2.Core.dll /reference:Microsoft.Web.WebView2.WinForms.dll Player.cs Skin.cs CoverWindow.cs UiCheck.cs
    if ($LASTEXITCODE -ne 0) { throw 'Native control test build failed.' }
    $nativeCheck = Start-Process -FilePath (Join-Path $testRoot 'UiCheck.exe') -ArgumentList 'ui-qa.json' -WorkingDirectory $testRoot -WindowStyle Hidden -PassThru
    if (-not $nativeCheck.WaitForExit(30000)) { throw 'Native control test timed out.' }
    if ($nativeCheck.ExitCode -ne 0) { throw ('Native control test failed. See ' + (Join-Path $testRoot 'ui-qa.json')) }
    $nativeResult = Get-Content -LiteralPath (Join-Path $testRoot 'ui-qa.json') -Raw | ConvertFrom-Json
    if (-not $nativeResult.ok) { throw 'Native control test did not pass.' }
} finally { Pop-Location }
Write-Output ('PASS: playback, video recovery, and native controls. Results: ' + $testRoot)
