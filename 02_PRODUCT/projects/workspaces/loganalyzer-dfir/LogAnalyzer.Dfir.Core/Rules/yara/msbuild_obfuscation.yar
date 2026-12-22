/*
  LogAnalyzer rules (YARA-lite subset, see docs/dfir/DETECTION.md).
  Written from the technique, not from one sample. Validated: matches the MSBuild loader of the 2026-09-19 incident and
  none of the 500+ .targets/.props files of the .NET SDK (92 of which use $([System.…]) property functions legitimately).
*/
rule MSBuild_PropertyFunction_EntityObfuscation : msbuild obfuscation
{
    meta:
        description = "Proiect MSBuild care ascunde numele tipului .NET apelat prin referințe numerice XML"
        about = "Fișier de proiect MSBuild în care o funcție de proprietate System are numele tipului scris cu referințe de caractere XML. Potrivirea arată conținutul fișierului; nu dovedește că proiectul a fost rulat."
        falsepositives = "Nu se cunoaște o folosire obișnuită; un generator de proiecte care codifică inutil caracterele ar fi singura cauză cinstită."
        mitre = "T1127.001"
        severity = "high"
        status = "test"
        version = "3"
    strings:
        $project = "<Project" nocase
        $pf_entity = /\$\(\[System\.[A-Za-z.]{0,30}&#[0-9]{2,3};/
    condition:
        $project and #pf_entity >= 1
}
