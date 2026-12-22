<#
.SYNOPSIS
  Checks the documents as they are really shipped: the .html pages at the root and under docs\. Every relative link and picture must lead to a
  file inside the package, with the same letter case, and every #anchor to an id of that page. No link to a .md file, no absolute path, no script.
  The only .md file a package holds is THIRD_PARTY_NOTICES.md (the application reads it). No file or folder of the vendor anywhere in the
  package: licence, private key, issuing tools, the vendor's guide, the demonstration case (name with DEMONSTRATI). Exit 1 otherwise.
.EXAMPLE
  ./eng/Test-PackageLinks.ps1 -PackageDirectory publish/LogAnalyzer.Retea/win-x64
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$notices = 'THIRD_PARTY_NOTICES.md'
$root = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath.TrimEnd('\', '/')
$docs = Join-Path $root 'docs'
$all = @(Get-ChildItem -LiteralPath $root -File)
if (Test-Path -LiteralPath $docs) { $all += @(Get-ChildItem -LiteralPath $docs -File -Recurse) }
# Names as they are on disk, compared case-sensitively (Test-Path on Windows would accept another case).
$files = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($f in $all) { $null = $files.Add([IO.Path]::GetRelativePath($root, $f.FullName).Replace('\', '/')) }

$pages = @($files | Where-Object { $_.EndsWith('.html', [StringComparison]::OrdinalIgnoreCase) } | Sort-Object)
if ($pages.Count -eq 0) { Write-Host "::error::Nicio pagină .html în $root"; exit 1 }

$texts = @{}
$ids = @{}
foreach ($page in $pages) {
    $texts[$page] = [IO.File]::ReadAllText((Join-Path $root $page))
    $ids[$page] = [string[]]@([regex]::Matches($texts[$page], '\sid="([^"]*)"') | ForEach-Object { [Net.WebUtility]::HtmlDecode($_.Groups[1].Value) })
}

$broken = @()
$checked = 0
# The whole tree, not only the documents: what belongs to the vendor never reaches a customer.
$vendor = '(?i)DEMONSTRATI|(^|/)license\.lic$|LogAnalyzer\.(LicenseManager|KeyGen)|Generate-LicenseKey|GHID_FURNIZOR|PROCEDURA_VULNERABILITATI|DE_COMPLETAT_DE_FURNIZOR|private-key|\.(key|pfx|p12)$|Sign-(ReleaseWaiver|EditionPolicy)'
foreach ($item in @(Get-ChildItem -LiteralPath $root -Recurse -Force)) {
    $relative = [IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
    if ($relative -match $vendor) { $broken += "$($relative): fișier al furnizorului, nu intră în pachetul clientului" }
}
foreach ($file in $files) {
    if ($file.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase) -and $file -cne $notices) { $broken += "$($file): în pachet intră numai pagina .html" }
}
foreach ($page in $pages) {
    if ($texts[$page] -match '(?i)<(script|link|iframe|object|embed)\b|@import|url\(') { $broken += "$($page): script sau resursă încărcată din afară" }
    if (-not $texts[$page].Contains('http-equiv="Content-Security-Policy"')) { $broken += "$($page): lipsește Content-Security-Policy" }
    $directory = if ($page.Contains('/')) { $page.Substring(0, $page.LastIndexOf('/')) } else { '' }
    foreach ($m in [regex]::Matches($texts[$page], '<(?:a|img)\b[^>]*?\s(href|src)="([^"]*)"')) {
        $picture = $m.Groups[1].Value -eq 'src'
        $target = [Net.WebUtility]::HtmlDecode($m.Groups[2].Value)
        if ($target -match '\A(?i)(https?://|mailto:)') { if ($picture) { $broken += "$($page): imagine din rețea: $target" }; continue }
        $checked++
        $path, $anchor = $target.Split('#', 2)
        $path = [Uri]::UnescapeDataString($path)
        if ($path -match '\A([/\\]|[a-zA-Z][a-zA-Z0-9+.\-]*:)' -or $path.Contains('\')) { $broken += "$($page): cale absolută sau nepermisă: $target"; continue }
        $full = $page
        if ($path) {
            $parts = [Collections.Generic.List[string]]::new()
            $outside = $false
            foreach ($part in (@($directory.Split('/')) + @($path.Split('/')))) {
                if ($part -eq '' -or $part -eq '.') { continue }
                if ($part -eq '..') { if ($parts.Count -eq 0) { $outside = $true; break }; $parts.RemoveAt($parts.Count - 1); continue }
                $parts.Add($part)
            }
            $full = $parts -join '/'
            if ($outside -or -not $files.Contains($full)) { $broken += "$($page): $target"; continue }
            if ($full.EndsWith('.md', [StringComparison]::OrdinalIgnoreCase)) { $broken += "$($page): legătură către un fișier .md: $target"; continue }
        }
        if ($anchor -and ($null -eq $ids[$full] -or $ids[$full] -cnotcontains [Uri]::UnescapeDataString($anchor))) { $broken += "$($page): ancoră inexistentă: $target" }
    }
}
if ($broken.Count -gt 0) {
    foreach ($b in $broken) { Write-Host "::error::Pachetul sau documentele lui nu sunt în regulă: $b" }
    exit 1
}
Write-Host "OK: $checked legături și imagini locale în $($pages.Count) pagini"
exit 0
