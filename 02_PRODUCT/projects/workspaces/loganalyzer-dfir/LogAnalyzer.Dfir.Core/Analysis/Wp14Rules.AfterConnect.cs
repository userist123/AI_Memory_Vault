using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

public enum AfterConnectKind { Execution, FileTouched, Download }

/// <summary>One event in the window around a medium connection, with its score (higher = more likely related to the medium).</summary>
public sealed record AfterConnectItem(DateTimeOffset WhenUtc, AfterConnectKind Kind, string What, string User, int Score, string Source, TimelineEvent Event)
{
    public string KindText => Kind switch { AfterConnectKind.Execution => "execuție", AfterConnectKind.FileTouched => Wp14Rules.IsFileTrace(Event) ? "urmă despre un fișier" : "fișier creat", _ => "descărcare" };
    public string Text => $"{LogAnalyzer.Dfir.Language.CaseClock.At(WhenUtc)} · {KindText} · {What}" + (User.Length > 0 ? $" · {User}" : "") + $" · {Source} (scor {Score})";
}

/// <summary>What followed one connection of a medium: the scored and capped events, how many were excluded as other users' activity, and the session user.</summary>
public sealed record AfterConnectWindow(string Serial, DateTimeOffset ConnectUtc, string SessionUser, IReadOnlyList<AfterConnectItem> Items, int Candidates, int ExcludedOtherUsers)
{
    public bool Capped => Candidates > Items.Count;
    /// <summary>Every event of the window, shown or not: two overlapping windows hold the same event, which is counted once.</summary>
    public IReadOnlyList<TimelineEvent> CandidateEvents { get; init; } = [];
    internal IReadOnlyList<AfterConnectItem> CandidateItems { get; init; } = [];
    public string Heading =>
        $"Conectare {LogAnalyzer.Dfir.Language.CaseClock.At(ConnectUtc)} (sesiune: {(SessionUser.Length > 0 ? SessionUser : "utilizator necunoscut")}): " +
        $"{LogAnalyzer.Dfir.Language.RoText.CountFem(Candidates, "înregistrare", "înregistrări")} între −10 min și +2 h" + (Capped ? $", afișate primele {Items.Count} după scor" : "") +
        (ExcludedOtherUsers > 0 ? $"; {ExcludedOtherUsers} excluse (alți utilizatori sau conturi de sistem)" : "") + ".";
}

/// <summary>
/// E5 "Ce a urmat după conectare": for each connection of a medium, the program executions (Prefetch, Security 4688, Sysmon 1), the files touched (LNK,
/// Jump Lists, Sysmon 11) and the downloads in the window −10 min … +2 h, scored (on the medium's drive letter, soon after the connection, same user) and
/// capped. When the user of the interactive session open at the connection is known, other users' and system accounts' activity is excluded. Proximity in
/// time is association, never proof that the medium caused the activity.
/// </summary>
public static class AfterConnect
{
    public static readonly TimeSpan Before = TimeSpan.FromMinutes(10), After = TimeSpan.FromHours(2);
    public const int Cap = 25;

    private static readonly HashSet<string> SystemAccounts = new(StringComparer.OrdinalIgnoreCase) { "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "ANONYMOUS LOGON", "-" };

    public static string Bare(string account)
    {
        var a = account.Trim();
        var i = a.LastIndexOf('\\');
        return i >= 0 ? a[(i + 1)..] : a;
    }

    /// <summary>The single interactive (2, 10, 11) session user open at <paramref name="atUtc"/>; "" when none or more than one.</summary>
    public static string SessionUserAt(IReadOnlyList<TimelineEvent> events, DateTimeOffset atUtc)
    {
        var open = new Dictionary<string, (string User, DateTimeOffset From)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in events.Where(e => T(e) is { } t && t <= atUtc && Ev(e, "Security", 4624, 4634, 4647)).OrderBy(e => T(e)))
        {
            var id = F(e, "TargetLogonId", "LogonId");
            if (e.EventId == "4624")
            {
                var user = F(e, "TargetUserName");
                if (user.Length == 0 || PlainPhrases.IsStationAccount(user, e.Host, F(e, "TargetUserSid")) || SystemAccounts.Contains(user)) continue;   // a name ending in $ is kept unless it is this computer's own (round-2 review)
                if (F(e, "LogonType") is not ("2" or "10" or "11")) continue;
                open[id.Length > 0 ? id : Guid.NewGuid().ToString()] = (user, T(e)!.Value);
            }
            else if (id.Length > 0) open.Remove(id);
        }
        var users = open.Values.Select(v => v.User).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return users.Count == 1 ? users[0] : "";
    }

