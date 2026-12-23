using LogAnalyzer.Dfir.Analysis;

namespace LogAnalyzer.Dfir.Detection;

public enum ProtectionAct { SwitchOff, ExclusionAdded, ExclusionRemoved, ServiceStopped, FirewallOff, LogOff, LogCleared, AuditOff }

/// <param name="Parameter">The full name of the Defender parameter or registry value; "" for a service, the firewall, a log or the audit.</param>
/// <param name="Values">What is excluded; the name of the log; the audited category.</param>
public sealed record ProtectionChange(ProtectionAct Act, string Parameter, IReadOnlyList<string> Values)
{
    /// <summary>The statement that asks for it, as written (decoded, when the command was encoded).</summary>
    public string Written { get; init; } = "";

    /// <summary>The same with its <see cref="Doubt"/> in front, when there is one.</summary>
    public string Statement => Doubt.Length > 0 ? $"{Doubt}: {Written}" : Written;

    /// <summary>What keeps this from being sure (the text may be only a comment; it was too tangled to be followed); "" when nothing does.</summary>
    public string Doubt { get; init; } = "";
}

/// <summary>
/// What a command asks of the protection of the station: Microsoft Defender, the Windows firewall, the event log, the audit. The only judge of it: the session rules and
/// the investigation both ask here, with the same text, so the same command gives the same statement in both. Each text is read by the rules of its own shell
/// (<see cref="ShellText"/>); this class knows what the commands mean and which texts are run, and which are only shown, searched or explained.
/// </summary>
public static class ProtectionCommands
{
    /// <summary>How much of one text is read for commands: the text is written by whoever runs it. What stands after it gets only the simple look (<see cref="Tangled"/>).</summary>
    public const int MaxRead = 200_000;

    /// <summary>The doubt about a command found by the simple look, which knows words but not what runs them.</summary>
    public const string Tangled = "comandă prea încâlcită sau prea lungă pentru a fi urmărită până la capăt, în care apar cuvintele";

    /// <summary>The doubt about a command that stands before „#&gt;” in a later part of a script.</summary>
    public const string PerhapsComment = "poate fi doar o explicație din script, pentru că partea dinaintea ei nu este cunoscută";

    /// <summary>A started program (Security 4688, Sysmon 1): its command line, its file and the name it was built with, which stays the same when somebody renames the file.</summary>
    /// <param name="unread">Told when the text is too long, or asks for too much work, to be read to its end. What was found up to there is still returned, and what the simple look finds in the
    /// whole text (<see cref="Tangled"/>); the caller says that the text was not followed to its end, so that „nothing found” is never said of it.</param>
    public static IReadOnlyList<ProtectionChange> InCommandLine(string line, string image = "", string originalName = "", Action? unread = null) =>
        new Scan(line).Result(unread, (scan, text) => scan.Started(text, image, originalName, 0));

    /// <summary>The text of a PowerShell block (4104).</summary>
    /// <param name="continued">The text is a later part of a long script: it can start inside a comment opened in the part before.</param>
    /// <param name="unread">As for <see cref="InCommandLine"/>.</param>
    /// <param name="inComment">Whether the part before really ended inside a comment (<see cref="ScriptParts"/>); null when that part is not known.</param>
    public static IReadOnlyList<ProtectionChange> InScript(string text, bool continued = false, Action? unread = null, bool? inComment = null) =>
        new Scan(text).Result(unread, (scan, t) =>
        {
            int close = continued && inComment != false ? t.IndexOf("#>", StringComparison.Ordinal) : -1;
            if (close >= 0 && inComment is null && t.IndexOf("<#", StringComparison.Ordinal) is >= 0 and var open && open < close) close = -1;
            if (close >= 0) scan.Script(t[(close + 2)..], 0);
            if (inComment == true) return;   // without „#>” the whole part is a comment
            // Not known whether a comment was open: „#>” is also an ordinary comment sign, which anybody can write after a command to hide it. Both ways are read, and what
            // only the second one finds is told with its doubt.
            if (close >= 0) scan.Doubt = PerhapsComment;
            scan.Script(t, 0);
        });

    /// <summary>A command whose shell is not known: a line of a history, a scheduled task, a Run key.</summary>
    /// <param name="unread">As for <see cref="InCommandLine"/>.</param>
    public static IReadOnlyList<ProtectionChange> InText(string text, Action? unread = null) => new Scan(text).Result(unread, (scan, t) => scan.Unknown(t, 0));

    /// <summary>The error in which the reading of a text ended on this thread; only the tests ask for it, the callers are told through „unread”.</summary>
    [ThreadStatic] internal static Exception? Failed;

    private static string Cut(string text) => text.Length > MaxRead ? text[..MaxRead] : text;

    /// <summary>The name of a command as it is looked up: without folder, extension or the signs that open a block.</summary>
    public static string Name(string word)
    {
        var w = word.Trim().TrimStart('(', '{', '&', '.', '@', '"', '\'').TrimEnd(')', '}', '"', '\'');
        if (w.Equals("%comspec%", StringComparison.OrdinalIgnoreCase) || w.Equals("$env:comspec", StringComparison.OrdinalIgnoreCase)) return "cmd";
        w = w[(w.LastIndexOfAny(['\\', '/']) + 1)..];
        if (w.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || w.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) w = w[..^4];
        return w.ToLowerInvariant();
    }

    // ---------------------------------------------------------------- the names

    /// <summary>What only shows, searches or explains the words after it. „rem” and „::” are no commands of PowerShell: there they are an error, up to the end of their statement.</summary>
    private static readonly HashSet<string> Mentions =
    [
        "echo", "write-host", "write-output", "write", "write-verbose", "write-warning", "write-information", "write-debug", "write-error", "findstr", "find", "select-string", "sls",
        "help", "man", "get-help", "get-command", "gcm", "title", "rem", "::",
    ];
    /// <summary>Those whose words go on through a pipe or into a file.</summary>
    private static readonly HashSet<string> Echoes = ["echo", "write-output", "write"];
    private static readonly HashSet<string> Shells = ["cmd", "powershell", "pwsh"];
    private static readonly HashSet<string> Commands =
    [
        "set-mppreference", "add-mppreference", "remove-mppreference", "sc", "net", "net1", "stop-service", "spsv", "suspend-service", "remove-service", "set-service", "netsh",
        "set-netfirewallprofile", "wmic", "reg", "set-itemproperty", "new-itemproperty", "sp", "auditpol", "wevtutil", "invoke-cimmethod", "icim", "invoke-wmimethod", "iwmi",
    ];
    /// <summary>Programs that run, now or later, a command they are given as a text in quotation marks.</summary>
    private static readonly HashSet<string> Runners =
    [
        "psexec", "psexec64", "paexec", "runas", "sudo", "gsudo", "nsudo", "nsudolg", "schtasks", "at", "winrs", "forfiles", "start", "conhost", "pcalua", "bash", "wsl", "mshta", "rundll32",
        "nircmd", "nircmdc", "invoke-command", "icm", "new-service", "register-scheduledtask", "new-scheduledtaskaction", "register-scheduledjob", "invoke-cimmethod", "icim", "invoke-wmimethod", "iwmi",
    ];
    /// <summary>Methods that run the text they are given.</summary>
    private static readonly string[] RunMethods = [".invokescript()", ".addscript()", "scriptblock]::create()", ".invoke()", "process]::start()", ".run()", ".exec()", ".shellexecute()", "win32_process').create()", ".create()"];
    private static readonly HashSet<string> Writers = ["set-content", "add-content", "ac", "out-file", "tee-object", "tee", "new-item", "ni"];
    /// <summary>What only reads, copies or deletes a file.</summary>
    private static readonly HashSet<string> Handlers =
    [
        "del", "erase", "rm", "ri", "remove-item", "type", "cat", "gc", "get-content", "more", "notepad", "code", "copy", "cp", "cpi", "copy-item", "move", "mv", "mi", "move-item", "ren",
        "rename-item", "attrib", "icacls", "dir", "ls", "gci", "get-childitem", "test-path", "get-item", "get-filehash", "certutil",
    ];
    private static readonly string[] ScriptEndings = [".ps1", ".psm1", ".bat", ".cmd"];

