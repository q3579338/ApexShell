#Requires -Version 7.3
[CmdletBinding()]
param([string]$Archive)

$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '../vendor/Xray'
$target = Join-Path $dir 'xray.exe'
$url = 'https://github.com/XTLS/Xray-core/releases/download/v26.11.9/Xray-windows-64.zip'
$zipHash = '1262522266337B824F07BEB8E1375786B437683B3890105469088F8E17E0A69D'
$exeHash = '1CA7A2CF61BA2C5D20B21A80D405B57933939751081CB289F07BD8DDF7CC3185'

function Assert-FileHash([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 mismatch: $Path"
    }
}
if (Test-Path -LiteralPath $target) {
    Assert-FileHash $target $exeHash
    Write-Output 'Verified vendor/Xray/xray.exe'
    return
}
$temp = [IO.Directory]::CreateTempSubdirectory('apexshell-build-')
$exe = Join-Path $temp.FullName 'xray.exe'
try {
    if (!$Archive) {
        $Archive = Join-Path $temp.FullName 'xray.zip'
        Invoke-WebRequest -Uri $url -OutFile $Archive -TimeoutSec 180
    }
    $Archive = (Resolve-Path -LiteralPath $Archive).Path
    Assert-FileHash $Archive $zipHash
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $entry = $zip.GetEntry('xray.exe')
        if (!$entry) { throw 'Archive does not contain xray.exe.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $exe)
    } finally {
        $zip.Dispose()
    }
    Assert-FileHash $exe $exeHash
    [IO.File]::Copy($exe, $target, $false)
    Write-Output 'Verified and installed vendor/Xray/xray.exe'
} finally {
    if ($exe -and (Test-Path -LiteralPath $exe)) { Remove-Item -LiteralPath $exe }
    $download = Join-Path $temp.FullName 'xray.zip'
    if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    $temp.Delete()
}
