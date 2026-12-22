# Self-test of eng/Assert-SelfTestReport.ps1. No test framework:  pwsh eng/tests/Test-SelfTestReport.ps1   (exit code 1 on any failed assertion)
$ErrorActionPreference = 'Stop'
$script = Join-Path (Split-Path -Parent $PSScriptRoot) 'Assert-SelfTestReport.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('selftest_report_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$script:failures = 0
function Assert-Exit([int]$expected, [string]$what, [string[]]$lines, [int]$exitCode = 0, [switch]$signed, [switch]$missing) {
    $report = Join-Path $tmp 'report (x) & y.txt'
    if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
    if (-not $missing) { Set-Content -LiteralPath $report -Value $lines -Encoding UTF8 }
    & $script -Report $report -ExitCode $exitCode -RequireSignature:$signed *> $null
    if ($LASTEXITCODE -ne $expected) { $script:failures++; Write-Host "  FAIL: $what (exit $LASTEXITCODE)" } else { Write-Host "  ok:   $what" }
}
try {
    $head = 'LogAnalyzer self-test report'
    $signedLine = 'CHECK release-signature: ok semnătură verificată la pornire'
    $unsigned = @($head, 'CHECK release-signature: not-configured build nesemnat', 'OK   pdf 1 bytes', 'SELF-TEST PASSED')
    $good = @($head, $signedLine, 'OK   pdf 1 bytes', 'SELF-TEST PASSED')
    Assert-Exit 0 'an unsigned build that passed is accepted when no signature is expected' $unsigned
    Assert-Exit 1 'an unsigned build is refused when a signature is expected' $unsigned -signed
    Assert-Exit 0 'a signed build with the ok line is accepted' $good -signed
    Assert-Exit 1 'a non-zero exit code is refused' $good -exitCode 5
    Assert-Exit 1 'a FAILED verdict is refused' @($head, $signedLine, 'REASON x', 'SELF-TEST FAILED')
    Assert-Exit 1 'a REFUSED check is refused' @($head, 'CHECK release-signature: REFUSED (exit 5) x', 'SELF-TEST PASSED')
    Assert-Exit 1 'a failed step is refused' @($head, 'FAIL pdf x', 'SELF-TEST PASSED')
    Assert-Exit 1 'the ok line must be a line of its own' @($head, "OK   x $signedLine", 'SELF-TEST PASSED') -signed
    Assert-Exit 1 'another file is refused' @('date', 'SELF-TEST PASSED')
    Assert-Exit 1 'an empty report is refused' @()
    Assert-Exit 1 'a missing report is refused' @() -missing
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:failures -gt 0) { exit 1 }
exit 0