    /// <summary>Registry values that switch a part of Microsoft Defender off when they are not 0.</summary>
    private static readonly string[] DefenderValues =
        [.. DefenderPreferences.Switches, "DisableAntiSpyware", "DisableAntiVirus", "DisableOnAccessProtection", "DisableScanOnRealtimeEnable"];

    private static readonly SecurityAgentRow[] Defender = Wp11Data.Default.Agents.Agents.Where(a => a.Id == "defender").ToArray();

    /// <summary>The names, also those Windows shows („Stop-Service -DisplayName "*Defender*"”), of the services that keep a protection running, in the order in which a pattern is tried on them.</summary>
    private static readonly (string Name, ProtectionAct Act)[] Protected =
    [
        .. Defender.SelectMany(a => a.ServiceNames).Concat(["Microsoft Defender Antivirus Service", "Windows Defender Antivirus Service", "Microsoft Defender Antivirus Network Inspection Service",
            "Windows Defender Antivirus Network Inspection Service", "Windows Defender Advanced Threat Protection Service", "Microsoft Defender Core Service"]).Select(n => (n, ProtectionAct.ServiceStopped)),
        ("mpssvc", ProtectionAct.FirewallOff), ("Windows Defender Firewall", ProtectionAct.FirewallOff), ("Windows Firewall", ProtectionAct.FirewallOff),
        ("eventlog", ProtectionAct.LogOff), ("Windows Event Log", ProtectionAct.LogOff),
    ];
    private static readonly Dictionary<string, ProtectionAct> ByName = Protected.ToDictionary(p => p.Name, p => p.Act, StringComparer.OrdinalIgnoreCase);

