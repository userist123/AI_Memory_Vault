# Auto-test al logicii instalatorului (eng/install/LogAnalyzer.Installer.psm1). Rulează pe Windows PowerShell 5.1 și PowerShell 7, pe orice
# sistem: acțiunile de Windows (drepturi, registru, scurtătură, semnătură, procese) sunt înlocuite cu unele simulate.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$install = [IO.Path]::Combine([IO.Path]::GetDirectoryName($PSScriptRoot), 'install')
Import-Module ([IO.Path]::Combine($install, 'LogAnalyzer.Installer.psm1')) -Force

$failures = New-Object 'Collections.Generic.List[string]'
$script:passed = 0
function Check([bool] $condition, [string] $name) {
    if ($condition) { Write-Host "PASS $name"; $script:passed++ } else { Write-Host "FAIL $name"; $failures.Add($name) }
}
function Refuses([scriptblock] $action, [string] $pattern, [string] $name) {
    $message = $null
    try { & $action | Out-Null } catch { $message = $_.Exception.Message }
    if ($null -ne $message -and $message -notmatch $pattern) { Write-Host "  mesaj neașteptat: $message" }
    Check ($null -ne $message -and $message -match $pattern) $name
}

$root = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'la-inst-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
[void][IO.Directory]::CreateDirectory($root)
$windows = [Environment]::OSVersion.Platform -eq 'Win32NT'
$links = New-Object 'Collections.Generic.List[string]'
function New-Link([string] $link, [string] $to) {
    $type = if ($windows) { 'Junction' } else { 'SymbolicLink' }
    New-Item -ItemType $type -Path $link -Target $to | Out-Null
    $links.Add($link)
}
function Put([string] $path, [string] $text) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $text)
}
function P([string] $base, [string] $rel) { Join-LaPath $base $rel }
function Bytes([string] $text) { , [Text.Encoding]::UTF8.GetBytes($text) }
function Write-Manifest([string] $dir) {
    $lines = @(Get-LaTreeFiles -Root $dir | Where-Object { $_ -cne 'SHA256SUMS' } | Sort-Object | ForEach-Object { "$(Get-LaFileSha256 -Path (P $dir $_)) *$_" })
    [IO.File]::WriteAllText((P $dir 'SHA256SUMS'), (($lines -join "`n") + "`n"))
}
function New-Package([string] $name, [string] $version, [string] $content, [string] $edition = 'LogAnalyzer.Retea') {
    $dir = P $root $name
    Put (P $dir "$edition.exe") "exe $content"
    Put (P $dir 'e_sqlcipher.dll') "dll $content"
    Put (P $dir 'Categories/a.json') "categorii $content"
    Put (P $dir 'VERSIUNE.txt') "$version`n"
    Write-Manifest $dir
    return $dir
}

# Acțiuni simulate
$script:registry = @{}
$script:failRegister = $false
$script:running = $false
$script:signature = [pscustomobject]@{ Status = 'NotSigned'; Thumbprint = ''; Subject = '' }
$script:insecure = @()
$actions = @{
    GetAcl          = { param($path)
        $aces = @([pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 0x1200a9 })
        foreach ($bad in $script:insecure) { if ($path -like $bad) { $aces += [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 0x2 } } }
        [pscustomobject]@{ Owner = 'S-1-5-32-544'; Aces = $aces } }
    SetOwner        = { param($path) }
    Signature       = { param($exe) $script:signature }
    Running         = { param($target, $edition) $script:running }
    Register        = { param($info) if ($script:failRegister -and $info.Version -eq '2.0') { throw 'registru indisponibil' }; $script:registry[$info.Edition] = $info }
    Unregister      = { param($edition) $script:registry.Remove($edition) }
    GetRegistration = { param($edition) if ($script:registry.ContainsKey($edition)) { $script:registry[$edition] } else { $null } }
}

