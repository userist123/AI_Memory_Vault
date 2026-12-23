using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// One service or scheduled task seen from several views (installation / creation event, registry or XML definition, live snapshot) is ONE finding only when
/// every fact the views tell is the same: host, name, every action with its arguments, and, where both views carry them, ServiceDll, account and start type.
/// What a joined view told stays readable in the kept finding. Two views of the same rank are two events and stay two findings (except a System 7045 with the
/// Security 4697 of the same installation, and the actions of one stored task definition). Findings that differ say so.
/// Registry, definition files and the live snapshot read the same configuration: they are not independent sources, and confidence is never raised.
/// </summary>
public static class SameObjectMerge
{
    private enum Kind { Service, Task, Run }

    private const string TitleMark = "pot scrie: ";
    private const string Joined = "Același obiect", Differ = "Vederile diferă:";
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(500);
    private static readonly Regex UserSid = new(@"-?S-1-5-21(?:-\d+){3,4}$", RegexOptions.CultureInvariant, Limit);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant, Limit);

    /// <summary>One command of a service or task. Null arguments = the source does not tell them (a task start event names only the program).</summary>
    private sealed record Command(string Program, string? Arguments);

    /// <param name="Partial">The source tells only part of the definition (a snapshot reads the first action of a task).</param>
    /// <param name="Definition">The stored task definition the finding is one action of; its findings are one view, not several.</param>
    /// <param name="Channel">"7045" or "4697" for a service installation event, else empty.</param>
    private sealed record View(Finding Finding, Kind Kind, int Rank, string Name, string Host, List<Command> Actions, string Shown, bool Partial,
                               string Dll, string Account, string Start, string Installer, string Definition, string Channel);

    /// <summary>The two records of one installation are written within this time of each other.</summary>
    private static readonly TimeSpan OneInstallation = TimeSpan.FromSeconds(10);

    public sealed record Result(List<Finding> Findings, int Merged);

    private static (Kind Kind, int Rank, string Label)? Of(string ruleId) => ruleId switch
    {
        "PERSIST-SERVICE-USERPATH" => (Kind.Service, 0, "evenimentul de instalare"),
        "PERSIST-SERVICE-CONFIG" => (Kind.Service, 1, "registrul (SYSTEM)"),
        "LIVE-SERVICE-USERPATH" => (Kind.Service, 2, "fotografia stării live"),
        "PERSIST-TASK" => (Kind.Task, 0, "evenimentul de creare"),
        "PERSIST-TASK-CONFIG" => (Kind.Task, 1, "definiția stocată (XML sau cache-ul din registru)"),
        "LIVE-TASK-USERPATH" => (Kind.Task, 2, "fotografia stării live"),
        "PERSIST-RUNKEY-USERPATH" => (Kind.Run, 1, "registrul"),
        "LIVE-AUTORUN-USERPATH" => (Kind.Run, 2, "fotografia stării live"),
        _ => null,
    };

    public static Result Merge(IReadOnlyList<Finding> all, IEnumerable<TimelineEvent> events)
    {
        var wanted = all.Where(f => Of(f.RuleId) is not null).SelectMany(f => f.SupportingEvidence).Select(r => (r.EvidenceId, r.Locator)).ToHashSet();
        if (wanted.Count == 0) return new([.. all], 0);
        var list = events as IReadOnlyCollection<TimelineEvent> ?? events.ToList();
        var rows = list.Where(e => wanted.Contains((e.EvidenceId, e.Locator))).ToLookup(e => (e.EvidenceId, e.Locator));
        // every action of each stored task definition, not only the one a finding points at
        var definitions = list.Where(e => e.Source is "ScheduledTask" or "TaskCache").ToLookup(DefinitionKey);
        var views = all.Select(f => Read(f, rows, definitions)).OfType<View>().ToList();

        var replaced = new Dictionary<Finding, Finding>(ReferenceEqualityComparer.Instance);
        var dropped = new Dictionary<string, string>(StringComparer.Ordinal);
        var drop = new HashSet<Finding>(ReferenceEqualityComparer.Instance);
        // the domain of the station, as most of its own events name it: „PC1” and „PC1.<that domain>” are one computer
        var domain = list.Select(e => e.Host).Where(h => h.IndexOf('.') > 0 && !System.Net.IPAddress.TryParse(h, out _))
            .GroupBy(h => h[(h.IndexOf('.') + 1)..], StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        string HostOf(View v) => domain is not null && v.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase) && v.Host.IndexOf('.') == v.Host.Length - domain.Length - 1
            ? v.Host[..v.Host.IndexOf('.')].ToLowerInvariant() : v.Host.ToLowerInvariant();
        foreach (var named in views.GroupBy(v => (v.Kind, v.Name)))
        {
            var hosts = named.Select(HostOf).Where(h => h.Length > 0).Distinct().ToList();
            // a view without a host (the snapshot) belongs to the only host there is; with several it is not known which, so it stays alone
            foreach (var onHost in named.GroupBy(v => v.Host.Length > 0 ? HostOf(v) : hosts.Count == 1 ? hosts[0] : ""))
            {
                var ordered = onHost.OrderBy(v => v.Rank).ThenBy(v => v.Finding.FirstSeenUtc ?? DateTimeOffset.MaxValue).ToList();
                // several ServiceDll behind one command: a view that tells none cannot be said to be any of them
                var ambiguous = ordered.Where(v => v.Dll.Length > 0).GroupBy(Key).Where(g => g.Select(v => v.Dll).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
                var groups = new List<List<View>>();
                foreach (var v in ordered)
                {
                    var same = v.Actions.Count == 0 ? null : groups.FirstOrDefault(g => g.All(m => SameObject(m, v, ambiguous.Contains(Key(v)))) && RankFree(g, v));
                    if (same is null) groups.Add([v]); else same.Add(v);
                }
                foreach (var group in groups)
                {
                    // Run values of several hives belong to several users: they are merged with the snapshot by LiveFindingMerger, not here
                    if (group.Count > 1 && group[0].Kind != Kind.Run) Join(group, replaced, dropped, drop);
                }
                var seen = groups.Where(g => g[0].Actions.Count > 0).ToList();
                // two users with the same Run value are not a difference
                if (seen.Count < 2 || seen[0][0].Kind == Kind.Run && seen.Select(g => Key(g[0])).Distinct().Count() < 2) continue;
                foreach (var g in seen)
                {
                    var here = replaced.GetValueOrDefault(g[0].Finding) ?? g[0].Finding;
                    // two records that tell the same facts at different times are not a difference
                    var unlike = seen.Where(o => o != g && !SameFacts(g[0], o[0])).ToList();
                    if (unlike.Count == 0) continue;
                    var others = string.Join("; ", unlike.Take(5).Select(o => $"{Facts(o[0])} în {Of(o[0].Finding.RuleId)!.Value.Label}"));
                    if (unlike.Count > 5) others += $"; și încă {unlike.Count - 5}";
                    here.Limitations = [.. here.Limitations.Where(l => !l.StartsWith(Differ, StringComparison.Ordinal)),
                        $"{Differ} aici programul este {Facts(g[0])}, dar același nume apare și cu {others}. Sunt păstrate ca înregistrări separate; diferența trebuie verificată."];
                }
            }
        }
        if (drop.Count == 0) return new([.. all], 0);
        var result = all.Where(f => !drop.Contains(f)).Select(f => replaced.GetValueOrDefault(f) ?? f).ToList();
        foreach (var f in result.Where(f => f.RelatedFindingIds.Any(dropped.ContainsKey)))
        {
            var ids = f.RelatedFindingIds.Select(id => dropped.GetValueOrDefault(id) ?? id).Where(id => id != f.FindingId).Distinct().ToList();
            f.RelatedFindingIds.Clear();
            f.RelatedFindingIds.AddRange(ids);
        }
        return new(result, drop.Count);
    }

    private static void Join(List<View> group, Dictionary<Finding, Finding> replaced, Dictionary<string, string> dropped, HashSet<Finding> drop)
    {
        // of the two records of one installation, 4697 is kept: it names who installed
        var keep = group.OrderBy(v => v.Rank).ThenByDescending(v => v.Installer.Length > 0).ThenByDescending(v => v.Finding.Severity).First().Finding;
        var rest = group.Where(v => v.Finding != keep).Select(v => v.Finding).ToList();
        var severity = group.Max(v => v.Finding.Severity);
        var primary = severity > keep.Severity ? keep.WithSeverity(severity, "Gravitatea este cea mai mare dintre vederile unite ale aceluiași obiect.") : keep;
        foreach (var other in rest)
        {
            drop.Add(other);
            if (other.FindingId.Length > 0) dropped[other.FindingId] = primary.FindingId;
            foreach (var r in other.SupportingEvidence)
                if (!primary.SupportingEvidence.Contains(r)) primary.SupportingEvidence.Add(r);
            foreach (var l in other.Limitations.Where(l => !l.StartsWith(Joined, StringComparison.Ordinal) && !l.StartsWith(Differ, StringComparison.Ordinal)))
                if (!primary.Limitations.Contains(l)) primary.Limitations = [.. primary.Limitations, l];
            // what the dropped view told (program, arguments, account, time) is a second proof: it stands among the details, never under „Ce NU dovedește” (tester P3-15)
            var when = other.FirstSeenUtc is { } t ? $", cu ora {LogAnalyzer.Dfir.Language.CaseClock.At(t)}" : "";
            var told = string.Join(" — ", new[] { LogAnalyzer.Dfir.Language.PlainStory.LowerFirst(other.PlainWhat), other.Description, other.User.Length > 0 ? "contul: " + other.User : "" }.Where(x => x.Length > 0));
            var from = string.Join(", ", other.SupportingEvidence.Select(r => r.EvidenceId).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).Take(3));
            // a task that Windows hides from its lists is said to be so in the sentence, wherever that was read
            bool hidden = primary.RuleId == "PERSIST-TASK" && other.RuleId == "PERSIST-TASK-CONFIG" && other.Title.StartsWith("Activitate planificată ascunsă", StringComparison.Ordinal) && !primary.PlainWhat.Contains("ascuns", StringComparison.Ordinal);
            primary = FindingCopy.With(primary, hidden ? primary.PlainWhat.Replace("”, care rulează singură", "” (ascunsă), care rulează singură", StringComparison.Ordinal) : null,
                $"{primary.Description} {LogAnalyzer.Dfir.Language.RoText.Capitalize(Of(other.RuleId)!.Value.Label)}{(from.Length > 0 ? $" ({from})" : "")} confirmă{when}: {Correlation.Visible(told)}{(told.EndsWith('.') ? "" : ".")}");
            foreach (var c in other.ContradictingEvidence)
                if (!primary.ContradictingEvidence.Contains(c)) primary.ContradictingEvidence.Add(c);
            primary.AuditTrail = [.. primary.AuditTrail, new FindingAuditEntry("finding.merged", "LogAnalyzer", $"{other.RuleId} {other.FindingId} -> {primary.RuleId} {primary.FindingId}", DateTimeOffset.UtcNow)];
        }
        // the labels also of views an earlier run of this step already joined (its trace is in the audit trail)
        var labels = group.Select(v => v.Finding.RuleId)
            .Concat(primary.AuditTrail.Where(a => a.Step == "finding.merged").Select(a => a.Detail.Split(' ')[0]))
            .Select(rule => Of(rule)?.Label).OfType<string>().Distinct().ToList();
        primary.Limitations = [.. primary.Limitations.Where(l => !l.StartsWith(Joined, StringComparison.Ordinal)),
            $"{Joined} (nume și program: „{Correlation.Visible(group[0].Shown)}”) este văzut în: {string.Join(", ", labels)}; este o singură constatare, cu referințele tuturor. " +
            "Registrul, definițiile și fotografia stării live citesc aceeași configurație: nu sunt surse independente."];
        if (primary != keep) replaced[keep] = primary;
    }

    private static bool SameFacts(View a, View b) =>
        SameObject(a, b, false) && (a.Installer.Length == 0 || b.Installer.Length == 0 || a.Installer.Equals(b.Installer, StringComparison.OrdinalIgnoreCase));

    private static string Key(View v) => string.Join('\n', v.Actions.Select(a => a.Program + " " + a.Arguments).Order(StringComparer.Ordinal).Distinct());

    private static bool SameObject(View a, View b, bool ambiguousDll)
    {
        static bool Agrees(string x, string y) => x.Length == 0 || y.Length == 0 || x == y;
        // a user id and a user name cannot be compared with each other
        bool accounts = Agrees(a.Account, b.Account) || a.Account.StartsWith("s-1-", StringComparison.Ordinal) != b.Account.StartsWith("s-1-", StringComparison.Ordinal);
        if (!accounts || !Agrees(a.Start, b.Start) || (ambiguousDll ? a.Dll != b.Dll : !Agrees(a.Dll, b.Dll))) return false;
        static bool Within(View part, View whole) => part.Actions.All(x => whole.Actions.Any(y => x.Program == y.Program && (x.Arguments is null || y.Arguments is null || x.Arguments == y.Arguments)));
        return (a.Partial || Within(b, a)) && (b.Partial || Within(a, b)) && (!a.Partial || !b.Partial || Within(a, b) || Within(b, a));
    }

    /// <summary>A second view of a rank the group already has is a second event.</summary>
    private static bool RankFree(List<View> group, View v)
    {
        var same = group.Where(m => Ranks(m).Contains(v.Rank)).ToList();
        if (same.Count == 0) return true;
        if (v.Definition.Length > 0 && same.All(m => m.Definition == v.Definition)) return true;
        return v.Channel.Length > 0 && same is [var one] && one.Channel.Length > 0 && one.Channel != v.Channel
            && one.Finding.FirstSeenUtc is { } x && v.Finding.FirstSeenUtc is { } y && (x - y).Duration() <= OneInstallation;
    }

    /// <summary>The rank of the view and of the views an earlier run of this step already joined into it.</summary>
    private static IEnumerable<int> Ranks(View v) => v.Finding.AuditTrail.Where(a => a.Step == "finding.merged")
        .Select(a => Of(a.Detail.Split(' ')[0])?.Rank).OfType<int>().Append(v.Rank);

    private static string Facts(View v)
    {
        var facts = new List<string> { $"„{Correlation.Visible(v.Shown)}”" };
        if (v.Dll.Length > 0) facts.Add($"ServiceDll „{Correlation.Visible(v.Dll)}”");
        if (v.Account.Length > 0) facts.Add($"contul „{Correlation.Visible(v.Account)}”");
        if (v.Start.Length > 0) facts.Add("pornire " + v.Start switch { "auto" => "automată", "manual" => "manuală", _ => "dezactivată" });
        if (v.Installer.Length > 0) facts.Add($"instalat de „{Correlation.Visible(v.Installer)}”");
        if (v.Rank == 0 && v.Finding.FirstSeenUtc is { } t) facts.Add("la " + LogAnalyzer.Dfir.Language.CaseClock.At(t));
        return string.Join(", ", facts);
    }

    private static string DefinitionKey(TimelineEvent e) => $"{e.Source}|{e.EvidenceId}|{e.Task.Trim().TrimStart('\\').ToLowerInvariant()}";

    private static View? Read(Finding f, ILookup<(string, string), TimelineEvent> rows, ILookup<string, TimelineEvent> definitions)
    {
        if (Of(f.RuleId) is not { } of) return null;
        var events = f.SupportingEvidence.SelectMany(r => rows[(r.EvidenceId, r.Locator)]).ToList();
        string name;
        var first = f.SupportingEvidence.Count > 0 ? f.SupportingEvidence[0].Locator : "";
        if (f.RuleId == "LIVE-TASK-USERPATH") name = first.StartsWith("Tasks[", StringComparison.Ordinal) && first.EndsWith(']') ? first[6..^1] : "";
        else name = f.Title.IndexOf(TitleMark, StringComparison.Ordinal) is var at and >= 0 ? f.Title[(at + TitleMark.Length)..] : "";
        if (of.Kind == Kind.Task) name = UserSid.Replace(name.Trim(), "").Replace('/', '\\').Trim('\\');
        if (name.Length == 0) return null;

        // the arguments live in the parsed fields, not in the finding's File
        var commands = new List<(string Text, bool ArgumentsKnown)>();
        bool partial = false;
        string dll = "", account = "", start = "", installer = "", definition = "", channel = "";
        if (f.RuleId == "PERSIST-TASK")
        {
            var contents = events.Select(e => Field(e, "TaskContent")).Where(x => x.Length > 0).ToList();
            commands.AddRange(contents.SelectMany(TaskCommands).Select(c => (c, true)));
            account = contents.Select(x => Element(Element(x, "Principals"), "UserId")).FirstOrDefault(x => x.Length > 0) ?? "";
            if (commands.Count == 0)
            {
                commands.AddRange(events.Select(e => Field(e, "ActionName")).Where(c => c.Length > 0).Select(c => (c, false)));
                partial = true;
            }
        }
        else if (f.RuleId == "PERSIST-TASK-CONFIG")
        {
            var own = events.FirstOrDefault(e => e.Source is "ScheduledTask" or "TaskCache");
            if (own is not null)
            {
                definition = DefinitionKey(own);
                commands.AddRange(definitions[definition].Select(e => Field(e, "Command").Length > 0 ? Quoted(Field(e, "Command")) + " " + Field(e, "Arguments")
                        : Field(e, "ComClassId").Length > 0 ? "handler-COM " + Field(e, "ComClassId") : "").Where(c => c.Length > 0).Select(c => (c, true)));
                account = Field(own, "UserId");
            }
            if (commands.Count == 0) { commands.Add((Quoted(f.File), false)); partial = true; }
        }
        else if (of.Kind == Kind.Service)
        {
            var own = f.RuleId == "PERSIST-SERVICE-CONFIG" ? events.FirstOrDefault(e => e.Source == "Service")
                : f.RuleId == "PERSIST-SERVICE-USERPATH" ? events.FirstOrDefault(e => e.EventId is "7045" or "4697") : null;
            var image = own is null ? "" : Field(own, "ImagePath") is { Length: > 0 } i ? i : Field(own, "ServiceFileName");
            if (image.Length > 0) commands.Add((image, true));
            else commands.Add((f.File, f.RuleId == "LIVE-SERVICE-USERPATH"));
            dll = events.Select(e => Field(e, "ServiceDll")).FirstOrDefault(x => x.Length > 0) ?? "";
            if (f.RuleId == "PERSIST-SERVICE-USERPATH" && own is not null)
            {
                channel = own.EventId;
                account = Field(own, "AccountName") + Field(own, "ServiceAccount");
                start = StartType(Field(own, "StartType") + Field(own, "ServiceStartType"));
                if (channel == "4697") installer = Field(own, "SubjectUserName");
            }
            else
            {
                account = f.User;
                start = StartType(own is not null ? Field(own, "StartMode") : StartInSnapshot.Match(f.Description) is { Success: true } m ? m.Groups[1].Value : "");
            }
        }
        else commands.Add((f.File, true));
        partial |= f.RuleId == "LIVE-TASK-USERPATH";

        var actions = new List<Command>();
        var shown = new List<string>();
        foreach (var (text, known) in commands)
        {
            var command = f.RuleId.StartsWith("LIVE-", StringComparison.Ordinal) ? System.Net.WebUtility.HtmlDecode(text) : text;
            var program = Correlation.CommandExecutable(command);
            if (program.Length == 0) continue;
            var arguments = command.IndexOf(program, StringComparison.Ordinal) is var p and >= 0 ? command[(p + program.Length)..].TrimStart('"') : "";
            actions.Add(new Command(NormalizeProgram(program), known ? NormalizeArguments(arguments) : null));
            shown.Add((program + " " + arguments.Trim()).Trim());
        }
        var host = f.Host.Length > 0 ? f.Host : events.Select(e => e.Host).FirstOrDefault(h => h.Length > 0) ?? "";
        return new View(f, of.Kind, of.Rank, name.ToLowerInvariant(), host, actions, string.Join(" și ", shown.Distinct()), partial,
            NormalizeProgram(dll), NormalizeAccount(account), start, installer, definition, channel);
    }

    private static readonly Regex StartInSnapshot = new(@"\((Auto|Manual|Disabled), ", RegexOptions.CultureInvariant, Limit);

    /// <summary>"auto", "manual", "disabled" from the words of 7045, the number of 4697 or the mode of the registry and the snapshot; empty when not recognised.</summary>
    private static string StartType(string raw)
    {
        var v = raw.Trim().ToLowerInvariant();
        return v is "2" || v.StartsWith("auto", StringComparison.Ordinal) ? "auto" : v is "3" or "manual" or "demand start" ? "manual" : v is "4" or "disabled" ? "disabled" : "";
    }

    private static string NormalizeAccount(string account)
    {
        var a = account.Trim().ToLowerInvariant();
        foreach (var prefix in new[] { @"nt authority\", @".\" })
            if (a.StartsWith(prefix, StringComparison.Ordinal)) a = a[prefix.Length..];
        return a switch { "system" or "s-1-5-18" => "localsystem", "s-1-5-19" => "localservice", "s-1-5-20" => "networkservice", _ => a };
    }

    /// <summary>Spacing, quotes, letter case and the usual folder variables are not a difference.</summary>
    /// <remarks>Where one word ends and the next begins is kept: „"a b" c” is not „a "b c"”.</remarks>
    private static string NormalizeArguments(string arguments)
    {
        var text = new System.Text.StringBuilder();
        bool quoted = false, between = false;
        foreach (var c in arguments)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && char.IsWhiteSpace(c)) between = text.Length > 0;
            else
            {
                if (between) text.Append('\u001f');
                between = false;
                text.Append(c);
            }
        }
        return Expand(Spaces.Replace(text.ToString().Replace('\u001f', '\n'), m => m.Value.Contains('\n') ? "\n" : " ").ToLowerInvariant());
    }

    private static string Field(TimelineEvent e, string k) => e.Fields.TryGetValue(k, out var v) ? v.Trim() : "";

    private static string Quoted(string program) => program.Length == 0 || program.StartsWith('"') ? program : "\"" + program + "\"";

    private static string Element(string x, string name)
    {
        int a = x.IndexOf("<" + name + ">", StringComparison.OrdinalIgnoreCase);
        if (a < 0) return "";
        a += name.Length + 2;
        int b = x.IndexOf("</" + name + ">", a, StringComparison.OrdinalIgnoreCase);
        return b < 0 ? "" : x[a..b].Trim();
    }

    /// <summary>Every action of a 4698 TaskContent XML: command and arguments, or the COM class of a handler.</summary>
    private static IEnumerable<string> TaskCommands(string xml)
    {
        foreach (var block in xml.Split("<Exec>", StringSplitOptions.None).Skip(1))
        {
            var exec = block.Split("</Exec>")[0];
            var command = System.Net.WebUtility.HtmlDecode(Element(exec, "Command"));
            if (command.Length > 0) yield return Quoted(command) + " " + System.Net.WebUtility.HtmlDecode(Element(exec, "Arguments"));
        }
        foreach (var block in xml.Split("<ComHandler>", StringSplitOptions.None).Skip(1))
            if (Element(block.Split("</ComHandler>")[0], "ClassId") is { Length: > 0 } id) yield return "handler-COM " + id;
    }

    private static string NormalizeProgram(string program) => Expand(program.Trim().Trim('"').Replace('/', '\\').ToLowerInvariant());

    private static string Expand(string p)
    {
        foreach (var (variable, folder) in new[] { ("%programdata%", @"c:\programdata"), ("%allusersprofile%", @"c:\programdata"), ("%systemroot%", @"c:\windows"), ("%windir%", @"c:\windows"), ("%programfiles%", @"c:\program files"), (@"\??\", "") })
            p = p.Replace(variable, folder);
        return p;
    }
}
