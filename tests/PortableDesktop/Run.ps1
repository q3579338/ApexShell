param([int]$TimeoutSeconds = 100)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..").Path
$runtime = Join-Path $root "artifacts\portable-ui-runtime"
$bridge = Join-Path $runtime "resources\bridge"
$run = Join-Path $root ("artifacts\portable-ui-run-" + [Guid]::NewGuid().ToString("N"))
$executable = Join-Path $runtime "UiCheck.exe"
if ((Get-FileHash -Algorithm SHA256 "$runtime\electron.exe").Hash -ne "EC4AB5BD768C11B5AA5768FAABE122CCD007EBB17718C8280CFF4B5C608BBE7E") {
    throw "Expected the verified Windows x64 Electron 45.7.0 runtime."
}
New-Item -ItemType Directory -Path $run | Out-Null
New-Item -ItemType Directory -Path $bridge -Force | Out-Null
Copy-Item -LiteralPath "$runtime\electron.exe" -Destination $executable -Force
Get-ChildItem -File "$root\src\Bridge\bin\Release\net10.0" | Copy-Item -Destination $bridge -Force
Copy-Item -LiteralPath "$PSScriptRoot\check.cjs" -Destination $run
'{"name":"apexshell-ui-test","main":"check.cjs","version":"1.0.0-preview.1"}' | Set-Content -LiteralPath "$run\package.json" -Encoding ascii
Write-Output $run
& "$root\tests\UiCheck\Start-IsolatedUiCheck.ps1" -Executable $executable -OutputDirectory $run -TimeoutSeconds $TimeoutSeconds
exit $LASTEXITCODE