    /// <summary>Scores and caps the events around one connection. <paramref name="driveLetter"/> is "E" or "E:" ("" = unknown).</summary>
    public static AfterConnectWindow Window(IReadOnlyList<TimelineEvent> events, string serial, DateTimeOffset connectUtc, string? sessionUser = null, string driveLetter = "")
    {
        sessionUser ??= SessionUserAt(events, connectUtc);
        var letter = driveLetter.Trim().TrimEnd(':', '\\');
        var prefix = letter.Length == 1 ? letter + @":\" : "";
        var items = new List<AfterConnectItem>();
        int excluded = 0;
        foreach (var e in events)
        {
            // a shortcut's event time is the target's write time: the window is judged by when it was used; unknown use = not „after the connection”
            if (Wp14Rules.UsedAt(e) is not { } t || t < connectUtc - Before || t > connectUtc + After) continue;
            var (kind, what, source) = Classify(e);
            if (kind is null || what.Length == 0) continue;
            var user = Bare(e.User.Length > 0 ? e.User : F(e, "SubjectUserName", "TargetUserName", "User", "UserName"));
            if (sessionUser.Length > 0 && user.Length > 0)
            {
                bool system = PlainPhrases.IsStationAccount(user, e.Host) || SystemAccounts.Contains(user);
                if (system || !user.Equals(Bare(sessionUser), StringComparison.OrdinalIgnoreCase)) { excluded++; continue; }
            }
            int score = kind == AfterConnectKind.Download ? 2 : 3;
            if (prefix.Length > 0 && what.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) score += 4;
            if (t >= connectUtc && t <= connectUtc.AddMinutes(15)) score += 2;
            if (t < connectUtc) score -= 2;
            if (sessionUser.Length > 0 && user.Length > 0) score += 1;
            items.Add(new AfterConnectItem(t, kind.Value, what, user, score, source, e));
        }
        var shown = items.OrderByDescending(i => i.Score).ThenBy(i => i.WhenUtc).Take(Cap).OrderBy(i => i.WhenUtc).ToList();
        return new AfterConnectWindow(serial, connectUtc, sessionUser, shown, items.Count, excluded) { CandidateEvents = items.Select(i => i.Event).ToList(), CandidateItems = items };
    }

    private static (AfterConnectKind? Kind, string What, string Source) Classify(TimelineEvent e)
    {
        if (e.Source == "Prefetch") return (AfterConnectKind.Execution, e.Path.Length > 0 ? e.Path : e.Process, "Prefetch");
        if (LogAnalyzer.Dfir.FileSystem.PcaLaunchParser.IsStart(e)) return (AfterConnectKind.Execution, e.Path, "PCA");
        if (Ev(e, "Security", 4688)) return (AfterConnectKind.Execution, F(e, "NewProcessName").Length > 0 ? F(e, "NewProcessName") : e.Process, "Security 4688");
        if (Ev(e, Sysmon, 1)) return (AfterConnectKind.Execution, F(e, "Image").Length > 0 ? F(e, "Image") : e.Process, "Sysmon 1");
        if (Ev(e, Sysmon, 11)) return (AfterConnectKind.FileTouched, F(e, "TargetFilename").Length > 0 ? F(e, "TargetFilename") : e.Path, "Sysmon 11");
        if (e.Source is "LNK" or "JumpList") return (AfterConnectKind.FileTouched, e.Path, e.Source == "LNK" ? "scurtătură LNK" : "Jump List");
        if (e.Source == "BrowserDownload") return (AfterConnectKind.Download, e.Path, Wp14Rules.Unfinished(e) is { Length: > 0 } how ? "istoric browser, " + how : "istoric browser");
        return (null, "", "");
    }

