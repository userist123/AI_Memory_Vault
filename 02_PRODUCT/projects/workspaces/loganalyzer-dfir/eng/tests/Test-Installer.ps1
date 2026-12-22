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
function Set-BusySeconds([int] $seconds) { & (Get-Module LogAnalyzer.Installer) { param($s) $script:BusySeconds = $s } $seconds }
Set-BusySeconds 1
# Ca un antivirus: ține fișierul deschis pentru citire un timp, din alt fir de execuție.
function Hold([string] $path, [int] $milliseconds) {
    $shell = [PowerShell]::Create()
    $open = New-Object Threading.ManualResetEvent $false
    [void]$shell.AddScript({ param($file, $time, $signal)
        $stream = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite')
        try { [void]$signal.Set(); [Threading.Thread]::Sleep($time) } finally { $stream.Dispose() } }).AddArgument($path).AddArgument($milliseconds).AddArgument($open)
    $run = $shell.BeginInvoke()
    if (-not $open.WaitOne(10000)) { throw "Fișierul nu a putut fi deschis: $path" }
    return [pscustomobject]@{ Shell = $shell; Run = $run }
}
function Release($hold) { [void]$hold.Shell.EndInvoke($hold.Run); $hold.Shell.Dispose() }
function Write-Manifest([string] $dir) {
    $lines = @(Get-LaTreeFiles -Root $dir | Where-Object { $_ -cne 'SHA256SUMS' -and $_ -cne 'SHA256SUMS.p7s' } | Sort-Object | ForEach-Object { "$(Get-LaFileSha256 -Path (P $dir $_)) *$_" })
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
$script:selfTest = 'pass'
$script:probe = $null
$script:testKeys = @()
$script:createdData = @()
$actions = @{
    GetAcl          = { param($path)
        $aces = @([pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 0x1200a9 })
        foreach ($bad in $script:insecure) { if ($path -like $bad) { $aces += [pscustomobject]@{ Sid = 'S-1-5-32-545'; Rights = 0x2 } } }
        [pscustomobject]@{ Owner = 'S-1-5-32-544'; Aces = $aces } }
    SetOwner        = { param($path) }
    CreateDataRoot  = { param($path) $script:createdData += @($path); [void][IO.Directory]::CreateDirectory($path) }
    Signature       = { param($exe) $script:signature }
    SelfTest        = { param($exe, $report, $seconds)
        $script:probe = [pscustomobject]@{ Exe = $exe; Report = $report; Seconds = $seconds; Content = [IO.File]::ReadAllText($exe) }
        Put (P ([IO.Path]::GetDirectoryName($exe)) 'startup_debug_selftest.log') 'timpi'
        switch ($script:selfTest) {
            'fail'    { Put $report "LogAnalyzer self-test report`nOK   pdf 1`nFAIL sqlcipher DllNotFoundException`nSELF-TEST FAILED`n"; return [pscustomobject]@{ ExitCode = 1; TimedOut = $false } }
            'timeout' { return [pscustomobject]@{ ExitCode = -1; TimedOut = $true } }
            'blocked' { throw 'blocat de politica stației' }
            'silent'  { return [pscustomobject]@{ ExitCode = 0; TimedOut = $false } }
            'tamper'  { Put (P ([IO.Path]::GetDirectoryName($exe)) 'e_sqlcipher.dll') 'schimbat de probă' }
            'note'    { Put $report "LogAnalyzer self-test report`nOK   pdf 1`nNOTE motor motorul rapid nu poate fi folosit pe această stație: blocat (12 ms)`nSELF-TEST PASSED`n"; return [pscustomobject]@{ ExitCode = 0; TimedOut = $false } }
            'extra'   { Put (P ([IO.Path]::GetDirectoryName($exe)) 'nou.dll') 'x' }
        }
        Put $report "LogAnalyzer self-test report`nOK   pdf 1`nSELF-TEST PASSED`n"
        [pscustomobject]@{ ExitCode = 0; TimedOut = $false } }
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

    # ---- semnătura manifestului (SHA256SUMS.p7s) ----
    if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Security }
    function New-TestCertificate([string] $name, [string] $usage = '1.3.6.1.5.5.7.3.3') {
        # Pe Windows PowerShell 5.1 SignedCms cere o cheie dintr-un furnizor CSP care știe SHA-256 (tip 24).
        if ($PSVersionTable.PSEdition -eq 'Desktop') {
            $parameters = New-Object Security.Cryptography.CspParameters 24
            $parameters.KeyContainerName = 'la-test-' + [guid]::NewGuid().ToString('N')
            $key = New-Object Security.Cryptography.RSACryptoServiceProvider (2048, $parameters)
        } else { $key = [Security.Cryptography.RSA]::Create(2048) }
        $request = New-Object Security.Cryptography.X509Certificates.CertificateRequest ("CN=$name", $key, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $oids = New-Object Security.Cryptography.OidCollection
        [void]$oids.Add((New-Object Security.Cryptography.Oid $usage))
        $request.CertificateExtensions.Add((New-Object Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension ($oids, $false)))
        if ($PSVersionTable.PSEdition -eq 'Desktop') { $script:testKeys += $key }
        return $request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-1), [DateTimeOffset]::UtcNow.AddDays(30))
    }
    function New-Cms([byte[]] $data, $certificates, [bool] $detached = $true, $include = 'EndCertOnly') {
        $info = New-Object Security.Cryptography.Pkcs.ContentInfo (, $data)
        $cms = New-Object Security.Cryptography.Pkcs.SignedCms ($info, $detached)
        foreach ($certificate in @($certificates)) {
            $signer = New-Object Security.Cryptography.Pkcs.CmsSigner $certificate
            $signer.DigestAlgorithm = New-Object Security.Cryptography.Oid '2.16.840.1.101.3.4.2.1'
            $signer.IncludeOption = [Security.Cryptography.X509Certificates.X509IncludeOption]$include
            $cms.ComputeSignature($signer)
        }
        return , $cms.Encode()
    }
    $publisher = New-TestCertificate 'Furnizor de test'
    $other = New-TestCertificate 'Altcineva'
    $manifestBytes = [IO.File]::ReadAllBytes((P $v1 'SHA256SUMS'))
    $good = New-Cms $manifestBytes $publisher
    Check ((Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes $good).Thumbprint -eq $publisher.Thumbprint) 'p7s: semnătură detașată acceptată'
    Refuses { Get-LaManifestSigner -ManifestBytes (Bytes 'alt manifest') -SignatureBytes $good } 'nu corespunde' 'p7s: din alt pachet'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (Bytes 'gunoi') } 'CMS' 'p7s: gunoi'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (New-Object byte[] (300KB)) } 'mare' 'p7s: enorm'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (New-Cms $manifestBytes @($publisher, $other)) } 'exact un semnatar' 'p7s: doi semnatari'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (New-Cms $manifestBytes $publisher $true 'None') } 'certificatul' 'p7s: fără certificat'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (New-Cms (Bytes 'alt conținut') $publisher $false) } 'detașată' 'p7s: cu alt conținut atașat'
    Refuses { Get-LaManifestSigner -ManifestBytes $manifestBytes -SignatureBytes (New-Cms $manifestBytes $publisher $false) } 'detașată' 'p7s: atașată, chiar cu același conținut'

    function New-SignedPackage([string] $name, [string] $version, $certificate) {
        $dir = New-Package $name $version $name
        [IO.File]::WriteAllBytes((P $dir 'SHA256SUMS.p7s'), (New-Cms ([IO.File]::ReadAllBytes((P $dir 'SHA256SUMS'))) $certificate))
        return $dir
    }
    $signed = New-SignedPackage 'semnat' '1.0' $publisher
    Check ($null -ne (Test-LaPackage -Source $signed).SignatureBytes) 'pachet: SHA256SUMS.p7s permis fără a fi listat'
    $script:signature = [pscustomobject]@{ Status = 'UnknownError'; Thumbprint = $publisher.Thumbprint; Subject = 'CN=Furnizor de test'; StatusMessage = 'rădăcină necunoscută' }
    $verdict = Get-LaSignatureVerdict -Signature $script:signature -ExpectedThumbprint $publisher.Thumbprint
    Check ($verdict -match 'Windows nu a putut confirma lanțul certificatului \(lipsă, expirat sau revocat\)' -and $verdict -match 'Răspunsul Windows: rădăcină necunoscută' -and $verdict -notmatch 'validă|invalid') 'semnătură: lanț neconfirmat spus corect, cu mesajul Windows'
    Refuses { Get-LaSignatureVerdict -Signature ([pscustomobject]@{ Status = 'NotTrusted'; Thumbprint = $publisher.Thumbprint; Subject = 'x' }) -ExpectedThumbprint $publisher.Thumbprint } 'Refuz' 'semnătură: certificat respins de Windows'
    $pfS = P $root 'pf semnat'; [void][IO.Directory]::CreateDirectory($pfS)
    $signedTarget = Get-LaTargetPath -ProgramFiles $pfS -Edition 'LogAnalyzer.Retea'
    Refuses { Invoke-LaInstall -Source $signed -ProgramFiles $pfS -Actions $actions -ExpectedThumbprint $other.Thumbprint } 'SHA256SUMS.p7s este semnat cu alt certificat' 'instalare: p7s cu alt certificat'
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $pfS -Actions $actions -ExpectedThumbprint $publisher.Thumbprint } 'lipsește SHA256SUMS.p7s' 'instalare: amprentă cerută fără p7s'
    $script:signature = [pscustomobject]@{ Status = 'UnknownError'; Thumbprint = $other.Thumbprint; Subject = 'CN=Altcineva' }
    Refuses { Invoke-LaInstall -Source $signed -ProgramFiles $pfS -Actions $actions -ExpectedThumbprint $publisher.Thumbprint } 'alt certificat' 'instalare: executabil semnat de altcineva decât p7s'
    $bad = New-SignedPackage 'semnat modificat' '1.0' $publisher
    Put (P $bad 'e_sqlcipher.dll') 'rescris'; Write-Manifest $bad
    Refuses { Invoke-LaInstall -Source $bad -ProgramFiles $pfS -Actions $actions } 'nu corespunde' 'instalare: SHA256SUMS rescris, p7s vechi (și fără amprentă cerută)'
    Check (-not [IO.Directory]::Exists((P $pfS 'LogAnalyzer'))) 'refuzurile de semnătură nu lasă niciun folder'
    $script:signature = [pscustomobject]@{ Status = 'UnknownError'; Thumbprint = $publisher.Thumbprint; Subject = 'CN=Furnizor de test' }
    $out = (Invoke-LaInstall -Source $signed -ProgramFiles $pfS -Actions $actions -ExpectedThumbprint $publisher.Thumbprint 6>&1 | Out-String -Width 1000)
    Check ($out -match 'Pachet autentic' -and $out -match 'Furnizor de test' -and [IO.File]::Exists((P $signedTarget 'SHA256SUMS.p7s'))) 'instalare semnată: spune semnatarul, p7s instalat'
    $script:signature = [pscustomobject]@{ Status = 'NotSigned'; Thumbprint = ''; Subject = '' }
    $out = (Invoke-LaInstall -Source $signed -ProgramFiles $pfS -Actions $actions 6>&1 | Out-String -Width 1000)
    Check ($out -match $publisher.Thumbprint -and $out -match 'pe altă cale' -and $out -notmatch 'Pachet autentic') 'fără amprentă cerută: semnatarul este arătat, fără verdict'
    $r = Invoke-LaInstall -Source $v1 -ProgramFiles $pfS -Actions $actions
    Check (-not [IO.File]::Exists((P $signedTarget 'SHA256SUMS.p7s')) -and @($r.Carry) -notcontains 'SHA256SUMS.p7s') 'actualizare nesemnată: p7s vechi nu se reia'
    [void](Invoke-LaInstall -Source $signed -ProgramFiles $pfS -Actions $actions)
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfS -Actions $actions
    Check (@($r.Preserve) -notcontains 'SHA256SUMS.p7s') 'dezinstalare: p7s nu este păstrat ca fișier al operatorului'

    # ---- eng/New-PackageSignature.ps1 (numai PowerShell 7) ----
    if ($PSVersionTable.PSEdition -eq 'Core') {
        $tool = [IO.Path]::Combine([IO.Path]::GetDirectoryName($PSScriptRoot), 'New-PackageSignature.ps1')
        $pkg = New-Package 'de semnat' '1.0' 'sig'
        & $tool -PackageDirectory $pkg -Certificate $publisher 6>$null
        $info = Test-LaPackage -Source $pkg
        Check ((Get-LaManifestSigner -ManifestBytes $info.ManifestBytes -SignatureBytes $info.SignatureBytes).Thumbprint -eq $publisher.Thumbprint) 'New-PackageSignature: semnătură verificată de instalator'
        Refuses { & $tool -PackageDirectory $pkg -Certificate $publisher } 'există deja' 'New-PackageSignature: nu suprascrie'
        Refuses { & $tool -PackageDirectory (New-Package 'fără eku' '1.0' 'e') -Certificate (New-TestCertificate 'TLS' '1.3.6.1.5.5.7.3.1') } 'code signing' 'New-PackageSignature: fără utilizarea code signing'
        Refuses { & $tool -PackageDirectory $root -Certificate $publisher } 'Lipsește SHA256SUMS' 'New-PackageSignature: fără manifest'
        $unstamped = New-Package 'marcă refuzată' '1.0' 'm'
        Refuses { & $tool -PackageDirectory $unstamped -Certificate $publisher -TimestampUrl 'http://tsa.invalid' -TimestampTransport { param($q) [byte[]](1, 2, 3) } } '.' 'New-PackageSignature: răspuns de marcă temporală greșit'
        Check (-not [IO.File]::Exists((P $unstamped 'SHA256SUMS.p7s'))) 'New-PackageSignature: la eșec nu scrie p7s'
        # Numai în afara Windows: openssl de pe un Windows oarecare nu are mereu configurația lui; în CI marca reală o cere semnarea.
        $openssl = Get-Command openssl -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($openssl -and -not $windows) {
            # Un serviciu de marcă temporală local, cu openssl: răspunsul real este verificat de New-PackageSignature.
            $tsa = P $root 'tsa'; [void][IO.Directory]::CreateDirectory($tsa)
            & $openssl.Source req -x509 -newkey rsa:2048 -nodes -keyout (P $tsa 'k.pem') -out (P $tsa 'c.pem') -days 2 -subj '/CN=TSA' -addext 'extendedKeyUsage=critical,timeStamping' 2>$null | Out-Null
            Put (P $tsa 'ts.cnf') "[tsa]`ndefault_tsa=t`n[t]`nserial=$(P $tsa 'serial')`nsigner_cert=$(P $tsa 'c.pem')`nsigner_key=$(P $tsa 'k.pem')`nsigner_digest=sha256`ndefault_policy=1.2.3.4`ndigests=sha256`n"
            Put (P $tsa 'serial') "01`n"
            $transport = { param($query)
                [IO.File]::WriteAllBytes((P $tsa 'q.tsq'), $query)
                & $openssl.Source ts -reply -config (P $tsa 'ts.cnf') -queryfile (P $tsa 'q.tsq') -out (P $tsa 'r.tsr') 2>$null | Out-Null
                , [IO.File]::ReadAllBytes((P $tsa 'r.tsr')) }
            $stamped = New-Package 'cu marcă' '1.0' 't'
            & $tool -PackageDirectory $stamped -Certificate $publisher -TimestampUrl 'http://tsa.invalid' -TimestampTransport $transport 6>$null
            $cms = New-Object Security.Cryptography.Pkcs.SignedCms
            $cms.Decode([IO.File]::ReadAllBytes((P $stamped 'SHA256SUMS.p7s')))
            Check (@($cms.SignerInfos[0].UnsignedAttributes | Where-Object { $_.Oid.Value -eq '1.2.840.113549.1.9.16.2.14' }).Count -eq 1) 'New-PackageSignature: marca temporală RFC 3161 atașată'
            $info = Test-LaPackage -Source $stamped
            Check ((Get-LaManifestSigner -ManifestBytes $info.ManifestBytes -SignatureBytes $info.SignatureBytes).Thumbprint -eq $publisher.Thumbprint) 'New-PackageSignature: semnătura cu marcă se verifică'
        }
    }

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
    Put (P $target 'startup_debug_selftest.log') 'timpii unei probe rulate de operator în folderul instalat'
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
    # fișierul abia probat rămâne deschis câteva secunde (antivirus): instalarea și dezinstalarea așteaptă, nu eșuează
    $pfHeld = P $root 'pf ținut'; [void][IO.Directory]::CreateDirectory($pfHeld)
    $heldExe = P $pfHeld 'LogAnalyzer/LogAnalyzer.Retea/LogAnalyzer.Retea.exe'
    $scanned = $actions.Clone()
    $scanned.SelfTest = { param($exe, $report, $seconds) $script:hold = Hold $exe 2500; & $actions.SelfTest $exe $report $seconds }
    $registered = $script:registry['LogAnalyzer.Retea']   # registrul simulat este comun cu instalarea de mai sus
    Set-BusySeconds 30
    try {
        $r = Invoke-LaInstall -Source $v1 -ProgramFiles $pfHeld -Actions $scanned
        Release $script:hold
        Check ($r.Mode -eq 'install' -and [IO.File]::ReadAllText($heldExe) -eq 'exe v1') 'fișier ținut deschis după probă: prima instalare așteaptă și reușește'
        $script:hold = Hold $heldExe 2500
        $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pfHeld -Actions $actions
        Release $script:hold
        Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText($heldExe) -eq 'exe v2') 'fișier ținut deschis în versiunea veche: actualizarea așteaptă și reușește'
        $script:hold = Hold $heldExe 2500
        [void](Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfHeld -Actions $actions)
        Release $script:hold
        Check (-not [IO.Directory]::Exists((P $pfHeld 'LogAnalyzer/LogAnalyzer.Retea'))) 'fișier ținut deschis: dezinstalarea așteaptă și reușește'
    } finally { Set-BusySeconds 1; $script:registry['LogAnalyzer.Retea'] = $registered }
    if ($windows) {
        # Ținut mai mult decât limita: refuz, iar versiunea instalată rămâne.
        $script:hold = Hold (P $target 'LogAnalyzer.Retea.exe') 6000
        try { Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } 'nu poate fi mutată' 'fișier ținut deschis peste limită: refuzat' }
        finally { Release $script:hold }
        Unchanged 'fișier ținut deschis peste limită'
    }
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

    # ---- proba versiunii noi înainte de înlocuire ----
    Put (P $target 'Categories/a.json') 'categorii modificate de operator'
    $before = State
    $kept = P $pf 'LogAnalyzer/_Pastrate'
    foreach ($case in @(@('fail', 'nu trece proba.*codul 1'), @('timeout', '5 minute'), @('blocked', 'blocat de politica'), @('silent', 'raport'), @('tamper', 'diferă'), @('extra', 'exact fișierele'))) {
        $script:selfTest = $case[0]
        Refuses { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } $case[1] "proba $($case[0]): refuzată"
        Unchanged "proba $($case[0])"
    }
    Check (-not [IO.Directory]::Exists($kept)) 'probă eșuată: nimic copiat în _Pastrate'
    $script:selfTest = 'fail'
    $out = (& { try { Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions } catch { } } 6>&1 | Out-String -Width 1000)
    Check ($out -match 'FAIL sqlcipher DllNotFoundException') 'proba eșuată: liniile eșuate sunt afișate'
    $empty = P $root 'pf gol'; [void][IO.Directory]::CreateDirectory($empty)
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $empty -Actions $actions } 'nu trece proba' 'prima instalare cu proba eșuată: refuzată'
    Check (-not [IO.Directory]::Exists((P $empty 'LogAnalyzer'))) 'prima instalare cu proba eșuată: nimic instalat'
    $out = (Invoke-LaInstall -Source $v1 -ProgramFiles $empty -Actions $actions -SkipSelfTest 6>&1 | Out-String -Width 1000)
    Check ($out -match 'ATENȚIE.*-SkipSelfTest' -and [IO.File]::Exists((P $empty 'LogAnalyzer/LogAnalyzer.Retea/LogAnalyzer.Retea.exe'))) '-SkipSelfTest: instalează și avertizează'
    $script:selfTest = 'pass'
    $script:registry['LogAnalyzer.Retea'] = [pscustomobject]@{ Edition = 'LogAnalyzer.Retea'; Version = '1.0' }

    $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v2' -and $script:registry['LogAnalyzer.Retea'].Version -eq '2.0') 'actualizare'
    Check ([IO.File]::ReadAllText((P $target 'license.lic')) -eq 'LICENTA-TEST') 'actualizare: license.lic păstrat'
    Check ([IO.File]::ReadAllText((P $target 'AuditLogs/audit.log')) -eq 'jurnal') 'actualizare: fișierele aplicației păstrate'
    Check ($r.PreservedIn -and [IO.File]::ReadAllText((P $r.PreservedIn 'Categories/a.json')) -match 'operator') 'actualizare: fișierul modificat copiat în _Pastrate'
    Check (@(Hidden).Count -eq 0) 'actualizare: fără foldere temporare rămase'
    Check ($script:probe.Exe -match '\.staging-' -and $script:probe.Content -eq 'exe v2' -and $script:probe.Seconds -eq 300) 'proba rulează copia pregătită, cu limită de 5 minute'
    Check (@(Get-LaTreeFiles -Root $target | Where-Object { $_ -match 'autotest|selftest' }).Count -eq 0) 'ce scrie proba nu ajunge în instalare'

    # înlocuire întreruptă: ținta lipsește, versiunea veche este în .old-*
    [IO.Directory]::Move($target, (P $pf 'LogAnalyzer/.old-LogAnalyzer.Retea-abcd1234'))
    $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText((P $target 'license.lic')) -eq 'LICENTA-TEST') 'instalare întreruptă recuperată, licența păstrată'

    # ---- resturi .old-* ----
    $appRoot = P $pf 'LogAnalyzer'
    $stale = P $appRoot '.old-LogAnalyzer.Retea-11112222'; Put (P $stale 'LogAnalyzer.Retea.exe') 'exe vechi'
    [void](Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions)
    Check (-not [IO.Directory]::Exists($stale) -and -not [IO.File]::Exists("$stale.done") -and [IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v2') 'rest .old cu aplicația instalată: șters'
    Put (P $stale 'LogAnalyzer.Retea.exe') 'exe vechi'
    $script:insecure = @('*.old-*')
    $out = (Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions 6>&1 | Out-String -Width 1000)
    $script:insecure = @()
    Check ($out -match 'nu a putut fi șters' -and [IO.Directory]::Exists($stale) -and [IO.File]::Exists("$stale.done")) 'rest .old cu drepturi nesigure: păstrat, însemnat și anunțat'
    # restul însemnat rămâne, iar aplicația dispare: nu se pune la loc
    $aside = P $root 'aside'; [IO.Directory]::Move($target, $aside)
    $r = Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions
    Check ($r.Mode -eq 'install' -and -not [IO.Directory]::Exists($stale) -and -not [IO.File]::Exists((P $target 'license.lic'))) 'rest dintr-o instalare terminată: nu este pus la loc'
    Remove-LaTree -Path $target; [IO.Directory]::Move($aside, $target)
    Put (P $stale 'LogAnalyzer.Retea.exe') 'exe vechi'

    # ---- versiuni ----
    foreach ($c in @(@('1.0.0', '1.0', 0), @('1.2.0', '1.10.0', -1), @('2.0', '1.9.9', 1), @('1.0.0-rc.1', '1.0.0', -1), @('1.0.0', '1.0.0-rc.1', 1),
            @('1.0.0-rc.2', '1.0.0-rc.10', -1), @('1.0.0-alpha', '1.0.0-beta', -1), @('1.0.0-1', '1.0.0-alpha', -1), @('1.0.0+a', '1.0.0+b', 0), @('007', '7', 0))) {
        Check ((Compare-LaVersion $c[0] $c[1]) -eq $c[2]) "versiune: $($c[0]) față de $($c[1])"
    }
    Check ($null -eq (Compare-LaVersion 'abc' '1.0')) 'versiune necitibilă: fără verdict'
    $older = New-Package 'pachet vechi' '1.5' 'v1'
    Refuses { Invoke-LaInstall -Source $older -ProgramFiles $pf -Actions $actions } 'mai veche.*-AllowDowngrade' 'versiune mai veche: refuzată'
    Refuses { Invoke-LaInstall -Source $older -ProgramFiles $pf -Actions $actions -PlanOnly } 'mai veche' 'versiune mai veche: refuzată și la simulare'
    Check ([IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v2') 'versiune mai veche refuzată: instalarea neschimbată'
    $out = (Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions 6>&1 | Out-String -Width 1000)
    Check ($out -match 'Reinstalare: aceeași versiune') 'aceeași versiune: reinstalare, spusă'
    [void](Invoke-LaInstall -Source $older -ProgramFiles $pf -Actions $actions -AllowDowngrade)
    Check ([IO.File]::ReadAllText((P $target 'LogAnalyzer.Retea.exe')) -eq 'exe v1') '-AllowDowngrade: instalează versiunea mai veche'
    Put (P $target 'VERSIUNE.txt') '???'
    $out = (Invoke-LaInstall -Source $v2 -ProgramFiles $pf -Actions $actions 6>&1 | Out-String -Width 1000)
    Check ($out -match 'versiunea instalată nu poate fi citită') 'versiune instalată necitibilă: spusă'

    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions -PlanOnly
    Check ([IO.Directory]::Exists($target) -and @($r.Preserve) -contains 'license.lic') 'WhatIf la dezinstalare nu șterge'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pf -Actions $actions
    Check (-not [IO.Directory]::Exists($target) -and -not $script:registry.ContainsKey('LogAnalyzer.Retea')) 'dezinstalare: program și înregistrare eliminate'
    Check ([IO.File]::ReadAllText((P $r.PreservedIn 'license.lic')) -eq 'LICENTA-TEST' -and [IO.File]::Exists((P $r.PreservedIn 'AuditLogs/audit.log'))) 'dezinstalare: licența și jurnalul păstrate'
    Check ([IO.File]::ReadAllText($data) -eq 'probă') 'dezinstalare: datele din afara programului neatinse'
    Check (-not [IO.Directory]::Exists($stale)) 'dezinstalare: restul .old este șters, deci nu poate fi pus la loc'

    # ---- motorul de citire a jurnalelor: al doilea executabil al pachetului, pornit numai de aplicație ----
    function Add-Engine([string] $dir, [string] $content) { Put (P $dir 'LogAnalyzer.Motor.exe') $content; Write-Manifest $dir; return $dir }
    $m0 = New-Package 'fără motor' '0.9' 'v0'
    $m1 = Add-Engine (New-Package 'motor v1' '1.0' 'v1') 'motor v1'
    $m2 = Add-Engine (New-Package 'motor v2' '2.0' 'v2') 'motor v2'
    $info = Test-LaPackage -Source $m1
    Check ($info.Edition -ceq 'LogAnalyzer.Retea' -and @($info.Entries | Where-Object { $_.Path -ceq 'LogAnalyzer.Motor.exe' }).Count -eq 1) 'motor: este în listă și nu trece drept ediție'
    Tampered 'motor: adăugat fără să fie în listă' { param($d) Put (P $d 'LogAnalyzer.Motor.exe') 'x' } 'nu este în SHA256SUMS'
    Tampered 'motor: schimbat după scrierea listei' { param($d) [void](Add-Engine $d 'motor'); Put (P $d 'LogAnalyzer.Motor.exe') 'altul' } 'diferit'
    Tampered 'motor: în listă, dar lipsă' { param($d) [void](Add-Engine $d 'motor'); [IO.File]::Delete((P $d 'LogAnalyzer.Motor.exe')) } 'lips'

    $pfM = P $root 'pf motor'; [void][IO.Directory]::CreateDirectory($pfM)
    $targetM = Get-LaTargetPath -ProgramFiles $pfM -Edition 'LogAnalyzer.Retea'
    $engine = P $targetM 'LogAnalyzer.Motor.exe'
    $script:processes = @()
    $live = $actions.Clone()                      # regula adevărată, pe o listă simulată de procese
    $live.Running = { param($t, $e) Test-LaRunningFromTarget -Processes $script:processes -Target $t -Edition $e }
    [void](Invoke-LaInstall -Source $m0 -ProgramFiles $pfM -Actions $live)
    Put $engine 'pus de altcineva'
    $r = Invoke-LaInstall -Source $m1 -ProgramFiles $pfM -Actions $live
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText($engine) -ceq 'motor v1') 'motor: actualizarea de la o versiune fără motor îl instalează pe cel din pachet'
    Check ([IO.File]::ReadAllText((P $r.PreservedIn 'LogAnalyzer.Motor.exe')) -ceq 'pus de altcineva') 'motor: un fișier străin cu numele lui nu rămâne în instalare'
    foreach ($p in @(@('cu calea lui', $engine), @('cu calea necitibilă', $null))) {
        $script:processes = @([pscustomobject]@{ Name = 'LogAnalyzer.Motor'; Path = $p[1] })
        Refuses { Invoke-LaInstall -Source $m2 -ProgramFiles $pfM -Actions $live } 'rulează' "motor pornit ($($p[0])): actualizare refuzată"
        Refuses { Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfM -Actions $live } 'rulează' "motor pornit ($($p[0])): dezinstalare refuzată"
        Check ([IO.File]::ReadAllText($engine) -ceq 'motor v1' -and $script:registry['LogAnalyzer.Retea'].Version -eq '1.0') "motor pornit ($($p[0])): instalarea neschimbată"
    }
    $script:processes = @()
    $script:selfTest = 'note'
    $out = (Invoke-LaInstall -Source $m1 -ProgramFiles $pfM -Actions $live 6>&1 | Out-String -Width 1000)
    $script:selfTest = 'pass'
    Check ($out -match 'ATENȚIE: motorul rapid nu poate fi folosit pe această stație: blocat\.' -and [IO.File]::ReadAllText($engine) -ceq 'motor v1') 'motor oprit de politica stației: instalat, cu motivul spus'
    $script:processes = @([pscustomobject]@{ Name = 'LogAnalyzer.Motor'; Path = (P $pfM 'LogAnalyzer/LogAnalyzer.Internet/LogAnalyzer.Motor.exe') })
    $r = Invoke-LaInstall -Source $m2 -ProgramFiles $pfM -Actions $live
    Check ($r.Mode -eq 'upgrade' -and [IO.File]::ReadAllText($engine) -ceq 'motor v2') 'motor: actualizat, și cât rulează motorul altei ediții'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfM -Actions $live
    Check (-not [IO.Directory]::Exists($targetM) -and -not $r.PreservedIn) 'motor: dezinstalarea îl șterge, fără copie în _Pastrate'

    # ---- folderul de date din ProgramData ----
    $sddl = Get-LaDataRootSddl
    $guard = [IO.File]::ReadAllText([IO.Path]::Combine($PSScriptRoot, '..', '..', 'LogAnalyzer.Dfir.Core', 'IO', 'DataRootGuard.cs'))
    Check ($guard.Contains('RootSddl = "' + $sddl + '";')) 'date: instalatorul și aplicația descriu aceleași drepturi'
    Check ($sddl -ceq 'O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)') 'date: numai SYSTEM și Administratori, fără moștenire'
    $pf3 = P $root 'pf3'; $pd = P $root 'ProgramData'; [void][IO.Directory]::CreateDirectory($pf3); [void][IO.Directory]::CreateDirectory($pd)
    $dataRoot = P $pd 'LogAnalyzer'
    [void](Invoke-LaInstall -Source $v1 -ProgramFiles $pf3 -ProgramData $pd -Actions $actions -PlanOnly)
    Check (-not [IO.Directory]::Exists($dataRoot)) 'date: simularea nu creează folderul'
    $script:selfTest = 'fail'
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $pf3 -ProgramData $pd -Actions $actions } 'nu trece proba' 'date: prima instalare eșuată'
    Check (-not [IO.Directory]::Exists($dataRoot)) 'date: instalarea eșuată nu lasă folderul gol'
    $script:selfTest = 'pass'
    $script:createdData = @()
    [void](Invoke-LaInstall -Source $v1 -ProgramFiles $pf3 -ProgramData $pd -Actions $actions)
    Check (($script:createdData -join ',') -eq $dataRoot) 'date: la prima instalare folderul este creat restricționat'
    Put (P $dataRoot 'registers/r.json') 'date'
    $foreign = $actions.Clone()
    $foreign.GetAcl = { param($path) $acl = & $actions.GetAcl $path; if ($path -like '*ProgramData*') { $acl.Owner = 'S-1-5-21-1-2-3-1001' }; $acl }
    $script:createdData = @()
    $out = (Invoke-LaInstall -Source $v2 -ProgramFiles $pf3 -ProgramData $pd -Actions $foreign 6>&1 | Out-String -Width 1000)
    Check ($out -match 'Atenție: folderul de date .*LogAnalyzer nu este deținut' -and $script:createdData.Count -eq 0 -and [IO.File]::ReadAllText((P $dataRoot 'registers/r.json')) -eq 'date') 'date: proprietar străin: avertisment, conținut neatins'
    $pf4 = P $root 'pf4'; $pd4 = P $root 'pd4'; [void][IO.Directory]::CreateDirectory($pf4); [void][IO.Directory]::CreateDirectory($pd4)
    New-Link (P $pd4 'LogAnalyzer') $outside
    $out = (Invoke-LaInstall -Source $v1 -ProgramFiles $pf4 -ProgramData $pd4 -Actions $actions 6>&1 | Out-String -Width 1000)
    Check ($out -match 'joncțiune sau o legătură' -and $script:createdData.Count -eq 0 -and [IO.File]::Exists((P $outside 'evil.dll'))) 'date: legătură: avertisment, fără modificări'

    # ---- întreruperi și resturi ----
    $pfI = P $root 'pf intrerupt'; [void][IO.Directory]::CreateDirectory($pfI)
    $iRoot = P $pfI 'LogAnalyzer'
    $iTarget = Get-LaTargetPath -ProgramFiles $pfI -Edition 'LogAnalyzer.Retea'
    $i1 = New-Package 'intrerupt v1' '1.0' 'v1'
    $i2 = New-Package 'intrerupt v2' '2.0' 'v2'
    function Folders { @([IO.Directory]::GetDirectories($iRoot) | ForEach-Object { [IO.Path]::GetFileName($_) } | Where-Object { $_.StartsWith('.') }) }
    function Reset-Installed {
        if ([IO.Directory]::Exists($iRoot)) { [IO.Directory]::Delete($iRoot, $true) }
        $script:registry.Clear()
        [void](Invoke-LaInstall -Source $i1 -ProgramFiles $pfI -Actions $actions)
        Put (P $iTarget 'license.lic') 'LICENTA-INTRERUPTA'
    }
    function Old-Intact { [IO.Directory]::Exists($iTarget) -and [IO.File]::ReadAllText((P $iTarget 'LogAnalyzer.Retea.exe')) -eq 'exe v1' -and [IO.File]::ReadAllText((P $iTarget 'license.lic')) -eq 'LICENTA-INTRERUPTA' }

    # O altă rulare a instalatorului, oprită exact în așteptarea dintre mutarea versiunii vechi și punerea celei noi.
    $waiting = P $root 'asteptare.ps1'
    Put $waiting @'
param($module, $source, $programFiles, $signal)
$ErrorActionPreference = 'Stop'
Import-Module $module -Force
& (Get-Module LogAnalyzer.Installer) {
    param($signal)
    $script:signalFile = $signal
    function script:Move-LaFolder {
        param([string] $Source, [string] $Destination)
        if ([IO.Path]::GetFileName($Source).StartsWith('.staging-')) { [IO.File]::WriteAllText($script:signalFile, 'x'); Start-Sleep -Seconds 120 }
        [IO.Directory]::Move($Source, $Destination)
    }
} $signal
$acl = { [pscustomobject]@{ Owner = 'S-1-5-32-544'; Aces = @() } }
$actions = @{ GetAcl = $acl; SetOwner = { }; CreateDataRoot = { }; Running = { $false }; Register = { }; Unregister = { }; GetRegistration = { }
    Signature = { [pscustomobject]@{ Status = 'NotSigned'; Thumbprint = ''; Subject = '' } } }
Invoke-LaInstall -Source $source -ProgramFiles $programFiles -Actions $actions -SkipSelfTest
'@
    $module = [IO.Path]::Combine($install, 'LogAnalyzer.Installer.psm1')
    function Wait-Signal([string] $signal) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (-not [IO.File]::Exists($signal) -and $clock.Elapsed.TotalSeconds -lt 60) { [Threading.Thread]::Sleep(100) }
        if (-not [IO.File]::Exists($signal)) { throw 'instalarea de probă nu a ajuns la așteptare' }
    }

    # Ctrl+C: conducta este oprită, „finally” rulează.
    Reset-Installed
    $signal = P $root 'semnal-ctrlc'
    $shell = [PowerShell]::Create()
    try {
        [void]$shell.AddCommand($waiting).AddArgument($module).AddArgument($i2).AddArgument($pfI).AddArgument($signal)
        [void]$shell.BeginInvoke()
        Wait-Signal $signal
        Check (-not [IO.Directory]::Exists($iTarget)) 'întrerupere: în așteptare ținta lipsește (proba este în fereastra critică)'
        $shell.Stop()
    } finally { $shell.Dispose() }
    Import-Module $module -Force; Set-BusySeconds 1
    Check ((Old-Intact) -and @(Folders).Count -eq 0) 'Ctrl+C în timpul actualizării: versiunea veche este pusă la loc, fără resturi'

    # Fereastra închisă: procesul este omorât, „finally” nu rulează; rularea următoare reface.
    Reset-Installed
    $signal = P $root 'semnal-kill'
    $exe = (Get-Process -Id $PID).Path
    # pwsh instalat ca unealtă .NET rulează în procesul dotnet: atunci se dă și pwsh.dll.
    $host1 = @(); if ([IO.Path]::GetFileNameWithoutExtension($exe) -eq 'dotnet') { $host1 = @("`"$([IO.Path]::Combine($PSHOME, 'pwsh.dll'))`"") }
    $child = Start-Process -FilePath $exe -ArgumentList ($host1 + @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', "`"$waiting`"", "`"$module`"", "`"$i2`"", "`"$pfI`"", "`"$signal`"")) -PassThru
    try { Wait-Signal $signal } finally { $child.Kill(); $child.WaitForExit() }
    Check (-not [IO.Directory]::Exists($iTarget) -and @(Folders).Count -eq 2) 'proces omorât: rămân .old și .staging'
    $out = (Invoke-LaInstall -Source $i1 -ProgramFiles $pfI -Actions $actions 6>&1 | Out-String -Width 1000)
    Check ($out -match 'versiunea anterioară a fost pusă la loc' -and (Old-Intact) -and @(Folders).Count -eq 0) 'proces omorât: rularea următoare pune versiunea la loc și curăță'

    # Revenirea însăși eșuează: se spune unde este versiunea veche.
    Reset-Installed
    & (Get-Module LogAnalyzer.Installer) { function script:Move-LaFolder { param([string] $Source, [string] $Destination)
            $name = [IO.Path]::GetFileName($Source)
            if ($name.StartsWith('.staging-') -or $name.StartsWith('.old-')) { throw 'folder ținut deschis (probă)' }
            [IO.Directory]::Move($Source, $Destination) } }
    $out = (& { try { Invoke-LaInstall -Source $i2 -ProgramFiles $pfI -Actions $actions } catch { "EROARE: $($_.Exception.Message)" } } 6>&1 | Out-String -Width 2000)
    Import-Module $module -Force; Set-BusySeconds 1
    $oldName = @(Folders | Where-Object { $_.StartsWith('.old-') })
    Check ($oldName.Count -eq 1 -and $out.Contains((P $iRoot $oldName[0])) -and $out -match 'rulați din nou Instaleaza.cmd') 'revenire eșuată: calea versiunii vechi și „rulați din nou”'

    # Dezinstalare în starea aceea: numește, păstrează licența, șterge.
    Put (P $iRoot '.removing-LogAnalyzer.Retea-0a0b0c0d/x.txt') 'x'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfI -Actions $actions -PlanOnly
    Check (@($r.Removed).Count -eq 2 -and @(Folders).Count -eq 2) 'dezinstalare întreruptă, simulare: resturile sunt numite, nimic șters'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfI -Actions $actions
    Check (@($r.Removed).Count -eq 2 -and @($r.Left).Count -eq 0 -and @(Folders).Count -eq 0) 'dezinstalare în starea întreruptă: resturile șterse'
    Check ($r.PreservedIn -and [IO.File]::ReadAllText((P $r.PreservedIn 'license.lic')) -eq 'LICENTA-INTRERUPTA') 'dezinstalare în starea întreruptă: license.lic păstrat'

    # Foldere puse de altcineva cu numele resturilor: nu sunt mutate, șterse sau urmate.
    $planted = P $root 'plantat'; Put (P $planted 'important.txt') 'x'
    Reset-Installed
    New-Link (P $iRoot '.staging-LogAnalyzer.Retea-aaaaaaaa') $planted
    Put (P $iRoot '.removing-LogAnalyzer.Retea-bbbbbbbb/y.txt') 'y'
    Put (P $iRoot '.staging-LogAnalyzer.Retea-ale-mele/z.txt') 'z'
    $script:insecure = @('*bbbbbbbb*')
    $out = (& { Invoke-LaInstall -Source $i2 -ProgramFiles $pfI -Actions $actions } 6>&1 | Out-String -Width 2000)
    Check ($out -match 'aaaaaaaa' -and $out -match 'bbbbbbbb' -and [IO.File]::Exists((P $planted 'important.txt')) -and [IO.File]::Exists((P $iRoot '.removing-LogAnalyzer.Retea-bbbbbbbb/y.txt')) -and [IO.File]::Exists((P $iRoot '.staging-LogAnalyzer.Retea-ale-mele/z.txt'))) 'resturi străine (legătură, drepturi nesigure, alt nume): neatinse, cele numite anunțate'
    [IO.Directory]::Delete($iTarget, $true)
    Put (P $iRoot '.old-LogAnalyzer.Retea-bbbbbbbb/LogAnalyzer.Retea.exe') 'plantat'
    Refuses { Invoke-LaInstall -Source $i2 -ProgramFiles $pfI -Actions $actions } 'nu poate fi pus la loc' 'rest .old cu drepturi nesigure: nu este pus la loc'
    Check (-not [IO.Directory]::Exists($iTarget)) 'rest .old nesigur: ținta rămâne goală'
    $r = Invoke-LaUninstall -Edition 'LogAnalyzer.Retea' -ProgramFiles $pfI -Actions $actions
    Check (@($r.Left).Count -eq 3 -and [IO.File]::Exists((P $planted 'important.txt'))) 'dezinstalare: resturile nesigure rămân și sunt raportate'
    $script:insecure = @()

    # folderul LogAnalyzer care este o joncțiune (proba 3)
    $pf2 = P $root 'pf2'; [void][IO.Directory]::CreateDirectory($pf2)
    $elsewhere = P $root 'elsewhere'; [void][IO.Directory]::CreateDirectory($elsewhere)
    New-Link (P $pf2 'LogAnalyzer') $elsewhere
    Refuses { Invoke-LaInstall -Source $v1 -ProgramFiles $pf2 -Actions $actions } 'reparse' 'instalare: folder părinte redirecționat'
    Check (@([IO.Directory]::GetFileSystemEntries($elsewhere)).Count -eq 0) 'nimic scris prin joncțiune'

    # ---- acțiunea reală de probă (aici cu un script în locul executabilului; pe Windows o exercită pasul de instalare din CI) ----
    if (-not $windows) {
        $real = (Get-LaWindowsActions).SelfTest
        $fake = P $root 'proba reala (x) & co/app.sh'
        Put $fake "#!/bin/sh`necho `"`$1|`$2|`$(pwd)|`${DOTNET_STARTUP_HOOKS:-fara}`" > `"`${2#--self-test-out=}`"`nexit 7`n"
        & chmod +x $fake
        $report = P ([IO.Path]::GetDirectoryName($fake)) 'raport cu spațiu.txt'
        $env:DOTNET_STARTUP_HOOKS = 'x.dll'
        try { $run = & $real $fake $report 30 } finally { Remove-Item Env:DOTNET_STARTUP_HOOKS }
        $line = [IO.File]::ReadAllText($report).Trim()
        Check ($run.ExitCode -eq 7 -and -not $run.TimedOut -and $line -ceq "--self-test|--self-test-out=$report|$([IO.Path]::GetDirectoryName($fake))|fara") 'probă reală: argumente, folder curent, fără DOTNET_STARTUP_HOOKS, cod de ieșire'
        Put $fake "#!/bin/sh`nexec sleep 30`n"
        $run = & $real $fake $report 1
        Check ($run.TimedOut) 'probă reală: limita de timp oprește procesul'
    }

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
    foreach ($key in $script:testKeys) { try { $key.PersistKeyInCsp = $false; $key.Clear() } catch { Write-Host 'cheie de test rămasă în CSP' } }
    foreach ($link in $links) { try { if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) } } catch { Write-Host "legătură rămasă: $link" } }
    [IO.Directory]::Delete($root, $true)
}

Write-Host "`n$($script:passed) trecute, $($failures.Count) eșuate"
if ($failures.Count -gt 0) { exit 1 }
exit 0
