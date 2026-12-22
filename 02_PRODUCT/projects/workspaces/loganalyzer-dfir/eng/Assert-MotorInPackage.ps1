<#
.SYNOPSIS
  Checks that the published folder has the engine (LogAnalyzer.Motor.exe) and that its SHA-256 is the one compiled into the application, which starts no
  other file. Exit 1 otherwise. That the engine really starts is proven by the self-test of the installed application (Assert-SelfTestReport.ps1).
.EXAMPLE
  ./eng/Assert-MotorInPackage.ps1 -PackageDirectory publish/LogAnalyzer.Retea/win-x64 -Edition LogAnalyzer.Retea
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $PackageDirectory, [Parameter(Mandatory)][string] $Edition)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Motor.psm1') -Force
function Fail([string] $message) { Write-Host "::error::$message"; exit 1 }

$name = Get-MotorFileName
$motor = Join-Path $PackageDirectory $name
$exe = Join-Path $PackageDirectory "$Edition.exe"
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { Fail "Nu există $Edition.exe în $PackageDirectory" }
if (-not (Test-Path -LiteralPath $motor -PathType Leaf)) { Fail "$name lipsește din $PackageDirectory (publicare fără LaMotorPath?)" }
$compiled = Get-CompiledMotorSha256 -Executable $exe
if ($compiled.Count -ne 1) { Fail "$Edition.exe conține $($compiled.Count) amprente ale motorului, se aștepta una" }
$actual = (Get-FileHash -LiteralPath $motor -Algorithm SHA256).Hash.ToLowerInvariant()
if ($compiled[0] -cne $actual) { Fail "$name are amprenta $actual, iar $Edition.exe pornește numai $($compiled[0]) (motor semnat sau schimbat după publicare?)" }
Write-Host "OK: $name, SHA-256 $actual, este cel încorporat în $Edition.exe"
exit 0
