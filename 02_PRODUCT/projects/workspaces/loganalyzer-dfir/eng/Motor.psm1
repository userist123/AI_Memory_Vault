# What the build knows about the engine that reads event logs (LogAnalyzer.Motor.exe, written in Rust, eng/Motor.targets).
# Used by Build-Motor.ps1, Assert-MotorInPackage.ps1 and New-EditionSbom.ps1; tested by tests/Test-Motor.ps1. No network.

Set-StrictMode -Version Latest

$script:FileName = 'LogAnalyzer.Motor.exe'
$script:MetadataKey = 'LaMotorSha256'

function Get-MotorFileName { return $script:FileName }

function Get-CompiledMotorSha256 {
    # The SHA-256 that eng/Motor.targets compiled into LogAnalyzer.Dfir.Core, read from outside. The assembly lies uncompressed inside the single-file
    # executable, so its attribute AssemblyMetadata("LaMotorSha256", "<64 hex digits>") is there byte by byte (ECMA-335 II.23.3): the length of the key,
    # the key, the length of the value, the value, no named argument. Returns every value found: none = a build without the engine.
    param([Parameter(Mandatory)][string] $Executable)
    $length = $script:MetadataKey.Length
    $pattern = [regex]::new(('\x{0:X2}{1}\x40([0-9A-Fa-f]{{64}})\x00\x00' -f $length, $script:MetadataKey), 'CultureInvariant')
    $tail = $length + 67                       # one byte less than a whole value: nothing is found twice, nothing is lost between two pieces
    $found = [Collections.Generic.List[string]]::new()
    $buffer = [byte[]]::new(16MB)
    $kept = 0
    $stream = [IO.File]::OpenRead($Executable)
    try {
        while (($read = $stream.Read($buffer, $kept, $buffer.Length - $kept)) -gt 0) {
            $size = $kept + $read
            foreach ($m in $pattern.Matches([Text.Encoding]::Latin1.GetString($buffer, 0, $size))) { $found.Add($m.Groups[1].Value.ToLowerInvariant()) }
            $kept = [Math]::Min($size, $tail)
            [Array]::Copy($buffer, $size - $kept, $buffer, 0, $kept)
        }
    } finally { $stream.Dispose() }
    return , $found.ToArray()
}

function Get-ImportedDll {
    # The DLLs without which Windows does not start a program (import table of the PE file).
    param([Parameter(Mandatory)][string] $Path)
    $bytes = [IO.File]::ReadAllBytes($Path)
    $headers = [Reflection.PortableExecutable.PEHeaders]::new([IO.MemoryStream]::new($bytes))
    function Get-FileOffset([int] $rva) {
        $i = $headers.GetContainingSectionIndex($rva)
        if ($i -lt 0) { throw "$($Path): tabelul de importuri iese din secțiunile fișierului" }
        return $rva - $headers.SectionHeaders[$i].VirtualAddress + $headers.SectionHeaders[$i].PointerToRawData
    }
    $names = [Collections.Generic.List[string]]::new()
    $table = $headers.PEHeader.ImportTableDirectory
    if ($table.Size -gt 0) {
        for ($entry = Get-FileOffset $table.RelativeVirtualAddress; ($name = [BitConverter]::ToInt32($bytes, $entry + 12)) -ne 0; $entry += 20) {
            $start = Get-FileOffset $name
            $names.Add([Text.Encoding]::ASCII.GetString($bytes, $start, [Array]::IndexOf($bytes, [byte]0, $start) - $start))
        }
    }
    return , $names.ToArray()
}

function Get-MotorVersion {
    # The version in the [package] section of Cargo.toml.
    param([Parameter(Mandatory)][string] $CrateDirectory)
    $m = [regex]::Match([IO.File]::ReadAllText((Join-Path $CrateDirectory 'Cargo.toml')), '(?ms)^\[package\]\s*$(?:(?!^\[).)*?^version\s*=\s*"([^"]+)"')
    if (-not $m.Success) { throw "Cargo.toml din $CrateDirectory nu are versiune în [package]" }
    return $m.Groups[1].Value
}

