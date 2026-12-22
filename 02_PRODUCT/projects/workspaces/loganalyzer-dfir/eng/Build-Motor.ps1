<#
.SYNOPSIS
  Builds the engine that reads event logs (LogAnalyzer.Motor, Rust) and puts it in -OutputDirectory as LogAnalyzer.Motor.exe. Writes its full path.
.DESCRIPTION
  The application gets the SHA-256 of this file at build (MSBuild property LaMotorPath, eng/Motor.targets) and starts no other file, so nothing may
  change it afterwards: with a certificate it is signed (eng/Sign-PackageFiles.ps1) before the application is built, and never again.

  Refused, besides a failed build: another toolchain than the one in rust-toolchain.toml, a program that asks for a DLL a bare Windows does not have
  (the Visual C++ runtime: the build machine has it, so nothing else would notice), a program that does not start here or says another version.

  Network: cargo needs none (the crate has no dependencies); rustup downloads the pinned toolchain when the machine does not have it.
.EXAMPLE
  $motor = ./eng/Build-Motor.ps1 -OutputDirectory "$env:RUNNER_TEMP/motor"
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string] $OutputDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Motor.psm1') -Force
function Refuse([string] $message) { Write-Host "::error::Motor: $message"; throw $message }

$crate = Join-Path (Split-Path $PSScriptRoot -Parent) 'LogAnalyzer.Motor'
if (-not (Test-Path -LiteralPath (Join-Path $crate 'Cargo.toml') -PathType Leaf)) { Refuse "lipsesc sursele motorului: $crate" }
$output = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
# These would replace the flags of .cargo/config.toml (static C runtime, control flow guard, DLLs only from System32) without a word.
foreach ($name in 'RUSTFLAGS', 'CARGO_ENCODED_RUSTFLAGS', 'CARGO_BUILD_RUSTFLAGS', 'CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS') {
    if (Test-Path "Env:$name") { Write-Host "Variabila $name este ignorată la compilarea motorului."; Remove-Item "Env:$name" }
}

Push-Location $crate                           # rustup and cargo read rust-toolchain.toml and .cargo/config.toml of the current folder
try {
    $rustc = (rustc --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { Refuse "rustc nu a pornit (cod $LASTEXITCODE)" }
    $pinned = Get-PinnedRustVersion -CrateDirectory $crate
    if (-not $rustc.StartsWith("rustc $pinned ", [StringComparison]::Ordinal)) { Refuse "se cere Rust $pinned, iar mașina folosește: $rustc" }
    # cargo itself says which file it built: its name and folder are the crate's business (rustc accepts no dot in the name of a program).
    $messages = @(cargo build --release --locked --target-dir (Join-Path $output 'build') --message-format=json-render-diagnostics)
    if ($LASTEXITCODE -ne 0) { Refuse "cargo build a eșuat (cod $LASTEXITCODE)" }
} finally { Pop-Location }
$built = @($messages | ForEach-Object { $_ | ConvertFrom-Json } |
    Where-Object { $_.reason -eq 'compiler-artifact' -and $_.executable -and $_.target.kind -contains 'bin' } | ForEach-Object { $_.executable })
if ($built.Count -ne 1) { Refuse "cargo a construit $($built.Count) programe, se aștepta unul" }
$motor = Join-Path $output (Get-MotorFileName)
Copy-Item -LiteralPath $built[0] -Destination $motor -Force

if ($IsWindows) {
    $imports = Get-ImportedDll -Path $motor
    Write-Host "DLL-uri cerute la pornire: $($imports -join ', ')"
    $missing = @($imports | Where-Object { $_ -match '^(vcruntime|msvcp|msvcr|concrt|vcomp)\d' })
    if ($missing.Count -gt 0) { Refuse "cere $($missing -join ', '), care lipsește pe un Windows curat (runtime C static: LogAnalyzer.Motor/.cargo/config.toml)" }
}
$version = Get-MotorVersion -CrateDirectory $crate
$said = (& $motor --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $said -cne "LogAnalyzer.Motor $version flux 1") { Refuse "la --version răspunde '$said' (cod $LASTEXITCODE), se aștepta 'LogAnalyzer.Motor $version flux 1'" }
Write-Host "OK: $said, $rustc, $([Math]::Round((Get-Item -LiteralPath $motor).Length / 1KB)) KB, SHA-256 $((Get-FileHash -LiteralPath $motor -Algorithm SHA256).Hash.ToLowerInvariant())"
return $motor
