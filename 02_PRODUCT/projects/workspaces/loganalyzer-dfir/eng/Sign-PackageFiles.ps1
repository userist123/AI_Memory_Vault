<#
.SYNOPSIS
  Signs files of the package (Authenticode, SHA-256, RFC 3161 time stamp) with the certificate already imported in Cert:\CurrentUser\My and checks the
  result: signed by exactly this certificate, with a time stamp, content intact. Used for the engine, before its SHA-256 is compiled into the application,
  and for the application and the installer scripts.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]] $Files,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9A-Fa-f]{40}\z')][string] $Thumbprint,
    [Parameter(Mandatory)][string] $TimestampUrl
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Refuse([string] $message) { Write-Host "::error::$message"; throw $message }

$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $signtool) { Refuse 'signtool.exe nu a fost găsit' }
& $signtool.FullName sign /fd SHA256 /tr $TimestampUrl /td SHA256 /s My /sha1 $Thumbprint @Files | Out-Host
if ($LASTEXITCODE -ne 0) { Refuse 'signtool sign a eșuat' }
# A certificate of the vendor's own authority is not trusted on the build machine: the thumbprint decides then, and `signtool verify /pa` (which wants a
# trusted chain) is not run.
$trusted = & (Join-Path $PSScriptRoot 'Assert-PackageSigner.ps1') -Files $Files -Thumbprint $Thumbprint
if ($trusted) {
    & $signtool.FullName verify /pa /all @Files | Out-Host
    if ($LASTEXITCODE -ne 0) { Refuse 'signtool verify a eșuat' }
}
