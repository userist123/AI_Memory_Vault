# Self-test of eng/Test-PackageLinks.ps1, and of the links of the documents of this tree as they are packaged.  pwsh eng/tests/Test-PackageLinks.ps1
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script = Join-Path $workspace 'eng/Test-PackageLinks.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('package_links_' + [guid]::NewGuid().ToString('N'))
$script:failures = 0
function Assert-Exit([int]$expected, [string]$what, [string]$package) {
    & $script -PackageDirectory $package *> $null
    if ($LASTEXITCODE -ne $expected) { $script:failures++; Write-Host "  FAIL: $what (exit $LASTEXITCODE)" } else { Write-Host "  ok:   $what" }
}
$csp = '<meta http-equiv="Content-Security-Policy" content="default-src ''none''">'
function New-Package([string]$name, [string]$body) {
    $root = Join-Path $tmp $name
    New-Item -ItemType Directory -Force -Path (Join-Path $root 'docs') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'LICENTA.html') -Value "$csp<h2 id=`"art`">x</h2>"
    Set-Content -LiteralPath (Join-Path $root 'THIRD_PARTY_NOTICES.md') -Value 'x'
    Set-Content -LiteralPath (Join-Path $root 'docs/B.html') -Value "$csp<h2 id=`"s`">x</h2>"
    Set-Content -LiteralPath (Join-Path $root 'docs/A.html') -Value "$csp<h2 id=`"aici`">x</h2>$body"
    $root
}
try {
    Set-Content -LiteralPath (New-Item -ItemType File -Force -Path (Join-Path $tmp 'outside.html')) -Value 'x'
    Assert-Exit 0 'links and anchors that resolve inside the package' (New-Package 'good' '<a href="B.html#s">b</a><a href="../LICENTA.html#art">l</a><a href="https://exemplu.invalid/x.md">w</a><a href="#aici">s</a>')
    Assert-Exit 1 'a missing target' (New-Package 'missing' '<a href="ANEXA.html">x</a>')
    Assert-Exit 1 'another letter case' (New-Package 'case' '<a href="b.html">x</a>')
    Assert-Exit 1 'an anchor that leads nowhere in the same page' (New-Package 'anchor' '<a href="#nimic">x</a>')
    Assert-Exit 1 'an anchor that leads nowhere in another page' (New-Package 'anchor2' '<a href="B.html#aici">x</a>')
    Assert-Exit 1 'a target outside the package' (New-Package 'outside' '<a href="../../outside.html">x</a>')
    Assert-Exit 1 'an absolute path' (New-Package 'absolute' '<a href="/docs/B.html">x</a>')
    Assert-Exit 1 'a drive path' (New-Package 'drive' '<a href="C:/docs/B.html">x</a>')
    Assert-Exit 1 'a link to a .md file' (New-Package 'md' '<a href="../THIRD_PARTY_NOTICES.md">x</a>')
    Assert-Exit 1 'a missing picture' (New-Package 'picture' '<img src="imagini/x.png" alt="x">')
    Assert-Exit 1 'a picture from the network' (New-Package 'netpicture' '<img src="https://exemplu.invalid/x.png" alt="x">')
    Assert-Exit 1 'a script' (New-Package 'script' '<script>1</script>')
    $left = New-Package 'leftmd' 'x'
    Set-Content -LiteralPath (Join-Path $left 'docs/A.md') -Value 'x'
    Assert-Exit 1 'a .md document left in the package' $left

    $i = 0
    foreach ($name in 'DEMONSTRATIE/caz.evtx', 'data/Caz-DEMONSTRATIV.zip', 'docs/GHID_DEMONSTRATIE.html', 'docs/PROCEDURA_VULNERABILITATI.html', 'docs/DE_COMPLETAT_DE_FURNIZOR.html', 'license.lic', 'LogAnalyzer.KeyGen.exe', 'tools/LogAnalyzer.LicenseManager.exe', 'chei/licenta.key') {
        $vendor = New-Package "vendor$(($i++))" 'x'   # $($i++) alone gives no text: one folder for all, refused because of the first file
        $path = Join-Path $vendor $name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Set-Content -LiteralPath $path -Value "$csp"
        Assert-Exit 1 "a file of the vendor in the package: $name" $vendor
    }

    # The package as the step "Package layout" of the workflow builds it, from the documents of this tree.
    $real = Join-Path $tmp 'real'
    New-Item -ItemType Directory -Force -Path $real | Out-Null
    Copy-Item -LiteralPath (Join-Path $workspace 'THIRD_PARTY_NOTICES.md') -Destination $real
    & (Join-Path $workspace 'eng/Convert-PackageDocuments.ps1') -PackageDirectory $real -Version 1.0.0 *> $null
    if ($LASTEXITCODE -ne 0) { $script:failures++; Write-Host "  FAIL: the documents of this tree do not convert" }
    Assert-Exit 0 'every link and anchor of the packaged pages of this tree resolves' $real
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:failures -gt 0) { exit 1 }
exit 0
