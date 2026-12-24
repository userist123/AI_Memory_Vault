using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// „Lipsește: …” only for what is really not in the case. The rule catalogue has one fixed text per rule; here each part of it that the case can answer (the parent process, the command line,
/// the account, the hash, a trace that the program ran, the runs of the task, the tool's own logs) is looked up in the timeline for the program of the finding, and left out when it is there.
/// Runs after <see cref="FindingContract.Enrich"/>, which writes the fixed texts. A part no rule can check stays as it is.
/// </summary>
public static class MissingEvidenceCheck
{
    /// <summary>What one part of a fixed text asks for.</summary>
    internal enum Ask { Nothing, Parent, CommandLine, Account, Hash, Ran, RanBefore, Prefetch, TaskRuns, TaskCreated, TaskChanged, ServiceRuns, ServiceInstall, ToolLogs, LaterLogon, Medium, RanOther, ScriptBlock, LaunchSeen, Children, SmbSource, Connections, OthersConnections }

    /// <summary>One part of a fixed text; <paramref name="Instead"/> is what is still missing when the case answers the question ("" = nothing).</summary>
    internal sealed record Part(string Text, Ask Ask = Ask.Nothing, string Instead = "");

    /// <summary>A fixed text cut into its parts. <see cref="Whole"/> with nothing answered is the text of the catalogue, letter by letter (a test holds them together).</summary>
    internal sealed record Fixed(string Open, string Close, string Last, params Part[] Parts)
    {
        public string Whole => Say(_ => false);

        public string Say(Func<Ask, bool> inCase)
        {
            var left = Parts.Select(p => p.Ask != Ask.Nothing && inCase(p.Ask) ? p.Instead : p.Text).Where(t => t.Length > 0).ToList();
            if (left.Count == 0) return "";
            var said = left.Count == 1 ? left[0] : string.Join(", ", left.Take(left.Count - 1)) + Last + left[^1];
            return Open.Length > 0 ? Open + said + Close : RoText.Capitalize(said) + Close;
        }
    }

    private static Fixed Text(params Part[] parts) => new("", ".", ", ", parts);
    private static Fixed And(params Part[] parts) => new("", ".", " și ", parts);
    private static Part P(string text, Ask ask = Ask.Nothing, string instead = "") => new(text, ask, instead);
    /// <summary>Said beside the connections that the case has, when none of them names the program of the finding (the firewall's log names no program).</summary>
    private static Part NotOfThisProgram => P("", Ask.OthersConnections, "ce conexiuni a deschis chiar acest program (jurnalele cu conexiuni din caz nu îl numesc)");

