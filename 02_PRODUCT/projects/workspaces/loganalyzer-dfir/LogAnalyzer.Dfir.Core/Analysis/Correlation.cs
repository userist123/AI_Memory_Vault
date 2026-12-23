using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// Correlation rules over the unified timeline. Each rule yields findings that point to the exact evidence rows
/// behind them (EvidenceId + locator). Classification follows the spec: DIRECT = one record shows it; CORRELATED =
/// independent sources agree; CANDIDATE = worth an analyst's look, not proven.
/// </summary>
public static class Correlation
{
    /// <summary>
    /// A program in a user-writable folder is linked to a grave finding about the same folder only when both lie within this
    /// interval of each other (inclusive). User folders such as %TEMP% collect unrelated files for months; without a time limit
    /// any program there would be "linked" to any script there.
    /// </summary>
    public static readonly TimeSpan SharedFolderCorrelationWindow = TimeSpan.FromHours(24);
    /// <summary>Prefetch and the event log write the time of one start a moment apart; the verification of the window has the same slack.</summary>
    private static readonly TimeSpan SameRunTolerance = TimeSpan.FromSeconds(2);

    private static readonly string[] UserWritableMarkers =
        [@"\programdata\", @"\appdata\", @"\temp\", @"\downloads\", @"\users\public\", @"\windows\temp\", @"\$recycle.bin\"];

    /// <summary>Signed Microsoft binaries frequently used to run attacker code or move data ("living off the land").</summary>
    internal static readonly HashSet<string> Lolbins = new(StringComparer.OrdinalIgnoreCase)
    {
        "msbuild.exe", "regsvr32.exe", "rundll32.exe", "mshta.exe", "installutil.exe", "regasm.exe", "regsvcs.exe", "cmstp.exe",
        "wscript.exe", "cscript.exe", "certutil.exe", "bitsadmin.exe", "msiexec.exe", "powershell.exe", "pwsh.exe", "wmic.exe",
        "forfiles.exe", "odbcconf.exe", "csc.exe", "vbc.exe", "jsc.exe", "msxsl.exe", "curl.exe",
    };

    private static readonly string[] ScriptExtensions = [".cmd", ".bat", ".vbs", ".js", ".ps1", ".hta", ".wsf"];

    /// <summary>Writable by design but owned by Microsoft components (Defender platform, installer caches, PowerShell's own policy probes).</summary>
    private static readonly string[] KnownBenignMarkers =
        [@"\programdata\microsoft\", @"\programdata\package cache\", "__psscriptpolicytest_", @"\appdata\local\microsoft\windowsapps\",
         // Defender's platform and ATP folders are ACL-protected (not user-writable) even though they sit under ProgramData.
         @"\programdata\microsoft\windows defender\platform\", @"\programdata\microsoft\windows defender advanced threat protection\"];

    /// <summary>Environment variables in task/service commands that resolve to user-writable folders (not expanded on this machine).</summary>
    private static readonly (string Var, string Folder)[] WritableEnvVars =
        // No trailing separator: the variable is followed by its own "\" in the path ("%ProgramData%\Microsoft").
        [("%localappdata%", @"\appdata\local"), ("%appdata%", @"\appdata\roaming"), ("%temp%", @"\temp"), ("%tmp%", @"\temp"),
         ("%programdata%", @"\programdata"), ("%public%", @"\users\public"), ("%allusersprofile%", @"\programdata")];

    /// <summary>Failed-logon burst rules: at least this many failures (brute force) or distinct accounts (spray) ...</summary>
    internal const int CredentialThreshold = 10;
    /// <summary>... inside this window.</summary>
    internal static readonly TimeSpan CredentialWindow = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A wrong password or an unknown account refused by the domain controller: 4771 with Kerberos status 0x18 (pre-authentication failed) or
    /// 0x6 (no such account), or 4776 with NTLM status 0xC000006A (wrong password) or 0xC0000064 (no such account). Expired or locked accounts and
    /// clock skew are other statuses and are not counted as guessing.
    /// </summary>
    internal static bool IsDcPasswordFailure(TimelineEvent e)
    {
        if (!e.Source.Equals("EventLog:Security", StringComparison.OrdinalIgnoreCase)) return false;
        // a computer account failing (its own password out of sync after a restore) is not someone guessing
        if (Wp11Rules.F(e, "TargetUserName").EndsWith('$')) return false;
        var status = Wp11Rules.F(e, "Status").Trim().ToLowerInvariant();
        return e.EventId switch
        {
            "4771" => status is "0x18" or "0x6",
            "4776" => status is "0xc000006a" or "0xc0000064",
            _ => false,
        };
    }

    /// <summary>The source address of a failed sign-in, without the IPv4-mapped prefix 4771 writes („::ffff:10.0.0.5”).</summary>
    internal static string FailIp(TimelineEvent e)
    {
        var ip = Wp11Rules.F(e, "IpAddress").Trim();
        if (ip == "-") return "";   // 4625 writes „-”, 4776 has no address: both mean none, and must group together
        return ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) ? ip[7..] : ip;
    }

    /// <summary>The computer named by a failed sign-in (4625 WorkstationName, 4776 Workstation), empty when unknown.</summary>
    private static string FailWs(TimelineEvent e) => Wp11Rules.F(e, "WorkstationName", "Workstation").Trim() is { Length: > 0 } w && w != "-" ? w.TrimStart('\\') : "";

    /// <summary>
    /// One attempt seen in two logs (4776 on the domain controller and 4625 on the server it was meant for) is counted once: a record of another
    /// kind within a second of the one kept is the same attempt.
    /// </summary>
    private static List<TimelineEvent> Once(List<TimelineEvent> ordered)
    {
        var kept = new List<TimelineEvent>();
        foreach (var e in ordered)
        {
            bool same = false;
            // time-sorted: only the last kept records can be within the second
            for (int i = kept.Count - 1; i >= 0 && e.Time.Utc!.Value - kept[i].Time.Utc!.Value <= TimeSpan.FromSeconds(1); i--)
                if (kept[i].EventId != e.EventId) { same = true; break; }
            if (!same) kept.Add(e);
        }
        return kept;
    }

    /// <summary>
    /// The densest window of at most <paramref name="window"/> over time-sorted items whose count (or distinct key count) reaches
    /// <paramref name="n"/>; returns the item index range, or null.
    /// </summary>
    internal static (int Start, int End)? FindBurst(IReadOnlyList<(DateTimeOffset Time, string Key)> items, int n, TimeSpan window, bool distinct)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int l = 0, best = 0; (int, int)? range = null;
        for (int r = 0; r < items.Count; r++)
        {
            counts[items[r].Key] = counts.GetValueOrDefault(items[r].Key) + 1;
            while (items[r].Time - items[l].Time > window)
            {
                if (--counts[items[l].Key] == 0) counts.Remove(items[l].Key);
                l++;
            }
            int metric = distinct ? counts.Count : r - l + 1;
            if (metric > best) { best = metric; range = (l, r); }
        }
        return best >= n ? range : null;
    }

