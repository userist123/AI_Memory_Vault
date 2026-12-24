/*
  LogAnalyzer rules (YARA-lite subset, see docs/dfir/DETECTION.md). Own wording; tested on synthetic files only.
  The bytes of the searched words are written as hex escapes, so this file does not itself contain them.
*/
rule WebShell_PHP_RequestExecution : webshell php
{
    meta:
        description = "Fișier PHP care trimite date din cererea web unei funcții de execuție"
        about = "Fișier PHP în care o funcție de execuție de cod sau de comenzi primește direct date din cererea web. Este forma obișnuită a unui web shell. Nu dovedește că fișierul a fost accesat sau că a rulat vreo comandă."
        falsepositives = "Unelte de administrare sau de depanare PHP lăsate intenționat pe server; exemple didactice despre vulnerabilități."
        mitre = "T1505.003"
        severity = "high"
        status = "experimental"
        version = "1"
    strings:
        // the PHP opening tag
        $tag = /\x3C\x3F(\x70\x68\x70|=)/ nocase
        // one of: eval, assert, system, passthru, popen, proc_open, exec, shell_exec; then "(" and a request variable, possibly through a decoder
        $run = /(?<![A-Za-z0-9_>:])(\x65\x76\x61\x6C|\x61\x73\x73\x65\x72\x74|\x73\x79\x73\x74\x65\x6D|\x70\x61\x73\x73\x74\x68\x72\x75|\x70\x6F\x70\x65\x6E|\x70\x72\x6F\x63\x5F\x6F\x70\x65\x6E|(\x73\x68\x65\x6C\x6C\x5F)?\x65\x78\x65\x63)\s{0,4}\(\s{0,4}@?((\x62\x61\x73\x65\x36\x34\x5F\x64\x65\x63\x6F\x64\x65|\x73\x74\x72\x5F\x72\x6F\x74\x31\x33|\x67\x7A\x69\x6E\x66\x6C\x61\x74\x65)\s{0,4}\(\s{0,4}){0,2}\x24\x5F(GET|POST|REQUEST|COOKIE)\b/ nocase
    condition:
        $tag and $run and filesize < 2MB
}

rule WebShell_ASPX_RequestExecution : webshell aspx
{
    meta:
        description = "Pagină ASP.NET cu cod care rulează comenzi din cererea web"
        about = "Pagină sau handler ASP.NET care citește din cererea web și pornește interpretorul de comenzi ori evaluează textul primit. Este forma obișnuită a unui web shell. Nu dovedește că pagina a fost accesată."
        falsepositives = "Pagini interne de administrare care pornesc comenzi pe baza unor parametri."
        mitre = "T1505.003"
        severity = "high"
        status = "experimental"
        version = "1"
    strings:
        // an ASP.NET page, handler or service directive
        $page = /\x3C%@\s{0,8}(Page|WebHandler|WebService)\b/ nocase
        // reading the web request
        $request = /Request(\.(Form|QueryString|Item|Params|Headers|Cookies))?\s{0,4}[\[\(]/ nocase
        // starting a process
        $start = /ProcessStartInfo|Process\.Start\s{0,4}\(/ nocase
        // the name of the command interpreter or of PowerShell
        $shell = /\x63\x6D\x64\.exe|\x70\x6F\x77\x65\x72\x73\x68\x65\x6C\x6C/ nocase
        // the script evaluation function applied to the request
        $evaluate = /\x65\x76\x61\x6C\s{0,4}\(\s{0,4}Request\b/ nocase
    condition:
        $page and (($request and $start and $shell) or $evaluate) and filesize < 2MB
}

rule WebShell_JSP_RequestExecution : webshell jsp
{
    meta:
        description = "Pagină JSP cu cod de pornire a proceselor care citește cererea web"
        about = "Pagină JSP care citește un parametru sau un antet din cerere și pornește un proces pe server. Este forma obișnuită a unui web shell. Nu dovedește că pagina a fost accesată."
        falsepositives = "Pagini interne de diagnostic care rulează comenzi pe baza unor parametri."
        mitre = "T1505.003"
        severity = "high"
        status = "experimental"
        version = "1"
    strings:
        // a JSP scriptlet or JSP element
        $tag = /\x3C%|\x3Cjsp:/
        // starting a process from Java
        $start = /Runtime\s{0,4}\.\s{0,4}getRuntime\s{0,4}\(\s{0,4}\)\s{0,4}\.\s{0,4}\x65\x78\x65\x63\s{0,4}\(|new\s{1,4}ProcessBuilder\b/
        // reading a parameter or a header of the request
        $request = /request\s{0,4}\.\s{0,4}get(Parameter|Header)\s{0,4}\(/
    condition:
        $tag and $start and $request and filesize < 2MB
}