try {
    # ---- SHA256SUMS: analiza și refuzurile (proba 2) ----
    $h = 'a' * 64
    $ok = @(ConvertFrom-LaHashManifest -Bytes (Bytes "$h *a.txt`n$h *sub/b.dll`n"))
    Check ($ok.Count -eq 2 -and $ok[1].Path -eq 'sub/b.dll') 'manifest valid analizat'
    $hostile = [ordered]@{
        '..' = '../x'; '.. în interior' = 'a/../../x'; 'segment .' = './x'; 'absolută' = '/etc/x'; 'UNC' = '//server/share/x'
        'UNC cu backslash' = '\\server\x'; 'backslash' = 'a\..\x'; 'literă de unitate' = 'C:/Windows/x'; 'flux alternativ' = 'a.txt:ascuns'
        'segment gol' = 'a//b'; 'punct la final' = 'license.lic.'; 'spațiu la final' = 'a /b'; 'nume rezervat' = 'sub/CON.txt'
        'caracter interzis' = 'a*b'; 'manifestul însuși' = 'sha256sums'
    }
    foreach ($k in $hostile.Keys) { Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes "$h *$($hostile[$k])`n") } 'refuzat|listează' "manifest: $k" }
    Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes "$h *a`n$h *a`n") } 'dubl' 'manifest: intrare dublă'
    Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes "$h *a.txt`n$h *A.TXT`n") } 'dubl' 'manifest: diferă doar prin majuscule'
    Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes "$h *a`n$h *a/b`n") } 'folder' 'manifest: fișier și folder cu același nume'
    foreach ($line in "$h  a", "$h a", 'zz *a', "$h *", "$h *a`r", "$h *a`n`n$h *b", '# comentariu', ('a' * 63 + ' *a')) {
        Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes "$line`n") } 'malformat|caracter' "manifest: linie malformată [$($line.Length)]"
    }
    Refuses { ConvertFrom-LaHashManifest -Bytes ([byte[]](0xEF, 0xBB, 0xBF) + (Bytes "$h *a`n")) } 'BOM' 'manifest: BOM UTF-8'
    Refuses { ConvertFrom-LaHashManifest -Bytes ([Text.Encoding]::Unicode.GetPreamble() + [Text.Encoding]::Unicode.GetBytes("$h *a`n")) } 'BOM' 'manifest: UTF-16'
    Refuses { ConvertFrom-LaHashManifest -Bytes ((Bytes "$h *a") + [byte]0xC3 + [byte]0x28) } 'UTF-8' 'manifest: UTF-8 invalid'
    Refuses { ConvertFrom-LaHashManifest -Bytes (New-Object byte[] (3MB)) } 'mare' 'manifest: enorm'
    Refuses { ConvertFrom-LaHashManifest -Bytes (Bytes ((1..5001 | ForEach-Object { "$h *f$_" }) -join "`n")) } 'prea multe' 'manifest: prea multe intrări'
    Refuses { ConvertFrom-LaHashManifest -Bytes (New-Object byte[] 0) } 'gol' 'manifest: gol'

    # ---- căi (probele 3 și 6) ----
    $pf = P $root 'Program Files (x) & co'
    [void][IO.Directory]::CreateDirectory($pf)
    $target = Get-LaTargetPath -ProgramFiles $pf -Edition 'LogAnalyzer.Retea'
    Check (Test-LaExactTarget -Path $target -ProgramFiles $pf) 'ținta exactă acceptată'
    foreach ($bad in $pf, (P $pf 'LogAnalyzer'), (P $pf 'LogAnalyzer/Altceva'), (P $target 'sub'), (P $target '..'), $root, ([IO.Path]::GetPathRoot($root))) {
        Check (-not (Test-LaExactTarget -Path $bad -ProgramFiles $pf)) "țintă refuzată: $($bad.Substring([Math]::Min($bad.Length, $root.Length)))"
    }
    Refuses { Get-LaTargetPath -ProgramFiles $pf -Edition '..' } 'necunoscut' 'ediție necunoscută (..)'
    Refuses { Get-LaTargetPath -ProgramFiles $pf -Edition 'loganalyzer.retea' } 'necunoscut' 'ediție cu alte majuscule'
    Check (Test-LaUnderPath -Child (P $target 'a.exe') -Parent $target) 'sub cale: fiu'
    Check (-not (Test-LaUnderPath -Child "$($target)x" -Parent $target)) 'sub cale: prefix de nume nu este fiu'

    # ---- reguli de decizie ----
    Check (@(Get-LaAclProblems -Name x -OwnerSid 'S-1-5-32-544' -Aces @([pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 0x1200a9 }, [pscustomobject]@{ Sid = 'S-1-3-0'; Rights = 0x10000000 })).Count -eq 0) 'ACL: Users citire și CREATOR OWNER acceptate'
    foreach ($sid in 'S-1-5-32-545', 'S-1-5-11', 'S-1-1-0', 'S-1-5-4') {
        foreach ($rights in 0x2, 0x1301bf, 0x1f01ff, 0x40000000) {
            Check (@(Get-LaAclProblems -Name x -OwnerSid 'S-1-5-18' -Aces @([pscustomobject]@{ Sid = $sid; Rights = $rights })).Count -eq 1) "ACL: $sid scriere $rights refuzată"
        }
    }
    Check (@(Get-LaAclProblems -Name x -OwnerSid 'S-1-5-21-1-2-3-1001' -Aces @()).Count -eq 1) 'ACL: proprietar utilizator refuzat'
    $valid = [pscustomobject]@{ Status = 'Valid'; Thumbprint = ('AB' * 20); Subject = 'CN=x' }
    Check ((Get-LaSignatureVerdict -Signature $script:signature) -match 'nesemnat') 'semnătură: nesemnat raportat'
    Check ((Get-LaSignatureVerdict -Signature $valid -ExpectedThumbprint ('ab ' * 20)) -match 'validă') 'semnătură: amprenta așteptată'
    Refuses { Get-LaSignatureVerdict -Signature $script:signature -ExpectedThumbprint ('AB' * 20) } 'Refuz' 'semnătură: nesemnat cu amprentă cerută'
    Refuses { Get-LaSignatureVerdict -Signature $valid -ExpectedThumbprint ('CD' * 20) } 'alt certificat' 'semnătură: alt certificat'
    Refuses { Get-LaSignatureVerdict -Signature ([pscustomobject]@{ Status = 'HashMismatch'; Thumbprint = ''; Subject = '' }) } 'Refuz' 'semnătură: HashMismatch'
    Refuses { Get-LaSignatureVerdict -Signature $valid -ExpectedThumbprint 'ab' } '40' 'semnătură: amprentă scurtă'
    Check (Test-LaRunningFromTarget -Processes @([pscustomobject]@{ Name = 'x'; Path = (P $target 'x.exe') }) -Target $target -Edition 'LogAnalyzer.Retea') 'proces din folder detectat'
    Check (Test-LaRunningFromTarget -Processes @([pscustomobject]@{ Name = 'LogAnalyzer.Retea'; Path = $null }) -Target $target -Edition 'LogAnalyzer.Retea') 'proces fără cale: fail-closed'
    Check (-not (Test-LaRunningFromTarget -Processes @([pscustomobject]@{ Name = 'LogAnalyzer.Retea'; Path = (P $root 'alt/LogAnalyzer.Retea.exe') }) -Target $target -Edition 'LogAnalyzer.Retea')) 'proces din alt folder ignorat'

    # ---- ghilimele (probele 5 și 6) ----
    Check ((ConvertTo-LaArgument 'C:\Program Files\a & b %x%') -ceq '"C:\Program Files\a & b %x%"') 'argument cu spațiu, & și %'
    Check ((ConvertTo-LaArgument 'C:\dir\') -ceq '"C:\dir\\"') 'backslash final dublat'
    Refuses { ConvertTo-LaArgument 'a" -Command calc "' } 'refuzat' 'ghilimele refuzate'
    $u = Get-LaUninstallString -PowerShellPath 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' -Target $target -Edition 'LogAnalyzer.Retea'
    Check ($u.StartsWith('"C:\Windows\') -and $u.Contains('-File "' + (P $target 'Uninstall-LogAnalyzer.ps1') + '"')) 'UninstallString cu ghilimele'

    # ---- pachet (probele 1 și 8) ----
    $v1 = New-Package 'pachet v1 & co' '1.0' 'v1'
    $info = Test-LaPackage -Source $v1
    Check ($info.Edition -eq 'LogAnalyzer.Retea' -and $info.Version -eq '1.0' -and $info.Entries.Count -eq 4) 'pachet valid'
    function Tampered([string] $name, [scriptblock] $change, [string] $pattern) {
        $dir = New-Package ('t-' + [guid]::NewGuid().ToString('N').Substring(0, 6)) '1.0' 'v1'
        & $change $dir
        Refuses { Test-LaPackage -Source $dir } $pattern $name
    }
    Tampered 'pachet: exe modificat' { param($d) Put (P $d 'LogAnalyzer.Retea.exe') 'rău' } 'diferit'
    Tampered 'pachet: DLL adăugat' { param($d) Put (P $d 'version.dll') 'x' } 'nu este în SHA256SUMS'
    Tampered 'pachet: fișier ascuns adăugat' { param($d) Put (P $d '.ascuns/x.dll') 'x' } 'nu este în SHA256SUMS'
    Tampered 'pachet: fișier lipsă' { param($d) [IO.File]::Delete((P $d 'e_sqlcipher.dll')) } 'lipsește'
    Tampered 'pachet: cale listată devenită folder' { param($d) [IO.File]::Delete((P $d 'e_sqlcipher.dll')); Put (P $d 'e_sqlcipher.dll/x') 'x' } 'lipsește|nu este'
    Tampered 'pachet: license.lic nelistat' { param($d) Put (P $d 'license.lic') 'x' } 'license'
    Tampered 'pachet: license.lic listat' { param($d) Put (P $d 'license.lic') 'x'; Write-Manifest $d } 'license'
    Tampered 'pachet: fără SHA256SUMS' { param($d) [IO.File]::Delete((P $d 'SHA256SUMS')) } 'lipsește SHA256SUMS'
    Tampered 'pachet: fără executabil de ediție' { param($d) [IO.File]::Delete((P $d 'LogAnalyzer.Retea.exe')); Write-Manifest $d } 'ediție'
    Tampered 'pachet: fără VERSIUNE.txt' { param($d) [IO.File]::Delete((P $d 'VERSIUNE.txt')); Write-Manifest $d } 'VERSIUNE'
    $outside = P $root 'outside'; Put (P $outside 'evil.dll') 'x'
    Tampered 'pachet: joncțiune înăuntru' { param($d) New-Link (P $d 'legatura') $outside } 'reparse'

    # ---- planul (instalare / actualizare / dezinstalare) ----
    function F($path, $hash) { [pscustomobject]@{ Path = $path; Hash = $hash } }
    $new = @((F 'app.exe' '2'), (F 'c/a.json' '2'), (F 'same.txt' 's'))
    $old = @((F 'app.exe' '1'), (F 'c/a.json' '1'), (F 'same.txt' 's'), (F 'gone.dll' 'g'))
    $existing = @((F 'app.exe' '1'), (F 'c/a.json' 'MODIFICAT'), (F 'same.txt' 's'), (F 'gone.dll' 'g'), (F 'license.lic' 'L'), (F 'LogAnalyzer.db' 'D'), (F 'planted.dll' 'P'), (F 'SHA256SUMS' 'm'))
    $plan = Get-LaUpgradePlan -NewEntries $new -OldEntries $old -Existing $existing
    Check ((@($plan.Carry | ForEach-Object { $_.Path }) -join ',') -eq 'license.lic,LogAnalyzer.db') 'plan actualizare: se reiau licența și datele'
    Check ((@($plan.Preserve | ForEach-Object { $_.Path }) -join ',') -eq 'c/a.json,planted.dll') 'plan actualizare: modificatele și codul străin se păstrează deoparte'
    $keep = @(Get-LaUninstallPlan -OldEntries $old -Existing $existing | ForEach-Object { $_.Path })
    Check (($keep -join ',') -eq 'c/a.json,license.lic,LogAnalyzer.db,planted.dll') 'plan dezinstalare: păstrează ce nu e din pachet'

    # ---- instalare, actualizare, dezinstalare cap-coadă (probele 3, 4, 7, 8) ----
    $data = P $root 'data/cazuri/proba.txt'; Put $data 'probă'
    $r = Invoke-LaInstall -Source $v1 -ProgramFiles $pf -Actions $actions -PlanOnly
    Check ($r.Mode -eq 'install' -and -not [IO.Directory]::Exists((P $pf 'LogAnalyzer'))) 'WhatIf la instalare nu scrie nimic'
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $pf -Actions $actions -ExpectedThumbprint ('AB' * 20) } 'semnătură' 'prima instalare, nesemnată cu amprentă cerută: refuzată'
    Check (-not [IO.Directory]::Exists((P $pf 'LogAnalyzer'))) 'prima instalare refuzată nu lasă niciun folder'
    $r = Invoke-LaInstall -Source $v1 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'install' -and [IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v1') 'instalare'
    Check ([IO.File]::Exists((P $target 'SHA256SUMS')) -and $script:registry['LogAnalyzer.Retea'].Version -eq '1.0') 'instalare: manifest și înregistrare'
    Put (P $target 'license.lic') 'LICENTA-TEST'
    Put (P $target 'AuditLogs/audit.log') 'jurnal'
    $v2 = New-Package 'pachet v2' '2.0' 'v2'

    function Hidden { [IO.Directory]::GetDirectories((P $pf 'LogAnalyzer')) | Where-Object { [IO.Path]::GetFileName($_).StartsWith('.') } }
    function State { @(Get-LaTreeFiles -Root $target | Sort-Object | ForEach-Object { "$_=$(Get-LaFileSha256 -Path (P $target $_))" }) -join ';' }
    $before = State
    function Unchanged([string] $name) {
        $leftovers = @(Hidden)
        Check ((State) -ceq $before -and $leftovers.Count -eq 0 -and $script:registry['LogAnalyzer.Retea'].Version -eq '1.0') "$name - versiunea veche intactă"
    }
    $script:running = $true
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } 'rulează' 'actualizare refuzată cât aplicația rulează'
    Refuses { Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions } 'rulează' 'dezinstalare refuzată cât aplicația rulează'
    $script:running = $false
    Unchanged 'aplicație pornită'
    $script:failRegister = $true
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } 'anterioară' 'eșec după înlocuire: revenire'
    $script:failRegister = $false
    Unchanged 'eșec la înregistrare'
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions -ExpectedThumbprint ('AB' * 20) } 'semnătură' 'actualizare nesemnată cu amprentă cerută'
    Unchanged 'semnătură lipsă'
    # copia la destinație diferă de ce s-a verificat (sursa schimbată între verificare și copiere)
    $script:swap = P $v2 'e_sqlcipher.dll'
    $toctou = $actions.Clone()
    $toctou.Running = { param($t, $e) Put $script:swap 'schimbat'; $false }
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $toctou } 'diferă' 'TOCTOU: re-hash la destinație'
    Unchanged 'TOCTOU'
    Put $script:swap 'dll v2'
    # fișier ținut deschis în instalarea veche
    $held = [IO.File]::Open((P $target 'AuditLogs/audit.log'), 'Open', 'Read', 'None')
    try { Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } '.' 'actualizare cu fișier blocat: refuzată' }
    finally { $held.Dispose() }
    Unchanged 'fișier blocat'
    # eșec în timpul pregătirii copiei (ca un disc plin)
    $broken = $actions.Clone()
    $broken.SetOwner = { param($path) throw 'disc plin' }
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $broken } 'disc plin' 'eșec în timpul copierii: refuzat'
    Unchanged 'eșec la copiere'
    $script:insecure = @("*LogAnalyzer.Retea*")
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } 'nesigure' 'țintă cu drept de scriere pentru Users'
    $script:insecure = @()
    Unchanged 'ACL permisiv'
    New-Link (P $target 'spre-afara') $outside
    Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } 'reparse' 'actualizare: joncțiune în țintă'
    Refuses { Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions } 'reparse' 'dezinstalare: joncțiune în țintă'
    [IO.Directory]::Delete((P $target 'spre-afara'))
    Check ([IO.File]::Exists((P $outside 'evil.dll'))) 'joncțiunea nu a fost urmată'

    Put (P $target 'Categories/a.json') 'categorii modificate de operator'
    $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v2' -and $script:registry['LogAnalyzer.Retea'].Version -eq '2.0') 'actualizare'
    Check ([IO.File]::ReadAllText((P $target 'license.lic')) -eq 'LICENTA-TEST') 'actualizare: license.lic păstrat'
    Check ([IO.File]::ReadAllText((P $target 'AuditLogs/audit.log')) -eq 'jurnal') 'actualizare: fișierele aplicației păstrate'
    Check ($r.PreservedIn -and [IO.File]::ReadAllText((P $r.PreservedIn 'Categories/a.json')) -match 'operator') 'actualizare: fișierul modificat copiat în _Pastrate'
    Check (@(Hidden).Count -eq 0) 'actualizare: fără foldere temporare rămase'

    # înlocuire întreruptă: ținta lipsește, versiunea veche este în .old-*
    [IO.Directory]::Move($target, (P $pf 'LogAnalyzer/.old-LogAnalyzer.Retea-abcd1234'))
    $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText((P $target 'license.lic')) -eq 'LICENTA-TEST') 'instalare întreruptă recuperată, licența păstrată'

    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions -PlanOnly
    Check ([IO.Directory]::Exists($target) -and @($r.Preserve) -contains 'license.lic') 'WhatIf la dezinstalare nu șterge'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions
    Check (-not [IO.Directory]::Exists($target) -and -not $script:registry.ContainsKey('LogAnalyzer.Retea')) 'dezinstalare: program și înregistrare eliminate'
    Check ([IO.File]::ReadAllText((P $r.PreservedIn 'license.lic')) -eq 'LICENTA-TEST' -and [IO.File]::Exists((P $r.PreservedIn 'AuditLogs/audit.log'))) 'dezinstalare: licența și jurnalul păstrate'
    Check ([IO.File]::ReadAllText($data) -eq 'probă') 'dezinstalare: datele din afara programului neatinse'

    # folderul LogAnalyzer care este o joncțiune (proba 3)
    $pf2 = P $root 'pf2'; [void][IO.Directory]::CreateDirectory($pf2)
    $elsewhere = P $root 'elsewhere'; [void][IO.Directory]::CreateDirectory($elsewhere)
    New-Link (P $pf2 'LogAnalyzer') $elsewhere
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $pf2 -Actions $actions } 'reparse' 'instalare: folder părinte redirecționat'
    Check (@([IO.Directory]::GetFileSystemEntries($elsewhere)).Count -eq 0) 'nimic scris prin joncțiune'

    # ---- scripturile (proba 5 și PowerShell 5.1) ----
    foreach ($script in 'Install-LogAnalyzer.ps1', 'Uninstall-LogAnalyzer.ps1', 'LogAnalyzer.Installer.psm1') {
        $path = P $install $script
        $bytes = [IO.File]::ReadAllBytes($path)
        Check ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) "$script are BOM (diacritice corecte pe 5.1)"
        $errors = $null
        [void][Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$errors)
        Check (@($errors).Count -eq 0) "$script se analizează"
        $code = [IO.File]::ReadAllText($path)
        Check ($code -notmatch 'Invoke-Expression|\biex\b|Invoke-WebRequest|Invoke-RestMethod|Net\.WebClient|HttpClient|DownloadFile|Start-BitsTransfer') "$script fără rețea și fără Invoke-Expression"
        Check ($code -match 'Set-StrictMode -Version Latest') "$script are StrictMode"
    }
    foreach ($cmd in 'Instaleaza.cmd', 'Dezinstaleaza.cmd') {
        $text = [IO.File]::ReadAllText((P $install $cmd))
        Check ($text.Contains('"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile') -and $text.Contains('-File "%LA_DIR%') -and $text.Contains('set "LA_DIR=%~dp0"')) "$cmd : cale completă, -NoProfile, ghilimele"
    }
} finally {
    foreach ($link in $links) { try { if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) } } catch { Write-Host "legătură rămasă: $link" } }
    [IO.Directory]::Delete($root, $true)
}

Write-Host "`n$($script:passed) trecute, $($failures.Count) eșuate"
if ($failures.Count -gt 0) { exit 1 }
exit 0