    private static readonly System.Text.RegularExpressions.Regex ScriptPathToken = new(@"[^\s""'<>|;,()]+", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    /// <summary>True when a path in the text ENDS with a script extension (".js" must not match ".json" or ".jsx").</summary>
    public static bool HasScriptPath(string text)
    {
        foreach (System.Text.RegularExpressions.Match m in ScriptPathToken.Matches(text))
            if (ScriptExtensions.Any(x => m.Value.EndsWith(x, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    private static readonly System.Text.RegularExpressions.Regex DefenderWeakeningValue = new(
        @"\\(?:ASROnly(?:PerRule)?)?Exclusions(?:\\|_)(?!DisableAutoExclusions\b)|\bDisable(?:RealtimeMonitoring|BehaviorMonitoring|IOAVProtection|ScriptScanning|OnAccessProtection|AntiSpyware|AntiVirus|BlockAtFirstSeen|ArchiveScanning)\s*=\s*(?:0x)?0*1\b|TamperProtection\s*=\s*(?:0x)?0*4\b|SpynetReporting\s*=\s*(?:0x)?0+\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly System.Text.RegularExpressions.Regex WmiTypedName = new(
        @"^\s*(?:(?:(?<type>[A-Za-z_]+)\.)?Name|(?<type>[A-Za-z_]+))\s*=\s*""(?<name>[^""]*)""\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly System.Text.RegularExpressions.Regex WmiProp = new(
        @"^\s*(?<k>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*""(?<v>(?:[^""\\]|\\.)*)""\s*;\s*$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Multiline, TimeSpan.FromMilliseconds(200));

    /// <summary>Consumer class of a 5861 CONSUMER field written Class="Name" or Class.Name="Name"; empty when not parseable.</summary>
    internal static string WmiConsumerClass(string consumer)
    {
        var m = WmiTypedName.Match(consumer);
        return m.Success ? m.Groups["type"].Value : "";
    }

    /// <summary>High only for consumers that run a command or a script (CommandLine / ActiveScript); every other or unknown class is Medium.</summary>
    internal static Severity WmiConsumerSeverity(string consumer)
    {
        var c = WmiConsumerClass(consumer);
        return c.Equals("CommandLineEventConsumer", StringComparison.OrdinalIgnoreCase) || c.Equals("ActiveScriptEventConsumer", StringComparison.OrdinalIgnoreCase)
            ? Severity.High : Severity.Medium;
    }

    /// <summary>
    /// Reads the `Name = "value";` lines of the 5861 PossibleCause text ("Binding EventFilter: instance of __EventFilter {…} Perm. Consumer: instance of X {…}").
    /// Returns (section, property, value) with the section "filter" or "consumer"; \ and \" are unescaped.
    /// </summary>
    internal static List<(string Section, string Key, string Value)> WmiPossibleCauseProps(string cause)
    {
        var res = new List<(string, string, string)>();
        if (string.IsNullOrWhiteSpace(cause)) return res;
        var section = "filter";
        foreach (var line in cause.Split((char)10))
        {
            var l = line.TrimEnd((char)13);
            if (l.TrimStart().StartsWith("Perm. Consumer", StringComparison.OrdinalIgnoreCase)) { section = "consumer"; continue; }
            var m = WmiProp.Match(l);
            if (!m.Success) continue;
            res.Add((section, m.Groups["k"].Value, m.Groups["v"].Value.Replace("\\\\", "\\").Replace("\\\"", "\"")));
        }
        return res;
    }

    /// <summary>
    /// True only for the subscription Windows registers itself: the consumer / filter NAME field is exactly "SCM Event Log Consumer" / "SCM Event Log Filter"
    /// (an NTEventLogEventConsumer / __EventFilter), written as Type.Name="..." or, as WMI-Activity 5861 logs it, Type="...". A command line or script that
    /// merely mentions the phrase is not built-in.
    /// </summary>
    private static bool IsBuiltInWmiSubscription(string consumer)
    {
        var m = WmiTypedName.Match(consumer);
        var name = (m.Success ? m.Groups["name"].Value : consumer).Trim();
        var type = m.Success ? m.Groups["type"].Value : "";
        if (name.Equals("SCM Event Log Consumer", StringComparison.OrdinalIgnoreCase))
            return type.Length == 0 || type.Equals("NTEventLogEventConsumer", StringComparison.OrdinalIgnoreCase);
        if (name.Equals("SCM Event Log Filter", StringComparison.OrdinalIgnoreCase))
            return type.Length == 0 || type.Equals("__EventFilter", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    /// <summary>„OneDrive Standalone Update Task-S-1-5-21-…-1000” → „OneDrive Standalone Update Task” (a per-user task carries its user's SID in the name).</summary>
    internal static string TaskNameWithoutSid(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name ?? "", @"-?S-1-5-21(?:-\d+){3,4}$", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();

    /// <summary>The program of a scheduled task with its arguments, without the space that would stand for the arguments a task does not have.</summary>
    private static string TaskCommand(TimelineEvent e) => $"{Wp11Rules.F(e, "Command")} {Wp11Rules.F(e, "Arguments")}".Trim();
    private static string Or(string value, string whenEmpty) => value.Trim().Length > 0 ? value : whenEmpty;

    /// <summary>
    /// The script PowerShell generates from a CDXML module for every CIM cmdlet (Storage, NetAdapter, NetTCPIP...): it starts with the fixed prologue
    /// and drives Microsoft.PowerShell.Cmdletization. Windows logs it as Warning by itself; only the Warning flag is discounted, never a keyword hit.
    /// </summary>
    internal static bool IsGeneratedCimModule(string text)
    {
        var t = text.TrimStart();
        if (!t.StartsWith("#requires -version 3.0", StringComparison.OrdinalIgnoreCase)) return false;
        // the generated prologue is fixed and comes first: the markers must sit at its head, not anywhere (a comment) in a pasted script (review round 1)
        var head = t.Length > 600 ? t[..600] : t;
        if (!head.Contains(@"try { Microsoft.PowerShell.Core\Set-StrictMode -Off } catch { }", StringComparison.Ordinal) ||
            // both separators and both cases are generated (lab VMs: ROOT\Microsoft\Windows\Defender\MSFT_MpRollback; Server 2025: root/StandardCimv2/MSFT_NetAdapter...)
            !(head.Contains("$script:ClassName = 'ROOT/", StringComparison.OrdinalIgnoreCase) || head.Contains("$script:ClassName = 'ROOT\\", StringComparison.OrdinalIgnoreCase)) ||
            !t.Contains("Microsoft.PowerShell.Cmdletization", StringComparison.Ordinal)) return false;
        // a generated CIM wrapper never loads native code or decodes payloads: any listed text (data, rule_lists.json) means foreign content; an empty list
        // (data not loaded) treats nothing as the generated module, so nothing is summarised away
        var foreign = Wp11Data.Default.Lists.Powershell.CimForeignContent;
        return foreign.Count > 0 && !foreign.Any(k => k.Length > 0 && t.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly System.Text.RegularExpressions.Regex CimClassNameRx = new(@"\$script:ClassName\s*=\s*'(?<c>[^'\r\n]{1,200})'",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>The CIM class a generated module wraps (ROOT/Microsoft/Windows/Storage/MSFT_Disk), shown made visible; "clasă necunoscută" otherwise.</summary>
    internal static string CimClassName(string text) => CimClassNameRx.Match(text) is { Success: true } m ? Visible(m.Groups["c"].Value) : "clasă necunoscută";

    /// <summary>A Defender 5007 "new value" that weakens protection: an exclusion (a value under an ...\Exclusions\ key; Features\TPExclusions is a Tamper
    /// Protection flag Defender writes itself, not an exclusion), a protection-disabling switch (explicit list) set to 1, Tamper Protection off, cloud reporting off.</summary>
    private static readonly System.Text.RegularExpressions.Regex ExcludedPathInSetting = new(@"Exclusions\\Paths\\(?<p>[^=]+?)\s*(?:=|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static System.Text.RegularExpressions.Regex Rx(string pattern) => new(pattern,
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly System.Text.RegularExpressions.Regex ExcludedExtensionInSetting = Rx(@"Exclusions\\Extensions\\(?<p>[^=]+?)\s*(?:=|$)");
    private static readonly System.Text.RegularExpressions.Regex ExcludedProcessInSetting = Rx(@"Exclusions\\Processes\\(?<p>[^=]+?)\s*(?:=|$)");

    /// <summary>"C:" for a whole drive ("C:", "C:\", "C:\*"), else empty.</summary>
    private static string DriveRoot(string path) =>
        path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2..].Trim('\\', '*', '.').Length == 0 ? char.ToUpperInvariant(path[0]) + ":" : "";

    /// <summary>DEF-TAMPER in plain words: which folders the antivirus was told to skip, or that its protection was switched off or a change was blocked.</summary>
    /// <param name="typed">What the recorded commands ask.</param>
    private static string DefenderPlain(List<TimelineEvent> tamper, List<ProtectionChange> typed, Func<TimelineEvent, string, string> F)
    {
        // only the values that weaken: a stricter one (DisableAutoExclusions) is never told as an exclusion
        var settings = tamper.Where(e => e.EventId == "5007").Select(e => F(e, "New Value") + F(e, "NewValue")).Where(WeakensDefender).ToList();
        // what a command adds to the list of exclusions and what it takes out are opposite acts
        List<string> Distinct(IEnumerable<string> values) => values.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Typed(ProtectionAct act, string parameter) => Distinct(typed.Where(c => c.Act == act && c.Parameter == parameter).SelectMany(c => c.Values));
        List<string> Named(System.Text.RegularExpressions.Regex inSetting, string parameter) =>
            Distinct(settings.Select(v => inSetting.Match(v)).Where(m => m.Success).Select(m => m.Groups["p"].Value).Concat(Typed(ProtectionAct.ExclusionAdded, parameter)));
        var paths = Named(ExcludedPathInSetting, "ExclusionPath");
        var drives = paths.Where(p => DriveRoot(p).Length > 0).Select(DriveRoot).Distinct().ToList();
        var folders = paths.Where(p => DriveRoot(p).Length == 0).ToList();
        var extensions = Named(ExcludedExtensionInSetting, "ExclusionExtension");
        var processes = Named(ExcludedProcessInSetting, "ExclusionProcess");
        var skipped = new List<string>();
        static string QuotedList(List<string> l) => PlainPhrases.List(l.Select(PlainPhrases.Q).ToList(), 4);
        if (drives.Count > 0) skipped.Add((drives.Count == 1 ? "discul " : "discurile ") + PlainPhrases.List(drives, 6) + " (un disc întreg, mai grav decât un folder)");
        if (folders.Count > 0) skipped.Add((folders.Count == 1 ? "folderul " : "folderele ") + QuotedList(folders));
        if (extensions.Count > 0) skipped.Add((extensions.Count == 1 ? "fișierele cu extensia " : "fișierele cu extensiile ") + QuotedList(extensions));
        if (processes.Count > 0) skipped.Add((processes.Count == 1 ? "fișierele deschise de programul " : "fișierele deschise de programele ") + QuotedList(processes));
        bool off = tamper.Any(e => e.EventId is "5001" or "5010" or "5012");
        var asked = new List<string>();
        var switches = typed.Where(c => c.Act == ProtectionAct.SwitchOff).Select(c => SwitchName(c.Parameter)).Distinct().ToList();
        if (switches.Count > 0) asked.Add("a cerut oprirea: " + PlainPhrases.List(switches, 7));
        if (typed.Any(c => c.Act == ProtectionAct.ServiceStopped)) asked.Add("a cerut oprirea sau dezactivarea unui serviciu al antivirusului");
        var removed = Typed(ProtectionAct.ExclusionRemoved, "ExclusionPath").Concat(Typed(ProtectionAct.ExclusionRemoved, "ExclusionExtension"))
            .Concat(Typed(ProtectionAct.ExclusionRemoved, "ExclusionProcess")).Concat(Typed(ProtectionAct.ExclusionRemoved, "ExclusionIpAddress")).ToList();
        var back = removed.Count > 0 ? "a cerut scoaterea din lista de excluderi a: " + QuotedList(removed) + " (cerere care întărește protecția)" : "";
        string With(string first) => string.Join("; ", new[] { first }.Concat(asked).Append(back).Where(p => p.Length > 0));
        if (skipped.Count > 0)
            return With("a slăbit antivirusul: l-a pus să nu mai verifice " + string.Join(", ", skipped) + (off ? "; protecția lui a fost oprită și ea" : ""));
        if (off) return With("Windows a înregistrat oprirea protecției antivirusului Microsoft Defender");
        if (settings.Count > 0) return With("a slăbit antivirusul: a schimbat o setare de protecție a antivirusului Microsoft Defender într-una mai slabă");
        if (asked.Count > 0) return With("a dat comenzi adresate antivirusului Microsoft Defender");
        if (typed.Count > 0) return With("a rulat comenzi prin care antivirusul Microsoft Defender poate fi oprit sau slăbit");
        return "Windows a blocat o încercare de a slăbi antivirusul Microsoft Defender";
    }

    private static string SwitchName(string parameter) => parameter switch
    {
        "DisableRealtimeMonitoring" => "protecția în timp real",
        "DisableBehaviorMonitoring" => "supravegherea comportamentului programelor",
        "DisableIOAVProtection" => "verificarea fișierelor descărcate",
        "DisableScriptScanning" => "verificarea scripturilor",
        "DisableBlockAtFirstSeen" => "blocarea la prima vedere",
        "DisableIntrusionPreventionSystem" => "protecția împotriva atacurilor din rețea",
        "DisableArchiveScanning" => "verificarea arhivelor",
        "DisableAntiSpyware" or "DisableAntiVirus" => "întregul antivirus",
        "DisableOnAccessProtection" => "verificarea fișierelor când sunt deschise",
        "DisableScanOnRealtimeEnable" => "verificarea programelor deja pornite",
        _ => parameter,
    };

    /// <summary>What a command about the event logs or the audit asks, in plain words: „de oprire a jurnalului „Security””.</summary>
    private static string RecordingAsked(ProtectionChange change)
    {
        // „$_”, „%1”: the name is only known to the script
        var log = change.Values.Count > 0 && change.Values[0].Trim('"', '\'', ' ') is { Length: > 0 } n && n[0] is not ('$' or '%' or '(' or '*') ? PlainPhrases.Q(Trunc(n, 80)) : "";
        return change.Act switch
        {
            ProtectionAct.AuditOff => "de oprire a auditului Windows (înregistrarea acțiunilor făcute pe calculator)",
            ProtectionAct.LogCleared => log.Length > 0 ? $"de golire a jurnalului {log}" : "de golire a unui jurnal de evenimente",
            _ => log.Length > 0 ? $"de oprire a jurnalului {log}" : "de oprire a serviciului care scrie jurnalele Windows",
        };
    }

    private static bool WeakensDefender(string newValue) => newValue.Length > 0 && DefenderWeakeningValue.IsMatch(newValue);

    /// <summary>
    /// The executable of a service ImagePath / task command: the quoted first token, or the unquoted path up to the first .exe/.sys/.dll followed
    /// by a space or the end. Arguments (log paths, config folders) are not part of the location being classified.
    /// </summary>
    public static string CommandExecutable(string command)
    {
        // a plain search, without a pattern and its time limit: on a busy station a path written by whoever installs the service would end the analysis
        var text = (command ?? "").TrimStart();
        if (text.Length == 0) return "";
        if (text[0] == '"' && text.IndexOf('"', 1) is > 0 and var close) return text[1..close].Trim();
        var line = text.IndexOf('\n') is >= 0 and var end ? text[..end] : text;
        for (int dot = line.IndexOf('.', 1); dot > 0 && dot + 4 <= line.Length; dot = line.IndexOf('.', dot + 1))
            if ((dot + 4 == line.Length || char.IsWhiteSpace(line[dot + 4])) && line.Substring(dot + 1, 3).ToLowerInvariant() is "exe" or "sys" or "dll") return line[..(dot + 4)];
        int blank = 0;
        while (blank < line.Length && !char.IsWhiteSpace(line[blank])) blank++;
        return line[..blank];
    }

    /// <summary>True when the executable of a command line (not its arguments) is in a user-writable location.</summary>
    /// <summary>Planner #14 E6: an ImagePath that is not quoted, has a space, whose part before the first ".exe" contains a space, and that is not an NT / SystemRoot / System32 driver path.</summary>
    public static bool IsUnquotedServicePath(string imagePath)
    {
        var p = (imagePath ?? "").Trim();
        if (p.Length == 0 || p[0] == '"' || !p.Contains(' ')) return false;
        if (p.StartsWith(@"\??\", StringComparison.Ordinal) || p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) return false;
        int exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 && p[..exe].Contains(' ');
    }

    private static string UnquotedCandidate(string image)
    {
        int sp = image.IndexOf(' ');
        return sp > 0 ? image[..sp] + ".exe" : image;
    }

    public static bool IsUserWritableCommand(string command) => IsUserWritable(CommandExecutable(command));

    public static bool IsUserWritable(string path)
    {
        var p = path.Replace('/', '\\').ToLowerInvariant();
        foreach (var (v, folder) in WritableEnvVars) p = p.Replace(v, folder);
        return UserWritableMarkers.Any(p.Contains) && !KnownBenignMarkers.Any(p.Contains);
    }

    /// <param name="maintenancePolicy">Approved log-clearing accounts and maintenance windows from the procedure profile; <c>null</c> = not defined yet.</param>
    /// <param name="profile">The procedure profile (approved software, ...) for the WP11 rules; <c>null</c> = none, nothing is approved.</param>
    public static List<Finding> Run(IReadOnlyList<TimelineEvent> events, LogMaintenancePolicy? maintenancePolicy = null, ProcedureProfile? profile = null,
        ICollection<TimelineEvent>? unread = null)
    {
        var f = new List<Finding>();
        int n = 0;
        string Id() => $"F-{++n:D4}";
        EvidenceRef Ref(TimelineEvent e, string d) => new(e.EvidenceId, e.Locator, d);
        string F(TimelineEvent e, params string[] keys) => Wp11Rules.F(e, keys);
        var stations = new RecordStations(events);   // a finding is about one computer: its records are never gathered from two (review R16B, 1)
        bool Ev(TimelineEvent e, string channel, params int[] ids) =>
            e.Source.Equals("EventLog:" + channel, StringComparison.OrdinalIgnoreCase) && int.TryParse(e.EventId, out var id) && ids.Contains(id);

        // What the recorded commands ask of the protection of the station. Each is read once, whole, by the rules of its own shell. The text is written by whoever runs it:
        // one that cannot be read to its end is judged by what was read, and counted.
        var asked = new List<(TimelineEvent Event, IReadOnlyList<ProtectionChange> Changes)>();
        void Ask(TimelineEvent e, Func<Action, IReadOnlyList<ProtectionChange>> read)
        {
            if (read(() => unread?.Add(e)) is { Count: > 0 } changes) asked.Add((e, changes));
        }
        foreach (var p in Wp11Rules.ProcessStarts(events)) Ask(p.Event, unreadHere => ProtectionCommands.InCommandLine(p.CommandLine, p.Image, F(p.Event, "OriginalFileName"), unreadHere));
        var blocks = events.Where(e => Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)).ToList();
        var scriptParts = new ScriptParts(blocks);   // whether a later part of a long script begins inside a comment
        foreach (var e in blocks)
            Ask(e, unreadHere => ProtectionCommands.InScript(F(e, "ScriptBlockText"), int.TryParse(F(e, "MessageNumber"), out var part) && part > 1, unreadHere, scriptParts.InComment(e)));
        List<(TimelineEvent Event, IReadOnlyList<ProtectionChange> Changes)> Asking(params ProtectionAct[] acts) => asked.Where(a => a.Changes.Any(c => acts.Contains(c.Act))).ToList();
        // the start of the text and, when it does not show what is asked (an encoded command, a long script), the statement that asks it
        string Told(TimelineEvent e, params ProtectionAct[] acts)
        {
            var shown = Trunc(F(e, "CommandLine", "ScriptBlockText"), 160);
            var hidden = asked.Where(a => ReferenceEquals(a.Event, e)).SelectMany(a => a.Changes).Where(c => acts.Contains(c.Act)).Select(c => Trunc(c.Statement, 160))
                .FirstOrDefault(s => s.Length > 0 && !shown.Contains(s, StringComparison.Ordinal));
            return hidden is null ? $"comandă: {shown}" : $"comandă: {shown} (cere: {hidden})";
        }

        // 1. Defender detections and tampering with Defender.
        // Planner #15 F1: one finding per detected item (the container path; every threat found in it is listed), with the count and first/last time;
        // all detection events stay as evidence (capped at 50 references, the rest named as "și încă N"). Severity stays High unless the latest Defender
        // outcome of every threat of the item is "quarantined / removed / allowed by the user" (1117 / 1007, Action ID 2 / 3 / 6): then Medium.
        // A path in a build folder or in a Defender exclusion path gets an honest alternative explanation, never a lower severity by itself.
        var excludedPaths = events.Where(e => Ev(e, "Microsoft-Windows-Windows Defender/Operational", 5007)).Select(e => ExcludedPathOf(F(e, "New Value", "NewValue")))
            .Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Team A G1: the 1116/1117 resource is classified (file / AMSI / command line / behaviour / registry / web); only a file has a file name.
        // DEF-DETECTION is grouped by FILE NAME (or by AMSI process, or by threat set for command lines) across threat sets: one finding lists each threat with its first/last detection and count.
        var defPaths = new List<(string Path, string Kind, string GroupKey, List<TimelineEvent> Events, List<string> Threats, int DetCount, (bool Resolved, string Text) Outcome, bool Build, Func<string, Finding> Make)>();
        foreach (var g in events.Where(e => Ev(e, "Microsoft-Windows-Windows Defender/Operational", 1116, 1117, 1006, 1007, 1015, 1118, 1119))
                                .GroupBy(e => stations.Key(e) + "|" + DefenderResource(F(e, "Path")).Kind + "|" + DefenderResource(F(e, "Path")).Value, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = g.OrderBy(e => e.Time.Utc).ThenBy(e => e.EventId, StringComparer.Ordinal).ToList();
            var first = ordered[0];
            var (kind, value) = DefenderResource(F(first, "Path"));
            var procName = WinPath.GetFileName(F(first, "Process Name").Trim().TrimEnd('\\'));
            var threats = ordered.Select(e => F(e, "Threat Name")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var groupKey = stations.Key(first) + "|" + kind switch
            {
                "file" => "file|" + WinPath.GetFileName(value.TrimEnd('\\')).ToLowerInvariant(),
                "amsi" => "amsi|" + procName.ToLowerInvariant(),
                // Team E: command lines are grouped per distinct threat set (the command text differs on every run), not per command text.
                "cmdline" when threats.Count > 0 => "cmdline|" + string.Join("|", threats.Select(t => t.ToLowerInvariant()).OrderBy(t => t, StringComparer.Ordinal)),
                _ => kind + "|" + value.ToLowerInvariant(),
            };
            var detections = ordered.Where(e => DefenderDetectionIds.Contains(e.EventId)).ToList();
            int detCount = detections.Count > 0 ? detections.Count : ordered.Count;
            var outcome = DefenderOutcome(ordered, threats);
            bool buildPath = kind == "file" && (IsBuildPath(value) || excludedPaths.Any(x => value.StartsWith(x, StringComparison.OrdinalIgnoreCase)));
            var span = detCount > 1 ? $" ({LogAnalyzer.Dfir.Language.RoText.Count(detCount, "detecție", "detecții")}, prima {LogAnalyzer.Dfir.Language.CaseClock.At(first.Time.Utc)}, ultima {LogAnalyzer.Dfir.Language.CaseClock.At(ordered.Max(e => e.Time.Utc))})" : "";
            var alt = new List<string>();
            if (buildPath) alt.Add("fișier produs de compilare; detecțiile ML pe binare proprii pot fi fals pozitive");
            var moreEv = ordered.Count - 50;
            defPaths.Add((value, kind, groupKey, ordered, threats, detCount, outcome, buildPath, id => new Finding
            {
                FindingId = id, RuleId = "DEF-DETECTION",
                Title = $"Microsoft Defender a detectat {(threats.Count == 1 ? threats[0] : $"{threats.Count} amenințări")} în {WinPath.GetFileName(value.TrimEnd('\\'))}{span}",
                Severity = outcome.Resolved ? Severity.Medium : Severity.High, Category = "Execution", Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = g.Min(e => e.Time.Utc), LastSeenUtc = g.Max(e => e.Time.Utc), File = value, User = F(first, "Detection User"),
                PlainWhat = $"Microsoft Defender (antivirusul Windows) a detectat {(threats.Count == 1 ? PlainPhrases.Q(threats[0]) : threats.Count == 0 ? "ceva periculos" : $"{threats.Count} amenințări")} în {PlainPhrases.Q(PlainPhrases.Leaf(value.TrimEnd('\\')))}" +
                            (detCount > 1 ? $"; detecția s-a repetat {PlainPhrases.Times(detCount)}" : "") + (outcome.Resolved ? $"; ultima acțiune a Defender: {outcome.Text}" : ""),
                Description = $"{LogAnalyzer.Dfir.Language.RoText.Count(g.Count(), "eveniment", "evenimente")} Defender pentru {value}: {string.Join(", ", threats.Take(15))}. Acțiuni: {string.Join(", ", g.Select(e => F(e, "Action Name")).Where(a => a.Length > 0).Distinct())}." +
                              (outcome.Text.Length > 0 ? $" Ultima stare cunoscută: {outcome.Text}." : "") +
                              (moreEv > 0 ? $" Primele 50 de evenimente sunt atașate ca probă; și încă {moreEv} sunt în cronologie." : ""),
                ClassificationReason = "Înregistrare directă în jurnalul Defender." + (outcome.Resolved ? " Severitatea este Medium pentru că ultima acțiune a Defender pentru fiecare amenințare a fost carantină, ștergere sau permitere de către utilizator; arată că fișierul a fost tratat, nu că detecția a fost falsă." : ""),
                SupportingEvidence = ordered.Take(50).Select(e => Ref(e, $"Defender {e.EventId}")).ToList(),
                AlternativeExplanations = alt,
                RecommendedNextSteps = ["Verificați dacă fișierul mai există și dacă rulează.", "Căutați același hash pe alte stații."],
            }));
        }
        foreach (var grp in defPaths.GroupBy(d => d.GroupKey, StringComparer.Ordinal))
        {
            var items = grp.ToList();
            var kind = items[0].Kind;
            var first = items[0];
            var all = items.SelectMany(d => d.Events).OrderBy(e => e.Time.Utc).ThenBy(e => e.EventId, StringComparer.Ordinal).ToList();
            // A single file location with a single threat set keeps the per-item finding; everything else (several locations, several threat sets, AMSI and other resources) is merged.
            if (items.Count == 1 && kind == "file" && first.Threats.Count <= 1) { f.Add(first.Make(Id())); continue; }
            var threats = all.Select(e => F(e, "Threat Name")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var perThreat = threats.Select(t =>
            {
                var te = all.Where(e => F(e, "Threat Name").Equals(t, StringComparison.OrdinalIgnoreCase)).ToList();
                var de = te.Where(e => DefenderDetectionIds.Contains(e.EventId)).ToList();
                return (Threat: t, First: te.Min(e => e.Time.Utc), Last: te.Max(e => e.Time.Utc), Count: de.Count > 0 ? de.Count : te.Count);
            }).ToList();
            string Span(DateTimeOffset? d) => d is null ? "?" : LogAnalyzer.Dfir.Language.CaseClock.At(d);
            var threatLines = string.Join("; ", perThreat.Take(15).Select(t => $"{t.Threat} ({LogAnalyzer.Dfir.Language.RoText.Count(t.Count, "detecție", "detecții")}, prima {Span(t.First)}, ultima {Span(t.Last)})")) + (perThreat.Count > 15 ? $"; și încă {perThreat.Count - 15} amenințări" : "");
            int detTotal = items.Sum(d => d.DetCount), handled = items.Count(d => d.Outcome.Resolved), builds = items.Count(d => d.Build);
            var threatText = threats.Count == 1 ? threats[0] : threats.Count is > 1 and <= 3 ? string.Join(", ", threats) : $"{threats.Count} amenințări";
            var sev = items.Max(d => d.Outcome.Resolved ? Severity.Medium : Severity.High);
            var locs = items.Select(d => d.Path).ToList();
            var alt = new List<string>();
            int moreLoc = locs.Count - 20, moreEv = all.Count - 50;
            var when = $"prima {LogAnalyzer.Dfir.Language.CaseClock.At(all[0].Time.Utc)}, ultima {LogAnalyzer.Dfir.Language.CaseClock.At(all[^1].Time.Utc)}";
            var evNote = moreEv > 0 ? $" Primele 50 de evenimente sunt atașate ca probă; și încă {moreEv} sunt în cronologie." : "";
            var user = F(first.Events[0], "Detection User");
            if (kind != "file")
            {
                var proc = WinPath.GetFileName(F(first.Events[0], "Process Name").Trim().TrimEnd('\\'));
                if (proc.Length == 0) proc = "un proces necunoscut";
                var contents = items.Select(d => d.Path).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var contentText = string.Join("; ", contents.Take(10).Select(x => "„" + (x.Length > 120 ? x[..120] + "…" : x) + "”")) + (contents.Count > 10 ? $"; și încă {contents.Count - 10}" : "");
                var (title, what, nature, notProve) = kind switch
                {
                    "amsi" => ($"Microsoft Defender a blocat conținut scanat în memorie (AMSI) de {proc}: {threatText}",
                               $"Microsoft Defender a blocat conținut scanat în memorie (AMSI) de {proc}; nu este un fișier pe disc",
                               $"Conținutul scanat de {proc} prin AMSI (nu este un fișier pe disc) a avut numele {contentText}.",
                               "Ce NU dovedește: conținutul poate proveni dintr-un test sau dintr-un script care doar conține textul respectiv; detecția arată ce a văzut scanerul în memorie, nu că acțiunea s-a executat."),
                    "cmdline" => ($"Microsoft Defender a detectat o linie de comandă: {threatText}", "Microsoft Defender a detectat o linie de comandă suspectă; nu este un fișier pe disc",
                                  $"Linia de comandă detectată: {contentText}.", "Ce NU dovedește: detecția arată textul comenzii, nu rezultatul ei."),
                    "behavior" => ($"Microsoft Defender a detectat un comportament: {threatText}", "Microsoft Defender a detectat un comportament suspect al unui proces; nu este un fișier pe disc",
                                   $"Resursa detectată (comportament): {contentText}.", "Ce NU dovedește: o detecție comportamentală este o euristică și poate fi fals pozitivă."),
                    "registry" => ($"Microsoft Defender a detectat o cheie de registru: {threatText}", "Microsoft Defender a detectat o cheie de registru; nu este un fișier pe disc",
                                   $"Cheia de registru detectată: {contentText}.", "Ce NU dovedește: cheia poate exista fără ca programul asociat să ruleze."),
                    _ => ($"Microsoft Defender a detectat un fișier web: {threatText}", "Microsoft Defender a detectat un fișier descărcat de pe web, înainte de salvare pe disc",
                          $"Adresa detectată: {contentText}.", "Ce NU dovedește: detecția arată adresa, nu că fișierul a fost salvat sau rulat."),
                };
                if (kind == "amsi") alt.Add("conținut dintr-un test sau dintr-un script care doar conține textul detectat");
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = "DEF-DETECTION", Title = $"{title} ({LogAnalyzer.Dfir.Language.RoText.Count(detTotal, "detecție", "detecții")}, {when})",
                    Severity = sev, Category = "Execution", Classification = Classification.Direct, Confidence = Confidence.High,
                    FirstSeenUtc = all.Min(e => e.Time.Utc), LastSeenUtc = all.Max(e => e.Time.Utc), User = user, Process = kind == "amsi" ? proc : "",
                    PlainWhat = $"{what}; {LogAnalyzer.Dfir.Language.RoText.Count(detTotal, "detecție", "detecții")}",
                    Description = $"{nature} Amenințări: {threatLines}. {notProve}" + (handled > 0 ? $" Tratate de Defender: {handled} din {items.Count}." : "") + evNote,
                    ClassificationReason = "Înregistrări directe în jurnalul Defender, grupate după resursa detectată." + (sev == Severity.Medium ? " Severitatea este Medium pentru că ultima acțiune a Defender a fost blocare, carantină, ștergere sau permitere de către utilizator." : " Severitatea este cea mai mare dintre grupuri."),
                    SupportingEvidence = all.Take(50).Select(e => Ref(e, $"Defender {e.EventId}")).ToList(),
                    AlternativeExplanations = alt,
                    RecommendedNextSteps = kind == "amsi" ? ["Identificați scriptul sau programul care a trimis conținutul către AMSI.", "Căutați același text în scripturile și testele din folderele de dezvoltare."] : ["Verificați procesul care a declanșat detecția."],
                });
                continue;
            }
            var name = WinPath.GetFileName(first.Path.TrimEnd('\\'));
            if (builds == items.Count) alt.Add("fișier produs de compilare; detecțiile ML pe binare proprii pot fi fals pozitive");
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "DEF-DETECTION",
                Title = $"Microsoft Defender a detectat {threatText} în {name} ({(locs.Count > 1 ? $"{locs.Count} locații, " : "")}{LogAnalyzer.Dfir.Language.RoText.Count(detTotal, "detecție", "detecții")}, {when})",
                Severity = sev, Category = "Execution", Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = all.Min(e => e.Time.Utc), LastSeenUtc = all.Max(e => e.Time.Utc), File = first.Path, User = user,
                PlainWhat = $"Microsoft Defender (antivirusul Windows) a detectat {PlainPhrases.Q(threatText)} în {PlainPhrases.Q(name)}" + (locs.Count > 1 ? $", în {locs.Count} locații diferite" : "") + $"; în total {LogAnalyzer.Dfir.Language.RoText.Count(detTotal, "detecție", "detecții")}",
                Description = $"Același fișier „{name}” în {locs.Count} {(locs.Count == 1 ? "locație" : "locații")}, {LogAnalyzer.Dfir.Language.RoText.Count(detTotal, "detecție", "detecții")}. Amenințări: {threatLines}. Locații: {string.Join("; ", locs.Take(20))}" +
                              (moreLoc > 0 ? $"; și încă {moreLoc} locații" : "") + "." +
                              $" Tratate de Defender (carantină, ștergere sau permis de utilizator): {handled} din {locs.Count} locații; netratate: {locs.Count - handled}." +
                              (builds == items.Count ? " Toate locațiile sunt foldere de compilare (bin\\Debug, bin\\Release, obj)." :
                               builds > 0 ? $" {builds} din {locs.Count} locații sunt foldere de compilare; celelalte nu, deci explicația „fișier produs de compilare” nu se aplică tuturor." : "") + evNote,
                ClassificationReason = "Înregistrări directe în jurnalul Defender, grupate după numele fișierului." + (sev == Severity.Medium ? " Severitatea este Medium pentru că în fiecare locație ultima acțiune a Defender a fost carantină, ștergere sau permitere de către utilizator." : " Severitatea este cea mai mare dintre locații."),
                SupportingEvidence = all.Take(50).Select(e => Ref(e, $"Defender {e.EventId}")).ToList(),
                AlternativeExplanations = alt,
                RecommendedNextSteps = ["Verificați dacă fișierul mai există și dacă rulează.", "Căutați același hash pe alte stații."],
            });
        }
        // 5001/5010/5012 = protection turned off; 5013 = Tamper Protection blocked a change; 5007 = a setting changed (only weakening values count);
        // PowerShell / command lines that add exclusions or switch protection off are the same act seen from the actor's side.
        const string DefenderChannel = "Microsoft-Windows-Windows Defender/Operational";
        var allTamper = events.Where(e => Ev(e, DefenderChannel, 5001, 5010, 5012, 5013) ||
                                          Ev(e, DefenderChannel, 5007) && WeakensDefender(F(e, "New Value", "NewValue"))).ToList();
        var allAsked = Asking(ProtectionAct.SwitchOff, ProtectionAct.ExclusionAdded, ProtectionAct.ServiceStopped);
        foreach (var station in allTamper.Concat(allAsked.Select(a => a.Event)).Select(stations.Key).Distinct().ToList())
        {
            var tamper = allTamper.Where(e => stations.Key(e) == station).ToList();
            var defenderAsked = allAsked.Where(a => stations.Key(a.Event) == station).ToList();
            var tamperCommands = defenderAsked.ConvertAll(a => a.Event);
            var all = tamper.Concat(tamperCommands).Where(e => e.Time.Utc is not null).ToList();
            string Describe(TimelineEvent e) => e.EventId switch
            {
                "5007" => $"{(F(e, "New Value", "NewValue").Contains("Exclusions", StringComparison.OrdinalIgnoreCase) ? "excludere" : "setare slăbită")}: {F(e, "New Value", "NewValue")}",
                "5013" => "eveniment 5013 (Tamper Protection a blocat o modificare)",
                "4688" or "1" or "4104" => Told(e, ProtectionAct.SwitchOff, ProtectionAct.ExclusionAdded, ProtectionAct.ServiceStopped),
                _ => $"eveniment {e.EventId}",
            };
            // Team A G4: a 4104 script block is text Windows saw, not proof the action ran.
            var scriptTamper = tamperCommands.Where(e => Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)).ToList();
            bool devTamperScript = scriptTamper.Any(e => IsDevOrBuildScriptPath(F(e, "Path")));
            var tamperScriptNote = scriptTamper.Count == 0 ? "" : scriptTamper.Count == tamper.Count + tamperCommands.Count && tamper.Count == 0 && scriptTamper.Count == tamperCommands.Count
                ? " Windows a văzut acest text într-un bloc de script PowerShell; nu dovedește că acțiunea s-a executat."
                : $" {scriptTamper.Count} din {tamper.Count + tamperCommands.Count} înregistrări sunt text văzut de Windows într-un bloc de script PowerShell; textul nu dovedește că acțiunea s-a executat.";
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "DEF-TAMPER", Title = "Microsoft Defender dezactivat, slăbit sau cu excluderi adăugate",
                Severity = Severity.High, Category = "Defense Evasion", Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = all.Count > 0 ? all.Min(e => e.Time.Utc) : null, LastSeenUtc = all.Count > 0 ? all.Max(e => e.Time.Utc) : null, MitreTechniqueId = "T1562.001",
                PlainWhat = DefenderPlain(tamper, defenderAsked.SelectMany(a => a.Changes).ToList(), (e, n) => F(e, n)),
                Description = string.Join("; ", tamper.Concat(tamperCommands).Take(10).Select(Describe)) +
                              ". Ce s-a întâmplat: protecția antivirus a fost oprită sau slăbită, ori s-a încercat. De ce contează: atacatorii o fac înainte să ruleze programe dăunătoare, ca să nu fie detectați." + tamperScriptNote,
                ClassificationReason = "Înregistrări directe: jurnalul Defender (5001 protecție dezactivată, 5007 configurație modificată, 5013 modificare blocată de Tamper Protection) sau o linie de comandă / script PowerShell care apelează comenzile Defender de modificare a preferințelor (din lista de date a regulii).",
                SupportingEvidence = tamper.Concat(tamperCommands).Take(20).Select(e => Ref(e, $"Defender {e.EventId}")).ToList(),
                AlternativeExplanations = ["Excludere sau modificare făcută intenționat de un administrator pentru un program legitim.",
                    .. (devTamperScript ? new[] { "Script de dezvoltare/compilare sau de test (calea scriptului este într-un folder de dezvoltare), care conține doar textul comenzii." } : [])],
                RecommendedNextSteps = ["Stabiliți cine a modificat setarea (Security 4688/4657, contul din eveniment) și dacă există o justificare aprobată.", "Verificați starea actuală a protecției și a listei de excluderi în Windows Security."],
            });
        }

        foreach (var firewall in Asking(ProtectionAct.FirewallOff).ConvertAll(a => a.Event).GroupBy(stations.Key).Select(s => s.ToList()))
        {
            var dated = firewall.Where(e => e.Time.Utc is not null).ToList();
            bool scriptOnly = firewall.All(e => e.EventId == "4104");
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "FIREWALL-OFF-COMMAND", Title = "Comandă de oprire a paravanului de protecție Windows",
                Severity = Severity.High, Category = "Defense Evasion", Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = dated.Count > 0 ? dated.Min(e => e.Time.Utc) : null, LastSeenUtc = dated.Count > 0 ? dated.Max(e => e.Time.Utc) : null, MitreTechniqueId = "T1562.004",
                PlainWhat = "a dat o comandă de oprire a paravanului de protecție Windows",
                Description = string.Join("; ", firewall.Take(10).Select(e => Told(e, ProtectionAct.FirewallOff))) +
                              ". Comanda arată cererea, nu rezultatul ei." + (scriptOnly ? " Windows a văzut acest text într-un bloc de script PowerShell; nu dovedește că acțiunea s-a executat." : ""),
                ClassificationReason = "Linie de comandă sau bloc de script PowerShell care cere oprirea paravanului de protecție.",
                SupportingEvidence = firewall.Take(20).Select(e => Ref(e, $"Comandă {e.EventId}")).ToList(),
                AlternativeExplanations = ["Depanarea unei probleme de rețea de către un administrator."],
                RecommendedNextSteps = ["Verificați starea actuală a paravanului de protecție și cine a cerut schimbarea."],
            });
        }

        // the commands that switch the recording off or empty a log: a request, told as one; the log that was emptied is told in section 2, from the record Windows leaves
        foreach (var recording in Asking(ProtectionAct.LogOff, ProtectionAct.AuditOff, ProtectionAct.LogCleared).GroupBy(a => stations.Key(a.Event)).Select(s => s.ToList()))
        {
            var changes = recording.SelectMany(a => a.Changes).Where(c => c.Act is ProtectionAct.LogOff or ProtectionAct.AuditOff or ProtectionAct.LogCleared).ToList();
            bool off = changes.Any(c => c.Act != ProtectionAct.LogCleared);
            var dated = recording.Select(a => a.Event).Where(e => e.Time.Utc is not null).ToList();
            // a typed clear is judged like a finished one: by an approved account in its maintenance window it is routine
            var planned = dated.ConvertAll(e =>
            {
                var by = F(e, "SubjectUserName", "User");
                var (user, domain) = by.LastIndexOf('\\') is >= 0 and var at ? (by[(at + 1)..], by[..at]) : (by, F(e, "SubjectDomainName"));
                return LogClearAssessment.AssessUnscheduled("", e.Time.Utc!.Value, maintenancePolicy, user, domain);
            });
            bool scriptOnly = recording.All(a => a.Event.EventId == "4104");
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "LOG-OFF-COMMAND", Title = off ? "Comandă de oprire a jurnalelor sau a auditului Windows" : "Comandă de golire a unui jurnal de evenimente",
                Severity = off ? Severity.High : planned.Count > 0 ? planned.Max(p => p.Severity) : Severity.Medium, Category = "Defense Evasion", Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = dated.Count > 0 ? dated.Min(e => e.Time.Utc) : null, LastSeenUtc = dated.Count > 0 ? dated.Max(e => e.Time.Utc) : null, MitreTechniqueId = off ? "T1562.002" : "T1070.001",
                PlainWhat = changes.Select(RecordingAsked).Distinct().ToList() is var acts && acts.Count == 1 ? $"a dat o comandă {acts[0]}" : $"a dat comenzi {PlainPhrases.List(acts, 5)}",
                Description = string.Join("; ", recording.Take(10).Select(a => Told(a.Event, ProtectionAct.LogOff, ProtectionAct.AuditOff, ProtectionAct.LogCleared))) +
                              ". Comanda arată cererea, nu rezultatul ei: un jurnal golit lasă evenimentul 1102 (Security) sau 104 (System), un audit schimbat lasă 4719." +
                              (scriptOnly ? " Windows a văzut acest text într-un bloc de script PowerShell; nu dovedește că acțiunea s-a executat." : ""),
                ClassificationReason = "Linie de comandă sau bloc de script PowerShell care cere oprirea unui jurnal, a auditului sau golirea unui jurnal." +
                                       (!off && maintenancePolicy is not null && planned.Count > 0 ? $" După profilul de procedură, golirea este {LogClearAssessment.LifecycleText(planned.MaxBy(p => p.Severity)!.Lifecycle)}." : ""),
                SupportingEvidence = recording.Take(20).Select(a => Ref(a.Event, $"Comandă {a.Event.EventId}")).ToList(),
                AlternativeExplanations = ["Mentenanță planificată sau pregătirea stației de către un administrator."],
                RecommendedNextSteps = ["Verificați ce jurnale și ce categorii de audit sunt active acum și cine a cerut schimbarea.", "Căutați în aceeași oră evenimentele 1102, 104, 1100 și 4719."],
            });
        }

        // 2. Log tampering: cleared logs and record-id gaps (ported from the 2026-08-08 prototype's LogIntegrityService).
        var clears = events.Where(e => Ev(e, "Security", 1102) || Ev(e, "System", 104) || Ev(e, "Security", 1100) || Ev(e, "Security", 4719)).ToList();
        // The severity of a cleared log depends on other findings (a clear next to a High finding is worse), so the finding is
        // built after sections 1-7 have run (see below); its id is reserved here to keep the numbering stable.
        var logTamperId = clears.Count > 0 ? Id() : "";

        foreach (var g in events.Where(e => e.Source.StartsWith("EventLog:", StringComparison.Ordinal) && e.Locator.StartsWith("EventRecordID=", StringComparison.Ordinal))
                                .GroupBy(e => e.EvidenceId))
        {
            var ordered = g.Select(e => (e, id: long.TryParse(e.Locator[14..], out var r) ? r : -1)).Where(x => x.id > 0).OrderBy(x => x.id).ToList();
            var gaps = new List<string>();
            long missingTotal = 0;
            var refs = new List<EvidenceRef>();
            var bounds = new List<DateTimeOffset>();   // the times of the records at both ends of every gap
            for (int i = 1; i < ordered.Count; i++)
            {
                long diff = ordered[i].id - ordered[i - 1].id;
                if (diff <= 1) continue;
                // A gap with a time going backwards or a large hole inside an exported log means records were removed.
                if (diff > 50)
                {
                    gaps.Add($"RecordID {ordered[i - 1].id} ({LogAnalyzer.Dfir.Language.CaseClock.At(ordered[i - 1].e.Time.Utc)}) → {ordered[i].id} ({LogAnalyzer.Dfir.Language.CaseClock.At(ordered[i].e.Time.Utc)}): lipsesc {diff - 1}");
                    var size = LogAnalyzer.Dfir.Language.RoText.CountFem(diff - 1, "înregistrare", "înregistrări");
                    refs.Add(Ref(ordered[i - 1].e, $"înainte de golul de {size}"));
                    refs.Add(Ref(ordered[i].e, $"după golul de {size}"));
                    if (ordered[i - 1].e.Time.Utc is { } before) bounds.Add(before);
                    if (ordered[i].e.Time.Utc is { } after) bounds.Add(after);
                    missingTotal += diff - 1;
                }
            }
            if (gaps.Count > 0)
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = "LOG-GAP", Title = $"Goluri în numerotarea înregistrărilor din {g.First().Source[9..]}",
                    Severity = Severity.Medium, Category = "Defense Evasion", Classification = Classification.Candidate, Confidence = Confidence.Medium,
                    MitreTechniqueId = "T1070.001", Description = string.Join("; ", gaps.Take(10)),
                    FirstSeenUtc = bounds.Count > 0 ? bounds.Min() : null, LastSeenUtc = bounds.Count > 0 ? bounds.Max() : null,
                    PlainWhat = $"Există în jurnalul {PlainPhrases.Q(g.First().Source[9..])} {LogAnalyzer.Dfir.Language.RoText.CountMasc(gaps.Count, "gol", "goluri")} în numerotarea înregistrărilor (lipsesc în total {LogAnalyzer.Dfir.Language.RoText.CountFem(missingTotal, "înregistrare", "înregistrări")}), ceea ce poate arăta o ștergere selectivă sau un fișier stricat",
                    ClassificationReason = "Într-un jurnal exportat, numerele de înregistrare sunt consecutive; golurile apar la ștergere selectivă sau la corupere.",
                    SupportingEvidence = refs.Take(20).ToList(),
                    AlternativeExplanations = ["Corupere a fișierului jurnal.", "Export parțial."],
                });
        }

        // 3. Persistence: new services and scheduled tasks, especially from user-writable locations.
        var services = events.Where(e => Ev(e, "System", 7045) || Ev(e, "Security", 4697)).ToList();
        foreach (var e in services.Where(e => IsUserWritableCommand(F(e, "ImagePath") + F(e, "ServiceFileName"))))
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-SERVICE-USERPATH", Title = $"Serviciu instalat dintr-o locație în care conturi fără drepturi de administrator pot scrie: {F(e, "ServiceName")}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "T1543.003",
                FirstSeenUtc = e.Time.Utc, File = F(e, "ImagePath") + F(e, "ServiceFileName"), User = F(e, "AccountName"),
                PlainWhat = (PlainPhrases.IsStationAccount(F(e, "SubjectUserName"), e.Host, F(e, "SubjectUserSid")) ? "A fost instalat" : $"Contul {PlainPhrases.Q(PlainPhrases.ShortAccount(F(e, "SubjectUserName")))} a instalat") +
                            $" serviciul {PlainPhrases.Q(F(e, "ServiceName"))}, care pornește programul {PlainPhrases.Q(PlainPhrases.Leaf(F(e, "ImagePath") + F(e, "ServiceFileName")))} " +
                            (F(e, "StartType").Contains("auto", StringComparison.OrdinalIgnoreCase) ? "singur, la fiecare pornire a calculatorului, " : "") + "dintr-un folder în care se poate scrie fără drepturi de administrator",
                Description = $"Serviciul {F(e, "ServiceName")} rulează {F(e, "ImagePath")}{F(e, "ServiceFileName")} ca {F(e, "AccountName")}{F(e, "ServiceAccount")}.",
                ClassificationReason = "Eveniment de instalare a serviciului cu cale în ProgramData/AppData/Temp.",
                SupportingEvidence = [Ref(e, "instalare serviciu")],
            });
        // TaskScheduler 106 (registered) carries no action: the command comes from 4698 (TaskContent XML) or from 200 (ActionName) / 129 (Path),
        // which are matched to the registration by (host, task name). 200 / 129 occur at EVERY task start, so they never create a finding on
        // their own: they only supply the action text and the "ran at" note of a task whose creation (106 / 4698) is in the log.
        const string TaskChannel = "Microsoft-Windows-TaskScheduler/Operational";
        var taskEvents = events.Where(e => Ev(e, "Security", 4698) || Ev(e, TaskChannel, 106, 200, 129)).ToList();
        foreach (var g in taskEvents.GroupBy(e => (e.Host.ToLowerInvariant(), Task: F(e, "TaskName").ToLowerInvariant())).Where(g => g.Key.Task.Length > 0))
        {
            var creations = g.Where(e => Ev(e, "Security", 4698) || Ev(e, TaskChannel, 106)).OrderBy(e => e.Time.Utc).ToList();
            if (creations.Count == 0) continue;
            var created = creations[0];
            bool Suspect(IEnumerable<TimelineEvent> of) => string.Join(" ", of.Where(e => !Ev(e, TaskChannel, 106)).Select(e => F(e, "TaskContent") + " " + F(e, "ActionName") + " " + F(e, "Path"))) is var action
                                                           && (IsUserWritable(action) || HasScriptPath(action));
            // A run older than the registration is of an earlier task with this name: it is cited, and the window begins with it, only when no later record says what the task runs.
            var all = g.OrderBy(e => e.Time.Utc ?? DateTimeOffset.MaxValue).ToList();
            var own = all.Where(e => !(e.Time.Utc < created.Time.Utc)).ToList();
            bool fromEarlier = !Suspect(own);
            if (fromEarlier && !Suspect(all)) continue;
            var taskName = F(created, "TaskName");
            var user = (F(created, "SubjectUserName") + F(created, "UserContext")).Trim();
            var ran = own.FirstOrDefault(e => Ev(e, TaskChannel, 200, 129));
            var cited = fromEarlier ? [all.FirstOrDefault(e => Suspect([e])) ?? all[0], created] : own.Take(6).ToList();
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-TASK", Title = $"Activitate planificată care rulează un script sau pornește dintr-o locație în care conturi fără drepturi de administrator pot scrie: {taskName}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.Medium, MitreTechniqueId = "T1053.005",
                FirstSeenUtc = cited[0].Time.Utc, LastSeenUtc = fromEarlier ? created.Time.Utc : null, User = user,
                PlainWhat = $"a creat în Windows activitatea planificată {PlainPhrases.Q(PlainPhrases.Leaf(taskName))}, care rulează singură un script sau un program dintr-un folder în care se poate scrie fără drepturi de administrator",
                Description = $"Activitatea planificată {taskName} a fost creată {(user.Length > 0 ? "de " + user : "(creatorul nu apare în jurnal)")}" +
                              (ran?.Time.Utc is { } at ? $"; a rulat la {LogAnalyzer.Dfir.Language.CaseClock.At(at)}" : "") +
                              ". Acțiunea indică un script sau o cale în care conturi fără drepturi de administrator pot scrie. Ce verificați: ce rulează activitatea planificată, cine a creat-o și dacă a pornit (TaskScheduler 200).",
                ClassificationReason = "Eveniment de creare a activității planificate (106 / 4698) și acțiunea lui (4698 TaskContent, 200, 129): indică un script sau o cale în care conturi fără drepturi de administrator pot scrie.",
                SupportingEvidence = cited.Select(e => Ref(e, $"eveniment {e.EventId} al activității planificate")).ToList(),
            });
        }