    /// <summary>The fixed texts the case can disprove (the others name things that are never in a case: contents, approvals, other computers).</summary>
    internal static readonly IReadOnlyList<Fixed> Known =
    [
        new("Dovada directă a legăturii (", ").", ", ", P("proces părinte", Ask.Parent), P("linie de comandă", Ask.CommandLine)),
        Text(P("dacă fișierul a rulat înainte de detecție (Prefetch, BAM, EVTX 4688)", Ask.RanBefore)),
        Text(P("pornirile serviciului (System 7036)", Ask.ServiceRuns), P("Prefetch pentru binar", Ask.Prefetch), P("semnătura binarului")),
        Text(P("instalarea (System 7045)", Ask.ServiceInstall), P("pornirile (7036)", Ask.ServiceRuns), P("semnătura binarului")),
        And(P("rulările activității planificate (TaskScheduler 200/201)", Ask.TaskRuns), P("Prefetch pentru executabil", Ask.Prefetch)),
        new("", ".", " sau ", P("rulările activității planificate (TaskScheduler 200/201)", Ask.TaskRuns), P("Prefetch pentru executabil", Ask.Prefetch)),
        Text(P("rulările activității planificate (TaskScheduler 200/201)", Ask.TaskRuns)),
        Text(P("dovada că intrarea a rulat (Prefetch, BAM)", Ask.Ran, "dovada că programul a fost pornit de această intrare (că programul a rulat se vede în probe)")),
        Text(P("dovada că fișierul a rulat (Prefetch, BAM, EVTX 4688)", Ask.Ran)),
        Text(P("dovada că ținta a rulat (Prefetch, BAM, EVTX 4688)", Ask.Ran)),
        Text(P("istoricul rulărilor (Prefetch, BAM)", Ask.Ran), P("originea fișierului")),
        Text(P("conținutul scriptului (PowerShell 4104)"), P("linia de comandă (4688)", Ask.CommandLine)),
        And(P("procesul părinte (4688 / Sysmon 1, Prefetch, BAM)", Ask.Parent), P("contul care a pornit PowerShell", Ask.Account)),
        Text(P("autentificări reușite ulterioare (4624) de la aceeași adresă", Ask.LaterLogon)),
        Text(P("artefacte de execuție (Prefetch, BAM, 4688, Sysmon 1)", Ask.Ran), P("jurnalele propriei unelte", Ask.ToolLogs), P("conexiunile de rețea", Ask.Connections), NotOfThisProgram),
        Text(P("jurnalele propriei unelte (sesiuni, parteneri)", Ask.ToolLogs), P("conexiunile de rețea", Ask.Connections), NotOfThisProgram, P("contul care a pornit-o", Ask.Account)),
        Text(P("hash-ul și semnătura programului", Ask.Hash, "semnătura programului"), P("linia de comandă", Ask.CommandLine), P("contul (Prefetch nu îl conține)", Ask.Account), P("suportul de pe care a rulat", Ask.Medium)),
        Text(P("urme de execuție ale țintei (Prefetch, 4688)", Ask.Ran), P("hash-ul și semnătura țintei", Ask.Hash, "semnătura țintei"), P("cine a creat intrarea")),
        Text(P("urme de execuție pentru ținta scurtăturii (Prefetch, Security 4688, Sysmon 1)", Ask.Ran), P("conținutul folderului ascuns"), P("celelalte stații pe care a fost folosit suportul")),
        Text(P("linia de comandă completă (auditul cu linia de comandă)", Ask.CommandLine), P("procesul părinte", Ask.Parent), P("sesiunea de autentificare")),
        Text(P("dovada că programul țintă a fost pornit prin redirecționare (Prefetch)", Ask.Ran, "dovada că pornirea s-a făcut prin redirecționare (că depanatorul a rulat se vede în probe)")),
        Text(P("dovada că programul a pornit la autentificare (Prefetch)", Ask.RanOther, "dovada că programul a fost pornit la intrarea în cont (că a rulat se vede în probe)")),
        And(P("jurnalele PowerShell/Operational (4103/4104) pentru ora", Ask.ScriptBlock), P("Prefetch"), P("contul real care a pornit sesiunea")),
        Text(P("procesul pornit de serviciu (4688 / Sysmon 1)", Ask.Children), P("hash-ul binarului", Ask.Hash), P("stația sursă a conexiunii SMB", Ask.SmbSource)),
        Text(P("PowerShell 4104 / 4688 cu linia de comandă din același moment", Ask.LaunchSeen), P("istoricul browserului (pagina momeală)"), P("conexiunile la adresa din comandă")),
    ];

    /// <summary>The same for the texts that the rules write themselves (<see cref="Correlation"/>, <see cref="Wp11Rules"/>).</summary>
    internal static readonly IReadOnlyList<Fixed> OfRules =
    [
        new("", ".", " sau ", P("rulări ale activității planificate: TaskScheduler/Operational (200/201)", Ask.TaskRuns), P("Prefetch pentru executabil", Ask.Prefetch)),
        Text(P("crearea activității: Security 4698 sau TaskScheduler 106", Ask.TaskCreated)),
        Text(P("rulările activității: TaskScheduler 200/201", Ask.TaskRuns)),
        Text(P("modificarea activității: Security 4702 sau TaskScheduler 140", Ask.TaskChanged)),
        And(P("instalarea (System 7045)", Ask.ServiceInstall), P("pornirile (7036), semnătura binarului", Ask.ServiceRuns, "semnătura binarului")),
        // of a remote access tool whose own log is in the case (Wp11Rules.Tools; review R16B, 7)
        Text(P("conexiunile de rețea ale uneltei", Ask.Connections), NotOfThisProgram),
        And(P("conexiunile de rețea ale uneltei", Ask.Connections), NotOfThisProgram, P("contul care a pornit-o", Ask.Account)),
    ];

    internal const string ChainText = "Dovada legăturii dintre pași (proces părinte, hash comun).";

    private static readonly Dictionary<string, Fixed> ByText = Known.Concat(OfRules).ToDictionary(k => k.Whole, StringComparer.Ordinal);

