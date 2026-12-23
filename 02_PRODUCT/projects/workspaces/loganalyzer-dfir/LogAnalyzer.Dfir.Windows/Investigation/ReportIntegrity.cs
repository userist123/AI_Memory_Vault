using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// Re-verifies every evidence item of the case when a report is produced. Results derived from a source whose hash no
/// longer matches acquisition (or whose file is gone) are invalid; the report says so instead of presenting them as current.
/// A source that is empty or of an unexpected format but still matches its acquisition hash is not invalid: it was simply
/// not interpreted, and the report says that as a separate notice.
/// </summary>
public static class ReportIntegrity
{
    /// <param name="AllIntact">No source is missing, changed or impossible to re-read.</param>
    /// <param name="HasNotices">At least one source matches its hash but was not interpreted (empty or unexpected format).</param>
    /// <param name="DeletedNames">An evidence file has the name of one that the change journal of the case shows deleted before the import.</param>
    public sealed record Result(bool AllIntact, IReadOnlyList<PreflightResult> Items, string Banner, bool HasNotices = false, bool DeletedNames = false);

    public static Result Check(InvestigationResult r)
    {
        // A stored path outside the case folder (audit #17) counts as missing evidence: it is never read.
        var evidence = r.Case.LoadEvidence();
        var items = evidence.Select(e => r.Case.TryFullPath(e.StoredPath, out var full)
            ? EvidencePreflight.Check(e, full)
            : new PreflightResult(e.EvidenceId, PreflightStatus.Missing, 0, "", e.Sha256, "", $"{LogAnalyzer.Dfir.Case.CaseWorkspace.OutsideCaseReason}: {e.StoredPath}")).ToList();
        var invalid = items.Where(i => i.IsIntegrityFailure).ToList();
        var unreadable = items.Where(i => i.Status is PreflightStatus.Unreadable or PreflightStatus.Locked).ToList();
        var notices = items.Where(i => i.Status == PreflightStatus.FormatMismatch).ToList();

        var parts = new List<string>();
        if (invalid.Count > 0)
            parts.Add($"REZULTATE INVALIDE pentru {invalid.Count} din {LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "element de probă", "elemente de probă")}: {string.Join(", ", invalid.Select(b => $"{b.EvidenceId} {b.SpecStatus}"))}. " +
                      "Constatările și evenimentele care provin din aceste elemente de probă nu mai pot fi atribuite sursei achiziționate.");
        if (unreadable.Count > 0)
            parts.Add($"Integritatea nu a putut fi verificată pentru {unreadable.Count} din {LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "element de probă", "elemente de probă")} (fișier blocat sau ilizibil la generarea raportului): " +
                      string.Join(", ", unreadable.Select(b => $"{b.EvidenceId} {b.SpecStatus}")) + ".");
        if (invalid.Count == 0 && unreadable.Count == 0)
            parts.Add($"Integritatea elementelor de probă verificată la generarea raportului: {Unchanged(evidence)}");
        var deleted = DeletedBefore(evidence, r.Timeline);
        if (deleted.Length > 0) parts.Add(deleted);
        if (notices.Count > 0)
            parts.Add("Elemente de probă neinterpretate: " + string.Join("; ", notices.Select(n => $"{n.EvidenceId}: {n.FormatNotice}")) + ".");

        var banner = string.Join(" ", parts);
        var intact = invalid.Count == 0 && unreadable.Count == 0;
        if (!intact) r.Case.Audit("report.integrity_failed", banner);
        return new Result(intact, items, banner, notices.Count > 0, deleted.Length > 0);
    }

    /// <summary>
    /// A file that somebody copied into the case. What the application collected, also through the package of another station, has its history in the case (the collection record, the custody log);
    /// only the import brings files: in a case of an earlier version a collector too wrote „imported” for what it copied itself.
    /// </summary>
    private static bool Brought(EvidenceItem e) => e.AcquisitionMethod == "imported" && e.Collector == "Import";

