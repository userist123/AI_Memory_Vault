using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Presentation;

/// <summary>
/// One manual step: the tool, the exact action (a command to paste in PowerShell, or a menu path), what the owner must compare, and whether the action is a command.
/// </summary>
public sealed record VerificationStep(string Tool, string Action, string Compare, bool IsCommand)
{
    /// <summary>One printable line: tool, action, then what to compare.</summary>
    public string ToLine() => (Action.StartsWith(Tool + ":", StringComparison.Ordinal) ? Action : $"{Tool}: {Action}") + (Compare.Length > 0 ? $" → de comparat: {Compare}" : "");
}

/// <summary>
/// Owner 2026-11: every piece of evidence of a finding can be checked by hand with standard Windows tools. This turns an evidence reference (its locator, as the parsers
/// write it) and the evidence item (stored copy, channel, SHA-256) into ordered steps. It only READS: no step changes the system (no registry writes, no log clearing).
/// The one exception that touches the registry is loading a saved hive, and only a working COPY of the case copy, under the dedicated key <c>LA_VERIFY</c>, then unloaded.
/// A locator without a known procedure gets one specialist step and never an invented command.
/// </summary>
public static class ManualVerification
{
    public const string Heading = "Cum se verifică";
    public const string SpecialistTool = "Verificare de specialist";
    public const string HiveKey = @"HKLM\LA_VERIFY";
    private const string WorkingCopy = "$env:TEMP\\LA_VERIFY.hive";

