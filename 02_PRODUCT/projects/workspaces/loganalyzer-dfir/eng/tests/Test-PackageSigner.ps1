# Self-test of eng/Assert-PackageSigner.ps1 (the signature of the files is simulated; runs on any system).  pwsh eng/tests/Test-PackageSigner.ps1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$script = Join-Path (Split-Path -Parent $PSScriptRoot) 'Assert-PackageSigner.ps1'
$mine = 'AB' * 20
$script:failures = 0
function Signature([string] $status, [string] $thumbprint, [bool] $stamped = $true) {
    [pscustomobject]@{ Status = $status; SignerCertificate = $(if ($thumbprint) { [pscustomobject]@{ Thumbprint = $thumbprint } }); TimeStamperCertificate = $(if ($stamped) { 'tsa' }) }
}
function Run($first, $second) {
    $answers = @{ a = $first; b = $second }
    try { return [string](& $script -Files a, b -Thumbprint $mine -GetSignature { param($p) $answers[$p] }.GetNewClosure() 6>$null) }
    catch { return 'refused' }
}
function Expect([string] $result, [string] $want, [string] $what) {
    if ($result -ceq $want) { Write-Host "  ok:   $what" } else { $script:failures++; Write-Host "  FAIL: $what ($result)" }
}
$good = Signature 'Valid' $mine
Expect (Run $good $good) 'True' 'trusted chain, expected thumbprint'
Expect (Run $good (Signature 'UnknownError' $mine)) 'False' 'own authority (UnknownError), expected thumbprint: accepted, not trusted'
Expect (Run (Signature 'NotTrusted' $mine) $good) 'False' 'NotTrusted with the expected thumbprint: accepted, not trusted'
Expect (Run $good (Signature 'HashMismatch' $mine)) 'refused' 'content changed after signing'
Expect (Run $good (Signature 'NotSigned' '' $false)) 'refused' 'not signed'
Expect (Run (Signature 'UnknownError' ('CD' * 20)) $good) 'refused' 'own authority, another certificate'
Expect (Run (Signature 'Valid' ('CD' * 20)) $good) 'refused' 'trusted chain, another certificate'
Expect (Run $good (Signature 'UnknownError' $mine $false)) 'refused' 'no time stamp'
Expect (Run $good (Signature 'NotSupportedFileFormat' $mine)) 'refused' 'any other status'
if ($script:failures -gt 0) { exit 1 }
exit 0