    private static readonly Regex ProgramRx = new(@"(?:[A-Za-z]:|\\VOLUME\{[0-9a-fA-F-]+\}|\\Device\\HarddiskVolume\d+)\\[^""<>|*?\r\n,;]{1,240}?\.(?:exe|com|scr|dll|ps1|vbs|js|bat|cmd|msi|hta)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    private sealed record Start(TimelineEvent Event, string Image, string Parent, bool CommandLine, bool Hash, string User);

    private sealed class Case
    {
        public readonly Dictionary<string, List<Start>> Starts = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<(string Path, DateTimeOffset? At, bool Prefetch)>> Runs = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Hashed = new(StringComparer.OrdinalIgnoreCase), TaskRuns = new(StringComparer.OrdinalIgnoreCase), TasksCreated = new(StringComparer.OrdinalIgnoreCase), TasksChanged = new(StringComparer.OrdinalIgnoreCase), Services = new(StringComparer.OrdinalIgnoreCase),
            Installed = new(StringComparer.OrdinalIgnoreCase), Tools = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, DateTimeOffset> LastLogon = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<(string, string), TimelineEvent> Cited = [];
        public readonly List<string> Scripts = [];
        /// <summary>The time each log with allowed connections covers, and the programs that opened them.</summary>
        public readonly Dictionary<string, (DateTimeOffset From, DateTimeOffset To)> Connections = new(StringComparer.Ordinal);
        public readonly HashSet<string> Connected = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Corrects the lists of the findings in place.</summary>
    public static void Correct(IReadOnlyList<Finding> findings, IReadOnlyList<TimelineEvent> timeline)
    {
        var mine = findings.Where(f => f.MissingEvidence.Any(m => m == ChainText || ByText.ContainsKey(m))).ToList();
        if (mine.Count == 0) return;
        var byId = findings.GroupBy(f => f.FindingId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var c = Look(timeline, mine.Concat(mine.SelectMany(f => f.RelatedFindingIds).Select(id => byId.GetValueOrDefault(id)).OfType<Finding>()));
        foreach (var f in mine)
        {
            var said = f.MissingEvidence.Select(m => m == ChainText ? Chain(f, byId, c) : ByText.TryGetValue(m, out var k) ? k.Say(a => InCase(a, f, c, timeline)) : m).Where(m => m.Length > 0).Distinct().ToList();
            f.MissingEvidence.Clear();
            f.MissingEvidence.AddRange(said);
        }
    }

    private static Case Look(IReadOnlyList<TimelineEvent> timeline, IEnumerable<Finding> cited)
    {
        var c = new Case();
        var wanted = cited.SelectMany(f => f.SupportingEvidence).Select(e => (e.EvidenceId, e.Locator)).ToHashSet();
        foreach (var e in timeline)
        {
            if (wanted.Contains((e.EvidenceId, e.Locator))) c.Cited.TryAdd((e.EvidenceId, e.Locator), e);
            if (OutsideConnections.Read(e) is { } row && e.Time.Utc is { } seen)
            {
                c.Connections[row.Log] = c.Connections.TryGetValue(row.Log, out var span) ? (seen < span.From ? seen : span.From, seen > span.To ? seen : span.To) : (seen, seen);
                if (row.Program.Length > 0) c.Connected.Add(row.Program);
                continue;
            }
            string F(string k) => e.Fields.TryGetValue(k, out var v) ? v.Trim() : "";
            static string Told(string v) => v is "-" ? "" : v;
            bool security = Wp11Rules.Ev(e, "Security", 4688), sysmon = Wp11Rules.Ev(e, Wp11Rules.Sysmon, 1);
            if (security || sysmon)
            {
                var image = F(security ? "NewProcessName" : "Image");
                if (image.Length == 0) continue;
                var s = new Start(e, image, Told(F(security ? "ParentProcessName" : "ParentImage")), Told(F("CommandLine")).Length > 0, Told(F("Hashes")).Length > 0, Told(F(security ? "SubjectUserName" : "User")));
                Add(c.Starts, Leaf(image), s);
                Add(c.Runs, Leaf(image), (image, e.Time.Utc, false));
                if (s.Hash) c.Hashed.Add(Key(image));
            }
            else if (e.Source is "Prefetch" or "BAM" or "UserAssist" || PcaLaunchParser.IsStart(e))
            {
                var name = e.Source == "Prefetch" && e.Process.Length > 0 ? e.Process : e.Path.Length > 0 ? e.Path : e.Process;
                if (name.Length > 0) Add(c.Runs, Leaf(name), (e.Path.Length > 0 ? e.Path : name, e.Time.Utc, e.Source == "Prefetch"));
            }
            else if (Wp11Rules.Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) c.Scripts.Add(F("ScriptBlockText"));
            else if (e.Source == "Amcache" && e.Path.Length > 0 && (F("SHA1").Length > 0 || F("Sha1").Length > 0 || F("FileId").Length > 0)) c.Hashed.Add(Key(e.Path));
            else if (Wp11Rules.Ev(e, "Microsoft-Windows-TaskScheduler/Operational", 200, 201)) c.TaskRuns.Add(F("TaskName").Trim('\\'));
            else if (Wp11Rules.Ev(e, "Security", 4698) || Wp11Rules.Ev(e, "Microsoft-Windows-TaskScheduler/Operational", 106)) c.TasksCreated.Add(F("TaskName").Trim('\\'));
            else if (Wp11Rules.Ev(e, "Security", 4702) || Wp11Rules.Ev(e, "Microsoft-Windows-TaskScheduler/Operational", 140)) c.TasksChanged.Add(F("TaskName").Trim('\\'));
            else if (Wp11Rules.Ev(e, "System", 7036)) { c.Services.Add(F("param1")); if (F("ServiceName").Length > 0) c.Services.Add(F("ServiceName")); }
            else if (Wp11Rules.Ev(e, "System", 7045)) c.Installed.Add(F("ServiceName"));
            else if (Wp11Rules.Ev(e, "Security", 4624) && F("IpAddress") is { Length: > 1 } ip && e.Time.Utc is { } at && (!c.LastLogon.TryGetValue(ip, out var last) || at > last)) c.LastLogon[ip] = at;
            else if (e.Source.StartsWith("Artifact:", StringComparison.Ordinal)) c.Tools.Add(e.Source[9..]);
        }
        return c;
    }

    private static void Add<T>(Dictionary<string, List<T>> map, string key, T value) { if (!map.TryGetValue(key, out var l)) map[key] = l = []; l.Add(value); }

    private static string Leaf(string path) => WinPath.GetFileName(path.Trim().Trim('"'));

    /// <summary>The path without its drive or volume: Prefetch names the volume, the event log the drive letter.</summary>
    private static string Key(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        var m = Regex.Match(p, @"^(?:\\\\[?.]\\)?(?:[A-Za-z]:|\\VOLUME\{[0-9a-fA-F-]+\}|\\Device\\HarddiskVolume\d+)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);
        return (m.Success ? p[m.Length..] : p).ToLowerInvariant();
    }

    private static IEnumerable<TimelineEvent> CitedBy(Finding f, Case c) => f.SupportingEvidence.Select(e => c.Cited.GetValueOrDefault((e.EvidenceId, e.Locator))).OfType<TimelineEvent>();

    /// <summary>The programs a finding is about: the one it names, else those in the records it cites.</summary>
    private static List<string> Programs(Finding f, Case c)
    {
        var named = new[] { f.File, f.Process }.Where(x => x.Length > 0 && Leaf(x).Contains('.')).ToList();
        if (named.Count > 0) return named;
        var o = new List<string>();
        foreach (var e in CitedBy(f, c))
        {
            if (Wp11Rules.Ev(e, "Security", 4688)) { o.Add(e.Fields.GetValueOrDefault("NewProcessName") ?? ""); continue; }
            if (Wp11Rules.Ev(e, Wp11Rules.Sysmon, 1)) { o.Add(e.Fields.GetValueOrDefault("Image") ?? ""); continue; }
            if (e.Source is "Prefetch" or "BAM" or "UserAssist" or "Amcache" or "ShimCache" or "SRUM" || PcaLaunchParser.IsStart(e)) { o.Add(e.Path.Length > 0 ? e.Path : e.Process); continue; }
            foreach (var v in e.Fields.Values.Where(v => v.Length is > 6 and < 16_384 && v.Contains('\\')))
                foreach (Match m in ProgramRx.Matches(v)) o.Add(m.Value);
        }
        return o.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    /// <summary>The same program: the same path, or (when one side has only the name) the same name at the time of the finding.</summary>
    private static bool Same(string program, string path, Finding f, DateTimeOffset? at)
    {
        if (!Leaf(program).Equals(Leaf(path), StringComparison.OrdinalIgnoreCase)) return false;
        if (program.Contains('\\') && path.Contains('\\')) return Key(program) == Key(path);
        var margin = TimeSpan.FromMinutes(5);
        return at is not { } t || (f.FirstSeenUtc ?? f.LastSeenUtc) is not { } first || (t >= first - margin && t <= (f.LastSeenUtc ?? first) + margin);
    }

    private static bool InCase(Ask ask, Finding f, Case c, IReadOnlyList<TimelineEvent> timeline)
    {
        List<string> programs = ask is Ask.LaterLogon or Ask.ToolLogs or Ask.TaskRuns or Ask.TaskCreated or Ask.TaskChanged or Ask.ServiceRuns or Ask.ServiceInstall ? [] : Programs(f, c);
        List<Start> Started() => programs.SelectMany(p => c.Starts.GetValueOrDefault(Leaf(p))?.Where(s => Same(p, s.Image, f, s.Event.Time.Utc)) ?? []).ToList();
        IEnumerable<(string Path, DateTimeOffset? At, bool Prefetch)> Ran() => programs.SelectMany(p => c.Runs.GetValueOrDefault(Leaf(p))?.Where(r => Same(p, r.Path, f, r.At)) ?? []);
        // several programs (a burst of commands): the part is in the case only when every start has it
        bool All(Func<Start, bool> has) => Started() is { Count: > 0 } s && s.GroupBy(x => Key(x.Image)).All(g => g.Any(has));
        switch (ask)
        {
            case Ask.Parent: return All(s => s.Parent.Length > 0);
            case Ask.CommandLine: return All(s => s.CommandLine);
            case Ask.Account: return f.User.Length > 0 || All(s => s.User.Length > 0);
            case Ask.Hash: return programs.Count > 0 && programs.All(p => c.Hashed.Contains(Key(p)));
            case Ask.Ran: return Ran().Any();
            // the session's own programs run at every logon: their trace says nothing about the entry
            case Ask.RanOther: return !programs.Any(p => Leaf(p).Equals("userinit.exe", StringComparison.OrdinalIgnoreCase) || Leaf(p).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) && Ran().Any();
            // the very line of the history is in a script block of the log
            case Ask.ScriptBlock:
                return CitedBy(f, c).Select(e => (e.Fields.GetValueOrDefault("RawLine") ?? "").Trim()).Where(l => l.Length >= 20).ToList() is { Count: > 0 } lines
                       && lines.All(l => c.Scripts.Any(s => s.Contains(l, StringComparison.OrdinalIgnoreCase)));
            // the rule itself cites the script block or the process start it found after the entry
            case Ask.LaunchSeen: return CitedBy(f, c).Any(e => Wp11Rules.Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104) || Wp11Rules.Ev(e, "Security", 4688) || Wp11Rules.Ev(e, Wp11Rules.Sysmon, 1));
            case Ask.Children: return programs.Count > 0 && c.Starts.Values.SelectMany(s => s).Any(s => s.Parent.Length > 0 && programs.Any(p => Same(p, s.Parent, f, s.Event.Time.Utc)));
            case Ask.SmbSource: return CitedBy(f, c).Any(e => Wp11Rules.Ev(e, "Security", 5145) && (e.Fields.GetValueOrDefault("IpAddress") ?? "").Trim() is { Length: > 1 });
            case Ask.Prefetch: return Ran().Any(r => r.Prefetch);
            case Ask.Connections: return HasConnections(f, c);
            case Ask.OthersConnections: return HasConnections(f, c) && !programs.Any(p => c.Connected.Contains(Leaf(p)));
            case Ask.RanBefore: return (f.FirstSeenUtc ?? f.LastSeenUtc) is { } detected && Ran().Any(r => r.At is { } t && t <= detected);
            case Ask.TaskRuns: return TaskNames(f, c).Any(c.TaskRuns.Contains);
            case Ask.TaskCreated: return TaskNames(f, c).Any(c.TasksCreated.Contains);
            case Ask.TaskChanged: return TaskNames(f, c).Any(c.TasksChanged.Contains);
            case Ask.ServiceRuns: return Names(f, c, "ServiceName", "param1", "DisplayName").Any(c.Services.Contains);
            case Ask.ServiceInstall: return Names(f, c, "ServiceName").Any(c.Installed.Contains);
            case Ask.LaterLogon: return f.Ip.Length > 0 && c.LastLogon.TryGetValue(f.Ip, out var logon) && (f.FirstSeenUtc is not { } from || logon >= from);
            case Ask.ToolLogs:
                return new[] { "AnyDesk", "TeamViewer", "RustDesk", "ScreenConnect", "Splashtop", "Atera" }.Any(t => f.Title.Contains(t, StringComparison.OrdinalIgnoreCase) && c.Tools.Any(x => x.StartsWith(t, StringComparison.OrdinalIgnoreCase)));
            case Ask.Medium:
                return (f.FirstSeenUtc ?? f.LastSeenUtc) is { } when && programs.Select(CopyCommands.Letter).FirstOrDefault(l => l.Length > 0) is { } letter && Wp14Rules.MediumAt(timeline, letter, when, f.Host) is not null;
            default: return false;
        }
    }

    /// <summary>A log with allowed connections covers the time of the finding (any such log, for a finding without a time).</summary>
    private static bool HasConnections(Finding f, Case c)
    {
        var margin = TimeSpan.FromMinutes(5);
        return (f.FirstSeenUtc ?? f.LastSeenUtc) is not { } first ? c.Connections.Count > 0
            : c.Connections.Values.Any(s => s.From - margin <= (f.LastSeenUtc ?? first) && s.To + margin >= first);
    }

    private static IEnumerable<string> Names(Finding f, Case c, params string[] fields) =>
        CitedBy(f, c).SelectMany(e => fields.Select(k => e.Fields.GetValueOrDefault(k) ?? "")).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tasks a finding is about, by their path in the scheduler (the record of the event, the definition or the registry each names it in its own field).</summary>
    private static IEnumerable<string> TaskNames(Finding f, Case c) => Names(f, c, "TaskName", "TaskUri", "TaskPath").Select(n => n.Trim('\\')).Where(n => n.Length > 0);

    /// <summary>One step of the chain that the case ties to another by the parent process: who started what, and the record that says so.</summary>
    internal sealed record StepLink(string Parent, string Child, TimelineEvent Event);

    /// <summary>The links that are in the case, and whether they tie every step of the chain to the others (then nothing is missing).</summary>
    private static (List<StepLink> Links, bool Every) Links(Finding chain, IReadOnlyDictionary<string, Finding> byId, Case c)
    {
        var steps = chain.RelatedFindingIds.Select(id => byId.GetValueOrDefault(id)).OfType<Finding>().Select(s => (Step: s, Programs: Programs(s, c))).ToList();
        var group = Enumerable.Range(0, steps.Count).ToArray(); // the steps tied together carry the same number
        var o = new List<StepLink>();
        for (int i = 0; i < steps.Count; i++)
            foreach (var p in steps[i].Programs)
                foreach (var s in c.Starts.GetValueOrDefault(Leaf(p))?.Where(s => s.Parent.Length > 0 && Same(p, s.Image, steps[i].Step, s.Event.Time.Utc)) ?? [])
                {
                    var from = Enumerable.Range(0, steps.Count).Where(j => j != i && steps[j].Programs.Any(q => Leaf(q).Equals(Leaf(s.Parent), StringComparison.OrdinalIgnoreCase) && (!q.Contains('\\') || Key(q) == Key(s.Parent)))).ToList();
                    foreach (var j in from) { int was = group[j]; for (int k = 0; k < group.Length; k++) if (group[k] == was) group[k] = group[i]; }
                    if (from.Count > 0 && !o.Any(l => l.Child.Equals(Leaf(s.Image), StringComparison.OrdinalIgnoreCase) && l.Parent.Equals(Leaf(s.Parent), StringComparison.OrdinalIgnoreCase)))
                        o.Add(new(Leaf(s.Parent), Leaf(s.Image), s.Event));
                }
        return (o, steps.Count == chain.RelatedFindingIds.Count && group.Distinct().Count() == 1);
    }

    private static string Chain(Finding chain, IReadOnlyDictionary<string, Finding> byId, Case c)
    {
        var (links, every) = Links(chain, byId, c);
        if (links.Count == 0) return ChainText;
        if (every) return ""; // no step is left without its link
        var told = links.Take(3).Select(l => $"„{l.Child}” a fost pornit de „{l.Parent}” ({(l.Event.EventId == "1" ? "Sysmon 1" : "Security 4688")}, {l.Event.Locator})");
        return $"Dovada legăturii pentru ceilalți pași (proces părinte, hash comun). Legătura care este în probe: {string.Join("; ", told)}{(links.Count > 3 ? $"; și încă {links.Count - 3}" : "")}.";
    }
}
