param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$TestFolder)
$ErrorActionPreference='Stop'
$exe = (Resolve-Path -LiteralPath $Setup).Path
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($TestFolder)
if(Test-Path -LiteralPath $dest){throw 'Use a fresh test directory.'}
$null=New-Item -ItemType Directory -Path $dest
$probe=Join-Path $dest 'Probe.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 "/out:$probe" "$PSScriptRoot\Probe.cs"
if ($LASTEXITCODE) { throw 'Compiler failed.' }
& $probe $exe $dest
if($LASTEXITCODE){throw 'Installer checks failed.'}
$signature=Get-AuthenticodeSignature -LiteralPath (Join-Path $dest 'setup-check.exe')
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation,'){throw 'Invalid signature.'}
Write-Output 'PASS embedded Microsoft setup signature.'
& (Join-Path $PSScriptRoot '../../tests/UiCheck/Test-Published.ps1') -Executable (Join-Path $dest 'ApexShell/ApexShell.exe')