    private static readonly Regex EvtxRecord = new(@"^EventRecordID=(\d+)$", RegexOptions.Compiled);
    private static readonly Regex LiveRecord = new(@"^RecordID (\d+)$", RegexOptions.Compiled);
    private static readonly Regex Prefetch = new(@"^(?<f>.+\.pf)#run(?<n>\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Service = new(@"^Services\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Task = new(@"^Tasks\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Process = new(@"^Processes\[pid=(?<x>\d+)\]$", RegexOptions.Compiled);
    private static readonly Regex WmiSub = new(@"^WmiSubscriptions\[(?<f>.*?)->(?<c>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex StartupItem = new(@"^Startup\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Autorun = new(@"^Autoruns\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex AuditPol = new(@"^auditpol:\{?(?<g>[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12})\}?$", RegexOptions.Compiled);
    private static readonly Regex LocalAccount = new(@"^LocalAccounts\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex BitLockerVolume = new(@"^BitLockerVolume\[(?<x>[A-Za-z]:)\]$", RegexOptions.Compiled);
    private static readonly Regex LocalAdmin = new(@"^LocalAdministrators\[(?<x>.+)\]$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex TextLine = new(@"(^|:)line=(?<n>\d+)$", RegexOptions.Compiled);
    private static readonly Regex Registry = new(@"^(?<hive>SYSTEM|SOFTWARE|NTUSER|UsrClass|Amcache\.hve)\\(?<rel>.+)$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>Locators that name a position inside the stored file; the file can be hashed by hand, the position needs a specialist tool.</summary>
    private static readonly Regex[] FilePositions =
    [
        new(@"^(summary|MS-SHLLINK|Actions(/.+)?)$", RegexOptions.Compiled), new(@"^MFT#\d+$", RegexOptions.Compiled), new(@"^USN=.+$", RegexOptions.Compiled),
        new(@"^(frame|row)=\d+$", RegexOptions.Compiled), new(@"^offset 0x[0-9a-fA-F]+$", RegexOptions.Compiled),
        new(@"^(INDEX_ROOT|VCN \d+)\+0x[0-9A-F]+$", RegexOptions.Compiled), new(@"^DestList entry .+", RegexOptions.Compiled),
        new(@"^(visits|downloads|moz_historyvisits|moz_annos)\.id=\d+$", RegexOptions.Compiled), new(@"^(TabState|DetectionHistory)/.+", RegexOptions.Compiled),
        new(@"^.+ \(v\d+\)$", RegexOptions.Compiled), new(@"^.+:session=\d+$", RegexOptions.Compiled),
        new(@"^[A-Za-z_]+(/InterfaceLuid=|/AppId=).+/ts=.+$", RegexOptions.Compiled),
        new(@"^.+ (DocumentID|WorkId)=.+$", RegexOptions.Compiled),
    ];

    /// <param name="reference">The evidence reference of the finding.</param>
    /// <param name="item">The evidence item it points at (from the case's evidence index), or null when the index has no such item.</param>
    /// <param name="caseRoot">Absolute case folder; when null the stored path stays relative to the case folder.</param>
    /// <param name="row">The timeline row of the reference (gives the event id and time for an EVTX record), or null.</param>
    public static IReadOnlyList<VerificationStep> For(EvidenceRef reference, EvidenceItem? item, string? caseRoot = null, TimelineEvent? row = null) =>
        // a line break in a name would look like one more step
        Steps(reference, item, caseRoot, row).Select(s => s with { Tool = s.IsCommand && OnlyInPowerShell(s.Action) ? "Numai în " + s.Tool : s.Tool, Action = Clean(s.Action), Compare = Clean(s.Compare) }).ToList();

    private static IReadOnlyList<VerificationStep> Steps(EvidenceRef reference, EvidenceItem? item, string? caseRoot, TimelineEvent? row)
    {
        var loc = (reference.Locator ?? "").Trim();
        var steps = new List<VerificationStep>();
        string? stored = StoredPath(item, caseRoot);
        string sha = item is { Sha256.Length: > 0 } ? item.Sha256 : reference.Sha256 ?? "";

        if (EvtxRecord.Match(loc) is { Success: true } ev)
        {
            string id = ev.Groups[1].Value;
            // the copy in the case may be an exported log (JSON, CSV), which Get-WinEvent cannot open
            bool evtxCopy = stored is not null && (stored.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase) || stored.EndsWith(".evt", StringComparison.OrdinalIgnoreCase));
            if (stored is not null && stored.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                // such a file is one long line: a text search in it shows all the records, this shows the asked one (the brackets are for Windows PowerShell 5.1, which gives the whole list as one object)
                steps.Add(new("PowerShell", $"(Get-Content -Raw -LiteralPath {Sq(stored)} | ConvertFrom-Json) | Where-Object Record -eq {id} | ConvertTo-Json",
                    $"{EventText(row, id)}; copia din caz este un fișier JSON, nu un fișier .evtx: câmpurile înregistrării {id} trebuie să se potrivească cu constatarea{QuoteHint(reference)}", true));
            else if (stored is not null && !evtxCopy)
                steps.Add(new("PowerShell", $"Select-String -LiteralPath {Sq(stored)} -Pattern {Sq(id)} -Context 3,10",
                    $"{EventText(row, id)}; copia din caz este un jurnal exportat ca text: câmpurile înregistrării {id} trebuie să se potrivească cu constatarea{QuoteHint(reference)}", true));
            else if (stored is not null)
                steps.Add(new("PowerShell", $"Get-WinEvent -Path {Sq(stored)} -FilterXPath \"*[System[EventRecordID={id}]]\" | Format-List *",
                    $"{EventText(row, id)}; câmpurile (Message, TimeCreated, Id) trebuie să se potrivească cu constatarea{QuoteHint(reference)}", true));
            else steps.Add(NoCopy(item, reference));
            if (Channel(item) is { Length: > 0 } ch)
                steps.Add(new("Event Viewer", $"{ChannelPath(ch)} → Filter Current Log" + (row is { EventId.Length: > 0 } ? $" → Event ID {row.EventId}" : "") + $" → căutați înregistrarea {id}" + (row is { Time.UtcIso.Length: > 0 } ? $" (ora {LogAnalyzer.Dfir.Analysis.CaseSeconds.At(row.Time.Utc)})" : ""),
                    "aceleași câmpuri ca la pasul cu copia din caz" + QuoteHint(reference) + ". Jurnalul de pe stația live poate fi ciclat între timp (evenimentele vechi pot lipsi): atunci contează doar copia din caz", false));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (LiveRecord.Match(loc) is { Success: true } lr)
        {
            steps.Add(new("Event Viewer", $"Windows Logs → Security → Filter Current Log → căutați înregistrarea {lr.Groups[1].Value}",
                "câmpurile evenimentului cu cele din constatare. Este un jurnal live: poate fi ciclat între timp", false));
            return steps;
        }
        if (Prefetch.Match(loc) is { Success: true } pf)
        {
            AddHash(steps, stored, sha, item);
            AddSize(steps, item, stored);
            steps.Add(Specialist($"rularea {pf.Groups["n"].Value} din {pf.Groups["f"].Value} se citește cu un instrument pentru fișiere Prefetch; Windows nu are unul"));
            return steps;
        }
        if (Service.Match(loc) is { Success: true } sv)
        {
            string name = sv.Groups["x"].Value;
            bool named = InCmdlet(name);
            steps.Add(new("PowerShell", named ? $"Get-CimInstance Win32_Service -Filter {DqParam($"Name='{Wql(name)}'")} | Format-List *" : "Get-CimInstance Win32_Service | Format-List Name,PathName,StartMode,State,StartName",
                (named ? "" : NotWritten("numele serviciului", name, "toate serviciile")) + "PathName, StartMode, State, StartName cu cele din constatare. Stația live poate fi diferită de cea de la colectare", true));
            steps.Add(Snapshot("serviciile"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (Task.Match(loc) is { Success: true } tk)
        {
            string name = tk.Groups["x"].Value;
            bool named = InProgram(name);
            steps.Add(new("PowerShell", named ? $"schtasks /query /tn {Dq(name)} /v /fo LIST" : "schtasks /query /v /fo LIST",
                (named ? "" : NotWritten("numele activității", name, "toate activitățile planificate")) + "Task To Run, Run As User, Next Run Time cu cele din constatare. Starea live poate fi diferită de cea de la colectare", true));
            steps.Add(Snapshot("activitățile planificate"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (WmiSub.Match(loc) is { Success: true } ws)
        {
            string filter = ws.Groups["f"].Value, consumer = ws.Groups["c"].Value;
            steps.Add(new("PowerShell", "Get-CimInstance -Namespace root\\subscription -ClassName __FilterToConsumerBinding | Format-List Filter,Consumer",
                $"în lista trebuie să existe legătura dintre filtrul „{filter}” și consumatorul „{consumer}”", true));
            string Named(string name) => InCmdlet(name) ? $" -Filter {DqParam($"Name='{Wql(name)}'")}" : "";
            steps.Add(new("PowerShell", $"Get-CimInstance -Namespace root\\subscription -ClassName __EventFilter{Named(filter)} | Format-List Name,Query,EventNamespace",
                (InCmdlet(filter) ? "" : NotWritten("numele filtrului", filter, "toate filtrele")) + "Query și EventNamespace cu cele din citat", true));
            steps.Add(new("PowerShell", $"Get-CimInstance -Namespace root\\subscription -ClassName CommandLineEventConsumer{Named(consumer)} | Format-List Name,CommandLineTemplate,ExecutablePath",
                (InCmdlet(consumer) ? "" : NotWritten("numele consumatorului", consumer, "toți consumatorii de acest fel")) + "CommandLineTemplate / ExecutablePath cu comanda din citat (pentru ActiveScriptEventConsumer se citesc ScriptFileName și ScriptText cu aceeași interogare pe clasa respectivă). Stația live poate fi diferită de cea de la colectare", true));
            steps.Add(Snapshot("abonamentele WMI"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (StartupItem.Match(loc) is { Success: true } su)
        {
            string file = su.Groups["x"].Value;
            string dir = file.Contains('\\') ? file[..file.LastIndexOf('\\')] : file;
            if (!InCmdlet(file))
            {
                steps.Add(new("PowerShell", "Get-CimInstance Win32_StartupCommand | Format-List Name,Command,Location,User", NotWritten("calea fișierului", file, "tot ce pornește odată cu Windows") + "Command și Location cu cele din citat", true));
                steps.Add(Snapshot("folderele Startup"));
                AddHash(steps, stored, sha, item);
                return steps;
            }
            steps.Add(new("PowerShell", $"Get-ChildItem -Force {Sq(dir)} | Format-Table Name,Length,CreationTimeUtc,LastWriteTimeUtc", $"fișierul {Clean(file[(file.LastIndexOf('\\') + 1)..])} trebuie să fie în listă, cu dimensiunea și ora din citat", true));
            steps.Add(new("PowerShell", $"Get-FileHash -LiteralPath {Sq(file)} -Algorithm SHA256", "SHA-256 cu cel din citat (dacă diferă, fișierul s-a schimbat după colectare)", true));
            if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                steps.Add(new("PowerShell", $"(New-Object -ComObject WScript.Shell).CreateShortcut({Sq(file)}) | Format-List TargetPath,Arguments,WorkingDirectory", "TargetPath și Arguments cu cele din citat", true));
            steps.Add(Snapshot("folderele Startup"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (Process.IsMatch(loc) || Autorun.IsMatch(loc))
        {
            steps.Add(Snapshot(Process.IsMatch(loc) ? "procesele (și conexiunile TCP)" : "intrările de pornire automată"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        // planner #12 B3: audit policy, local accounts and local administrators (stored snapshots of live commands); every step only READS
        if (AuditPol.Match(loc) is { Success: true } ap)
        {
            steps.Add(new("PowerShell (ca administrator)", AuditPolicyQuery(row is not null && row.Fields.TryGetValue("Subcategory", out var sn) ? sn : "", ap.Groups["g"].Value),
                "coloana „Setting” (Success / Failure / No Auditing) cu setarea din citat. Comanda cere o consolă pornită ca administrator; politica de pe stația live poate fi diferită de cea de la colectare" + QuoteHint(reference), true));
            steps.Add(Snapshot("setările politicii de audit"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (LocalAccount.Match(loc) is { Success: true } la)
        {
            string name = la.Groups["x"].Value;
            if (!InSentence(name))
                steps.Add(new("PowerShell", NetUser(name), NotWritten("numele contului", name, "toate conturile locale")
                    + "câmpul Enabled cu starea din citat, iar PasswordRequired și PasswordExpires (dată goală = parola nu expiră) cu indicatorii parolei" + QuoteHint(reference), true));
            else steps.Add(new("PowerShell", NetUser(name), $"linia „Account active” (în Windows în limba română „Cont activ”) cu starea „Enabled” din citat: Yes = activ, No = dezactivat; indicatorii parolei: liniile „Password required” și „Password expires” cu valorile passwordRequired / passwordExpires din citat (Yes = true, No = false). Etichetele sunt localizate: în Windows în limba română apar în română{QuoteHint(reference)}", true));
            steps.Add(new("PowerShell", "Get-LocalUser | Where-Object { $_.SID.Value -like '*-501' } | Format-List Name,Enabled,SID",
                "contul Guest se găsește după SID-ul care se termină în -501, deci și când numele este tradus sau schimbat; câmpul Enabled cu starea din citat", true));
            steps.Add(Snapshot("conturile locale"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        // planner #14 E8: BitLocker / device encryption of one volume; every step only READS
        if (BitLockerVolume.Match(loc) is { Success: true } bl)
        {
            string drive = bl.Groups["x"].Value.ToUpperInvariant();
            steps.Add(new("PowerShell (ca administrator)", $"manage-bde -status {drive}",
                "liniile „Protection Status” (în Windows în limba română „Stare protecție”) și „Conversion Status” (în română „Stare conversie”) cu valorile din citat: Protection Off = ProtectionStatus 0, Fully Decrypted = complet decriptat. Etichetele și valorile sunt localizate, deci în română se citesc în limba sistemului" + QuoteHint(reference), true));
            steps.Add(new("PowerShell (ca administrator)", $"Get-BitLockerVolume -MountPoint {drive} | Format-List MountPoint,VolumeStatus,ProtectionStatus,EncryptionMethod",
                "ProtectionStatus (Off / On) și VolumeStatus (FullyDecrypted / FullyEncrypted) cu citatul; numele proprietăților nu sunt localizate", true));
            steps.Add(new("Setări Windows", "Setări → Confidențialitate și securitate → Criptarea dispozitivului (în engleză: Settings → Privacy & security → Device encryption); pe ediția Pro și mai sus: Panou de control → Criptarea unității BitLocker",
                "starea „Activat” / „Dezactivat” pentru volumul din constatare; numele paginii depinde de limba și de ediția Windows, iar pe unele ediții pagina lipsește", false));
            steps.Add(Snapshot("starea criptării discului"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        if (LocalAdmin.Match(loc) is { Success: true } lm)
        {
            string member = lm.Groups["x"].Value;
            steps.Add(new("PowerShell", "Get-LocalGroupMember -SID S-1-5-32-544 | Format-Table Name,SID,ObjectClass,PrincipalSource",
                $"membrul {Clean(member)} trebuie să fie în listă, cu SID-ul din citat. Grupul se găsește după SID-ul S-1-5-32-544, deci numele lui localizat nu contează{QuoteHint(reference)}", true));
            steps.Add(new("PowerShell", "net localgroup Administrators",
                "lista de membri cu cea din constatare. Numele grupului este localizat (în Windows în limba română „Administratori”): dacă „Administrators” nu este găsit, folosește comanda cu SID de mai sus", true));
            steps.Add(Snapshot("membrii grupului Administrators"));
            AddHash(steps, stored, sha, item);
            return steps;
        }
        // „SYSTEM\MountedDevices, valoarea \??\Volume{…}”: the key and the value name are said apart, and the name keeps its backslashes
        if (MountedValue.Match(loc) is { Success: true } mv)
            return RegistrySteps(loc, mv.Groups["hive"].Value, mv.Groups["key"].Value, stored, sha, item, QuoteHint(reference), mv.Groups["value"].Value);
        if (Registry.Match(loc) is { Success: true } rg)
            return RegistrySteps(loc, rg.Groups["hive"].Value, rg.Groups["rel"].Value, stored, sha, item, QuoteHint(reference));
        if (TextLine.Match(loc) is { Success: true } tl)
        {
            AddHash(steps, stored, sha, item);
            // planner #11 A6: a text file (PSReadLine history, hosts, logs): the line is read by a command that only reads the case copy
            if (stored is not null && int.TryParse(tl.Groups["n"].Value, out var lineNumber) && lineNumber >= 1)
                steps.Add(new("PowerShell", $"Get-Content -LiteralPath {Sq(stored)} | Select-Object -Index {lineNumber - 1}",
                    $"rândul {lineNumber} al fișierului (indexul începe de la 0, deci {lineNumber - 1}) trebuie să fie textul din constatare" + QuoteHint(reference), true));
            steps.Add(new("Notepad", $"deschideți copia din caz → Editare → Salt la… → linia {tl.Groups["n"].Value}",
                "textul liniei cu cel din constatare (dacă fișierul are antet, verificați și liniile vecine)" + QuoteHint(reference), false));
            return steps;
        }
        if (FilePositions.Any(r => r.IsMatch(loc)))
        {
            AddHash(steps, stored, sha, item);
            AddSize(steps, item, stored);
            steps.Add(Specialist($"poziția {loc} din fișier se citește cu un instrument de specialist; Windows nu are unul pentru acest format"));
            return steps;
        }
        steps.Add(Specialist($"localizatorul {loc} nu are o procedură automată"));
        return steps;
    }

    // ---- registry ----

    private static readonly Regex ValueUnder = new(@"^(?<key>.*?(\\UserAssist\\\{[^\\]+\}\\Count|\\MuiCache))\\", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MountedValue = new(@"^(?<hive>SYSTEM|SOFTWARE|NTUSER|UsrClass)\\(?<key>[^,]+), valoarea (?<value>.+)$", RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>True for a locator that names a registry key or value (also „cheia, valoarea …”): it is shown as written, never shortened as a file path.</summary>
    /// <summary>UserAssist keeps the names of the programs coded by Windows (ROT13): the readable name stands beside the code, else the reader takes it for a damaged one.</summary>
    public static string WithDecodedName(string locator)
    {
        const string count = @"\Count\";
        return locator.Contains(@"\UserAssist\", StringComparison.OrdinalIgnoreCase) && locator.IndexOf(count, StringComparison.OrdinalIgnoreCase) is var at and > 0 && locator.Length > at + count.Length
            ? $"{locator} (nume codat de Windows; decodat: {Privacy.PiiMasker.Rot13(locator[(at + count.Length)..])})" : locator;
    }

    public static bool IsRegistryLocator(string? locator) => Registry.IsMatch(locator ?? "") || MountedValue.IsMatch(locator ?? "");


    private static IReadOnlyList<VerificationStep> RegistrySteps(string loc, string hive, string rel, string? stored, string sha, EvidenceItem? item, string quoteHint = "", string? valueName = null)
    {
        var steps = new List<VerificationStep>();
        int deleted = rel.IndexOf("#deleted", StringComparison.Ordinal);
        if (deleted >= 0)
        {
            AddHash(steps, stored, sha, item);
            steps.Add(Specialist($"urma ștearsă {loc} nu mai există ca cheie în registru; se citește din copia hive-ului cu un instrument de specialist"));
            return steps;
        }
        rel = Regex.Replace(rel, @"\s#\d+$", "");   // ShimCache entry number: the entry is inside one binary value
        bool amcache = hive == "Amcache.hve";
        // the BAM locator abbreviates the middle of the path with "..."
        int dots = rel.IndexOf(@"\...\", StringComparison.Ordinal);
        string? tail = null;
        if (dots >= 0) { tail = rel[(dots + 5)..]; rel = rel[..dots]; }
        string live = hive switch { "SYSTEM" => @"HKLM\SYSTEM\" + rel, "SOFTWARE" => @"HKLM\SOFTWARE\" + rel, "NTUSER" => @"HKCU\" + rel, "UsrClass" => @"HKCU\Software\Classes\" + rel, _ => "" };
        string loaded = HiveKey + "\\" + (amcache ? (rel.StartsWith("Root\\", StringComparison.OrdinalIgnoreCase) ? rel : "Root\\" + rel) : rel);

        // the key to read and, when the locator names a value, that value
        (string Key, string? Value) Split(string path)
        {
            if (valueName is not null) return (path, valueName);
            if (tail is not null || IsKey(hive, rel) || !path.Contains('\\')) return (path, null);
            // a UserAssist or MUICache value name is itself a path: the key ends where the parser's key ends, not at the last backslash
            var named = ValueUnder.Match(path);
            int cut = named.Success ? named.Groups["key"].Length : path.LastIndexOf('\\');
            return (path[..cut], path[(cut + 1)..]);
        }
        // a name that cannot stand in the command is not in it: the command reads the closest key above
        var (askedKey, askedValue) = Split(loaded);
        string? above = InProgram(askedKey) && InProgram(askedValue ?? "") ? null : askedKey;
        while (above is not null && !InProgram(above)) above = above[..above.LastIndexOf('\\')];
        string QueryOf(string path)
        {
            if (above is not null) return $"reg query {Dq(path[..(path.Length - loaded.Length + above.Length)])}";
            var (key, value) = Split(path);
            return tail is null && value is not null ? RegQuery(key, value) : $"reg query {Dq(key)}" + (tail is null ? "" : " /s");
        }
        string what = tail is not null ? $"valoarea de sub SID-ul din {tail} trebuie să existe și să aibă conținutul din constatare" : "datele valorii (sau ale cheii) trebuie să fie cele din constatare" + quoteHint;
        // planner #14 E2: the Winlogon DefaultPassword is a secret and the command prints it on screen: the step says to check only that the value exists
        if (rel.EndsWith(@"\Winlogon\DefaultPassword", StringComparison.OrdinalIgnoreCase))
            what = "verificați doar că valoarea există; nu o copiați pe hârtie și nu o fotografiați (comanda o afișează în clar pe ecran); constatarea nu conține parola";
        else if (rel.EndsWith(@"\Winlogon\AutoAdminLogon", StringComparison.OrdinalIgnoreCase))
            what = "valoarea AutoAdminLogon trebuie să fie 1; numele din DefaultUserName se verifică în aceeași cheie (reg query … /v DefaultUserName), iar existența parolei cu pasul pentru DefaultPassword" + quoteHint;
        // planner #14 E4: the Windows version values (CFG-OS-EOL) are also visible in winver and in the lifecycle page of Microsoft
        else if (rel.StartsWith(@"Microsoft\Windows NT\CurrentVersion\", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(rel, @"\\(CurrentBuild|EditionID|DisplayVersion|ProductName|UBR|InstallationType)$"))
            what = "valoarea cu cea din constatare" + quoteHint + "; versiunea se vede și în winver (Win+R → winver; etichetele „Versiune” și „Compilare SO” sunt localizate), iar data de sfârșit a serviciului se compară cu pagina Microsoft Lifecycle a versiunii, consultată de pe o stație conectată sau din documentația unității (tabelul aplicației are data din constatare și poate fi depășit)";
        if (above is not null)
            what = NotWritten(above == askedKey ? "numele valorii" : "numele cheii", above == askedKey ? askedValue ?? "" : loaded[(above.Length + 1)..], "cheia din care face parte") + what;
        // CFG-PSV2: the CBS package state is also checked with DISM (as administrator); the PowerShellEngine leftover value is not a proof
        bool psv2 = rel.Contains("Microsoft-Windows-PowerShell-V2-Client-Package", StringComparison.OrdinalIgnoreCase);
        string differs = "stația live poate fi diferită de cea de la colectare: o diferență nu infirmă copia din caz";

        if (live.Length > 0)
            steps.Add(new("PowerShell", QueryOf(live), $"{what}; {differs}" + (hive is "NTUSER" or "UsrClass" ? "; HKCU este al utilizatorului cu care sunteți conectat, deci se potrivește doar dacă este contul din constatare" : ""), true));
        if (psv2)
            steps.Add(new("PowerShell", "dism /online /get-featureinfo /featurename:MicrosoftWindowsPowerShellV2",
                "rulați ca administrator; „State : Enabled” înseamnă că motorul este prezent, iar eroarea 0x800f080c înseamnă că a fost eliminat; stația live poate fi diferită de cea de la colectare", true));
        // planner #14 E6: a service key (SYSTEM\ControlSetNNN\Services\<name>) is also checked with the service control manager, which shows the path as Windows will use it
        if (hive == "SYSTEM" && Regex.Match(rel, @"^ControlSet\d{3}\\Services\\([^\\]+)$") is { Success: true } svc && InProgram(svc.Groups[1].Value))
            steps.Add(new("PowerShell", $"sc.exe qc {Dq(svc.Groups[1].Value)}",
                "linia BINARY_PATH_NAME trebuie să fie calea din constatare (cu sau fără ghilimele, după cum este scrisă); stația live poate fi diferită de cea de la colectare", true));
        // planner #14 E2: the Quick Winlogon evidence is a small JSON, not a hive: no "reg load"; the live query and the hash of the JSON are the steps
        bool offline = stored is not null && item?.SourceType is not ("winlogon_autologon_json" or "windows_version_json");
        if (offline)
        {
            // ONE step: a list that shows only some steps, or a reader who runs them out of order, can neither query a hive that was not loaded nor leave one loaded
            steps.Add(new("PowerShell", $"Copy-Item -LiteralPath {Sq(stored!)} -Destination \"{WorkingCopy}\" -ErrorAction Stop; reg load {HiveKey} \"{WorkingCopy}\"; if ($?) {{ {QueryOf(loaded)}; reg unload {HiveKey} }}",
                $"{what}. Linia încarcă o copie de lucru a copiei din caz (nu originalul), o interoghează și o descarcă (rulați PowerShell ca administrator); dacă „reg load” dă eroare, interogarea nu se execută. Copia de lucru din %TEMP% (LA_VERIFY.hive) o puteți șterge apoi din Explorer", true));
        }
        AddHash(steps, stored, sha, item);
        if (offline)
            steps.Add(new("Registry Editor", "alternativ: regedit → HKEY_LOCAL_MACHINE → File → Load Hive… → copia de lucru (nume LA_VERIFY) → răsfoiți cheia → File → Unload Hive…", what, false));
        return steps;
    }

    /// <summary>Whether the last segment of the locator is a key, not a value, for the families whose parsers write a key path.</summary>
    private static bool IsKey(string hive, string rel) =>
        hive == "Amcache.hve" || Regex.IsMatch(rel, @"(^|\\)Services\\[^\\]+$") || rel.Contains(@"\Tree", StringComparison.Ordinal) || Regex.IsMatch(rel, @"\\Actions\[\d+\]$")
        || rel.EndsWith(@"\AppCompatCache", StringComparison.Ordinal)
        // a device time (Properties\{guid}\0064 holds it in its default value), a device instance, a task entry and a MountPoints2 volume are keys
        || Regex.IsMatch(rel, @"\\Properties\\\{[0-9A-Fa-f-]{36}\}\\[0-9A-Fa-f]{4}$") || Regex.IsMatch(rel, @"\\Enum\\(USBSTOR|USB|SCSI)\\[^\\]+\\[^\\]+$")
        || Regex.IsMatch(rel, @"\\TaskCache\\Tasks\\[^\\]+$") || Regex.IsMatch(rel, @"\\MountPoints2\\[^\\]+$")
        || Regex.IsMatch(rel, @"\\Exclusions\\(Paths|Extensions|Processes)$");   // planner #11 A5: Defender exclusions are listed by the NAMES of the values of this key

    // ---- shared pieces ----

    /// <summary>When the reference carries a quote, the owner is told to compare with it (planner #11 A1); nothing is added for a reference without one.</summary>
    private static string QuoteHint(EvidenceRef reference) =>
        reference.Quote is { Length: > 0 } ? "; comparați valorile cu rândul „Citat:” al acestei dovezi" : "";

    private static void AddHash(List<VerificationStep> steps, string? stored, string sha, EvidenceItem? item)
    {
        if (stored is null) { if (steps.Count == 0 || !steps.Any(s => s.Tool == SpecialistTool)) steps.Add(NoCopy(item, null)); return; }
        steps.Add(new("PowerShell", $"Get-FileHash -Algorithm SHA256 -LiteralPath {Sq(stored)}",
            sha.Length > 0 ? $"amprenta SHA-256 trebuie să fie {sha}" : "amprenta SHA-256 trebuie să fie cea din indexul cazului (evidence.json); aici nu este înregistrată", true));
    }

    private static void AddSize(List<VerificationStep> steps, EvidenceItem? item, string? stored)
    {
        if (stored is null || item is null || item.Size <= 0) return;
        steps.Add(new("Proprietăți fișier", $"clic dreapta pe copia din caz ({item.StoredPath}) → Proprietăți → General", $"dimensiunea trebuie să fie {LogAnalyzer.Dfir.Language.RoText.Count(item.Size, "octet", "octeți")}", false));
    }

    private static VerificationStep Snapshot(string what) =>
        new("Explicație", $"{what} sunt un instantaneu luat la colectare: nu se pot reverifica mai târziu decât din copia din caz",
            "starea de pe stația live poate fi diferită; pentru verificare folosește amprenta copiei din caz", false);

    private static VerificationStep NoCopy(EvidenceItem? item, EvidenceRef? reference) =>
        Specialist(item is null
            ? $"elementul de probă {reference?.EvidenceId ?? ""} nu are copie în indexul cazului, deci nu pot indica fișierul de verificat".Replace("  ", " ")
            : $"elementul de probă {item.EvidenceId} nu are o cale păstrată în caz");

    private static VerificationStep Specialist(string reason) => new(SpecialistTool, $"{SpecialistTool}: {reason}", "", false);

    private static string EventText(TimelineEvent? row, string id) =>
        row is { EventId.Length: > 0 } ? $"EventRecordID {id}, Id eveniment {row.EventId}" + (row.Time.UtcIso.Length > 0 ? $", ora {LogAnalyzer.Dfir.Analysis.CaseSeconds.At(row.Time.Utc)}" : "") : $"EventRecordID {id}";

    private static string? StoredPath(EvidenceItem? item, string? caseRoot)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.StoredPath)) return null;
        return string.IsNullOrEmpty(caseRoot) ? item.StoredPath : Path.Combine(caseRoot, item.StoredPath);
    }

    /// <summary>The Windows event channel of an EVTX copy: "EventLog:Security" in the item's source type (or source).</summary>
    private static string? Channel(EvidenceItem? item)
    {
        if (item is null) return null;
        foreach (var s in new[] { item.SourceType, item.Source })
            if (s.StartsWith("EventLog:", StringComparison.Ordinal) && s.Length > 9) return s[9..];
        return null;
    }

    private static readonly string[] WindowsLogs = ["Application", "Security", "Setup", "System", "ForwardedEvents"];

    private static string ChannelPath(string channel) =>
        WindowsLogs.Contains(channel, StringComparer.OrdinalIgnoreCase)
            ? $"Windows Logs → {channel}"
            : $"Applications and Services Logs → jurnalul „{channel}” (în arbore, urmărește numele canalului)";

    // ---- quoting (PowerShell) ----
    // Every name of the evidence was written by whoever used the examined station; in a command that is pasted on the computer of the case it is ONE argument, never a part of the command.

    /// <summary>A console takes a control character as a key that was pressed (Enter, Escape): none is written in a step.</summary>
    private static bool IsControl(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';

    private static string Clean(string s) => string.Concat((s ?? "").Select(c => IsControl(c) ? ' ' : c));

    // The printed report breaks a word longer than its line at any character, and the command is copied from it as two lines. In „'…'” that is never a new command: the two marks of a doubled one
    // part into the end of a text and the beginning of the next. In „"…"” a break between a backtick and the character it protects ends the text or runs a „$(…)”.
    // The command prompt does not wait for the closing mark: there the second line is a command of its own, whatever the marks around it. So the step says „Numai în PowerShell” (review r18a, F6).

    /// <summary>
    /// True when a text in quotation marks of the command has a space or a sign that begins another command in the command prompt: broken there by the paper, „calc&amp;calc” or „ana shutdown -s” would run from
    /// the second line. PowerShell waits for the end of the text and runs nothing.
    /// </summary>
    internal static bool OnlyInPowerShell(string command) => QuotedText.Matches(command).Any(m => ConsoleSign.IsMatch(m.Value));
    private static readonly Regex QuotedText = new("'[^']*'|\"(?:`.|[^\"`])*\"", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ConsoleSign = new(@"[\s&|<>^]", RegexOptions.Compiled);

    /// <summary>A name that can be given to a PowerShell cmdlet, in quotation marks: any, without control characters (with a space in their place it would be another name).</summary>
    private static bool InCmdlet(string name) => !name.Any(IsControl);

    /// <summary>
    /// A name that can be given to a program (reg, sc.exe, schtasks, net), which people also start from the command prompt. Windows PowerShell gives a program the „"” inside a name, and a „\” that
    /// ends it, without protecting them: what follows would be other arguments (net user … /delete). The command prompt ends the text at „"”, puts another text in place of „%…%” and does not know
    /// „'…'”: the text stays in „"…"”, so nothing that needs a backtick there is written, except „$” before a letter (LAB-PC$, MSSQL$X), which at worst names something else.
    /// This holds for a command pasted in one piece; one that the paper broke is for PowerShell only (<see cref="OnlyInPowerShell"/>).
    /// </summary>
    private static bool InProgram(string name) => InCmdlet(name) && !RunsInText.IsMatch(name) && !name.EndsWith('\\') && name.Count(c => c == '%') < 2;
    private static readonly Regex RunsInText = new("[`\"\u201C\u201D\u201E]|\\$[({]", RegexOptions.Compiled);

    /// <summary>A name for a command that a finding also gives in a sentence, where nothing says „Numai în PowerShell”: without the signs that begin another command in the command prompt.</summary>
    private static bool InSentence(string name) => InProgram(name) && name.IndexOfAny(['&', '|', '<', '>', '^']) < 0;

    /// <summary>Said when the name is not in the command.</summary>
    private static string NotWritten(string what, string name, string shown) =>
        $"{what} „{name}” conține caractere care ar schimba comanda, de aceea lipsește din ea: comanda arată {shown}, iar acolo se caută numele (un caracter care nu se vede apare aici ca spațiu); ";

    /// <summary>PowerShell single-quoted string: a quote inside is doubled, nothing else is interpreted. PowerShell takes the typographic ‘ ’ ‚ ‛ as the plain one.</summary>
    public static string Sq(string s) => "'" + SingleQuote.Replace(Clean(s), "$0$0") + "'";
    private static readonly Regex SingleQuote = new("['\u2018\u2019\u201A\u201B]", RegexOptions.Compiled);

    /// <summary>PowerShell double-quoted string: backtick, dollar and double quote are escaped so the text is taken literally. PowerShell takes the typographic “ ” „ as the plain one.</summary>
    public static string Dq(string s) => "\"" + DqBody(s) + "\"";
    private static readonly Regex DoubleQuote = new("[`$\"\u201C\u201D\u201E]", RegexOptions.Compiled);

    private static string DqBody(string s) => DoubleQuote.Replace(Clean(s), "`$0");

    /// <summary>The text given to a cmdlet: in „"…"”, or in „'…'” when it holds a character that „"…"” would have to protect with a backtick (see above).</summary>
    private static string DqParam(string s) => DoubleQuote.IsMatch(s) ? Sq(s) : Dq(s);

    /// <summary>
    /// Without quotation marks only a short word of plain letters and digits. A command copied from the printed report comes as two lines when the paper was too narrow for it: a path or a
    /// program that starts the second line would be run, a text in quotation marks is only a text.
    /// </summary>
    private static string DqIfNeeded(string s) => PlainWord.IsMatch(s) ? s : Dq(s);
    private static readonly Regex PlainWord = new(@"\A[A-Za-z0-9_]{1,40}\z", RegexOptions.Compiled);

    /// <summary>The command that shows one local account, or all of them when its name cannot be written in a command; also for the sentences of a finding.</summary>
    public static string NetUser(string name) => InSentence(name) ? $"net user {Dq(name)}" : "Get-LocalUser | Format-List Name,Enabled,PasswordRequired,PasswordExpires,SID";

    /// <summary>The command that shows one audit subcategory: by its name in the language of the examined Windows, or by its identifier when the name cannot be written in a command.</summary>
    public static string AuditPolicyQuery(string name, string guid) => $"auditpol /get /subcategory:{Dq(name.Length > 0 && InSentence(name) ? name : "{" + guid.Trim('{', '}') + "}")}";

    /// <summary>The command that shows one registry value, or the closest key above when a name cannot be written in a command; also for the sentences of a finding.</summary>
    public static string RegQuery(string key, string value)
    {
        if (InProgram(key) && InProgram(value)) return $"reg query {Dq(key)}" + (value.Length == 0 ? " /ve" : $" /v {DqIfNeeded(value)}");
        while (!InProgram(key) && key.Contains('\\')) key = key[..key.LastIndexOf('\\')];
        return $"reg query {Dq(key)}";
    }

    /// <summary>WQL string literal body: backslash and quote are escaped with a backslash.</summary>
    private static string Wql(string s) => Clean(s).Replace("\\", "\\\\").Replace("'", "\\'");
}
