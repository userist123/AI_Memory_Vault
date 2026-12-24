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
    foreach ($name in 'DEMONSTRATIE/caz.evtx', 'data/Caz-DEMONSTRATIV.zip', 'docs/GHID_DEMONSTRATIE.html', 'docs/PROCEDURA_VULNERABILITATI.html', 'docs/DE_COMPLETAT_DE_FURNIZOR.html', 'license.lic', 'LogAnalyzer.KeyGen.exe', 'tools/LogAnalyzer.LicenseManager.exe', 'chei/licenta.key',
        'raport-demonstratie-date-sintetice.pdf', 'jurnal-Security-DATE-SINTETICE.json', 'docs/GHID_FURNIZOR_EMITERE_LICENTE_SI_LIVRARE.html', 'docs/DE_COMPLETAT.html', 'docs/LISTA_DE_LANSARE.html', 'licenta-client.lic', 'KeyGen.dll', 'LicenseManager.exe', 'chei/semnare.pem',
        'LogAnalyzer.Retea.pdb', 'xunit.core.dll', 'testhost.exe', 'Microsoft.TestPlatform.CoreUtilities.dll', 'LogAnalyzer.Dfir.Tests.dll', 'LogAnalyzer.Dfir.ChainWorker.exe') {
        $vendor = New-Package "vendor$(($i++))" 'x'   # $($i++) alone gives no text: one folder for all, refused because of the first file
        $path = Join-Path $vendor $name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        Set-Content -LiteralPath $path -Value "$csp"
        Assert-Exit 1 "a file of the vendor in the package: $name" $vendor
    }

    # A private key by its text, under a name that says nothing. The header is put together here, so that no search for keys finds this file.
    $key = '-----BEGIN {0} KEY-----'
    $body = "`n" + ('MIGHAgEAMBMGByqGSM49' * 3) + "`n"
    foreach ($case in @(
            @{ Name = 'Data/note.txt'; Text = ($key -f 'PRIVATE') + $body; What = 'a private key in a text file' }
            @{ Name = 'Data/note.json'; Text = ($key -f 'ENCRYPTED PRIVATE') + $body; What = 'an encrypted private key' }
            @{ Name = 'Data/note'; Text = ($key -f 'EC PRIVATE') + $body; Encoding = 'Unicode'; What = 'a private key written as UTF-16' }
            @{ Name = 'x.dll'; Text = 'MZ' + "`0" * 9MB + ($key -f 'RSA PRIVATE') + "`nProc-Type: 4,ENCRYPTED`nDEK-Info: AES-128-CBC,00`n" + $body; What = 'a private key deep inside a program' })) {
        $with = New-Package "key$(($i++))" 'x'
        $path = Join-Path $with $case.Name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        [IO.File]::WriteAllText($path, $case.Text, $(if ($case.Encoding) { [Text.Encoding]::Unicode } else { [Text.Encoding]::Latin1 }))
        Assert-Exit 1 $case.What $with
    }
    # The vendor's own forms, which have no header (review R16A-L1). Also in pieces: LAPK1 and the letters that a bare key begins with stand nowhere else in this folder.
    $begin = 'MIGH' + 'AgEAMBMGByqG' + 'SM49AgEGCCqGSM49AwEHBG0wawIBAQQg'
    $more = 'c2ludGV0aWM' * 12
    foreach ($case in @(
            @{ Name = 'docs/semnare.txt'; Text = $begin + $more; What = 'the key for signing as the application makes it (Base64 of PKCS#8)' }
            @{ Name = 'Data/setari.json'; Text = '{"a": "' + $begin + $more + '"}'; What = 'the same key inside a JSON file' }
            @{ Name = 'Data/note'; Text = "text`r`n" + $begin + $more; Encoding = 'Unicode'; What = 'the same key written as UTF-16' }
            @{ Name = 'Data/mare.txt'; Text = ('x' * (8MB - 9)) + $begin + $more; What = 'the same key across two of the pieces the check reads' }
            @{ Name = 'Data/rsa.txt'; Text = 'MIIE' + 'vgIBADANBgkqhkiG9w0BAQEFAASC' + $more; What = 'an RSA key without a header' }
            @{ Name = 'Data/rsa1.txt'; Text = 'MIIE' + 'pAIBAAKCAQEA' + $more; What = 'an RSA key of another tool' }
            @{ Name = 'Data/ec.txt'; Text = 'MHcC' + 'AQEEI' + $more; What = 'an EC key of another tool' }
            @{ Name = 'Data/ascuns.txt'; Text = 'MIHs' + 'MFcGCSqGSIb3DQEFDTBK' + $more; What = 'an encrypted key without a header' }
            @{ Name = 'docs/parola.txt'; Text = 'LAPK1' + '-PASS:' + $more; What = 'a key protected with a password' }
            @{ Name = 'docs/cont.txt'; Text = '  LAPK1' + '-DPAPI:' + $more; What = 'a key protected for a Windows account' }
            @{ Name = 'x.dll'; Text = 'MZ' + "`0" * 100 + 'LAPK1' + '-DPAPI:' + $more; What = 'a protected key inside a program' })) {
        $with = New-Package "key$(($i++))" 'x'
        $path = Join-Path $with $case.Name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        [IO.File]::WriteAllText($path, $case.Text, $(if ($case.Encoding) { [Text.Encoding]::Unicode } else { [Text.Encoding]::Latin1 }))
        Assert-Exit 1 $case.What $with
    }
    # The keys as .NET writes them now, not only as they are spelled above.
    foreach ($made in @([Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256), [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP384),
            [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP521), [Security.Cryptography.RSA]::Create(2048))) {
        $kind = "$($made.SignatureAlgorithm) $($made.KeySize)"
        $forms = @{ 'PKCS#8' = $made.ExportPkcs8PrivateKey(); 'own form' = $(if ($made -is [Security.Cryptography.RSA]) { $made.ExportRSAPrivateKey() } else { $made.ExportECPrivateKey() }) }
        $forms['encrypted'] = $made.ExportEncryptedPkcs8PrivateKey('parola', [Security.Cryptography.PbeParameters]::new('Aes256Cbc', 'SHA256', 1000))
        foreach ($form in $forms.Keys) {
            $with = New-Package "key$(($i++))" 'x'
            [IO.File]::WriteAllText((Join-Path $with 'docs/n.txt'), [Convert]::ToBase64String($forms[$form]))
            Assert-Exit 1 "a new $kind key without a header, $form" $with
        }
        $public = New-Package "key$(($i++))" 'x'
        [IO.File]::WriteAllText((Join-Path $public 'docs/n.txt'), [Convert]::ToBase64String($made.ExportSubjectPublicKeyInfo()))
        Assert-Exit 0 "the public key of the same $kind pair" $public
        $made.Dispose()
    }
    $without = New-Package 'nokey' 'x'
    [IO.File]::WriteAllText((Join-Path $without 'chei.dll'), "MZ LAPK1-DPAPI:`0 LAPK1-PASS:`0 LAPK1-", [Text.Encoding]::Unicode)
    [IO.File]::WriteAllText((Join-Path $without 'cititor.dll'), 'MZ' + ($key -f 'PRIVATE') + "`0" + ($key -f 'RSA PRIVATE') + "`0 alt text", [Text.Encoding]::Latin1)
    [IO.File]::WriteAllText((Join-Path $without 'cheie-publica.txt'), ($key -f 'PUBLIC') + "`nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE$more`n")      # $body begins as a private key does
    Assert-Exit 0 'a program that only knows the header of a key, and a public key' $without

    # The path of the folder where the program was built: a library with debug information holds the full path of its .pdb, with the name of the account in it.
    $built = Join-Path $workspace 'LogAnalyzer.Core/obj/Release/net10.0/LogAnalyzer.Core.pdb'
    foreach ($case in @(
            @{ Name = 'LogAnalyzer.Retea.exe'; Text = 'MZ' + "`0" * 9MB + 'RSDS' + $built + "`0"; What = 'the path of the build folder deep inside a program' }
            @{ Name = 'x.dll'; Text = 'MZ' + $built; Encoding = 'Unicode'; What = 'the same path written as UTF-16' }
            @{ Name = 'Data/setari.json'; Text = '{"a": "' + $built.Replace('\', '\\') + '"}'; What = 'the same path inside a JSON file' })) {
        $with = New-Package "path$(($i++))" 'x'
        $path = Join-Path $with $case.Name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        [IO.File]::WriteAllText($path, $case.Text, $(if ($case.Encoding) { [Text.Encoding]::Unicode } else { [Text.Encoding]::Latin1 }))
        Assert-Exit 1 $case.What $with
    }
    $elsewhere = New-Package 'nopath' 'x'
    [IO.File]::WriteAllText((Join-Path $elsewhere 'x.dll'), 'MZ C:\Users\Public C:\Users\user\AppData\Local D:\a\_work\1\s\src\wpf\wpfgfx.pdb LogAnalyzer.Core.pdb', [Text.Encoding]::Latin1)
    Assert-Exit 0 'folders every Windows has, paths of the makers of the libraries, a name without its folder' $elsewhere

    # The packaging step as the workflow has it, on a package that keeps its own SHA256SUMS: what the check refuses never becomes an artifact.
    $lines = [IO.File]::ReadAllLines((Join-Path $workspace '../../../../.github/workflows/loganalyzer-dfir-build.yml'))
    $at = [Array]::FindIndex($lines, [Predicate[string]] { param($l) $l.Trim() -ceq '- name: Zip the package and its SHA-256' })
    $step = for ($n = $at + 3; $n -lt $lines.Count -and ($lines[$n] -match '^          ' -or -not $lines[$n].Trim()); $n++) { $lines[$n] -replace '^          ', '' }
    if ($at -lt 0 -or $lines[$at + 2] -cne '        run: |' -or -not $step) { $script:failures++; Write-Host '  FAIL: the packaging step is not in the workflow in the expected form' }
    $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue)?.Source ?? (Get-Process -Id $PID).Path
    function Invoke-ZipStep([string]$name, [string]$extra) {
        $tree = Join-Path $tmp $name
        New-Item -ItemType Directory -Force -Path (Join-Path $tree 'eng/install'), (Join-Path $tree 'temp'), (Join-Path $tree 'publish/LogAnalyzer.Retea') | Out-Null
        Copy-Item -LiteralPath $script -Destination (Join-Path $tree 'eng')
        Copy-Item -LiteralPath (Join-Path $workspace 'eng/install/LogAnalyzer.Installer.psm1') -Destination (Join-Path $tree 'eng/install')
        $package = Join-Path $tree 'publish/LogAnalyzer.Retea/win-x64'
        Move-Item -LiteralPath (New-Package "$name-pachet" '<a href="B.html#s">b</a>') -Destination $package
        foreach ($f in @('LogAnalyzer.Retea.exe', 'VERSIUNE.txt') + @($extra | Where-Object { $_ })) { Set-Content -LiteralPath (Join-Path $package $f) -Value '9.9.9' }
        $sums = Get-ChildItem -LiteralPath $package -Recurse -File | ForEach-Object { "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()) *$([IO.Path]::GetRelativePath($package, $_.FullName).Replace('\', '/'))" }
        [IO.File]::WriteAllText((Join-Path $package 'SHA256SUMS'), (($sums -join "`n") + "`n"))
        $file = Join-Path $tree 'step.ps1'
        Set-Content -Encoding utf8 -LiteralPath $file -Value ("`$ErrorActionPreference = 'stop'`n" + ($step -join "`n") + "`nif (Test-Path -LiteralPath variable:\LASTEXITCODE) { exit `$LASTEXITCODE }")
        $saved = $env:EDITION, $env:RUNNER_TEMP
        $env:EDITION = 'LogAnalyzer.Retea'; $env:RUNNER_TEMP = Join-Path $tree 'temp'
        Push-Location $tree
        try { $log = & $pwsh -NoProfile -File $file *>&1 | Out-String; $code = $LASTEXITCODE }
        finally { Pop-Location; $env:EDITION, $env:RUNNER_TEMP = $saved }
        [pscustomobject]@{ Code = $code; Log = $log; Sum = Test-Path -LiteralPath (Join-Path $tree 'dist/LogAnalyzer-Retea-9.9.9-win-x64.zip.sha256') }
    }
    $r = Invoke-ZipStep 'zip-bun' ''
    if ($r.Code -ne 0 -or -not $r.Sum) { $script:failures++; Write-Host "  FAIL: the packaging step on a good package (exit $($r.Code)): $($r.Log)" } else { Write-Host '  ok:   the packaging step of the workflow makes the archive of a good package' }
    $r = Invoke-ZipStep 'zip-demo' 'docs/DEMONSTRATIE.txt'
    if ($r.Code -eq 0 -or $r.Sum -or $r.Log -notmatch 'DEMONSTRATIE\.txt') { $script:failures++; Write-Host "  FAIL: the packaging step accepted a demonstration (exit $($r.Code)): $($r.Log)" } else { Write-Host '  ok:   the packaging step of the workflow refuses an archive with a file of the demonstration' }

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
