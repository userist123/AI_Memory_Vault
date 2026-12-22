# Logica instalatorului LogAnalyzer. Rulează pe Windows PowerShell 5.1 (stație izolată, fără PowerShell 7) și pe PowerShell 7.
#
# Ce ține de Windows (drepturi NTFS, registru, scurtătură, semnătură, procese) stă în Get-LaWindowsActions; restul primește acele acțiuni
# ca parametru și rulează pe orice sistem (eng/tests/Test-Installer.ps1).
#
# SHA256SUMS dovedește doar integritatea (stricare accidentală sau modificare parțială). Cine rescrie și SHA256SUMS este oprit numai de semnătură.

Set-StrictMode -Version Latest

$script:Editions = @('LogAnalyzer.Standalone', 'LogAnalyzer.Retea', 'LogAnalyzer.Internet')
$script:ManifestName = 'SHA256SUMS'
$script:SignatureName = 'SHA256SUMS.p7s'
$script:MaxSignatureBytes = 256KB
$script:LicenseName = 'license.lic'
$script:VersionName = 'VERSIUNE.txt'
$script:PreservedName = '_Pastrate'
# Administrators, SYSTEM, TrustedInstaller.
$script:TrustedOwners = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
$script:MaxManifestBytes = 2MB
$script:MaxManifestEntries = 5000
$script:SelfTestSeconds = 300
# Cât se așteaptă un folder din care alt program (de obicei antivirusul) încă ține deschis un fișier.
$script:BusySeconds = 60
# Jurnal de timpi scris lângă executabil de versiunile dinainte de 1.0.0 la --self-test; fără valoare, nu se reia și nu se păstrează.
$script:SelfTestLogName = 'startup_debug_selftest.log'
# Fișierele de acest fel, apărute în folderul instalat fără să fie din pachet, nu se reiau în versiunea nouă (se păstrează deoparte).
$script:CodeExtensions = @('.exe', '.dll', '.sys', '.com', '.scr', '.ps1', '.psm1', '.psd1', '.cmd', '.bat', '.vbs', '.js', '.msi', '.msc', '.lnk')

function Get-LaEditionNames { return $script:Editions }

# ---------------------------------------------------------------- SHA256SUMS ------------------------------------------------------------

