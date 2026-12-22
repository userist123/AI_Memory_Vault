<#
.SYNOPSIS
  Checks the report of `--self-test` of a published executable. Exit 0 = accepted, 1 = refused (with the reason as a GitHub error annotation).
.DESCRIPTION
  Accepted only when the exit code is 0, the file is a self-test report that ends with SELF-TEST PASSED, no check is REFUSED and no step failed;
  with -RequireSignature (a signed build) the report must also contain "CHECK release-signature: ok". With -RequireMotor the step "motor" must have
  passed: the application started LogAnalyzer.Motor.exe and read a log through it. Without the engine the application still works, so its self-test
  passes with the line "NOTE motor <why>" and the installer accepts it on a station that does not let the engine start; a package job must not.
  Works on PowerShell 7 and 5.1.
.EXAMPLE
  ./eng/Assert-SelfTestReport.ps1 -Report $report -ExitCode $p.ExitCode -RequireSignature -RequireMotor
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Report,
    [Parameter(Mandatory)][int]$ExitCode,
    [switch]$RequireSignature,
    [switch]$RequireMotor
)
$ErrorActionPreference = 'Stop'
function Fail([string]$message) { Write-Host "::error::Self-test: $message"; exit 1 }

if (-not (Test-Path -LiteralPath $Report -PathType Leaf)) { Fail "raportul lipsește ($Report); codul de ieșire a fost $ExitCode" }
$lines = @(Get-Content -LiteralPath $Report -Encoding UTF8 | Where-Object { $_.Trim() })
$lines | ForEach-Object { Write-Host $_ }
if ($lines.Count -eq 0 -or $lines[0] -cne 'LogAnalyzer self-test report') { Fail 'fișierul nu este un raport self-test' }
if ($ExitCode -ne 0) { Fail "programul a ieșit cu codul $ExitCode" }
if ($lines[-1] -cne 'SELF-TEST PASSED') { Fail 'raportul nu se încheie cu SELF-TEST PASSED' }
if (@($lines | Where-Object { $_ -cmatch '^CHECK \S+: REFUSED' -or $_ -cmatch '^FAIL ' }).Count -gt 0) { Fail 'raportul conține o verificare refuzată sau un pas eșuat' }
if ($RequireSignature -and @($lines | Where-Object { $_.StartsWith('CHECK release-signature: ok ', [StringComparison]::Ordinal) }).Count -eq 0) {
    Fail 'build semnat, dar raportul nu conține "CHECK release-signature: ok"'
}
if ($RequireMotor) {
    $motor = @($lines | Where-Object { $_ -cmatch '^(OK  |NOTE|FAIL) motor( |$)' })
    if ($motor.Count -ne 1) { Fail "raportul are $($motor.Count) pași 'motor', se aștepta unul: motorul de citire a jurnalelor nu a fost probat" }
    if ($motor[0] -cnotmatch '^OK   motor ' -or $motor[0] -match 'motorul rapid lipse') { Fail "motorul de citire a jurnalelor nu a pornit: $($motor[0])" }
}
Write-Host 'OK: self-test acceptat'
exit 0