    /// <summary>The protection a Windows service keeps running: the antivirus, the firewall, the event log; null for any other service.</summary>
    private static ProtectionAct? Kept(string service)
    {
        var n = service.Trim(' ', '"', '\'', '(', ')', '{', '}', ';');
        if (n.Length == 0) return null;
        if (n.AsSpan().ContainsAny('*', '?', '%'))
        {
            if (n.Count(char.IsAsciiLetter) < 3) return null;   // „*” names no service in particular
            n = n.Replace('%', '*');
            while (n.Contains("**", StringComparison.Ordinal)) n = n.Replace("**", "*");
            if (n.Length > 600) return null;   // a service has a name of at most 256 signs
            foreach (var (name, act) in Protected) if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(n, name)) return act;
            return null;
        }
        if (ByName.TryGetValue(n, out var kept)) return kept;
        // The services of Microsoft Defender are the ones the investigation engine knows (security_agents.json). Its own row is asked first: a long command line asks this for each of its
        // words, and the names of all the other products do not have to be compared with every one of them.
        return Defender.Any(a => a.ServiceNames.Any(s => s.Equals(n, StringComparison.OrdinalIgnoreCase)) || a.DisplayContains.Any(d => n.Contains(d, StringComparison.OrdinalIgnoreCase)))
               && Wp11Data.Default.Agents.ByService(n)?.Id == "defender" ? ProtectionAct.ServiceStopped : null;
    }

    /// <summary>The protected services named anywhere in an expression („(Get-Service WinDefend)”, „name='WinDefend'”, „DisplayName like '%Defender Antivirus%'”).</summary>
    private static IEnumerable<ProtectionAct?> Named(string expression)
    {
        if (expression.AsSpan().ContainsAny('\'', '"') && expression.Contains(' '))
            foreach (var text in expression.Split('\'', '"')) if (text.Contains(' ')) yield return Kept(text);
        for (int i = 0; i < expression.Length; i++)
        {
            int from = i;
            while (i < expression.Length && (char.IsAsciiLetterOrDigit(expression[i]) || expression[i] is '_' or '*' or '?' or '%')) i++;
            if (i > from) yield return Kept(expression[from..i]);
        }
        yield return Kept(expression);
    }

    private static List<ProtectionChange> Stopped(IEnumerable<ProtectionAct?> services) =>
        services.OfType<ProtectionAct>().Distinct().Select(act => new ProtectionChange(act, "", [])).ToList();

    private static bool IsParameter(string word) => word.Length > 1 && word[0] is '-' or '\u2013' or '\u2014' or '\u2015';

    /// <summary>A number as the registry tools take it: „1”, „0x1”, „$true”; null when it is none.</summary>
    private static long? Number(string value)
    {
        var v = DefenderPreferences.Literal(value);
        if (v is "$true" or "true") return 1;
        if (v is "$false" or "false") return 0;
        return v.StartsWith("0x", StringComparison.Ordinal)
            ? long.TryParse(v[2..], System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : null
            : long.TryParse(v, System.Globalization.NumberStyles.None, null, out var d) ? d : null;
    }

    private static List<ProtectionChange> Registry(string key, string name, long? data)
    {
        name = name.Trim('"', '\'', ' ');
        if (data is null) return [];
        if (DefenderValues.FirstOrDefault(v => v.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } off) return data != 0 ? [new(ProtectionAct.SwitchOff, off, [])] : [];
        if (name.Equals("EnableFirewall", StringComparison.OrdinalIgnoreCase)) return data == 0 ? [new(ProtectionAct.FirewallOff, "", [])] : [];
        // the start type of a service, written straight into its key: 4 = disabled
        return name.Equals("Start", StringComparison.OrdinalIgnoreCase) && data == 4 && key.Contains(@"\services\", StringComparison.OrdinalIgnoreCase) ? Stopped([Kept(key.TrimEnd('\\', '"', '\'')[(key.TrimEnd('\\', '"', '\'').LastIndexOf('\\') + 1)..])]) : [];
    }

    // ---------------------------------------------------------------- one command

    /// <param name="args">The words after the name, as the shell reads them.</param>
    /// <param name="raw">The same words with their quotation marks: a list of Defender exclusions is read from them.</param>
    /// <param name="services">The services the command is given: by name, by a variable, through the pipe.</param>
    private static IReadOnlyList<ProtectionChange> Read(string command, IReadOnlyList<string> args, IReadOnlyList<string> raw, Func<IEnumerable<ProtectionAct?>> services)
    {
        bool Has(params string[] any) => args.Any(a => any.Contains(a, StringComparer.OrdinalIgnoreCase));
        string After(params string[] options)
        {
            for (int i = 0; i + 1 < args.Count; i++) if (options.Contains(args[i], StringComparer.OrdinalIgnoreCase)) return args[i + 1];
            return "";
        }
        if (Has("-whatif", "-wi")) return [];   // PowerShell only says what it would do

        switch (command)
        {
            case "set-mppreference" or "add-mppreference":
                return DefenderPreferences.Read(raw).Select(w => new ProtectionChange(w.IsExclusion ? ProtectionAct.ExclusionAdded : ProtectionAct.SwitchOff, w.Parameter, w.Values)).ToList();
            case "remove-mppreference":
                return DefenderPreferences.Read(raw).Where(w => w.IsExclusion).Select(w => new ProtectionChange(ProtectionAct.ExclusionRemoved, w.Parameter, w.Values)).ToList();
            case "sc":
                var verb = args.FirstOrDefault(a => !a.StartsWith(@"\\", StringComparison.Ordinal))?.ToLowerInvariant();
                bool disables = verb == "config" && args.Select((a, i) => a.Equals("start=", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count ? a + args[i + 1] : a)
                    .Any(a => a.Replace(" ", "").Equals("start=disabled", StringComparison.OrdinalIgnoreCase));
                return verb is "stop" or "delete" || disables ? Stopped(services()) : [];
            case "net" or "net1":
                return args.FirstOrDefault(a => !a.StartsWith('/'))?.Equals("stop", StringComparison.OrdinalIgnoreCase) == true ? Stopped(services()) : [];
            case "stop-service" or "spsv" or "suspend-service" or "remove-service":
                return Stopped(services());
            case "set-service":
                return args.Any(a => a.TrimEnd(')', '}') is var v && (v.EndsWith("Disabled", StringComparison.OrdinalIgnoreCase) || v.EndsWith("Stopped", StringComparison.OrdinalIgnoreCase))) ? Stopped(services()) : [];
            case "netsh":
                return Netsh(args) ? [new(ProtectionAct.FirewallOff, "", [])] : [];
            case "set-netfirewallprofile":
                return ProfileOff(args) ? [new(ProtectionAct.FirewallOff, "", [])] : [];
            case "wmic" or "invoke-cimmethod" or "icim" or "invoke-wmimethod" or "iwmi":
                var asked = string.Join(' ', args).ToLowerInvariant();
                return asked.Contains("stopservice") || asked.Contains("changestartmode") && string.Join(' ', raw).Contains("disabled", StringComparison.OrdinalIgnoreCase)
                       || command == "wmic" && Has("delete") && asked.Contains("service") ? Stopped(services().Concat(Named(string.Join(' ', raw)))) : [];
            case "reg":
                return Has("add") ? Registry(After("add"), After("/v", "-v"), Number(After("/d", "-d"))) : [];
            case "set-itemproperty" or "new-itemproperty" or "sp":
                return ItemProperty(args);
            case "auditpol":
                return Has("/clear", "-clear") || Has("/set", "-set") && Has("/success:disable", "/failure:disable", "-success:disable", "-failure:disable")
                    ? [new(ProtectionAct.AuditOff, "", args.Where(a => a.Contains("category:", StringComparison.OrdinalIgnoreCase)).Select(a => a[(a.IndexOf(':') + 1)..].Trim('"')).ToList())] : [];
            case "wevtutil":
                var plain = args.Where(a => a.Length > 0 && a[0] is not ('/' or '-')).ToList();
                string[] log = plain.Count > 1 ? [plain[1]] : [];
                return plain.FirstOrDefault()?.ToLowerInvariant() switch
                {
                    "sl" or "set-log" => Has("/e:false", "/enabled:false", "-e:false", "-enabled:false", "/e:0", "/enabled:0") ? [new(ProtectionAct.LogOff, "", log)] : [],
                    "cl" or "clear-log" => [new(ProtectionAct.LogCleared, "", log)],
                    _ => [],
                };
            default:
                // the cmdlets that empty a log; never written as one word: this application holds no command that clears a log, not even as a text (ReadOnlyCollectionTests)
                return ClearsLog(command) ? [new(ProtectionAct.LogCleared, "", args.Where(a => !IsParameter(a)).Take(1).ToList())] : [];
        }
    }

    private static bool ClearsLog(string command) => command.EndsWith("-eventlog", StringComparison.Ordinal) && command[..^9] is "clear" or "remove" && command.Length > 9;

    /// <summary>netsh takes any unambiguous start of its words: „netsh advf set allp state off”.</summary>
    private static bool Netsh(IReadOnlyList<string> args)
    {
        static bool Short(string word, string full, int least) => word.Length >= least && full.StartsWith(word, StringComparison.OrdinalIgnoreCase);
        int off = args.Count - 1;   // the last word that switches the old firewall off: looked for once, not once for each „firewall set opmode”
        while (off >= 0 && args[off].ToLowerInvariant() is not ("disable" or "mode=disable")) off--;
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (!Short(args[i + 1], "set", 2)) continue;
            string At(int n) => i + n < args.Count ? args[i + n] : "";
            if (Short(args[i], "advfirewall", 3) && new[] { "allprofiles", "currentprofile", "domainprofile", "privateprofile", "publicprofile" }.Any(p => Short(At(2), p, 1))
                && Short(At(3), "state", 2) && Short(At(4), "off", 2)) return true;
            if (Short(args[i], "firewall", 2) && Short(At(2), "opmode", 1) && off >= i + 3) return true;
        }
        return false;
    }

    private static bool ProfileOff(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].Length < 3 || !IsParameter(args[i])) continue;
            int colon = args[i].IndexOf(':');
            var name = colon < 0 ? args[i][1..] : args[i][1..colon];
            // PowerShell takes any unambiguous start of a name: „-En” is „-Enabled”
            if (name.Length < 2 || !"enabled".StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var value = colon >= 0 && colon + 1 < args[i].Length ? args[i][(colon + 1)..] : i + 1 < args.Count ? args[i + 1] : "";
            if (DefenderPreferences.Literal(value) is "false" or "$false" or "0" || value.TrimEnd(')').EndsWith("::False", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Set-ItemProperty and New-ItemProperty: „-Path … -Name … -Value …”, or the same three by their place.</summary>
    private static List<ProtectionChange> ItemProperty(IReadOnlyList<string> args)
    {
        string path = "", name = "", value = "";
        var free = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (!IsParameter(args[i])) { free.Add(args[i]); continue; }
            int colon = args[i].IndexOf(':');
            var p = (colon < 0 ? args[i][1..] : args[i][1..colon]).ToLowerInvariant();
            if (p is "force" or "fo" or "f" or "passthru" or "pa" or "confirm") continue;
            var given = colon >= 0 ? args[i][(colon + 1)..] : i + 1 < args.Count ? args[++i] : "";
            if ("name".StartsWith(p, StringComparison.Ordinal)) name = given;
            else if ("value".StartsWith(p, StringComparison.Ordinal)) value = given;
            else if (p.Length > 1 && ("path".StartsWith(p, StringComparison.Ordinal) || "literalpath".StartsWith(p, StringComparison.Ordinal))) path = given;
        }
        string Next() { if (free.Count == 0) return ""; var first = free[0]; free.RemoveAt(0); return first; }
        if (path.Length == 0) path = Next();
        if (name.Length == 0) name = Next();
        if (value.Length == 0) value = Next();
        var data = Number(value);
        return name.Split(',').Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(n => Registry(path, n, data)).ToList();
    }

    // ---------------------------------------------------------------- what is run and what is only shown

    /// <summary>One text and the texts inside it. A text in quotation marks is judged only where something runs it; what is shown, searched, compared or explained is not a command.</summary>
    private sealed class Scan
    {
        private const int MaxNesting = 4;
        /// <summary>How many brackets of cmd, or variables that hold a variable, are followed one inside the other.</summary>
        private const int MaxLinks = 40;
        private readonly HashSet<string> _told = new(StringComparer.Ordinal);
        private readonly List<ProtectionChange> _found = [];
        private readonly string _text;

        /// <summary>What is said with everything told from now on.</summary>
        public string Doubt = "";

        /// <summary>
        /// The work one recorded text may ask for, in characters and words read, the texts inside it included. A short script can write variables that hold each other and run them a
        /// thousand times: without a limit it would hold the whole analysis. Whoever goes through a list this text can make as long as it likes asks <see cref="Spend"/> at each step.
        /// </summary>
        private int _left;
        /// <summary>The text goes on deeper than it is followed.</summary>
        private bool _deeper;
        /// <summary>The texts inside it that were not read any more.</summary>
        private readonly List<string> _refused = [];
        private readonly Dictionary<(Shell, string), int> _read = [];

        public Scan(string text)
        {
            _text = text;
            _left = 100_000 + 7 * Math.Min(text.Length, MaxRead);   // an ordinary script spends three times its length
        }

        private bool Spend(int work) => _left > 0 && (_left -= work) > 0;

        /// <summary>True when the text has to be read: not deeper than <see cref="MaxNesting"/> and not read before, for each text is judged by itself and says the same every time.</summary>
        private bool Reads(string text, Shell shell, int depth)
        {
            if (depth > MaxNesting)
            {
                if (_refused.Count < 8 && Spend(text.Length / 4 + 1) && !_refused.Contains(text)) _refused.Add(text);
                return false;
            }
            if (!Spend(text.Length / 16 + 1)) return false;
            if (_read.TryGetValue((shell, text), out var before) && before <= depth) return false;
            _read[(shell, text)] = depth;
            return Spend(text.Length);
        }

        public IReadOnlyList<ProtectionChange> Result(Action? unread, Action<Scan, string> read)
        {
            try { read(this, Cut(_text)); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // the text is written by whoever runs it: one that leads to a mistake of this class must not end the analysis of all the others. It counts as not followed.
                (Failed, _deeper) = (ex, true);
            }
            foreach (var text in _refused) _deeper |= Look(text);
            bool followed = _left > 0 && !_deeper;
            if (followed && _text.Length <= MaxRead) return _found;
            unread?.Invoke();
            // a text that was followed, but is longer than what is read, gets the simple look only from there on
            Look(followed ? _text[(MaxRead - 200)..] : _text);
            return _found;
        }

        /// <summary>How many names of commands the simple look stops at, and how much of a text it reads.</summary>
        private int _looks = 3_000;
        private const int MaxLook = 2_000_000;

        /// <summary>
        /// The simple look at a text that was not followed to its end: every name of a command with the words right after it, whatever stands around them. What it finds is told with its
        /// doubt, and only when the exact reading has not told the same.
        /// </summary>
        /// <returns>True when the text holds the name of a command or of a shell.</returns>
        private bool Look(string text)
        {
            const int near = 16;
            if (text.Length > MaxLook) text = text[..MaxLook];
            var words = new List<(int From, string Value)>();
            var value = new System.Text.StringBuilder();
            int from = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                char c = i < text.Length ? text[i] : ' ';
                bool begins = c is '"' or '\'' && value.Length > 0 && value[^1] == '=';   // „$a='sc stop x'”: the text is not part of the word before it
                if (c is '^' or '`' or '"' or '\'' && !begins) continue;   // they stand in words only to hide them
                if (!begins && !char.IsWhiteSpace(c) && c is not (';' or '|' or '&' or '(' or ')' or '{' or '}' or ',' or '<' or '>')) { if (from < 0) from = i; value.Append(c); continue; }
                if (from >= 0) words.Add((from, value.ToString()));
                from = -1;
                value.Clear();
            }
            bool named = false;
            for (int i = 0; i < words.Count && _looks > 0; i++)
            {
                var name = Name(words[i].Value);
                if (name is "iex" or "invoke-expression" || Shells.Contains(name)) named = true;
                if (!Commands.Contains(name) && !ClearsLog(name)) continue;
                named = true;
                _looks--;
                var after = words.GetRange(i + 1, Math.Min(near, words.Count - i - 1)).ConvertAll(w => w.Value);
                foreach (var c in Read(name, after, after, () => after.Select(Kept)))
                {
                    if (_found.Any(f => f.Act == c.Act && f.Parameter == c.Parameter)) continue;
                    int start = words[i].From, end = Math.Min(text.Length, start + 120);
                    if (text.AsSpan(start, end - start).IndexOfAny('\r', '\n') is > 0 and var line) end = start + line;
                    _found.Add(c with { Values = c.Values.Take(1).ToList(), Doubt = Tangled, Written = text[start..end] });
                }
            }
            return named;
        }

        /// <summary>What a text says about itself: what its variables were given, the scripts it writes, and whether it runs a text that is not in it.</summary>
        private sealed class Scope
        {
            public readonly Dictionary<string, List<Statement>> Given = new(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);
            /// <summary>What each statement writes out, as far as it was asked for since <see cref="Files"/> last changed.</summary>
            public readonly Dictionary<Statement, List<string>> Written = [];
            /// <summary>The files already run: all of them are written before the first one is, so a second run says the same.</summary>
            public readonly HashSet<string> Ran = new(StringComparer.OrdinalIgnoreCase);
            public bool RunsUnknown;

            public void Give(string variable, Statement value)
            {
                if (!Given.TryGetValue(variable, out var list)) Given[variable] = list = [];
                list.Add(value);
            }
        }

        private void Tell(IEnumerable<ProtectionChange> changes, string statement)
        {
            if (statement.Length > 1 && statement[0] == '@' && (char.IsAsciiLetter(statement[1]) || statement[1] is '"' or '%')) statement = statement[1..];   // „@sc stop x”: only the echo is off
            foreach (var c in changes)
                if (_told.Add($"{c.Act}|{c.Parameter}|{string.Join('|', c.Values)}")) _found.Add(c with { Doubt = Doubt, Written = statement });
        }

        public void Started(string line, string image, string originalName, int depth)
        {
            if (depth > MaxNesting) return;
            var words = ShellText.Line(line);
            if (words.Count == 0) return;
            Judge(new Statement(line, words), Shell.Line, new Scope(), depth);
            // the first word is only what the program was told its name is; the file, and the name it was built with, say what ran
            var said = Name(words[0].Value);
            foreach (var real in new[] { image, originalName }.Select(Name).Distinct())
                if (real != said && (Shells.Contains(real) || Commands.Contains(real)))
                    Judge(new Statement(line, [new Word { From = words[0].From, To = words[0].To, Raw = real, Value = real }, .. words.Skip(1)]), Shell.Line, new Scope(), depth);
        }

        public void Unknown(string text, int depth)
        {
            if (!Reads(text, Shell.Line, depth)) return;
            bool shell = Shells.Contains(Name(ShellText.FirstWord(text)));
            if (shell) Started(text, "", "", depth);
            if (!shell || text.AsSpan().ContainsAny(';', '\n')) Script(text, depth);
        }

        public void Script(string text, int depth)
        {
            if (Reads(text, Shell.PowerShell, depth)) Statements(ShellText.PowerShell(text), Shell.PowerShell, depth);
        }

        private void Cmd(string text, int depth)
        {
            if (Reads(text, Shell.Cmd, depth)) Statements(ShellText.Cmd(text), Shell.Cmd, depth);
        }

        private void Statements(List<Statement> top, Shell shell, int depth)
        {
            var all = new List<Statement>();
            Flatten(top, null, all);
            if (!Spend(all.Sum(s => 8 + 3 * s.Words.Count))) return;   // a text of short statements and words asks for more work than its length shows
            var scope = new Scope();
            foreach (var s in all)
            {
                foreach (var target in s.Targets)
                    if (Variable(target) is { } v) scope.Give(v, s);
                // foreach ($x in …)
                if (s.Words.Count > 2 && Variable(s.Words[0].Value) is { } each && s.Words[1].Value.Equals("in", StringComparison.OrdinalIgnoreCase))
                    scope.Give(each, new Statement(s.Source, s.Words[2..]));
            }
            // when the work this text may ask for is spent, it is left to the simple look
            foreach (var s in all) if (_left > 0) Keep(s, shell, scope);
            foreach (var s in all) if (_left > 0) Judge(s, shell, scope, depth);
            if (!scope.RunsUnknown) return;
            // „iex $x” where $x comes from outside („param($x)”, „foreach”, a function): any text handed over in this script can be the one
            foreach (var s in all)
                if (s.Targets.Count == 0 && !IsMention(s, shell))
                    for (int i = 0; i < s.Words.Count; i++)
                        if (s.Words[i].Texts is { } texts && !(i > 0 && Compares(s.Words[i - 1].Value)))
                            foreach (var t in texts) Unknown(t, depth + 1);
        }

        private static void Flatten(List<Statement> list, Statement? parent, List<Statement> all)
        {
            foreach (var s in list)
            {
                s.Parent = parent;
                all.Add(s);
                foreach (var w in s.Words)
                    if (w.Inner is not null) Flatten(w.Inner, s, all);
            }
        }

        private static bool IsMention(Statement s, Shell shell) =>
            s.Words.Count > 0 && s.Words[0] is var w && (!w.Literal || shell != Shell.PowerShell || s.Called) && (Mentions.Contains(Name(w.Value)) || shell == Shell.Cmd && EchoEnd(w.Value) > 0);

        /// <summary>„echo.text”, „echo:text” of cmd: where the text begins; 0 for another word.</summary>
        private static int EchoEnd(string word) => word.Length > 4 && word.StartsWith("echo", StringComparison.OrdinalIgnoreCase) && ".:,;=/[]+\\".Contains(word[4]) ? 5 : 0;

        private void Judge(Statement s, Shell shell, Scope scope, int depth)
        {
            if (s.Words.Count == 0 || IsMention(s, shell)) return;
            RunsKept(s, scope, depth);
            var tried = new HashSet<string>(StringComparer.Ordinal);
            int again = 0;
            for (int i = shell == Shell.Cmd ? AfterIf(s.Words) : 0; i < s.Words.Count; i++)
            {
                var w = s.Words[i];
                if (w.Inner is not null && w.Value.Contains("()", StringComparison.Ordinal)) Method(s, w, scope, depth);
                // a text in quotation marks names a program only where one is called: „& 'sc.exe' stop x”, „"C:\…\sc.exe" stop x”
                if (w.Literal && (shell == Shell.PowerShell ? i > 0 || !s.Called : i > 0 && w.Value.Contains(' '))) continue;
                if (w.Literal && shell == Shell.Cmd && i > 0 && Name(s.Words[i - 1].Value) == "start") continue;   // „start "echo" sc stop x”: the title of the window
                var name = Name(i == 0 && s.Called && Variable(w.Value) is not null ? Expand(w, scope).FirstOrDefault() ?? "" : w.Value);
                if (i > 0 && Echoes.Contains(name)) return;   // „if exist x echo sc stop y”
                if (shell == Shell.Cmd && name == "for" && !w.Literal && tried.Add(name)) Loop(s, i, depth);
                if (Shells.Contains(name)) { Nested(name, s, i, shell, scope, depth); return; }
                if (name is "iex" or "invoke-expression")
                {
                    Run(s, i + 1, Shell.PowerShell, scope, depth);
                    FromPipe(s, Shell.PowerShell, shell, scope, depth);
                    return;
                }
                if (shell == Shell.PowerShell && name is "start-process" or "saps" or "start") { StartProcess(s, i, scope, depth); return; }
                // „psexec -u sc sc stop x”: a later word with the same name can be the command. One is read too, not all: a text that is nothing but names would ask for all the words after
                // each of them
                if ((Commands.Contains(name) || ClearsLog(name)) && (tried.Add(name) || again++ == 0))
                {
                    var (args, raw) = Arguments(s, i + 1, scope, name == "wevtutil" || ClearsLog(name));
                    var changes = Read(name, args, raw, () => Services(s, i, scope));
                    Tell(changes, s.Text);
                    if (changes.Count > 0) return;
                    if (Plans(name, args) && tried.Add("")) Run(s, i + 1, null, scope, depth);
                }
                if (Runners.Contains(name) && (i == 0 || name != "at") && (name != "schtasks" || s.Words.Any(x => x.Value.TrimStart('/', '-').ToLowerInvariant() is "create" or "change")) && tried.Add(""))
                    Run(s, i + 1, null, scope, depth);
            }
        }

        /// <summary>Where the command of „if …” begins: after „exist x”, „defined x”, „errorlevel n”, „a==b” or „a equ b”; 0 for another statement. A file called „echo” is no command.</summary>
        private static int AfterIf(List<Word> w)
        {
            if (Name(w[0].Value) != "if") return 0;
            string At(int n) => n < w.Count ? w[n].Value.ToLowerInvariant() : "";
            int i = 1;
            while (At(i) is "/i" or "not") i++;
            if (At(i) is "exist" or "defined" or "errorlevel" or "cmdextversion") return i + 2;
            if (At(i + 1) is "equ" or "neq" or "lss" or "leq" or "gtr" or "geq" or "==") return i + 3;
            return At(i).EndsWith("==", StringComparison.Ordinal) && At(i) != "==" || At(i + 1).StartsWith("==", StringComparison.Ordinal) ? i + 2 : At(i).Contains("==") ? i + 1 : 1;
        }

        /// <summary>„for %s in (a b) do sc stop %s”: what is run for each value, with the value in its place; „for /f %a in ('command') do …”: the command, and what is run with its output.</summary>
        private void Loop(Statement s, int at, int depth)
        {
            var loop = ShellText.For(s.Source, s.Words[at].To, out int read);
            if (!Spend(read / 4 + 1) || loop is null) return;
            if (loop.Command is not null) Cmd(loop.Command, depth + 1);
            if (loop.Items.Count == 0) Cmd(loop.Body, depth + 1);
            foreach (var item in loop.Items)
            {
                if (!Spend(loop.Body.Length / 4 + 4)) return;
                Cmd(loop.With(item), depth + 1);
            }
        }

        /// <summary>A service, a process or a value of the Run key that keeps a command for later.</summary>
        private static bool Plans(string name, List<string> args) => name switch
        {
            "sc" => args.Any(a => a.StartsWith("binpath=", StringComparison.OrdinalIgnoreCase)),
            "wmic" => args.Contains("create", StringComparer.OrdinalIgnoreCase),
            "reg" or "set-itemproperty" or "new-itemproperty" or "sp" => args.Any(a => a.Contains(@"\run", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };

        // ---- shells

        private void Nested(string name, Statement s, int at, Shell shell, Scope scope, int depth)
        {
            var rest = s.Words[(at + 1)..];
            if (name == "cmd")
            {
                for (int j = 0; j < rest.Count && rest[j].Value is { Length: > 0 } v && v[0] == '/'; j++)
                {
                    int cut = CommandSwitch(v);
                    if (cut < 0) continue;
                    // as written; PowerShell puts the quotation marks back around an argument with a space
                    Cmd(shell == Shell.PowerShell
                        ? string.Join(' ', rest.Skip(j + 1).SelectMany(w => Expand(w, scope)).Select(x => x.Contains(' ') ? $"\"{x}\"" : x).Prepend(v[cut..])).Trim()
                        : (rest[j].Raw.Length >= cut ? rest[j].Raw[cut..] : "") + s.Source[rest[j].To..s.To], depth + 1);
                    return;
                }
                if (rest.All(w => w.Value.StartsWith('/'))) FromPipe(s, Shell.Cmd, shell, scope, depth);
                return;
            }
            var args = shell == Shell.PowerShell ? rest.SelectMany(w => Expand(w, scope)).Select(x => Filled(x, scope)).ToList() : ShellText.Line(s.Source[s.Words[at].To..s.To]).ConvertAll(w => w.Value);
            var (encoded, command, reads) = PowerShellArguments(args);
            if (encoded is not null) Script(Decoded(encoded), depth + 1);
            else if (command is not null) Script(command, depth + 1);
            else if (reads) FromPipe(s, Shell.PowerShell, shell, scope, depth);
        }

        /// <summary>Where the command begins in „/c”, „/k”, „/r”, „/d/c” or „/cdir”; -1 for another switch.</summary>
        private static int CommandSwitch(string word)
        {
            for (int i = 0; i + 1 < word.Length; i++)
                if (word[i] == '/' && char.ToLowerInvariant(word[i + 1]) is 'c' or 'k' or 'r') return i + 2;
            return -1;
        }

        private static readonly string[] ParametersWithValue =
            ["executionpolicy", "ep", "inputformat", "if", "of", "configurationname", "configurationfile", "custompipename", "workingdirectory", "wd", "settingsfile", "encodedarguments", "ea",
             "windowstyle", "version", "outputformat", "psconsolefile"];

        /// <summary>What powershell.exe was told to run: any beginning of a parameter name counts („-enc”, „-e”), after „-”, „--”, „/” or a long dash. With nothing to run it reads commands from its input.</summary>
        internal static (string? Encoded, string? Command, bool Reads) PowerShellArguments(List<string> args)
        {
            for (int i = 0; i < args.Count; i++)
            {
                var a = args[i].Trim();
                if (a.Length == 0) continue;
                if (!IsDash(a[0]) && a[0] != '/') return (null, string.Join(' ', args.Skip(i)), false);   // the first word that is not a parameter starts the command
                var name = a[1..];
                if (name.Length > 0 && IsDash(name[0])) name = name[1..];
                if (name.Length == 0) return (null, null, true);
                bool Begins(string parameter, int least) => name.Length >= least && parameter.StartsWith(name, StringComparison.OrdinalIgnoreCase);
                if (Begins("encodedcommand", 1) || Begins("ec", 2)) return (i + 1 < args.Count ? args[i + 1] : null, null, false);
                if (Begins("command", 1) || Begins("commandwithargs", 8) || Begins("cwa", 3))
                    return i + 2 == args.Count && args[i + 1].Trim() == "-" ? (null, null, true) : (null, string.Join(' ', args.Skip(i + 1)), false);
                if (Begins("file", 1)) return (null, null, i + 1 < args.Count && args[i + 1].Trim() == "-");
                if (ParametersWithValue.Any(p => Begins(p, p.Length < 3 ? 2 : p[0] is 'w' or 'v' or 'o' or 'p' ? 1 : 2))) i++;
            }
            return (null, null, true);
        }

        private static bool IsDash(char c) => c is '-' or '\u2013' or '\u2014' or '\u2015';

        /// <summary>The whole text behind „-EncodedCommand” (Base64 of UTF-16, blanks allowed); a value cut at its end is read as far as it goes.</summary>
        private static string Decoded(string value)
        {
            var clean = new char[value.Length + 3];
            int n = 0;
            foreach (var c in value)
            {
                if (char.IsWhiteSpace(c)) continue;
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/')) break;
                clean[n++] = c;
            }
            if (n % 4 == 1) n--;
            while (n % 4 != 0) clean[n++] = '=';
            var bytes = Convert.FromBase64CharArray(clean, 0, n);
            return Cut(System.Text.Encoding.Unicode.GetString(bytes, 0, bytes.Length / 2 * 2));
        }

        /// <summary>„Start-Process sc.exe -ArgumentList 'stop','x'”: the program and its arguments, put together as the command line it becomes.</summary>
        private void StartProcess(Statement s, int at, Scope scope, int depth)
        {
            string program = "", next = "";
            var args = new List<string>();
            for (int i = at + 1; i < s.Words.Count; i++)
            {
                var w = s.Words[i];
                if (!w.Literal && IsParameter(w.Value))
                {
                    var p = w.Value[1..].TrimEnd(':').ToLowerInvariant();
                    next = p == "args" || "argumentlist".StartsWith(p, StringComparison.Ordinal) ? "a" : "filepath".StartsWith(p, StringComparison.Ordinal) ? "f"
                        : p.StartsWith("v", StringComparison.Ordinal) || p.StartsWith("wi", StringComparison.Ordinal) || p.StartsWith("wo", StringComparison.Ordinal) || p.StartsWith("c", StringComparison.Ordinal) || p.StartsWith("r", StringComparison.Ordinal) ? "x" : "";
                    continue;
                }
                var values = (w.Texts ?? (w.Inner is not null ? w.Inner.SelectMany(Values) : Expand(w, scope).SelectMany(v => v.Split(',')))).Select(v => Filled(v, scope)).ToList();
                if (next != "x")
                {
                    if (next == "f" || next.Length == 0 && program.Length == 0) program = values.FirstOrDefault() ?? "";
                    else args.AddRange(values);
                }
                next = w.Value.EndsWith(',') ? next : "";
            }
            var line = $"{(program.Contains(' ') ? $"\"{program}\"" : program)} {string.Join(' ', args)}".Trim();
            if (Reads(line, Shell.Line, depth + 1)) Started(line, "", "", depth + 1);
        }

        // ---- texts that are run

        /// <param name="reader">The shell that runs the text; null when it is not known.</param>
        private void Run(Statement s, int from, Shell? reader, Scope scope, int depth)
        {
            var texts = new List<string>();
            bool unknown = Texts(s, from, scope, texts, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            if (reader is not null && unknown) scope.RunsUnknown = true;
            if (texts.Count is > 1 and < 50) texts.Add(string.Concat(texts));   // 'Set-MpP' + 'reference …'
            foreach (var t in texts)
                if (reader == Shell.PowerShell) Script(Filled(t, scope), depth + 1);
                else Unknown(Filled(t, scope), depth + 1);
        }

        /// <summary>The texts in quotation marks of a statement, those of its variables and of the files it names; true when it also uses a variable this text does not explain.</summary>
        /// <param name="links">How many variables that hold a variable lead here.</param>
        private bool Texts(Statement s, int from, Scope scope, List<string> texts, HashSet<string> seen, int links)
        {
            bool unknown = false;
            if (links > MaxLinks) { _deeper = true; return true; }
            for (int i = from; i < s.Words.Count && Spend(4); i++)
            {
                var w = s.Words[i];
                if (i > 0 && Compares(s.Words[i - 1].Value)) continue;
                if (w.Texts is not null) texts.AddRange(w.Texts);
                if (scope.Files.TryGetValue(FileName(w.Value), out var kept)) texts.Add(kept);
                if (w.Inner is not null)
                    foreach (var x in w.Inner)
                        if (!IsMention(x, Shell.PowerShell)) unknown |= Texts(x, 0, scope, texts, seen, links);
                if (Variable(w.Texts is { Count: 1 } ? w.Texts[0] : w.Value) is not { } v || Automatic.Contains(v)) continue;
                if (!scope.Given.TryGetValue(v, out var given)) unknown = true;
                else if (seen.Add(v))
                    foreach (var g in given.TakeWhile(_ => Spend(1))) unknown |= Texts(g, 0, scope, texts, seen, links + 1);
            }
            return unknown;
        }

        /// <summary>The statements before the pipe that feeds this one, also when it stands in a block: „'…' | % { iex $_ }”.</summary>
        private static IEnumerable<Statement> Upstream(Statement s)
        {
            var at = s;
            while (at.Before is null && at.Parent is not null) at = at.Parent;
            int n = 0;
            for (var p = at.Before; p is not null && n++ < 10; p = p.Before) yield return p;
        }

        private void FromPipe(Statement s, Shell reader, Shell shell, Scope scope, int depth)
        {
            foreach (var p in Upstream(s))
                foreach (var text in Output(p, shell, scope))
                    if (reader == Shell.Cmd) Cmd(text, depth + 1);
                    else Script(text, depth + 1);
        }

        /// <summary>The text a statement writes out: the words of „echo”, or its texts in quotation marks. Worked out once: every shell behind a pipe asks for it again.</summary>
        /// <param name="inside">How many brackets stand around it.</param>
        private List<string> Output(Statement p, Shell shell, Scope scope, int inside = 0)
        {
            if (scope.Written.TryGetValue(p, out var known)) return known;
            if (inside > MaxLinks) { _deeper = true; return []; }
            if (!Spend(1)) return [];
            var texts = p.Group is null ? Written(p, shell, scope) : [string.Join('\n', p.Group.SelectMany(g => Output(g, shell, scope, inside + 1)))];
            if (!Spend(texts.Sum(t => t.Length / 8))) return [];
            return scope.Written[p] = texts;
        }

        private List<string> Written(Statement p, Shell shell, Scope scope)
        {
            var found = new List<string>();
            int echo = p.Words.FindIndex(w => !w.Literal && (Echoes.Contains(Name(w.Value)) || shell == Shell.Cmd && EchoEnd(w.Value) > 0));
            if (echo >= 0)
            {
                int glued = shell == Shell.Cmd ? EchoEnd(p.Words[echo].Value) : 0;
                found.Add(shell == Shell.PowerShell ? string.Join(' ', p.Words.Skip(echo + 1).SelectMany(w => w.Texts ?? Expand(w, scope)))
                    : ((glued > 0 ? p.Words[echo].Value[glued..] : "") + p.Source[p.Words[echo].To..p.To]).Replace("^", "").Trim());
                return found;
            }
            Texts(p, 0, scope, found, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            return found.ConvertAll(t => t.StartsWith("echo ", StringComparison.OrdinalIgnoreCase) ? t[5..] : t);
        }

        // ---- a script that is written and then run

        private void Keep(Statement s, Shell shell, Scope scope)
        {
            var texts = new List<string>();
            var file = s.File;
            if (file.Length > 0) texts = Output(s, shell, scope);
            else
            {
                int at = s.Words.FindIndex(w => !w.Literal && Writers.Contains(Name(w.Value)) || w.Inner is not null && w.Value.Contains("::writeall", StringComparison.OrdinalIgnoreCase));
                if (at < 0) return;
                file = s.Words.Skip(at).SelectMany(w => w.Texts ?? (w.Inner is not null ? w.Inner.SelectMany(Values) : [w.Value])).FirstOrDefault(IsScriptFile) ?? "";
                Texts(s, at, scope, texts, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                foreach (var p in Upstream(s)) texts.AddRange(Output(p, shell, scope));
            }
            if (!IsScriptFile(file) || texts.Count == 0) return;
            var name = FileName(file);
            var text = string.Join('\n', texts);
            scope.Written.Clear();   // what a statement writes out can come from a file
            if (!scope.Files.TryGetValue(name, out var before)) scope.Files[name] = Cut(text);
            else if (before.Length < MaxRead && Spend((before.Length + text.Length) / 16)) scope.Files[name] = Cut(before + "\n" + text);
        }

        private void RunsKept(Statement s, Scope scope, int depth)
        {
            if (scope.Files.Count == 0 || s.File.Length > 0 || s.Words.Any(w => !w.Literal && Name(w.Value) is var n && (Handlers.Contains(n) || Writers.Contains(n)) || w.Value.Contains("::writeall", StringComparison.OrdinalIgnoreCase))) return;
            for (int i = 0; i < s.Words.Count; i++)
            {
                var name = FileName(s.Words[i].Value);
                if (!scope.Files.TryGetValue(name, out var text) && !(i == 0 && (scope.Files.TryGetValue(name + ".bat", out text) || scope.Files.TryGetValue(name + ".cmd", out text)))) continue;
                if (!scope.Ran.Add(name)) continue;
                if (name.Contains(".ps", StringComparison.OrdinalIgnoreCase)) Script(text, depth + 1);
                else Cmd(text, depth + 1);
            }
        }

        private static bool IsScriptFile(string path) => ScriptEndings.Any(x => FileName(path).EndsWith(x, StringComparison.OrdinalIgnoreCase));
        private static string FileName(string path) => path.Trim(' ', '"', '\'', ')', '(', '&') is var p ? p[(p.LastIndexOfAny(['\\', '/', ' ', '\'']) + 1)..] : "";

        // ---- methods

        private void Method(Statement s, Word w, Scope scope, int depth)
        {
            var v = w.Value.ToLowerInvariant();
            if (v.Contains(".stop()") || v.Contains(".stopservice()") || v.Contains(".changestartmode()") && w.Raw.Contains("disabled", StringComparison.OrdinalIgnoreCase))
            {
                var named = Variable(w.Value) is not { } name ? w.Inner!.SelectMany(x => Names(x, scope))
                    : name is "_" or "psitem" ? Upstream(s).SelectMany(p => Names(p, scope))
                    : scope.Given.TryGetValue(name, out var given) ? given.TakeWhile(_ => Spend(1)).SelectMany(g => Names(g, scope)) : [];
                Tell(Stopped(named), s.Text);
            }
            // the method of Windows that empties a log („GlobalSession.ClearLog($_.LogName)”); the parameters are what stands in its bracket
            else if (v.Contains(".clearlog()"))
                Tell([new(ProtectionAct.LogCleared, "", w.Inner!.SelectMany(x => x.Words).Take(1).Select(x => x.Value.Split(',')[0]).ToList())], s.Text);
            else if (v.Contains("setvalue()"))
                foreach (var x in w.Inner!)
                {
                    var parts = string.Join(' ', x.Words.Select(p => p.Value)).Split(',', StringSplitOptions.TrimEntries);
                    for (int i = 0; i + 1 < parts.Length && Spend(parts[0].Length / 4 + 4); i++) Tell(Registry(parts[0], parts[i], Number(parts[i + 1])), s.Text);
                }
            else if (RunMethods.Any(v.Contains))
                Run(s, 0, v.Contains(".create()") && !v.Contains("scriptblock") || v.Contains("start()") || v.Contains(".run()") || v.Contains(".exec()") || v.Contains(".shellexecute()") ? null : Shell.PowerShell, scope, depth);
        }

        // ---- the words of a command

        /// <param name="named">The words name a log: a variable that got the output of a command („foreach ($l in (wevtutil el))”) stays as written, for the words of that command name none.</param>
        private (List<string> Args, List<string> Raw) Arguments(Statement s, int from, Scope scope, bool named)
        {
            var (args, raw) = (new List<string>(), new List<string>());
            foreach (var w in s.Words.Skip(from))
            {
                // Set-MpPreference @p, with $p = @{ DisableRealtimeMonitoring = $true }
                if (!w.Literal && w.Inner is null && w.Value.StartsWith('@') && scope.Given.TryGetValue(w.Value[1..], out var table))
                {
                    foreach (var x in table.TakeWhile(_ => Spend(1)).SelectMany(t => t.Words).TakeWhile(_ => Spend(1)).Where(t => t.Inner is not null).SelectMany(t => t.Inner!).Where(x => x.Targets.Count == 1).TakeWhile(_ => Spend(20)))
                    {
                        args.Add("-" + x.Targets[0].Trim('"', '\'')); raw.Add(args[^1]);
                        foreach (var value in Values(x)) { args.Add(value); raw.Add(value); }
                    }
                }
                else if (Variable(w.Value) is { } v && scope.Given.TryGetValue(v, out var given) && !(named && given.TakeWhile(_ => Spend(1)).Any(g => g.Words.Count != 1 || g.Words[0].Inner is not null)))
                    foreach (var value in Expand(w, scope)) { args.Add(value); raw.Add(value); }
                else
                {
                    args.Add(w.Inner is null ? w.Value : w.Raw);
                    raw.Add(w.Inner is null && w.Texts is null ? w.Value : w.Raw);
                }
            }
            return (args, raw);
        }

        /// <summary>The services a command is given: by its own words or, when those name none, through the pipe („Get-Service x | Stop-Service”, „… | % { Stop-Service $_ }”).</summary>
        private IEnumerable<ProtectionAct?> Services(Statement s, int at, Scope scope)
        {
            bool own = false, fed = false;
            for (int i = at + 1; i < s.Words.Count; i++)
            {
                var w = s.Words[i];
                fed |= Variable(w.Value) is "_" or "psitem" or "input";   // „'x' | % { sc.exe stop $_ }”
                if (IsParameter(s.Words[i - 1].Value) && s.Words[i - 1].Value.StartsWith("-ex", StringComparison.OrdinalIgnoreCase)) continue;   // -Exclude
                if (IsParameter(w.Value) && !w.Literal)
                {
                    if (w.Value.IndexOf(':') is > 0 and var colon) foreach (var n in w.Value[(colon + 1)..].Split(',')) yield return Kept(n);
                    continue;
                }
                // the value of another parameter („-StartupType Disabled”) names no service: the one that comes through the pipe is meant
                own |= Variable(w.Value) is not ("_" or "psitem" or "input")
                       && !(i > at + 1 && Operator(s.Words[i - 1].Value) is { } p && Settings.Any(x => p.StartsWith(x, StringComparison.Ordinal)));
                foreach (var n in w.Inner is not null ? w.Inner.SelectMany(x => Names(x, scope)) : Expand(w, scope).SelectMany(v => v.Split(',')).TakeWhile(_ => Spend(4)).Select(Kept)) yield return n;
            }
            if (own && !fed) yield break;
            foreach (var p in Upstream(s))
                foreach (var n in Names(p, scope)) yield return n;
        }

        /// <summary>How the parameters begin that say something else than which service: -StartupType, -Status, -MethodName, -Arguments, -ComputerName, -Credential, -Description.</summary>
        private static readonly string[] Settings = ["st", "me", "ar", "co", "cr", "des"];

        /// <summary>The protected services an expression picks, without those it leaves out („-ne 'x'”).</summary>
        private IEnumerable<ProtectionAct?> Names(Statement s, Scope scope)
        {
            for (int i = 0; i < s.Words.Count && Spend(4); i++)
            {
                if (i > 0 && Operator(s.Words[i - 1].Value) is { } op && (op.StartsWith("not", StringComparison.Ordinal) || op is "ne" or "exclude")) continue;
                var w = s.Words[i];
                if (w.Inner is not null)
                    foreach (var x in w.Inner)
                        foreach (var n in Names(x, scope)) yield return n;
                foreach (var value in Expand(w, scope))
                    if (Spend(value.Length + 8))
                        foreach (var n in Named(value)) yield return n;
            }
        }

        private IEnumerable<string> Values(Statement s) =>
            s.Words.SelectMany(w => w.Texts ?? (w.Inner is not null ? w.Inner.SelectMany(Values) : [w.Value])).TakeWhile(_ => Spend(4));

        /// <summary>The word, or what its variable was given earlier in the same text.</summary>
        private IEnumerable<string> Expand(Word w, Scope scope) =>
            Variable(w.Value) is { } v && scope.Given.TryGetValue(v, out var given) ? given.TakeWhile(_ => Spend(1)).SelectMany(Values) : [w.Value];

        /// <summary>A text with the variables in it filled in, where this text gives them a value.</summary>
        private string Filled(string text, Scope scope)
        {
            if (scope.Given.Count == 0 || !text.Contains('$') || !Spend(text.Length)) return text;
            var sb = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '$' && Variable(text[i..Math.Min(text.Length, i + 80)]) is { } v && scope.Given.TryGetValue(v, out var given) && sb.Length < MaxRead)
                {
                    var between = "";
                    foreach (var value in given.TakeWhile(_ => Spend(1)).SelectMany(Values))
                    {
                        if (sb.Length >= MaxRead || !Spend(value.Length)) break;
                        sb.Append(between).Append(value);
                        between = " ";
                    }
                    i = text.IndexOf(v, i, StringComparison.OrdinalIgnoreCase) + v.Length - 1;
                    if (i + 1 < text.Length && text[i + 1] == '}') i++;
                }
                else sb.Append(text[i]);
            }
            return sb.ToString();
        }

        /// <summary>The variable a word begins with („$x”, „$script:x”, „${x}”, „$x.Name”), null for another word or a variable of the environment.</summary>
        private static string? Variable(string word)
        {
            if (word.Length < 2 || word[0] != '$') return null;
            int from = word[1] == '{' ? 2 : 1, to = from;
            while (to < word.Length && (char.IsLetterOrDigit(word[to]) || word[to] is '_' or ':')) to++;
            var name = word[from..to];
            if (name.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) return null;
            name = name[(name.LastIndexOf(':') + 1)..];
            return name.Length == 0 ? null : name.ToLowerInvariant();
        }

        private static readonly HashSet<string> Automatic =
            new(["true", "false", "null", "_", "psitem", "input", "psscriptroot", "home", "host", "pid", "pwd", "executioncontext", "error", "matches", "myinvocation", "psversiontable", "profile"], StringComparer.OrdinalIgnoreCase);

        /// <summary>The name of an operator or parameter in small letters, without the „c” and „i” of „-cmatch” and „-imatch”; null for another word.</summary>
        private static string? Operator(string word)
        {
            if (!IsParameter(word)) return null;
            var p = word[1..].TrimEnd(':').ToLowerInvariant();
            return p.Length > 1 && p[0] is 'c' or 'i' && (Comparisons.Contains(p[1..]) || p.AsSpan(1).StartsWith("not")) ? p[1..] : p;
        }

        /// <summary>After these a text is what is looked for or a description, not a command.</summary>
        private static readonly HashSet<string> Comparisons =
            ["match", "like", "contains", "in", "eq", "ne", "replace", "split", "notmatch", "notlike", "notcontains", "notin", "pattern", "simplematch", "message", "description", "body", "subject", "title"];

        private static bool Compares(string word) => Operator(word) is { } op && Comparisons.Contains(op);
    }
}
