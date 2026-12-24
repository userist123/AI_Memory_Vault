<#
Verifică fișierul construit: informațiile de versiune, manifestul, protecțiile din antet, DLL-urile de care depinde, nicio cale a mașinii pe care a
fost construit. Nu citește niciun jurnal. O abatere = cod de ieșire 1.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Engine,
    # Căi ale mașinii de construire care nu au voie să apară în fișier.
    [string[]]$Machine = @()
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Engine
$bytes = [IO.File]::ReadAllBytes($file.FullName)
$faults = @()
function Check([bool]$ok, [string]$what) { Write-Host ('{0} {1}' -f $(if ($ok) { 'bine  ' } else { 'GRESIT' }), $what); if (-not $ok) { $script:faults += $what } }

$version = (Select-String -Path (Join-Path $PSScriptRoot '../Cargo.toml') -Pattern '^version = "(\d+\.\d+\.\d+)"').Matches[0].Groups[1].Value
$info = $file.VersionInfo
Check ($info.ProductName -eq 'LogAnalyzer DFIR') "ProductName: $($info.ProductName)"
Check ($info.FileDescription -eq 'LogAnalyzer: motorul de citire a jurnalelor') "FileDescription: $($info.FileDescription)"
Check ($info.OriginalFilename -eq 'LogAnalyzer.Motor.exe') "OriginalFilename: $($info.OriginalFilename)"
Check ($info.FileVersion -eq "$version.0" -and $info.ProductVersion -eq "$version.0") "versiunea: $($info.FileVersion), $($info.ProductVersion)"
Check ("$(& $file.FullName --version)" -eq "LogAnalyzer.Motor $version flux 1") '--version'

# PE: IMAGE_OPTIONAL_HEADER64
$pe = [BitConverter]::ToInt32($bytes, 0x3C)
$optional = $pe + 24
$sections = [BitConverter]::ToUInt16($bytes, $pe + 6)
$table = $optional + [BitConverter]::ToUInt16($bytes, $pe + 20)
function At([uint32]$rva) {
    for ($i = 0; $i -lt $sections; $i++) {
        $s = $table + 40 * $i
        $start = [BitConverter]::ToUInt32($bytes, $s + 12); $size = [BitConverter]::ToUInt32($bytes, $s + 16)
        if ($rva -ge $start -and $rva -lt $start + $size) { return [int]($rva - $start + [BitConverter]::ToUInt32($bytes, $s + 20)) }
    }
    throw "nicio sectiune pentru $rva"
}
function Directory([int]$index) { [BitConverter]::ToUInt32($bytes, $optional + 112 + 8 * $index) }
Check ([BitConverter]::ToUInt16($bytes, $pe + 4) -eq 0x8664 -and [BitConverter]::ToUInt16($bytes, $optional) -eq 0x20B) 'program de 64 de biti'
$flags = [BitConverter]::ToUInt16($bytes, $optional + 70)
foreach ($flag in @(@(0x20, 'HIGHENTROPYVA'), @(0x40, 'DYNAMICBASE'), @(0x100, 'NXCOMPAT'), @(0x4000, 'GUARD_CF'))) { Check (($flags -band $flag[0]) -ne 0) $flag[1] }
$load = At (Directory 10)
Check ([BitConverter]::ToUInt16($bytes, $load + 78) -eq 0x800) 'DEPENDENTLOADFLAG: DLL-uri doar din System32'
$debug = Directory 6
$cet = $false
if ($debug) {
    $at = At $debug
    for ($i = 0; $i -lt [BitConverter]::ToUInt32($bytes, $optional + 112 + 8 * 6 + 4) / 28; $i++) {
        # IMAGE_DEBUG_TYPE_EX_DLLCHARACTERISTICS, IMAGE_DLLCHARACTERISTICS_EX_CET_COMPAT
        if ([BitConverter]::ToUInt32($bytes, $at + 28 * $i + 12) -eq 20) { $cet = ($bytes[[BitConverter]::ToInt32($bytes, $at + 28 * $i + 24)] -band 1) -ne 0 }
    }
}
Check $cet 'CETCOMPAT'

$dlls = @()
for ($at = At (Directory 1); [BitConverter]::ToUInt32($bytes, $at + 12) -ne 0; $at += 20) {
    $name = At ([BitConverter]::ToUInt32($bytes, $at + 12)); $end = [Array]::IndexOf($bytes, [byte]0, $name)
    $dlls += [Text.Encoding]::ASCII.GetString($bytes, $name, $end - $name)
}
$foreign = @($dlls | Where-Object { $_ -notmatch '^(kernel32|ntdll|bcryptprimitives|api-ms-win-core-[a-z0-9-]+)\.dll$' })
Check ($foreign.Count -eq 0) "DLL-uri: $($dlls -join ', ')"

$narrow = [Text.Encoding]::GetEncoding(28591).GetString($bytes); $wide = [Text.Encoding]::Unicode.GetString($bytes); $odd = [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)
foreach ($path in @($Machine) + 'C:\Users\', '\a\_work', '.cargo\registry' | Where-Object { $_ }) {
    $found = $false
    foreach ($form in $path, $path.Replace('\', '/')) { foreach ($text in $narrow, $wide, $odd) { if ($text.IndexOf($form, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $found = $true } } }
    Check (-not $found) "nicio cale a masinii de construire$(if ($env:GITHUB_ACTIONS) { ": $path" })"
}
Check ($narrow.Contains('requestedExecutionLevel level="asInvoker"') -and $narrow.Contains('longPathAware')) 'manifestul'
Write-Host "$($file.Length) octeti, SHA-256 $((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant())"
if ($faults.Count) { exit 1 }
exit 0
