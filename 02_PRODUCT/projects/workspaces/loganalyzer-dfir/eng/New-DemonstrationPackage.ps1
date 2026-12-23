<#
.SYNOPSIS
  Makes the archive of the seller's demonstration, LogAnalyzer-demonstratie-date-sintetice-<version>.zip, and its .sha256. Returns the name without .zip.
.DESCRIPTION
  -DemoFolder is what the test DemoTests.Writes_the_package wrote (LA_DEMO_OUT). Refused: a folder that is not exactly what the guide of the demonstration
  describes, a case that is not in the time of Romania, a machine set to another time, an archive that does not give back the same files.
  The files are at the root of the archive: extracted in D:\Demo they are where the guide says. The archive is for the seller only:
  eng/Test-PackageLinks.ps1 refuses a customer's package that holds any of it.
.PARAMETER LocalZone
  Only for the self-test (eng/tests/Test-DemonstrationPackage.ps1): the time zone, instead of the one of this machine.
.EXAMPLE
  $name = ./eng/New-DemonstrationPackage.ps1 -DemoFolder C:\Demo -OutputDirectory dist
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $DemoFolder, [Parameter(Mandatory)][string] $OutputDirectory, [TimeZoneInfo] $LocalZone = [TimeZoneInfo]::Local)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Refuse([string] $message) { Write-Host "::error::Demonstrația: $message"; throw $message }
function Get-Hashes([string] $folder) {
    return @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force |
        ForEach-Object { "$([IO.Path]::GetRelativePath($folder, $_.FullName).Replace('\', '/')) $((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)" } | Sort-Object -CaseSensitive)
}

if (-not (Test-Path -LiteralPath $DemoFolder -PathType Container)) { Refuse "folderul nu există (testul care o scrie nu a rulat?): $DemoFolder" }
$root = (Resolve-Path -LiteralPath $DemoFolder).ProviderPath
$report = 'raport-demonstratie-date-sintetice.pdf'
$names = @(Get-ChildItem -LiteralPath $root -Force | ForEach-Object { $_.Name })
$odd = @(Compare-Object -CaseSensitive @('CITITI-MA.txt', $report, 'probe', 'caz') $names | ForEach-Object { $_.InputObject })
if ($odd.Count -gt 0) { Refuse "în folder lipsesc sau sunt în plus: $($odd -join ', ')" }
if (@(Get-ChildItem -LiteralPath (Join-Path $root 'probe') -Recurse -File).Count -eq 0) { Refuse 'folderul „probe” este gol' }
$cases = @(Get-ChildItem -LiteralPath (Join-Path $root 'caz'))
if ($cases.Count -ne 1 -or -not (Test-Path -LiteralPath (Join-Path $cases[0].FullName 'case.json') -PathType Leaf)) { Refuse 'folderul „caz” trebuie să conțină exact un caz' }
$zone = ([IO.File]::ReadAllText((Join-Path $cases[0].FullName 'case.json')) | ConvertFrom-Json).timezone
if ($zone -cne 'GTB Standard Time') { Refuse "cazul are fusul orar '$zone', nu ora României" }
$head = [byte[]]::new(5)
$stream = [IO.File]::OpenRead((Join-Path $root $report))
try { $read = $stream.Read($head, 0, 5) } finally { $stream.Dispose() }
if ([Text.Encoding]::ASCII.GetString($head, 0, $read) -cne '%PDF-') { Refuse "$report nu este un PDF" }

# An archive keeps the time of a file without its zone: made on a machine in another zone, the evidence would be dated two hours off at the seller.
$romania = [TimeZoneInfo]::FindSystemTimeZoneById('GTB Standard Time')
foreach ($day in [datetime]'2026-01-15', [datetime]'2026-07-15') {
    if ($LocalZone.GetUtcOffset($day) -ne $romania.GetUtcOffset($day)) { Refuse "calculatorul are fusul orar '$($LocalZone.Id)'; se cere ora României (Set-TimeZone -Id 'GTB Standard Time')" }
}

# The version of the product: the constant that the packages take (DfirInfo.ApplicationVersion).
$m = [regex]::Match([IO.File]::ReadAllText((Join-Path (Split-Path $PSScriptRoot -Parent) 'LogAnalyzer.Dfir.Core/Model/CaseInfo.cs')), 'public const string ApplicationVersion\s*=\s*"([^"]+)"')
if (-not $m.Success) { Refuse 'DfirInfo.ApplicationVersion nu a fost găsit în CaseInfo.cs' }
$name = "LogAnalyzer-demonstratie-date-sintetice-$($m.Groups[1].Value)"
$output = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$zip = Join-Path $output "$name.zip"
if (Test-Path -LiteralPath $zip) { Refuse "există deja: $zip" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($root, $zip)

$check = Join-Path ([IO.Path]::GetTempPath()) ('demonstratie-' + [guid]::NewGuid().ToString('N'))
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $check)
    $before = Get-Hashes $root
    if (Compare-Object -CaseSensitive $before (Get-Hashes $check)) { Refuse 'arhiva nu dă înapoi aceleași fișiere' }
} finally { if (Test-Path -LiteralPath $check) { Remove-Item -LiteralPath $check -Recurse -Force } }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash *$name.zip`n")
Write-Host "OK: $name.zip, $($before.Count) fișiere, SHA-256 $hash"
return $name
