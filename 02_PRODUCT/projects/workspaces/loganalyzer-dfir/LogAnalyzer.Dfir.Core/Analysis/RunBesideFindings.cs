using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// EXEC-USERPATH-CORRELATED: a program in a folder where accounts without administrator rights can write, beside serious findings. The time and the evidence are those of the run; each
/// finding beside it is named by its number, with its own time, over the list in which one object seen by two sources is one finding (tester P3-2: „2 alte constatări grave” were one task).
/// </summary>
internal static class RunBesideFindings
{
    internal const string Rule = "EXEC-USERPATH-CORRELATED";
    private const string Folder = "dintr-un folder în care se poate scrie fără drepturi de administrator";
    private const string TitleMark = "pot scrie: ";
    private const int Named = 3;

    /// <param name="Once">Every source of the case shows one start.</param>
    /// <param name="Source">The artifact behind the finding („Prefetch”, „Amcache”).</param>
    internal sealed record Run(bool Ran, bool Once, string Source);

    private static DateTimeOffset? At(Finding f) => f.FirstSeenUtc ?? f.LastSeenUtc;

    /// <summary>The sentence without the findings beside the run: a chain of incidents tells those as steps of their own.</summary>
    internal static string RunOnly(Finding f) =>
        f.RuleId == Rule && f.PlainWhat.IndexOf(Folder + "; ", StringComparison.Ordinal) is >= 0 and var at ? f.PlainWhat[..(at + Folder.Length)] : f.PlainWhat;