function Get-LaPathProblem {
    # $null pentru o cale relativă sigură (separator '/'), altfel motivul refuzului.
    param([Parameter(Mandatory)][AllowEmptyString()][string] $Path)
    if ($Path.Length -eq 0) { return 'cale goală' }
    if ($Path.Length -gt 240) { return 'cale prea lungă' }
    if ($Path.StartsWith('/')) { return 'cale absolută sau UNC' }
    if ($Path.Contains('\')) { return 'separator \ (cale Windows, UNC sau absolută)' }
    if ($Path.Contains(':')) { return 'literă de unitate sau flux alternativ (:)' }
    if ($Path -match '[\x00-\x1f\x7f<>"|?*]') { return 'caracter interzis' }
    foreach ($segment in $Path.Split('/')) {
        if ($segment.Length -eq 0) { return 'segment gol' }
        if ($segment -eq '.' -or $segment -eq '..') { return 'segment . sau ..' }
        if ($segment.EndsWith('.') -or $segment.EndsWith(' ')) { return 'segment terminat cu punct sau spațiu' }
        if ($segment -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$') { return 'nume rezervat de Windows' }
    }
    return $null
}

function ConvertFrom-LaHashManifest {
    # Strict: exact formatul scris de New-EditionSbom.ps1 (UTF-8 fără BOM, linii "<sha256> *<cale>" terminate cu LF).
    param([Parameter(Mandatory)][AllowEmptyCollection()][byte[]] $Bytes)
    if ($Bytes.Length -eq 0) { throw 'SHA256SUMS este gol.' }
    if ($Bytes.Length -gt $script:MaxManifestBytes) { throw 'SHA256SUMS este prea mare.' }
    if ($Bytes.Length -ge 2 -and (($Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB) -or ($Bytes[0] -eq 0xFF -and $Bytes[1] -eq 0xFE) -or ($Bytes[0] -eq 0xFE -and $Bytes[1] -eq 0xFF))) {
        throw 'SHA256SUMS are BOM sau altă codare decât UTF-8 fără BOM.'
    }
    try { $text = (New-Object Text.UTF8Encoding($false, $true)).GetString($Bytes) }
    catch { throw 'SHA256SUMS nu este UTF-8 valid.' }
    if ($text.EndsWith("`n")) { $text = $text.Substring(0, $text.Length - 1) }
    $lines = $text.Split([char]10)
    if ($lines.Length -gt $script:MaxManifestEntries) { throw 'SHA256SUMS are prea multe intrări.' }

    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $entries = New-Object 'Collections.Generic.List[object]'
    $number = 0
    foreach ($line in $lines) {
        $number++
        $m = [regex]::Match($line, '\A([0-9a-fA-F]{64}) \*(.+)\z')
        if (-not $m.Success) { throw "SHA256SUMS: linia $number este malformată." }
        $path = $m.Groups[2].Value
        $problem = Get-LaPathProblem -Path $path
        if ($problem) { throw "SHA256SUMS: linia $number refuzată ($problem)." }
        if ($path -ieq $script:ManifestName) { throw "SHA256SUMS: linia $number listează chiar manifestul." }
        if ($path -ieq $script:SignatureName) { throw "SHA256SUMS: linia $number listează semnătura manifestului." }
        if (-not $seen.Add($path)) { throw "SHA256SUMS: intrare dublă (sau diferită doar prin majuscule): $path" }
        $entries.Add([pscustomobject]@{ Path = $path; Hash = $m.Groups[1].Value.ToLowerInvariant() })
    }
    # un nume nu poate fi și fișier, și folder
    foreach ($e in $entries) {
        $parts = $e.Path.Split('/')
        for ($i = 1; $i -lt $parts.Length; $i++) {
            $prefix = $parts[0..($i - 1)] -join '/'
            if ($seen.Contains($prefix)) { throw "SHA256SUMS: $prefix apare și ca fișier, și ca folder." }
        }
    }
    return $entries.ToArray()
}

# ---------------------------------------------------------------- căi și fișiere --------------------------------------------------------

function Join-LaPath {
    param([Parameter(Mandatory)][string] $Root, [Parameter(Mandatory)][string] $Relative)
    return [IO.Path]::Combine($Root, $Relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
}

function Get-LaFullPath {
    param([Parameter(Mandatory)][string] $Path)
    $full = [IO.Path]::GetFullPath($Path)
    if ($full -ceq [IO.Path]::GetPathRoot($full)) { return $full }   # rădăcina unei unități (stick) rămâne cu separator
    return $full.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
}

function Test-LaUnderPath {
    # Adevărat când Child este Parent sau se află sub el (după normalizare, fără diferență de majuscule).
    param([Parameter(Mandatory)][string] $Child, [Parameter(Mandatory)][string] $Parent)
    $c = (Get-LaFullPath $Child).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $p = (Get-LaFullPath $Parent).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    return $c.StartsWith($p, [StringComparison]::OrdinalIgnoreCase)
}

function Get-LaTargetPath {
    param([Parameter(Mandatory)][string] $ProgramFiles, [Parameter(Mandatory)][string] $Edition)
    if ($script:Editions -cnotcontains $Edition) { throw "Ediție necunoscută: $Edition" }
    return [IO.Path]::Combine((Get-LaFullPath $ProgramFiles), 'LogAnalyzer', $Edition)
}

function Test-LaExactTarget {
    # Singurele foldere pe care instalatorul le înlocuiește sau le șterge: <Program Files>\LogAnalyzer\<ediție cunoscută>.
    param([Parameter(Mandatory)][string] $Path, [Parameter(Mandatory)][string] $ProgramFiles)
    $full = Get-LaFullPath $Path
    foreach ($edition in $script:Editions) {
        if ($full -ieq (Get-LaTargetPath -ProgramFiles $ProgramFiles -Edition $edition)) { return $true }
    }
    return $false
}

function Test-LaReparsePoint {
    param([Parameter(Mandatory)][string] $Path)
    try { $attributes = [IO.File]::GetAttributes($Path) }
    catch [IO.FileNotFoundException] { return $false }
    catch [IO.DirectoryNotFoundException] { return $false }
    catch {
        # PowerShell împachetează excepțiile .NET: se verifică și cauza
        $inner = $_.Exception.InnerException
        if ($inner -is [IO.FileNotFoundException] -or $inner -is [IO.DirectoryNotFoundException]) { return $false }
        throw
    }
    return (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Assert-LaNoReparsePoint {
    # Nicio joncțiune / legătură simbolică pe tot drumul, de la folder până la rădăcina unității.
    param([Parameter(Mandatory)][string] $Path)
    $current = Get-LaFullPath $Path
    while ($current) {
        if (Test-LaReparsePoint -Path $current) { throw "Refuz: $current este o joncțiune sau o legătură (reparse point)." }
        $current = [IO.Path]::GetDirectoryName($current)
    }
}

function Get-LaTreeFiles {
    # Toate fișierele de sub Root, ca căi relative cu '/'. Refuză (nu urmează) orice joncțiune sau legătură.
    param([Parameter(Mandatory)][string] $Root)
    $rootFull = Get-LaFullPath $Root
    $result = New-Object 'Collections.Generic.List[string]'
    $pending = New-Object 'Collections.Generic.Stack[string]'
    $pending.Push($rootFull)
    $prefix = $rootFull.TrimEnd([IO.Path]::DirectorySeparatorChar).Length + 1
    while ($pending.Count -gt 0) {
        foreach ($item in [IO.Directory]::GetFileSystemEntries($pending.Pop())) {
            if (Test-LaReparsePoint -Path $item) { throw "Refuz: $item este o joncțiune sau o legătură (reparse point)." }
            if ([IO.Directory]::Exists($item)) { $pending.Push($item) }
            else { $result.Add($item.Substring($prefix).Replace('\', '/')) }
        }
    }
    return $result.ToArray()
}

function Get-LaFileSha256 {
    param([Parameter(Mandatory)][string] $Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}

function Copy-LaFile {
    # Copiază doar conținutul: fără drepturile sursei și fără fluxuri alternative; destinația nu trebuie să existe.
    param([Parameter(Mandatory)][string] $Source, [Parameter(Mandatory)][string] $Destination)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination))
    $in = [IO.File]::OpenRead($Source)
    try {
        $out = New-Object IO.FileStream($Destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $in.CopyTo($out) } finally { $out.Dispose() }
    } finally { $in.Dispose() }
}

function Test-LaBusy {
    # Adevărat când Windows a refuzat pentru că un fișier este ținut deschis; un folder lipsă sau o cale greșită nu se reiau.
    param([Parameter(Mandatory)] $Problem)
    $cause = $Problem.Exception.GetBaseException()
    return ($cause -is [UnauthorizedAccessException]) -or ($cause.GetType() -eq [IO.IOException])
}

function Move-LaFolder {
    # Antivirusul poate ține deschise câteva secunde fișierele abia copiate sau rulate, iar Windows refuză atunci mutarea folderului.
    param([Parameter(Mandatory)][string] $Source, [Parameter(Mandatory)][string] $Destination)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $pause = 100
    while ($true) {
        try { [IO.Directory]::Move($Source, $Destination); return }
        catch {
            if (-not (Test-LaBusy $_) -or -not [IO.Directory]::Exists($Source) -or [IO.Directory]::Exists($Destination) -or $clock.Elapsed.TotalSeconds -ge $script:BusySeconds) { throw }
            if ($pause -eq 800) { Write-Host "Un program (de obicei antivirusul) ține deschis un fișier din $Source; se așteaptă cel mult $script:BusySeconds de secunde..." }
        }
        [Threading.Thread]::Sleep($pause)
        $pause = [Math]::Min($pause * 2, 3200)
    }
}

function Remove-LaTree {
    # Ștergere recursivă numai după ce s-a verificat că nu există joncțiuni înăuntru. Un fișier ținut deschis de alt program se așteaptă, ca la mutare.
    param([Parameter(Mandatory)][string] $Path)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $pause = 100
    while ($true) {
        if (Test-LaReparsePoint -Path $Path) { throw "Refuz: $Path este o joncțiune sau o legătură (reparse point)." }
        [void](Get-LaTreeFiles -Root $Path)
        try { [IO.Directory]::Delete($Path, $true); return }
        catch {
            if (-not [IO.Directory]::Exists($Path)) { return }
            if (-not (Test-LaBusy $_) -or $clock.Elapsed.TotalSeconds -ge $script:BusySeconds) { throw }
        }
        [Threading.Thread]::Sleep($pause)
        $pause = [Math]::Min($pause * 2, 3200)
    }
}

# ---------------------------------------------------------------- semnătura manifestului ------------------------------------------------

function ConvertTo-LaThumbprint {
    param([Parameter(Mandatory)][string] $Value)
    $thumbprint = ($Value -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    if ($thumbprint.Length -ne 40) { throw 'Amprenta așteptată (-ExpectedThumbprint) trebuie să aibă 40 de cifre hexazecimale.' }
    return $thumbprint
}

function Test-LaBytesEqual {
    param([AllowNull()][byte[]] $Left, [AllowNull()][byte[]] $Right)
    if ($null -eq $Left -or $null -eq $Right -or $Left.Length -ne $Right.Length) { return $false }
    for ($i = 0; $i -lt $Left.Length; $i++) { if ($Left[$i] -ne $Right[$i]) { return $false } }
    return $true
}

function Get-LaManifestSigner {
    # Semnătură CMS detașată peste exact octeții din SHA256SUMS. Se verifică numai semnătura (nu lanțul de încredere): identitatea se
    # stabilește prin amprentă. Orice abatere = refuz.
    param([Parameter(Mandatory)][byte[]] $ManifestBytes, [Parameter(Mandatory)][byte[]] $SignatureBytes)
    if ($PSVersionTable.PSEdition -eq 'Desktop') { Add-Type -AssemblyName System.Security }
    if ($SignatureBytes.Length -eq 0 -or $SignatureBytes.Length -gt $script:MaxSignatureBytes) { throw 'Refuz: SHA256SUMS.p7s este gol sau prea mare.' }
    try {
        # O semnătură cu conținut atașat ar înlocui la decodare octeții pe care îi verificăm: se cere una detașată.
        $probe = New-Object Security.Cryptography.Pkcs.SignedCms
        $probe.Decode($SignatureBytes)
        $attached = $probe.ContentInfo.Content.Length
        $content = New-Object Security.Cryptography.Pkcs.ContentInfo (, $ManifestBytes)
        $cms = New-Object Security.Cryptography.Pkcs.SignedCms ($content, $true)
        $cms.Decode($SignatureBytes)
    } catch { throw "Refuz: SHA256SUMS.p7s nu este o semnătură CMS validă. $($_.Exception.Message)" }
    if ($attached -ne 0 -or -not (Test-LaBytesEqual $cms.ContentInfo.Content $ManifestBytes)) { throw 'Refuz: SHA256SUMS.p7s nu este o semnătură detașată a SHA256SUMS (are alt conținut în el).' }
    if ($cms.SignerInfos.Count -ne 1) { throw "Refuz: SHA256SUMS.p7s trebuie să aibă exact un semnatar (are $($cms.SignerInfos.Count))." }
    $signer = $cms.SignerInfos[0]
    if ($cms.Certificates.Count -eq 0 -or $null -eq $signer.Certificate) { throw 'Refuz: SHA256SUMS.p7s nu conține certificatul semnatarului.' }
    if (@('2.16.840.1.101.3.4.2.1', '2.16.840.1.101.3.4.2.2', '2.16.840.1.101.3.4.2.3') -notcontains $signer.DigestAlgorithm.Value) { throw 'Refuz: SHA256SUMS.p7s nu folosește SHA-256 sau mai puternic.' }
    try { $cms.CheckSignature($true) }
    catch { throw "Refuz: semnătura din SHA256SUMS.p7s nu corespunde fișierului SHA256SUMS din pachet (modificat sau luat din alt pachet). $($_.Exception.Message)" }
    # Numele din certificat vine din fișierul verificat: fără caractere de control care ar putea falsifica rândurile de pe ecran.
    return [pscustomobject]@{ Thumbprint = $signer.Certificate.Thumbprint.ToUpperInvariant(); Subject = ($signer.Certificate.Subject -replace '\p{C}', ' ') }
}

# ---------------------------------------------------------------- pachet ----------------------------------------------------------------

function Get-LaPackageEdition {
    param([Parameter(Mandatory)] $Entries)
    $found = @($script:Editions | Where-Object { $exe = "$_.exe"; @($Entries | Where-Object { $_.Path -ieq $exe }).Count -eq 1 })
    if ($found.Count -ne 1) { throw 'Pachetul trebuie să conțină exact un executabil de ediție LogAnalyzer.' }
    return $found[0]
}

function Test-LaPackage {
    # Fiecare fișier este listat în SHA256SUMS cu hash corect și nu există niciun fișier în plus. Orice abatere = refuz.
    param([Parameter(Mandatory)][string] $Source)
    $manifestPath = Join-LaPath $Source $script:ManifestName
    if (-not [IO.File]::Exists($manifestPath)) { throw 'Pachet incomplet: lipsește SHA256SUMS.' }
    if ((Test-LaReparsePoint -Path $manifestPath) -or ([IO.FileInfo]$manifestPath).Length -gt $script:MaxManifestBytes) { throw 'SHA256SUMS este o legătură sau este prea mare.' }
    $bytes = [IO.File]::ReadAllBytes($manifestPath)
    $entries = @(ConvertFrom-LaHashManifest -Bytes $bytes)

    $listed = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($e in $entries) {
        if (@($e.Path.Split('/'))[-1] -ieq $script:LicenseName) { throw 'Pachet refuzat: conține license.lic (o licență nu se livrează niciodată în pachet).' }
        $listed.Add($e.Path, $e.Hash)
    }
    $present = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $signatureBytes = $null
    foreach ($file in @(Get-LaTreeFiles -Root $Source)) {
        if ($file -ieq $script:ManifestName) { continue }
        if ($file -ieq $script:SignatureName) {
            $signaturePath = Join-LaPath $Source $file
            if ($null -ne $signatureBytes) { throw 'Pachet refuzat: două fișiere SHA256SUMS.p7s.' }
            if (([IO.FileInfo]$signaturePath).Length -gt $script:MaxSignatureBytes) { throw 'Refuz: SHA256SUMS.p7s este prea mare.' }
            $signatureBytes = [IO.File]::ReadAllBytes($signaturePath)
            continue
        }
        if (@($file.Split('/'))[-1] -ieq $script:LicenseName) { throw 'Pachet refuzat: conține license.lic (o licență nu se livrează niciodată în pachet).' }
        if (-not $listed.ContainsKey($file)) { throw "Pachet modificat: fișier care nu este în SHA256SUMS: $file" }
        if (-not $present.Add($file)) { throw "Pachet refuzat: două fișiere care diferă doar prin majuscule: $file" }
    }
    foreach ($e in $entries) {
        if (-not $present.Contains($e.Path)) { throw "Pachet incomplet: lipsește (sau este folder) $($e.Path)" }
        if ((Get-LaFileSha256 -Path (Join-LaPath $Source $e.Path)) -cne $e.Hash) { throw "Pachet modificat: SHA-256 diferit pentru $($e.Path)" }
    }

    $edition = Get-LaPackageEdition -Entries $entries
    if (-not $listed.ContainsKey($script:VersionName)) { throw 'Pachet incomplet: lipsește VERSIUNE.txt.' }
    $version = [IO.File]::ReadAllText((Join-LaPath $Source $script:VersionName)).Trim()
    if ($version -notmatch '\A[0-9A-Za-z.+\-]{1,64}\z') { throw 'VERSIUNE.txt nu conține o versiune validă.' }
    return [pscustomobject]@{ Edition = $edition; Version = $version; Entries = $entries; ManifestBytes = $bytes; SignatureBytes = $signatureBytes }
}

# ---------------------------------------------------------------- planuri ---------------------------------------------------------------

function ConvertTo-LaHashMap {
    param($Entries)
    $map = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($e in @($Entries)) { if ($null -ne $e) { $map[$e.Path] = $e.Hash } }
    return , $map
}

function Get-LaUpgradePlan {
    # Ce se întâmplă cu fișierele deja instalate. Carry: se reiau în versiunea nouă. Preserve: se copiază în _Pastrate.
    # Restul sunt fișiere de pachet nemodificate și se înlocuiesc.
    param([Parameter(Mandatory)] $NewEntries, $OldEntries, $Existing)
    $new = ConvertTo-LaHashMap $NewEntries
    $old = ConvertTo-LaHashMap $OldEntries
    $carry = New-Object 'Collections.Generic.List[object]'
    $preserve = New-Object 'Collections.Generic.List[object]'
    foreach ($f in @($Existing)) {
        if ($null -eq $f -or $f.Path -ieq $script:ManifestName -or $f.Path -ieq $script:SignatureName -or $f.Path -ieq $script:SelfTestLogName) { continue }
        $isLicense = $f.Path -ieq $script:LicenseName
        if (-not $isLicense -and $old.ContainsKey($f.Path) -and $old[$f.Path] -eq $f.Hash) { continue }
        if ($new.ContainsKey($f.Path)) {
            if ($new[$f.Path] -ne $f.Hash) { $preserve.Add($f) }
        } elseif (-not $isLicense -and $script:CodeExtensions -contains [IO.Path]::GetExtension($f.Path).ToLowerInvariant()) {
            $preserve.Add($f)
        } else {
            $carry.Add($f)
        }
    }
    return [pscustomobject]@{ Carry = $carry.ToArray(); Preserve = $preserve.ToArray() }
}

function Get-LaUninstallPlan {
    # La dezinstalare se păstrează tot ce nu este fișier de pachet nemodificat (licența, fișiere create de aplicație sau de operator).
    param($OldEntries, $Existing)
    $old = ConvertTo-LaHashMap $OldEntries
    return @(@($Existing) | Where-Object {
        $null -ne $_ -and $_.Path -ine $script:ManifestName -and $_.Path -ine $script:SignatureName -and $_.Path -ine $script:SelfTestLogName -and
        ($_.Path -ieq $script:LicenseName -or -not $old.ContainsKey($_.Path) -or $old[$_.Path] -ne $_.Hash)
    })
}

function Get-LaInstalledState {
    param([Parameter(Mandatory)][string] $Target)
    $old = $null
    $manifest = Join-LaPath $Target $script:ManifestName
    if ([IO.File]::Exists($manifest)) {
        try { $old = @(ConvertFrom-LaHashManifest -Bytes ([IO.File]::ReadAllBytes($manifest))) }
        catch { Write-Host "Atenție: SHA256SUMS din instalarea existentă nu poate fi citit; toate fișierele ei sunt tratate ca ale operatorului. $($_.Exception.Message)" }
    }
    $existing = @(Get-LaTreeFiles -Root $Target | ForEach-Object { [pscustomobject]@{ Path = $_; Hash = (Get-LaFileSha256 -Path (Join-LaPath $Target $_)) } })
    return [pscustomobject]@{ OldEntries = $old; Existing = $existing }
}

# ---------------------------------------------------------------- reguli de decizie ----------------------------------------------------

function Get-LaAclProblems {
    # Aceeași regulă ca aplicația la pornire (AuthStoreProtection): proprietar Administrators / SYSTEM / TrustedInstaller și niciun alt
    # cont cu drept de scriere, adăugare, ștergere sau schimbare de drepturi. Users, Authenticated Users, Everyone, INTERACTIVE intră aici.
    param([string] $Name, [string] $OwnerSid, $Aces)
    $trusted = $script:TrustedOwners
    $mask = 0x2 -bor 0x4 -bor 0x10 -bor 0x40 -bor 0x100 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x40000000 -bor 0x10000000
    $problems = @()
    if ($trusted -notcontains $OwnerSid) { $problems += "${Name}: proprietarul nu este Administrators sau SYSTEM" }
    foreach ($ace in @($Aces)) {
        if ($null -eq $ace -or $ace.Sid -eq 'S-1-3-0' -or $trusted -contains $ace.Sid) { continue }
        if (([long]$ace.Rights -band $mask) -ne 0) { $problems += "${Name}: contul $($ace.Sid) poate scrie" }
    }
    return $problems
}

function Assert-LaSecure {
    param([Parameter(Mandatory)][string] $Path, [Parameter(Mandatory)][scriptblock] $GetAcl, [switch] $Recurse)
    $items = @($Path)
    if ($Recurse) {
        $folders = New-Object 'Collections.Generic.HashSet[string]'
        foreach ($rel in @(Get-LaTreeFiles -Root $Path)) {
            $full = Join-LaPath $Path $rel
            $items += $full
            $dir = [IO.Path]::GetDirectoryName($full)
            while ($dir.Length -gt (Get-LaFullPath $Path).Length -and $folders.Add($dir)) { $items += $dir; $dir = [IO.Path]::GetDirectoryName($dir) }
        }
    }
    foreach ($item in $items) {
        $acl = & $GetAcl $item
        $problems = @(Get-LaAclProblems -Name $item -OwnerSid $acl.Owner -Aces $acl.Aces)
        if ($problems.Count -gt 0) { throw "Refuz: drepturi nesigure (un utilizator fără drepturi de administrator ar putea modifica programul): $($problems -join '; ')" }
    }
}

function Get-LaSignatureVerdict {
    # Raportează starea Authenticode a executabilului. Refuză o semnătură care nu corespunde conținutului și, cu -ExpectedThumbprint,
    # un executabil care nu este semnat cu acel certificat. UnknownError = de regulă Windows nu poate confirma lanțul (lipsă, expirat, revocat).
    param([Parameter(Mandatory)] $Signature, [string] $ExpectedThumbprint)
    if ($Signature.Status -eq 'HashMismatch') { throw 'Refuz: semnătura executabilului nu corespunde conținutului (fișier modificat după semnare).' }
    if ($ExpectedThumbprint) {
        $expected = ConvertTo-LaThumbprint $ExpectedThumbprint
        if ($Signature.Status -eq 'NotSigned' -or -not $Signature.Thumbprint) { throw "Refuz: se cere semnătura certificatului $expected, iar executabilul nu are semnătură." }
        if ($Signature.Thumbprint -ine $expected) { throw "Refuz: executabilul este semnat cu alt certificat ($($Signature.Thumbprint))." }
        if (@('Valid', 'UnknownError') -notcontains $Signature.Status) { throw "Refuz: Windows nu acceptă semnătura executabilului (stare: $($Signature.Status))." }
    }
    if ($Signature.Status -eq 'Valid') { return "Semnătură Authenticode validă: $($Signature.Subject) (amprenta $($Signature.Thumbprint))." }
    if ($Signature.Status -eq 'NotSigned') { return 'Executabil nesemnat (Authenticode).' }
    if ($Signature.Status -eq 'UnknownError' -and $Signature.Thumbprint) {
        $reason = ''
        if ($Signature.PSObject.Properties.Name -contains 'StatusMessage' -and $Signature.StatusMessage) { $reason = " Răspunsul Windows: $($Signature.StatusMessage)" }
        return "Executabil: semnătura este a certificatului $($Signature.Subject) (amprenta $($Signature.Thumbprint)). Windows nu a putut confirma lanțul certificatului (lipsă, expirat sau revocat).$reason"
    }
    return "Semnătura executabilului nu poate fi confirmată (stare: $($Signature.Status))."
}

function Test-LaRunningFromTarget {
    # Fail-closed: un proces cu numele ediției sau al motorului de citire a jurnalelor, a cărui cale nu poate fi citită, este socotit ca rulând din folder.
    param($Processes, [Parameter(Mandatory)][string] $Target, [Parameter(Mandatory)][string] $Edition)
    foreach ($p in @($Processes)) {
        if ($null -eq $p) { continue }
        if ($p.Path) { if (Test-LaUnderPath -Child $p.Path -Parent $Target) { return $true } }
        elseif ($p.Name -ieq $Edition -or $p.Name -ieq 'LogAnalyzer.Motor') { return $true }
    }
    return $false
}

function ConvertTo-LaArgument {
    # Un argument între ghilimele pentru linia de comandă Windows; o cale Windows nu poate conține ghilimele.
    param([Parameter(Mandatory)][string] $Value)
    if ($Value -match '["\x00-\x1f]') { throw "Valoare refuzată (ghilimele sau caractere de control): $Value" }
    $trailing = [regex]::Match($Value, '\\+\z').Value
    return '"' + $Value + $trailing + '"'
}

function Get-LaUninstallString {
    param([Parameter(Mandatory)][string] $PowerShellPath, [Parameter(Mandatory)][string] $Target, [Parameter(Mandatory)][string] $Edition)
    if ($script:Editions -cnotcontains $Edition) { throw "Ediție necunoscută: $Edition" }
    return (ConvertTo-LaArgument $PowerShellPath) + ' -NoProfile -ExecutionPolicy Bypass -File ' +
        (ConvertTo-LaArgument (Join-LaPath $Target 'Uninstall-LogAnalyzer.ps1')) + " -Edition $Edition -Pause"
}

# ---------------------------------------------------------------- proba copiei pregătite -----------------------------------------------

function Assert-LaStagedCopy {
    # Folderul pregătit are exact fișierele așteptate, cu hash-urile lor, plus manifestul și semnătura scrise din octeții verificați.
    param([Parameter(Mandatory)][string] $Staging, [Parameter(Mandatory)] $Expected, [Parameter(Mandatory)] $Package)
    $staged = @(Get-LaTreeFiles -Root $Staging | Where-Object { $_ -ine $script:ManifestName -and $_ -ine $script:SignatureName })
    if ($staged.Count -ne $Expected.Count) { throw 'Copia nu are exact fișierele așteptate.' }
    foreach ($file in $staged) {
        if (-not $Expected.ContainsKey($file) -or (Get-LaFileSha256 -Path (Join-LaPath $Staging $file)) -cne $Expected[$file]) {
            throw "Copia diferă de pachetul verificat: $file"
        }
    }
    if (-not (Test-LaBytesEqual ([IO.File]::ReadAllBytes((Join-LaPath $Staging $script:ManifestName))) $Package.ManifestBytes)) { throw 'Copia SHA256SUMS diferă de cea verificată.' }
    $signaturePath = Join-LaPath $Staging $script:SignatureName
    if ($null -eq $Package.SignatureBytes) { if ([IO.File]::Exists($signaturePath)) { throw 'Copia nu are exact fișierele așteptate.' } }
    elseif (-not (Test-LaBytesEqual ([IO.File]::ReadAllBytes($signaturePath)) $Package.SignatureBytes)) { throw 'Copia SHA256SUMS.p7s diferă de cea verificată.' }
}

function Invoke-LaSelfTest {
    # Rulează executabilul pregătit (deja verificat) cu --self-test. Reușita cere codul 0 și raportul care se termină cu SELF-TEST PASSED.
    # Ce scrie rularea în folderul pregătit (raportul și jurnalul de timpi) se șterge.
    param([Parameter(Mandatory)][string] $Staging, [Parameter(Mandatory)][string] $Edition, [Parameter(Mandatory)] $Expected, [Parameter(Mandatory)][hashtable] $Actions)
    $report = Join-LaPath $Staging ('autotest-instalare-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.txt')
    Write-Host 'Se probează versiunea nouă pe această stație (cel mult 5 minute)...'
    $reason = $null
    $lines = @()
    try {
        $run = & $Actions.SelfTest (Join-LaPath $Staging "$Edition.exe") $report $script:SelfTestSeconds
        if ($run.TimedOut) { $reason = 'Proba nu s-a terminat în 5 minute și a fost oprită.' }
        elseif ($run.ExitCode -ne 0) { $reason = "Proba s-a încheiat cu codul $($run.ExitCode)." }
    } catch { $reason = "Programul nu a putut fi pornit: $($_.Exception.Message)" }
    if ([IO.File]::Exists($report) -and ([IO.FileInfo]$report).Length -le 1MB) { $lines = @([IO.File]::ReadAllLines($report) | Where-Object { $_.Trim() }) }
    if (-not $reason -and ($lines.Count -eq 0 -or $lines[-1] -cne 'SELF-TEST PASSED')) { $reason = 'Proba nu a scris un raport care să confirme reușita.' }
    foreach ($written in $report, (Join-LaPath $Staging $script:SelfTestLogName)) {
        if ([IO.File]::Exists($written) -and -not $Expected.ContainsKey([IO.Path]::GetFileName($written))) { [IO.File]::Delete($written) }
    }
    if ($reason) {
        foreach ($line in @($lines | Where-Object { $_ -cmatch '^FAIL |^CHECK .*(REFUSED|unprotected)' })) { Write-Host "  $line" }
        throw "Versiunea nouă nu trece proba pe această stație; nu s-a schimbat nimic. $reason"
    }
    Write-Host 'Proba versiunii noi a reușit.'
    # NOTE: un pas fără greșeli, dar care nu și-a putut face treaba (motorul de citire a jurnalelor, oprit de politica stației). Instalarea merge mai
    # departe, fiindcă aplicația lucrează și așa, dar administratorul află acum.
    foreach ($line in $lines) { if ($line -cmatch '^NOTE \S+ (.+?)( \(\d+ ms\))?$') { Write-Host "ATENȚIE: $($Matches[1])." } }
}

# ---------------------------------------------------------------- instalare și dezinstalare --------------------------------------------

function Save-LaPreservedFiles {
    param($Files, [string] $Target, [string] $Root, [string] $Edition)
    if (@($Files).Count -eq 0) { return $null }
    $stamp = (Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 6)
    $destination = [IO.Path]::Combine($Root, $script:PreservedName, $Edition, $stamp)
    Assert-LaNoReparsePoint -Path $destination
    foreach ($f in @($Files)) {
        $copy = Join-LaPath $destination $f.Path
        Copy-LaFile -Source (Join-LaPath $Target $f.Path) -Destination $copy
        if ((Get-LaFileSha256 -Path $copy) -cne $f.Hash) { throw "Copia de păstrare diferă de original: $($f.Path)" }
    }
    return $destination
}

function Compare-LaNumber {
    param([string] $Left, [string] $Right)
    $l = $Left.TrimStart([char]'0'); $r = $Right.TrimStart([char]'0')
    if ($l.Length -ne $r.Length) { return [Math]::Sign($l.Length - $r.Length) }
    return [Math]::Sign([string]::CompareOrdinal($l, $r))
}

function Compare-LaVersion {
    # -1, 0 sau 1 după regulile versiunilor semantice (părți numerice, apoi pre-lansare mai mică decât lansarea; „+…” se ignoră).
    # $null când una dintre versiuni nu are această formă.
    param([Parameter(Mandatory)][string] $Left, [Parameter(Mandatory)][string] $Right)
    $pattern = '\A([0-9]+(?:\.[0-9]+)*)(?:-([0-9A-Za-z\-]+(?:\.[0-9A-Za-z\-]+)*))?(?:\+[0-9A-Za-z.\-]+)?\z'
    $l = [regex]::Match($Left, $pattern); $r = [regex]::Match($Right, $pattern)
    if (-not $l.Success -or -not $r.Success) { return $null }
    $a = @($l.Groups[1].Value.Split('.')); $b = @($r.Groups[1].Value.Split('.'))
    for ($i = 0; $i -lt [Math]::Max($a.Count, $b.Count); $i++) {
        $x = '0'; if ($i -lt $a.Count) { $x = $a[$i] }
        $y = '0'; if ($i -lt $b.Count) { $y = $b[$i] }
        $c = Compare-LaNumber $x $y
        if ($c -ne 0) { return $c }
    }
    $preLeft = $l.Groups[2].Value; $preRight = $r.Groups[2].Value
    if (-not $preLeft -or -not $preRight) { return [int][bool]$preRight - [int][bool]$preLeft }
    $a = @($preLeft.Split('.')); $b = @($preRight.Split('.'))
    for ($i = 0; $i -lt [Math]::Min($a.Count, $b.Count); $i++) {
        $numberLeft = $a[$i] -match '\A[0-9]+\z'; $numberRight = $b[$i] -match '\A[0-9]+\z'
        if ($numberLeft -and $numberRight) { $c = Compare-LaNumber $a[$i] $b[$i] }
        elseif ($numberLeft) { $c = -1 } elseif ($numberRight) { $c = 1 }
        else { $c = [Math]::Sign([string]::CompareOrdinal($a[$i], $b[$i])) }
        if ($c -ne 0) { return $c }
    }
    return [Math]::Sign($a.Count - $b.Count)
}

function Assert-LaVersionOrder {
    # Refuză o versiune mai veche decât cea instalată (fără -AllowDowngrade). O versiune instalată necitibilă este spusă, nu ghicită.
    param([Parameter(Mandatory)][string] $Target, [Parameter(Mandatory)][string] $Version, [switch] $AllowDowngrade)
    $path = Join-LaPath $Target $script:VersionName
    $installed = ''
    if ([IO.File]::Exists($path) -and ([IO.FileInfo]$path).Length -le 1KB) { $installed = [IO.File]::ReadAllText($path).Trim() }
    if ($installed -notmatch '\A[0-9A-Za-z.+\-]{1,64}\z' -or $null -eq (Compare-LaVersion $installed $installed)) {
        Write-Host 'Atenție: versiunea instalată nu poate fi citită din VERSIUNE.txt; nu se poate verifica dacă pachetul este mai vechi.'
        return
    }
    $order = Compare-LaVersion $Version $installed
    if ($order -eq 0) { Write-Host "Reinstalare: aceeași versiune ($installed)."; return }
    if ($order -eq 1) { Write-Host "Actualizare de la versiunea $installed la $Version."; return }
    $problem = "pachetul are versiunea $Version, mai veche decât cea instalată ($installed)"
    if ($null -eq $order) { $problem = "versiunea pachetului ($Version) nu poate fi comparată cu cea instalată ($installed)" }
    if (-not $AllowDowngrade) { throw "Refuz: $problem. Dacă vreți intenționat această versiune, adăugați -AllowDowngrade." }
    Write-Host "Atenție: $problem; se continuă pentru că ați cerut -AllowDowngrade."
}

function Get-LaDataRootSddl {
    # Trebuie să fie identic cu DataRootGuard.RootSddl din aplicație (un test le compară).
    return 'O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)'
}

function Get-LaDataRootWarning {
    # $null când folderul de date lipsește sau este în regulă; altfel avertismentul. Conținutul nu este atins.
    param([Parameter(Mandatory)][string] $Path, [Parameter(Mandatory)][scriptblock] $GetAcl)
    $problem = $null
    if (Test-LaReparsePoint -Path $Path) { $problem = 'este o joncțiune sau o legătură' }
    elseif ([IO.File]::Exists($Path)) { $problem = 'este un fișier, nu un folder' }
    elseif ([IO.Directory]::Exists($Path) -and $script:TrustedOwners -notcontains (& $GetAcl $Path).Owner) { $problem = 'nu este deținut de Administratori, SYSTEM sau TrustedInstaller' }
    if (-not $problem) { return $null }
    return "Atenție: folderul de date $Path $problem. Aplicația vă va întreba despre el la prima pornire. Instalatorul nu îi modifică și nu îi șterge conținutul."
}

function Get-LaOwnFolders {
    # Numai folderele pe care le face instalatorul: direct în Root, .<fel>-<ediție>-<8 cifre hexazecimale>.
    param([Parameter(Mandatory)][string] $Root, [Parameter(Mandatory)][string] $Edition, [Parameter(Mandatory)][ValidateSet('old', 'staging', 'removing')][string] $Kind)
    if (-not [IO.Directory]::Exists($Root)) { return @() }
    $pattern = "\A\.$Kind-" + [regex]::Escape($Edition) + '-[0-9a-f]{8}\z'
    return @([IO.Directory]::GetDirectories($Root, ".$Kind-$Edition-*") | Where-Object { [IO.Path]::GetFileName($_) -match $pattern })
}

function Assert-LaOwnFolder {
    # Înainte de a muta sau șterge un rest: fără joncțiuni, iar proprietar și drept de scriere numai Administrators / SYSTEM / TrustedInstaller.
    param([Parameter(Mandatory)][string] $Path, [Parameter(Mandatory)][scriptblock] $GetAcl)
    Assert-LaNoReparsePoint -Path $Path
    Assert-LaSecure -Path $Path -GetAcl $GetAcl -Recurse
}

function Remove-LaTemporaryFolders {
    # Copiile pregătite (.staging-*) și folderele unei dezinstalări neterminate (.removing-*). Întoarce ce a șters și ce a rămas.
    param([Parameter(Mandatory)][string] $Root, [Parameter(Mandatory)][string] $Edition, [Parameter(Mandatory)][scriptblock] $GetAcl)
    $removed = @(); $left = @()
    foreach ($kind in 'staging', 'removing') {
        foreach ($folder in @(Get-LaOwnFolders -Root $Root -Edition $Edition -Kind $kind)) {
            try {
                Assert-LaOwnFolder -Path $folder -GetAcl $GetAcl
                Remove-LaTree -Path $folder
                Write-Host "Restul unei rulări întrerupte a fost șters: $folder"
                $removed += $folder
            } catch {
                Write-Host "Atenție: restul unei rulări întrerupte nu a fost șters: $folder. $($_.Exception.Message)"
                $left += $folder
            }
        }
    }
    return [pscustomobject]@{ Removed = $removed; Left = $left }
}

function Restore-LaPreviousVersion {
    # O actualizare oprită (Ctrl+C, eroare) după ce versiunea veche a fost mutată: se pune la loc; dacă nu se poate, se spune unde este.
    param([Parameter(Mandatory)][string] $Old, [Parameter(Mandatory)][string] $Target)
    if ([IO.Directory]::Exists($Target)) {
        Write-Host "ATENȚIE: instalarea nu s-a terminat. În $Target sunt fișierele versiunii noi, iar versiunea anterioară a rămas în $Old. Rulați din nou Instaleaza.cmd."
        return
    }
    try {
        Move-LaFolder $Old $Target
        Write-Host "Instalarea nu s-a terminat; versiunea anterioară a fost pusă la loc în $Target."
    } catch {
        Write-Host "ATENȚIE: versiunea anterioară nu a putut fi pusă la loc. Este întreagă în $Old; nu o ștergeți. Închideți programul care ține fișierele deschise și rulați din nou Instaleaza.cmd, care o pune la loc. $($_.Exception.Message)"
    }
}

function Remove-LaLeftovers {
    # Resturile .old-<ediție>-* ale unei înlocuiri TERMINATE se șterg și nu se pun niciodată la loc. Sunt resturi: cele însemnate
    # „.done” după o înlocuire reușită și, când aplicația este instalată, toate. Întoarce cele neînsemnate (înlocuire întreruptă).
    param([Parameter(Mandatory)][string] $Root, [Parameter(Mandatory)][string] $Edition, [Parameter(Mandatory)][bool] $Installed,
        [Parameter(Mandatory)][scriptblock] $GetAcl)
    if (-not [IO.Directory]::Exists($Root)) { return @() }
    $interrupted = @()
    foreach ($old in @(Get-LaOwnFolders -Root $Root -Edition $Edition -Kind 'old')) {
        $marker = "$old.done"
        if (-not $Installed -and -not [IO.File]::Exists($marker)) { $interrupted += $old; continue }
        try {
            if (-not [IO.File]::Exists($marker)) { [IO.File]::WriteAllText($marker, '') }
            Assert-LaOwnFolder -Path $old -GetAcl $GetAcl
            Remove-LaTree -Path $old
            [IO.File]::Delete($marker)
            Write-Host "Restul unei versiuni vechi a fost șters: $old"
        } catch { Write-Host "Atenție: restul unei versiuni vechi nu a putut fi șters: $old. $($_.Exception.Message)" }
    }
    foreach ($marker in @([IO.Directory]::GetFiles($Root, ".old-$Edition-*.done"))) {
        if (-not [IO.Directory]::Exists($marker.Substring(0, $marker.Length - 5))) { [IO.File]::Delete($marker) }
    }
    return $interrupted
}

function Invoke-LaInstall {
    param(
        [Parameter(Mandatory)][string] $Source,
        [Parameter(Mandatory)][string] $ProgramFiles,
        [Parameter(Mandatory)][hashtable] $Actions,
        [string] $Publisher = 'LogAnalyzer',
        [string] $ExpectedThumbprint,
        [switch] $PlanOnly,
        [switch] $SkipSelfTest,
        [switch] $AllowDowngrade,
        [string] $ProgramData
    )
    $expectedSigner = $null
    if ($ExpectedThumbprint) { $expectedSigner = ConvertTo-LaThumbprint $ExpectedThumbprint }
    $package = Test-LaPackage -Source $Source
    $edition = $package.Edition
    Write-Host "Pachet $edition, versiunea $($package.Version): integritate verificată ($($package.Entries.Count) fișiere)."
    if ($null -ne $package.SignatureBytes) {
        $signer = Get-LaManifestSigner -ManifestBytes $package.ManifestBytes -SignatureBytes $package.SignatureBytes
        if ($expectedSigner) {
            if ($signer.Thumbprint -ne $expectedSigner) { throw "Refuz: SHA256SUMS.p7s este semnat cu alt certificat ($($signer.Thumbprint)) decât cel cerut ($expectedSigner)." }
            Write-Host "Pachet autentic: SHA256SUMS, deci fiecare fișier listat, este semnat de $($signer.Subject), amprenta $($signer.Thumbprint), egală cu cea cerută. Lanțul de încredere și revocarea certificatului nu sunt verificate."
        } else {
            Write-Host "Pachetul are o semnătură a certificatului $($signer.Subject), amprenta $($signer.Thumbprint). Comparați amprenta cu cea primită de la furnizor pe altă cale; fără această comparație, semnătura nu spune cine a făcut pachetul."
        }
    } else {
        if ($expectedSigner) { throw "Refuz: se cere semnătura certificatului $expectedSigner, iar pachetul nu are semnătură (lipsește SHA256SUMS.p7s)." }
        Write-Host 'Integritate verificată; autenticitatea se verifică doar cu semnătură.'
    }

    $target = Get-LaTargetPath -ProgramFiles $ProgramFiles -Edition $edition
    $root = [IO.Path]::GetDirectoryName($target)
    if ((Test-LaUnderPath -Child $Source -Parent $root) -or (Test-LaUnderPath -Child $root -Parent $Source)) { throw 'Pachetul nu poate fi instalat din folderul de instalare. Copiați pachetul în alt loc.' }
    Assert-LaNoReparsePoint -Path $target
    if ([IO.Directory]::Exists($root)) { Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl }
    if ([IO.File]::Exists($target) -or [IO.File]::Exists($root)) { throw "Refuz: în locul folderului de instalare există un fișier: $target" }
    if (& $Actions.Running $target $edition) { throw "Aplicația $edition rulează. Închideți-o și reluați instalarea (instalatorul nu o oprește)." }

    # O înlocuire întreruptă (de exemplu pană de curent) lasă versiunea veche sub .old-*: se pune la loc.
    if (-not $PlanOnly) {
        $orphans = @(Remove-LaLeftovers -Root $root -Edition $edition -Installed ([IO.Directory]::Exists($target)) -GetAcl $Actions.GetAcl)
        if ($orphans.Count -gt 1) { throw "Refuz: mai multe versiuni vechi rămase în $root; verificați-le manual." }
        if ($orphans.Count -eq 1) {
            try { Assert-LaOwnFolder -Path $orphans[0] -GetAcl $Actions.GetAcl }
            catch { throw "Refuz: $($orphans[0]) are numele unei versiuni vechi lăsate de instalator, dar nu poate fi pus la loc. Arătați-l responsabilului de securitate. $($_.Exception.Message)" }
            Move-LaFolder $orphans[0] $target
            Write-Host 'O instalare întreruptă a fost găsită; versiunea anterioară a fost pusă la loc.'
        }
    }

    $upgrade = [IO.Directory]::Exists($target)
    $carry = @(); $preserve = @()
    if ($upgrade) {
        [void](Get-LaTreeFiles -Root $target)
        Assert-LaSecure -Path $target -GetAcl $Actions.GetAcl -Recurse
        Assert-LaVersionOrder -Target $target -Version $package.Version -AllowDowngrade:$AllowDowngrade
        $state = Get-LaInstalledState -Target $target
        $plan = Get-LaUpgradePlan -NewEntries $package.Entries -OldEntries $state.OldEntries -Existing $state.Existing
        $carry = @($plan.Carry); $preserve = @($plan.Preserve)
    }
    $result = [pscustomobject]@{
        Mode = $(if ($upgrade) { 'upgrade' } else { 'install' }); Edition = $edition; Version = $package.Version; Target = $target
        Carry = @($carry | ForEach-Object { $_.Path }); Preserve = @($preserve | ForEach-Object { $_.Path }); PreservedIn = $null
    }
    $dataRoot = $null
    if ($ProgramData) {
        $dataRoot = [IO.Path]::Combine((Get-LaFullPath $ProgramData), 'LogAnalyzer')
        $warning = Get-LaDataRootWarning -Path $dataRoot -GetAcl $Actions.GetAcl
        if ($warning) { Write-Host $warning }
    }
    if ($PlanOnly) { return $result }
    if ($dataRoot -and [IO.Directory]::Exists($dataRoot)) {
        Write-Host "Folderul de date $dataRoot este numai pentru Administratori și SYSTEM: dacă mai dă drepturi altor conturi (versiunile anterioare lăsau citire), aplicația le retrage la prima pornire și consemnează schimbarea."
    }

    $createdData = $false
    $installed = $false
    $replaced = $false
    $id = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $staging = [IO.Path]::Combine($root, ".staging-$edition-$id")
    $old = [IO.Path]::Combine($root, ".old-$edition-$id")
    $newRoot = -not [IO.Directory]::Exists($root)
    try {
        if ($newRoot) {
            [void][IO.Directory]::CreateDirectory($root)
            & $Actions.SetOwner $root
        }
        Assert-LaNoReparsePoint -Path $root
        Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl
        [void](Remove-LaTemporaryFolders -Root $root -Edition $edition -GetAcl $Actions.GetAcl)

        [void][IO.Directory]::CreateDirectory($staging)
        foreach ($e in $package.Entries) { Copy-LaFile -Source (Join-LaPath $Source $e.Path) -Destination (Join-LaPath $staging $e.Path) }
        [IO.File]::WriteAllBytes((Join-LaPath $staging $script:ManifestName), $package.ManifestBytes)
        if ($null -ne $package.SignatureBytes) { [IO.File]::WriteAllBytes((Join-LaPath $staging $script:SignatureName), $package.SignatureBytes) }
        foreach ($f in $carry) { Copy-LaFile -Source (Join-LaPath $target $f.Path) -Destination (Join-LaPath $staging $f.Path) }
        & $Actions.SetOwner $staging

        # Verificarea care contează (sursa poate fi un stick pe care se poate scrie): hash-urile la DESTINAȚIE, înainte de înlocuire.
        $expected = ConvertTo-LaHashMap $package.Entries
        foreach ($f in $carry) { $expected[$f.Path] = $f.Hash }
        Assert-LaStagedCopy -Staging $staging -Expected $expected -Package $package
        Assert-LaSecure -Path $staging -GetAcl $Actions.GetAcl -Recurse
        # La prima instalare folderul de date se creează restricționat, înainte ca vreun program să-l creeze cu drepturile moștenite.
        if ($dataRoot -and -not $upgrade -and -not [IO.Directory]::Exists($dataRoot) -and -not [IO.File]::Exists($dataRoot) -and -not (Test-LaReparsePoint -Path $dataRoot)) {
            & $Actions.CreateDataRoot $dataRoot
            $createdData = $true
            Write-Host "Folderul de date $dataRoot este creat numai pentru Administratori și SYSTEM; conturile standard nu au niciun drept în el."
            $warning = Get-LaDataRootWarning -Path $dataRoot -GetAcl $Actions.GetAcl
            if ($warning) { Write-Host $warning }
        }
        $signature = & $Actions.Signature (Join-LaPath $staging "$edition.exe")
        Write-Host (Get-LaSignatureVerdict -Signature $signature -ExpectedThumbprint $ExpectedThumbprint)

        # Se pornește numai copia verificată, dintr-un folder în care scriu doar administratorii.
        if ($SkipSelfTest) { Write-Host 'ATENȚIE: proba a fost sărită (-SkipSelfTest); nu s-a verificat că versiunea nouă pornește pe această stație.' }
        else {
            Invoke-LaSelfTest -Staging $staging -Edition $edition -Expected $expected -Actions $Actions
            Assert-LaStagedCopy -Staging $staging -Expected $expected -Package $package
        }
        $result.PreservedIn = Save-LaPreservedFiles -Files $preserve -Target $target -Root $root -Edition $edition

        if (& $Actions.Running $target $edition) { throw "Aplicația $edition rulează. Închideți-o și reluați instalarea." }
        $previous = & $Actions.GetRegistration $edition
        if ($upgrade) {
            try { Move-LaFolder $target $old }
            catch { throw "Versiunea instalată nu poate fi mutată (fișier deschis?). Nu s-a schimbat nimic. $($_.Exception.Message)" }
        }
        try {
            Move-LaFolder $staging $target
            & $Actions.Register ([pscustomobject]@{ Edition = $edition; Version = $package.Version; Publisher = $Publisher; Target = $target })
        } catch {
            $reason = $_.Exception.Message
            if ([IO.Directory]::Exists($target) -and -not [IO.Directory]::Exists($staging)) { Move-LaFolder $target $staging }
            if ($upgrade) { Move-LaFolder $old $target }
            try {
                if ($upgrade -and $previous) { & $Actions.Register $previous } else { & $Actions.Unregister $edition }
            } catch { Write-Host "Atenție: înregistrarea din Windows nu a putut fi refăcută: $($_.Exception.Message)" }
            throw "Instalarea a eșuat; $(if ($upgrade) { 'versiunea anterioară a rămas' } else { 'nu s-a instalat nimic' }). $reason"
        }
        $replaced = $true
        if ($upgrade) {
            # Înlocuirea s-a terminat: se însemnează vechea versiune înainte de ștergere, ca să nu poată fi pusă la loc.
            try { [IO.File]::WriteAllText("$old.done", '') } catch { Write-Host "Atenție: versiunea veche nu a putut fi însemnată: $old" }
            try { Remove-LaTree -Path $old; [IO.File]::Delete("$old.done") }
            catch { Write-Host "Atenție: versiunea veche nu a putut fi ștearsă complet: $old (se șterge la următoarea rulare)" }
        }
        $installed = $true
        return $result
    } finally {
        # Întâi versiunea anterioară (Ctrl+C sare peste „catch”, dar nu peste „finally”), apoi curățenia.
        if ($upgrade -and -not $replaced -and [IO.Directory]::Exists($old)) { Restore-LaPreviousVersion -Old $old -Target $target }
        if ($createdData -and -not $installed -and [IO.Directory]::Exists($dataRoot) -and [IO.Directory]::GetFileSystemEntries($dataRoot).Length -eq 0) {
            try { [IO.Directory]::Delete($dataRoot) } catch { Write-Host "Atenție: folderul gol a rămas: $dataRoot" }
        }
        if ([IO.Directory]::Exists($staging)) {
            try { Remove-LaTree -Path $staging } catch { Write-Host "Atenție: folderul temporar a rămas: $staging" }
        }
        # O primă instalare refuzată nu lasă în urmă folderul comun gol.
        if ($newRoot -and [IO.Directory]::Exists($root) -and [IO.Directory]::GetFileSystemEntries($root).Length -eq 0) {
            try { [IO.Directory]::Delete($root) } catch { Write-Host "Atenție: folderul gol a rămas: $root" }
        }
    }
}

function Invoke-LaUninstall {
    param(
        [Parameter(Mandatory)][string] $Edition,
        [Parameter(Mandatory)][string] $ProgramFiles,
        [Parameter(Mandatory)][hashtable] $Actions,
        [switch] $PlanOnly
    )
    # Folderul se calculează din ediție; InstallLocation din registru nu este folosit niciodată.
    $target = Get-LaTargetPath -ProgramFiles $ProgramFiles -Edition $Edition
    if (-not (Test-LaExactTarget -Path $target -ProgramFiles $ProgramFiles)) { throw "Refuz: folder neașteptat: $target" }
    $root = [IO.Path]::GetDirectoryName($target)
    Assert-LaNoReparsePoint -Path $target
    $result = [pscustomobject]@{ Edition = $Edition; Target = $target; Installed = [IO.Directory]::Exists($target); Preserve = @(); PreservedIn = $null; Removed = @(); Left = @() }
    if (& $Actions.Running $target $Edition) { throw "Aplicația $Edition rulează. Închideți-o și reluați dezinstalarea." }
    if (-not $result.Installed) {
        # O actualizare sau o dezinstalare întreruptă poate fi lăsat versiunea veche (cu license.lic) sub alt nume.
        if ($PlanOnly) {
            $result.Removed = @(foreach ($kind in 'old', 'staging', 'removing') { Get-LaOwnFolders -Root $root -Edition $Edition -Kind $kind })
            return $result
        }
        if ([IO.Directory]::Exists($root)) {
            Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl
            $saved = @()
            foreach ($old in @(Remove-LaLeftovers -Root $root -Edition $Edition -Installed $false -GetAcl $Actions.GetAcl)) {
                try {
                    Assert-LaOwnFolder -Path $old -GetAcl $Actions.GetAcl
                    $state = Get-LaInstalledState -Target $old
                    $keep = @(Get-LaUninstallPlan -OldEntries $state.OldEntries -Existing $state.Existing)
                    $copy = Save-LaPreservedFiles -Files $keep -Target $old -Root $root -Edition $Edition
                    if ($copy) { $saved += $copy; $result.Preserve += @($keep | ForEach-Object { $_.Path }) }
                    Remove-LaTree -Path $old
                    Write-Host "Versiunea rămasă de la o rulare întreruptă a fost ștearsă: $old"
                    $result.Removed += $old
                } catch {
                    Write-Host "Atenție: versiunea rămasă de la o rulare întreruptă nu a fost ștearsă: $old. $($_.Exception.Message)"
                    $result.Left += $old
                }
            }
            if ($saved.Count -gt 0) { $result.PreservedIn = $saved -join '; ' }
            $temporary = Remove-LaTemporaryFolders -Root $root -Edition $Edition -GetAcl $Actions.GetAcl
            $result.Removed += @($temporary.Removed)
            $result.Left += @($temporary.Left)
            if (@([IO.Directory]::GetFileSystemEntries($root)).Count -eq 0) { [IO.Directory]::Delete($root) }
        }
        & $Actions.Unregister $Edition
        return $result
    }
    [void](Get-LaTreeFiles -Root $target)
    $state = Get-LaInstalledState -Target $target
    $preserve = @(Get-LaUninstallPlan -OldEntries $state.OldEntries -Existing $state.Existing)
    $result.Preserve = @($preserve | ForEach-Object { $_.Path })
    if ($PlanOnly) { return $result }

    Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl
    $result.PreservedIn = Save-LaPreservedFiles -Files $preserve -Target $target -Root $root -Edition $Edition
    [void]@(Remove-LaLeftovers -Root $root -Edition $Edition -Installed $true -GetAcl $Actions.GetAcl)
    $result.Left = @((Remove-LaTemporaryFolders -Root $root -Edition $Edition -GetAcl $Actions.GetAcl).Left)
    $removing = [IO.Path]::Combine($root, ".removing-$Edition-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    try { Move-LaFolder $target $removing }
    catch { throw "Folderul programului nu poate fi mutat (fișier deschis?). Nu s-a șters nimic. $($_.Exception.Message)" }
    & $Actions.Unregister $Edition
    try { Remove-LaTree -Path $removing }
    catch { throw "Dezinstalare incompletă: au rămas fișiere în $removing. $($_.Exception.Message)" }
    if (@([IO.Directory]::GetFileSystemEntries($root)).Count -eq 0) { [IO.Directory]::Delete($root) }
    return $result
}

# ---------------------------------------------------------------- partea de Windows ----------------------------------------------------

# Scriptblock-urile de mai jos sunt legate de modul (văd funcțiile și variabilele $script:), de aceea nu folosesc GetNewClosure.
$script:UninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'

function Get-LaShortcutPath {
    param([Parameter(Mandatory)][string] $Edition)
    return [IO.Path]::Combine([Environment]::GetFolderPath('CommonPrograms'), $Edition.Replace('.', ' ') + '.lnk')
}

function Get-LaPowerShellPath { return [IO.Path]::Combine([Environment]::SystemDirectory, 'WindowsPowerShell\v1.0\powershell.exe') }

function Get-LaWindowsActions {
    $getAcl = {
        param($path)
        $acl = Get-Acl -LiteralPath $path
        [pscustomobject]@{
            Owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
            Aces  = @($acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
                Where-Object { $_.AccessControlType -eq 'Allow' } |
                ForEach-Object { [pscustomobject]@{ Sid = $_.IdentityReference.Value; Rights = [int]$_.FileSystemRights } })
        }
    }
    $setOwner = {
        param($path)
        $icacls = [IO.Path]::Combine([Environment]::SystemDirectory, 'icacls.exe')
        $out = & $icacls $path /setowner '*S-1-5-32-544' /T /C /L /Q
        if ($LASTEXITCODE -ne 0) { throw "Proprietarul folderului nu a putut fi setat: $path $out" }
    }
    $signature = {
        param($exe)
        $s = Get-AuthenticodeSignature -LiteralPath $exe
        $certificate = $s.SignerCertificate
        [pscustomobject]@{
            Status     = [string]$s.Status
            StatusMessage = [string]$s.StatusMessage
            Thumbprint = $(if ($certificate) { $certificate.Thumbprint } else { '' })
            Subject    = $(if ($certificate) { $certificate.Subject } else { '' })
        }
    }
    $createDataRoot = {
        # Proprietar Administrators; numai Administrators și SYSTEM (control total); fără moștenire din ProgramData. Aceeași descriere ca în aplicație.
        param($path)
        $security = New-Object Security.AccessControl.DirectorySecurity
        $security.SetSecurityDescriptorSddlForm((Get-LaDataRootSddl))
        # Folderul apare direct cu aceste drepturi (fără o clipă în care le are pe cele moștenite).
        if ($PSVersionTable.PSEdition -eq 'Desktop') { [void][IO.Directory]::CreateDirectory($path, $security) }
        else { [IO.FileSystemAclExtensions]::Create((New-Object IO.DirectoryInfo $path), $security) }
    }
    $selfTest = {
        param($exe, $report, $seconds)
        $start = New-Object Diagnostics.ProcessStartInfo
        $start.FileName = $exe
        $start.Arguments = '--self-test ' + (ConvertTo-LaArgument "--self-test-out=$report")
        $start.WorkingDirectory = [IO.Path]::GetDirectoryName($exe)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        # Procesul este ridicat: variabilele de mediu care încarcă cod în .NET nu trec din sesiunea utilizatorului.
        foreach ($name in @($start.EnvironmentVariables.Keys)) {
            if ($name -match '\A(DOTNET_|CORECLR_|COR_|COMPlus_)') { $start.EnvironmentVariables.Remove($name) }
        }
        $process = [Diagnostics.Process]::Start($start)
        try {
            if (-not $process.WaitForExit([int]$seconds * 1000)) {
                $process.Kill()
                [void]$process.WaitForExit(10000)
                return [pscustomobject]@{ ExitCode = -1; TimedOut = $true }
            }
            return [pscustomobject]@{ ExitCode = $process.ExitCode; TimedOut = $false }
        } finally { $process.Dispose() }
    }
    $running = {
        param($target, $edition)
        $processes = @(Get-Process | ForEach-Object { [pscustomobject]@{ Name = $_.ProcessName; Path = $_.Path } })
        Test-LaRunningFromTarget -Processes $processes -Target $target -Edition $edition
    }
    $register = {
        param($info)
        $exe = [IO.Path]::Combine($info.Target, "$($info.Edition).exe")
        $shell = New-Object -ComObject WScript.Shell
        $link = $shell.CreateShortcut((Get-LaShortcutPath -Edition $info.Edition))
        $link.TargetPath = $exe
        $link.WorkingDirectory = $info.Target
        $link.Save()
        $key = "$script:UninstallKey\$($info.Edition)"
        if (-not (Test-Path -LiteralPath $key)) { [void](New-Item -Path $key -Force) }
        $text = @{
            DisplayName     = 'LogAnalyzer (' + $info.Edition.Split('.')[1] + ')'
            DisplayVersion  = $info.Version
            Publisher       = $info.Publisher
            InstallLocation = $info.Target
            DisplayIcon     = $exe
            UninstallString = (Get-LaUninstallString -PowerShellPath (Get-LaPowerShellPath) -Target $info.Target -Edition $info.Edition)
        }
        foreach ($name in $text.Keys) { [void](New-ItemProperty -LiteralPath $key -Name $name -Value $text[$name] -PropertyType String -Force) }
        foreach ($name in 'NoModify', 'NoRepair') { [void](New-ItemProperty -LiteralPath $key -Name $name -Value 1 -PropertyType DWord -Force) }
    }
    $unregister = {
        param($edition)
        $link = Get-LaShortcutPath -Edition $edition
        if ([IO.File]::Exists($link)) { [IO.File]::Delete($link) }
        $key = "$script:UninstallKey\$edition"
        if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key -Recurse -Force }
    }
    $getRegistration = {
        param($edition)
        $key = "$script:UninstallKey\$edition"
        if (-not (Test-Path -LiteralPath $key)) { return $null }
        $p = Get-ItemProperty -LiteralPath $key
        $names = @($p.PSObject.Properties.Name)
        if ($names -notcontains 'DisplayVersion' -or $names -notcontains 'Publisher' -or $names -notcontains 'InstallLocation') { return $null }
        [pscustomobject]@{ Edition = $edition; Version = $p.DisplayVersion; Publisher = $p.Publisher; Target = $p.InstallLocation }
    }

    return @{ GetAcl = $getAcl; SetOwner = $setOwner; Signature = $signature; SelfTest = $selfTest; CreateDataRoot = $createDataRoot; Running = $running
              Register = $register; Unregister = $unregister; GetRegistration = $getRegistration }
}

Export-ModuleMember -Function *-La*
