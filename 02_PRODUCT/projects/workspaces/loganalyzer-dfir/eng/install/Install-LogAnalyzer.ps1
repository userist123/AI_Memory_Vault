<#
.SYNOPSIS
  Instalează sau actualizează ediția LogAnalyzer din folderul în care se află acest script (pachetul livrat).

.DESCRIPTION
  Cere drepturi de administrator. Verifică fiecare fișier din pachet față de SHA256SUMS, raportează semnătura executabilului și copiază
  în %ProgramFiles%\LogAnalyzer\<Ediție>. Nu folosește rețeaua. Înainte de înlocuire pornește executabilul versiunii noi, din copia
  verificată din folderul de instalare, cu --self-test (-SkipSelfTest îl sare). Datele și probele nu sunt atinse; license.lic existent
  se păstrează la actualizare.

.PARAMETER ExpectedThumbprint
  Amprenta certificatului de semnare primită de la furnizor pe alt canal. Se cere SHA256SUMS.p7s semnat cu acel certificat și executabilul
  semnat cu același certificat; altfel instalarea este refuzată.

.PARAMETER SkipSelfTest
  Sare proba (--self-test) a versiunii noi. Fără probă, o versiune care nu pornește pe stație o înlocuiește pe cea care mergea.

.PARAMETER AllowDowngrade
  Permite instalarea unei versiuni mai vechi decât cea instalată.

.EXAMPLE
  .\Install-LogAnalyzer.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $ExpectedThumbprint,
    [string] $Publisher = 'LogAnalyzer',
    [switch] $SkipSelfTest,
    [switch] $AllowDowngrade
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
# Numai modulele din folderul PowerShell: un modul pus în profilul utilizatorului nu poate înlocui comenzile de sistem.
$env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')

try {
    Import-Module ([IO.Path]::Combine($PSScriptRoot, 'LogAnalyzer.Installer.psm1')) -Force
    if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) { throw 'Rulați instalatorul în PowerShell pe 64 de biți.' }
    $planOnly = -not $PSCmdlet.ShouldProcess('LogAnalyzer', 'Instalare în Program Files')
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $admin = (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin -and -not $planOnly) { throw 'Instalarea cere drepturi de administrator: clic dreapta pe Instaleaza.cmd, apoi „Executare ca administrator”.' }
    [Environment]::CurrentDirectory = [Environment]::SystemDirectory

    $result = Invoke-LaInstall -Source $PSScriptRoot -ProgramFiles ([Environment]::GetFolderPath('ProgramFiles')) -Actions (Get-LaWindowsActions) `
        -Publisher $Publisher -ExpectedThumbprint $ExpectedThumbprint -PlanOnly:$planOnly -SkipSelfTest:$SkipSelfTest -AllowDowngrade:$AllowDowngrade `
        -ProgramData ([Environment]::GetFolderPath('CommonApplicationData'))

    if ($planOnly) {
        Write-Host "Simulare ($($result.Mode)): $($result.Edition) $($result.Version) -> $($result.Target). Nu s-a modificat nimic."
        foreach ($f in $result.Carry) { Write-Host "  se reia: $f" }
        foreach ($f in $result.Preserve) { Write-Host "  se păstrează deoparte: $f" }
    } else {
        Write-Host "Instalare reușită: $($result.Edition) $($result.Version) în $($result.Target)."
        if ($result.PreservedIn) { Write-Host "Fișierele modificate sau adăugate care nu se reiau au fost copiate în $($result.PreservedIn)." }
    }
    exit 0
} catch {
    Write-Host "EROARE: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
