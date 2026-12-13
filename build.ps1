#Requires -Version 7.3
[CmdletBinding()]
param([string]$XrayArchive)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Build ApexShell on Windows x64.' }
foreach ($command in 'npm.cmd', 'dotnet') { $null = Get-Command $command -ErrorAction Stop }
if ($XrayArchive) { $XrayArchive = (Resolve-Path -LiteralPath $XrayArchive).Path }

Push-Location -LiteralPath $PSScriptRoot
try {
    $output = Join-Path $PSScriptRoot ('artifacts/build-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
    if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
    & ./tools/Prepare-Xray.ps1 -Archive $XrayArchive
    npm.cmd ci --ignore-scripts --no-audit --no-fund
    if ($LASTEXITCODE) { throw 'npm ci failed.' }
    $project = 'src/App/SshWorkbench.csproj'
    dotnet restore $project --configfile NuGet.Config --locked-mode
    if ($LASTEXITCODE) { throw 'dotnet restore failed.' }
    dotnet publish $project --no-restore -c Release -r win-x64 --self-contained true -o $output
    if ($LASTEXITCODE) { throw 'dotnet publish failed.' }
    Copy-Item -LiteralPath ./LICENSE, ./THIRD-PARTY.md -Destination $output
    Write-Output (Join-Path $output 'ApexShell.exe')
} finally {
    Pop-Location
}
