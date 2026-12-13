# Requires PowerShell 7, .NET 10 SDK, Python with asyncssh, WebView2 and the normal app build dependencies.
# Each case starts on a private desktop with disposable workspace data and loopback-only SSH.
[CmdletBinding()]
param(
    [ValidateSet('tree','windows','fanout','pressure','capacity','restore','filesync','insights','soak')]
    [string[]]$Cases = @('tree','windows','fanout','pressure','capacity','restore','filesync','insights'),
    [ValidateRange(1,30)][int]$TreeRounds = 6,
    [ValidateRange(60,86400)][int]$SoakSeconds = 1800,
    [ValidateRange(1,128)][int]$SoakRows = 4,
    [string]$Dotnet = 'dotnet',
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$exe = Join-Path $PSScriptRoot 'bin/Release/net10.0-windows/win-x64/UiCheck.exe'
if (-not $NoBuild) {
    & $Dotnet build (Join-Path $PSScriptRoot 'UiCheck.csproj') -c Release -r win-x64 --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build UiCheck Release first.' }
$folder = Join-Path $root ('artifacts/pressure-suite-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$names = @('APEXSHELL_TREE_CHECK', 'APEXSHELL_TREE_ROUNDS', 'APEXSHELL_LATENCY_CHECK', 'APEXSHELL_TAB_CAPACITY', 'APEXSHELL_SOAK_SECONDS', 'APEXSHELL_SOAK_ROWS')
$prior = @{}
foreach ($name in $names) { $prior[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    foreach ($case in $Cases) {
        $env:APEXSHELL_TREE_CHECK = if ($case -eq 'tree') { '1' } else { '0' }
        $env:APEXSHELL_TREE_ROUNDS = "$TreeRounds"
        $env:APEXSHELL_LATENCY_CHECK = '1'
        $env:APEXSHELL_TAB_CAPACITY = if ($case -eq 'capacity') { '1' } else { $case.ToLowerInvariant() }
        $env:APEXSHELL_SOAK_SECONDS = "$SoakSeconds"
        $env:APEXSHELL_SOAK_ROWS = "$SoakRows"
        $maxSeconds = if ($case -eq 'soak') { $SoakSeconds + 330 } else { 210 }
        $out = Join-Path $folder $case
        Write-Output "Running $case in $out"
        & (Join-Path $PSScriptRoot 'Start-IsolatedUiCheck.ps1') -Executable $exe -OutputDirectory $out -TimeoutSeconds $maxSeconds
        if ($LASTEXITCODE -ne 0) { throw "$case failed (exit $LASTEXITCODE). See $out" }
        $log = Join-Path $out 'ui-check.log'
        if (-not (Select-String -LiteralPath $log -Pattern '^PASS ' -Quiet)) { throw "No PASS evidence in $log" }
    }
    Write-Output "PASS requested pressure checks. Logs in $folder"
}
finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $prior[$name]) }
}
