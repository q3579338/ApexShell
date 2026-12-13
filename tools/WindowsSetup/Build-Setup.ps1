#Requires -Version 7.3
param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)][string]$Bootstrapper,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$Zip = (Resolve-Path -LiteralPath $Zip).Path
$Bootstrapper = (Resolve-Path -LiteralPath $Bootstrapper).Path
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $Output) { throw 'Choose a new output file.' }
$zipHash = (Get-FileHash -LiteralPath $Zip).Hash
if ($zipHash -ne 'A6F8754E2DB64A3BC42F283E654F290C15B1D600E131CD153533092FE0DBD506') { throw 'Expected the verified r34 Windows ZIP.' }
$sig = Get-AuthenticodeSignature -LiteralPath $Bootstrapper
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false) -ne 'Microsoft Corporation' -or
    (Get-Item -LiteralPath $Bootstrapper).VersionInfo.ProductName -notmatch 'Microsoft Edge') { throw 'Unverified Microsoft WebView2 setup.' }
$webHash = (Get-FileHash -LiteralPath $Bootstrapper).Hash
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$icon = Join-Path $PSScriptRoot '../../src/App/Assets/workbench.ico'
$manifest = Join-Path $PSScriptRoot '../../src/App/app.manifest'
$tmp = [IO.Directory]::CreateTempSubdirectory('ApexShellCompiler-')
$config = Join-Path $tmp.FullName 'Package.cs'
try {
    @"
internal static class Package {
    internal const string Portable = "$zipHash";
    internal const string WebView = "$webHash";
    internal const string Folder = "ApexShell-0.7.1-r34-win-x64";
}
"@ | Set-Content -LiteralPath $config -Encoding utf8BOM
    & $compiler /nologo /optimize+ /platform:x64 /target:winexe "/out:$Output" "/win32icon:$icon" "/win32manifest:$manifest" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$Zip,Portable" "/resource:$Bootstrapper,WebView" "$PSScriptRoot\Setup.cs" $config
    if ($LASTEXITCODE) { throw 'Failed to build setup.' }
    Get-FileHash -LiteralPath $Output
} finally {
    if (Test-Path -LiteralPath $config) { Remove-Item -LiteralPath $config }
    $tmp.Delete()
}
