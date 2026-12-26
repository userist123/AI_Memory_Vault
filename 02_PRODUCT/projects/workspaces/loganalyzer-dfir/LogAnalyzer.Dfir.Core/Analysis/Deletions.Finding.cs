using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// FILE-DELETE-COMMAND: a command that deletes a user's file or wipes a folder, one finding for each account. The record shows the command, never that the file is gone; when the change journal of
/// the disk has the deletion of a file with the same name, that is said apart, with its own hour: the hour of the deletion is never told as the hour of a command that has none (testers P3-1, T10-1).
/// Deleting one's own files is ordinary: the finding accuses nobody.
/// </summary>
public static class DeletionFindings
{
    public const string RuleId = "FILE-DELETE-COMMAND";
    private const int MaxListed = 8;

    private sealed record Act(List<DeletionCommand> Seen, DateTimeOffset? At, DeletedFile? Gone)
    {
        public CopyCommand Command => Seen[0].Command;
        public string Account => Seen.Select(s => s.Account).OrderBy(a => a.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) ? 1 : 0).FirstOrDefault(a => a.Length > 0) ?? "";
    }

    public static List<Finding> Run(IReadOnlyList<TimelineEvent> events, Func<string> nextId)
    {
        var report = Deletions.Of(events);
        if (report.Commands.Count == 0) return [];
        var journal = report.Files.Where(f => f.Source == DeletionSource.Journal).ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);
        // the journal is cited only when it has one deletion of that name: with two, which of them was the command's is not known
        // and only for a command of the same computer: the journal of a copied disk does not say whose it is, so with several computers in the case it proves nothing about a command
        var stations = new RecordStations(events);
        DeletedFile? Gone(List<DeletionCommand> act) => WinPath.GetFileName(act[0].Command.Source.TrimEnd('\\')) is { Length: > 0 } name && !name.Contains('*') && journal[name].Take(2).ToList() is [var one]
            && stations.Same(RecordStations.Of(one.Event), HostOf(act)) ? one : null;

        var counted = WindowsDeletionCounts.Beside(events, stations);
        var licences = SysinternalsTools.Beside(events, "SDelete");
        var acts = new List<Act>();
        // the same words given on two computers are two acts
        foreach (var same in report.Commands.GroupBy(c => (c.Command.Kind, c.Command.Source.ToLowerInvariant())).SelectMany(g => stations.Split(g, c => c.Event)))
        {
            var clusters = new List<List<DeletionCommand>>();
            foreach (var c in same.Where(c => c.At is not null).OrderBy(c => c.At))
                if (clusters.Count > 0 && c.At - clusters[^1][^1].At <= TimeSpan.FromMinutes(2) && !Other(c, clusters[^1][0])) clusters[^1].Add(c); else clusters.Add([c]);
            foreach (var c in same.Where(c => c.At is null))
                if (clusters.FirstOrDefault(x => !Other(c, x[0])) is { } act) act.Add(c); else clusters.Add([c]);
            acts.AddRange(clusters.Select(x => new Act(x, x.FirstOrDefault(c => c.At is not null)?.At, Gone(x))));
        }
        return stations.Place([.. acts.GroupBy(a => (stations.Key(HostOf(a.Seen)), PlainPhrases.ShortAccount(a.Account).ToLowerInvariant())).OrderBy(g => g.Min(a => a.At ?? DateTimeOffset.MaxValue)).Select(g => Make([.. g.OrderBy(a => a.At ?? DateTimeOffset.MaxValue)], nextId(), counted, licences))], events);
    }

    private static StationName HostOf(List<DeletionCommand> act) => act.Select(c => RecordStations.Of(c.Event)).FirstOrDefault(h => h.Length > 0, "");

    /// <summary>The same words written by two people are two acts; a record without an account does not tell them apart.</summary>
    private static bool Other(DeletionCommand a, DeletionCommand b)
    {
        string x = PlainPhrases.ShortAccount(a.Account), y = PlainPhrases.ShortAccount(b.Account);
        return x.Length > 0 && y.Length > 0 && !x.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !y.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase) && !x.Equals(y, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the command deletes, as it was written, without passwords.</summary>
    public static string Shown(CopyCommand c) => PlainPhrases.Cut(LogAnalyzer.Dfir.Privacy.SecretMask.Apply(c.Source), 120);

    /// <summary>„a dat o comandă care șterge „x””: the hour of a command that has none is said to be missing, and the hour of the deletion in the change journal is told as what it is.</summary>
    private static string Told(IReadOnlyList<Act> acts)
    {
        bool one = acts.Count == 1, wipe = acts[0].Command.Kind == CopyKind.Wipe;
        int without = acts.Count(a => a.At is null);
        var hour = without < acts.Count ? "" : one ? ", la o oră care nu este înregistrată," : ", la ore care nu sunt înregistrate,";
        var what = $"a dat{hour} {(one ? "o comandă" : RoText.Count(acts.Count, "comandă", "comenzi"))} care {(one ? "șterge" : "șterg")}{(wipe ? " fără posibilitate de recuperare" : "")} „{Shown(acts[0].Command)}”{(one ? "" : " și altele")}";
        if (without > 0 && without < acts.Count) what += $"; pentru {(without == 1 ? "una" : without.ToString(System.Globalization.CultureInfo.InvariantCulture))} dintre ele ora nu este înregistrată";
        var gone = acts.Where(a => a is { At: null, Gone.At: not null }).Select(a => a.Gone!).DistinctBy(f => (f.Name.ToLowerInvariant(), f.At)).ToList();
        if (gone.Count == 0) return what;
        var when = PlainStory.When(gone.Min(f => f.At), gone.Max(f => f.At), CaseClock.Zone);
        return what + $"; jurnalul discului arată că {(gone.Count > 1 ? $"{RoText.Count(gone.Count, "fișier", "fișiere")} cu nume din aceste comenzi au fost șterse" : one ? "un fișier cu acest nume a fost șters" : $"un fișier cu numele „{gone[0].Name}” a fost șters")} {char.ToLowerInvariant(when[0])}{when[1..]}";
    }

    /// <summary>The program that Windows counted the deletions of: the one of the record, and for the text of a PowerShell command, PowerShell itself.</summary>
    private static string[] RanBy(DeletionCommand c) => WinPath.GetFileName(c.Event.Process) is { Length: > 0 } program ? [program] : ["powershell.exe", "pwsh.exe"];

    private static Finding Make(IReadOnlyList<Act> acts, string id, Func<DateTimeOffset?, IEnumerable<string>, string, StationName, string> counted,
        Func<string, StationName, IReadOnlyList<DateTimeOffset>, (string Said, List<TimelineEvent> Evidence)> licences)
    {
        var all = acts.SelectMany(a => a.Seen).ToList();
        var channels = all.Select(c => c.Channel).Distinct().ToList();
        var erased = acts.Where(a => a.Command.Program.StartsWith("sdelete", StringComparison.OrdinalIgnoreCase)).ToList();
        var licence = erased.Count == 0 ? ("", []) : licences(acts[0].Account, HostOf(erased[0].Seen), [.. erased.Select(a => a.At).OfType<DateTimeOffset>()]);
        bool wipe = acts.Any(a => a.Command.Kind == CopyKind.Wipe), sure = acts.Any(a => a.Seen[0].Sure);
        var account = acts[0].Account;
        // only the hours that the records of the commands have
        var times = acts.Select(a => a.At).OfType<DateTimeOffset>().ToList();
        var gone = acts.Where(a => a.Gone is not null).ToList();
        var list = string.Join("; ", acts.Take(MaxListed).Select(a => $"{(a.At is null ? "oră neînregistrată" : Time(a.At))}: {a.Command.Program} „{Shown(a.Command)}”")) + (acts.Count > MaxListed ? $"; și încă {acts.Count - MaxListed}" : "");
        var title = acts.Count == 1 ? $"Comandă de ștergere{(wipe ? " definitivă" : "")}: {Shown(acts[0].Command)}" : $"{RoText.Count(acts.Count, "comandă", "comenzi")} de ștergere a unor fișiere";
        return new Finding
        {
            FindingId = id, RuleId = RuleId, Title = title, Severity = sure ? Severity.Medium : Severity.Low, Category = "Impact", Classification = Classification.Direct,
            Confidence = !sure ? Confidence.Low : times.Count > 0 || gone.Any(a => a.Gone!.At is not null) ? Confidence.High : Confidence.Medium, MitreTechniqueId = wipe ? "T1485" : "T1070.004", SemanticType = SemanticType.Observation,
            FirstSeenUtc = times.Count > 0 ? times.Min() : null, LastSeenUtc = times.Count > 0 ? times.Max() : null, User = account,
            File = acts.Count == 1 && !acts[0].Command.Source.Contains('$') && !acts[0].Command.Source.Contains(',') ? Shown(acts[0].Command) : "",
            Description = $"{(acts.Count == 1 ? "Comandă găsită" : "Comenzi găsite")} în {string.Join(", ", channels)}: {list}. "
                + (gone.Count == 0 ? "" : $"Jurnalul de modificări al discului arată ștergerea {(gone.Count == 1 ? "fișierului cu același nume" : "fișierelor cu aceleași nume")}: {string.Join("; ", gone.Take(3).Select(a => $"„{a.Gone!.Name}”, {CaseClock.Between(a.Gone.At, a.Gone.At)}"))}{(gone.Count > 3 ? $" și încă {gone.Count - 3}" : "")}. Jurnalul nu arată contul. ")
                + (acts.Take(50).Select(a => counted(a.At, a.Seen.Take(10).SelectMany(RanBy), a.Command.Source, HostOf(a.Seen))).FirstOrDefault(s => s.Length > 0) ?? "")
                + licence.Said
                + "Înregistrarea arată că s-a dat comanda; dacă fișierele s-au șters se vede în jurnalul discului sau în lipsa lor.",
            ClassificationReason = "Comandă care șterge fișiere ale unui utilizator, nu fișiere temporare sau de lucru ale programelor.",
            PlainWhat = Told(acts),
            AlternativeExplanations = ["Oamenii își șterg des propriile fișiere: comanda singură nu arată o intenție rea.", "Comanda poate să fi dat eroare: rezultatul ei nu este în aceste înregistrări."],
            SupportingEvidence = [.. all.Where(c => c.At is not null).Concat(all.Where(c => c.At is null)).Take(10).Select(c => Ref(c.Event, $"{c.Channel}: {c.Command.Program} {Shown(c.Command)}")), .. gone.Take(5).Select(a => Ref(a.Gone!.Event, $"jurnalul discului: ștergerea fișierului „{a.Gone.Name}”")),
                .. licence.Evidence.Select(e => Ref(e, "licența uneltei SDelete, acceptată în registrul contului"))],
        };
    }
}
