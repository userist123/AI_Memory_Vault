using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// One service or scheduled task seen from several views (installation / creation event, registry or XML definition, live snapshot) is ONE finding when the
/// name, the host and the program are the same. The view with the most precise time is kept (event, then stored definition, then snapshot), with the highest
/// severity of the group and every evidence reference. A view that shows ANOTHER program stays its own finding, and both say that they differ.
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

    private sealed record View(Finding Finding, Kind Kind, int Rank, string Name, string Host, string Program, string Arguments);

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
        var rows = events.Where(e => wanted.Contains((e.EvidenceId, e.Locator))).ToLookup(e => (e.EvidenceId, e.Locator));
        var views = all.Select(f => Read(f, rows)).OfType<View>().ToList();

        var replaced = new Dictionary<Finding, Finding>(ReferenceEqualityComparer.Instance);
        var dropped = new Dictionary<string, string>(StringComparer.Ordinal);
        var drop = new HashSet<Finding>(ReferenceEqualityComparer.Instance);
        foreach (var named in views.GroupBy(v => (v.Kind, v.Name)))
        {
            var hosts = named.Select(v => v.Host).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // a view without a host (the snapshot) belongs to the only host there is; with several it is not known which, so it stays alone
            foreach (var onHost in named.GroupBy(v => v.Host.Length > 0 ? v.Host.ToLowerInvariant() : hosts.Count == 1 ? hosts[0].ToLowerInvariant() : ""))
            {
                var groups = new List<List<View>>();
                foreach (var v in onHost.OrderBy(v => v.Rank))
                {
                    var same = v.Program.Length == 0 ? null : groups.FirstOrDefault(g => SameProgram(g[0], v));
                    if (same is null) groups.Add([v]); else same.Add(v);
                }
                foreach (var group in groups)
                {
                    // Run values of several hives belong to several users: they are merged with the snapshot by LiveFindingMerger, not here
                    if (group.Count > 1 && group[0].Kind != Kind.Run) Join(group, replaced, dropped, drop);
                }
                var programs = groups.Where(g => g[0].Program.Length > 0).ToList();
                if (programs.Count < 2) continue;
                foreach (var g in programs)
                {
                    var here = replaced.GetValueOrDefault(g[0].Finding) ?? g[0].Finding;
                    var others = string.Join("; ", programs.Where(o => o != g).Select(o => $"„{Correlation.Visible(Shown(o[0]))}” în {Of(o[0].Finding.RuleId)!.Value.Label}"));
                    here.Limitations = [.. here.Limitations.Where(l => !l.StartsWith(Differ, StringComparison.Ordinal)), $"{Differ} aici programul este „{Correlation.Visible(Shown(g[0]))}”, dar același nume apare și cu {others}. O astfel de diferență trebuie verificată."];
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
        var keep = group.OrderBy(v => v.Rank).ThenByDescending(v => v.Finding.Severity).First().Finding;
        var rest = group.Where(v => v.Finding != keep).Select(v => v.Finding).ToList();
        var severity = group.Max(v => v.Finding.Severity);
        var primary = severity > keep.Severity ? keep.WithSeverity(severity, "Gravitatea este cea mai mare dintre vederile unite ale aceluiași obiect.") : keep;
        if (primary != keep) replaced[keep] = primary;
        foreach (var other in rest)
        {
            drop.Add(other);
            if (other.FindingId.Length > 0) dropped[other.FindingId] = primary.FindingId;
            foreach (var r in other.SupportingEvidence)
                if (!primary.SupportingEvidence.Contains(r)) primary.SupportingEvidence.Add(r);
            foreach (var c in other.ContradictingEvidence)
                if (!primary.ContradictingEvidence.Contains(c)) primary.ContradictingEvidence.Add(c);
            primary.AuditTrail = [.. primary.AuditTrail, new FindingAuditEntry("finding.merged", "LogAnalyzer", $"{other.RuleId} {other.FindingId} -> {primary.RuleId} {primary.FindingId}", DateTimeOffset.UtcNow)];
        }
        // the labels also of views an earlier run of this step already joined (its trace is in the audit trail)
        var labels = group.Select(v => v.Finding.RuleId)
            .Concat(primary.AuditTrail.Where(a => a.Step == "finding.merged").Select(a => a.Detail.Split(' ')[0]))
            .Select(rule => Of(rule)?.Label).OfType<string>().Distinct().ToList();
        primary.Limitations = [.. primary.Limitations.Where(l => !l.StartsWith(Joined, StringComparison.Ordinal)),
            $"{Joined} (nume și program: „{Correlation.Visible(Shown(group[0]))}”) este văzut în: {string.Join(", ", labels)}; este o singură constatare, cu referințele tuturor. " +
            "Registrul, definițiile și fotografia stării live citesc aceeași configurație: nu sunt surse independente."];
    }

    private static string Shown(View v) => (v.Program + " " + v.Arguments).Trim();

    /// <summary>The same program; for a script host or another Windows tool the arguments are what runs, so they must be the same too.</summary>
    private static bool SameProgram(View a, View b) =>
        a.Program == b.Program && (!Correlation.Lolbins.Contains(WinPath.GetFileName(a.Program)) || a.Arguments == b.Arguments);

    private static View? Read(Finding f, ILookup<(string, string), TimelineEvent> rows)
    {
        if (Of(f.RuleId) is not { } of) return null;
        var events = f.SupportingEvidence.SelectMany(r => rows[(r.EvidenceId, r.Locator)]).ToList();
        string name, command = f.File;
        var first = f.SupportingEvidence.Count > 0 ? f.SupportingEvidence[0].Locator : "";
        if (f.RuleId == "LIVE-TASK-USERPATH") name = first.StartsWith("Tasks[", StringComparison.Ordinal) && first.EndsWith(']') ? first[6..^1] : "";
        else name = f.Title.IndexOf(TitleMark, StringComparison.Ordinal) is var at and >= 0 ? f.Title[(at + TitleMark.Length)..] : "";
        if (of.Kind == Kind.Task) name = UserSid.Replace(name.Trim(), "").Replace('/', '\\').Trim('\\');
        if (name.Length == 0) return null;

        // the arguments live in the parsed fields, not in the finding's File
        if (f.RuleId == "PERSIST-TASK")
            command = events.Select(e => TaskCommand(Field(e, "TaskContent")) is { Length: > 0 } c ? c : Field(e, "ActionName")).FirstOrDefault(c => c.Length > 0) ?? "";
        else if (f.RuleId == "PERSIST-TASK-CONFIG")
            command = events.Where(e => Field(e, "Command").Length > 0).Select(e => Quoted(Field(e, "Command")) + " " + Field(e, "Arguments")).FirstOrDefault() ?? Quoted(f.File);
        else if (of.Kind == Kind.Service)
            command = events.Select(e => Field(e, "ImagePath") is { Length: > 0 } i ? i : Field(e, "ServiceFileName")).FirstOrDefault(c => c.Length > 0) ?? f.File;

        var program = Correlation.CommandExecutable(command);
        var arguments = "";
        if (program.Length > 0 && command.IndexOf(program, StringComparison.Ordinal) is var p and >= 0) arguments = command[(p + program.Length)..].Trim().Trim('"').Trim();
        var host = f.Host.Length > 0 ? f.Host : events.Select(e => e.Host).FirstOrDefault(h => h.Length > 0) ?? "";
        return new View(f, of.Kind, of.Rank, name.ToLowerInvariant(), host, NormalizeProgram(program), Spaces.Replace(arguments, " ").ToLowerInvariant());
    }

    private static string Field(TimelineEvent e, string k) => e.Fields.TryGetValue(k, out var v) ? v.Trim() : "";

    private static string Quoted(string program) => program.Length == 0 || program.StartsWith('"') ? program : "\"" + program + "\"";

    /// <summary>The first action of a 4698 TaskContent XML, command and arguments; empty when there is none.</summary>
    private static string TaskCommand(string xml)
    {
        static string Element(string x, string name)
        {
            int a = x.IndexOf("<" + name + ">", StringComparison.OrdinalIgnoreCase);
            if (a < 0) return "";
            a += name.Length + 2;
            int b = x.IndexOf("</" + name + ">", a, StringComparison.OrdinalIgnoreCase);
            return b < 0 ? "" : System.Net.WebUtility.HtmlDecode(x[a..b]).Trim();
        }
        var command = Element(xml, "Command");
        return command.Length == 0 ? "" : Quoted(command) + " " + Element(xml, "Arguments");
    }

    private static string NormalizeProgram(string program)
    {
        var p = program.Trim().Trim('"').Replace('/', '\\').ToLowerInvariant();
        foreach (var (variable, folder) in new[] { ("%programdata%", @"c:\programdata"), ("%allusersprofile%", @"c:\programdata"), ("%systemroot%", @"c:\windows"), ("%windir%", @"c:\windows"), ("%programfiles%", @"c:\program files"), (@"\??\", "") })
            p = p.Replace(variable, folder);
        return p;
    }
}
