<#
Compară motorul (LogAnalyzer.Motor.exe) cu cititorul Windows pe jurnalele stației pe care rulează: aceleași înregistrări, în aceeași ordine,
cu același XML. Fiecare canal cu înregistrări este exportat (ca wevtutil epl) și citit de două ori. O înregistrare lipsă, în plus sau cu altă
valoare = cod de ieșire 1; limita este zero. Cere drepturi de administrator (canalul Security). Rulează în Windows PowerShell 5.1 și în pwsh.

  powershell -NoProfile -ExecutionPolicy Bypass -File Compare-WithWindows.ps1 -Engine <LogAnalyzer.Motor.exe> [-Report <fișier>]
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Engine,
    [string]$Report = '',
    # Sub acest număr de înregistrări comparate verificarea nu dovedește nimic.
    [int]$AtLeast = 1000
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }   # fără consolă textele rămân în raport
$Engine = (Resolve-Path -LiteralPath $Engine).ProviderPath
$folder = Join-Path ([IO.Path]::GetTempPath()) ('la-motor-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $folder)
$lines = New-Object 'System.Collections.Generic.List[string]'
$faults = New-Object 'System.Collections.Generic.List[string]'
function Say([string]$text) { $lines.Add($text); Write-Host $text }
function Fault([string]$text) { $faults.Add($text); Say "  GREȘIT: $text" }

$source = Join-Path $PSScriptRoot 'MotorCheck.cs'
$reader = [System.Diagnostics.Eventing.Reader.EventLogReader].Assembly.Location
if ($PSVersionTable.PSVersion.Major -ge 6) {
    Add-Type -IgnoreWarnings -Path $source -ReferencedAssemblies (@(Get-ChildItem -Path (Join-Path $PSHOME 'ref') -Filter '*.dll' | ForEach-Object { $_.FullName }) + $reader)
} else {
    Add-Type -IgnoreWarnings -Path $source -ReferencedAssemblies $reader, 'System.Xml'
}

# Prin cmd motorul primește ca intrare chiar fișierul deschis, cum i-l dă aplicația; PowerShell i-ar da o conductă.
$start = Join-Path $folder 'motor.cmd'
[IO.File]::WriteAllText($start, "@`"%~1`" evtx < `"%~2`" > `"%~3`" 2> `"%~3.err`"`r`n@exit /b %errorlevel%`r`n", [Text.Encoding]::ASCII)
$script:seconds = 0.0
function Invoke-Engine([string]$log, [string]$stream) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    & $start $Engine $log $stream
    $code = $LASTEXITCODE
    $script:seconds = $watch.Elapsed.TotalSeconds
    $code
}

$total = @{ files = 0; windows = 0L; identical = 0L; tree = 0L; different = 0L; missing = 0L; extra = 0L; noxml = 0L; engineTime = 0.0; windowsTime = 0.0; bytes = 0L }
function Add-Total($r, [string]$log) {
    $total.files++; $total.windows += $r.Windows; $total.identical += $r.Identical; $total.tree += $r.SameTree; $total.different += $r.Different
    $total.missing += $r.Missing; $total.extra += $r.Extra; $total.noxml += $r.NoXml; $total.engineTime += $script:seconds; $total.windowsTime += $r.WindowsSeconds
    $total.bytes += (Get-Item -LiteralPath $log).Length
}
function Get-Line($r, [string]$name) {
    '{0,9} {1,8:n2} {2,8:n2} {3,9} {4,7} {5,7} {6,6} {7,6}  {8}' -f $r.Windows, $script:seconds, $r.WindowsSeconds, $r.Identical, $r.SameTree, $r.Different, $r.Missing, $r.Extra, $name
}

try {
    $windows = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    Say ('Windows: {0}, {1}.{2}; PowerShell {3}; {4} procesoare' -f $windows.ProductName, $windows.CurrentBuild, $windows.UBR, $PSVersionTable.PSVersion, [Environment]::ProcessorCount)
    $version = & $Engine --version
    if ($LASTEXITCODE -ne 0 -or "$version" -notmatch '^LogAnalyzer\.Motor \d+\.\d+\.\d+ flux 1$') { Fault "--version: '$version', cod $LASTEXITCODE" } else { Say "Motor: $version" }

    # 1. Fiecare canal, exportat.
    Say ''
    Say 'Canale exportate (timpi în secunde; identice = la caracter; scriere = același XML, scris altfel)'
    Say '   Windows    motor  Windows identice scriere diferite lipsă în plus  canal'
    $session = [System.Diagnostics.Eventing.Reader.EventLogSession]::GlobalSession
    $byName = [System.Diagnostics.Eventing.Reader.PathType]::LogName
    $largest = $null; $largestChunks = 0; $number = 0; $unread = 0
    foreach ($channel in ($session.GetLogNames() | Sort-Object)) {
        try { $count = $session.GetLogInformation($channel, $byName).RecordCount } catch { $unread++; continue }
        if (-not $count) { continue }
        $number++
        $log = Join-Path $folder "$number.evtx"; $stream = Join-Path $folder "$number.bin"
        try { $session.ExportLog($channel, $byName, '*', $log) } catch { $unread++; Say "  neexportat: $channel ($($_.Exception.InnerException.Message))"; continue }
        $code = Invoke-Engine $log $stream
        if ($code -ne 0) { Fault "canalul ${channel}: motorul s-a oprit cu codul $code $(Get-Content -LiteralPath "$stream.err" -TotalCount 1)" }
        try { $r = [MotorCheck]::Compare($channel, $log, $stream) } catch { Fault "canalul ${channel}: $($_.Exception.InnerException.Message)"; continue }
        Add-Total $r $log
        Say (Get-Line $r $channel)
        if ($r.WindowsError) { Fault "Windows nu citește exportul canalului ${channel}: $($r.WindowsError)" }
        elseif (-not $r.Good) { Fault "canalul ${channel}: $($r.Different) diferite, $($r.Missing) lipsă, $($r.Extra) în plus, $($r.Problems.Count) probleme $($r.Problems | Select-Object -First 1)" }
        $chunks = [MotorCheck]::Chunks($log)
        if ($chunks -gt $largestChunks -and $chunks -le 400) {
            if ($largest) { Remove-Item -LiteralPath "$largest.evtx", "$largest.bin" }
            $largest = Join-Path $folder "$number"; $largestChunks = $chunks
        } else { Remove-Item -LiteralPath $log, $stream }
        Remove-Item -LiteralPath "$stream.err"
    }
    $strict = $total.Clone()
    Say ('Total: {0} canale, {1:n1} MB, {2} înregistrări ({3} fără XML la Windows): {4} identice la caracter, {5} scrise altfel, {6} diferite, {7} lipsă, {8} în plus; canale necitite: {9}' -f `
        $strict.files, ($strict.bytes / 1MB), $strict.windows, $strict.noxml, $strict.identical, $strict.tree, $strict.different, $strict.missing, $strict.extra, $unread)
    Say ('Timp: motorul {0:n2} s, cititorul Windows cu ToXml {1:n2} s' -f $strict.engineTime, $strict.windowsTime)
    if ($strict.identical + $strict.tree + $strict.different -lt $AtLeast) { Fault "s-au comparat prea puține înregistrări (sub $AtLeast)" }

    # 2. Un jurnal rotit și unul tăiat, făcute din cel mai mare export.
    Say ''
    if ($largestChunks -lt 3) { Fault 'niciun export nu are trei bucăți: ordinea unui jurnal rotit nu a fost verificată' }
    else {
        $good = [MotorCheck]::Records("$largest.bin")
        $order = ($good | ForEach-Object { $_.Split('@')[0] }) -join ' '
        foreach ($by in @(1, [int]($largestChunks / 2), ($largestChunks - 1)) | Select-Object -Unique) {
            $log = Join-Path $folder 'rotit.evtx'; $stream = Join-Path $folder 'rotit.bin'
            [MotorCheck]::Rotate("$largest.evtx", $log, $by)
            $code = Invoke-Engine $log $stream
            $same = $order -eq (([MotorCheck]::Records($stream) | ForEach-Object { $_.Split('@')[0] }) -join ' ')
            if ($code -ne 0 -or -not $same) { Fault "jurnal rotit cu $by din $largestChunks bucăți: cod $code, ordinea înregistrărilor este aceeași: $same" }
            $r = [MotorCheck]::Compare("rotit cu $by", $log, $stream)
            if ($r.WindowsError) { Say "Rotit cu $by din ${largestChunks}: motorul dă ordinea bună; Windows nu citește copia făcută aici: $($r.WindowsError)" }
            else {
                Say (Get-Line $r "rotit cu $by din $largestChunks bucăți")
                if (-not $r.Good) { Fault "jurnal rotit cu ${by}: Windows dă altă ordine sau alte înregistrări ($($r.Missing) lipsă, $($r.Extra) în plus, $($r.Different) diferite)" }
            }
        }
        $log = Join-Path $folder 'taiat.evtx'; $stream = Join-Path $folder 'taiat.bin'
        # în ultima bucată cu înregistrări: după ea fișierul poate avea loc nefolosit
        $last = ($good | ForEach-Object { [int]$_.Split('@')[1] } | Measure-Object -Maximum).Maximum
        [MotorCheck]::Cut("$largest.evtx", $log, 4096 + ([long]$last + 1) * 65536 - 30000)
        $code = Invoke-Engine $log $stream
        $r = [MotorCheck]::Compare('tăiat', $log, $stream)
        $whole = @($good | Where-Object { $_.Split('@')[1] -ne "$last" }).Count
        if ($code -ne 2 -or $r.Engine -ne $whole -or $r.Codes.Count -eq 0 -or @($r.Codes | Where-Object { $_ -ne 5 }).Count) { Fault "jurnal tăiat în ultima bucată: cod $code, $($r.Engine) înregistrări din $whole întregi, probleme: $($r.Problems -join '; ')" }
        Say ('Tăiat în ultima bucată: motorul {0} înregistrări ({1}); Windows {2} înregistrări {3}' -f $r.Engine, ($r.Problems -join '; '), $r.Windows, $r.WindowsError)
    }

    # 3. Copii ale fișierelor pe care serviciul le ține deschise: nu decid rezultatul, arată ce face Windows cu un jurnal neînchis.
    Say ''
    $copies = 0; $equal = 0; $refused = 0; $list = @()
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'System32\winevt\Logs') -Filter '*.evtx') {
        $log = Join-Path $folder 'copie.evtx'; $stream = Join-Path $folder 'copie.bin'
        try { [MotorCheck]::CopyOpen($file.FullName, $log) } catch { $refused++; continue }
        $code = Invoke-Engine $log $stream
        if ($code -ne 0 -and $code -ne 2) { Fault "copia $($file.Name): motorul s-a oprit cu codul $code"; continue }
        try { $r = [MotorCheck]::Compare($file.Name, $log, $stream) } catch { Fault "copia $($file.Name): $($_.Exception.InnerException.Message)"; continue }
        if ($r.Windows -eq 0 -and $r.Engine -eq 0) { continue }
        $copies++
        if ($r.Good) { $equal++ }
        else { $list += "  $($file.Name): Windows $($r.Windows) $($r.WindowsError), motorul $($r.Engine); lipsă $($r.Missing), în plus $($r.Extra), diferite $($r.Different); $($r.Problems.Count) probleme $($r.Problems | Select-Object -First 1)" }
    }
    Say "Copii ale fișierelor deschise (informativ): $copies cu înregistrări, $equal la fel în ambele, $refused necopiate"
    $list | Select-Object -First 40 | ForEach-Object { Say $_ }

    # 4. Fiecare fel de diferență, o singură dată.
    foreach ($part in @(@('Diferențe', [MotorCheck]::Differences), @('Doar scrierea diferă (nu contează)', [MotorCheck]::Writing))) {
        Say ''
        Say "$($part[0]): $($part[1].Count) feluri"
        $part[1].Values | Sort-Object Count -Descending | Select-Object -First 60 | ForEach-Object {
            Say "  $($_.Count) x $($_.Kind)   [$($_.File), înregistrarea $($_.Record)]"
            Say "      Windows: $($_.Windows)"
            Say "      motorul: $($_.Engine)"
        }
    }
}
finally {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
Say ''
if ($faults.Count) { Say "REZULTAT: greșeli: $($faults.Count)"; $faults | Select-Object -First 30 | ForEach-Object { Say "  $_" } } else { Say 'REZULTAT: motorul dă exact ce dă Windows' }
if ($Report) { [IO.File]::WriteAllLines($Report, $lines, (New-Object Text.UTF8Encoding($true))) }
if ($faults.Count) { exit 1 }
exit 0
