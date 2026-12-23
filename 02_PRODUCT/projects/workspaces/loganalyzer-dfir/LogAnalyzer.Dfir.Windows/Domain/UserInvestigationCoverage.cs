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
            var gaps = r.Gaps.Select(g => (Gap: g, What: MissingOn(g.Artifact, dc))).Where(g => g.What.Length > 0).ToList();
            if (gaps.Find(g => g.What == Log && g.Gap.Status == EvidenceStatus.NotAvailable).Gap is { } refused) { notRead.Add($"{dc} ({refused.Reason.Trim().TrimEnd('.')})"); continue; }
            read.Add(dc);
            // a part of the log that is not looked for („Tichete de serviciu Kerberos pe …”) is named with its reason
            limited.AddRange(gaps.Select(g => $"{dc} ({(g.What == Log ? "" : char.ToLower(g.What[0]) + g.What[1..] + ": ")}{g.Gap.Reason.Trim().TrimEnd('.')})"));
        }
        // without a controller the collector records no gap: the saved result must not look like a clean, empty log
        if (read.Count == 0 && notRead.Count == 0)
            r.Gaps.Add(new EvidenceGap("Security pe controlerele de domeniu", EvidenceStatus.NotAvailable, "nu este scris niciun controler de domeniu",
                "Autentificările utilizatorului nu au fost citite", "Scrieți numele controlerului de domeniu sau rulați întâi inventarul domeniului", "Da"));
        return new(r.User, r.Account?.DisplayName ?? "", sinceUtc, untilUtc, read, notRead, limited, r.Timeline.Count);
    }

    private const string Log = "Security", On = " pe ";

    /// <summary>What a gap says is missing („Security”, „Tichete de serviciu Kerberos”) when it is of this controller, written with its short name or with the full one; else empty.</summary>
    private static string MissingOn(string artifact, string dc)
    {
        int at = artifact.LastIndexOf(On, StringComparison.Ordinal);
        return at > 0 && SameController(artifact[(at + On.Length)..].Trim(), dc.Trim()) ? artifact[..at].Trim() : "";
    }

    private static bool SameController(string a, string b)
    {
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Contains('.') == b.Contains('.') || System.Net.IPAddress.TryParse(a, out _) || System.Net.IPAddress.TryParse(b, out _)) return false;   // two full names, two short ones, an address
        return a.Split('.')[0].Equals(b.Split('.')[0], StringComparison.OrdinalIgnoreCase);
    }

    private string Missing => (NotRead.Count > 0 ? $" Nu s-a citit de pe: {string.Join("; ", NotRead)}." : "") + (Limited.Count > 0 ? $" Citire incompletă pe: {string.Join("; ", Limited)}." : "");

    public string Status()
    {
        if (!AnythingRead)
            return "Nu s-a citit niciun jurnal: " + (NotRead.Count == 0 ? "nu este scris niciun controler de domeniu" : string.Join("; ", NotRead)) +
                   $". Nu se poate spune nimic despre activitatea utilizatorului {User}.";
        return $"{RoText.Count(Events, "eveniment", "evenimente")} pentru {User} în jurnalul Security citit de pe {string.Join(", ", Read)}." + Missing;
    }

    public IReadOnlyList<string> ReportLines() =>
    [
        "Persoana investigată: " + User + (DisplayName.Length > 0 ? $" ({DisplayName})" : ""),
        $"Perioada cercetată: de la {CaseClock.At(SinceUtc)} până la {CaseClock.At(UntilUtc)}",
        "Jurnale citite: " + (AnythingRead ? "Security de pe " + string.Join(", ", Read) : "niciunul"),
        "Jurnale necitite: " + (NotRead.Count > 0 ? "Security de pe " + string.Join("; ", NotRead) : AnythingRead ? "niciunul dintre cele cerute" : "nu a fost cerut niciun controler de domeniu"),
        Status(),
    ];

    /// <summary>Text of an empty timeline in the report; null when nothing was read (then no "nothing found" may be printed). "Nothing found" is said only when everything that was asked for was read.</summary>
    public string? EmptyTimelineText() => !AnythingRead ? null
        : Missing.Length == 0 ? $"Nimic găsit în jurnalul Security de pe {string.Join(", ", Read)} pentru perioada cercetată (s-au căutat numai evenimentele de autentificare și de cont)."
        : $"Niciun eveniment în ce s-a citit din jurnalul Security de pe {string.Join(", ", Read)} pentru perioada cercetată, dar căutarea nu este completă.{Missing} Nu se poate spune că utilizatorul {User} nu are activitate.";
}
