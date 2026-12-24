<#
Compară motorul (LogAnalyzer.Motor.exe) cu cititorul Windows pe jurnalele stației pe care rulează: aceleași înregistrări, în aceeași ordine,
cu același XML. Fiecare canal cu înregistrări este exportat (ca wevtutil epl) și citit de două ori. Pentru ordinea unui jurnal plin, care continuă
peste începutul lui, scriptul își face un jurnal propriu (la...-motor, 1 MB), îl umple de mai multe ori și îl șterge la sfârșit, și când ceva nu merge.
Cere drepturi de administrator (canalul Security, jurnalul propriu). Rulează în Windows PowerShell 5.1 și în pwsh.

Cod de ieșire: 0 = nicio diferență; 1 = o înregistrare lipsă, în plus, în altă ordine sau cu altă valoare (limita este zero); 2 = nicio diferență, dar
o parte nu a putut fi verificată (rândul REZULTAT spune care).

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
$unchecked = New-Object 'System.Collections.Generic.List[string]'
$notes = New-Object 'System.Collections.Generic.List[string]'
function Say([string]$text) { $lines.Add($text); Write-Host $text }
function Fault([string]$text) { $faults.Add($text); Say "  GREȘIT: $text" }
function Unchecked([string]$text) { $unchecked.Add($text); Say "  NEVERIFICAT: $text" }
# O diferență care nu decide rezultatul, dar pe care rândul REZULTAT o amintește.
function Note([string]$text) { $notes.Add($text); Say "  INFORMATIV: $text" }

. (Join-Path $PSScriptRoot 'MotorCheck.ps1')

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

# ---- jurnalul propriu: singurul despre care se știe sigur că Windows l-a scris peste începutul lui ----

# Îl creează și întoarce fișierul lui. Serviciul află de el din registru, cu o mică întârziere; până atunci ce se scrie ajunge în Application.
function New-OwnLog([string]$name, [string]$source) {
    [System.Diagnostics.EventLog]::CreateEventSource($source, $name)
    for ($try = 1; ; $try++) {
        try { $settings = New-Object System.Diagnostics.Eventing.Reader.EventLogConfiguration $name; $file = $settings.LogFilePath; if ($file) { break } }
        catch { if ($try -ge 60) { throw } }
        if ($try -ge 60) { throw "serviciul nu spune unde este fișierul jurnalului $name" }
        Start-Sleep -Milliseconds 500
    }
    try {
        $settings.LogMode = [System.Diagnostics.Eventing.Reader.EventLogMode]::Circular
        $settings.MaximumSizeInBytes = 1MB
        $settings.SaveChanges()
    } catch { Say "  jurnalul propriu rămâne cu limita implicită: $($_.Exception.Message)" }   # se rotește și așa; dacă nu, lipsesc locurile de mai jos
    [Environment]::ExpandEnvironmentVariables($file)
}

# Numărul ultimei înregistrări, 0 = niciuna.
function Get-OwnLast([string]$name) {
    try { $info = $session.GetLogInformation($name, $byName) } catch { return 0L }   # fișierul nu există încă
    if ($info.RecordCount) { [long]$info.OldestRecordNumber + [long]$info.RecordCount - 1 } else { 0L }
}