    /// <summary>Detail lines for the medium page (Centru medii) from an analysed timeline: one heading per connection, then its events.</summary>
    public static IReadOnlyList<string> DetailLines(IReadOnlyList<TimelineEvent> events, string serial, int maxConnections = 5)
    {
        var norm = LogAnalyzer.Dfir.Registers.MediaRegister.NormalizeSerial(serial);
        bool Asked(Wp14Rules.Observed o) => o.Serial.Equals(norm, StringComparison.OrdinalIgnoreCase);
        var sticks = new Wp14Rules.StationMedia(events, new RecordStations(events));
        if (!sticks.All.Any(Asked)) return ["Ce a urmat după conectare: suportul nu apare în cronologia analizată (rulați „Colectează tot” sau o investigație)."];
        var lines = new List<string>();
        foreach (var (host, w) in sticks.Each().SelectMany(s => s.Media.Where(Asked).SelectMany(m => Wp14Rules.AfterConnectWindows(s.Events, m)).Select(w => (s.Host, w))).Take(maxConnections))
        {
            lines.Add((host.Length > 0 ? $"Pe calculatorul {host}. " : "") + w.Heading);
            lines.AddRange(w.Items.Select(i => "  • " + i.Text));
        }
        if (lines.Count == 0) lines.Add(sticks.Unplaced.Any(o => Asked(o) && Wp14Rules.Connections(o).Count > 0)
            ? "Ce a urmat după conectare: probele nu arată pe care dintre calculatoarele din caz a fost conectat acest suport."
            : "Ce a urmat după conectare: nicio oră de conectare citită pentru acest suport.");
        return lines;
    }
}

public static partial class Wp14Rules
{
    internal const string AfterConnectRuleId = "MEDIA-AFTER-CONNECT";

    private static readonly HashSet<string> KernelProcesses = new(StringComparer.OrdinalIgnoreCase) { "Registry", "MemCompression", "Memory Compression", "System", "Secure System", "System Idle Process", "vmmem", "vmmemWSL" };

