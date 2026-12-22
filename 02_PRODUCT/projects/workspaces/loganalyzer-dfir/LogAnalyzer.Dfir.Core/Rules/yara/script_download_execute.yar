/*
  LogAnalyzer rules (YARA-lite subset, see docs/dfir/DETECTION.md). Own wording; tested on synthetic files only.
  The bytes of the searched words are written as hex escapes, so this file does not itself contain them.
  Text is matched as single bytes: a script saved as UTF-16 is not seen by this rule.
*/
rule Script_Download_And_Run_In_Memory : powershell download
{
    meta:
        description = "Fișier care conține o comandă de descărcare și rulare de cod din memorie"
        about = "Fișier în care, pe același rând, o funcție de descărcare de pe web este legată de funcția care execută un text drept cod. Codul rulează fără să fie salvat ca fișier. Nu dovedește că scriptul a fost rulat și nici ce s-ar fi descărcat."
        falsepositives = "Scripturi oficiale de instalare a unor unelte (manageri de pachete, SDK-uri); scripturi de distribuire ale administratorului."
        mitre = "T1059.001"
        severity = "medium"
        status = "experimental"
        version = "1"
    strings:
        // run-as-code (short alias or full cmdlet name) followed on the same line by a download call
        $run_first = /(?<![A-Za-z0-9_-])(\x69\x65\x78|\x49\x6E\x76\x6F\x6B\x65\x2D\x45\x78\x70\x72\x65\x73\x73\x69\x6F\x6E)(?![A-Za-z0-9_-])[^\r\n]{0,200}(\x44\x6F\x77\x6E\x6C\x6F\x61\x64(\x53\x74\x72\x69\x6E\x67|\x44\x61\x74\x61)|Invoke-(WebRequest|RestMethod)|(?<![A-Za-z0-9_-])(irm|iwr)(?![A-Za-z0-9_-]))/ nocase
        // a download call piped on the same line into run-as-code
        $download_first = /(\x44\x6F\x77\x6E\x6C\x6F\x61\x64(\x53\x74\x72\x69\x6E\x67|\x44\x61\x74\x61)|Invoke-(WebRequest|RestMethod)|(?<![A-Za-z0-9_-])(irm|iwr)(?![A-Za-z0-9_-]))[^\r\n]{0,200}\|\s{0,4}(\x69\x65\x78|\x49\x6E\x76\x6F\x6B\x65\x2D\x45\x78\x70\x72\x65\x73\x73\x69\x6F\x6E)(?![A-Za-z0-9_-])/ nocase
        $web = /https?:\/\//  nocase
    condition:
        ($run_first or $download_first) and $web and filesize < 2MB
}
