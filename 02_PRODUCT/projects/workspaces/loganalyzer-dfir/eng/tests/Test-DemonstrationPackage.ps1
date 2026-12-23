# Self-test of eng/New-DemonstrationPackage.ps1, on a folder made here; runs on any system.  pwsh eng/tests/Test-DemonstrationPackage.ps1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$eng = Split-Path -Parent $PSScriptRoot
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('demo_package_' + [guid]::NewGuid().ToString('N'))
$romania = [TimeZoneInfo]::FindSystemTimeZoneById('GTB Standard Time')
$script:failures = 0
$script:n = 0
function Assert-That([bool] $condition, [string] $what) {
    if ($condition) { Write-Host "  ok:   $what" } else { $script:failures++; Write-Host "  FAIL: $what" }
}
function New-Demo([string] $zone = 'GTB Standard Time') {
    $root = Join-Path $tmp "demo$(($script:n++))"
    $case = Join-Path $root 'caz/DEMONSTRATIE-STATIE-DEMO-20261112'
    New-Item -ItemType Directory -Force -Path $case, (Join-Path $root 'probe/jurnale') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'CITITI-MA.txt') -Value 'date sintetice'
    Set-Content -LiteralPath (Join-Path $root 'raport-demonstratie-date-sintetice.pdf') -Value '%PDF-1.7'
    Set-Content -LiteralPath (Join-Path $root 'probe/jurnale/hosts') -Value 'x'
    Set-Content -LiteralPath (Join-Path $case 'case.json') -Value "{ `"timezone`": `"$zone`" }"
    (Get-Item -LiteralPath (Join-Path $root 'probe/jurnale/hosts')).IsReadOnly = $true      # as the case leaves its evidence
    return $root
}
function Pack([string] $demo, [TimeZoneInfo] $zone = $romania) {
    $script:out = Join-Path $tmp "dist$(($script:n++))"
    try { return [string](& (Join-Path $eng 'New-DemonstrationPackage.ps1') -DemoFolder $demo -OutputDirectory $script:out -LocalZone $zone 6>$null) }
    catch { return "refused: $($_.Exception.Message)" }
}
function Assert-Refused([string] $what, [string] $why, [string] $demo, [TimeZoneInfo] $zone = $romania) {
    $said = Pack $demo $zone
    Assert-That ($said -match "\Arefused: .*$why" -and -not (Test-Path -LiteralPath $script:out)) "refused, nothing written: $what ($said)"
}
try {
    $version = [regex]::Match([IO.File]::ReadAllText((Join-Path $eng '../LogAnalyzer.Dfir.Core/Model/CaseInfo.cs')), 'ApplicationVersion\s*=\s*"([^"]+)"').Groups[1].Value
    $name = Pack (New-Demo)
    Assert-That ($name -ceq "LogAnalyzer-demonstratie-date-sintetice-$version") "the name says what it is and the version ($name)"
    $zip = Join-Path $script:out "$name.zip"
    Assert-That ((Get-ChildItem -LiteralPath $script:out).Count -eq 2 -and (Get-Content -Raw -LiteralPath "$zip.sha256") -ceq "$((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()) *$name.zip`n") 'the archive and its .sha256, in the form of the packages'
    $folder = Join-Path $tmp 'extras'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $folder)
    Assert-That ((Test-Path -LiteralPath (Join-Path $folder 'probe/jurnale/hosts')) -and (Test-Path -LiteralPath (Join-Path $folder 'CITITI-MA.txt'))) 'the files are at the root of the archive, where the guide looks for them'
    # A customer's package with the demonstration in it is refused (the page is there so that the names decide, not the missing pages).
    Set-Content -LiteralPath (Join-Path $folder 'LICENTA.html') -Value '<meta http-equiv="Content-Security-Policy" content="default-src">'
    & (Join-Path $eng 'Test-PackageLinks.ps1') -PackageDirectory $folder *> $null
    Assert-That ($LASTEXITCODE -eq 1) 'the check of a customer package refuses it'

    Assert-Refused 'the machine is not in the time of Romania' 'UTC' (New-Demo) ([TimeZoneInfo]::Utc)
    Assert-Refused 'the case is not in the time of Romania' 'fusul orar' (New-Demo 'UTC')
    Assert-Refused 'the test did not write it' 'nu există' (Join-Path $tmp 'nimic')
    $demo = New-Demo; Remove-Item -LiteralPath (Join-Path $demo 'raport-demonstratie-date-sintetice.pdf')
    Assert-Refused 'no report' 'raport-demonstratie' $demo
    $demo = New-Demo; Set-Content -LiteralPath (Join-Path $demo 'raport-demonstratie-date-sintetice.pdf') -Value 'x'
    Assert-Refused 'a report that is not a PDF' 'PDF' $demo
    $demo = New-Demo; New-Item -ItemType Directory -Path (Join-Path $demo 'autentificare-demonstrativa') | Out-Null
    Assert-Refused 'something left over' 'autentificare-demonstrativa' $demo
    $demo = New-Demo; New-Item -ItemType Directory -Path (Join-Path $demo 'caz/alt-caz') | Out-Null
    Assert-Refused 'a second case' 'un caz' $demo
}
finally {
    if (Test-Path -LiteralPath $tmp) { Get-ChildItem -LiteralPath $tmp -Recurse -File -Force | ForEach-Object { $_.IsReadOnly = $false }; Remove-Item -LiteralPath $tmp -Recurse -Force }
}
if ($script:failures -gt 0) { exit 1 }
exit 0