# Texte de lungimi diferite, cu tot ce se scrie altfel în XML. Se întoarce după ce serviciul a terminat de scris.
function Write-OwnLog([string]$name, [string]$source, [int]$count) {
    $kind = [System.Diagnostics.EventLogEntryType]::Information
    $before = Get-OwnLast $name
    # întâi una singură, până ajunge unde trebuie; sursa se deschide din nou de fiecare dată, altfel rămâne legată de jurnalul greșit
    for ($try = 1; ; $try++) {
        $writer = New-Object System.Diagnostics.EventLog $name, '.', $source
        $writer.WriteEntry('prima', $kind, 1)
        Start-Sleep -Milliseconds 500
        if ((Get-OwnLast $name) -gt $before) { break }
        $writer.Dispose()
        if ($try -ge 20) { throw "ce scrie sursa $source nu ajunge în jurnalul $name" }
    }
    $expected = (Get-OwnLast $name) + $count
    try {
        foreach ($i in 1..$count) {
            $writer.WriteEntry(("înregistrarea $i <a b='1' c=`"2`"> x->y & z`r`n`t€ " + ('text ' * (($i * 7919) % 300))), $kind, $i)
        }
    } finally { $writer.Dispose() }
    $last = -1L; $still = 0
    foreach ($try in 1..120) {
        Start-Sleep -Milliseconds 500
        $now = Get-OwnLast $name
        if ($now -eq $last) { $still++ } else { $still = 0 }
        # au ajuns toate, sau nu mai vine nimic de cinci secunde
        if (($still -ge 1 -and $now -ge $expected) -or $still -ge 10) { return }
        $last = $now
    }
    throw "serviciul scrie în $name de un minut și nu a terminat"
}

function Remove-OwnLog([string]$name, [string]$file) {
    try { if ([System.Diagnostics.EventLog]::Exists($name)) { [System.Diagnostics.EventLog]::Delete($name) } }
    catch { Say "  jurnalul propriu $name nu a putut fi șters: $($_.Exception.Message)"; return }
    foreach ($try in 1..10) {
        if (-not $file -or -not (Test-Path -LiteralPath $file)) { return }
        try { Remove-Item -LiteralPath $file -ErrorAction Stop } catch { Start-Sleep -Milliseconds 500 }
    }
    if (Test-Path -LiteralPath $file) { Say "  jurnalul propriu a fost șters, dar fișierul lui golit rămâne până la repornirea serviciului: $(Split-Path -Leaf $file)" }
}

# Copia unui fișier pe care serviciul îl ține deschis, citită de amândoi.
$copied = Join-Path $folder 'copie.evtx'; $copiedStream = Join-Path $folder 'copie.bin'
function Compare-Copied([string]$name) {
    $code = Invoke-Engine $copied $copiedStream
    if ($code -ne 0 -and $code -ne 2) { throw "motorul s-a oprit cu codul $code" }
    @{ Result = [MotorCheck]::Compare($name, $copied, $copiedStream); Oldest = [MotorCheck]::Oldest($copied); Chunks = [MotorCheck]::Chunks($copied) }
}

# Jurnalul propriu, copiat și comparat. O copie prinsă chiar când serviciul scria ar avea o bucată cu suma greșită: se face alta, de cel mult două ori,
# și scriptul o spune. Dacă și a treia are o problemă, aceasta rămâne în rezultat.
function Compare-OwnLog([string]$file, [string]$name) {
    foreach ($try in 1..3) {
        [MotorCheck]::CopyOpen($file, $copied)
        $copy = Compare-Copied $name
        if ($try -eq 3 -or -not $copy.Result.Problems.Count) { return $copy }
        Say "  copia are o problemă, poate a fost prinsă în timpul scrierii ($($copy.Result.Problems[0])); se face alta"
        Start-Sleep -Seconds 3
    }
}

function Test-OwnLog {
    $name = 'la' + [Guid]::NewGuid().ToString('N').Substring(0, 10) + '-motor'   # Windows deosebește jurnalele clasice după primele 8 caractere
    $source = "$name-sursa"; $file = ''
    try {
        $file = New-OwnLog $name $source
        # De trei ori, cu cea mai veche bucată de fiecare dată în alt loc al fișierului.
        $places = @(); $add = 2500
        foreach ($round in 1..10) {
            Write-OwnLog $name $source $add
            $add = 150
            $copy = Compare-OwnLog $file "rotit $round"; $r = $copy.Result
            $where = if ($copy.Oldest) { "jurnal rotit de Windows, cele mai vechi înregistrări la bucata $($copy.Oldest + 1) din $($copy.Chunks)" } else { 'jurnalul propriu, când începe cu bucata cea mai veche' }
            Say (Get-Line $r $where)
            $why = Get-Fault $r
            if ($why) { Fault "${where}: $why" }
            elseif ($r.Identical + $r.SameTree -lt 100) { Fault "${where}: doar $($r.Windows) înregistrări comparate" }
            if ($copy.Oldest -and $places -notcontains $copy.Oldest) { $places += $copy.Oldest }
            if ($places.Count -eq 3) { break }
        }
        if ($places.Count -lt 3) { Fault "jurnalul propriu s-a rotit doar în $($places.Count) locuri diferite, nu în trei: ordinea nu a fost verificată destul" }

        # Informativ: numele sursei ajunge într-un atribut (<Provider Name='...'>); arată cum scrie Windows acolo aceleași semne.
        $what = 'semne într-un atribut (informativ)'
        try {
            $signs = "$name 'a' `"b`" <c> & d->e"
            [System.Diagnostics.EventLog]::CreateEventSource($signs, $name)
            Write-OwnLog $name $signs 20
            $r = (Compare-OwnLog $file 'semne într-un atribut').Result
            Say (Get-Line $r $what)
            $why = Get-Fault $r
            if ($why) { Note "${what}: $why" } elseif ($r.SameTree) { Say "  ${what}: același XML, scris altfel" }
        } catch { Say "  ${what}: neverificat: $($_.Exception.Message)" }

        # Informativ: un jurnal căruia i s-a mărit limita după ce s-a rotit.
        $what = 'limita mărită după rotire (informativ)'
        try {
            $settings = New-Object System.Diagnostics.Eventing.Reader.EventLogConfiguration $name
            $settings.MaximumSizeInBytes = 2MB
            $settings.SaveChanges()
            foreach ($round in 1..3) {
                Write-OwnLog $name $source 250
                $copy = Compare-OwnLog $file "limita mărită $round"
                Say (Get-Line $copy.Result "${what}: bucata $($copy.Oldest + 1) din $($copy.Chunks)")
                $why = Get-Fault $copy.Result
                if ($why) { Note "${what}, bucata $($copy.Oldest + 1) din $($copy.Chunks): $why" }
            }
        } catch { Say "  ${what}: neverificat: $($_.Exception.Message)" }
    }
    catch { Fault "jurnalul propriu: $($_.Exception.Message)" }
    finally { Remove-OwnLog $name $file }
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
        $why = Get-Fault $r
        if ($why) { Fault "canalul ${channel}: $why" }
        $chunks = [MotorCheck]::Chunks($log)
        if ($chunks -gt $largestChunks -and $chunks -le 1600) {
            if ($largest) { Remove-Item -LiteralPath "$largest.evtx", "$largest.bin" }
            $largest = Join-Path $folder "$number"; $largestChunks = $chunks; $largestName = $channel; $largestRecords = $r.Windows
        } else { Remove-Item -LiteralPath $log, $stream }
        Remove-Item -LiteralPath "$stream.err"
    }
    $strict = $total.Clone()
    Say ('Total: {0} canale, {1:n1} MB, {2} înregistrări ({3} fără XML la Windows): {4} identice la caracter, {5} scrise altfel, {6} diferite, {7} lipsă, {8} în plus; canale necitite: {9}' -f `
        $strict.files, ($strict.bytes / 1MB), $strict.windows, $strict.noxml, $strict.identical, $strict.tree, $strict.different, $strict.missing, $strict.extra, $unread)
    Say ('Timp: motorul {0:n2} s, cititorul Windows cu ToXml {1:n2} s' -f $strict.engineTime, $strict.windowsTime)
    if ($strict.identical + $strict.tree + $strict.different -lt $AtLeast) { Fault "s-au comparat prea puține înregistrări (sub $AtLeast)" }

    if ($largest) {
        # Timpul motorului cuprinde pornirea lui și scrierea rezultatului pe disc.
        $size = (Get-Item -LiteralPath "$largest.evtx").Length / 1MB; $mine = [double]::MaxValue; $theirs = [double]::MaxValue
        foreach ($try in 1..3) {
            $code = Invoke-Engine "$largest.evtx" (Join-Path $folder 'timp.bin')
            if ($code -ne 0) { Fault "canalul ${largestName}, citit din nou: motorul s-a oprit cu codul $code" }
            $mine = [Math]::Min($mine, $script:seconds)
            $theirs = [Math]::Min($theirs, [MotorCheck]::WindowsSeconds("$largest.evtx"))
        }
        Remove-Item -LiteralPath (Join-Path $folder 'timp.bin'), (Join-Path $folder 'timp.bin.err')
        Say ('Cel mai mare jurnal (până la 100 MB): {0}, {1:n1} MB, {2} înregistrări, cel mai bun timp din trei: motorul {3:n3} s ({4:n0} MB/s), cititorul Windows cu ToXml {5:n3} s ({6:n0} MB/s)' -f `
            $largestName, $size, $largestRecords, $mine, ($size / $mine), $theirs, ($size / $theirs))
    }

    # 2. Un jurnal pe care Windows însuși l-a scris peste începutul lui.
    Say ''
    if (([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Test-OwnLog }
    else { Unchecked 'ordinea unui jurnal rotit: scriptul nu își poate face un jurnal propriu fără drepturi de administrator' }

    # 3. Un jurnal tăiat, făcut din cel mai mare export.
    Say ''
    if ($largestChunks -lt 3) { Unchecked 'un jurnal tăiat: niciun export nu are trei bucăți' }
    else {
        $good = [MotorCheck]::Records("$largest.bin")
        $log = Join-Path $folder 'taiat.evtx'; $stream = Join-Path $folder 'taiat.bin'
        # în ultima bucată cu înregistrări: după ea fișierul poate avea loc nefolosit
        $last = ($good | ForEach-Object { [int]$_.Split('@')[1] } | Measure-Object -Maximum).Maximum
        [MotorCheck]::Cut("$largest.evtx", $log, 4096 + ([long]$last + 1) * 65536 - 30000)
        $code = Invoke-Engine $log $stream
        $r = [MotorCheck]::Compare('tăiat', $log, $stream)
        $whole = @($good | Where-Object { $_.Split('@')[1] -ne "$last" }).Count
        $theirs = if ($r.WindowsError) { "Windows se oprește după $($r.Windows), cu o eroare ($($r.WindowsError))" } else { "Windows dă $($r.Windows), fără nicio eroare" }
        if ($code -ne 2 -or $r.Engine -ne $whole -or $r.Codes.Count -eq 0 -or @($r.Codes | Where-Object { $_ -ne 5 }).Count) { Fault "jurnal tăiat în ultima bucată: cod $code, $($r.Engine) înregistrări din $whole întregi, probleme: $($r.Problems -join '; '); $theirs" }
        elseif ($r.Different -or $r.Missing) { Fault "jurnal tăiat în ultima bucată: din ce mai dă Windows, $($r.Different) diferite și $($r.Missing) lipsă la motor; $theirs" }
        else { Say "Jurnal tăiat anume în ultima bucată (rezultat așteptat, nu este o greșeală): motorul dă toate cele $whole înregistrări rămase întregi și numește partea pierdută ($($r.Problems -join '; ')); $theirs" }
    }

    # 4. Copii ale fișierelor pe care serviciul le ține deschise: nu decid rezultatul, arată ce face Windows cu un jurnal neînchis.
    Say ''
    $copies = 0; $equal = 0; $refused = 0; $turned = 0; $list = @()
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $env:SystemRoot 'System32\winevt\Logs') -Filter '*.evtx') {
        try { [MotorCheck]::CopyOpen($file.FullName, $copied) } catch { $refused++; continue }
        try { $copy = Compare-Copied $file.Name } catch { Fault "copia $($file.Name): $($_.Exception.Message)"; continue }
        $r = $copy.Result
        if ($r.Windows -eq 0 -and $r.Engine -eq 0) { continue }
        $copies++
        if ($copy.Oldest) { $turned++ }
        if ($r.Good) { $equal++ }
        else { $list += "  $($file.Name): Windows $($r.Windows) $($r.WindowsError), motorul $($r.Engine); lipsă $($r.Missing), în plus $($r.Extra), diferite $($r.Different); $($r.Problems.Count) probleme $($r.Problems | Select-Object -First 1)" }
    }
    Say "Copii ale fișierelor deschise (informativ): $copies cu înregistrări, din care $turned rotite; $equal la fel în ambele, $refused necopiate"
    $list | Select-Object -First 40 | ForEach-Object { Say $_ }
    if ($equal -lt $copies) { Note "$($copies - $equal) copii ale fișierelor deschise nu sunt citite la fel" }

    # 5. Fiecare fel de diferență, o singură dată.
    foreach ($part in @(@('Diferențe', [MotorCheck]::Differences), @('Doar scrierea diferă (nu contează)', [MotorCheck]::Writing))) {
        Say ''
        Say "$($part[0]): $($part[1].Count) feluri"
        $part[1].Values | Sort-Object Count -Descending | Select-Object -First 60 | ForEach-Object {
            Say "  $($_.Count) x $($_.Kind)   [$($_.File), înregistrarea $($_.Record)]"
            Say "      Windows: $($_.Windows)"
            Say "      motorul: $($_.Engine)"
        }
    }

    # 6. Verificarea însăși: aceeași hotărâre, pe un jurnal al stației, cu câte o greșeală pusă anume în ce a dat motorul.
    Say ''
    if ($largest -and $largestRecords -ge 3) {
        foreach ($fault in $planted) {
            $changed = Join-Path $folder 'gresit.bin'
            [MotorCheck]::Plant("$largest.bin", $changed, $fault.Fault)
            $why = Get-Fault ([MotorCheck]::Compare("pus anume: $($fault.Fault)", "$largest.evtx", $changed))
            if ($why) { Say "Greșeală pusă anume, $($fault.Name): găsită ($why)" } else { Fault "verificarea nu este de încredere: nu a găsit o greșeală pusă anume, $($fault.Name)" }
        }
    } else { Unchecked 'verificarea însăși: niciun export cu trei înregistrări' }
}
finally {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
Say ''
if ($faults.Count) { Say "REZULTAT: greșeli: $($faults.Count)"; $faults | Select-Object -First 30 | ForEach-Object { Say "  $_" } }
elseif ($unchecked.Count) { Say "REZULTAT: nicio diferență în ce s-a comparat, dar o parte NU a fost verificată:"; $unchecked | ForEach-Object { Say "  $_" } }
else { Say "REZULTAT: motorul dă exact ce dă Windows ($($strict.files) canale, $($strict.windows) înregistrări, un jurnal rotit de Windows în trei locuri; canale necitite: $unread)" }
if ($notes.Count) { Say 'Informativ, nu decide rezultatul:'; $notes | Select-Object -First 30 | ForEach-Object { Say "  $_" } }
if ($Report) { [IO.File]::WriteAllLines($Report, $lines, (New-Object Text.UTF8Encoding($true))) }
if ($faults.Count) { exit 1 }
if ($unchecked.Count) { exit 2 }
exit 0
