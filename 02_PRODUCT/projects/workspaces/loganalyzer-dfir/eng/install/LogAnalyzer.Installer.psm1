# Logica instalatorului LogAnalyzer. Rulează pe Windows PowerShell 5.1 (stație izolată, fără PowerShell 7) și pe PowerShell 7.
#
# Ce ține de Windows (drepturi NTFS, registru, scurtătură, semnătură, procese) stă în Get-LaWindowsActions; restul primește acele acțiuni
# ca parametru și rulează pe orice sistem (eng/tests/Test-Installer.ps1).
#
# SHA256SUMS dovedește doar integritatea (stricare accidentală sau modificare parțială). Cine rescrie și SHA256SUMS este oprit numai de semnătură.

Set-StrictMode -Version Latest

$script:Editions = @('LogAnalyzer.Standalone', 'LogAnalyzer.Retea', 'LogAnalyzer.Internet')
$script:ManifestName = 'SHA256SUMS'
$script:LicenseName = 'license.lic'
$script:VersionName = 'VERSIUNE.txt'
$script:PreservedName = '_Pastrate'
$script:MaxManifestBytes = 2MB
$script:MaxManifestEntries = 5000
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

function Remove-LaTree {
    # Ștergere recursivă numai după ce s-a verificat că nu există joncțiuni înăuntru.
    param([Parameter(Mandatory)][string] $Path)
    if (Test-LaReparsePoint -Path $Path) { throw "Refuz: $Path este o joncțiune sau o legătură (reparse point)." }
    [void](Get-LaTreeFiles -Root $Path)
    [IO.Directory]::Delete($Path, $true)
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
    foreach ($file in @(Get-LaTreeFiles -Root $Source)) {
        if ($file -ieq $script:ManifestName) { continue }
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
    return [pscustomobject]@{ Edition = $edition; Version = $version; Entries = $entries; ManifestBytes = $bytes }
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
        if ($null -eq $f -or $f.Path -ieq $script:ManifestName) { continue }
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
        $null -ne $_ -and $_.Path -ine $script:ManifestName -and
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
    $trusted = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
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
    # Raportează starea Authenticode; refuză o semnătură care nu corespunde conținutului și, cu -ExpectedThumbprint, orice altceva
    # decât o semnătură validă a acelui certificat.
    param([Parameter(Mandatory)] $Signature, [string] $ExpectedThumbprint)
    if ($Signature.Status -eq 'HashMismatch') { throw 'Refuz: semnătura executabilului nu corespunde conținutului (fișier modificat după semnare).' }
    if ($ExpectedThumbprint) {
        $expected = ($ExpectedThumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
        if ($expected.Length -ne 40) { throw 'Amprenta așteptată (-ExpectedThumbprint) trebuie să aibă 40 de cifre hexazecimale.' }
        if ($Signature.Status -ne 'Valid') { throw "Refuz: se cere semnătura certificatului $expected, iar executabilul nu are o semnătură validă (stare: $($Signature.Status))." }
        if ($Signature.Thumbprint -ine $expected) { throw "Refuz: executabilul este semnat cu alt certificat ($($Signature.Thumbprint))." }
    }
    if ($Signature.Status -eq 'Valid') { return "Semnătură Authenticode validă: $($Signature.Subject) (amprenta $($Signature.Thumbprint))." }
    if ($Signature.Status -eq 'NotSigned') { return 'Executabil nesemnat. Integritate verificată; autenticitatea se verifică doar cu semnătură.' }
    return "Semnătura nu poate fi confirmată (stare: $($Signature.Status)). Integritate verificată; autenticitatea se verifică doar cu semnătură."
}

function Test-LaRunningFromTarget {
    # Fail-closed: un proces cu numele ediției a cărui cale nu poate fi citită este socotit ca rulând din folder.
    param($Processes, [Parameter(Mandatory)][string] $Target, [Parameter(Mandatory)][string] $Edition)
    foreach ($p in @($Processes)) {
        if ($null -eq $p) { continue }
        if ($p.Path) { if (Test-LaUnderPath -Child $p.Path -Parent $Target) { return $true } }
        elseif ($p.Name -ieq $Edition) { return $true }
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

function Invoke-LaInstall {
    param(
        [Parameter(Mandatory)][string] $Source,
        [Parameter(Mandatory)][string] $ProgramFiles,
        [Parameter(Mandatory)][hashtable] $Actions,
        [string] $Publisher = 'LogAnalyzer',
        [string] $ExpectedThumbprint,
        [switch] $PlanOnly
    )
    $package = Test-LaPackage -Source $Source
    $edition = $package.Edition
    Write-Host "Pachet $edition, versiunea $($package.Version): integritate verificată ($($package.Entries.Count) fișiere)."
    Write-Host 'Integritate verificată; autenticitatea se verifică doar cu semnătură.'

    $target = Get-LaTargetPath -ProgramFiles $ProgramFiles -Edition $edition
    $root = [IO.Path]::GetDirectoryName($target)
    if ((Test-LaUnderPath -Child $Source -Parent $root) -or (Test-LaUnderPath -Child $root -Parent $Source)) { throw 'Pachetul nu poate fi instalat din folderul de instalare. Copiați pachetul în alt loc.' }
    Assert-LaNoReparsePoint -Path $target
    if ([IO.Directory]::Exists($root)) { Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl }
    if ([IO.File]::Exists($target) -or [IO.File]::Exists($root)) { throw "Refuz: în locul folderului de instalare există un fișier: $target" }
    if (& $Actions.Running $target $edition) { throw "Aplicația $edition rulează. Închideți-o și reluați instalarea (instalatorul nu o oprește)." }

    # O înlocuire întreruptă (de exemplu pană de curent) lasă versiunea veche sub .old-*: se pune la loc.
    if (-not $PlanOnly -and -not [IO.Directory]::Exists($target) -and [IO.Directory]::Exists($root)) {
        $orphans = @([IO.Directory]::GetDirectories($root, ".old-$edition-*"))
        if ($orphans.Count -gt 1) { throw "Refuz: mai multe versiuni vechi rămase în $root; verificați-le manual." }
        if ($orphans.Count -eq 1) {
            Assert-LaNoReparsePoint -Path $orphans[0]
            [IO.Directory]::Move($orphans[0], $target)
            Write-Host 'O instalare întreruptă a fost găsită; versiunea anterioară a fost pusă la loc.'
        }
    }

    $upgrade = [IO.Directory]::Exists($target)
    $carry = @(); $preserve = @()
    if ($upgrade) {
        [void](Get-LaTreeFiles -Root $target)
        Assert-LaSecure -Path $target -GetAcl $Actions.GetAcl -Recurse
        $state = Get-LaInstalledState -Target $target
        $plan = Get-LaUpgradePlan -NewEntries $package.Entries -OldEntries $state.OldEntries -Existing $state.Existing
        $carry = @($plan.Carry); $preserve = @($plan.Preserve)
    }
    $result = [pscustomobject]@{
        Mode = $(if ($upgrade) { 'upgrade' } else { 'install' }); Edition = $edition; Version = $package.Version; Target = $target
        Carry = @($carry | ForEach-Object { $_.Path }); Preserve = @($preserve | ForEach-Object { $_.Path }); PreservedIn = $null
    }
    if ($PlanOnly) { return $result }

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
        foreach ($stale in [IO.Directory]::GetDirectories($root, ".staging-$edition-*")) { Remove-LaTree -Path $stale }

        [void][IO.Directory]::CreateDirectory($staging)
        foreach ($e in $package.Entries) { Copy-LaFile -Source (Join-LaPath $Source $e.Path) -Destination (Join-LaPath $staging $e.Path) }
        [IO.File]::WriteAllBytes((Join-LaPath $staging $script:ManifestName), $package.ManifestBytes)
        foreach ($f in $carry) { Copy-LaFile -Source (Join-LaPath $target $f.Path) -Destination (Join-LaPath $staging $f.Path) }
        $result.PreservedIn = Save-LaPreservedFiles -Files $preserve -Target $target -Root $root -Edition $edition
        & $Actions.SetOwner $staging

        # Verificarea care contează (sursa poate fi un stick pe care se poate scrie): hash-urile la DESTINAȚIE, înainte de înlocuire.
        $expected = ConvertTo-LaHashMap $package.Entries
        foreach ($f in $carry) { $expected[$f.Path] = $f.Hash }
        $staged = @(Get-LaTreeFiles -Root $staging | Where-Object { $_ -ine $script:ManifestName })
        if ($staged.Count -ne $expected.Count) { throw 'Copia nu are exact fișierele așteptate.' }
        foreach ($file in $staged) {
            if (-not $expected.ContainsKey($file) -or (Get-LaFileSha256 -Path (Join-LaPath $staging $file)) -cne $expected[$file]) {
                throw "Copia diferă de pachetul verificat: $file"
            }
        }
        Assert-LaSecure -Path $staging -GetAcl $Actions.GetAcl -Recurse
        $signature = & $Actions.Signature (Join-LaPath $staging "$edition.exe")
        Write-Host (Get-LaSignatureVerdict -Signature $signature -ExpectedThumbprint $ExpectedThumbprint)

        if (& $Actions.Running $target $edition) { throw "Aplicația $edition rulează. Închideți-o și reluați instalarea." }
        $previous = & $Actions.GetRegistration $edition
        if ($upgrade) {
            try { [IO.Directory]::Move($target, $old) }
            catch { throw "Versiunea instalată nu poate fi mutată (fișier deschis?). Nu s-a schimbat nimic. $($_.Exception.Message)" }
        }
        try {
            [IO.Directory]::Move($staging, $target)
            & $Actions.Register ([pscustomobject]@{ Edition = $edition; Version = $package.Version; Publisher = $Publisher; Target = $target })
        } catch {
            $reason = $_.Exception.Message
            if ([IO.Directory]::Exists($target) -and -not [IO.Directory]::Exists($staging)) { [IO.Directory]::Move($target, $staging) }
            if ($upgrade) { [IO.Directory]::Move($old, $target) }
            try {
                if ($upgrade -and $previous) { & $Actions.Register $previous } else { & $Actions.Unregister $edition }
            } catch { Write-Host "Atenție: înregistrarea din Windows nu a putut fi refăcută: $($_.Exception.Message)" }
            throw "Instalarea a eșuat; $(if ($upgrade) { 'versiunea anterioară a rămas' } else { 'nu s-a instalat nimic' }). $reason"
        }
        if ($upgrade) {
            try { Remove-LaTree -Path $old }
            catch { Write-Host "Atenție: versiunea veche nu a putut fi ștearsă complet: $old" }
        }
        return $result
    } finally {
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
    $result = [pscustomobject]@{ Edition = $Edition; Target = $target; Installed = [IO.Directory]::Exists($target); Preserve = @(); PreservedIn = $null }
    if (& $Actions.Running $target $Edition) { throw "Aplicația $Edition rulează. Închideți-o și reluați dezinstalarea." }
    if (-not $result.Installed) {
        if (-not $PlanOnly) { & $Actions.Unregister $Edition }
        return $result
    }
    [void](Get-LaTreeFiles -Root $target)
    $state = Get-LaInstalledState -Target $target
    $preserve = @(Get-LaUninstallPlan -OldEntries $state.OldEntries -Existing $state.Existing)
    $result.Preserve = @($preserve | ForEach-Object { $_.Path })
    if ($PlanOnly) { return $result }

    Assert-LaSecure -Path $root -GetAcl $Actions.GetAcl
    $result.PreservedIn = Save-LaPreservedFiles -Files $preserve -Target $target -Root $root -Edition $Edition
    $removing = [IO.Path]::Combine($root, ".removing-$Edition-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    try { [IO.Directory]::Move($target, $removing) }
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
            Thumbprint = $(if ($certificate) { $certificate.Thumbprint } else { '' })
            Subject    = $(if ($certificate) { $certificate.Subject } else { '' })
        }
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

    return @{ GetAcl = $getAcl; SetOwner = $setOwner; Signature = $signature; Running = $running
              Register = $register; Unregister = $unregister; GetRegistration = $getRegistration }
}

Export-ModuleMember -Function *-La*
