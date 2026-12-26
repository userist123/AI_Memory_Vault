<#
.SYNOPSIS
  Turns the Markdown documents of the package into self-contained HTML pages (no script, nothing loaded from anywhere) that open with a double click.
  Deterministic: the same sources and version give the same bytes. Fails (exit 1) on anything it cannot render faithfully.
.PARAMETER Documents
  Source path (relative to -SourceRoot) -> page path (relative to -PackageDirectory). The default is the list of the product: add a document here.
.EXAMPLE
  ./eng/Convert-PackageDocuments.ps1 -PackageDirectory publish/LogAnalyzer.Retea/win-x64 -Version 1.1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9A-Za-z.+\-]{1,64}\z')][string]$Version,
    [string]$SourceRoot = (Split-Path -Parent $PSScriptRoot),
    [Collections.IDictionary]$Documents = @{
        'docs/vanzare/LICENTA_UTILIZATOR_FINAL.md'        = 'LICENTA.html'
        'docs/utilizare/GHID_DE_UTILIZARE.md'             = 'docs/GHID_DE_UTILIZARE.html'
        'docs/utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md' = 'docs/GHID_DE_INSTALARE_SI_ACTIVARE.html'
        'docs/utilizare/NOTE_DE_LANSARE.md'               = 'docs/NOTE_DE_LANSARE.html'
        'docs/utilizare/ANEXA_VERIFICARI_SI_CODURI.md'    = 'docs/ANEXA_VERIFICARI_SI_CODURI.html'
        'docs/utilizare/ANEXA_REGULI_DE_DETECTIE.md'      = 'docs/ANEXA_REGULI_DE_DETECTIE.html'
        'docs/utilizare/RAPORTAREA_UNEI_VULNERABILITATI.md' = 'docs/RAPORTAREA_UNEI_VULNERABILITATI.html'
        'docs/utilizare/DECLARATIE_DE_ACCESIBILITATE.md'  = 'docs/DECLARATIE_DE_ACCESIBILITATE.html'
    }
)
$ErrorActionPreference = 'Stop'
$productName = 'LogAnalyzer DFIR'
$pictureSource = 'docs/utilizare/imagini'
$pictureTarget = 'docs/imagini'
$utf8 = [Text.UTF8Encoding]::new($false, $true)
[Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture

# The only markup a page may contain: raw HTML or an attribute block {…} written in a source document is refused, not passed through.
$allowed = @{
    h1 = @('id'); h2 = @('id'); h3 = @('id'); h4 = @('id'); p = @(); a = @('href', 'title'); img = @('src', 'alt', 'title')
    table = @(); thead = @(); tbody = @(); tr = @(); th = @('style'); td = @('style'); pre = @(); code = @('class')
    ul = @(); ol = @('start', 'type'); li = @(); blockquote = @(); strong = @(); em = @(); hr = @(); br = @()
}

# The file must exist with exactly this letter case: Windows would accept another one here and the link would break elsewhere.
function Test-ExactFile([string]$root, [string]$relative) {
    $current = $root
    foreach ($part in $relative.Split('/')) {
        if (-not (Test-Path -LiteralPath $current -PathType Container)) { return $false }
        $item = @(Get-ChildItem -LiteralPath $current -Force | Where-Object { $_.Name -ceq $part })
        if ($item.Count -ne 1) { return $false }
        $current = $item[0].FullName
    }
    return (Test-Path -LiteralPath $current -PathType Leaf)
}

# 'docs/vanzare' + '../utilizare/A.md' -> 'docs/utilizare/A.md'; $null when it leaves the root.
function Resolve-Relative([string]$directory, [string]$link) {
    $parts = [Collections.Generic.List[string]]::new()
    foreach ($part in (@($directory.Split('/')) + @($link.Split('/')))) {
        if ($part -eq '' -or $part -eq '.') { continue }
        if ($part -eq '..') { if ($parts.Count -eq 0) { return $null }; $parts.RemoveAt($parts.Count - 1); continue }
        $parts.Add($part)
    }
    return ($parts -join '/')
}

function Get-Directory([string]$relative) {
    $i = $relative.LastIndexOf('/')
    if ($i -lt 0) { '' } else { $relative.Substring(0, $i) }
}

function Get-LinkFrom([string]$page, [string]$target) {
    $from = @((Get-Directory $page).Split('/') | Where-Object { $_ })
    $to = @($target.Split('/'))
    $same = 0
    while ($same -lt $from.Count -and $same -lt $to.Count - 1 -and $from[$same] -ceq $to[$same]) { $same++ }
    $parts = @(@('..') * ($from.Count - $same)) + @($to[$same..($to.Count - 1)])
    return ($parts | ForEach-Object { if ($_ -eq '..') { $_ } else { [Uri]::EscapeDataString($_) } }) -join '/'
}

function Test-Picture([string]$path) {
    $head = [byte[]]::new(8)
    $stream = [IO.File]::OpenRead($path)
    try { $read = $stream.Read($head, 0, 8) } finally { $stream.Dispose() }
    $hex = [Convert]::ToHexString($head, 0, $read)
    if ($path -cmatch '\.png\z') { return $hex -eq '89504E470D0A1A0A' }
    if ($path -cmatch '\.jpe?g\z') { return $hex.StartsWith('FFD8FF') }
    return $false
}

function ConvertTo-Page([string]$source, [string]$page, [string]$template) {
    $text = [IO.File]::ReadAllText((Join-Path $SourceRoot $source), $utf8) -replace "`r`n?", "`n"
    # HTML comments that start a line (notes for developers) never reach the page. Inside a code block they are text and stay.
    $kept = [Collections.Generic.List[string]]::new()
    $fence = $false; $comment = $false
    foreach ($line in $text.Split("`n")) {
        if (-not $comment) {
            if ($line -match '^\s*```') { $fence = -not $fence }
            if ($fence -or -not $line.StartsWith('<!--')) { $kept.Add($line); continue }
        }
        $end = $line.IndexOf('-->', [StringComparison]::Ordinal)
        $comment = $end -lt 0
        if (-not $comment -and $line.Substring($end + 3).Trim()) { throw "$($source): text după închiderea unui comentariu HTML: $line" }
    }
    if ($comment) { throw "$($source): comentariu HTML neînchis." }
    $text = $kept -join "`n"
    # A tab inside an indented code block is turned into spaces, so the copied command would differ.
    if ($text.Contains("`t")) { throw "$($source): caracter Tab; folosiți spații." }
    $html = (ConvertFrom-Markdown -InputObject $text).Html -replace "`r`n?", "`n"

    foreach ($tag in [regex]::Matches($html, '<[^>]*>?')) {
        $m = [regex]::Match($tag.Value, '\A</?([a-z][a-z0-9]*)((?:\s+[a-z\-]+="[^"<>]*")*)\s*/?>\z')
        if (-not $m.Success -or -not $allowed.ContainsKey($m.Groups[1].Value)) { throw "$($source): marcaj HTML nepermis: $($tag.Value)" }
        # Only the form that Markdown writes is checked below; an <img> written by hand in another one would pass unchecked.
        if ($m.Groups[1].Value -eq 'img' -and $tag.Value -cnotmatch '\A<img src="[^"]*" alt="') { throw "$($source): imagine scrisă altfel decât în Markdown: $($tag.Value)" }
        foreach ($a in [regex]::Matches($m.Groups[2].Value, '([a-z\-]+)="([^"]*)"')) {
            $name = $a.Groups[1].Value
            if ($allowed[$m.Groups[1].Value] -cnotcontains $name -or ($name -eq 'style' -and $a.Groups[2].Value -cnotmatch '\Atext-align: (left|right|center);\z')) {
                throw "$($source): atribut nepermis: $($tag.Value)"
            }
        }
    }

    # A | written as text in a table cell opens one more column: the header of that column is empty and the text is split.
    if ($html -cmatch '<th(?: style="[^"]*")?></th>') { throw "$($source): tabel cu o coloană fără titlu; scrieți \| pentru caracterul | dintr-o celulă." }

    $title = [regex]::Match($html, '<h1 id="[^"]*">(.*?)</h1>', 'Singleline')
    if (-not $title.Success) { throw "$($source): lipsește titlul de nivel 1 (# Titlu)." }
    $titleText = [regex]::Replace($title.Groups[1].Value, '<[^>]+>', '')

    # Pictures: a named one must exist under docs/utilizare/imagini, be a PNG or JPEG and have a text.
    $html = [regex]::Replace($html, '<img src="([^"]*)" alt="([^"]*)"', {
            param($m)
            $src = [Uri]::UnescapeDataString([Net.WebUtility]::HtmlDecode($m.Groups[1].Value))
            if ([string]::IsNullOrWhiteSpace($m.Groups[2].Value)) { throw "$($source): imagine fără text alternativ: $src" }
            if ($src -match '\A([a-z][a-z0-9+.\-]*:|/|\\)') { throw "$($source): imaginea nu este un fișier din pachet: $src" }
            $file = Resolve-Relative (Get-Directory $source) $src
            if (-not $file -or -not $file.StartsWith("$pictureSource/", [StringComparison]::Ordinal)) { throw "$($source): imaginea nu este în $($pictureSource): $src" }
            if (-not (Test-ExactFile $SourceRoot $file)) { throw "$($source): imagine lipsă (sau alte litere mari/mici): $src" }
            if (-not (Test-Picture (Join-Path $SourceRoot $file))) { throw "$($source): imaginea nu este PNG sau JPEG: $src" }
            $link = Get-LinkFrom $page ($pictureTarget + $file.Substring($pictureSource.Length))
            "<img src=`"$link`" alt=`"$($m.Groups[2].Value)`""
        })

    # Links between the documents: .md -> the page of that document. A link to a .md file that is not packaged as a page fails.
    $html = [regex]::Replace($html, '<a href="([^"]*)"', {
            param($m)
            $href = [Net.WebUtility]::HtmlDecode($m.Groups[1].Value)
            if ($href.StartsWith('#') -or $href -match '\A(https?://|mailto:)') { return $m.Value }
            if ($href -match '\A([a-zA-Z][a-zA-Z0-9+.\-]*:|/|\\)') { throw "$($source): legătură nepermisă: $href" }
            $path, $anchor = $href.Split('#', 2)
            $file = Resolve-Relative (Get-Directory $source) ([Uri]::UnescapeDataString($path))
            $found = @($Documents.Keys | Where-Object { $_ -ceq $file })
            if ($found.Count -ne 1) { throw "$($source): legătură către un document care nu este în pachet: $href" }
            $link = Get-LinkFrom $page $Documents[$found[0]]
            if ($null -ne $anchor) { $link += "#$anchor" }
            "<a href=`"$([Net.WebUtility]::HtmlEncode($link))`""
        })

    # The last line break of a code block is not part of the command.
    $html = $html.Replace("`n</code></pre>", '</code></pre>')
    # A long registry path in a cell may wrap after \ / _ : without this a wide table is cut on paper. <wbr> adds nothing to the copied text.
    $html = [regex]::Replace($html, '(?s)<td[^>]*>.*?</td>', {
            param($m)
            [regex]::Replace($m.Value, '(<[^>]*>)|([\\/_])', { param($c) if ($c.Groups[1].Success) { $c.Value } else { "$($c.Value)<wbr>" } })
        })
    $html = $html.Replace('<table>', '<div class="tabel"><table>').Replace('</table>', '</table></div>')

    $entries = foreach ($h in [regex]::Matches($html, '<h2 id="([^"]*)">(.*?)</h2>', 'Singleline')) {
        "<li><a href=`"#$($h.Groups[1].Value)`">$([regex]::Replace($h.Groups[2].Value, '<[^>]+>', ''))</a></li>"
    }
    if ($entries) {
        $toc = "<nav aria-label=`"Cuprins`">`n<p>Cuprins</p>`n<ul>`n$($entries -join "`n")`n</ul>`n</nav>"
        $end = $html.IndexOf('</h1>', [StringComparison]::Ordinal) + 5
        $html = $html.Insert($end, "`n$toc")
    }

    $values = @{ title = "$titleText - $productName $Version"; product = $productName; version = $Version; body = $html.TrimEnd("`n") }
    return [regex]::Replace($template, '\{\{(title|product|version|body)\}\}', { param($m) $values[$m.Groups[1].Value] })
}

try {
    $SourceRoot = (Resolve-Path -LiteralPath $SourceRoot).ProviderPath
    $package = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
    $template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'package-document.template.html'), $utf8) -replace "`r`n?", "`n"
    $missing = @($Documents.Keys | Where-Object { -not (Test-ExactFile $SourceRoot $_) })
    if ($missing.Count -gt 0) { throw "Documente lipsă pentru pachet: $($missing -join ', ')" }

    # Every page is made before the first one is written: a refused document leaves no partial set.
    $pages = foreach ($source in $Documents.Keys) { @{ Path = $Documents[$source]; Text = ConvertTo-Page $source $Documents[$source] $template } }
    $pictures = @()
    $folder = Join-Path $SourceRoot $pictureSource
    if (Test-Path -LiteralPath $folder -PathType Container) {
        $pictures = @(Get-ChildItem -LiteralPath $folder -File -Recurse)
        $bad = @($pictures | Where-Object { -not (Test-Picture $_.FullName) })
        if ($bad.Count -gt 0) { throw "În $pictureSource sunt fișiere care nu sunt PNG sau JPEG: $($bad.Name -join ', ')" }
    }

    foreach ($page in $pages) {
        $target = Join-Path $package $page.Path
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target)
        [IO.File]::WriteAllText($target, $page.Text, $utf8)
    }
    foreach ($picture in $pictures) {
        $target = Join-Path (Join-Path $package $pictureTarget) ([IO.Path]::GetRelativePath($folder, $picture.FullName))
        $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target)
        Copy-Item -LiteralPath $picture.FullName -Destination $target -Force
    }
    Write-Host "OK: $(@($pages).Count) pagini HTML, $($pictures.Count) imagini în $package"
}
catch {
    Write-Host "::error::$($_.Exception.Message)"
    exit 1
}
exit 0
