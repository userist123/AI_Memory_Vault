<#
Verifică verificarea: comparația cu Windows trebuie să găsească o greșeală pusă anume. Partea Windows este jucată de înregistrări scrise aici, deci
rulează oriunde: Windows PowerShell 5.1, pwsh pe Windows sau pe Linux. Nu citește și nu schimbă niciun jurnal. O abatere = cod de ieșire 1.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
. (Join-Path $PSScriptRoot 'MotorCheck.ps1')
$folder = Join-Path ([IO.Path]::GetTempPath()) ('la-motor-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $folder)
$script:wrong = 0
function Check([bool]$ok, [string]$what) { Write-Host ('{0} {1}' -f $(if ($ok) { 'bine  ' } else { 'GREȘIT' }), $what); if (-not $ok) { $script:wrong++ } }

function New-Record([int]$id, [string]$xml) { $r = New-Object MotorRecord; $r.Id = $id; $r.Xml = $xml; $r }
function New-Xml([int]$id, [string]$text = "textul $id", [string]$name = 'a') {
    "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='proba'/><EventID>4$($id % 10)9</EventID><EventRecordID>$id</EventRecordID></System><EventData><Data Name='$name'>$text</Data></EventData></Event>"
}
# Fluxul motorului (README.md, „Contract”).
function Write-Stream([string]$path, $records, [string]$problem = '') {
    $w = New-Object IO.BinaryWriter (New-Object IO.FileStream $path, 'Create')
    try {
        $w.Write([Text.Encoding]::ASCII.GetBytes('LAMOTOR1'))
        foreach ($r in $records) {
            $xml = [Text.Encoding]::UTF8.GetBytes($r.Xml)
            $w.Write([uint32](25 + $xml.Length)); $w.Write([byte]1); $w.Write([uint64]$r.Id); $w.Write([uint64]0); $w.Write([uint32]0); $w.Write([uint32]512); $w.Write($xml)
        }
        if ($problem) {
            $text = [Text.Encoding]::ASCII.GetBytes($problem)
            $w.Write([uint32](26 + $text.Length)); $w.Write([byte]2); $w.Write([uint32]0); $w.Write([uint32]0); $w.Write([uint64]0); $w.Write([uint64]0); $w.Write([byte]1); $w.Write($text)
        }
        $w.Write([uint32]41); $w.Write([byte]255)
        foreach ($n in 1, 0, @($records).Count, 0, 69632) { $w.Write([uint64]$n) }
    } finally { $w.Close() }
}
function Compare-With($windows, [string]$stream) { [MotorCheck]::CompareRecords('proba', [MotorRecord[]]@($windows), $stream) }
function Get-Counts($r) { "$($r.Different) $($r.Missing) $($r.Extra)" }

try {
    $stream = Join-Path $folder 'motor.bin'; $changed = Join-Path $folder 'gresit.bin'
    $records = @(1..9 | ForEach-Object { New-Record $_ (New-Xml $_) })
    Write-Stream $stream $records

    $r = Compare-With $records $stream
    Check ($r.Good -and -not (Get-Fault $r) -and $r.Identical -eq 9 -and $r.Windows -eq 9 -and $r.Engine -eq 9) 'aceleași înregistrări, în aceeași ordine: nicio greșeală'
    foreach ($fault in $planted) {
        [MotorCheck]::Plant($stream, $changed, $fault.Fault)
        $r = Compare-With $records $changed
        Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq $fault.Counts) "pus anume, $($fault.Name): $(Get-Fault $r)"
    }
    # aceleași greșeli, la capete și de partea cealaltă
    $r = Compare-With $records[1..8] $stream
    Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '0 0 1') "Windows nu dă prima înregistrare: $(Get-Fault $r)"
    $r = Compare-With $records[0..7] $stream
    Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '0 0 1') "Windows nu dă ultima înregistrare: $(Get-Fault $r)"
    $r = Compare-With @() $stream
    Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '0 0 9') "Windows nu dă nimic: $(Get-Fault $r)"
    Write-Stream $changed $records[0..7]
    $r = Compare-With $records $changed
    Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '0 1 0') "motorul nu dă ultima înregistrare: $(Get-Fault $r)"
    Write-Stream $changed @()
    $r = Compare-With $records $changed
    Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '0 9 0') "motorul nu dă nimic: $(Get-Fault $r)"
    # ordinea unui jurnal rotit, citit de la începutul fișierului în loc de bucata cea mai veche
    Write-Stream $changed ($records[6..8] + $records[0..5])
    $r = Compare-With $records $changed
    Check ([bool](Get-Fault $r) -and $r.Missing -gt 0 -and $r.Extra -gt 0) "un jurnal rotit citit din alt loc: $(Get-Fault $r)"

    # un singur caracter, în text, în numele unui atribut, în numărul cadrului
    foreach ($case in @(@('4335643', '4335642', 'a', 'a', 5, 'o valoare rotunjită altfel'), @('x', 'x', 'a->b', 'a-b', 5, 'un atribut cu un semn mai puțin'), @('x', 'x', 'a', 'a', 6, 'alt număr în cadrul înregistrării'))) {
        $mine = @($records); $theirs = @($records)
        $mine[4] = New-Record $case[4] (New-Xml 5 $case[0] $case[2]); $theirs[4] = New-Record 5 (New-Xml 5 $case[1] $case[3])
        Write-Stream $changed $mine
        $r = Compare-With $theirs $changed
        Check ([bool](Get-Fault $r) -and (Get-Counts $r) -eq '1 0 0') "$($case[5]): $(Get-Fault $r)"
    }
    # același XML scris altfel se numără separat și nu este o greșeală
    $mine = @($records); $mine[4] = New-Record 5 (New-Xml 5 'x' 'a-&gt;b')
    $theirs = @($records); $theirs[4] = New-Record 5 (New-Xml 5 'x' 'a->b')
    Write-Stream $changed $mine
    $r = Compare-With $theirs $changed
    Check ($r.Good -and $r.SameTree -eq 1 -and $r.Identical -eq 8) 'același XML scris altfel: numărat separat, nu este o greșeală'
    # ce declară motorul că nu a citit
    Write-Stream $changed $records 'the checksum of the records does not match'
    $r = Compare-With $records $changed
    Check ([bool](Get-Fault $r) -and $r.Problems.Count -eq 1) "o problemă declarată de motor: $(Get-Fault $r)"
    # un flux întrerupt nu este o comparație
    $bytes = [IO.File]::ReadAllBytes($stream)
    [IO.File]::WriteAllBytes($changed, $bytes[0..($bytes.Length - 20)])
    $refused = $false
    try { [void](Compare-With $records $changed) } catch { $refused = $true }
    Check $refused 'un flux întrerupt este refuzat'
}
finally { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:wrong) { Write-Host "REZULTAT: comparația nu este de încredere: $($script:wrong) abateri"; exit 1 }
Write-Host 'REZULTAT: comparația găsește fiecare greșeală pusă anume'
exit 0