    /// <summary>
    /// What an equal hash proves (P3-8): the file is the one that entered the case. Of a file brought by somebody the case does not know what happened to it before that hour, and the report says so
    /// instead of „identic cu cel de la achiziție”.
    /// </summary>
    internal static string Unchanged(IReadOnlyList<EvidenceItem> evidence)
    {
        if (evidence.Count == 0) return "niciun element de probă în caz.";
        var brought = evidence.Where(Brought).ToList();
        string all = RoText.Count(evidence.Count, "element de probă", "elemente de probă"), have = evidence.Count == 1 ? "are" : "au";
        if (brought.Count == 0) return $"{all} {have} aceeași amprentă SHA-256 ca la colectare.";
        DateTimeOffset first = brought.Min(e => e.AcquiredAtUtc), last = brought.Max(e => e.AcquiredAtUtc);
        string when = CaseClock.Between(first, last), hour = CaseClock.At(first) == CaseClock.At(last) ? "înainte de această oră" : "înainte de aducere";
        return brought.Count == evidence.Count
            ? $"{all} {have} aceeași amprentă SHA-256 ca la aducerea {(evidence.Count == 1 ? "lui" : "lor")} în caz, {when}; ce s-a întâmplat cu {(evidence.Count == 1 ? "el" : "ele")} {hour} nu este documentat în caz."
            : $"{all} au aceeași amprentă SHA-256 ca la intrarea lor în caz; {(brought.Count == 1 ? "unul a fost adus" : $"{brought.Count} au fost aduse")} ca fișier, {when}, iar ce s-a întâmplat cu {(brought.Count == 1 ? "el" : "ele")} {hour} nu este documentat în caz.";
    }

    private static readonly string[] Gone = ["File delete", "FILE_DELETE"], Made = ["File create", "FILE_CREATE", "Rename: new name", "RENAME_NEW_NAME"];

    /// <summary>
    /// The files brought into the case under a name that the change journal of the same case shows deleted before that, and never made again: they cannot come straight from that disk, so whoever brought
    /// them has to say from which copy they are. Only the same whole name counts; empty when there is none.
    /// </summary>
    internal static string DeletedBefore(IReadOnlyList<EvidenceItem> evidence, IReadOnlyList<TimelineEvent> timeline)
    {
        // a file taken from a shadow copy says by its path where it comes from
        var brought = evidence.Where(e => Brought(e) && e.OriginalName.Length > 0 && !e.OriginalPath.Contains("HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase)).ToList();
        var names = brought.Select(e => e.OriginalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the text of the row holds the reason of the journal also in a case opened again, whose rows have no fields
        static bool Says(TimelineEvent e, string[] reasons) => (e.Fields.GetValueOrDefault("Reason") is { Length: > 0 } reason ? reason : e.Summary) is var said && reasons.Any(x => said.Contains(x, StringComparison.Ordinal));
        var last = new Dictionary<string, TimelineEvent>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in timeline.Where(e => e.Source == "USN" && e.Time.Utc is not null))
            if (WinPath.GetFileName(e.Path) is { Length: > 0 } name && names.Contains(name) && (Says(e, Gone) || Says(e, Made)) && (!last.TryGetValue(name, out var before) || e.Time.Utc >= before.Time.Utc)) last[name] = e;
        var gone = brought.Where(e => last.TryGetValue(e.OriginalName, out var row) && Says(row, Gone) && row.Time.Utc < e.AcquiredAtUtc).ToList();
        if (gone.Count == 0) return "";
        var rows = gone.Select(e => last[e.OriginalName]).ToList();
        bool one = gone.Count == 1;
        string from = "(copie de umbră, copie de siguranță sau o colectare mai veche)", when = CaseClock.Between(rows.Min(x => x.Time.Utc), rows.Max(x => x.Time.Utc));
        return $"{RoText.Count(gone.Count, "element de probă", "elemente de probă")} ({Some(gone.Select(e => e.EvidenceId))}) {(one ? "are numele unui fișier" : "au numele unor fișiere")} pe care jurnalul discului ({Some(rows.Select(x => x.EvidenceId))}) "
             + $"{(one ? "îl arată șters" : "le arată șterse")} {when}, înainte de aducerea {(one ? "lui" : "lor")} în caz: cine {(one ? "l-a" : "le-a")} adus trebuie să arate din ce copie {(one ? "provine" : "provin")} {from}.";
    }

    private static string Some(IEnumerable<string> ids)
    {
        var all = ids.Distinct(StringComparer.Ordinal).ToList();
        return string.Join(", ", all.Take(6)) + (all.Count > 6 ? $" și încă {all.Count - 6}" : "");
    }
}
