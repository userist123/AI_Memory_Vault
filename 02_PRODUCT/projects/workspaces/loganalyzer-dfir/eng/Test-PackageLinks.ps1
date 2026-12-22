<#
.SYNOPSIS
  Every relative link of the packaged documents (the .md files at the root and under docs\) must lead to a file inside the package. Exit 1 otherwise.
.EXAMPLE
  ./eng/Test-PackageLinks.ps1 -PackageDirectory publish/LogAnalyzer.Retea/win-x64
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath.TrimEnd('\', '/')
$documents = @(Get-ChildItem -LiteralPath $root -File -Filter *.md)
$docs = Join-Path $root 'docs'
if (Test-Path -LiteralPath $docs) { $documents += @(Get-ChildItem -LiteralPath $docs -File -Filter *.md -Recurse) }
if ($documents.Count -eq 0) { Write-Host "::error::Niciun document .md în $root"; exit 1 }

$broken = @()
$checked = 0
foreach ($document in $documents) {
    $text = [IO.File]::ReadAllText($document.FullName)
    # Inline links [t](target "title") and reference definitions [name]: target
    foreach ($m in [regex]::Matches($text, '\]\(\s*<?([^)>\s]+)>?(?:\s+"[^"]*")?\s*\)|(?m:^[ \t]{0,3}\[[^\]]+\]:[ \t]*<?([^>\s]+)>?)')) {
        $target = $m.Groups[1].Value + $m.Groups[2].Value
        if ($target.StartsWith('#') -or $target -match '^(?i)(https?|mailto):') { continue }
        $checked++
        $path = [Uri]::UnescapeDataString(($target -split '#')[0]).Replace('\', '/')
        $full = [IO.Path]::GetFullPath((Join-Path $document.DirectoryName $path))
        $inside = $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
        if (-not $inside -or -not (Test-Path -LiteralPath $full -PathType Leaf)) { $broken += "$($document.Name): $target" }
    }
}
if ($broken.Count -gt 0) {
    foreach ($b in $broken) { Write-Host "::error::Legătură ruptă în documentele din pachet: $b" }
    exit 1
}
Write-Host "OK: $checked legături relative în $($documents.Count) documente"
exit 0
