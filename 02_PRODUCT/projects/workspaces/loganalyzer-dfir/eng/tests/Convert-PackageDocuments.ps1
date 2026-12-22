# Self-test of eng/Convert-PackageDocuments.ps1.  pwsh eng/tests/Convert-PackageDocuments.ps1
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$script = Join-Path $workspace 'eng/Convert-PackageDocuments.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('package_documents_' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$script:failures = 0
function Assert([bool]$condition, [string]$what) {
    if ($condition) { Write-Host "  ok:   $what" } else { $script:failures++; Write-Host "  FAIL: $what" }
}
function New-Sources([string]$name, [Collections.IDictionary]$files) {
    $root = Join-Path $tmp $name
    foreach ($file in $files.Keys) {
        $path = Join-Path $root $file
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path)
        if ($files[$file] -is [byte[]]) { [IO.File]::WriteAllBytes($path, $files[$file]) } else { [IO.File]::WriteAllText($path, $files[$file], $utf8) }
    }
    $null = New-Item -ItemType Directory -Force -Path (Join-Path $root 'out')
    $root
}
function Invoke-Convert([string]$root, [Collections.IDictionary]$documents, [string]$out = (Join-Path $root 'out')) {
    & $script -PackageDirectory $out -Version 1.2.3 -SourceRoot $root -Documents $documents *> $null
    return $LASTEXITCODE
}
function Read-Page([string]$root, [string]$page) { [IO.File]::ReadAllText((Join-Path $root "out/$page"), $utf8) }

# The fenced blocks of a source document, without the indentation of the fence.
function Get-SourceBlocks([string]$path) {
    $inside = $false; $indent = 0; $lines = @()
    foreach ($line in ([IO.File]::ReadAllText($path, $utf8) -replace "`r`n?", "`n").Split("`n")) {
        if ($line -match '^( *)```') {
            if ($inside) { $inside = $false; , ($lines -join "`n") } else { $inside = $true; $indent = $Matches[1].Length; $lines = @() }
            continue
        }
        if ($inside) { $lines += $line -replace "^ {0,$indent}", '' }
    }
}
function Get-PageBlocks([string]$html) {
    foreach ($m in [regex]::Matches($html, '(?s)<pre><code(?: class="[^"]*")?>(.*?)</code></pre>')) { [Net.WebUtility]::HtmlDecode($m.Groups[1].Value) }
}

