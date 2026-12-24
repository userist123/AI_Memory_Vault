<#
.SYNOPSIS
  Checks the documents as they are really shipped: the .html pages at the root and under docs\. Every relative link and picture must lead to a
  file inside the package, with the same letter case, and every #anchor to an id of that page. No link to a .md file, no absolute path, no script.
  The only .md file a package holds is THIRD_PARTY_NOTICES.md (the application reads it). No file or folder of the vendor anywhere in the
  package: licence, private key (by its name and by its text, with a PEM header or in the vendor's own form), issuing tools, the vendor's documents, the demonstration (name with DEMONSTRATI
  or DATE-SINTETICE); no debug symbols, no test library and no path of the folder where the program was built. Exit 1 otherwise. Run on the folder before it is signed and on the extracted archive.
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
# The whole tree, not only the documents: what belongs to the vendor or only to the build never reaches a customer.
$vendor = '(?i)DEMONSTRA[TȚŢ]I|DATE-SINTETICE|LicenseManager|KeyGen|Generate-LicenseKey|GHID_FURNIZOR|PROCEDURA_VULNERABILITATI|DE_COMPLETAT|LISTA_DE_LANSARE|private-key|\.(lic|key|pfx|p12|pem)$|Sign-(ReleaseWaiver|EditionPolicy)'
$buildOnly = '(?i)\.pdb$|(^|/)(xunit\.|testhost|vstest|coverlet\.|Microsoft\.(TestPlatform|VisualStudio\.(TestPlatform|CodeCoverage))|LogAnalyzer\.([^/]*Tests|Dfir\.ChainWorker))'

# A private key under any name: its PEM header, also in a file written as UTF-16. A program may hold the header alone (code that reads keys), so there it
# counts only with the key after it. Read in pieces: the application has over 130 MB.
$keyHeader = '-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----'
# The keys of the vendor have no such header (ReportSignature.GenerateKey, ReportKeyProtection, KeyGen, release-gate): the bare Base64 of the key (PKCS#8, and what other tools
# write: PKCS#1, SEC1, encrypted PKCS#8, PFX; each begins with the same letters, those of its lengths apart), or the same key protected with a password or for a Windows account.
# A public key begins otherwise. The programs know the words „LAPK1-DPAPI:” and „LAPK1-PASS:”, so there they count only with the key after them.
$b64 = '[A-Za-z0-9+/]'
$bareKey = "MI[GH]${b64}AgE(?:AMB[A-Z]G|BB[A-Z])|MII[A-P]${b64}[AQgw]IB(?:ADA[A-Z]|AAK[BC]|AzCC)|M[A-H]${b64}CAQ(?:AwEwYH|AwEAYH|AwBQYD|EEI)|SqGSIb3DQEFDT|YJKoZIhvcNAQUN|BgkqhkiG9w0BBQ0"
$keyInText = [regex]::new("$keyHeader|LAPK1-[A-Z0-9]+:|$bareKey", 'CultureInvariant')
$keyInProgram = [regex]::new($keyHeader + '\s+(?:[A-Za-z\-]+: [^\r\n]{0,200}\s+){0,4}[A-Za-z0-9+/=]{16}|LAPK1-[A-Z0-9]+:[A-Za-z0-9+/]{40}', 'CultureInvariant')
# The path of this workspace on the machine that built the program: a library with debug information holds the full path of its .pdb, and on a developer's
# machine that path has the name of the account in it. The paths that the makers of the native libraries left in them are not ours.
$builtIn = [regex]::new(((@((Split-Path -Parent $PSScriptRoot) -split '[\\/]+') | ForEach-Object { [regex]::Escape($_) }) -join '[\\/]+') + '[\\/]', 'IgnoreCase, CultureInvariant')
$buffer = [byte[]]::new(8MB)
function Get-TextProblem([string]$path) {
    $key = if ($path -match '(?i)\.(exe|dll)$') { $keyInProgram } else { $keyInText }
    $kept = 0
    $stream = [IO.File]::OpenRead($path)
    try {
        while (($read = $stream.Read($buffer, $kept, $buffer.Length - $kept)) -gt 0) {
            $size = $kept + $read
            $text = [Text.Encoding]::Latin1.GetString($buffer, 0, $size).Replace("`0", '')
            if ($key.IsMatch($text)) { return 'conține o cheie privată' }
            if ($builtIn.IsMatch($text)) { return 'conține calea folderului în care a fost compilat programul' }
            $kept = [Math]::Min($size, 2KB)      # a key or a path cut between two pieces is found in the next one
            [Array]::Copy($buffer, $size - $kept, $buffer, 0, $kept)
        }
    } finally { $stream.Dispose() }
}
foreach ($item in @(Get-ChildItem -LiteralPath $root -Recurse -Force)) {
    $relative = [IO.Path]::GetRelativePath($root, $item.FullName).Replace('\', '/')
    if ($relative -match $vendor) { $broken += "$($relative): fișier al furnizorului, nu intră în pachetul clientului" }
    if ($relative -match $buildOnly) { $broken += "$($relative): fișier de test sau de depanare, nu intră în pachetul clientului" }
    $problem = if (-not $item.PSIsContainer) { Get-TextProblem $item.FullName }
    if ($problem) { $broken += "$($relative): $problem" }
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
