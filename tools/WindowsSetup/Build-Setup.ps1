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
if ($zipHash -ne '41B80D8D7A8CB7B02FB734746530F823DFD988BD819351B5CF7887C795ED8F6E') { throw 'Expected the verified 1.0.0 Windows ZIP.' }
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
    internal const string Folder = "ApexShell-1.0.0-win-x64";
}
"@ | Set-Content -LiteralPath $config -Encoding utf8BOM
    & $compiler /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe "/out:$Output" "/win32icon:$icon" "/win32manifest:$manifest" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$Zip,Portable" "/resource:$Bootstrapper,WebView" "$PSScriptRoot\Setup.cs" $config
    if ($LASTEXITCODE) { throw 'Failed to build setup.' }
    Get-FileHash -LiteralPath $Output
} finally {
    if (Test-Path -LiteralPath $config) { Remove-Item -LiteralPath $config }
    $tmp.Delete()
}