        // Task definitions (System32\Tasks XML) and the TaskCache registry copy of the same tasks: configuration that runs a program from a user-writable location.
        // Tasks are matched on (host, task path) case-insensitively, without the leading backslash the TaskCache URI sometimes lacks.
        static (string, string) TaskKey(TimelineEvent e) => (e.Host.ToLowerInvariant(), e.Task.Trim().TrimStart('\\').ToLowerInvariant());
        static string CmdKey(string c) => c.Trim().Trim('"').ToLowerInvariant();
        var xmlTaskEvents = events.Where(e => e.Source == "ScheduledTask").ToList();
        var xmlTasks = xmlTaskEvents.Select(TaskKey).ToHashSet();
        var xmlCommands = xmlTaskEvents.Select(e => (TaskKey(e), CmdKey(F(e, "Command")), CmdKey(F(e, "Arguments")))).ToHashSet();
        // a Tree entry whose Id has no Tasks key defines no action: Windows leaves such stale entries on clean systems (lab: 31 of them), so it is not a configured task
        var cacheEvents = events.Where(e => e.Source == "TaskCache" && e.Task.Trim().Length > 0 && F(e, "Anomaly") != "TreeIdWithoutTasksKey").ToList();
        foreach (var e in events.Where(e => (e.Source == "ScheduledTask" || e.Source == "TaskCache" && F(e, "ActionType") == "Exec" && !xmlCommands.Contains((TaskKey(e), CmdKey(F(e, "Command")), CmdKey(F(e, "Arguments")))))
                                            && e.Path.Length > 0 &&
                                            (IsUserWritable(e.Path) || HasScriptPath(F(e, "Arguments")) && IsUserWritable(F(e, "Arguments")))))
        {
            bool fromCache = e.Source == "TaskCache";
            bool hidden = fromCache ? F(e, "TreeHasSd") == "false" : F(e, "Hidden") == "true";
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-TASK-CONFIG", Title = $"Activitate planificată{(hidden ? " ascunsă" : "")} care rulează dintr-o locație în care conturi fără drepturi de administrator pot scrie: {TaskNameWithoutSid(e.Task)}",
                Severity = hidden ? Severity.High : Severity.Medium, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1053.005", FirstSeenUtc = e.Time.Utc, File = e.Path, Process = e.Process, User = e.User,
                // the definition says what is configured, not who made it or that Windows owns it (lab WS02: a user's OneDrive task was told as „Windows are…”);
                // a per-user task name ends in the user's SID, which never reaches the sentence
                PlainWhat = $"Există pe calculator activitatea planificată {PlainPhrases.Q(TaskNameWithoutSid(PlainPhrases.Leaf(e.Task)))}{(hidden ? " (ascunsă)" : "")}" +
                            (e.User.Length > 0 && !LogAnalyzer.Dfir.Language.AccountResolver.IsSid(e.User) && !PlainPhrases.IsStationAccount(e.User) ? $", care rulează sub contul {PlainPhrases.Q(PlainPhrases.ShortAccount(e.User))}" : "") +
                            $", care pornește singură programul {PlainPhrases.Q(PlainPhrases.Leaf(e.Path))}, dintr-un folder în care se poate scrie fără drepturi de administrator",
                Description = fromCache
                    ? $"{e.Task} rulează {TaskCommand(e)}; autor {Or(F(e, "Author"), "nescris")}; momentul înregistrării în cache {Or(F(e, "CacheRegisteredUtc"), "necunoscut")}" +
                      (hidden ? "; intrarea din Tree nu are valoarea SD (activitatea nu apare în listările obișnuite)" : "") + "."
                    : $"{e.Task} rulează {TaskCommand(e)} ca {Or(e.User, "un cont nescris")}{(F(e, "RunLevel") is { Length: > 0 } level ? $" ({level})" : "")}; declanșatori: {Or(F(e, "Triggers"), "niciunul")}; autor {Or(F(e, "Author"), "nescris")}.",
                ClassificationReason = fromCache
                    ? "Definiția din cache-ul activităților planificate din registru (TaskCache) indică o cale în care conturi fără drepturi de administrator pot scrie; în caz nu există XML al aceleiași activități cu aceeași comandă. Arată configurația, nu o rulare."
                    : "Definiția activității planificate (XML din System32\\Tasks) indică o cale în care conturi fără drepturi de administrator pot scrie. Arată configurația, nu o rulare.",
                SupportingEvidence = [Ref(e, fromCache ? "definiția activității planificate din cache-ul din registru" : "definiția activității planificate")],
                AlternativeExplanations = ["Actualizatoare legitime instalate per utilizator (AppData) creează astfel de activități planificate."],
                MissingEvidence = ["Rulări ale activității planificate: TaskScheduler/Operational (200/201) sau Prefetch pentru executabil."],
                ContradictingEvidence = !fromCache && F(e, "Enabled") == "false" ? ["Activitatea planificată este dezactivată (Settings/Enabled=false): în această stare nu pornește singură."] : [],
            });
        }

        // XML coverage per host: Tree entries with actions that have a matching task file (only hosts with at least one XML event are compared)
        var xmlHosts = xmlTaskEvents.Select(x => x.Host.ToLowerInvariant()).ToHashSet();
        var hostCoverage = cacheEvents.Where(e => F(e, "TreeHasSd").Length > 0 && F(e, "ActionType").Length > 0 && xmlHosts.Contains(e.Host.ToLowerInvariant()))
            .GroupBy(e => e.Host.ToLowerInvariant())
            .ToDictionary(h => h.Key, h =>
            {
                var tasks = h.Select(TaskKey).ToHashSet();
                var missing = tasks.Where(t => !xmlTasks.Contains(t)).ToHashSet();
                return (Total: tasks.Count, Matched: tasks.Count - missing.Count, Missing: missing, Ratio: (double)(tasks.Count - missing.Count) / tasks.Count);
            });

        // TaskCache: one finding per task (not per action).
        foreach (var g in cacheEvents.GroupBy(TaskKey))
        {
            var first = g.First();
            var taskName = first.Task;
            var cmdList = string.Join("; ", g.Select(e => F(e, "ActionType") == "Exec" ? $"{F(e, "Command")} {F(e, "Arguments")}".Trim() : F(e, "ComClassId").Length > 0 ? $"handler COM {F(e, "ComClassId")}" : "")
                                              .Where(x => x.Length > 0).Distinct());
            var cmds = cmdList.Length > 0 ? cmdList : "(nicio acțiune lizibilă în cache)";
            var registered = F(first, "CacheRegisteredUtc");
            var lastRun = F(first, "LastRunUtc");
            var dup = F(first, "TreeDuplicateIdPaths");
            var plainName = PlainPhrases.Q(TaskNameWithoutSid(PlainPhrases.Leaf(taskName)));

            // Tarrask (Microsoft, 2022): a Tree entry without the SD value keeps the task configured while it is missing from schtasks / Task Scheduler listings.
            if (g.Any(e => F(e, "TreeHasSd") == "false"))
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = "PERSIST-TASK-NO-SD", Title = $"Activitate planificată configurată în registru fără descriptor de securitate (ascunsă din listări): {TaskNameWithoutSid(taskName)}",
                    Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High,
                    MitreTechniqueId = "T1053.005", FirstSeenUtc = first.Time.Utc,
                    PlainWhat = $"În registru este configurată activitatea planificată {plainName} fără descriptorul ei de securitate; o astfel de activitate nu apare în listele obișnuite (Task Scheduler, schtasks), deși este configurată",
                    Description = $"Intrarea {taskName} din Tree (cache-ul activităților planificate din registru) nu are valoarea SD, deci activitatea nu apare în listările obișnuite (ascundere, T1053.005) cât timp rămâne configurată. Acțiuni în cache: {cmds}." +
                                  (registered.Length > 0 ? $" Momentul înregistrării în cache: {registered} (înregistrare sau reînregistrare în cache, nu neapărat crearea)." : "") +
                                  (lastRun.Length > 0 ? $" Ultima pornire înregistrată în cache: {lastRun}." : "") +
                                  (dup.Length > 0 ? $" Același Id apare în Tree și la căile: {dup}." : ""),
                    ClassificationReason = "Intrarea din Tree a activității, în cache-ul activităților planificate din registru (TaskCache), nu are valoarea SD. Arată configurația din registru, nu cine a făcut-o și nici o rulare.",
                    SupportingEvidence = g.Take(6).Select(e => Ref(e, "activitate planificată din cache-ul din registru")).ToList(),
                    AlternativeExplanations = ["Cheie de registru deteriorată sau un instrument care a rescris cheia a putut șterge valoarea SD."],
                    MissingEvidence = ["Crearea activității: Security 4698 sau TaskScheduler 106.", "Rulările activității: TaskScheduler 200/201."],
                });

            // No task XML: per task only when the XML coverage of the host is high; otherwise one summary finding per host (block after this loop).
            if (g.Any(e => F(e, "TreeHasSd").Length > 0 && F(e, "ActionType").Length > 0) && hostCoverage.TryGetValue(first.Host.ToLowerInvariant(), out var cov) && cov.Missing.Contains(TaskKey(first)) && cov.Ratio >= 0.8)
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = "PERSIST-TASK-NO-XML", Title = $"Activitate planificată din registru fără fișier XML în System32\\Tasks: {TaskNameWithoutSid(taskName)}",
                    Severity = Severity.Medium, Category = "Persistence", Classification = Classification.Correlated, Confidence = Confidence.Medium,
                    MitreTechniqueId = "T1053.005", FirstSeenUtc = first.Time.Utc,
                    PlainWhat = $"Activitatea planificată {plainName} este configurată în registru, dar printre fișierele de activități copiate de pe același calculator nu există fișierul ei",
                    Description = $"{taskName} apare în cache-ul activităților planificate din registru (acțiuni: {cmds}), dar colectarea conține fișiere XML din System32\\Tasks de pe același calculator ({cov.Matched} din {cov.Total} activități din cache au fișier) și niciunul nu corespunde acestei activități." +
                                  (registered.Length > 0 ? $" Momentul înregistrării în cache: {registered}." : ""),
                    ClassificationReason = "Activitate prezentă în TaskCache (Tree) și absentă din setul de fișiere XML colectate de pe același calculator, deși celelalte activități din cache au fișier. Arată o diferență între două surse, nu cine a creat activitatea.",
                    SupportingEvidence = g.Take(6).Select(e => Ref(e, "activitate planificată din cache-ul din registru")).ToList(),
                    AlternativeExplanations = ["Fișierul activității poate pur și simplu să nu fi fost copiat (de exemplu acces refuzat la copierea din System32\\Tasks).", "Fișierul a fost șters după înregistrare sau cheia din registru a rămas după o dezinstalare.",
                                               "Fișierele XML pot proveni de la altă stație când stația nu este cunoscută (Host gol)."],
                    MissingEvidence = ["Lista fișierelor care nu au putut fi copiate din System32\\Tasks (lipsuri de colectare, nevăzute de această regulă).", "Crearea activității: Security 4698 sau TaskScheduler 106."],
                });
        }

        // Low XML coverage for a host: at most one summary finding for that host instead of one per task.
        foreach (var (hostKey, cov) in hostCoverage.Where(h => h.Value.Ratio < 0.8 && h.Value.Missing.Count > 0))
        {
            var firstEv = cacheEvents.First(e => e.Host.ToLowerInvariant() == hostKey);
            var names = cacheEvents.Where(e => e.Host.ToLowerInvariant() == hostKey && cov.Missing.Contains(TaskKey(e))).Select(e => e.Task.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal).Take(10).Select(TaskNameWithoutSid).ToList();
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-TASK-NO-XML", Title = $"{cov.Missing.Count} activități planificate din registru nu au fișier XML în setul colectat",
                Severity = Severity.Low, Category = "Persistence", Classification = Classification.Correlated, Confidence = Confidence.Medium,
                MitreTechniqueId = "T1053.005", FirstSeenUtc = firstEv.Time.Utc,
                PlainWhat = $"{cov.Missing.Count} din {cov.Total} activități planificate din registru nu au fișierul lor printre cele copiate; cel mai probabil copia fișierelor este incompletă sau fișierele provin de la altă stație",
                Description = $"{cov.Missing.Count} din {cov.Total} activități din cache-ul de activități planificate (TaskCache) nu au fișier XML în System32\\Tasks din colectare; acoperire {cov.Ratio:P0}, sub pragul de 80%. Probabil copie incompletă sau fișiere de la altă stație. Primele {names.Count}: {string.Join("; ", names)}.",
                ClassificationReason = "Acoperirea fișierelor XML față de TaskCache este scăzută; se raportează o singură constatare pentru stație, nu una pe activitate. Arată o diferență între două surse, nu o ascundere.",
                SupportingEvidence = cacheEvents.Where(e => e.Host.ToLowerInvariant() == hostKey && cov.Missing.Contains(TaskKey(e))).Take(6).Select(e => Ref(e, "activitate planificată din cache-ul din registru")).ToList(),
                AlternativeExplanations = ["Copia din System32\\Tasks este incompletă (acces refuzat, colectare parțială).", "Fișierele XML pot proveni de la altă stație când stația nu este cunoscută (Host gol).", "Cheile din registru au rămas după dezinstalări."],
                MissingEvidence = ["Lista fișierelor care nu au putut fi copiate din System32\\Tasks.", "Confirmarea că fișierele XML și hive-ul provin de la aceeași stație."],
            });
        }

        // The same task in the cache and in the file with different actions (multiset of Exec command+arguments / ComHandler class+data).
        string ActionKey(TimelineEvent e)
        {
            var type = F(e, "ActionType");
            if (type == "ComHandler") return "COM " + CmdKey(F(e, "ComClassId")) + " " + CmdKey(F(e, "ComData"));
            if (type == "Exec" || type.Length == 0 && F(e, "Command").Length > 0) return "EXEC " + CmdKey(F(e, "Command")) + " " + CmdKey(F(e, "Arguments"));
            return "";
        }
        string ActionText(TimelineEvent e) => F(e, "ActionType") == "ComHandler" ? $"handler COM {F(e, "ComClassId")} {F(e, "ComData")}".Trim() : $"{F(e, "Command")} {F(e, "Arguments")}".Trim();
        var xmlByTask = xmlTaskEvents.Where(e => ActionKey(e).Length > 0).GroupBy(TaskKey).ToDictionary(g => g.Key, g => g.ToList());
        // review round 2: only cache tasks with a Tree entry (a stale Tasks key with the same URI would double the list), never a partially read Actions blob,
        // and each copy (evidence item) compared on its own: two collected copies of one task are not a difference
        List<string> Keys(IEnumerable<TimelineEvent> es) => es.Select(ActionKey).OrderBy(k => k, StringComparer.Ordinal).ToList();
        foreach (var g in cacheEvents.Where(e => ActionKey(e).Length > 0 && F(e, "TreeHasSd").Length > 0).GroupBy(TaskKey))
        {
            if (!xmlByTask.TryGetValue(g.Key, out var xs)) continue;
            if (g.Any(e => F(e, "Anomaly").Contains("ActionsUnreadable", StringComparison.Ordinal))) continue;
            var cacheSets = g.GroupBy(e => e.EvidenceId).Select(Keys).ToList();
            var xmlSets = xs.GroupBy(e => e.EvidenceId).Select(Keys).ToList();
            if (cacheSets.Any(c => xmlSets.Any(x => c.SequenceEqual(x)))) continue;
            var first = g.First();
            var cacheText = string.Join("; ", g.Select(ActionText));
            var xmlText = string.Join("; ", xs.Select(ActionText));
            var times = g.Take(3).Concat(xs.Take(3)).Select(e => e.Time.Utc).OfType<DateTimeOffset>().ToList();   // the key and the file have each its own time
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-TASK-CACHE-MISMATCH", Title = $"Activitate planificată cu acțiuni diferite în cache-ul din registru și în fișierul ei: {TaskNameWithoutSid(first.Task)}",
                Severity = Severity.Medium, Category = "Persistence", Classification = Classification.Correlated, Confidence = Confidence.Medium,
                MitreTechniqueId = "T1053.005", FirstSeenUtc = times.Count > 0 ? times.Min() : null, LastSeenUtc = times.Count > 0 ? times.Max() : null,
                PlainWhat = $"Pentru activitatea planificată {PlainPhrases.Q(TaskNameWithoutSid(PlainPhrases.Leaf(first.Task)))}, cache-ul din registru și fișierul ei arată acțiuni diferite",
                Description = $"{first.Task}: cache-ul din registru (TaskCache) arată {cacheText}; fișierul din System32\\Tasks arată {xmlText}. Diferența arată două surse care nu coincid, nu spune care este cea corectă.",
                ClassificationReason = "Aceeași activitate (stație și cale) apare în TaskCache și în fișierul XML cu acțiuni diferite (comandă și argumente sau handler COM).",
                SupportingEvidence = g.Take(3).Select(e => Ref(e, "acțiune din cache-ul din registru")).Concat(xs.Take(3).Select(e => Ref(e, "acțiune din fișierul activității"))).ToList(),
                AlternativeExplanations = ["Activitatea a fost actualizată între momentul copierii fișierului și cel al copierii hive-ului (decalaj de colectare).", "O modificare a fost aplicată doar într-unul dintre cele două locuri (fișier sau registru)."],
                MissingEvidence = ["Momentele exacte ale copierii fișierului și ale hive-ului.", "Modificarea activității: Security 4702 sau TaskScheduler 140."],
            });
        }

        // Services and drivers configured in the SYSTEM hive whose binary or ServiceDll is in a user-writable location.
        foreach (var e in events.Where(e => e.Source == "Service" && (IsUserWritable(e.Path) || IsUserWritable(F(e, "ServiceDll")))))
        {
            var file = IsUserWritable(F(e, "ServiceDll")) ? F(e, "ServiceDll") : e.Path;
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-SERVICE-CONFIG", Title = $"Serviciu configurat dintr-o locație în care conturi fără drepturi de administrator pot scrie: {e.Service}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1543.003", FirstSeenUtc = e.Time.Utc, File = file, User = e.User,
                PlainWhat = $"Serviciul {PlainPhrases.Q(e.Service)} pornește programul {PlainPhrases.Q(PlainPhrases.Leaf(file))} dintr-un folder în care se poate scrie fără drepturi de administrator" +
                            (F(e, "StartMode").Equals("Disabled", StringComparison.OrdinalIgnoreCase) ? " (serviciul este oprit definitiv, nu pornește singur)" : ""),
                Description = $"{e.Service} ({F(e, "ServiceType")}, {F(e, "StartMode")}) rulează {F(e, "ImagePath")}" +
                              (F(e, "ServiceDll").Length > 0 ? $" cu ServiceDll {F(e, "ServiceDll")}" : "") + $" ca {e.User}.",
                ClassificationReason = "Configurația serviciului din hive-ul SYSTEM indică o cale în care conturi fără drepturi de administrator pot scrie. Arată configurația, nu o rulare.",
                SupportingEvidence = [Ref(e, "configurație serviciu")],
                AlternativeExplanations = ["Unele produse legitime își instalează serviciul în ProgramData."],
                MissingEvidence = ["Instalarea (System 7045) și pornirile (7036), semnătura binarului."],
                ContradictingEvidence = F(e, "StartMode").Equals("Disabled", StringComparison.OrdinalIgnoreCase)
                    ? ["Serviciul este dezactivat (Start=4): în această stare nu pornește singur."] : [],
            });
        }

        // Planner #14 E6: services whose ImagePath has a space, no quotes, and the space is before ".exe" (the service control manager tries the shorter paths first). Facts from the configuration only.
        foreach (var e in events.Where(e => e.Source == "Service" && F(e, "StartValue") is "2" or "3" && IsUnquotedServicePath(F(e, "ImagePath"))))
        {
            var image = F(e, "ImagePath").Trim();
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "SVC-UNQUOTED-PATH", Title = $"Serviciu cu calea programului cu spațiu și fără ghilimele: {e.Service}",
                Severity = Severity.Medium, Category = "Configurație", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1574.009", FirstSeenUtc = e.Time.Utc, File = e.Path, User = e.User, SemanticType = SemanticType.Configuration,
                PlainWhat = $"Serviciul {PlainPhrases.Q(e.Service)} are calea programului scrisă cu spații și fără ghilimele, deci Windows poate încerca mai întâi o cale mai scurtă din ea",
                Description = $"{e.Service} ({F(e, "ServiceType")}, {F(e, "StartMode")}) are ImagePath = {image}. Calea conține spațiu înainte de „.exe” și nu este între ghilimele: Windows încearcă pe rând căile mai scurte (de exemplu {UnquotedCandidate(image)}) înainte de cea întreagă.",
                ClassificationReason = "Valoarea ImagePath din hive-ul SYSTEM este citită direct; regula se bazează doar pe forma căii (spațiu, fără ghilimele, serviciu pornit automat sau manual). Arată configurația, nu o rulare și nu un fișier plantat.",
                SupportingEvidence = [new EvidenceRef(e.EvidenceId, e.Locator, "configurație serviciu (ImagePath)", e.SourceSha256, $"ImagePath = {image}", "Registry LastWrite (cheie)", "Registry")],
                AlternativeExplanations = ["Multe programe vechi sau instalate de mână își scriu calea așa, fără intenție rea.", "Dacă un utilizator obișnuit nu poate scrie în folderele din cale, calea nu poate fi folosită pentru ridicarea drepturilor."],
                MissingEvidence = ["Drepturile de scriere pe folderele din cale (icacls) și existența unui fișier pe una dintre căile scurte; semnătura binarului."],
                Limitations = ["Se arată doar configurația din hive la colectare; drepturile pe foldere (ACL-urile live) nu sunt verificate aici.", "Ora este ultima scriere a cheii serviciului, nu momentul instalării."],
            });
        }

        // Firewall rules that allow a program from a user-writable folder (Firewall.evtx 2004/2005 older, 2097/2099 Windows 11).
        // Codes checked on real events: Action 3 = Allow, 2 = Block; Direction 1 = Inbound, 2 = Outbound.
        // Planner #15 F1: one finding per program path (a program usually gets several rules: TCP, UDP, per profile, re-added). The firewall events carry no
        // signature, so severity stays by direction only: inbound Allow = High, outbound Allow = Medium; the group takes the highest of its rules.
        foreach (var g in events.Where(e => Ev(e, "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall", 2004, 2005, 2097, 2099)
                                            && F(e, "Action") == "3" && IsUserWritable(F(e, "ApplicationPath")))
                                .GroupBy(stations.Key).SelectMany(s => s.GroupBy(e => F(e, "ApplicationPath").Replace('/', '\\').Trim(), StringComparer.OrdinalIgnoreCase)))
        {
            var rules = g.OrderBy(e => e.Time.Utc).ToList();
            var e = rules[0];
            bool inbound = rules.Any(r => F(r, "Direction") == "1");
            bool outbound = rules.Any(r => F(r, "Direction") != "1");
            var names = rules.Select(r => F(r, "RuleName")).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var actors = rules.Select(r => F(r, "ModifyingUser")).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var moreEv = rules.Count - 50;
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "FIREWALL-RULE-USERPATH",
                Title = $"Regulă de firewall care permite {(inbound && outbound ? "intrarea și ieșirea" : inbound ? "intrarea" : "ieșirea")} pentru un program dintr-o locație în care conturi fără drepturi de administrator pot scrie: {WinPath.GetFileName(g.Key)}" +
                        (rules.Count > 1 ? $" ({rules.Count} reguli)" : ""),
                Severity = inbound ? Severity.High : Severity.Medium, Category = "DefenseEvasion", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1562.004", FirstSeenUtc = e.Time.Utc, LastSeenUtc = rules[^1].Time.Utc, File = g.Key, User = string.Join(", ", actors),
                PlainWhat = (PlainPhrases.KnownActor(F(e, "ModifyingUser")) ? "a adăugat sau a modificat" : "S-a adăugat sau s-a modificat") +
                            $" {(rules.Count > 1 ? $"{rules.Count} reguli ale" : "o regulă a")} firewall-ului care lasă programul {PlainPhrases.Q(PlainPhrases.Leaf(g.Key))} să {(inbound && outbound ? "primească conexiuni din rețea și să se conecteze la rețea" : inbound ? "primească conexiuni din rețea" : "se conecteze la rețea")}, deși se află într-un folder în care se poate scrie fără drepturi de administrator",
                Description = $"{(rules.Count > 1 ? $"{rules.Count} reguli" : "Regula")} „{string.Join("”, „", names.Take(8))}”{(names.Count > 8 ? $" și încă {names.Count - 8}" : "")} ({(inbound && outbound ? "Inbound și Outbound" : inbound ? "Inbound" : "Outbound")}, Allow) pentru {g.Key}, adăugate/modificate de {string.Join(", ", rules.Select(r => F(r, "ModifyingApplication")).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5))}; " +
                              $"prima {LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)}, ultima {LogAnalyzer.Dfir.Language.CaseClock.At(rules[^1].Time.Utc)}." +
                              (moreEv > 0 ? $" Primele 50 de evenimente sunt atașate ca probă; și încă {moreEv} sunt în cronologie." : ""),
                ClassificationReason = "Evenimentul de firewall arată o regulă de tip Allow pentru o cale în care conturi fără drepturi de administrator pot scrie. Evenimentul nu conține semnătura programului, deci severitatea urmează doar direcția (intrare = High, ieșire = Medium).",
                SupportingEvidence = rules.Take(50).Select(r => Ref(r, "regulă firewall")).ToList(),
                AlternativeExplanations = ["Aplicații per utilizator (de ex. jocuri, clienți de chat) își adaugă reguli la instalare."],
                MissingEvidence = ["Semnătura digitală a programului (nu este în evenimentul de firewall)."],
            });
        }

        // WMI event subscriptions: WMI-Activity 5861 (permanent event consumer registered) and Sysmon 19/20/21 (filter / consumer / binding).
        // Built-in consumers that Windows registers itself are left out.
        // 5861 = one finding per (ESS filter, CONSUMER) pair (repeated 5861 for the same pair are aggregated); severity follows the consumer class.
        bool Is5861(TimelineEvent e) => Ev(e, "Microsoft-Windows-WMI-Activity/Operational", 5861);
        var wmiSubs = events.Where(e => (Is5861(e) || Ev(e, Wp11Rules.Sysmon, 19, 20, 21)) &&
                                        !(IsBuiltInWmiSubscription(F(e, "CONSUMER", "Consumer", "Name", "ESS")) &&
                                          (!Is5861(e) || F(e, "ESS") is not { Length: > 0 } ess0 || ess0.Equals("SCM Event Log Filter", StringComparison.OrdinalIgnoreCase)))).ToList();
        foreach (var g in wmiSubs.GroupBy(e => (F(e, "CONSUMER", "Consumer", "Name", "ESS") is { Length: > 0 } k ? k : "(fără nume) " + e.EventId) +
                                               (Is5861(e) ? "\u0001" + F(e, "ESS") : ""), StringComparer.OrdinalIgnoreCase))
        {
            var first = g.OrderBy(e => e.Time.Utc).First();
            var key = g.Key.Split('\u0001')[0];
            bool is5861 = Is5861(first);
            var sev = is5861 ? WmiConsumerSeverity(F(first, "CONSUMER")) : Severity.High;
            var props = is5861 ? WmiPossibleCauseProps(F(first, "PossibleCause")) : [];
            string P(string section, string name) => props.FirstOrDefault(x => x.Section == section && x.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value ?? "";
            var details = new List<string>();
            if (is5861)
            {
                if (F(first, "Namespace") is { Length: > 0 } wns) details.Add($"spațiu de nume {wns}");
                if (F(first, "ESS") is { Length: > 0 } ess) details.Add($"filtru {Trunc(ess, 120)}");
                if (P("filter", "Query") is { Length: > 0 } q) details.Add($"interogare filtru {Trunc(q, 300)}");
                if (WmiConsumerClass(F(first, "CONSUMER")) is { Length: > 0 } cls) details.Add($"clasa consumatorului {cls}");
                if (WmiTypedName.Match(F(first, "CONSUMER")) is { Success: true } cm) details.Add($"consumator {Trunc(cm.Groups["name"].Value, 120)}");
                foreach (var pn in new[] { "CommandLineTemplate", "ExecutablePath", "ScriptText", "ScriptFileName", "Filename", "SourceName" })
                    if ((P("consumer", pn) is { Length: > 0 } pv ? pv : F(first, pn)) is { Length: > 0 } val) details.Add($"{pn} = {Trunc(val, 300)}");
            }
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-WMI", Title = $"Abonament WMI permanent înregistrat: {Trunc(key, 80)}",
                Severity = sev, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.Medium, MitreTechniqueId = "T1546.003",
                FirstSeenUtc = g.Min(e => e.Time.Utc), LastSeenUtc = g.Max(e => e.Time.Utc), User = first.User,
                PlainWhat = sev == Severity.High
                    ? "S-a înregistrat în Windows o regulă ascunsă care pornește singură o comandă sau un script când se întâmplă ceva pe calculator (de exemplu la pornire), fără un fișier vizibil"
                    : "S-a înregistrat în Windows o regulă ascunsă (abonament WMI permanent) care reacționează singură când se întâmplă ceva pe calculator, fără un fișier vizibil",
                Description = $"Ce s-a întâmplat: Windows a înregistrat un abonament WMI permanent (evenimente {string.Join(", ", g.Select(e => e.EventId).Distinct())}): " +
                              (details.Count > 0 ? string.Join("; ", details) : Trunc(Wp11Rules.AllText(first), 240)) + ". " +
                              "De ce contează: un abonament WMI reacționează la un eveniment (pornire, oră) fără fișier vizibil și supraviețuiește repornirii; arată că există un mecanism de persistență, nu cine l-a creat și nici că a rulat. Ce verificați: consumatorul (comanda sau scriptul) și cine l-a creat.",
                ClassificationReason = "Înregistrare directă a unui consumator / filtru / legături WMI permanente (WMI-Activity 5861, Sysmon 19-21).",
                SupportingEvidence = g.Take(10).Select(e => Ref(e, $"WMI {e.EventId}")).ToList(),
                AlternativeExplanations = ["Software de administrare sau de monitorizare legitim înregistrează abonamente WMI (de exemplu agenți de inventar)."],
                RecommendedNextSteps = ["Listați abonamentele cu Get-CimInstance -Namespace root/subscription -ClassName __EventConsumer și verificați comanda.", "Stabiliți contul și procesul care l-au creat."],
            });
        }

        // Registry autostarts (Run/RunOnce, Winlogon, IFEO) from saved hives.
        foreach (var e in events.Where(e => e.Source == "RunKey" && IsUserWritable(e.Path)))
        {
            // lab 2026-11-10: the default per-user OneDrive Run value was Medium persistence in every profile of every station
            bool oneDrive = KnownDefaults.IsDefaultOneDrivePath(F(e, "Command"));
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-RUNKEY-USERPATH", Title = $"Pornire automată dintr-o locație în care conturi fără drepturi de administrator pot scrie: {F(e, "ValueName")}",
                Severity = oneDrive ? Severity.Low : Severity.Medium, Category = "Persistence", Classification = oneDrive ? Classification.Candidate : Classification.Direct,
                Confidence = oneDrive ? Confidence.Low : Confidence.High,
                MitreTechniqueId = "T1547.001", FirstSeenUtc = e.Time.Utc, File = e.Path, Process = e.Process, User = e.User,
                // the time is that of the key: it follows „Pe …, la ora …” as the moment the key was last written, never as the moment of the start (tester P3-19)
                PlainWhat = (e.Time.Utc is null ? "Programul " : "A fost scrisă ultima dată cheia din registru în care programul ") +
                            $"{PlainPhrases.Q(PlainPhrases.Leaf(e.Path))} este pus să pornească singur la fiecare autentificare, dintr-un folder în care se poate scrie fără drepturi de administrator" +
                            (oneDrive ? "; este calea implicită a OneDrive din Windows" : ""),
                Description = $"{F(e, "Hive")}\\{F(e, "Key")}: {F(e, "ValueName")} = {F(e, "Command")}" + (oneDrive ? " " + KnownDefaults.OneDriveNote : ""),
                ClassificationReason = "Valoarea din cheia Run/RunOnce indică o cale în care conturi fără drepturi de administrator pot scrie. Ora este LastWriteTime al cheii." + (oneDrive ? " Calea este cea implicită a OneDrive." : ""),
                SupportingEvidence = [Ref(e, "valoare Run")],
                AlternativeExplanations = [oneDrive ? KnownDefaults.OneDriveAlternative : "Multe aplicații per utilizator (actualizatoare, sincronizare) pornesc legitim din AppData."],
                RecommendedNextSteps = oneDrive ? [KnownDefaults.OneDriveNextStep] : [],
            });
        }
        foreach (var e in events.Where(e => e.Source == "IFEO"))
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-IFEO-DEBUGGER", Title = $"Image File Execution Options: {F(e, "Target")} este înlocuit de {e.Process}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1546.012", FirstSeenUtc = e.Time.Utc, File = e.Path, Process = e.Process,
                PlainWhat = $"Există în Windows o setare care pornește {PlainPhrases.Q(e.Process.Length > 0 ? e.Process : PlainPhrases.Leaf(F(e, "Command")))} ca depanator al programului {PlainPhrases.Q(F(e, "Target"))}, adică la pornirea acestuia rulează și celălalt program; setarea poate fi legitimă (depanator instalat de dezvoltatori) sau poate fi folosită pentru a rula ascuns alt program",
                Description = $"La pornirea {F(e, "Target")} Windows rulează {F(e, "Command")}.",
                ClassificationReason = "Valoarea Debugger din IFEO redirecționează pornirea programului țintă.",
                SupportingEvidence = [Ref(e, "IFEO Debugger")],
                AlternativeExplanations = ["Depanatoare instalate intenționat de dezvoltatori (de ex. vsjitdebugger.exe)."],
            });
        foreach (var e in events.Where(e => e.Source == "Winlogon" && F(e, "NonDefault") == "true"))
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PERSIST-WINLOGON", Title = $"Winlogon {F(e, "ValueName")} diferit de valoarea implicită",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High,
                MitreTechniqueId = "T1547.004", FirstSeenUtc = e.Time.Utc, File = e.Path,
                PlainWhat = $"Există în setările de pornire a sesiunii (intrarea în cont) valoarea {PlainPhrases.Q(F(e, "ValueName"))} schimbată față de cea obișnuită: Windows pornește {PlainPhrases.Q(PlainPhrases.Cut(F(e, "Command"), 100))} la intrarea în cont",
                Description = $"{F(e, "ValueName")} = {F(e, "Command")}",
                ClassificationReason = "Shell diferit de explorer.exe sau Userinit cu alte programe decât userinit.exe.",
                SupportingEvidence = [Ref(e, "Winlogon")],
                AlternativeExplanations = ["Medii kiosk sau shell-uri înlocuite intenționat de administrator."],
            });

        // 4. Execution from user-writable locations (Prefetch references), scripts launched by installers.
        var userPathExec = new List<Finding>();
        // the runs before the last one, newest first: a program started again a day later must not hide the run that stands beside a serious finding (review R16B)
        var earlierRuns = new Dictionary<Finding, List<Finding>>(ReferenceEqualityComparer.Instance);
        // the programs whose Prefetch counts one run
        var ranOnce = new HashSet<Finding>(ReferenceEqualityComparer.Instance);
        foreach (var g in events.Where(e => e.Source == "Prefetch").GroupBy(e => (stations.Key(e), e.Fields.GetValueOrDefault("PrefetchHash") + e.Process)))
        {
            var ofProgram = g.OrderByDescending(x => x.Time.Utc).ToList();
            var e = ofProgram[0];
            var refsFiles = F(e, "ReferencedFiles").Split('|');
            var exePath = Wp14Rules.PrefetchProgram(e) ?? e.Path;
            var name = exePath.Length > 0 && WinPath.GetFileName(exePath) is var whole && whole.Length > e.Process.Length && whole.StartsWith(e.Process, StringComparison.OrdinalIgnoreCase) ? whole : e.Process;   // the header cuts a long name
            if (IsUserWritable(exePath))
            {
                Finding OfRun(TimelineEvent run) => new()
                {
                    FindingId = "", RuleId = "EXEC-USERPATH", Title = $"Program rulat dintr-o locație în care conturi fără drepturi de administrator pot scrie: {name}",
                    Severity = Severity.Medium, Category = "Execution", Classification = Classification.Direct, Confidence = Confidence.High,
                    LastSeenUtc = run.Time.Utc, Host = e.Host, File = exePath, Process = name,
                    Description = $"{exePath} a rulat {(long.TryParse(F(e, "RunCount"), out var times) ? PlainPhrases.Times((int)Math.Min(times, int.MaxValue)) : "de un număr necunoscut de ori")}; " +
                                  (ReferenceEquals(run, e) ? "" : $"aici este vorba despre rularea de la {LogAnalyzer.Dfir.Language.CaseClock.At(run.Time.Utc)}; ") + $"ultima rulare {LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)}.",
                    ClassificationReason = "Fișierul Prefetch al programului (execuție dovedită).", SemanticType = SemanticType.Execution,
                    SupportingEvidence = [Ref(run, "Prefetch")],
                    AlternativeExplanations = ["Instalator sau aplicație legitimă instalată per utilizator."],
                };
                var last = OfRun(e);
                userPathExec.Add(last);
                if (ofProgram.Count == 1 && F(e, "RunCount") == "1") ranOnce.Add(last);
                if (ofProgram.Count > 1) earlierRuns[last] = ofProgram.Skip(1).Where(r => r.Time.Utc is not null).DistinctBy(r => r.Time.Utc).Select(OfRun).ToList();
            }
            // No exclusion by folder name: a script run from a user-writable folder is always reported, even when it looks like one of our own
            // (the LADFIR_REMOTE_ folders seen on a developer PC come from the test suite, and any name can be imitated by an attacker).
            var scripts = refsFiles.Where(r => ScriptExtensions.Any(x => r.EndsWith(x, StringComparison.OrdinalIgnoreCase)) && IsUserWritable(r)).ToList();
            if (scripts.Count > 0 && Lolbins.Contains(e.Process))
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = "EXEC-SCRIPT-VIA-LOLBIN", Title = $"{e.Process} a lucrat cu scripturi din locații în care conturi fără drepturi de administrator pot scrie",
                    Severity = Severity.High, Category = "Execution", Classification = Classification.Direct, Confidence = Confidence.Medium, MitreTechniqueId = "T1218",
                    LastSeenUtc = e.Time.Utc, Process = e.Process, File = string.Join("; ", scripts.Take(5)),
                    PlainWhat = $"Programul {PlainPhrases.Q(e.Process)} (o unealtă Windows adesea folosită abuziv) a lucrat cu {LogAnalyzer.Dfir.Language.RoText.CountMasc(scripts.Count, "script", "scripturi")} din foldere în care se poate scrie fără drepturi de administrator ({PlainPhrases.List(scripts.Select(x => PlainPhrases.Q(PlainPhrases.Leaf(x))).ToList(), 3, ("script", "scripturi"))})",
                    Description = $"Prefetch-ul lui {e.Process} face referire la: {string.Join(", ", scripts.Take(10))}.",
                    ClassificationReason = "Fișiere referite în Prefetch în timpul execuției programului.",
                    SupportingEvidence = [Ref(e, "Prefetch ReferencedFiles")],
                });
        }

        // 4b. BAM (execution) and Amcache (presence) from user-writable locations, one entry per path.
        foreach (var e in events.Where(e => e.Source is "BAM" or "Amcache" && IsUserWritable(e.Path))
                                .GroupBy(e => (e.Source, stations.Key(e), e.Path.ToLowerInvariant())).Select(g => g.OrderByDescending(x => x.Time.Utc).First()))
            userPathExec.Add(new Finding
            {
                FindingId = "", RuleId = "EXEC-USERPATH", Title = $"{(e.Source == "BAM" ? "Program rulat" : "Program prezent")} dintr-o locație în care conturi fără drepturi de administrator pot scrie: {e.Process}",
                Severity = Severity.Medium, Category = "Execution", Classification = Classification.Direct,
                Confidence = e.Source == "BAM" ? Confidence.High : Confidence.Medium, LastSeenUtc = e.Time.Utc, Host = e.Host, File = e.Path, Process = e.Process, User = e.User,
                Description = e.Source == "BAM"
                    ? $"{e.Path}: ultima rulare {LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} (BAM, utilizator {e.User})."
                    : $"{e.Path}: prezent în Amcache (SHA-1 {e.Hash}, {F(e, "Publisher")} {F(e, "Version")}), intrare scrisă {LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)}.",
                ClassificationReason = e.Source == "BAM" ? "BAM înregistrează ultima execuție per utilizator." : "Amcache înregistrează prezența/instalarea programului.",
                SemanticType = AntiOverclaim.SemanticForArtifact(e.Source),
                SupportingEvidence = [Ref(e, e.Source)],
                AlternativeExplanations = ["Instalator sau aplicație legitimă instalată per utilizator."],
            });

        // 5. Network: LOLBins with real traffic (SRUM), upload-heavy applications.
        var srum = events.Where(e => e.Source == "SRUM").ToList();
        static long Sent(TimelineEvent e) => long.TryParse(e.Fields.GetValueOrDefault("BytesSent"), out var b) ? b : 0;
        foreach (var g in srum.GroupBy(e => (Host: stations.Key(e), Path: e.Path.ToLowerInvariant())))
        {
            var app = g.First().Path;
            long sent = g.Sum(e => long.TryParse(F(e, "BytesSent"), out var s) ? s : 0), recv = g.Sum(e => long.TryParse(F(e, "BytesRecvd"), out var r) ? r : 0);
            var exe = WinPath.GetFileName(app.TrimEnd('\\'));
            if (Lolbins.Contains(exe) && sent + recv > 1_000_000 && !exe.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) || IsUserWritable(app) && sent > 5_000_000)
            {
                DateTimeOffset? begins = g.Min(e => e.Time.Utc), ends = g.Max(e => e.Time.Utc);
                // SRUM writes the end of an interval of one hour: only a run from the first interval to the last record is one that sent this traffic (another day's run confirms nothing about it)
                var prefetch = events.Where(e => e.Source == "Prefetch" && e.Process.Equals(exe, StringComparison.OrdinalIgnoreCase) && e.Time.Utc >= begins - TimeSpan.FromHours(1) && e.Time.Utc <= ends
                                                 && !stations.Apart(e.Host, g.Key.Host)).OrderBy(e => e.Time.Utc).ToList();
                // the first interval, where the window begins, then the largest ones; told in the order of time
                var cited = g.OrderBy(e => e.Time.Utc ?? DateTimeOffset.MaxValue).Take(1).Concat(g.OrderByDescending(Sent)).Distinct().Take(10).Select(e => (Event: e, Says: $"SRUM {F(e, "BytesSent")} B trimiși"))
                             .Concat(prefetch.Take(3).Select(p => (Event: p, Says: "Prefetch"))).OrderBy(x => x.Event.Time.Utc ?? DateTimeOffset.MaxValue).ToList();
                f.Add(new Finding
                {
                    FindingId = Id(), RuleId = Lolbins.Contains(exe) ? "NET-LOLBIN-TRAFFIC" : "NET-USERPATH-UPLOAD",
                    Title = Lolbins.Contains(exe) ? $"{exe} (unealtă Windows abuzată frecvent) a transferat date în rețea" : $"{exe} (dintr-o locație în care conturi fără drepturi de administrator pot scrie) a trimis {LogAnalyzer.Dfir.Language.RoText.Number(sent / 1_000_000.0, "0.#")} MB",
                    Severity = Severity.High, Category = "Command and Control / Exfiltration",
                    Classification = prefetch.Count > 0 ? Classification.Correlated : Classification.Candidate, Confidence = prefetch.Count > 0 ? Confidence.High : Confidence.Medium,
                    FirstSeenUtc = cited[0].Event.Time.Utc, LastSeenUtc = ends, Process = exe, File = app,
                    PlainWhat = $"Programul {PlainPhrases.Q(exe)} ({(Lolbins.Contains(exe) ? "o unealtă Windows adesea folosită abuziv" : "pornit dintr-un folder în care se poate scrie fără drepturi de administrator")}) a trimis în rețea circa {BytesText(sent)} și a primit circa {BytesText(recv)}" +
                                (prefetch.Count > 0 ? "; faptul că a rulat este confirmat și de lista programelor pornite" : "") + "; probele nu arată cu ce adrese a comunicat",
                    Description = $"SRUM: {LogAnalyzer.Dfir.Language.RoText.Number(sent)} B trimiși, {LogAnalyzer.Dfir.Language.RoText.Number(recv)} B primiți, în {LogAnalyzer.Dfir.Language.RoText.Count(g.Count(), "interval orar", "intervale orare")}." +
                                  (prefetch.Count > 0 ? $" Prefetch confirmă execuția (ultima {LogAnalyzer.Dfir.Language.CaseClock.At(prefetch.Max(p => p.Time.Utc))})." : ""),
                    ClassificationReason = prefetch.Count > 0 ? "Două surse independente: SRUM (trafic) și Prefetch (execuție)." : "O singură sursă (SRUM).",
                    SupportingEvidence = cited.Select(x => Ref(x.Event, x.Says)).ToList(),
                    AlternativeExplanations = Lolbins.Contains(exe) ? ["Build sau instalare legitimă care descarcă pachete."] : ["Aplicație legitimă cu sincronizare în cloud."],
                    MissingEvidence = ["SRUM nu arată destinațiile; folosiți captura de rețea sau jurnalele firewall-ului pentru adrese."],
                    MitreTechniqueId = Lolbins.Contains(exe) ? "T1127.001" : "T1041",
                });
            }
        }

        // 6. Credential attacks and remote access.
        // Brute force: the same user failing from the same address CredentialThreshold times inside CredentialWindow.
        const string PsDirectPlaceholderAccount = "?<PSDirectVMLegacy>";
        // A wrong password for a domain account never reaches the station: the domain controller refuses it and writes 4771 (Kerberos pre-authentication
        // failed) or 4776 (NTLM validation failed) in its own log (lab DC01 2026-11-07: 17 × 4771 for one guessing series, no 4625 anywhere).
        var failures = events.Where(e => e.Time.Utc is not null && (Ev(e, "Security", 4625) || IsDcPasswordFailure(e))).ToList();
        // not split by the computer name: 4776 takes it from the client, and a name changed at every attempt would keep each series under the
        // threshold (review round 2); all the names of the series are told instead
        foreach (var g in failures.GroupBy(e => (FailIp(e), F(e, "TargetUserName").ToLowerInvariant())))
        {
            var ordered = Once(g.OrderBy(e => e.Time.Utc).ToList());
            if (FindBurst(ordered.Select(e => (e.Time.Utc!.Value, "")).ToList(), CredentialThreshold, CredentialWindow, distinct: false) is not { } b) continue;
            var inWindow = ordered.Skip(b.Start).Take(b.End - b.Start + 1).ToList();
            string account = F(inWindow[0], "TargetUserName");
            bool atDc = inWindow.Any(IsDcPasswordFailure);
            // lab 2026-11-10: every PowerShell Direct connection from the Hyper-V host leaves failed logons for the placeholder account "?<PSDirectVMLegacy>"
            // inside the virtual machine (309 in one lab case). It is the host probing the guest, not a person guessing a password: lower severity, said plainly.
            bool psDirect = account.Equals(PsDirectPlaceholderAccount, StringComparison.OrdinalIgnoreCase);
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "CRED-BRUTEFORCE", Title = $"{LogAnalyzer.Dfir.Language.RoText.Count(inWindow.Count, "autentificare eșuată", "autentificări eșuate")} pentru {account} " +
                        (g.Key.Item1.Trim() is not ("" or "-") ? $"de la {g.Key.Item1}"
                            : atDc ? "(controlerul de domeniu nu a înregistrat adresa)" : "fără adresă de rețea (autentificare locală sau prin serviciu)"),
                Severity = psDirect ? Severity.Low : Severity.Medium, Category = "Credential Access", Classification = psDirect ? Classification.Candidate : Classification.Direct,
                Confidence = psDirect ? Confidence.Low : Confidence.High, MitreTechniqueId = "T1110",
                FirstSeenUtc = inWindow[0].Time.Utc, LastSeenUtc = inWindow[^1].Time.Utc, Ip = g.Key.Item1, User = account,
                PlainWhat = psDirect ? $"Gazda Hyper-V s-a conectat {PlainPhrases.Times(inWindow.Count)} la această mașină virtuală prin PowerShell Direct; fiecare conexiune lasă o autentificare eșuată pentru contul tehnic {PlainPhrases.Q(account)}"
                    : $"Cineva a încercat {PlainPhrases.Times(inWindow.Count)} o parolă greșită pentru contul {PlainPhrases.Q(account)}" +
                            (inWindow.Select(FailWs).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } wss
                                ? (wss.Count == 1 ? $", de la calculatorul {PlainPhrases.Q(wss[0])}"
                                    : $", de la calculatoare cu {wss.Count} nume diferite ({PlainPhrases.List(wss.Select(PlainPhrases.Q).ToList(), 3, ("nume", "nume"))}; numele îl declară cel care încearcă)") +
                                (g.Key.Item1.Trim() is "" or "-" ? "" : $" (adresa {g.Key.Item1.Trim()})")
                              : g.Key.Item1.Trim() is "" or "-" ? "" : $", de la adresa {g.Key.Item1.Trim()}") +
                            (atDc ? "; controlerul de domeniu a refuzat parola" : ""),
                Description = $"Între {LogAnalyzer.Dfir.Language.CaseClock.At(inWindow[0].Time.Utc)} și {LogAnalyzer.Dfir.Language.CaseClock.At(inWindow[^1].Time.Utc)} (cel puțin {CredentialThreshold} încercări în {CredentialWindow.TotalMinutes:0} minute; în total {g.Count()} în probe).",
                ClassificationReason = "Autentificări eșuate repetate pentru același cont și aceeași adresă, într-o fereastră scurtă (4625 pe calculator; 4771 Kerberos sau 4776 NTLM pe controlerul de domeniu).",
                SupportingEvidence = inWindow.Take(15).Select(e => Ref(e, e.EventId)).ToList(),
                AlternativeExplanations = psDirect
                    ? [$"Contul „{PsDirectPlaceholderAccount}” nu este un cont real: apare în mașinile virtuale Hyper-V la conexiunile PowerShell Direct făcute de pe gazdă (observat în laborator). Verificați cine administrează gazda și dacă aceste conexiuni erau așteptate."]
                    : atDc
                    ? ["O parolă veche rămasă salvată (un serviciu, o unitate de rețea mapată, un telefon) încearcă singură, repetat, după schimbarea parolei.", "Utilizatorul și-a uitat parola."]
                    : ["Utilizatorul și-a uitat parola.", "Un serviciu sau o activitate planificată cu o parolă veche."],
            });
        }
        // Password spraying: one address tries many different accounts (few passwords each), which per-account counting never sees.
        foreach (var g in failures.Where(e => F(e, "TargetUserName").Length > 0 && F(e, "TargetUserName") != "-" && Wp11Rules.IsRemoteAddress(FailIp(e)))
                                  .GroupBy(FailIp))
        {
            var ordered = Once(g.OrderBy(e => e.Time.Utc).ToList());
            if (FindBurst(ordered.Select(e => (e.Time.Utc!.Value, F(e, "TargetUserName").ToLowerInvariant())).ToList(), CredentialThreshold, CredentialWindow, distinct: true) is not { } b) continue;
            var inWindow = ordered.Skip(b.Start).Take(b.End - b.Start + 1).ToList();
            var users = inWindow.Select(e => F(e, "TargetUserName")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "CRED-SPRAY", Title = $"Posibil password spraying: {LogAnalyzer.Dfir.Language.RoText.Count(users.Count, "cont diferit", "conturi diferite")} încercate de la {g.Key}",
                Severity = Severity.High, Category = "Credential Access", Classification = Classification.Direct, Confidence = Confidence.Medium, MitreTechniqueId = "T1110.003",
                FirstSeenUtc = inWindow[0].Time.Utc, LastSeenUtc = inWindow[^1].Time.Utc, Ip = g.Key,
                PlainWhat = $"Cineva a încercat parole pe {LogAnalyzer.Dfir.Language.RoText.Count(users.Count, "cont", "conturi")} diferite ({PlainPhrases.List(users.Select(PlainPhrases.Q).ToList(), 3, ("cont", "conturi"))}), de la adresa {g.Key}, într-un interval scurt, puține pe fiecare cont, așa cum se face ca să nu se blocheze conturile",
                Description = $"Între {LogAnalyzer.Dfir.Language.CaseClock.At(inWindow[0].Time.Utc)} și {LogAnalyzer.Dfir.Language.CaseClock.At(inWindow[^1].Time.Utc)}, de la {g.Key} au eșuat autentificări pentru {LogAnalyzer.Dfir.Language.RoText.Count(users.Count, "cont diferit", "conturi diferite")} ({string.Join(", ", users.Take(10))}{(users.Count > 10 ? ", …" : "")}). " +
                              "Ce s-a întâmplat: aceeași adresă a încercat puține parole pe multe conturi. De ce contează: așa se evită blocarea contului și se găsesc conturi cu parole slabe. Ce verificați: dacă după serie există o autentificare reușită (4624) de la aceeași adresă.",
                ClassificationReason = $"Cel puțin {CredentialThreshold} conturi distincte cu autentificări eșuate (4625, 4771, 4776) de la aceeași adresă în {CredentialWindow.TotalMinutes:0} minute.",
                SupportingEvidence = inWindow.Take(15).Select(e => Ref(e, e.EventId)).ToList(),
                AlternativeExplanations = ["Un server sau o aplicație care validează conturi cu parole expirate (serviciu, scaner de vulnerabilități autorizat)."],
                RecommendedNextSteps = ["Căutați 4624 de la aceeași adresă după serie.", "Blocați sau monitorizați adresa dacă este externă; resetați parolele conturilor reușite."],
            });
        }
        foreach (var rdp in events.Where(e => Ev(e, "Security", 4624) && F(e, "LogonType") == "10" && IpClassifier.IsExternal(F(e, "IpAddress"))).GroupBy(stations.Key).Select(s => s.ToList()))
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "REMOTE-RDP-PUBLIC", Title = "Autentificări RDP de pe adrese din Internet",
                Severity = Severity.High, Category = "Initial Access", Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "T1133",
                FirstSeenUtc = rdp.Min(e => e.Time.Utc), LastSeenUtc = rdp.Max(e => e.Time.Utc),
                PlainWhat = $"Cineva s-a conectat la acest calculator de la distanță, prin Internet (ecranul calculatorului a fost preluat prin rețea), cu {(rdp.Select(e => F(e, "TargetUserName")).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? "contul " + PlainPhrases.Q(F(rdp[0], "TargetUserName")) : "mai multe conturi")}, de la {PlainPhrases.List(rdp.Select(e => F(e, "IpAddress")).Distinct().Select(a => a is "" or "-" ? "o adresă necunoscută" : "adresa " + a).ToList(), 3)} ({PlainPhrases.Times(rdp.Count)})",
                Description = string.Join("; ", rdp.GroupBy(e => (F(e, "TargetUserName"), F(e, "IpAddress"))).Select(g => $"{g.Key.Item1} de la {g.Key.Item2} ({g.Count()})")),
                ClassificationReason = "Evenimente 4624 cu tip 10 și adresă publică.",
                SupportingEvidence = rdp.Take(20).Select(e => Ref(e, "4624 RDP")).ToList(),
            });

        // 7. Suspicious PowerShell.
        // One finding per script block (blocks split over several 4104 records share a ScriptBlockId). The keyword list and weights are data
        // (Data/rule_lists.json); Windows marks blocks with suspicious APIs as Warning (Level 3), which counts on its own.
        var psCfg = Wp11Data.Default.Lists.Powershell;
        var psBlocks = events.Where(e => Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104))
            .GroupBy(e => F(e, "ScriptBlockId") is { Length: > 0 } sid ? "id:" + sid : "ev:" + e.EvidenceId + e.Locator).ToList();
        // The id is given only to the blocks that are listed (top 100): giving one to every block left holes in the numbering (evaluation 2026-11-05).
        var psFindings = new List<(int Score, bool Cim, DateTimeOffset? First, EvidenceRef FirstRef, Func<string, Finding> Make)>();
        var cimModules = new List<(string User, string Host, string Class, int Runs, DateTimeOffset? Last, TimelineEvent First, Func<string, Finding> Make)>();
        var psSuspect = new List<(List<TimelineEvent> Parts, string Text, List<PowerShellKeyword> HitKw, int Score, bool Cim)>();
        foreach (var blk in psBlocks)
        {
            var parts = blk.OrderBy(e => int.TryParse(F(e, "MessageNumber"), out var mn) ? mn : 0).ToList();
            var text = string.Concat(parts.Select(e => F(e, "ScriptBlockText")));
            var hitKw = psCfg.Keywords.Where(k => k.Text.Length > 0 && text.Contains(k.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            int score = hitKw.Sum(k => k.Weight);
            bool warned = parts.Any(e => F(e, "_xLevel") == "3");
            // Two distinct indicators, or one heavy one, or Windows' own Warning flag; a single weight-2 keyword (an installer's iex) is not enough.
            if (hitKw.Count < 2 && score < psCfg.MinScore && !warned) continue;
            // Windows' Warning flag alone on the module Windows generates for every CIM cmdlet (Get-Disk, Get-NetAdapter...) is administration, not a
            // finding: one lab VM gave 87 such blocks (2026-11-06). A keyword hit in the same text still counts.
            // Never summarised away (review rounds 1-2: a deny-list cannot prove a pasted prologue is the generated module): each distinct text stays
            // its own finding with its evidence, only Low; the same module run again is one finding with the count (87 blocks -> a few rows).
            psSuspect.Add((parts, text, hitKw, score, hitKw.Count == 0 && IsGeneratedCimModule(text)));
        }
        // The same script text run again by the same account on the same host (a helper every remote copy loads, a scheduled script) is one finding
        // with the count, not one per run; another account or host is its own finding (review round 1).
        // Planner #15 F1: a script that has a Path in 4104 is one script by its file name and matched keywords (a copy of the same collect.ps1 in many
        // temp folders is one finding); without a Path the script is identified by its text. Every run stays as evidence; the number of distinct texts is told.
        foreach (var same in psSuspect.GroupBy(b => (PsScriptKey(b.Parts, b.Text, b.HitKw), b.Cim, b.Parts[0].User.ToLowerInvariant(), b.Parts[0].Host.ToLowerInvariant())))
        {
            var (parts, text, hitKw, score, cim) = same.OrderByDescending(b => b.Score).ThenBy(b => b.Parts[0].Time.Utc).First();
            int runs = same.Count();
            int variants = same.Select(b => b.Text).Distinct().Count();
            var paths = same.Select(b => F(b.Parts[0], "Path")).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var psAlt = new List<string>(["Scripturi de administrare sau de instalare legitime."]);
            if (paths.Any(IsDevOrBuildScriptPath)) psAlt.Add("script de dezvoltare/compilare rulat local");
            if (paths.Any(p => p.Contains(@"\ladfir_remote_", StringComparison.OrdinalIgnoreCase))) psAlt.Add("script de colectare la distanță pornit de LogAnalyzer însuși (folder ladfir_remote_*)");
            var matchedLine = hitKw.Count == 0 ? "" : text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => hitKw.Any(k => l.Contains(k.Text, StringComparison.OrdinalIgnoreCase))) ?? "";
            var variantNote = (variants > 1 ? $" {(paths.Count > 0 ? "Același nume de script și aceleași cuvinte-cheie" : "Același text, în afară de identificatori (GUID) sau nume aleatorii de fișiere temporare")}, dar {variants} texte diferite{(paths.Count > 0 ? $" din {LogAnalyzer.Dfir.Language.RoText.Count(paths.Count, "cale", "căi")}" : "")}; toate rulările sunt atașate ca probă (primele 50)." : "") +
                              (paths.Count > 0 ? $" Cale: {paths[0]}{(paths.Count > 1 ? $" și încă {paths.Count - 1}" : "")}." : "") +
                              (matchedLine.Length > 0 ? $" Linia potrivită: „{Trunc(matchedLine, 200)}”." : "");
            var runStarts = same.OrderBy(b => b.Parts[0].Time.Utc).Select(b => b.Parts[0]).ToList();
            // the first record of every run, always including the last run (LastSeen points at it)
            var allParts = runStarts.Count <= 50 ? runStarts : [.. runStarts.Take(49), runStarts[^1]];
            bool amsi = hitKw.Any(k => k.High);
            var first = parts[0];
            var last = runStarts[^1].Time.Utc;
            var mitre = hitKw.OrderByDescending(k => k.Weight).Select(k => k.Mitre).FirstOrDefault(m => m.Length > 0) ?? "T1059.001";
            Func<string, Finding> make = id => new Finding
            {
                FindingId = id, RuleId = "PS-SUSPICIOUS",
                Title = hitKw.Count > 0 ? $"Bloc PowerShell suspect: {string.Join(", ", hitKw.OrderByDescending(k => k.Weight).Take(4).Select(k => k.Text.Trim()))}"
                        : cim ? $"Modul PowerShell cu prologul modulelor CIM generate de Windows, marcat Avertisment: {CimClassName(text)}" : "Bloc PowerShell marcat de Windows ca suspect (nivel Avertisment)",
                Severity = cim ? Severity.Low : amsi || score >= psCfg.HighScore ? Severity.High : Severity.Medium, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Medium, MitreTechniqueId = mitre,
                FirstSeenUtc = first.Time.Utc, LastSeenUtc = last, User = first.User,
                PlainWhat = cim ? $"Windows a rulat un modul de administrare obișnuit ({CimClassName(text)}), marcat ca suspect doar automat; de obicei este administrare, nu un atac"
                    : hitKw.Count > 0 ? "a rulat un script PowerShell care folosește metode des întâlnite la descărcarea de programe, la ascunderea comenzilor sau la oprirea protecției" +
                        $" (cuvinte găsite în script: {string.Join(", ", hitKw.OrderByDescending(k => k.Weight).Take(3).Select(k => k.Text.Trim()))})" + (runs > 1 ? $"; același script a rulat {PlainPhrases.Times(runs)}" : "")
                    : "a rulat un script PowerShell pe care Windows însuși l-a marcat ca suspect" + (runs > 1 ? $"; același script a rulat {PlainPhrases.Times(runs)}" : ""),
                Description = $"Ce s-a întâmplat: un script PowerShell conține {(hitKw.Count > 0 ? "tehnici folosite des la descărcare, ofuscare sau dezactivarea protecției (" + string.Join(", ", hitKw.Select(k => k.Text.Trim())) + ")" : "apeluri pe care Windows însuși le marchează ca suspecte (nivel Warning)")}" +
                              (runs > 1 ? $"; același script a rulat {PlainPhrases.Times(runs)} (prima {LogAnalyzer.Dfir.Language.CaseClock.At(first.Time.Utc)}, ultima {LogAnalyzer.Dfir.Language.CaseClock.At(last)})" : "") + "." + variantNote + (runs > 50 ? $" Primele 50 de rulări sunt atașate; și încă {runs - 50} sunt în cronologie." : "") + " " +
                              $"De ce contează: aceste tehnici apar în atacuri fără fișiere, dar și în scripturi de administrare. Ce verificați: contul, procesul părinte și scopul scriptului. Începutul: {Trunc(text, 200)}",
                ClassificationReason = hitKw.Count > 0 ? $"Cuvinte-cheie ponderate în textul scriptului (scor {score}); Script Block Logging nu arată rezultatul execuției."
                    : cim ? "Doar nivelul Warning al Windows, pe un text care începe ca modulele CDXML generate pentru comenzile CIM (Get-Disk, Get-NetAdapter...): de obicei administrare, de aceea Low; prologul poate fi copiat, deci textul se citește."
                    : "Evenimentul 4104 are nivelul Warning, setat de Windows pentru conținut suspect.",
                SupportingEvidence = parts.Take(5).Concat(allParts.Skip(1)).Distinct().Select(e => Ref(e, "4104")).ToList(),
                AlternativeExplanations = psAlt,
                RecommendedNextSteps = ["Citiți scriptul complet și identificați contul și procesul care l-au lansat."],
            };
            // a generated module is never a .ps1 file and never runs from a folder any user can write: such a block is not one of the group
            if (cim && paths.Any(x => x.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || IsUserWritable(x))) psFindings.Add((0, true, first.Time.Utc, Ref(first, "4104"), make));
            else if (cim) cimModules.Add((first.User, first.Host, CimClassName(text), runs, last, first, make));
            else psFindings.Add((score, cim, first.Time.Utc, Ref(first, "4104"), make));
        }
        foreach (var g in cimModules.GroupBy(m => (m.User.ToLowerInvariant(), m.Host.ToLowerInvariant())))
        {
            // one class with two different texts is not one generated module twice: each of them stays its own finding
            var altered = g.GroupBy(m => m.Class, StringComparer.OrdinalIgnoreCase).Where(c => c.Count() > 1).SelectMany(c => c).ToHashSet();
            foreach (var m in altered) psFindings.Add((0, true, m.First.Time.Utc, Ref(m.First, "4104"), m.Make));
            var modules = g.Where(m => !altered.Contains(m)).OrderBy(m => m.First.Time.Utc).ToList();
            if (modules.Count == 0) continue;
            var head = modules[0];
            psFindings.Add((0, true, head.First.Time.Utc, Ref(head.First, "4104"), modules.Count == 1 ? head.Make : id => CimModulesFinding(id, head.First,
                modules.Select(m => m.Class).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(), modules.Count,
                modules.Sum(m => m.Runs), modules.Max(m => m.Last), GroupKeys.FirstAndLast(modules.Select(m => Ref(m.First, "4104")).ToList(), 100))));
        }
        // within the cap a Warning block that is not the generated CIM module comes before the CIM modules (lab SRV01: 98 CIM rows pushed others into the summary)
        var psOrdered = psFindings.OrderByDescending(x => x.Score).ThenBy(x => x.Cim).ThenBy(x => x.First).ToList();
        foreach (var (_, _, _, _, make) in psOrdered.Take(100)) f.Add(make(Id()));
        if (psFindings.Count > 100)
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PS-SUSPICIOUS", Title = $"Alte {psFindings.Count - 100} scripturi PowerShell suspecte nu au fost listate individual",
                Severity = Severity.Low, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Low, MitreTechniqueId = "T1059.001",
                PlainWhat = $"Mai multe scripturi PowerShell suspecte ({psFindings.Count - 100}, peste cele 100 afișate) nu au fost listate individual; ele se găsesc în cronologie",
                Description = "Raportul listează primele 100 de scripturi după scor (un script rulat de mai multe ori de același cont este unul); restul sunt în cronologie (evenimente 4104).",
                ClassificationReason = "Limită de afișare, nu o concluzie.",
                // evaluation 2026-11-05: without evidence the summary was rejected by the provenance binding and never reached the report
                SupportingEvidence = psOrdered.Skip(100).Take(20).Select(x => x.FirstRef).ToList(),
            });
        // 7a. Suspicious PowerShell command line from the classic "Windows PowerShell" log (400, engine start): HostApplication carries the full
        // command line even when Script Block Logging and process auditing are off (evaluation 2026-11-05: "-WindowStyle Hidden -EncodedCommand"
        // was in the log and gave no finding). Same keyword list and threshold as the script blocks; one finding per distinct command line.
        var hostApps = events.Where(e => Ev(e, "Windows PowerShell", 400))
            .Select(e => (e, cmd: HostApplication(F(e, "Data2", "HostApplication"))))
            .Where(x => x.cmd.Length > 0)
            .GroupBy(x => (Key: GroupKeys.Command(x.cmd), User: x.e.User.ToLowerInvariant(), Host: x.e.Host.ToLowerInvariant()));
        // Review 2026-11-05: the short forms (-e, -ec) and the decoded text count too; attacker text is shown with invisible / direction
        // characters made visible; at most 100 command lines are listed (same cap as the script blocks), the rest in one summary.
        var cmdLines = new List<(int Score, DateTimeOffset? First, EvidenceRef FirstRef, Func<string, Finding> Make)>();
        foreach (var g in hostApps)
        {
            var ordered = g.OrderBy(x => x.e.Time.Utc).ToList();
            var example = ordered[0].cmd;
            var (decoded, hitKw, labels, score, suspicious) = AssessPsCommand(example, psCfg);
            if (!suspicious) continue;
            var runs = ordered.Select(x => x.e).ToList();
            int variants = ordered.Select(x => x.cmd).Distinct(StringComparer.Ordinal).Count();
            var high = hitKw.Any(k => k.High) || score >= psCfg.HighScore;
            var mitre = decoded.Length > 0 ? "T1027" : hitKw.OrderByDescending(k => k.Weight).Select(k => k.Mitre).FirstOrDefault(m => m.Length > 0) ?? "T1059.001";
            var shownCmd = Visible(Trunc(example, 300));
            var shownDecoded = Visible(Trunc(decoded, 300));
            cmdLines.Add((score, runs[0].Time.Utc, Ref(runs[0], "Windows PowerShell 400 HostApplication"), id => new Finding
            {
                FindingId = id, RuleId = "PS-CMDLINE-SUSPICIOUS",
                Title = $"PowerShell pornit cu o linie de comandă suspectă: {string.Join(", ", labels.Take(4))}",
                Severity = high ? Severity.High : Severity.Medium, Category = "Execution",
                Classification = Classification.Candidate, Confidence = Confidence.Medium, MitreTechniqueId = mitre,
                FirstSeenUtc = runs[0].Time.Utc, LastSeenUtc = runs[^1].Time.Utc, User = runs[0].User,
                PlainWhat = "a pornit PowerShell" + (example.Contains("hidden", StringComparison.OrdinalIgnoreCase) ? " ascuns (fără fereastră vizibilă)" : "") +
                            (decoded.Length > 0 ? $", cu o comandă codificată care face: {PlainPhrases.Cut(shownDecoded, 160)}"
                              : $", cu o comandă care conține: {string.Join(", ", labels.Take(3))}") + (runs.Count > 1 ? $" ({PlainPhrases.Times(runs.Count)})" : ""),
                Description = $"Ce s-a întâmplat: PowerShell a pornit de {LogAnalyzer.Dfir.Language.RoText.Count(runs.Count, "dată", "ori")}" +
                              (runs.Count > 1 ? $" (prima {LogAnalyzer.Dfir.Language.CaseClock.At(runs[0].Time.Utc)}, ultima {LogAnalyzer.Dfir.Language.CaseClock.At(runs[^1].Time.Utc)})" : "") +
                              (variants > 1 ? $", în {LogAnalyzer.Dfir.Language.RoText.Count(variants, "variantă", "variante")} care diferă numai prin identificatori (GUID), nume aleatorii de fișiere temporare sau majuscule. Toate pornirile sunt în cronologie (Analysis/timeline.csv, evenimentul 400). Un exemplu, prima pornire, cu linia de comandă: {shownCmd}."
                                            : $" cu linia de comandă: {shownCmd}.") +
                              (shownDecoded.Length > 0 ? $" Comanda codificată, decodată: {shownDecoded}." : "") +
                              " De ce contează: fereastra ascunsă și comanda codificată sunt folosite ca să nu se vadă ce rulează; apar și în instrumente de administrare. Ce verificați: procesul părinte, contul și scopul comenzii.",
                ClassificationReason = $"Cuvinte-cheie ponderate în linia de comandă din evenimentul 400 și în comanda decodată (scor {score}); evenimentul arată pornirea, nu rezultatul.",
                SupportingEvidence = GroupKeys.FirstAndLast(runs).Select(e => Ref(e, "Windows PowerShell 400 HostApplication")).ToList(),
                AlternativeExplanations = ["Instrumente de administrare sau de instalare care pornesc PowerShell ascuns."],
                RecommendedNextSteps = ["Identificați procesul care a pornit PowerShell (Prefetch, BAM, 4688 dacă există) și verificați comanda decodată."],
            }));
        }
        var cmdOrdered = cmdLines.OrderByDescending(x => x.Score).ThenBy(x => x.First).ToList();
        foreach (var (_, _, _, make) in cmdOrdered.Take(100)) f.Add(make(Id()));
        if (cmdLines.Count > 100)
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PS-CMDLINE-SUSPICIOUS", Title = $"Alte {cmdLines.Count - 100} linii de comandă PowerShell suspecte nu au fost listate individual",
                Severity = Severity.Low, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Low, MitreTechniqueId = "T1059.001",
                PlainWhat = $"Mai multe porniri de PowerShell cu linii de comandă suspecte ({cmdLines.Count - 100}, peste cele 100 afișate) nu au fost listate individual; ele se găsesc în cronologie",
                Description = "Raportul listează primele 100 de linii de comandă după scor; restul sunt în cronologie (evenimente 400 din jurnalul Windows PowerShell).",
                ClassificationReason = "Limită de afișare, nu o concluzie.",
                SupportingEvidence = cmdOrdered.Skip(100).Take(20).Select(x => x.FirstRef).ToList(),
            });

        // 7c. The same assessment (AssessPsCommand: same keyword list, weights and threshold as 7a) on the commands of a PowerShell transcript: one finding per typed
        // command; it cites the transcript file and the command's start time. Direct: the command text IS in the file; the keyword match itself is an indication.
        var trCmds = new List<(int Score, DateTimeOffset? First, EvidenceRef FirstRef, Func<string, Finding> Make)>();
        foreach (var same in events.Where(e => e.Source == "PowerShellTranscript" && e.EventId == "Command" && F(e, "Command").Length > 0)
                                   .GroupBy(e => (GroupKeys.Command(F(e, "Command")), e.User.ToLowerInvariant(), e.Host.ToLowerInvariant(),
                                                  F(e, "Host Application").Contains("AuditCollector.ps1", StringComparison.OrdinalIgnoreCase))))
        {
            var runs = same.OrderBy(x => x.Time.Utc).ToList();
            var e = runs[0];
            var text = F(e, "Command");
            var repeated = Repeated(runs.Count, runs.Select(x => F(x, "Command")), runs.Select(x => F(x, "Source File")), "comandă");
            TimelineEvent[] cited = [.. GroupKeys.FirstAndLast(runs)];
            var (decoded, hitKw, labels, score, suspicious) = AssessPsCommand(text, psCfg);
            if (!suspicious) continue;
            var high = hitKw.Any(k => k.High) || score >= psCfg.HighScore;
            var mitre = decoded.Length > 0 ? "T1027" : hitKw.OrderByDescending(k => k.Weight).Select(k => k.Mitre).FirstOrDefault(m => m.Length > 0) ?? "T1059.001";
            var shown = Visible(Trunc(text, 300));
            var shownDecoded = Visible(Trunc(decoded, 300));
            var file = F(e, "Source File");
            var when = F(e, "Local Time") is { Length: > 0 } lt ? $"ora locală {lt}" + (F(e, "Command Time Source").StartsWith("Command start time", StringComparison.Ordinal) ? "" : " (ora de început a sesiunii)") : "ora nu se cunoaște";
            trCmds.Add((score, e.Time.Utc, Ref(e, $"Transcriere PowerShell {file}, rândul {F(e, "Line")}"), id => new Finding
            {
                FindingId = id, RuleId = "PS-TRANSCRIPT-SUSPICIOUS",
                Title = $"Comandă PowerShell suspectă într-o transcriere: {string.Join(", ", labels.Take(4))}",
                Severity = high ? Severity.High : Severity.Medium, Category = "Execution",
                Classification = Classification.Direct, Confidence = e.Confidence, MitreTechniqueId = mitre,
                FirstSeenUtc = e.Time.Utc, LastSeenUtc = runs[^1].Time.Utc, Host = e.Host, User = e.User,
                PlainWhat = $"în transcrierea unei sesiuni PowerShell apare o comandă care conține: {string.Join(", ", labels.Take(3))}" + (decoded.Length > 0 ? $"; comanda codificată face: {PlainPhrases.Cut(shownDecoded, 160)}" : "") + (runs.Count > 1 ? $" ({PlainPhrases.Times(runs.Count)})" : ""),
                Description = $"Ce s-a întâmplat: fișierul de transcriere {Visible(file)} conține o comandă executată în sesiune ({when}): {shown}." +
                              (shownDecoded.Length > 0 ? $" Comanda codificată, decodată: {shownDecoded}." : "") + repeated +
                              " De ce contează: aceste elemente apar în atacuri, dar și în scripturi de administrare. Ce verificați: contul din antet, scopul comenzii și rezultatul ei (ieșirea nu este păstrată de aplicație; se citește în fișierul brut).",
                ClassificationReason = $"Comanda este în fișierul de transcriere (Direct); potrivirea cu cuvinte-cheie ponderate (scor {score}) este o indicație, nu o dovadă de intenție. Transcrierea arată ce comandă s-a executat în sesiune (tastată în consolă sau primită de la un program, de exemplu prin -Command), nu cine a lansat-o.",
                SupportingEvidence = cited.Select(x => Ref(x, $"Transcriere PowerShell {F(x, "Source File")}, rândul {F(x, "Line")}")).ToList(),
                // review round 2: LogAnalyzer's own audit collector runs powershell.exe (AuditCollector.ps1); with transcription on, its session is transcribed too.
                // Labelled, never hidden or lowered: the script name in the launch line can be imitated.
                AlternativeExplanations = F(e, "Host Application").Contains("AuditCollector.ps1", StringComparison.OrdinalIgnoreCase)
                    ? ["Linia de lansare a sesiunii conține AuditCollector.ps1, scriptul de colectare al LogAnalyzer: poate fi chiar sesiunea instrumentului. Numele poate fi imitat; verificați calea scriptului față de folderul de instalare al aplicației.",
                       "Script de administrare sau de instalare rulat de un administrator."]
                    : ["Script de administrare sau de instalare rulat de un administrator."],
                RecommendedNextSteps = ["Citiți fișierul de transcriere brut (ieșirea comenzii) și verificați contul și scopul comenzii."],
            }));
        }
        var trOrdered = trCmds.OrderByDescending(x => x.Score).ThenBy(x => x.First).ToList();
        foreach (var (_, _, _, make) in trOrdered.Take(100)) f.Add(make(Id()));
        if (trCmds.Count > 100)
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PS-TRANSCRIPT-SUSPICIOUS", Title = $"Alte {trCmds.Count - 100} comenzi PowerShell suspecte din transcrieri nu au fost listate individual",
                Severity = Severity.Low, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Low, MitreTechniqueId = "T1059.001",
                PlainWhat = $"Mai multe comenzi PowerShell suspecte din transcrieri ({trCmds.Count - 100}, peste cele 100 afișate) nu au fost listate individual; ele se găsesc în cronologie",
                Description = "Raportul listează primele 100 de comenzi după scor; restul sunt în cronologie (evenimente PowerShellTranscript).",
                ClassificationReason = "Limită de afișare, nu o concluzie.",
                SupportingEvidence = trOrdered.Skip(100).Take(20).Select(x => x.FirstRef).ToList(),
            });

        // 7d. The same assessment (AssessPsCommand) on the lines of the PSReadLine history (ConsoleHost_history.txt): one finding per suspicious line, with the line quoted
        // (locator line=N). The file has no times, so the findings have none either. Direct: the text IS in the file; the keyword match itself is an indication.
        var rlCmds = new List<(int Score, EvidenceRef FirstRef, Func<string, Finding> Make)>();
        foreach (var same in events.Where(e => e.Source == "PsReadLineHistory" && e.EventId == "Command" && F(e, "RawLine").Length > 0)
                                   .GroupBy(e => (GroupKeys.Command(F(e, "RawLine")), e.User.ToLowerInvariant(), e.Host.ToLowerInvariant(), F(e, "Profile").ToLowerInvariant())))
        {
            var lines = same.ToList();
            var e = lines[0];
            var text = F(e, "RawLine");
            var repeated = Repeated(lines.Count, lines.Select(x => F(x, "RawLine")), [], "comandă");
            var (decoded, hitKw, labels, score, suspicious) = AssessPsCommand(text, psCfg);
            if (!suspicious) continue;
            var high = hitKw.Any(k => k.High) || score >= psCfg.HighScore;
            var mitre = decoded.Length > 0 ? "T1027" : hitKw.OrderByDescending(k => k.Weight).Select(k => k.Mitre).FirstOrDefault(m => m.Length > 0) ?? "T1059.001";
            var shown = Visible(Trunc(text, 300));
            var shownDecoded = Visible(Trunc(decoded, 300));
            var profileOf = F(e, "Profile");
            var rd = $"Istoric PowerShell PSReadLine, rândul {F(e, "Line")}";
            rlCmds.Add((score, Ref(e, rd), id => new Finding
            {
                FindingId = id, RuleId = "PS-HISTORY-SUSPICIOUS",
                Title = $"Comandă PowerShell suspectă în istoricul PSReadLine: {string.Join(", ", labels.Take(4))}",
                Severity = high ? Severity.High : Severity.Medium, Category = "Execution",
                Classification = Classification.Direct, Confidence = e.Confidence, MitreTechniqueId = mitre,
                Host = e.Host, User = e.User,
                PlainWhat = $"în istoricul PSReadLine al unui profil apare o comandă care conține: {string.Join(", ", labels.Take(3))}" + (decoded.Length > 0 ? $"; comanda codificată face: {PlainPhrases.Cut(shownDecoded, 160)}" : "") + (lines.Count > 1 ? $" ({PlainPhrases.Times(lines.Count)})" : ""),
                Description = $"Ce s-a întâmplat: fișierul istoric PSReadLine (profil {Visible(profileOf)}) conține, la rândul {F(e, "Line")}, comanda: {shown}." +
                              (shownDecoded.Length > 0 ? $" Comanda codificată, decodată: {shownDecoded}." : "") + repeated +
                              " De ce contează: aceste elemente apar în atacuri, dar și în scripturi de administrare. Ce verificați: contul profilului, scopul comenzii și ce s-a întâmplat după ea (fișierul nu are ore și nu păstrează rezultatul).",
                ClassificationReason = $"Comanda este în fișierul de istoric (Direct); potrivirea cu cuvinte-cheie ponderate (scor {score}) este o indicație, nu o dovadă de intenție. Fișierul arată că textul a fost tastat într-o consolă cu PSReadLine sub profilul respectiv; nu are ore și poate fi modificat sau șters de cine are acces la profil.",
                SupportingEvidence = GroupKeys.FirstAndLast(lines).Select(x => Ref(x, $"Istoric PowerShell PSReadLine, rândul {F(x, "Line")}")).ToList(),
                AlternativeExplanations = ["Comandă de administrare sau de instalare tastată de utilizatorul profilului."],
                RecommendedNextSteps = ["Deschideți rândul în copia fișierului din caz și corelați-l cu jurnalele PowerShell/Operational și cu Prefetch."],
            }));
        }
        var rlOrdered = rlCmds.OrderByDescending(x => x.Score).ToList();
        foreach (var (_, _, make) in rlOrdered.Take(100)) f.Add(make(Id()));
        if (rlCmds.Count > 100)
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "PS-HISTORY-SUSPICIOUS", Title = $"Alte {rlCmds.Count - 100} comenzi PowerShell suspecte din istoricul PSReadLine nu au fost listate individual",
                Severity = Severity.Low, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Low, MitreTechniqueId = "T1059.001",
                PlainWhat = $"Mai multe comenzi suspecte din istoricul PSReadLine ({rlCmds.Count - 100}, peste cele 100 afișate) nu au fost listate individual; ele se găsesc în cronologie",
                Description = "Raportul listează primele 100 de comenzi după scor; restul sunt în cronologie (evenimente PsReadLineHistory).",
                ClassificationReason = "Limită de afișare, nu o concluzie.",
                SupportingEvidence = rlOrdered.Skip(100).Take(20).Select(x => x.FirstRef).ToList(),
            });

        // 7e. The hosts file: entries that redirect or block the names of updates and security, or map a name to a network address.
        f.AddRange(HostsFileRules.Run(events, Id));

        // 7b. WP11 Tier 1: SMB shares, account lifecycle, remote administration, security agents, snapshot deletion, DNS, remote-access tools.
        f.AddRange(Wp11Rules.Run(events, f.ToList(), Id, profile));

        f = stations.Place(f, events);
        // one finding for the case: a computer that was renamed cleared its log under two names, and the sentence with the names tells which (LogClearAssessment.NamesSentence)
        if (clears.Count > 0)
        {
            // System 1074 / 6006 / 6005 pair a Security 1100 with an ordinary shutdown or restart (owner decision 27).
            var systemEvents = events.Where(e => e.Time.Utc is not null && e.EventId is "1074" or "6006" or "6005" && e.Source.Equals("EventLog:System", StringComparison.OrdinalIgnoreCase))
                                     .Select(e => new SystemLifecycleEvent(e.Time.Utc!.Value, "System", int.Parse(e.EventId))).ToList();
            var names = LogClearAssessment.NamesSentence(clears.Where(e => e.EventId is "1102" or "104").ToList(), events);
            f.Add(BuildLogTamper(logTamperId, clears, f, maintenancePolicy, systemEvents, (e, k) => F(e, k), names));
        }

        // 8. Executions from user-writable locations: individual findings only when another signal touches them.
        f = stations.Place(f, events);
        static DateTimeOffset? T(Finding x) => x.FirstSeenUtc ?? x.LastSeenUtc;
        var strong = f.Where(x => x.Severity >= Severity.High && T(x) is not null).ToList();
        var correlated = new HashSet<Finding>();
        // The artifact behind each entry: Prefetch and BAM record a run, Amcache only that the program was present.
        static string ExecSource(Finding x) => x.SupportingEvidence.FirstOrDefault()?.Description is { Length: > 0 } d ? d : "?";
        static bool Ran(Finding x) => x.SemanticType == SemanticType.Execution;
        List<Finding> Touching(Finding x)
        {
            var dir = WinPath.GetDirectoryName(Normalize(x.File)) ?? "";
            return strong.Where(s => !stations.Apart(s.Host, x.Host) && (
                // A shared folder links two findings only when they are also close in time: %TEMP% holds unrelated files for months.
                (s.File.Length > 0 && dir.Length > 3 && Normalize(s.File).StartsWith(dir, StringComparison.OrdinalIgnoreCase)
                 && T(s) is { } sf && T(x) is { } xf && (sf - xf).Duration() <= SharedFolderCorrelationWindow) ||
                (s.Process.Length > 0 && s.Process.Equals(x.Process, StringComparison.OrdinalIgnoreCase)) ||
                (s.RuleId is "DEF-DETECTION" or "EXEC-SCRIPT-VIA-LOLBIN" or "NET-LOLBIN-TRAFFIC" or "PERSIST-SERVICE-USERPATH" or "PERSIST-TASK" &&
                 T(s) is { } st && T(x) is { } xt && (st - xt).Duration() <= TimeSpan.FromMinutes(10)))).ToList();
        }
        var startsOf = events.Where(e => e.Time.Utc is not null && (Ev(e, "Security", 4688) || e.EventId == "1" && e.Provider.Contains("Sysmon", StringComparison.OrdinalIgnoreCase)))
                             .ToLookup(e => Normalize(e.Path), StringComparer.OrdinalIgnoreCase);
        var runsBeside = new Dictionary<string, RunBesideFindings.Run>(StringComparer.Ordinal);
        foreach (var program in userPathExec)
        {
            var (x, touching) = (earlierRuns.GetValueOrDefault(program) ?? []).Prepend(program).Select(run => (run, Touching(run))).FirstOrDefault(p => p.Item2.Count > 0);
            if (touching is null) continue;
            // the program may not name its computer while its partners are of several: only those of one can be its own, the nearest in time
            if (stations.Several && touching.Where(s => s.Host.Length > 0).OrderBy(s => T(s) is { } st && T(x) is { } xt ? (st - xt).Duration() : TimeSpan.MaxValue).FirstOrDefault() is { } nearest)
                touching = touching.Where(s => !stations.Apart(s.Host, nearest.Host)).ToList();
            // where a record of the start is looked for: from the run to the findings beside it
            var span = touching.Select(s => (s.FirstSeenUtc ?? s.LastSeenUtc, s.LastSeenUtc ?? s.FirstSeenUtc)).Append((T(x), x.LastSeenUtc ?? T(x)))
                               .SelectMany(p => new[] { p.Item1, p.Item2 }).Where(t => t is not null).Select(t => t!.Value).ToList();
            var src = ExecSource(x);
            // The record of the start names the account and the parent: without it the report asked for what the case already holds (tester T5, point 7). Only one of the same station and from
            // inside the window: a start of another day takes the finding out of its own window („contrazisă”), one of another station gives the program a user it never had (review R16B, 1).
            var started = span.Count == 0 ? [] : startsOf[Normalize(x.File)].Where(e => stations.Same(e.Host, x.Host) && e.Time.Utc >= span.Min() - SameRunTolerance && e.Time.Utc <= span.Max() + SameRunTolerance)
                .OrderBy(e => (e.Time.Utc!.Value - (T(x) ?? span.Min())).Duration()).ToList();
            var accounts = started.Select(e => e.User).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            started = [.. started.OrderBy(e => e.User.Length == 0).Take(2)];
            // The time of this finding is that of the run, and its evidence is that of the run: the findings beside it have a number, a time and evidence of their own (tester P3-2:
            // „a rulat între orele 10:44 și 10:46” for a program that ran once, at 10:44).
            var own = new[] { T(x), x.LastSeenUtc }.Concat(started.Select(e => e.Time.Utc)).OfType<DateTimeOffset>().ToList();
            var parent = started.Select(e => (Event: e, Name: PlainPhrases.Leaf(F(e, "ParentProcessName").Length > 0 ? F(e, "ParentProcessName") : F(e, "ParentImage")))).FirstOrDefault(p => p.Name.Length > 0);
            var id = Id();
            runsBeside[id] = new(Ran(x), ranOnce.Contains(x) && started.Count < 2, src);
            f.Add(new Finding
            {
                FindingId = id, RuleId = RunBesideFindings.Rule,
                User = x.User.Length > 0 ? x.User : accounts is [var one] ? one : "",
                Title = Ran(x) ? $"Program rulat dintr-o locație în care conturi fără drepturi de administrator pot scrie, legat de alte constatări: {x.Process}"
                               : $"Program prezent ({src}) în locație în care conturi fără drepturi de administrator pot scrie, legat de alte constatări: {x.Process}",
                Severity = Severity.High, Category = "Execution", Classification = Classification.Correlated, Confidence = Confidence.Medium,
                FirstSeenUtc = own.Count > 0 ? own.Min() : null, LastSeenUtc = own.Count > 0 ? own.Max() : x.LastSeenUtc, File = x.File, Process = x.Process,
                Description = x.Description,   // the sentence and the names of the findings beside it are written by RunBesideFindings.Tell, when one object is one finding
                // the start record is a second source; without it the finding says what its one source shows: that the program ran, or that it was there
                SemanticType = started.Count > 0 ? SemanticType.Correlation : x.SemanticType,
                // in the order of time: the first record is that of the beginning, which is the one a chain of incidents cites
                SupportingEvidence = started.Select(e => (At: e.Time.Utc, Refs: (IEnumerable<EvidenceRef>)[Ref(e, "pornire de proces")])).Append((At: T(x), Refs: x.SupportingEvidence))
                    .OrderBy(p => p.At ?? DateTimeOffset.MaxValue).SelectMany(p => p.Refs).ToList(),
                RelatedFindingIds = touching.Select(s => s.FindingId).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToList(),
                // the parent is in the record of the start: the reader is told who it is, not to look for it (tester P3-12)
                RecommendedNextSteps = parent.Event is null ? [] : [RunBesideFindings.ParentStep(parent.Name, parent.Event)],
                AlternativeExplanations = x.AlternativeExplanations,
            });
            correlated.Add(program);
        }
        var rest = userPathExec.Where(x => !correlated.Contains(x)).ToList();
        if (rest.Count > 0)
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "EXEC-USERPATH",
                SemanticType = rest.All(Ran) ? SemanticType.Execution : SemanticType.Presence,
                Title = rest.Count == 1 ? (Ran(rest[0]) ? "Un program a rulat dintr-o locație în care conturi fără drepturi de administrator pot scrie (fără alte semnale)"
                                                        : "Un program este prezent într-o locație în care conturi fără drepturi de administrator pot scrie, fără dovadă de execuție (fără alte semnale)")
                      : rest.All(Ran) ? $"{LogAnalyzer.Dfir.Language.RoText.Count(rest.Count, "program", "programe")} au rulat din locații în care conturi fără drepturi de administrator pot scrie (fără alte semnale)"
                      : rest.Any(Ran) ? $"{LogAnalyzer.Dfir.Language.RoText.Count(rest.Count, "program", "programe")} au rulat sau sunt doar prezente în locații în care conturi fără drepturi de administrator pot scrie (fără alte semnale)"
                      : $"{LogAnalyzer.Dfir.Language.RoText.Count(rest.Count, "program", "programe")} prezente în locații în care conturi fără drepturi de administrator pot scrie, fără dovadă de execuție (fără alte semnale)",
                Severity = Severity.Info, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Low,
                FirstSeenUtc = rest.Min(T), LastSeenUtc = rest.Max(T),
                PlainWhat = (rest.Count == 1 ? "A fost găsit un program " : $"Au fost găsite {LogAnalyzer.Dfir.Language.RoText.Count(rest.Count, "program", "programe")} ") +
                            (rest.Count == 1 ? (Ran(rest[0]) ? "care a rulat" : "care este doar prezent, fără dovadă că a rulat,")
                                : rest.All(Ran) ? "care au rulat" : rest.Any(Ran) ? "care au rulat sau sunt doar prezente" : "doar prezente, fără dovadă că au rulat,") +
                            " în foldere în care se poate scrie fără drepturi de administrator, fără alte semne grave; asta se întâmplă adesea cu instalatoare și aplicații instalate pentru un singur utilizator",
                Description = string.Join("; ", rest.GroupBy(x => x.Process, StringComparer.OrdinalIgnoreCase).Select(g => (Last: g.OrderByDescending(T).First(), N: g.Count())).OrderByDescending(g => T(g.Last)).Take(60)
                    .Select(g => $"{g.Last.Process} ({LogAnalyzer.Dfir.Language.CaseClock.At(T(g.Last))}{(Ran(g.Last) ? "" : $", doar prezent ({ExecSource(g.Last)})")}{(g.N > 1 ? $", {g.N} apariții" : "")})")),
                ClassificationReason = string.Join("; ", new[]
                {
                    rest.Count(Ran) is var ran and > 0 ? $"execuție dovedită pentru {ran} ({string.Join("/", rest.Where(Ran).Select(ExecSource).Distinct())})" : "",
                    rest.Count(x => !Ran(x)) is var only and > 0 ? $"doar prezență, fără dovadă de execuție, pentru {only} ({string.Join("/", rest.Where(x => !Ran(x)).Select(ExecSource).Distinct())})" : "",
                }.Where(s => s.Length > 0)) is var basis && basis.Length > 0
                    ? char.ToUpperInvariant(basis[0]) + basis[1..] + "; în sine frecvente pentru instalatoare și aplicații per utilizator."
                    : "În sine frecvente pentru instalatoare și aplicații per utilizator.",
                SupportingEvidence = rest.SelectMany(x => x.SupportingEvidence).Take(60).ToList(),
            });

        // Initial access: a browser download followed, within 6 hours, by a program run from the same folder (or below it).
        var execs = events.Where(e => (e.Source is "Prefetch" or "BAM" or "UserAssist" || LogAnalyzer.Dfir.FileSystem.PcaLaunchParser.IsStart(e)) && e.Time.Utc is not null).Select(e =>
        {
            var path = e.Source == "Prefetch"
                ? Wp14Rules.PrefetchProgram(e) ?? e.Path
                : e.Path;
            return (Event: e, Path: Normalize(path));
        }).Where(x => x.Path.Length > 0).ToList();
        // a download that was not finished left no file to run
        foreach (var d in events.Where(e => e.Source == "BrowserDownload" && e.Path.Length > 0 && e.Time.Utc is not null && Wp14Rules.Unfinished(e).Length == 0))
        {
            var dir = Normalize(WinPath.GetDirectoryName(d.Path) ?? "");
            if (dir.Length < 4) continue;
            var start = d.Time.Utc!.Value;
            var hits = execs.Where(x => x.Path.StartsWith(dir + "\\", StringComparison.Ordinal) && x.Event.Time.Utc >= start && x.Event.Time.Utc <= start.AddHours(6) && !stations.Apart(x.Event.Host, d.Host))
                            .OrderBy(x => x.Event.Time.Utc).ToList();
            if (hits.Count == 0) continue;
            // the window ends at the last cited program: with the first one it left the others outside, and the finding was „contrazisă” (review R16B, 2)
            var cited = hits.Take(3).ToList();
            int others = hits.Select(h => h.Path).Distinct().Count() - 1;   // one program seen by two sources, or started twice, is one
            // A distinctive number from the downloaded file's name (5+ digits) found in the program's path ties them closely.
            var tokens = System.Text.RegularExpressions.Regex.Matches(WinPath.GetFileNameWithoutExtension(d.Path), @"\d{5,}").Select(m => m.Value).ToList();
            bool tied = hits.Any(h => tokens.Any(t => h.Path.Contains(t, StringComparison.Ordinal)));
            var first = hits[0].Event;
            f.Add(new Finding
            {
                FindingId = Id(), RuleId = "DOWNLOAD-THEN-EXEC",
                Title = $"Descărcare urmată de rularea unui program din același folder: {WinPath.GetFileName(d.Path)} → {first.Process}",
                Severity = tied ? Severity.High : Severity.Medium, Category = "InitialAccess", Classification = Classification.Correlated,
                Confidence = tied ? Confidence.High : Confidence.Medium, MitreTechniqueId = "T1204.002",
                FirstSeenUtc = start, LastSeenUtc = cited[^1].Event.Time.Utc, File = d.Path, Process = first.Process, Domain = d.Dns,
                PlainWhat = $"S-a descărcat din browser fișierul {PlainPhrases.Q(WinPath.GetFileName(d.Path))}" + (d.Dns.Length > 0 ? $" (de pe {d.Dns})" : "") +
                            $", iar după {PlainPhrases.Duration(first.Time.Utc!.Value - start)} a pornit, din același folder, programul {PlainPhrases.Q(first.Process)}" +
                            (others > 0 ? $" (și încă {LogAnalyzer.Dfir.Language.RoText.CountMasc(others, "program", "programe")})" : "") +
                            (tied ? "; numele lor conțin același număr" : ""),
                Description = $"{d.Path} descărcat la {LogAnalyzer.Dfir.Language.CaseClock.At(start)} din {F(d, "TabUrl")} (lanț: {Trunc(F(d, "UrlChain"), 200)}); " +
                              $"apoi {string.Join(", ", hits.Take(5).Select(h => $"{h.Event.Process} ({h.Event.Source}, {LogAnalyzer.Dfir.Language.CaseClock.At(h.Event.Time.Utc)})"))}.",
                ClassificationReason = tied
                    ? "Programul rulează din folderul descărcării, în următoarele 6 ore, iar calea lui conține numărul din numele fișierului descărcat."
                    : "Programul rulează din folderul descărcării, în următoarele 6 ore.",
                SupportingEvidence = [Ref(d, "descărcare"), .. cited.Select(h => Ref(h.Event, h.Event.Source))],
                AlternativeExplanations = ["Utilizatorul a rulat alt program din folderul Downloads, fără legătură cu descărcarea."],
                MissingEvidence = ["Zone.Identifier (Mark-of-the-Web) al fișierului extras; jurnalul de extragere al arhivei."],
            });
        }

        // one service / task seen by an event and by a stored definition is one fact, so the chain tells it once (the pipeline runs this again after the live snapshot)
        f = RunBesideFindings.Tell(SameObjectMerge.Merge(stations.Place(f, events), events).Findings, runsBeside, events);
        if (f.Where(RemoteSessionLimit.IsCommandOrTask).ToList() is { Count: > 0 } given && RemoteSessionLimit.Of(events) is { Count: > 0 } remote)
            foreach (var x in given) RemoteSessionLimit.Say(x, remote);

        // 9. Incident chain: serious findings close in time are presented as one ordered story (built again by the pipeline once the media rules have spoken, see Relink).
        f.AddRange(Chains(f.Where(x => x.Severity >= Severity.High), [], Id));

        return f.OrderByDescending(x => x.Severity).ThenBy(x => x.FirstSeenUtc ?? x.LastSeenUtc).ToList();
    }

    /// <summary>
    /// The incident chains: serious findings of at least three rules, each at most three hours after the one before. A <paramref name="media"/> finding (a program started from a stick,
    /// a command that copies onto one) of a lower severity takes its place in a chain that exists without it, and never makes one by itself.
    /// </summary>
    private static List<Finding> Chains(IEnumerable<Finding> serious, IReadOnlyList<Finding> media, Func<string> id)
    {
        static DateTimeOffset? At(Finding x) => x.FirstSeenUtc ?? x.LastSeenUtc;
        var gap = TimeSpan.FromHours(3);
        var chains = new List<List<Finding>>();
        foreach (var x in serious.Where(x => At(x) is not null && x.RuleId != "DEF-TAMPER").OrderBy(At))
        {
            if (chains.Count == 0 || At(x) - At(chains[^1][^1]) > gap) chains.Add([]);
            chains[^1].Add(x);
        }
        var o = new List<Finding>();
        foreach (var steps in chains.Where(k => k.Select(c => c.RuleId).Distinct().Count() >= 3))
        {
            var cluster = steps.Concat(media.Where(m => At(m) is { } t && !steps.Contains(m) && t >= At(steps[0]) - gap && t <= At(steps[^1]) + gap)).OrderBy(At).ToList();
            o.Add(new Finding
            {
                FindingId = id(), RuleId = "INCIDENT-CHAIN",
                Title = $"Lanț de incident {LogAnalyzer.Dfir.Language.CaseClock.Span(At(cluster[0]), At(cluster[^1]))} ({LogAnalyzer.Dfir.Language.RoText.Count(cluster.Count, "constatare", "constatări")} legate)",
                Severity = cluster.Any(c => c.RuleId == "DEF-DETECTION") && cluster.Any(c => c.RuleId is "EXEC-SCRIPT-VIA-LOLBIN" or "NET-LOLBIN-TRAFFIC" or "PERSIST-TASK" or "LOG-TAMPER")
                    ? Severity.Critical : Severity.High,
                Category = "Incident", Classification = Classification.Correlated, Confidence = Confidence.Medium,
                FirstSeenUtc = At(cluster[0]), LastSeenUtc = At(cluster[^1]),
                PlainWhat = ChainStory(cluster),
                Description = ChainSteps(cluster),
                ClassificationReason = "Constatări din surse diferite (Prefetch, SRUM, Defender, jurnale) concentrate în aceeași fereastră de timp.",
                // a step that goes on after the chain (the same detection for weeks) gives only the record of its beginning: the others are outside the window of the chain, which made it „contrazisă”
                SupportingEvidence = cluster.SelectMany(c => c.SupportingEvidence.Take(c.LastSeenUtc <= At(cluster[^1]) ? 3 : 1)).ToList(),
                RelatedFindingIds = cluster.Select(c => c.FindingId).ToList(),
                AlternativeExplanations = ["Coincidență temporală a unor activități fără legătură; verificați fiecare pas."],
                RecommendedNextSteps = ["Reconstituiți fiecare pas din probele indicate.", "Stabiliți ce date au părăsit stația în intervalul acestor evenimente."],
            });
        }
        return o;
    }

    /// <summary>The rules outside this class whose findings are steps of an incident: what was started from a stick and what was sent to one.</summary>
    private static bool IsMediaStep(Finding f) => f.RuleId == Wp14Rules.CopyOutRule && f.Severity >= Severity.Low || f.RuleId == "EXEC-FROM-REMOVABLE" && f.SemanticType == SemanticType.Execution;

    /// <summary>
    /// The chains told again over the final list of findings (after the media rules and the merges): the chain of <see cref="Run"/> is built before the rules for removable media have run,
    /// so it began with the child of the program that was started from the stick. The identifiers of the old chains are used again; every other finding stays as it is.
    /// </summary>
    public static List<Finding> Relink(IReadOnlyList<Finding> found, Func<string> nextId)
    {
        var old = found.Where(x => x.RuleId == "INCIDENT-CHAIN").ToList();
        var oldSteps = old.SelectMany(x => x.RelatedFindingIds).ToHashSet(StringComparer.Ordinal);
        bool Own(Finding x) => oldSteps.Contains(x.FindingId) || RuleContracts.For(x.RuleId)?.Producer is { } p && (p.EndsWith(".Correlation", StringComparison.Ordinal) || p.EndsWith(".Wp11Rules", StringComparison.Ordinal));
        var ids = new Queue<string>(old.Select(x => x.FindingId));
        var rest = found.Where(x => x.RuleId != "INCIDENT-CHAIN").ToList();
        var media = rest.Where(IsMediaStep).ToList();
        var chains = Chains(rest.Where(x => x.Severity >= Severity.High && (Own(x) || IsMediaStep(x))), media, () => ids.Count > 0 ? ids.Dequeue() : nextId());
        int at = old.Count > 0 ? found.TakeWhile(x => x.RuleId != "INCIDENT-CHAIN").Count() : 0;
        rest.InsertRange(at, chains);
        RemoteSessionLimit.Number(rest);
        return rest;
    }

    /// <summary>
    /// LOG-TAMPER. Clears (Security 1102 / System 104) are scored by <see cref="LogClearAssessment"/>: planned maintenance is Info,
    /// an unexplained clear without a procedure profile is Medium, an unexpected or corroborated one is High, never Critical.
    /// Service stop (1100) and audit-policy change (4719) follow the same lifecycle (owner decision 27): a stop during a shutdown/restart
    /// or a Group Policy audit change is Info, a removal of success/failure auditing that is not routine is High.
    /// </summary>
    private static Finding BuildLogTamper(string id, List<TimelineEvent> clears, List<Finding> found, LogMaintenancePolicy? policy, IReadOnlyList<SystemLifecycleEvent> systemEvents, Func<TimelineEvent, string, string> F, string names)
    {
        var logClears = clears.Where(e => e.EventId is "1102" or "104").Where(e => e.Time.Utc is not null).OrderBy(e => e.Time.Utc).ToList();
        var others = found.Where(x => x.Severity >= Severity.High && (x.FirstSeenUtc ?? x.LastSeenUtc) is not null).Select(x => (x.FirstSeenUtc ?? x.LastSeenUtc)!.Value).ToList();
        var assessed = LogClearAssessment.Assess(
            logClears.Select(e => new LogClearEvent(e.EventId == "1102" ? "Security" : F(e, "Channel") is { Length: > 0 } ch ? ch : "System",
                e.Time.Utc!.Value, F(e, "SubjectUserName"), F(e, "SubjectDomainName"))).ToList(), policy, others).ToList();
        foreach (var e in clears.Where(e => e.EventId == "1100" && e.Time.Utc is not null).OrderBy(e => e.Time.Utc))
            assessed.Add(LogClearAssessment.AssessServiceStop(new ServiceStopEvent(e.Time.Utc!.Value, F(e, "SubjectUserName"), F(e, "SubjectDomainName")), policy, systemEvents));
        foreach (var e in clears.Where(e => e.EventId == "4719" && e.Time.Utc is not null).OrderBy(e => e.Time.Utc))
            assessed.Add(LogClearAssessment.AssessAuditPolicyChange(new AuditPolicyChangeEvent(e.Time.Utc!.Value, F(e, "SubjectUserName"), F(e, "SubjectDomainName"), F(e, "SubjectUserSid"), F(e, "AuditPolicyChanges")), policy));
        var severity = assessed.Count > 0 ? LogClearAssessment.Overall(assessed) : Severity.Medium;
        var lines = clears.OrderBy(e => e.Time.Utc).Take(15).Select(e =>
            $"{LogAnalyzer.Dfir.Language.CaseClock.At(e.Time.Utc)} {e.Source[9..]} {e.EventId} {(e.EventId == "1102" ? "de " + F(e, "SubjectUserName") : F(e, "Channel"))}".TrimEnd()).ToList();     // 1100 and 4719 name no channel
        var verdict = assessed.Select(a => a.Reason).Distinct().ToList();
        List<string> SubjectsOf(IEnumerable<TimelineEvent> evs) => evs.Where(e => !PlainPhrases.IsStationAccount(F(e, "SubjectUserName"), e.Host, F(e, "SubjectUserSid")))
            .Select(e => PlainPhrases.ShortAccount(F(e, "SubjectUserName"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var subjects = SubjectsOf(clears);
        // Only Security 1100 records, each next to a System 1074/6006/6005: the logging service stopped because Windows shut down.
        // Nothing was cleared, so the finding must not say so (no "logs cleared" title, no T1070.001, no "activity before the clear").
        var stops = clears.Where(e => e.EventId == "1100").ToList();
        if (stops.Count == clears.Count && stops.All(e => e.Time.Utc is { } t && LogClearAssessment.ShutdownPair(t, systemEvents) is not null))
            return new Finding
            {
                FindingId = id, RuleId = "LOG-TAMPER", Title = "Serviciul de jurnalizare s-a oprit la oprirea sistemului (normal)",
                Severity = Severity.Info, Category = "Defense Evasion",
                Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "",
                FirstSeenUtc = clears.Min(e => e.Time.Utc), LastSeenUtc = clears.Max(e => e.Time.Utc),
                PlainWhat = "Windows a oprit serviciul care ține jurnalele odată cu oprirea calculatorului (normal; nu s-a șters nimic)",
                Description = string.Join("; ", lines) + (verdict.Count > 0 ? ". Evaluare: " + string.Join(" ", verdict.Take(5)) : "") +
                              ". Niciun jurnal nu a fost golit (nu există Security 1102 / System 104).",
                ClassificationReason = "Doar Security 1100, fiecare lângă o oprire/repornire a sistemului (System 1074/6006/6005 în ±10 min): Windows oprește serviciul de jurnalizare la fiecare oprire.",
                SupportingEvidence = clears.Take(30).Select(e => new EvidenceRef(e.EvidenceId, e.Locator, $"{e.Source} {e.EventId}")).ToList(),
                MissingEvidence = ["Nimic din jurnal nu lipsește din cauza acestei opriri: jurnalizarea reia la pornirea următoare."],
                RecommendedNextSteps = ["Nicio acțiune, dacă opririle corespund unor reporniri cunoscute ale stației."],
                AlternativeExplanations = [],
            };
        return new Finding
        {
            FindingId = id, RuleId = "LOG-TAMPER", Title = "Jurnale șterse, serviciul de jurnalizare oprit sau politica de audit modificată",
            Severity = severity, Category = "Defense Evasion",
            Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "T1070.001",
            FirstSeenUtc = clears.Min(e => e.Time.Utc), LastSeenUtc = clears.Max(e => e.Time.Utc),
            User = subjects.Count == 1 ? subjects[0] : "",
            PlainWhat = LogTamperPlain(clears, logClears.Select(e => e.EventId == "1102" ? "Security" : F(e, "Channel") is { Length: > 0 } ch ? ch : "System").ToList(), SubjectsOf)
                        + (names.Length > 0 ? "." + names.TrimEnd('.') : ""),
            Description = string.Join("; ", lines) + (verdict.Count > 0 ? ". Evaluare: " + string.Join(" ", verdict.Take(5)) : "") + (names.Length > 0 ? (verdict.Count > 0 ? "" : ".") + names : ""),
            ClassificationReason = "Evenimente 1102/104/1100/4719 înregistrate de Windows. Severitatea ține de ciclul de viață al golirii (planificată / neașteptată / neevaluată) și de factori de corelare, nu de ora din zi.",
            SupportingEvidence = clears.Take(30).Select(e => new EvidenceRef(e.EvidenceId, e.Locator, $"{e.Source} {e.EventId}")).ToList(),
            MissingEvidence = ["Activitatea anterioară ștergerii nu mai este în jurnal; surse alternative: SRUM, Prefetch, Amcache, copii VSS."],
            AlternativeExplanations = ["Mentenanță planificată (rotirea jurnalelor, curățare după instalare) făcută de un administrator."],
        };
    }

    /// <summary>A byte count for a sentence: „4,5 MB”, „120 KB”.</summary>
    private static string BytesText(long b) => b >= 1_000_000
        ? (b / 1_000_000.0).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ro-RO")) + " MB"
        : (b / 1000.0).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("ro-RO")) + " KB";

    /// <summary>INCIDENT-CHAIN in plain words: the steps in the order they happened, each told the way its own finding tells it (at most 8).</summary>
    internal static string ChainStory(List<Finding> steps)
    {
        string One(Finding x)
        {
            // what stands beside a run is itself a step of the chain
            var what = x.PlainWhat.Length > 0 ? RunBesideFindings.RunOnly(x) : LogAnalyzer.Dfir.Language.PlainStory.Fallback(x);
            // the same Who() rendering as the finding's own sentence (the users register is not available here: accounts are named)
            return what.Length > 0 && char.IsUpper(what[0]) ? LogAnalyzer.Dfir.Language.PlainStory.LowerFirst(what) : LogAnalyzer.Dfir.Language.PlainStory.Subject(what, x.User, null, x.Host) is { Length: > 0 } who ? $"{who} {what}" : what;
        }
        var hosts = steps.Select(x => x.Host).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var shown = steps.Take(8).Select(x => One(x) + (hosts.Count > 1 && x.Host.Length > 0 ? $" (pe {x.Host})" : "")).ToList();
        var where = hosts.Count > 1 ? $"pe calculatoarele {PlainPhrases.List(hosts, 5)}" : hosts.Count == 1 && steps.All(x => x.Host.Length > 0) ? $"pe calculatorul {hosts[0]}" : "pe calculator";
        var words = new[] { "întâi", "apoi", "apoi", "apoi", "apoi", "apoi", "apoi", "la sfârșit" };
        var told = shown.Select((t, i) => (i == shown.Count - 1 && shown.Count > 1 && steps.Count <= 8 ? "la sfârșit" : words[Math.Min(i, 6)]) + " " + t);
        return $"Mai multe lucruri grave s-au petrecut unul după altul {where}: " + string.Join("; ", told) + (steps.Count > 8 ? $"; și încă {steps.Count - 8} pași" : "");
    }

    /// <summary>The chain's steps, "[time on the case's clock] title", separated by " → " (the PDF splits on it); the same title in consecutive steps is one step with the count.</summary>
    internal static string ChainSteps(IReadOnlyList<Finding> steps)
    {
        var told = new List<(string Title, DateTimeOffset? First, DateTimeOffset? Last, int Count)>();
        foreach (var s in steps)
        {
            var at = s.FirstSeenUtc ?? s.LastSeenUtc;
            if (told.Count > 0 && told[^1].Title == s.Title) told[^1] = (s.Title, told[^1].First, at, told[^1].Count + 1);
            else told.Add((s.Title, at, at, 1));
        }
        return string.Join(" → ", told.Select(t => $"[{LogAnalyzer.Dfir.Language.CaseClock.At(t.First)}] {t.Title}" + (t.Count > 1 ? $" ({LogAnalyzer.Dfir.Language.RoText.Times(t.Count)}, ultima la {LogAnalyzer.Dfir.Language.CaseClock.At(t.Last)})" : "")));
    }

    /// <summary>What a cleared log is, in a few words.</summary>
    internal static string PlainLogName(string channel) => channel.ToLowerInvariant() switch
    {
        "security" => "„Security” (jurnalul de securitate: lista cu cine a intrat pe calculator)",
        "system" => "„System” (jurnalul sistemului: lista cu pornirile și erorile calculatorului)",
        "windows powershell" or "microsoft-windows-powershell/operational" => "„Windows PowerShell” (lista cu ce s-a făcut pe calculator în PowerShell)",
        "application" => "„Application” (jurnalul programelor instalate)",
        _ => $"„{channel}” (un jurnal al Windows)",
    };

    /// <summary>
    /// LOG-TAMPER in plain words: which logs were deleted, whether the logging service was stopped, whether the rules for what Windows notes were changed.
    /// Each part is told with ITS OWN accounts: when all parts have the same single account the sentence needs a subject (the person from the register is
    /// added by <see cref="LogAnalyzer.Dfir.Language.PlainStory.Tell"/>); otherwise each part names its accounts or is a subject-less clause.
    /// </summary>
    private static string LogTamperPlain(List<TimelineEvent> clears, List<string> clearedChannels, Func<IEnumerable<TimelineEvent>, List<string>> subjectsOf)
    {
        var names = clearedChannels.Distinct(StringComparer.OrdinalIgnoreCase).Select(PlainLogName).ToList();
        var clearEvents = clears.Where(e => e.EventId is "1102" or "104").ToList();
        var stopEvents = clears.Where(e => e.EventId == "1100").ToList();
        var policyEvents = clears.Where(e => e.EventId == "4719").ToList();
        var parts = new List<(List<string> Who, string Active, string Passive)>();
        if (names.Count > 0)
            parts.Add((subjectsOf(clearEvents), (names.Count == 1 ? "șters jurnalul " : "șters jurnalele ") + PlainPhrases.List(names, 4),
                (names.Count == 1 ? "a fost șters jurnalul " : "au fost șterse jurnalele ") + PlainPhrases.List(names, 4)));
        if (stopEvents.Count > 0) parts.Add((subjectsOf(stopEvents), "oprit serviciul care ține jurnalele", "a fost oprit serviciul care ține jurnalele"));
        if (policyEvents.Count > 0)
            parts.Add((subjectsOf(policyEvents), "schimbat regulile după care Windows notează ce se întâmplă pe calculator", "au fost schimbate regulile după care Windows notează ce se întâmplă pe calculator"));
        if (parts.Count == 0) return "a umblat la jurnalele calculatorului";
        var allSubjects = parts.SelectMany(p => p.Who).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // no person among the subjects (Windows itself, or none recorded): the passive clauses, never „cineva (probele nu arată contul)” when the events name Windows (round-2 review)
        if (allSubjects.Count == 0) { var passive = string.Join("; ", parts.Select(p => p.Passive)); return char.ToUpperInvariant(passive[0]) + passive[1..]; }
        bool sameForAll = allSubjects.Count == 1 && parts.All(p => p.Who.Count == 1);
        if (sameForAll) return string.Join(" și ", parts.Select(p => "a " + p.Active));
        // different or unknown accounts: never one account credited with another's part
        string Accounts(List<string> who) => (who.Count == 1 ? "contul " : "conturile ") + PlainPhrases.List(who.Select(PlainPhrases.Q).ToList(), 4, ("cont", "conturi"));
        var told = parts.Select(p => p.Who.Count == 0
            ? p.Passive
            : $"{Accounts(p.Who)} {(p.Who.Count == 1 ? "a" : "au")} {p.Active}").ToList();
        var text = string.Join("; ", told.Select((t, i) => i == 0 ? char.ToUpperInvariant(t[0]) + t[1..] : t));
        return text;
    }

    /// <summary>" Apare de N ori …" for a command grouped from several transcript or history entries; empty for one.</summary>
    private static string Repeated(int count, IEnumerable<string> texts, IEnumerable<string> files, string what)
    {
        if (count < 2) return "";
        int variants = texts.Distinct(StringComparer.Ordinal).Count(), inFiles = files.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return $" Aceeași {what} apare {PlainPhrases.Times(count)}" + (inFiles > 1 ? $", în {LogAnalyzer.Dfir.Language.RoText.Count(inFiles, "fișier", "fișiere")}" : "") +
               (variants > 1 ? $", în {LogAnalyzer.Dfir.Language.RoText.Count(variants, "variantă", "variante")} care diferă numai prin identificatori (GUID), nume aleatorii de fișiere temporare sau majuscule; citatul este prima" : "") + ".";
    }

    /// <summary>The generated CIM modules of one account on one host, told once (customer run 2026-12-22: 48 rows, one per class). Every distinct text keeps a reference.</summary>
    private static Finding CimModulesFinding(string id, TimelineEvent first, List<string> classes, int texts, int runs, DateTimeOffset? last, List<EvidenceRef> refs) => new()
    {
        FindingId = id, RuleId = "PS-SUSPICIOUS",
        Title = $"Module PowerShell cu prologul modulelor CIM generate de Windows, marcate Avertisment: {LogAnalyzer.Dfir.Language.RoText.Count(classes.Count, "clasă", "clase")}",
        Severity = Severity.Low, Category = "Execution", Classification = Classification.Candidate, Confidence = Confidence.Medium, MitreTechniqueId = "T1059.001",
        FirstSeenUtc = first.Time.Utc, LastSeenUtc = last, User = first.User,
        PlainWhat = $"Windows a rulat module de administrare obișnuite ({LogAnalyzer.Dfir.Language.RoText.Count(classes.Count, "clasă CIM", "clase CIM")}), marcate ca suspecte doar automat; de obicei este administrare, nu un atac",
        Description = $"Ce s-a întâmplat: același cont a rulat {LogAnalyzer.Dfir.Language.RoText.Count(texts, "modul", "module")} care încep ca modulele CIM generate de Windows ({LogAnalyzer.Dfir.Language.RoText.Count(runs, "rulare", "rulări")}), marcate numai cu nivelul Warning. Clase: {string.Join(", ", classes)}. " +
                      "Fiecare modul are textul lui în cronologie (evenimente 4104); aici este atașată prima înregistrare a fiecăruia" + (texts > 100 ? " (cel mult 100)" : "") + ".",
        ClassificationReason = "Doar nivelul Warning al Windows, pe texte care încep ca modulele CDXML generate pentru comenzile CIM (Get-Disk, Get-NetAdapter...): de obicei administrare, de aceea Low; prologul poate fi copiat, deci textele se citesc.",
        SupportingEvidence = refs,
        AlternativeExplanations = ["Scripturi de administrare sau de instalare legitime."],
        RecommendedNextSteps = ["Verificați în cronologie scripturile ale căror clase nu corespund administrării cunoscute a stației."],
    };

    /// <summary>Identity of a script block for grouping: the file name (from the 4104 Path field) with the matched keywords, or the script text when there is no Path.</summary>
    private static string PsScriptKey(List<TimelineEvent> parts, string text, List<PowerShellKeyword> hitKw)
    {
        var path = Wp11Rules.F(parts[0], "Path");
        var kw = string.Join("|", hitKw.Select(k => k.Text.Trim().ToLowerInvariant()).OrderBy(k => k, StringComparer.Ordinal));
        return path.Length > 0 ? "p:" + WinPath.GetFileName(path).ToLowerInvariant() + "#" + kw : "t:" + GroupKeys.Normalize(text);
    }

    private static readonly string[] DevScriptPathMarkers = [@"\bin\debug\", @"\bin\release\", @"\obj\", @"\.claude\worktrees\", @"\worktrees\", @"\source\repos\", @"\repos\", @"\workspaces\"];

    /// <summary>A script whose path is in a development or build folder (bin\Debug, bin\Release, obj, a git worktree, source\repos).</summary>
    internal static bool IsDevOrBuildScriptPath(string path)
    {
        var p = (path ?? "").Replace('/', '\\');
        return DevScriptPathMarkers.Any(m => p.Contains(m, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The folder a Defender exclusion event (5007, "...\Exclusions\Paths\path" or TemporaryPaths) names, normalised; empty when it is not a path exclusion.</summary>
    private static readonly HashSet<string> DefenderDetectionIds = ["1116", "1006", "1015"];
    private static readonly HashSet<string> DefenderActionIds = ["1117", "1007"];

    internal static string ExcludedPathOf(string newValue)
    {
        foreach (var marker in new[] { @"\Exclusions\TemporaryPaths\", @"\Exclusions\Paths\" })
        {
            int i = (newValue ?? "").IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var p = newValue![(i + marker.Length)..];
            int eq = p.IndexOf(" = ", StringComparison.Ordinal);
            if (eq >= 0) p = p[..eq];
            p = p.Trim();
            while (p.StartsWith('\\') || p.StartsWith('?')) p = p[1..];
            return p.TrimEnd('\\');
        }
        return "";
    }

    private static readonly System.Text.RegularExpressions.Regex BuildPathRx = new(@"\\(?:bin\\(?:debug|release)|obj)(?:\\|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>An obvious compiler output path: ...\bin\Debug\..., ...\bin\Release\... or ...\obj\...</summary>
    internal static bool IsBuildPath(string path) => BuildPathRx.IsMatch(path ?? "");

    /// <summary>
    /// The latest Defender outcome per threat of one detected item. Resolved only when every named threat's latest event is an action taken
    /// (1117 / 1007) with Action ID 2 (quarantine), 3 (remove) or 6 (allowed by the user), or the same words in Action Name; a later detection
    /// or a failed action (1118 / 1119) keeps it open.
    /// </summary>
    internal static (bool Resolved, string Text) DefenderOutcome(IReadOnlyList<TimelineEvent> ordered, IReadOnlyList<string> threats)
    {
        static string Act(TimelineEvent e)
        {
            var id = Wp11Rules.F(e, "Action ID");
            var name = Wp11Rules.F(e, "Action Name");
            if (id == "2" || name.Contains("quarantin", StringComparison.OrdinalIgnoreCase)) return "pus în carantină";
            if (id == "3" || name.Contains("remov", StringComparison.OrdinalIgnoreCase)) return "șters";
            if (id == "6" || name.Equals("allow", StringComparison.OrdinalIgnoreCase)) return "permis de utilizator";
            return "";
        }
        if (threats.Count == 0) return (false, "");
        var parts = new List<string>();
        bool all = true;
        foreach (var t in threats)
        {
            var last = ordered.LastOrDefault(e => Wp11Rules.F(e, "Threat Name").Equals(t, StringComparison.OrdinalIgnoreCase));
            var act = last is not null && DefenderActionIds.Contains(last.EventId) ? Act(last) : "";
            if (act.Length == 0) { all = false; continue; }
            parts.Add($"{t}: {act}");
        }
        return (all, string.Join("; ", parts));
    }

    /// <summary>"containerfile:_C:\x.zip; file:_C:\x.zip->inner" → "C:\x.zip". Empty when the resource is not a file (AMSI content, command line, behaviour, registry key, web address).</summary>
    public static string DefenderContainer(string path)
    {
        var (kind, value) = DefenderResource(path);
        return kind == "file" ? value : "";
    }

    /// <summary>
    /// Team A G1: classifies the Defender 1116/1117 "Path" resource: file, amsi (<c>amsi:_name</c>, content scanned in memory, not a file), cmdline (<c>CmdLine:_</c>),
    /// behavior (<c>behavior:_</c>), registry (<c>regkey:_</c>), web (<c>webfile:_</c>). The value has the prefix removed; for a file the part after "-&gt;" is dropped.
    /// </summary>
    public static (string Kind, string Value) DefenderResource(string path)
    {
        // Behaviour detections list "process:_pid:…" before the file: prefer the container, then the file segment.
        var parts = path.Split(';').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        var first = parts.FirstOrDefault(s => s.StartsWith("containerfile:_", StringComparison.OrdinalIgnoreCase))
                    ?? parts.FirstOrDefault(s => s.StartsWith("file:_", StringComparison.OrdinalIgnoreCase))
                    ?? parts.FirstOrDefault() ?? "";
        foreach (var (prefix, kind) in new[] { ("amsi:_", "amsi"), ("cmdline:_", "cmdline"), ("behavior:_", "behavior"), ("regkey:_", "registry"), ("webfile:_", "web") })
            if (first.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return (kind, first[prefix.Length..]);
        foreach (var prefix in new[] { "containerfile:_", "file:_", "process:_" })
            if (first.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) first = first[prefix.Length..];
        var arrow = first.IndexOf("->", StringComparison.Ordinal);
        return ("file", arrow > 0 ? first[..arrow] : first);
    }

    /// <summary>Prefetch paths start with \VOLUME{guid}\; compare on the part after the volume.</summary>
    public static string Normalize(string path)
    {
        var p = path.Replace('/', '\\');
        if (p.StartsWith("\\VOLUME{", StringComparison.OrdinalIgnoreCase)) { var i = p.IndexOf('}'); if (i > 0) p = p[(i + 1)..]; }
        else if (p.Length > 2 && p[1] == ':') p = p[2..];
        return p.ToUpperInvariant();
    }

    /// <summary>
    /// The keyword assessment of one PowerShell command line (the same list, weights and threshold for the 400 HostApplication and for the commands of a transcript):
    /// keywords found in the text and in its decoded -EncodedCommand, score, and whether it passes the threshold (two indicators, or the minimum score).
    /// </summary>
    private static (string Decoded, List<PowerShellKeyword> HitKw, List<string> Labels, int Score, bool Suspicious) AssessPsCommand(string commandLine, PowerShellLists psCfg)
    {
        var decoded = DecodedCommand(commandLine);
        var hay = decoded.Length > 0 ? commandLine + " " + decoded : commandLine;
        var hitKw = psCfg.Keywords.Where(k => k.Text.Length > 0 && hay.Contains(k.Text, StringComparison.OrdinalIgnoreCase)).ToList();
        var labels = hitKw.OrderByDescending(k => k.Weight).Select(k => k.Text.Trim()).ToList();
        int score = hitKw.Sum(k => k.Weight), indicators = hitKw.Count;
        if (decoded.Length > 0 && !hitKw.Any(k => k.Text.Contains("enc", StringComparison.OrdinalIgnoreCase)))
        {
            indicators++; score += 2; labels.Add("comandă codificată");
        }
        return (decoded, hitKw, labels, score, indicators >= 2 || score >= psCfg.MinScore);
    }

    /// <summary>The "HostApplication=" line of a classic PowerShell 400/600 event (the third data string is a block of "Name=Value" lines).</summary>
    internal static string HostApplication(string data)
    {
        foreach (var line in data.Split('\n'))
        {
            var l = line.Trim();
            if (l.StartsWith("HostApplication=", StringComparison.OrdinalIgnoreCase)) return l["HostApplication=".Length..].Trim();
        }
        return "";
    }

    /// <summary>The text of "-EncodedCommand / -enc / -e &lt;base64&gt;" (UTF-16LE, as PowerShell expects), or "" when there is none or it does not decode.</summary>
    internal static string DecodedCommand(string commandLine)
    {
        // the command line comes from the log, i.e. from whoever ran PowerShell: bounded input, bounded match time, bounded output
        if (commandLine.Length > 32_768) commandLine = commandLine[..32_768];
        System.Text.RegularExpressions.Match m;
        try
        {
            m = System.Text.RegularExpressions.Regex.Match(commandLine, @"\s[-/](?:e|en|enc|enco|encod|encode|encoded|encodedc|encodedco|encodedcom|encodedcomm|encodedcomma|encodedcomman|encodedcommand|ec)\s+[""']?([A-Za-z0-9+/=]{8,})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { return ""; }
        if (!m.Success) return "";
        try
        {
            var text = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(m.Groups[1].Value));
            if (text.Length > 2_000) text = text[..2_000];
            // shown to the operator: control characters out, so a crafted payload cannot break the report layout
            return new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        }
        catch (FormatException) { return ""; }
    }

    /// <summary>Text written by whoever ran a command, made safe to show: control, format (bidi overrides, zero-width) and line/paragraph
    /// separator characters become a visible "⟨U+XXXX⟩", so "‮gnp.exe" cannot pass for another file name in the UI, PDF or HTML.</summary>
    internal static string Visible(string s)
    {
        // by code point (review round 2: tag characters U+E0000-E007F are Format but outside the BMP); a lone surrogate is shown too
        var sb = new System.Text.StringBuilder(s.Length + 16);
        for (int i = 0; i < s.Length;)
        {
            if (System.Text.Rune.DecodeFromUtf16(s.AsSpan(i), out var r, out var used) != System.Buffers.OperationStatus.Done)
            {
                sb.Append($"⟨U+{(int)s[i]:X4}⟩"); i++; continue;
            }
            if (System.Text.Rune.GetUnicodeCategory(r) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
                sb.Append($"⟨U+{r.Value:X4}⟩");
            else sb.Append(s, i, used);
            i += used;
        }
        return sb.ToString();
    }

    /// <summary>For what a finding shows: the passwords are hidden before the cut (half of one is not recognised). Never for a text that a rule reads.</summary>
    private static string Trunc(string s, int n) { s = LogAnalyzer.Dfir.Privacy.SecretMask.Apply(s).ReplaceLineEndings(" "); if (s.Length <= n) return s; if (char.IsHighSurrogate(s[n - 1])) n--; return s[..n] + "…"; }   // never splits a surrogate pair (review round 2)
}