function Get-PinnedRustVersion {
    # The toolchain the crate is built with: rust-toolchain.toml.
    param([Parameter(Mandatory)][string] $CrateDirectory)
    $m = [regex]::Match([IO.File]::ReadAllText((Join-Path $CrateDirectory 'rust-toolchain.toml')), '(?m)^channel\s*=\s*"(\d+\.\d+\.\d+)"')
    if (-not $m.Success) { throw "rust-toolchain.toml din $CrateDirectory nu fixează o versiune (channel = `"x.y.z`")" }
    return $m.Groups[1].Value
}

function Get-RustStandardLibrary {
    # The standard library that rustc links into the engine: its version and the SHA-256 of the archive it comes from, as in the manifest of the release
    # that rustup downloaded, used to check the archive, and keeps inside the toolchain.
    param([Parameter(Mandatory)][string] $Sysroot, [string] $Target = 'x86_64-pc-windows-msvc')
    $file = Join-Path $Sysroot 'lib/rustlib/multirust-channel-manifest.toml'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Lipsește manifestul lansării Rust: $file" }
    $text = [IO.File]::ReadAllText($file)
    $version = [regex]::Match($text, '(?m)^\[pkg\.rust-std\]\r?\nversion = "(\d+\.\d+\.\d+)')
    $section = [regex]::Match($text, '(?ms)^\[pkg\.rust-std\.target\.' + [regex]::Escape($Target) + '\]\r?\n(.*?)(?=^\[|\z)')
    $hash = [regex]::Match($section.Groups[1].Value, '(?m)^xz_hash = "([0-9a-f]{64})"')
    $url = [regex]::Match($section.Groups[1].Value, '(?m)^xz_url = "([^"]+)"')
    if (-not ($version.Success -and $hash.Success -and $url.Success)) { throw "Manifestul lansării Rust nu descrie rust-std pentru $($Target): $file" }
    return [pscustomobject]@{ Version = $version.Groups[1].Value; Sha256 = $hash.Groups[1].Value; Url = $url.Groups[1].Value }
}

function New-MotorComponents {
    # The CycloneDX components of the engine: the program itself, part of the product under the product's own licence, and the Rust standard library, which
    # is linked into it (with the crates it contains itself, listed in THIRD_PARTY_NOTICES.md).
    param([Parameter(Mandatory)][string] $MotorVersion, [Parameter(Mandatory)][string] $MotorSha256, [Parameter(Mandatory)] $Library)
    return @(
        [ordered]@{
            type        = 'application'
            'bom-ref'   = "LogAnalyzer.Motor@$MotorVersion"
            name        = 'LogAnalyzer.Motor'
            version     = $MotorVersion
            description = 'Motorul de citire a jurnalelor Windows, program separat lângă aplicație; componentă proprie a produsului, scrisă în Rust, fără crate-uri terțe'
            scope       = 'required'
            hashes      = @([ordered]@{ alg = 'SHA-256'; content = $MotorSha256.ToUpperInvariant() })
            licenses    = @([ordered]@{ license = [ordered]@{ name = 'Licența produsului LogAnalyzer (LICENTA.html din pachet)' } })
            properties  = @([ordered]@{ name = 'la:file'; value = $script:FileName })
        },
        [ordered]@{
            type        = 'library'
            'bom-ref'   = "pkg:generic/rust-std@$($Library.Version)"
            name        = 'rust-std'
            version     = $Library.Version
            description = 'Biblioteca standard Rust, inclusă în LogAnalyzer.Motor.exe; hash-ul este al arhivei din care provine'
            scope       = 'required'
            hashes      = @([ordered]@{ alg = 'SHA-256'; content = $Library.Sha256.ToUpperInvariant() })
            licenses    = @([ordered]@{ expression = 'MIT OR Apache-2.0' })
            purl        = "pkg:generic/rust-std@$($Library.Version)"
            externalReferences = @([ordered]@{ type = 'distribution'; url = $Library.Url })
        }
    )
}

Export-ModuleMember -Function Get-MotorFileName, Get-CompiledMotorSha256, Get-ImportedDll, Get-MotorVersion, Get-PinnedRustVersion, Get-RustStandardLibrary, New-MotorComponents
