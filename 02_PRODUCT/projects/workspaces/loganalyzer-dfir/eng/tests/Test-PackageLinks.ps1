# Self-test of eng/Test-PackageLinks.ps1, and of the links of the documents the workflow packages.  pwsh eng/tests/Test-PackageLinks.ps1
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script = Join-Path $workspace 'eng/Test-PackageLinks.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('package_links_' + [guid]::NewGuid().ToString('N'))
$script:failures = 0
function Assert-Exit([int]$expected, [string]$what, [string]$package) {
    & $script -PackageDirectory $package *> $null
    if ($LASTEXITCODE -ne $expected) { $script:failures++; Write-Host "  FAIL: $what (exit $LASTEXITCODE)" } else { Write-Host "  ok:   $what" }
}
function New-Package([string]$name, [string]$guide) {
    $root = Join-Path $tmp $name
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'docs') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'LICENTA.md') -Value 'x'
    Set-Content -LiteralPath (Join-Path $root 'docs/B.md') -Value 'x'
    Set-Content -LiteralPath (Join-Path $root 'docs/A.md') -Value $guide
    $root
}
try {
    Set-Content -LiteralPath (New-Item -ItemType File -Force -Path (Join-Path $tmp 'outside.md')) -Value 'x'
    Assert-Exit 0 'links that resolve inside the package' (New-Package 'good' '[b](B.md#s) [l](../LICENTA.md "t") [w](https://exemplu.invalid/x.md) [s](#s)')
    Assert-Exit 1 'a missing target' (New-Package 'missing' '[x](ANEXA.md)')
    Assert-Exit 1 'a target outside the package' (New-Package 'outside' '[x](../../outside.md)')
    Assert-Exit 1 'a broken reference definition' (New-Package 'reference' '[x]: C.md')

    # The package as the step "Package layout" of the workflow builds it, from the documents of this tree.
    $real = Join-Path $tmp 'real'
    New-Item -ItemType Directory -Force -Path (Join-Path $real 'docs') | Out-Null
    Copy-Item -LiteralPath (Join-Path $workspace 'THIRD_PARTY_NOTICES.md') -Destination $real
    Copy-Item -LiteralPath (Join-Path $workspace 'docs/vanzare/LICENTA_UTILIZATOR_FINAL.md') -Destination (Join-Path $real 'LICENTA.md')
    $workflow = Get-Content -Raw -LiteralPath (Join-Path $workspace '../../../../.github/workflows/loganalyzer-dfir-build.yml')
    $names = [regex]::Match($workflow, "foreach \(\`$name in ((?:'[A-Z_]+\.md'(?:, )?)+)\)").Groups[1].Value
    foreach ($name in [regex]::Matches($names, "[A-Z_]+\.md")) { Copy-Item -LiteralPath (Join-Path $workspace "docs/utilizare/$($name.Value)") -Destination (Join-Path $real 'docs') }
    Assert-Exit 0 'every relative link of the packaged documents of this tree resolves' $real
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:failures -gt 0) { exit 1 }
exit 0
