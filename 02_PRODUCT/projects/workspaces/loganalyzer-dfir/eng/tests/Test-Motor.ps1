# Self-test of eng/Motor.psm1 and eng/Assert-MotorInPackage.ps1 (made-up files, no cargo, no network; runs on any system).  pwsh eng/tests/Test-Motor.ps1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$eng = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $eng 'Motor.psm1') -Force
$assert = Join-Path $eng 'Assert-MotorInPackage.ps1'
$script:failures = 0
function Check([bool] $condition, [string] $name) {
    if ($condition) { Write-Host "  ok:   $name" } else { $script:failures++; Write-Host "  FAIL: $name" }
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('motor-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    # ---- the fingerprint inside an executable ----
    $latin = [Text.Encoding]::Latin1
    function Attribute([string] $value) { "`u{1}`u{0}" + [char]13 + 'LaMotorSha256' + [char]$value.Length + $value + "`u{0}`u{0}" }
    function New-Exe([string] $name, [string[]] $parts) { $path = Join-Path $root $name; [IO.File]::WriteAllBytes($path, $latin.GetBytes(-join $parts)); return $path }
    $a = 'A1' * 32; $b = 'b2' * 32
    Check ((Get-CompiledMotorSha256 -Executable (New-Exe 'one.exe' 'MZ', ('x' * 500), (Attribute $a), ('y' * 500))) -join ',' -ceq $a.ToLowerInvariant()) 'the compiled value is found, in lower case'
    # The pieces are 16 MB: the value may lie across their border, at any place.
    foreach ($before in 1, 40, 81) {
        $path = New-Exe 'border.exe' ('x' * (16MB - $before)), (Attribute $a).Substring(2), ('y' * 100)
        Check ((Get-CompiledMotorSha256 -Executable $path) -join ',' -ceq $a.ToLowerInvariant()) "across the border of two pieces ($before bytes before it): found once"
    }
    Check ((Get-CompiledMotorSha256 -Executable (New-Exe 'two.exe' (Attribute $a), 'x', (Attribute $b))).Count -eq 2) 'two values are both reported'
    Check ((Get-CompiledMotorSha256 -Executable (New-Exe 'none.exe' 'MZ', $latin.GetString([Text.Encoding]::Unicode.GetBytes('LaMotorSha256')), $a)).Count -eq 0) 'the name of the key alone (UTF-16) is no value'
    Check ((Get-CompiledMotorSha256 -Executable (New-Exe 'short.exe' (Attribute ('A' * 63)))).Count -eq 0) 'a value that is not a SHA-256 does not count'

    # ---- the package ----
    $package = Join-Path $root 'pachet (x) & y'
    New-Item -ItemType Directory -Path $package | Out-Null
    $motor = Join-Path $package 'LogAnalyzer.Motor.exe'
    function Assert-Exit([int] $expected, [string] $what) {
        & $assert -PackageDirectory $package -Edition 'LogAnalyzer.Retea' *> $null
        Check ($LASTEXITCODE -eq $expected) "$what (exit $LASTEXITCODE)"
    }
    function Set-Application([string[]] $parts) { [IO.File]::WriteAllBytes((Join-Path $package 'LogAnalyzer.Retea.exe'), $latin.GetBytes(-join $parts)) }
    [IO.File]::WriteAllText($motor, 'motorul')
    $hash = (Get-FileHash -LiteralPath $motor -Algorithm SHA256).Hash
    Assert-Exit 1 'no application in the folder: refused'
    Set-Application 'MZ', (Attribute $hash), 'x'
    Assert-Exit 0 'the engine whose SHA-256 is compiled into the application: accepted'
    Set-Application 'MZ', (Attribute $hash.ToLowerInvariant()), 'x'
    Assert-Exit 0 'the same in lower case: accepted'
    Set-Application 'MZ'
    Assert-Exit 1 'an application built without the engine: refused'
    Set-Application 'MZ', (Attribute $hash), (Attribute $hash)
    Assert-Exit 1 'two values: refused'
    Set-Application 'MZ', (Attribute $hash)
    [IO.File]::AppendAllText($motor, 'semnat din nou')
    Assert-Exit 1 'an engine changed after the publish (signed again): refused'
    Remove-Item -LiteralPath $motor
    Assert-Exit 1 'no engine in the folder: refused'

    # ---- the DLLs a program asks for: a managed library for any processor asks for exactly one ----
    $library = Join-Path $root 'biblioteca.dll'
    Add-Type -TypeDefinition 'public class MotorTestLibrary { }' -OutputAssembly $library
    Check ((Get-ImportedDll -Path $library) -join ',' -eq 'mscoree.dll') 'import table read'

    # ---- versions ----
    $crate = Join-Path $root 'crate'
    New-Item -ItemType Directory -Path $crate | Out-Null
    [IO.File]::WriteAllText((Join-Path $crate 'Cargo.toml'), "[dependencies]`nversion = `"9.9.9`"`n`n[package]`nname = `"x`"`nversion = `"1.2.3`"`nrust-version = `"1.97`"`n")
    [IO.File]::WriteAllText((Join-Path $crate 'rust-toolchain.toml'), "[toolchain]`nchannel = `"1.97.0`"`n")
    Check ((Get-MotorVersion -CrateDirectory $crate) -ceq '1.2.3') 'version of the crate, from [package] only'
    Check ((Get-PinnedRustVersion -CrateDirectory $crate) -ceq '1.97.0') 'pinned toolchain'
    [IO.File]::WriteAllText((Join-Path $crate 'rust-toolchain.toml'), "[toolchain]`nchannel = `"stable`"`n")
    $refused = $false; try { $null = Get-PinnedRustVersion -CrateDirectory $crate } catch { $refused = $true }
    Check $refused 'a toolchain that is not a fixed version: refused'
    [IO.File]::WriteAllText((Join-Path $crate 'Cargo.toml'), "[package]`nname = `"x`"`n`n[profile.release]`nversion = `"1`"`n")
    $refused = $false; try { $null = Get-MotorVersion -CrateDirectory $crate } catch { $refused = $true }
    Check $refused 'no version in [package]: refused'

    # ---- the standard library, from the manifest inside the toolchain ----
    $lib = Join-Path $root 'toolchain/lib/rustlib'
    New-Item -ItemType Directory -Path $lib | Out-Null
    $release = "manifest-version = `"2`"`n`n[pkg.rust-std.target.aarch64-pc-windows-msvc]`navailable = true`nxz_hash = `"$('0' * 64)`"`nxz_url = `"https://x/arm.tar.xz`"`n`n" +
        "[pkg.rust-std.target.x86_64-pc-windows-msvc]`navailable = true`nhash = `"$('1' * 64)`"`nxz_hash = `"$('c' * 64)`"`nxz_url = `"https://x/std.tar.xz`"`n`n[pkg.rust-std]`nversion = `"1.97.0 (2d8144b78 2026-07-07)`"`n"
    [IO.File]::WriteAllText((Join-Path $lib 'multirust-channel-manifest.toml'), $release)
    $std = Get-RustStandardLibrary -Sysroot (Join-Path $root 'toolchain')
    Check ($std.Version -ceq '1.97.0' -and $std.Sha256 -ceq 'c' * 64 -and $std.Url -ceq 'https://x/std.tar.xz') 'standard library: version, hash and archive of the target'
    $refused = $false; try { $null = Get-RustStandardLibrary -Sysroot (Join-Path $root 'toolchain') -Target 'x86_64-pc-windows-gnu' } catch { $refused = $true }
    Check $refused 'a target the release does not describe: refused'
} finally { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
if ($script:failures -gt 0) { Write-Host "::error::Test-Motor: $script:failures verificări au eșuat"; exit 1 }
Write-Host 'Test-Motor: toate verificările au trecut'
exit 0
