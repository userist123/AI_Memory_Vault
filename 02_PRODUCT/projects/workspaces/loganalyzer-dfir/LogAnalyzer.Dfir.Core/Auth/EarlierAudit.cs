using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Auth;

/// <summary>
/// An audit that was on this station and is not in the audit that is here now, as its witness tells it from another folder (tester T6, 23.12.2026). A Windows administrator who deletes the
/// accounts, the key and the audit gets a first start and becomes the primary administrator; the station then looked freshly installed. This is a record, not a lock: an honest
/// reinstallation goes on. Its limit: whoever deletes the witness too leaves nothing to tell, so a station without such a record is not proved to be new.
/// </summary>
/// <param name="Entries">The earlier audit had at least so many entries (the number of the last one its witness saw); 0 when the witness is damaged.</param>
/// <param name="LastUtc">When that witness was last written: the time of its file, which an administrator can change.</param>
/// <param name="Mark">Tells one earlier audit from another, so that each is written once.</param>
/// <param name="File">The witness file, for whoever looks for it.</param>
public sealed record EarlierAudit(long Entries, DateTimeOffset? LastUtc, string Mark, string File)
{
    public const string Event = "auth.earlier_audit";

    private string AtLeast => $"cel puțin {RoText.CountFem(Entries, "intrare", "intrări")}";

    /// <summary>For the person: what was here and that it is gone. It does not say who removed it, nor why.</summary>
    public string Sentence => Entries > 0
        ? $"Pe această stație a existat un jurnal de audit cu {AtLeast}{(LastUtc is { } t ? $", ultima din {StationClock.Romanian(t, "dd.MM.yyyy HH:mm")}, ora României" : "")}. Acum lipsește, în întregime sau în parte."
        : "Pe această stație a existat un jurnal de audit care acum lipsește. Martorul lui este deteriorat și nu mai spune câte intrări avea.";

    internal string Detail => (Entries > 0
        ? $"pe această stație a existat un jurnal de audit cu {AtLeast}{(LastUtc is { } t ? $", ultima din {t.UtcDateTime:yyyy-MM-dd HH:mm} UTC (ora fișierului martor)" : "")}, care lipsește din jurnalul de acum în întregime sau în parte"
        : "pe această stație a existat un jurnal de audit care acum lipsește, iar martorul lui este deteriorat") + $"; martor: {File} ({Mark})";

    /// <summary>
    /// The audits that the witnesses in <paramref name="traces"/> saw and that the lines of <paramref name="audit"/> do not have. A witness still in use that was changed or damaged says
    /// nothing here: the verification of the audit reports it. <paramref name="inUseIsOfAnother"/>: the key is new and that witness was there before it, and it could not be put aside.
    /// </summary>
    internal static IReadOnlyList<EarlierAudit> Missing(IEnumerable<WitnessTrace> traces, HashChain audit, IReadOnlyList<string> lines, bool inUseIsOfAnother = false) =>
        traces.Where(t => (t.Kept || inUseIsOfAnother || audit.Vouches(t)) && (t.Seq <= 0 || !HashChain.Contains(lines, t.Seq, t.Hash)))
            .Select(t => t.Seq > 0 ? new EarlierAudit(t.Seq, t.WrittenUtc, $"{t.Seq}:{t.Hash[..Math.Min(16, t.Hash.Length)]}", t.File) : new EarlierAudit(0, t.WrittenUtc, t.File, t.File))
            .DistinctBy(e => e.Mark).ToList();

    internal bool IsWrittenIn(IEnumerable<string> lines) =>
        lines.Any(l => l.Contains(Event, StringComparison.Ordinal) && l.Contains($"({Mark})", StringComparison.Ordinal));

    /// <summary>
    /// What the audit at <paramref name="auditPath"/> itself says about earlier ones, one sentence for each, times in UTC: for the checks of the control, which read the audit and not the
    /// witness. Empty = none was found by the application, which is not a proof that there was none.
    /// </summary>
    public static IReadOnlyList<string> WrittenIn(string auditPath)
    {
        if (!System.IO.File.Exists(auditPath)) return [];
        var said = new List<string>();
        foreach (var line in HashChain.Lines(HashChain.ReadAllShared(auditPath)).Where(l => l.Contains(Event, StringComparison.Ordinal)))
            try
            {
                if (JsonSerializer.Deserialize<AuthAuditEntry>(line, Json.Line) is { Event: Event } e) said.Add(RoText.Capitalize(e.Detail));
            }
            catch (JsonException) { }                                                                     // a damaged line is what the verification of the audit reports
        return said;
    }
}
