using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// What a missing source means, told from what the collector itself reported: it does not exist on this station, or it exists and could not be read.
/// An alternative is named only when there is one; „run as administrator” is never proposed to a run that already was one.
/// A source the profile did not ask for is not collected and has no gap.
/// </summary>
public static class GapWording
{
    // the collectors' own words for „there is nothing of this kind here”
    private static readonly string[] Absent =
        ["indisponibil pe acest sistem", "nu există", "Niciun suport extern", "jurnalizarea firewall-ului"];

    // …which never count when the same line says that reading failed
    private static readonly string[] Unread = ["necopiat", "nu a putut", "refuzat", "eșuat", "timp depășit"];

    private static bool Deleted(string error) => error.Contains(ExecutionArtifactsCollector.PcaDeletedMark, StringComparison.Ordinal);

    public static bool DoesNotExistHere(IReadOnlyList<string> errors) => errors.Count > 0 && errors.All(e => !Deleted(e) &&
        Absent.Any(a => e.Contains(a, StringComparison.OrdinalIgnoreCase)) && !Unread.Any(u => e.Contains(u, StringComparison.OrdinalIgnoreCase)));

    public static EvidenceGap Of(string source, EvidenceStatus status, IReadOnlyList<string> errors, bool requiresElevation, bool elevated,
        SourceAbsence absence = SourceAbsence.Unstated)
    {
        bool whole = status is EvidenceStatus.NotAvailable or EvidenceStatus.Failed;
        var reason = string.Join("; ", errors.Take(8)) + (errors.Count > 8 ? $"; și încă {errors.Count - 8}" : "");
        var shown = whole ? status : EvidenceStatus.Partial;
        // one list of a collector that reads more: it is missing although Windows keeps it, whatever happened to the others
        if (errors.Any(Deleted))
            return new EvidenceGap(source, shown, reason,
                "Lista programelor pornite din interfața Windows (PCA) lipsește, deși Windows 11 o ține; poate fi ștearsă" + (errors.Count > 1 ? ". Celelalte motive de mai sus privesc alte surse" : ""),
                "Prefetch, BAM, UserAssist pentru aceleași programe; import manual dintr-o copie de rezervă", "Necunoscut");
        if (absence == SourceAbsence.Missing)
            return new EvidenceGap(source, shown, reason, "Sursa lipsește, deși ar trebui să existe după configurația stației; poate fi ștearsă", "Import manual al probei (de exemplu dintr-o copie de rezervă)", "Necunoscut");
        if (absence == SourceAbsence.Undetermined)
            return new EvidenceGap(source, shown, reason, "Sursa nu a oferit date; aplicația nu poate stabili dacă ar fi trebuit să conțină ceva (motivul este cel de mai sus)", "", "Necunoscut");
        if (absence == SourceAbsence.NotInConfiguration || absence == SourceAbsence.Unstated && DoesNotExistHere(errors))
            return new EvidenceGap(source, shown, reason,
                whole ? "Sursa nu există pe această stație (sau stația nu o ține), deci nu are ce analiza" : "O parte din surse nu există pe această stație (sau stația nu le ține)",
                "", "Nu se aplică");
        if (absence == SourceAbsence.AccessRefused)
            return new EvidenceGap(source, shown, reason, "Sursa nu a putut fi citită (acces refuzat); nu se știe ce conține",
                elevated ? "Import manual al probei" : "Rulare ca administrator sau import manual al probei", elevated ? "Posibil" : "Cu drepturi de administrator");
        var impact = whole ? "Sursa nu a putut fi citită și lipsește din analiză; motivul este cel de mai sus" : "O parte din surse nu a putut fi citită; motivul este cel de mai sus";
        var alternative = !elevated && (requiresElevation || !whole) ? "Rulare ca administrator sau import manual al probei" : "Import manual al probei";
        return new EvidenceGap(source, shown, reason, impact, alternative, elevated ? "Posibil" : "Cu drepturi de administrator");
    }
}

/// <summary>A procedure profile that is there and cannot be read is not „no profile”: the gap says it, and what the rules wrote about the profile is corrected.</summary>
public static class ProfileUnread
{
    public const string Artifact = "Profil de proceduri";

    public static EvidenceGap Gap(string why) => new(Artifact, EvidenceStatus.Failed,
        "profilul de proceduri nu a putut fi citit" + (why.Length > 0 ? $" ({why.TrimEnd('.')})" : ""),
        "Regulile care depind de profil au rulat fără el: ferestrele de mentenanță, conturile, programele, suporturile și legăturile aprobate nu au fost comparate",
        "Corectați fișierul profilului și reluați analiza", "Da");

    public static bool In(IEnumerable<EvidenceGap> gaps) => gaps.Any(g => g.Artifact == Artifact);

    // the sentences the rules write when they are given no profile
    private static readonly (string Said, string Meant)[] Sentences =
    [
        ("nu există profil de procedură care să arate dacă schimbarea a fost planificată", "profilul nu a putut fi citit, deci nu se poate arăta dacă schimbarea a fost planificată"),
        ("profilul de proceduri nu definește destinații autorizate sau canale de transfer", "profilul nu a putut fi citit, deci destinațiile autorizate și canalele de transfer nu sunt cunoscute"),
        ("profilul de proceduri nu conține o listă aprobată pentru acest canal", "profilul nu a putut fi citit, deci lista aprobată pentru acest canal nu este cunoscută"),
        ("profilul de proceduri nu conține o listă de adaptoare autorizate", "profilul nu a putut fi citit, deci lista adaptoarelor autorizate nu este cunoscută"),
        ("Profilul de proceduri nu definește foldere clasificate", "Profilul de proceduri nu a putut fi citit, deci folderele clasificate nu sunt cunoscute"),
        ("foldere clasificate: nedefinite în profil", "foldere clasificate: necunoscute, profilul nu a putut fi citit"),
        ("care nu este în profil", "necomparat cu profilul, care nu a putut fi citit"),
        ("care nu apare în profil", "necomparată cu profilul, care nu a putut fi citit"),
    ];

    public static string Say(string text) => Sentences.Aggregate(text ?? "", (t, x) => t.Replace(x.Said, x.Meant, StringComparison.Ordinal));

    public const string FindingLimit = "Profilul de proceduri nu a putut fi citit, iar regula a rulat fără el: unde textul constatării spune ce (nu) este în profil, aceasta nu a fost verificată.";

    /// <summary>The lists are corrected in place; a description cannot be rewritten after the rule made it, so the finding carries the limit beside it (the report corrects what it prints).</summary>
    public static void Correct(IEnumerable<Finding> findings)
    {
        foreach (var f in findings)
        {
            var lists = new[] { f.Limitations, f.MissingEvidence, f.ContradictingEvidence, f.AlternativeExplanations };
            bool aboutProfile = lists.SelectMany(l => l).Append(f.Description).Append(f.ClassificationReason).Append(f.Title)
                .Any(t => Say(t) != t || t.Contains("profilul de proceduri", StringComparison.OrdinalIgnoreCase) || t.Contains("în profil", StringComparison.OrdinalIgnoreCase));
            foreach (var list in lists)
                for (int i = 0; i < list.Count; i++) list[i] = Say(list[i]);
            if (aboutProfile && !f.Limitations.Contains(FindingLimit)) f.Limitations.Add(FindingLimit);
        }
    }
}
