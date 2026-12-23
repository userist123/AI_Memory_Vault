using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Domain;

/// <summary>
/// What one user investigation actually read. Zero events means "nothing found" only for a controller whose log was read;
/// with no log read the page and the report say that nothing was read.
/// </summary>
public sealed record UserInvestigationCoverage(string User, string DisplayName, DateTimeOffset SinceUtc, DateTimeOffset UntilUtc,
    IReadOnlyList<string> Read, IReadOnlyList<string> NotRead, IReadOnlyList<string> Limited, int Events)
{
    public bool AnythingRead => Read.Count > 0;

    public static UserInvestigationCoverage From(UserInvestigationResult r, IEnumerable<string> controllers, DateTimeOffset sinceUtc, DateTimeOffset untilUtc)
    {
        List<string> read = [], notRead = [], limited = [];
        foreach (var dc in controllers.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var gap = r.Gaps.FirstOrDefault(g => g.Artifact == $"Security pe {dc}");
            if (gap?.Status == EvidenceStatus.NotAvailable) { notRead.Add($"{dc} ({gap.Reason.Trim().TrimEnd('.')})"); continue; }
            read.Add(dc);
            if (gap is not null) limited.Add($"{dc} ({gap.Reason})");
        }
        // without a controller the collector records no gap: the saved result must not look like a clean, empty log
        if (read.Count == 0 && notRead.Count == 0)
            r.Gaps.Add(new EvidenceGap("Security pe controlerele de domeniu", EvidenceStatus.NotAvailable, "nu este scris niciun controler de domeniu",
                "Autentificările utilizatorului nu au fost citite", "Scrieți numele controlerului de domeniu sau rulați întâi inventarul domeniului", "Da"));
        return new(r.User, r.Account?.DisplayName ?? "", sinceUtc, untilUtc, read, notRead, limited, r.Timeline.Count);
    }

    public string Status()
    {
        if (!AnythingRead)
            return "Nu s-a citit niciun jurnal: " + (NotRead.Count == 0 ? "nu este scris niciun controler de domeniu" : string.Join("; ", NotRead)) +
                   $". Nu se poate spune nimic despre activitatea utilizatorului {User}.";
        return $"{RoText.Count(Events, "eveniment", "evenimente")} pentru {User} în jurnalul Security citit de pe {string.Join(", ", Read)}." +
               (NotRead.Count > 0 ? $" Nu s-a citit de pe: {string.Join("; ", NotRead)}." : "") +
               (Limited.Count > 0 ? $" Citire incompletă pe: {string.Join("; ", Limited)}." : "");
    }

    public IReadOnlyList<string> ReportLines() =>
    [
        "Persoana investigată: " + User + (DisplayName.Length > 0 ? $" ({DisplayName})" : ""),
        $"Perioada cercetată: de la {CaseClock.At(SinceUtc)} până la {CaseClock.At(UntilUtc)}",
        "Jurnale citite: " + (AnythingRead ? "Security de pe " + string.Join(", ", Read) : "niciunul"),
        "Jurnale necitite: " + (NotRead.Count > 0 ? "Security de pe " + string.Join("; ", NotRead) : AnythingRead ? "niciunul dintre cele cerute" : "nu a fost cerut niciun controler de domeniu"),
        Status(),
    ];

    /// <summary>Text of an empty timeline in the report; null when nothing was read (then no "nothing found" may be printed).</summary>
    public string? EmptyTimelineText() => AnythingRead
        ? $"Nimic găsit în jurnalul Security de pe {string.Join(", ", Read)} pentru perioada cercetată (s-au căutat numai evenimentele de autentificare și de cont)."
        : null;
}
