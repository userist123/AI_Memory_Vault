<#
.SYNOPSIS
  Checks the Authenticode signatures the build has just made: every file is signed by exactly the expected certificate, has a time stamp and
  matches its content. Writes $true when Windows also trusts the chain of every file, $false when at least one chain is not trusted here.
.DESCRIPTION
  A certificate of the vendor's own authority is not trusted on the build machine (nor on the customer's): Windows then answers UnknownError or
  NotTrusted for an intact file. The publisher is established by the thumbprint, so that answer is accepted WITH the expected thumbprint.
  HashMismatch, NotSigned, any other status, another thumbprint or a missing time stamp throw.
.PARAMETER GetSignature
  Only for the self-test (eng/tests/Test-PackageSigner.ps1): the signature of a path, instead of Get-AuthenticodeSignature.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]] $Files,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9A-Fa-f]{40}\z')][string] $Thumbprint,
    [scriptblock] $GetSignature = { param($path) Get-AuthenticodeSignature -LiteralPath $path }
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Refuse([string] $message) { Write-Host "::error::$message"; throw $message }

$trusted = $true
foreach ($file in $Files) {
    $s = & $GetSignature $file
    $status = [string]$s.Status
    if (@('Valid', 'UnknownError', 'NotTrusted') -cnotcontains $status) { Refuse "Semnătură refuzată (stare $status): $file" }
    if (-not $s.SignerCertificate -or $s.SignerCertificate.Thumbprint -ne $Thumbprint) { Refuse "Fișierul nu este semnat cu certificatul așteptat: $file" }
    if (-not $s.TimeStamperCertificate) { Refuse "Semnătură fără marcă temporală: $file" }
    if ($status -cne 'Valid') {
        $trusted = $false
        Write-Host "::warning::Lanțul certificatului de semnare nu este de încredere pe această mașină (stare $status, amprenta corectă): $file"
    }
}
return $trusted