    internal static List<Finding> Tell(List<Finding> found, IReadOnlyDictionary<string, Run> runs, IReadOnlyList<TimelineEvent> events)
    {
        if (runs.Count == 0) return found;
        var byId = found.Where(f => f.FindingId.Length > 0).GroupBy(f => f.FindingId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        List<Finding> Beside(Finding f) => f.RelatedFindingIds.Select(id => byId.GetValueOrDefault(id)).OfType<Finding>().OrderBy(p => At(p) ?? DateTimeOffset.MaxValue).ToList();
        // what a task or a service starts is written in its own record
        var cited = found.Where(f => runs.ContainsKey(f.FindingId)).SelectMany(Beside).Where(p => p.RuleId is "PERSIST-TASK" or "PERSIST-SERVICE-USERPATH")
            .SelectMany(p => p.SupportingEvidence).Select(r => (r.EvidenceId, r.Locator)).ToHashSet();
        var rows = events.Where(e => cited.Contains((e.EvidenceId, e.Locator))).ToLookup(e => (e.EvidenceId, e.Locator));
        return found.Select(f => runs.TryGetValue(f.FindingId, out var run) ? Told(f, run, Beside(f), rows) : f).ToList();
    }

    private static Finding Told(Finding f, Run run, List<Finding> beside, ILookup<(string, string), TimelineEvent> rows)
    {
        var numbers = string.Join(", ", beside.Take(5).Select(p => p.FindingId)) + (beside.Count > 5 ? $" și încă {beside.Count - 5}" : "");
        var near = beside.Count == 0 ? "" : (beside.Count == 1 ? " de constatarea " : " de constatările ") + numbers;
        var told = beside.Take(Named).Select(p => $"; {Moment(At(p), At(f))} {Act(p, f.File, rows)} ({p.FindingId})");
        foreach (var p in beside) SayWhoIsNotKnown(p, f, run);
        var copy = FindingCopy.With(f,
            $"Programul {PlainPhrases.Q(f.Process)} {(run.Ran ? run.Once ? "a rulat o dată" : "a rulat" : "este prezent (fără dovadă că a rulat)")} {Folder}" + string.Concat(told) +
                (beside.Count > Named ? $"; și încă {RoText.CountFem(beside.Count - Named, "constatare gravă", "constatări grave")} ({string.Join(", ", beside.Skip(Named).Take(5).Select(p => p.FindingId))}{(beside.Count > Named + 5 ? "…" : "")})" : ""),
            f.Description + (beside.Count == 0 ? "" : " Legături: " + string.Join("; ", beside.Take(5).Select(p => $"{p.FindingId}, {CaseClock.At(At(p))}: {p.Title}")) + (beside.Count > 5 ? $"; și încă {beside.Count - 5}" : "") + "."),
            (run.Ran ? $"Execuție dovedită ({run.Source}), apropiată" : $"Prezența programului ({run.Source}, fără dovadă de execuție), apropiată") + $" în timp sau în cale{near}.");
        // in the order of time, as they are told
        copy.RelatedFindingIds.Clear();
        copy.RelatedFindingIds.AddRange(beside.Select(p => p.FindingId));
        return copy;
    }

    /// <summary>The step that names the process which started the program, from the record of the start.</summary>
    internal static string ParentStep(string parent, TimelineEvent start)
    {
        var record = start.Locator.StartsWith("EventRecordID=", StringComparison.Ordinal) ? $"înregistrarea {start.Locator["EventRecordID=".Length..]}" : start.Locator;
        var from = $"({(start.EventId == "1" ? "Sysmon" : "Security")}, {record})";
        return parent.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
            ? $"Programul a fost pornit din Explorer {from}, de cineva aflat la calculator sau conectat la distanță: întrebați cine l-a pornit."
            : $"Programul a fost pornit de {PlainPhrases.Q(parent)} {from}: verificați acel fișier și ce a mai pornit.";
    }

    /// <summary>„la 10:46” on the day of the run, the whole date on another day.</summary>
    private static string Moment(DateTimeOffset? at, DateTimeOffset? run) => at is not { } t ? "la o oră necunoscută"
        : run is { } r && CaseClock.Local(r).Date == CaseClock.Local(t).Date ? $"la {CaseClock.Local(t):HH:mm}" : Wp14Rules.PlainMoment(t);

    /// <summary>What the finding beside the run says, in a few words; „care îl pornește” only when its own record names this program in this folder.</summary>
    private static string Act(Finding p, string program, ILookup<(string, string), TimelineEvent> rows)
    {
        var name = p.Title.IndexOf(TitleMark, StringComparison.Ordinal) is var at and >= 0 ? PlainPhrases.Q(PlainPhrases.Leaf(p.Title[(at + TitleMark.Length)..])) : "";
        var parts = program.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var tail = parts.Length < 2 ? "" : "\\" + parts[^2] + "\\" + parts[^1];
        bool Starts() => tail.Length > 0 && p.SupportingEvidence.SelectMany(r => rows[(r.EvidenceId, r.Locator)])
            .Any(e => new[] { "TaskContent", "ActionName", "Path", "ImagePath", "ServiceFileName" }.Any(k => e.Fields.GetValueOrDefault(k)?.Contains(tail, StringComparison.OrdinalIgnoreCase) == true));
        return p.RuleId switch
        {
            "PERSIST-TASK" => "a fost creată activitatea planificată " + (Starts() ? "care îl pornește" : name),
            "PERSIST-SERVICE-USERPATH" => "a fost instalat serviciul " + (Starts() ? "care îl pornește" : name),
            "DEF-DETECTION" => "Microsoft Defender a anunțat o detecție",
            _ => "este altă constatare gravă",
        };
    }

    /// <summary>A task made minutes after the program started, under the same account: the record names the account, not whether the person or the program made it (tester P3-3).</summary>
    private static void SayWhoIsNotKnown(Finding task, Finding run, Run how)
    {
        if (!how.Ran || task.RuleId != "PERSIST-TASK" || At(task) is not { } made || run.LastSeenUtc is not { } ran || made < ran || made - ran > TimeSpan.FromMinutes(10)) return;
        string a = PlainPhrases.ShortAccount(task.User), b = PlainPhrases.ShortAccount(run.User);
        if (a.Length > 0 && b.Length > 0 && !a.Equals(b, StringComparison.OrdinalIgnoreCase)) return;
        var before = made - ran < TimeSpan.FromSeconds(1) ? "În aceeași secundă" : $"Cu {PlainPhrases.Duration(made - ran)} înainte";
        task.Limitations = [.. task.Limitations, $"{before}{(a.Length > 0 && b.Length > 0 ? ", sub același cont," : "")} a pornit programul {PlainPhrases.Q(run.Process)} ({run.FindingId}): " +
            "probele nu arată dacă activitatea a creat-o utilizatorul sau programul."];
    }
}
