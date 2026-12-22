using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>One of the organisation's own files the control depends on that is there but could not be read.</summary>
public sealed record UnreadInput(string Name, string Reason);

/// <summary>
/// An unreadable profile or register is never an empty one. Each is recorded as an evidence gap (shown on page 1 of the report and on the control page), and
/// the checks whose verdict depends on it become NEDETERMINAT with that cause, instead of saying that the profile or register defines nothing.
/// </summary>
public static class UnreadControlInputs
{
    public const string Profile = "Profilul de proceduri";
    public const string Transfers = "Registrul transferurilor";
    public const string Updates = "Registrul actualizărilor offline";
    public const string Users = "Registrul utilizatori";
    public const string Interventions = "Registrul intervențiilor";
    public const string Backups = "Registrul copiilor de siguranță";
    public const string Officers = "Lista ofițerilor de securitate";

    private const string Impact = "Verificările care depind de acest fișier nu au putut fi făcute";

    public static void Record(StationFacts f, IEnumerable<UnreadInput> unread)
    {
        foreach (var u in unread)
            if (Reason(f, u.Name) is null)
                f.Gaps.Add(new EvidenceGap(u.Name, EvidenceStatus.Failed, u.Reason, Impact, "Închideți programul care ține fișierul sau reparați fișierul și repetați controlul", "Posibil"));
    }

    /// <summary>Why the input could not be read; null = it was read (or is not there).</summary>
    public static string? Reason(StationFacts f, string name) => f.Gaps.FirstOrDefault(g => g.Artifact == name && g.Impact == Impact)?.Reason;

    public static string Sentence(string name, string reason) => $"{name} nu a putut fi citit{(name.StartsWith("Lista", StringComparison.Ordinal) ? "ă" : "")} ({reason}).";

    /// <summary>One sentence for every input recorded as unread.</summary>
    public static IEnumerable<string> Sentences(StationFacts f) => f.Gaps.Where(g => g.Impact == Impact).Select(g => Sentence(g.Artifact, g.Reason));

    /// <summary>Rewrites the verdicts that depend on an unread input. Call after <see cref="ControlEvaluator.Evaluate"/>.</summary>
    public static void Apply(ControlReport r)
    {
        var f = r.Facts;
        if (Reason(f, Profile) is { } p)
        {
            string s = Sentence(Profile, p);
            Undetermined(r, s, "A10", _ => true);
            Undetermined(r, s, "A15", _ => true);
            Undetermined(r, s, "A18", _ => true);
            Undetermined(r, s, "N14", c => c.Status == ControlStatus.Nedeterminat);   // without internet access the level does not matter
            Undetermined(r, s, "P14", c => c.Status != ControlStatus.Conform);        // blocked USB storage does not need the profile
            Undetermined(r, s, "P28", c => c.Status == ControlStatus.Neconform, keepDetail: true);   // a disc channel may be approved in the unread profile
            Undetermined(r, s, "S07", _ => true);
            Undetermined(r, s, "S09", c => Reason(f, Backups) is null);               // the age limits are the profile's
            Undetermined(r, s, "U07", c => c.Status == ControlStatus.Conform && Reason(f, Users) is null);
            Note(r, "U07", s + " Termenul de instruire folosit aici este cel implicit, nu cel din profil.", c => c.Status is ControlStatus.Neconform or ControlStatus.DeVerificat);
        }
        if (Reason(f, Updates) is { } u)
        {
            string s = Sentence(Updates, u);
            Undetermined(r, s, "S04", c => c.Status != ControlStatus.Nedeterminat);
            Undetermined(r, s, "S06", c => c.Status != ControlStatus.Nedeterminat);
            Note(r, "S08", s + " Operațiile de instalare acoperite de acel registru pot apărea aici ca neînregistrate.", c => c.Status == ControlStatus.DeVerificat);
        }
        if (Reason(f, Transfers) is { } t && r.Classified is { } classified)
        {
            string s = Sentence(Transfers, t);
            int exits = 0;
            foreach (var file in classified.Files)
                for (int i = 0; i < file.Exits.Count; i++)
                {
                    exits++;
                    if (file.Exits[i].Verdict == ExitVerdict.Unjustified)
                        file.Exits[i] = file.Exits[i] with { Verdict = ExitVerdict.ToVerify, Detail = file.Exits[i].Detail + " " + s + " Nu se știe dacă ieșirea a fost aprobată." };
                }
            classified.Notes.RemoveAll(n => n.StartsWith("Registrul transferurilor", StringComparison.Ordinal));
            classified.Notes.Add(s + " Nu se știe care ieșiri au fost aprobate.");
            if (exits > 0)
                Replace(r, "A15", c => c with
                {
                    Status = ControlStatus.Nedeterminat, Cause = UndeterminedCause.SursaNecitita, Evidence = [],
                    Detail = s + $" Ieșiri de fișiere clasificate găsite: {exits}; nu se poate spune dacă au fost aprobate. Detaliile sunt în secțiunea 3b.",
                });
        }
    }

    private static void Undetermined(ControlReport r, string sentence, string id, Func<ControlCheck, bool> when, bool keepDetail = false) =>
        Replace(r, id, c => c.Status == ControlStatus.NuSeAplica || !when(c) ? c : c with
        {
            Status = ControlStatus.Nedeterminat, Cause = UndeterminedCause.SursaNecitita,
            Detail = keepDetail ? sentence + " Pe stație s-a citit: " + c.Detail : sentence + " Fără el, această verificare nu poate fi făcută.",
            Evidence = keepDetail ? c.Evidence : [], Recommendation = "Închideți programul care ține fișierul sau reparați fișierul, apoi repetați controlul.",
        });

    private static void Note(ControlReport r, string id, string note, Func<ControlCheck, bool> when) =>
        Replace(r, id, c => when(c) ? c with { Detail = c.Detail + " " + note } : c);

    private static void Replace(ControlReport r, string id, Func<ControlCheck, ControlCheck> with)
    {
        for (int i = 0; i < r.Checks.Count; i++)
            if (r.Checks[i].Id == id) r.Checks[i] = with(r.Checks[i]);
    }
}