try {
    $png = [byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0)
    $guide = "# Ghid: stații și probe`r`n`r`n[b](B.md) [l](../vanzare/L.md#conditii-si-limite) [s](#ce-e-asta) [w](https://exemplu.invalid/a.md)`r`n`r`n" +
    "## 1. Ce e -- `"asta`"?`r`n`r`n![Fereastra](imagini/f.png)`r`n`r`n| a | b |`r`n|---|--:|`r`n| 1 | 2 |`r`n`r`n" +
    "1. pas`r`n`r`n   ``````powershell`r`n   Get-X -a `"C:\a b\`" -- --d <e> &f 'g' {{body}} ```$x`r`n     indentat   `r`n`r`n   gata`r`n   ```````r`n"
    $files = @{
        'docs/utilizare/A.md' = $guide; 'docs/utilizare/B.md' = "# B`n"; 'docs/vanzare/L.md' = "# L`n`n## Condiții și limite`n`n[a](../utilizare/A.md)`n"
        'docs/utilizare/imagini/f.png' = $png
    }
    $list = @{ 'docs/utilizare/A.md' = 'docs/A.html'; 'docs/utilizare/B.md' = 'docs/B.html'; 'docs/vanzare/L.md' = 'L.html' }
    $root = New-Sources 'good' $files
    Assert ((Invoke-Convert $root $list) -eq 0) 'the documents convert'
    $a = Read-Page $root 'docs/A.html'
    Assert ($a.Contains('<html lang="ro">') -and $a.Contains("content=`"default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:`"")) 'language and Content-Security-Policy'
    Assert ($a.Contains('<title>Ghid: stații și probe - LogAnalyzer DFIR 1.2.3</title>') -and $a.Contains('LogAnalyzer DFIR · versiunea 1.2.3')) 'title, product and version'
    Assert ($a.Contains('<a href="B.html">b</a>') -and $a.Contains('<a href="../L.html#conditii-si-limite">l</a>') -and (Read-Page $root 'L.html').Contains('<a href="docs/A.html">a</a>')) 'links between the documents point to the pages'
    Assert ($a.Contains('href="https://exemplu.invalid/a.md"')) 'an external link stays as it is'
    Assert ($a.Contains('<li><a href="#ce-e-asta">1. Ce e -- &quot;asta&quot;?</a></li>') -and $a.Contains('<h2 id="ce-e-asta">')) 'table of contents from the ## headings'
    Assert ($a.Contains('<div class="tabel"><table>') -and $a.Contains('<img src="imagini/f.png" alt="Fereastra"')) 'table wrapped, picture kept'
    Assert (Test-Path -LiteralPath (Join-Path $root 'out/docs/imagini/f.png')) 'the picture is copied'
    $expected = @(Get-SourceBlocks (Join-Path $root 'docs/utilizare/A.md'))
    $actual = @(Get-PageBlocks $a)
    Assert ($expected.Count -eq 1 -and $actual.Count -eq 1 -and $actual[0] -ceq $expected[0]) 'a code block keeps quotes, backslashes, -- and spaces'
    Assert ($a -notmatch '(?i)<script|<link|<iframe|url\(|@import' -and -not $a.Contains("`r")) 'no script, nothing loaded, LF only'

    # Determinism, also under a culture with other casing and number rules.
    $second = Join-Path $root 'out2'; $null = New-Item -ItemType Directory -Force -Path $second
    $culture = [Threading.Thread]::CurrentThread.CurrentCulture
    [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::new('tr-TR')
    try { $code = Invoke-Convert $root $list $second } finally { [Threading.Thread]::CurrentThread.CurrentCulture = $culture }
    $same = $code -eq 0
    foreach ($page in $list.Values) { $same = $same -and (Get-FileHash (Join-Path $root "out/$page")).Hash -eq (Get-FileHash (Join-Path $second $page)).Hash }
    Assert $same 'the same input gives the same bytes (also under tr-TR)'

    $refused = [ordered]@{
        'a missing picture'                       = "# T`n`n![x](imagini/lipsa.png)`n"
        'a picture with another letter case'      = "# T`n`n![x](imagini/F.png)`n"
        'a picture without alternative text'      = "# T`n`n![](imagini/f.png)`n"
        'a picture that is not PNG or JPEG'       = "# T`n`n![x](imagini/g.png)`n"
        'a picture from the network'              = "# T`n`n![x](https://exemplu.invalid/f.png)`n"
        'a link to a document that is not packed' = "# T`n`n[x](../dfir/X.md)`n"
        'a link with another letter case'         = "# T`n`n[x](b.md)`n"
        'a script link'                           = "# T`n`n[x](javascript:alert(1))`n"
        'raw HTML with a script'                  = "# T`n`n<script>alert(1)</script>`n"
        'raw HTML that loads a picture'           = "# T`n`n<img src=`"https://exemplu.invalid/x.png`">`n"
        'an attribute block'                      = "# T`n`ntext {onclick=alert(1)}`n"
        'a pipe that adds a table column'         = "# T`n`n| a | b |`n|---|---|`n| x `"|`" y | z |`n"
        'a tab character'                         = "# T`n`n``````bat`n`tx`n```````n"
        'a document without a title'              = "text`n"
        'a comment that is not closed'            = "# T`n`n<!-- x`n"
        'text after a comment'                    = "# T`n`n<!-- x --> y`n"
    }
    $i = 0
    foreach ($what in $refused.Keys) {
        $root = New-Sources "bad$(($i++))" @{ 'docs/utilizare/A.md' = $refused[$what]; 'docs/utilizare/B.md' = "# B`n"; 'docs/utilizare/imagini/f.png' = $png }
        if ($what -eq 'a picture that is not PNG or JPEG') { [IO.File]::WriteAllText((Join-Path $root 'docs/utilizare/imagini/g.png'), 'GIF89a') }
        $code = Invoke-Convert $root @{ 'docs/utilizare/A.md' = 'docs/A.html'; 'docs/utilizare/B.md' = 'docs/B.html' }
        Assert ($code -eq 1 -and -not (Test-Path -LiteralPath (Join-Path $root 'out/docs/A.html'))) "refused: $what"
    }
    $root = New-Sources 'comments' @{ 'docs/utilizare/A.md' = "# T`n`n<!-- pentru dezvoltatori: dotnet test -->`n`n<!--`nalta nota`n-->`n`ntext`n`n``````html`n<!-- ramane -->`n```````n" }
    Assert ((Invoke-Convert $root @{ 'docs/utilizare/A.md' = 'docs/A.html' }) -eq 0) 'a document with HTML comments converts'
    $page = Read-Page $root 'docs/A.html'
    Assert (-not $page.Contains('dezvoltatori') -and -not $page.Contains('alta nota') -and $page.Contains('&lt;!-- ramane --&gt;') -and $page.Contains('<p>text</p>')) 'the comments are dropped, the one in a code block stays'
    $root = New-Sources 'nodoc' @{ 'docs/utilizare/A.md' = "# A`n" }
    Assert ((Invoke-Convert $root @{ 'docs/utilizare/a.md' = 'docs/A.html' }) -eq 1) 'refused: a source named with another letter case'

    # The documents of this tree, with the list of the product.
    $real = Join-Path $tmp 'real'; $null = New-Item -ItemType Directory -Force -Path $real
    & $script -PackageDirectory $real -Version 1.0.0
    Assert ($LASTEXITCODE -eq 0) 'the documents of this tree convert'
    $pairs = @{
        'docs/vanzare/LICENTA_UTILIZATOR_FINAL.md' = 'LICENTA.html'
        'docs/utilizare/GHID_DE_UTILIZARE.md' = 'docs/GHID_DE_UTILIZARE.html'
        'docs/utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md' = 'docs/GHID_DE_INSTALARE_SI_ACTIVARE.html'
        'docs/utilizare/NOTE_DE_LANSARE.md' = 'docs/NOTE_DE_LANSARE.html'
        'docs/utilizare/ANEXA_VERIFICARI_SI_CODURI.md' = 'docs/ANEXA_VERIFICARI_SI_CODURI.html'
        'docs/utilizare/ANEXA_REGULI_DE_DETECTIE.md' = 'docs/ANEXA_REGULI_DE_DETECTIE.html'
        'docs/utilizare/RAPORTAREA_UNEI_VULNERABILITATI.md' = 'docs/RAPORTAREA_UNEI_VULNERABILITATI.html'
        'docs/utilizare/DECLARATIE_DE_ACCESIBILITATE.md' = 'docs/DECLARATIE_DE_ACCESIBILITATE.html'
    }
    # The list of the product holds these documents and no other: a document of the vendor (docs/vanzare, except the contract) must never become a page.
    $made = @(Get-ChildItem -LiteralPath $real -Recurse -File -Filter *.html | ForEach-Object { [IO.Path]::GetRelativePath($real, $_.FullName).Replace('\', '/') } | Sort-Object -CaseSensitive)
    Assert (($made -join '|') -ceq (@($pairs.Values | Sort-Object -CaseSensitive) -join '|')) "the package has exactly the documents of the customer: $($made -join ', ')"
    $blocks = 0
    foreach ($source in $pairs.Keys) {
        $expected = @(Get-SourceBlocks (Join-Path $workspace $source))
        $page = [IO.File]::ReadAllText((Join-Path $real $pairs[$source]), $utf8)
        $actual = @(Get-PageBlocks $page)
        $equal = $expected.Count -eq $actual.Count
        for ($k = 0; $equal -and $k -lt $expected.Count; $k++) { $equal = $actual[$k] -ceq $expected[$k]; $blocks++ }
        Assert $equal "$($source): $($expected.Count) code blocks identical to the source"
    }
    Assert ($blocks -gt 0) 'the documents of this tree have code blocks to compare'

    # What a customer reads: the list of the product converts every document, and none speaks about the work behind it.
    $guideText = [IO.File]::ReadAllText((Join-Path $workspace 'docs/utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md'), $utf8)
    foreach ($source in $pairs.Keys) {
        Assert (Test-Path -LiteralPath (Join-Path $real $pairs[$source])) "packaged: $($pairs[$source])"
        $page = [IO.File]::ReadAllText((Join-Path $real $pairs[$source]), $utf8)
        # The contract is the same for every customer: what is agreed with one of them stands in the order annex, never as an empty place on a page.
        Assert ($page -cnotmatch '\[[A-ZĂÂÎȘȚ]{2}[^\]<]*\]|\[(…| *)\]|PROIECT|de confirmat de jurist') "no empty place and no note for the lawyer in $($pairs[$source])"
        Assert ($page -notmatch 'LA_UPDATE|dotnet (test|build|run)|decizia din|decizia [0-9]|audit(ul)? de securitate #|reviewer|\bWP[0-9]+|Tests`?\)|&lt;!--') "no text about the internal work in $($pairs[$source])"
        if ($source -like 'docs/utilizare/*' -and $source -notlike '*GHID_DE_INSTALARE*') { Assert ($guideText.Contains([IO.Path]::GetFileName($pairs[$source]))) "the installation guide names $($pairs[$source])" }
    }
    # An isolated station follows the guide literally: the start-up check needs no imported root, and the accounts folder is closed to Users.
    Assert ($guideText -notmatch 'Import-Certificate|LocalMachine\\Root|refuză să pornească') 'the guide asks for no certificate import'
    Assert ($guideText.Contains('icacls "%ProgramData%\LogAnalyzer\auth" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F"') -and
        $guideText -notmatch '\*S-1-5-32-545') 'the guide closes the accounts folder to everyone but Administrators and SYSTEM, by SID'
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:failures -gt 0) { exit 1 }
exit 0