    private static bool IsWindowsOwn(string path)
    {
        var p = path.Replace('/', '\\');
        // the kernel's own processes have no file on disk: Registry, MemCompression, System, Secure System (lab WS02: "a pornit programul Registry")
        if (!p.Contains('\\') && KernelProcesses.Contains(p.Trim())) return true;
        return p.Contains("\\Windows\\", StringComparison.OrdinalIgnoreCase) || p.Contains("\\Program Files", StringComparison.OrdinalIgnoreCase) || p.Contains("\\ProgramData\\Microsoft\\", StringComparison.OrdinalIgnoreCase)
            || PlainPhrases.Leaf(p).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>MEDIA-AFTER-CONNECT in plain words: at most 5 programs and 5 files of the user (Windows' own left out), named as they were; the link is only in time.</summary>
    internal static string AfterConnectStory(string stick, IReadOnlyList<AfterConnectWindow> windows)
    {
        var items = windows.SelectMany(w => w.Items).OrderByDescending(i => i.Score).ToList();
        List<string> Names(AfterConnectKind k, bool traces = false) => items.Where(i => i.Kind == k && !IsWindowsOwn(i.What) && IsFileTrace(i.Event) == traces).Select(i => PlainPhrases.Leaf(i.What)).Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).Select(PlainPhrases.Q).ToList();
        var programs = Names(AfterConnectKind.Execution); var files = Names(AfterConnectKind.FileTouched); var downloads = Names(AfterConnectKind.Download);
        // a shortcut or a recent files list names a file, it does not prove the opening (tester P3-7)
        var traced = Names(AfterConnectKind.FileTouched, traces: true);
        var traces = traced.Count == 0 ? "" : TracesStory(items.Where(i => IsFileTrace(i.Event) && traced.Contains(PlainPhrases.Q(PlainPhrases.Leaf(i.What)), StringComparer.OrdinalIgnoreCase)).Select(i => i.Event).ToList(),
            $"{(traced.Count == 1 ? "fișierul" : "fișierele")} {PlainPhrases.List(traced)}", traced.Count);
        var parts = new List<string>();
        if (programs.Count > 0) parts.Add($"a pornit {(programs.Count == 1 ? "programul" : "programele")} {PlainPhrases.List(programs)}");
        if (files.Count > 0) parts.Add($"a creat {(files.Count == 1 ? "fișierul" : "fișierele")} {PlainPhrases.List(files)}");
        if (downloads.Count > 0) parts.Add($"a descărcat {PlainPhrases.List(downloads)}");
        var moment = windows.Count == 0 ? "" : windows.Count == 1 ? $" ({PlainMoment(windows[0].ConnectUtc)})"
            : $" (prima dintre conectările urmate de activitate: {PlainMoment(windows[0].ConnectUtc)}, ultima: {PlainMoment(windows[^1].ConnectUtc)})";
        var after = $"după ce a fost conectat stick-ul {PlainPhrases.Q(stick)}{moment}";
        // nothing of the user: a whole clause of its own (capital letter, no account needed); otherwise the account's actions come first and need the subject
        if (parts.Count == 0 && traces.Length > 0) return $"După ce a fost conectat stick-ul {PlainPhrases.Q(stick)}{moment}, {traces}; legătura cu conectarea este doar în timp";
        return parts.Count == 0 ? $"După ce a fost conectat stick-ul {PlainPhrases.Q(stick)}{moment}, pe calculator au mai fost doar activități ale Windows; nimic al utilizatorului nu a putut fi legat de stick"
            : PlainPhrases.List(parts) + " " + after + (traces.Length > 0 ? "; " + traces : "") + "; legătura este doar în timp și nu dovedește că aceste lucruri au de-a face cu stick-ul";
    }

    internal static IEnumerable<AfterConnectWindow> AfterConnectWindows(IReadOnlyList<TimelineEvent> events, Observed m)
    {
        // arrivals only: a removal is not a connection, and nothing „follows the connection” of it
        foreach (var c in Connections(m)) yield return AfterConnect.Window(events, m.Serial, c.ConnectUtc, null, m.Letter);
    }

    /// <summary>How many things the records tell: the same kind and file name at most two minutes apart is one (a start written by Security and by Prefetch; tester P3-19).</summary>
    internal static int Facts(IEnumerable<AfterConnectItem> records)
    {
        int n = 0;
        foreach (var g in records.GroupBy(i => (i.Kind, PlainPhrases.Leaf(i.What).ToLowerInvariant())))
        {
            DateTimeOffset? last = null;
            foreach (var t in g.Select(i => i.WhenUtc).Order())
            {
                if (last is null || t - last > TimeSpan.FromMinutes(2)) n++;
                last = t;
            }
        }
        return n;
    }

    /// <summary>One MEDIA-AFTER-CONNECT finding per medium whose connections were followed by activity; linked both ways to the medium's own findings.</summary>
    internal static void AfterConnectFindings(Ctx c, List<Finding> o)
    {
        // what followed a connection is looked for on the computer of that connection only
        foreach (var (host, events, m) in c.Sticks.Each().SelectMany(s => s.Media.Where(m => m.Serial.Length > 0).Select(m => (s.Host, s.Events, m))))
        {
            var windows = AfterConnectWindows(events, m).Where(w => w.Items.Count > 0).ToList();
            if (windows.Count == 0) continue;
            var letterPrefix = m.Letter.Length > 0 ? m.Letter.TrimEnd(':') + @":\" : "\0";
            bool execFromMedium = windows.SelectMany(w => w.Items).Any(i => i.Kind == AfterConnectKind.Execution && i.What.StartsWith(letterPrefix, StringComparison.OrdinalIgnoreCase));
            var desc = $"Ce a urmat după conectarea suportului {m.Serial}{(host.Length > 0 ? $" pe calculatorul {host}" : "")}: " + string.Join(" ", windows.Take(6).Select(w =>
                           w.Heading + " " + string.Join("; ", w.Items.Take(10).Select(i => i.Text)) + (w.Items.Count > 10 ? $"; și încă {w.Items.Count - 10}." : "."))) +
                       (windows.Count > 6 ? $" (și încă {LogAnalyzer.Dfir.Language.RoText.Count(windows.Count - 6, "conectare", "conectări")}, vezi pagina suportului)." : "") +
                       " Scorul crește pentru căi de pe litera suportului, pentru evenimentele din primele 15 minute și pentru utilizatorul sesiunii; scade pentru cele dinaintea conectării.";
            if (host.Length > 0) desc += " Cazul are date de pe mai multe calculatoare: sunt luate doar înregistrările care spun că sunt de pe acesta; cele care nu își spun calculatorul (Prefetch, scurtături, descărcări) nu sunt în această listă.";
            var untimed = events.Count(e => e.Source is "LNK" or "JumpList" && UsedAt(e) is null && e.Path.StartsWith(letterPrefix, StringComparison.OrdinalIgnoreCase));
            if (untimed > 0) desc += $" Ora folosirii nu este cunoscută pentru {LogAnalyzer.Dfir.Language.RoText.Count(untimed, "urmă", "urme")} de fișier de pe litera suportului (Jump List personalizată): nu {(untimed == 1 ? "este" : "sunt")} în această listă.";
            var shownItems = windows.SelectMany(w => w.Items).OrderByDescending(i => i.Score).Take(15).ToList();
            // from the connection to the last use: a shortcut counts with the hour at which it was used, never with that of the last change of its document (review R19B, 4)
            var seen = windows.SelectMany(w => w.Items).Select(i => i.WhenUtc).Append(windows[0].ConnectUtc).OrderBy(t => t).ToList();
            var outside = shownItems.Where(i => !Between(i.Event, seen[0], seen[^1])).Select(i => i.Event).ToList();
            desc += OtherHour(outside);
            // the connection itself is a proof of the finding: its record has the hour with which „Când” begins
            var connected = ArrivalRecord(m, windows[0].ConnectUtc).Select(e => Ref(e, $"conectarea suportului {m.Serial}"));
            var id = c.NextId();
            var records = windows.SelectMany(w => w.CandidateItems).DistinctBy(i => i.Event, ReferenceEqualityComparer.Instance).ToList();
            var facts = Facts(records);
            var title = $"Ce a urmat după conectarea suportului {m.Serial}: {LogAnalyzer.Dfir.Language.RoText.Count(facts, "fapt asociat în timp", "fapte asociate în timp")}" +
                        (facts == records.Count ? "" : $" ({LogAnalyzer.Dfir.Language.RoText.Count(records.Count, "înregistrare", "înregistrări")})");
            var related = o.Where(f => f.RuleId.StartsWith("MEDIA", StringComparison.Ordinal) && f.RuleId != AfterConnectRuleId &&
                                       (f.Title.Contains(m.Serial, StringComparison.OrdinalIgnoreCase) || f.Description.Contains(m.Serial, StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var f in related)
            {
                f.RelatedFindingIds.Add(id);
                f.RecommendedNextSteps.Add($"Verificați și constatarea „{title}” (între 10 minute înainte și 2 ore după conectări).");
            }
            o.Add(new Finding
            {
                FindingId = id, RuleId = AfterConnectRuleId,
                Title = title,
                Severity = execFromMedium ? Sev(c, Severity.Medium) : Severity.Low,
                Category = c.FindingCategory, Classification = Classification.Correlated, Confidence = Confidence.Low,
                FirstSeenUtc = seen[0], LastSeenUtc = seen[^1], Host = host,
                User = string.Join(", ", windows.Select(w => w.SessionUser).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)),
                PlainWhat = AsDevice(m, AfterConnectStory(PlainName(Kind(m)), windows)),
                Description = desc,
                ClassificationReason = "Asociere în timp între ora conectării (Partition/Diagnostic 1006 sau registrul USB) și programele pornite, urmele despre fișiere, fișierele create și descărcările din fereastră.",
                SemanticType = SemanticType.Observation,
                RelatedFindingIds = related.Select(f => f.FindingId).ToList(),
                SupportingEvidence = [.. connected, .. shownItems.Where(i => !outside.Contains(i.Event)).Select(i => Ref(i.Event, i.Text))],
                AlternativeExplanations =
                [
                    "Apropierea în timp nu dovedește legătura: activitatea putea avea loc și fără suport.",
                    "Când utilizatorul sesiunii nu este cunoscut, evenimentele altor conturi nu pot fi excluse.",
                ],
            });
        }
    }
}
