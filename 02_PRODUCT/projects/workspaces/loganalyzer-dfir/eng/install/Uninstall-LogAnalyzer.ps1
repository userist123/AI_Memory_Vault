<#
.SYNOPSIS
  Dezinstalează o ediție LogAnalyzer: folderul programului, scurtătura din meniul Start și intrarea din „Aplicații instalate”.

.DESCRIPTION
  Datele și probele (cazuri, jurnal de audit sigilat, registre din %LOCALAPPDATA%\LogAnalyzer și %ProgramData%\LogAnalyzer) NU se șterg.
  license.lic și fișierele care nu vin din pachet sunt copiate în %ProgramFiles%\LogAnalyzer\_Pastrate\<Ediție>\<data> înainte de ștergere.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('LogAnalyzer.Standalone', 'LogAnalyzer.Retea', 'LogAnalyzer.Internet')]
    [string] $Edition,
    [switch] $Pause
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')

$code = 0
try {
    Import-Module ([IO.Path]::Combine($PSScriptRoot, 'LogAnalyzer.Installer.psm1')) -Force
    if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) { throw 'Rulați dezinstalarea în PowerShell pe 64 de biți.' }
    if (-not $Edition) {
        $present = @(Get-LaEditionNames | Where-Object { [IO.File]::Exists([IO.Path]::Combine($PSScriptRoot, "$_.exe")) })
        if ($present.Count -ne 1) { throw 'Precizați ediția: -Edition LogAnalyzer.Standalone | LogAnalyzer.Retea | LogAnalyzer.Internet.' }
        $Edition = $present[0]
    }
    $planOnly = -not $PSCmdlet.ShouldProcess($Edition, 'Dezinstalare')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $admin = (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin -and -not $planOnly) {
        # Lansat din „Aplicații instalate” fără drepturi: se cere ridicarea (UAC).
        $arguments = '-NoProfile -ExecutionPolicy Bypass -File ' + (ConvertTo-LaArgument $PSCommandPath) + " -Edition $Edition"
        if ($Pause) { $arguments += ' -Pause' }
        try { Start-Process -FilePath (Get-LaPowerShellPath) -ArgumentList $arguments -Verb RunAs }
        catch { throw 'Dezinstalarea cere drepturi de administrator.' }
        exit 0
    }
    # Folderul curent nu trebuie să țină blocat folderul care se șterge.
    [Environment]::CurrentDirectory = [Environment]::SystemDirectory
    Set-Location -LiteralPath ([Environment]::SystemDirectory)

    $result = Invoke-LaUninstall -Edition $Edition -ProgramFiles ([Environment]::GetFolderPath('ProgramFiles')) -Actions (Get-LaWindowsActions) -PlanOnly:$planOnly
    if ($planOnly) {
        if ($result.Installed) { Write-Host "Simulare: s-ar șterge $($result.Target). Nu s-a modificat nimic." }
        else {
            Write-Host "Simulare: $Edition nu are folderul programului. Nu s-a modificat nimic."
            foreach ($f in $result.Removed) { Write-Host "  rest al unei rulări întrerupte, s-ar șterge: $f" }
        }
        foreach ($f in $result.Preserve) { Write-Host "  se păstrează: $f" }
    } else {
        if ($result.Installed) { Write-Host "Dezinstalare reușită: $Edition." }
        elseif ($result.Removed.Count -gt 0) { Write-Host "$Edition nu avea folderul programului; au fost șterse resturile unei rulări întrerupte: $($result.Removed -join '; ')." }
        elseif ($result.Left.Count -eq 0) { Write-Host "$Edition nu era instalată; scurtătura și intrarea din Windows au fost eliminate dacă existau." }
        if ($result.PreservedIn) { Write-Host "license.lic și celelalte fișiere care nu vin din pachet sunt în: $($result.PreservedIn)" }
        if ($result.Left.Count -gt 0) {
            Write-Host "ATENȚIE: dezinstalarea nu este completă; au rămas pe disc: $($result.Left -join '; '). Motivul este scris mai sus."
            $code = 1
        }
    }
    Write-Host 'Datele și probele (cazuri, audit, registre din %LOCALAPPDATA%\LogAnalyzer și %ProgramData%\LogAnalyzer) NU au fost șterse.'
} catch {
    Write-Host "EROARE: $($_.Exception.Message)" -ForegroundColor Red
    $code = 1
}
if ($Pause) { [void](Read-Host 'Apăsați Enter pentru a închide') }
exit $code
