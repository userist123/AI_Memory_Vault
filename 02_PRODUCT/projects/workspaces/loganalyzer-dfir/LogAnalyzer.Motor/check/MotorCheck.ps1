# Partea comună a scripturilor de comparație: compilează MotorCheck.cs și hotărăște dacă o comparație este bună. Se încarcă cu `. MotorCheck.ps1`.
# MotorCheck.cs se scrie în C# 5: atât știe compilatorul din Windows PowerShell 5.1.
$check = @{ IgnoreWarnings = $true; Path = (Join-Path $PSScriptRoot 'MotorCheck.cs') }
$reader = [System.Diagnostics.Eventing.Reader.EventLogReader].Assembly.Location
if ($PSVersionTable.PSVersion.Major -ge 6) {
    $check.ReferencedAssemblies = @(Get-ChildItem -Path (Join-Path $PSHOME 'ref') -Filter '*.dll' | ForEach-Object { $_.FullName }) + $reader
    $check.CompilerOptions = '-langversion:5'
} else {
    $check.ReferencedAssemblies = $reader, 'System.Xml'
}
Add-Type @check

# De ce nu este bună o comparație; nimic = este bună. O singură hotărâre, pentru jurnalele adevărate și pentru greșelile puse anume.
function Get-Fault($r) {
    if ($r.WindowsError) { "Windows nu citește fișierul până la capăt: $($r.WindowsError)" }
    elseif (-not $r.Good) { "$($r.Different) diferite, $($r.Missing) lipsă, $($r.Extra) în plus, $($r.Problems.Count) probleme $($r.Problems | Select-Object -First 1)".TrimEnd() }
}

# Greșelile pe care comparația trebuie să le găsească ([MotorCheck]::Plant) și ce trebuie să numere pentru fiecare: diferite, lipsă, în plus.
$planted = @(
    @{ Fault = 'caracter'; Name = 'un caracter al unei înregistrări'; Counts = '1 0 0' }
    @{ Fault = 'lipsa'; Name = 'o înregistrare lipsă'; Counts = '0 1 0' }
    @{ Fault = 'schimb'; Name = 'două înregistrări schimbate între ele'; Counts = '0 1 1' }
)
