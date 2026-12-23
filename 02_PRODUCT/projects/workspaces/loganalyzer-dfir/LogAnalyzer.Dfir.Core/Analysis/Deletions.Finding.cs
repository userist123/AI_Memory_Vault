using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// FILE-DELETE-COMMAND: a command that deletes a user's file or wipes a folder, one finding for each account. The record shows the command, never that the file is gone; when the change journal of
/// the disk has the deletion of a file with the same name, that is said and gives the hour that the typed history does not write. Deleting one's own files is ordinary: the finding accuses nobody.
/// </summary>
public static class DeletionFindings
{
    public const string RuleId = "FILE-DELETE-COMMAND";
    private const int MaxListed = 8;

    private sealed record Act(List<DeletionCommand> Seen, DateTimeOffset? At, DeletedFile? Gone)
    {
        public CopyCommand Command => Seen[0].Command;
        public string Account => Seen.Select(s => s.Account).OrderBy(a => a.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? 1 : 0).FirstOrDefault(a => a.Length > 0) ?? "";
        public DateTimeOffset? When => At ?? Gone?.At;
    }

    public static List<Finding> Run(IReadOnlyList<TimelineEvent> events, Func<string> nextId)
    {
        var report = Deletions.Of(events);
        if (report.Commands.Count == 0) return [];
        var journal = report.Files.Where(f => f.Source == DeletionSource.Journal).ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);
        // the journal gives the hour only when it has one deletion of that name: with two, which of them was the command's is not known
        DeletedFile? Gone(CopyCommand c) => WinPath.GetFileName(c.Source.TrimEnd('\\')) is { Length: > 0 } name && !name.Contains('*') && journal[name].Take(2).ToList() is [var one] ? one : null;

        var acts = new List<Act>();
        foreach (var same in report.Commands.GroupBy(c => (c.Command.Kind, c.Command.Source.ToLowerInvariant())))
        {
            var clusters = new List<List<DeletionCommand>>();
            foreach (var c in same.Where(c => c.At is not null).OrderBy(c => c.At))
                if (clusters.Count > 0 && c.At - clusters[^1][^1].At <= TimeSpan.FromMinutes(2) && !Other(c, clusters[^1][0])) clusters[^1].Add(c); else clusters.Add([c]);
            foreach (var c in same.Where(c => c.At is null))
                if (clusters.FirstOrDefault(x => !Other(c, x[0])) is { } act) act.Add(c); else clusters.Add([c]);
            acts.AddRange(clusters.Select(x => new Act(x, x.FirstOrDefault(c => c.At is not null)?.At, Gone(x[0].Command))));
        }
        return [.. acts.GroupBy(a => PlainPhrases.ShortAccount(a.Account), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Min(a => a.When ?? DateTimeOffset.MaxValue)).Select(g => Make([.. g.OrderBy(a => a.When ?? DateTimeOffset.MaxValue)], nextId()))];
    }

    /// <summary>The same words written by two people are two acts; a record without an account does not tell them apart.</summary>
    private static bool Other(DeletionCommand a, DeletionCommand b)
    {
        string x = PlainPhrases.ShortAccount(a.Account), y = PlainPhrases.ShortAccount(b.Account);
        return x.Length > 0 && y.Length > 0 && !x.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !y.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !x.Equals(y, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the command deletes, as it was written, without passwords.</summary>
    public static string Shown(CopyCommand c) => PlainPhrases.Cut(LogAnalyzer.Dfir.Privacy.SecretMask.Apply(c.Source), 120);

    private static Finding Make(IReadOnlyList<Act> acts, string id)
    {
        var all = acts.SelectMany(a => a.Seen).ToList();
        var channels = all.Select(c => c.Channel).Distinct().ToList();
        bool wipe = acts.Any(a => a.Command.Kind == CopyKind.Wipe), sure = acts.Any(a => a.Seen[0].Sure);
        var account = acts[0].Account;
        var times = acts.Select(a => a.When).OfType<DateTimeOffset>().ToList();
        var gone = acts.Where(a => a.Gone is not null).ToList();
        string Verb(Act a) => a.Command.Kind == CopyKind.Wipe ? "șterge fără posibilitate de recuperare" : "șterge";
        var list = string.Join("; ", acts.Take(MaxListed).Select(a => $"{(a.At is null ? "oră neînregistrată" : Time(a.At))}: {a.Command.Program} „{Shown(a.Command)}”")) + (acts.Count > MaxListed ? $"; și încă {acts.Count - MaxListed}" : "");
        var title = acts.Count == 1 ? $"Comandă de ștergere{(wipe ? " definitivă" : "")}: {Shown(acts[0].Command)}" : $"{RoText.Count(acts.Count, "comandă", "comenzi")} de ștergere a unor fișiere";
        return new Finding
        {
            FindingId = id, RuleId = RuleId, Title = title, Severity = sure ? Severity.Medium : Severity.Low, Category = "Impact", Classification = Classification.Direct,
            Confidence = !sure ? Confidence.Low : times.Count > 0 ? Confidence.High : Confidence.Medium, MitreTechniqueId = wipe ? "T1485" : "T1070.004", SemanticType = SemanticType.Observation,
            FirstSeenUtc = times.Count > 0 ? times.Min() : null, LastSeenUtc = times.Count > 0 ? times.Max() : null, User = account,
            File = acts.Count == 1 && !acts[0].Command.Source.Contains('$') && !acts[0].Command.Source.Contains(',') ? Shown(acts[0].Command) : "",
            Description = $"{(acts.Count == 1 ? "Comandă găsită" : "Comenzi găsite")} în {string.Join(", ", channels)}: {list}. "
                + (gone.Count == 0 ? "" : $"Jurnalul de modificări al discului arată ștergerea {(gone.Count == 1 ? "fișierului cu același nume" : "fișierelor cu aceleași nume")}: {string.Join("; ", gone.Take(3).Select(a => $"„{a.Gone!.Name}”, {CaseClock.Between(a.Gone.At, a.Gone.At)}"))}{(gone.Count > 3 ? $" și încă {gone.Count - 3}" : "")}. Jurnalul nu arată contul. ")
                + "Înregistrarea arată că s-a dat comanda; dacă fișierele s-au șters se vede în jurnalul discului sau în lipsa lor.",
            ClassificationReason = "Comandă care șterge fișiere ale unui utilizator, nu fișiere temporare sau de lucru ale programelor.",
            PlainWhat = $"a dat {(acts.Count == 1 ? "o comandă" : RoText.Count(acts.Count, "comandă", "comenzi"))} care {Verb(acts[0])} „{Shown(acts[0].Command)}”{(acts.Count > 1 ? " și altele" : "")}",
            AlternativeExplanations = ["Oamenii își șterg des propriile fișiere: comanda singură nu arată o intenție rea.", "Comanda poate să fi dat eroare: rezultatul ei nu este în aceste înregistrări."],
            SupportingEvidence = [.. all.Where(c => c.At is not null).Concat(all.Where(c => c.At is null)).Take(10).Select(c => Ref(c.Event, $"{c.Channel}: {c.Command.Program} {Shown(c.Command)}")), .. gone.Take(5).Select(a => Ref(a.Gone!.Event, $"jurnalul discului: ștergerea fișierului „{a.Gone.Name}”"))],
        };
    }
}
