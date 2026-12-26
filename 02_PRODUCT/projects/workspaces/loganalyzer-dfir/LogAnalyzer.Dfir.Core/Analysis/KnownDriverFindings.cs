using System.Text.Json;
using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// DRIVER-KNOWN-MALICIOUS (High), DRIVER-KNOWN-VULNERABLE and DRIVER-KNOWN-DUAL-USE (Medium): a driver whose fingerprint, as the case already has it (the driver inventory of Amcache, Sysmon 6 and
/// any other row or file with a SHA-1 or SHA-256), is in the public list <see cref="KnownDrivers"/>. One lookup for each fingerprint and one finding for each driver file of a station, whatever
/// the number of traces. The fingerprint says which file it is; it never says that the weakness was used. A driver without a fingerprint is not compared: the limits of the rule say so.
/// Dual use is the driver of an honest program that attackers use too (WinDivert, GMER). It is Medium, as a vulnerable one: which file it is is certain and somebody must say who put it there,
/// because it can stop the antivirus or its connection; alone it accuses nobody, so it is never High.
/// </summary>
public static class KnownDriverFindings
{
    /// <summary>What is lost when the list cannot be read or the step does not end.</summary>
    public const string Lost = "Driverele din caz nu au fost comparate cu lista driverelor cunoscute ca periculoase: lipsa unei constatări nu arată că nu există un astfel de driver";
    internal const int MaxFindings = 60, MaxRefs = 10;
    private const string Sysmon = "EventLog:Microsoft-Windows-Sysmon/Operational", DriverInventory = @"\InventoryDriverBinary\";

    private enum Seen { Loaded, Inventory, File, Record }

    /// <summary>One trace of a listed driver: a row of the timeline or a file of the case.</summary>
    private sealed record Trace(KnownDriver Driver, string Print, TimelineEvent? Row, EvidenceItem? Item)
    {
        public Seen How { get; } = Row is null ? Seen.File : Row.Source == "Amcache" ? Seen.Inventory : IsSysmon(Row) && Row.EventId == "6" ? Seen.Loaded : Seen.Record;
        public DateTimeOffset? At => Row?.Time.Utc;
        /// <summary>Amcache keeps the drivers and the programs apart, and a driver file can be in either.</summary>
        public string Kind => Row!.Locator.Contains(DriverInventory, StringComparison.OrdinalIgnoreCase) ? "drivere" : "programe";
        public string Host => Row?.Host.Trim() is { Length: > 0 } h && h != "-" ? h : "";

        /// <summary>The file the fingerprint belongs to. Sysmon 6 and 7 write it in ImageLoaded, the events about files (15, 23, 26, 29) in TargetFilename; the path of the row is then that of the program that did it.</summary>
        public string Path => Row is null ? Item!.OriginalPath.Length > 0 ? Item.OriginalPath : Item.OriginalName
            : new[] { IsSysmon(Row) ? Row.Fields.GetValueOrDefault("ImageLoaded", "") : "", IsSysmon(Row) ? Row.Fields.GetValueOrDefault("TargetFilename", "") : "", Row.Path }.FirstOrDefault(p => p.Length > 0) ?? Row.Process;

        public EvidenceRef Ref()
        {
            if (Row is null) return new(Item!.EvidenceId, "file", "fișier cu amprenta din listă", Item.Sha256, $"SHA-256 {Print}");
            var (quote, time, channel) = EvidenceQuote.From(Row);
            return new(Row.EvidenceId, Row.Locator, How switch { Seen.Loaded => "încărcarea driverului (Sysmon 6)", Seen.Inventory => $"fișierul în inventarul de {Kind} al Windows (Amcache)", _ => "înregistrare cu amprenta din listă" },
                Row.SourceSha256, quote, time, channel);
        }
    }

    private static bool IsSysmon(TimelineEvent e) => e.Source.Equals(Sysmon, StringComparison.OrdinalIgnoreCase);

    /// <param name="host">The station of the case, for traces that do not name theirs.</param>
    /// <param name="read">The list; the one in use when null.</param>
    public static ConfigAuditResult Evaluate(IEnumerable<EvidenceItem> evidence, IEnumerable<TimelineEvent> timeline, string host, Func<string> nextId, Func<KnownDrivers>? read = null)
    {
        var res = new ConfigAuditResult();
        KnownDrivers list;
        try { list = read is null ? KnownDrivers.Default : read(); }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            res.Gaps.Add(new EvidenceGap("Lista driverelor cunoscute (LOLDrivers)", EvidenceStatus.Failed, $"lista din program nu a putut fi citită: {ErrorText.Of(ex)}", Lost,
                "Reinstalați programul sau pachetul de date, apoi rulați din nou analiza", "Da"));
            return res;
        }

        var traces = new List<Trace>();
        foreach (var item in evidence)
            if (list.Find(item.Sha256) is { } d) traces.Add(new(d, item.Sha256.ToUpperInvariant(), null, item));
        var stations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string last = "";
        foreach (var e in timeline)
        {
            if (!ReferenceEquals(e.Host, last) && (last = e.Host).Trim() is { Length: > 0 } h && h != "-") stations.Add(Station(h));
            foreach (var print in Prints(e))
                if (list.Find(print) is { } d) { traces.Add(new(d, print.ToUpperInvariant(), e, null)); break; }
        }

        // a trace that does not name its station belongs to the only one there is; with several it stays apart
        var only = stations.Count == 1 ? stations.First() : "";
        var drivers = traces.GroupBy(t => (t.Driver, Station: (t.Host.Length > 0 ? Station(t.Host) : only).ToLowerInvariant()))
            .OrderByDescending(g => g.Key.Driver.Kind == KnownDriverKind.Malicious).ThenBy(g => g.Key.Driver.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Driver.Sha256 + g.Key.Driver.Sha1, StringComparer.Ordinal).ThenBy(g => g.Key.Station, StringComparer.Ordinal).ToList();
        foreach (var g in drivers.Take(MaxFindings)) res.Findings.Add(Make(g.Key.Driver, [.. g], list, host, nextId()));
        if (drivers.Count > MaxFindings)
            res.Gaps.Add(new EvidenceGap("Driverele cunoscute ca periculoase", EvidenceStatus.Partial,
                $"s-au găsit {RoText.Count(drivers.Count, "driver", "drivere")} cu amprenta în lista LOLDrivers; numai primele {MaxFindings} au constatarea lor",
                "Celelalte nu apar între constatări", "Căutați în cronologie după amprentă", "Da"));
        return res;
    }

    private static Finding Make(KnownDriver d, List<Trace> seen, KnownDrivers list, string host, string id)
    {
        // the times of the finding are those of the loads: the inventory has the time when Windows wrote the entry, which is no act of the driver
        var loads = seen.Where(s => s.How == Seen.Loaded).OrderBy(s => s.At ?? DateTimeOffset.MaxValue).ToList();
        var cited = loads.Count > 0 ? loads : seen;
        DateTimeOffset? first = loads.Min(s => s.At), until = loads.Max(s => s.At);
        var path = Clean(cited.Select(s => s.Path).FirstOrDefault(p => p.Length > 0) ?? "");
        var name = PlainPhrases.Leaf(path) is { Length: > 0 } leaf ? leaf : d.Name.Length > 0 ? d.Name : "fără nume";
        var known = d.Kind switch { KnownDriverKind.Malicious => "cunoscut ca rău intenționat", KnownDriverKind.Legitimate => "legitim, folosit și de atacatori", _ => "cunoscut ca vulnerabil" };
        var (does, abused, watches) = d.Kind == KnownDriverKind.Legitimate ? Purpose(d.Name) : ("", "", false);
        var from = $"{(does.Length > 0 ? does + "; " : "")}lista LOLDrivers din {list.DateText}";
        var where = new List<string>();
        if (loads.Count > 0) where.Add($"Windows l-a încărcat {(loads.Count > 1 ? "de " : "")}{RoText.Times(loads.Count)} ({CaseClock.Span(first, until)}; Sysmon 6)");
        if (seen.Find(s => s.How == Seen.Inventory) is { } kept) where.Add($"este în inventarul de {kept.Kind} al Windows (Amcache), într-o intrare scrisă la {CaseClock.At(kept.At)}");
        if (seen.Exists(s => s.How == Seen.File)) where.Add("fișierul este între probele cazului");
        if (seen.Where(s => s.How == Seen.Record).Select(s => $"{(s.Row!.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) ? s.Row.Source[9..] : s.Row.Source)} {s.Row.EventId}".Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(Clean).ToList() is { Count: > 0 } others)
            where.Add($"amprenta lui apare în {PlainPhrases.List(others, 3, ("sursă", "surse"))}");
        return new Finding
        {
            FindingId = id, RuleId = d.Kind switch { KnownDriverKind.Malicious => "DRIVER-KNOWN-MALICIOUS", KnownDriverKind.Legitimate => "DRIVER-KNOWN-DUAL-USE", _ => "DRIVER-KNOWN-VULNERABLE" },
            Title = $"Driver {known}: {name}", Severity = d.Kind == KnownDriverKind.Malicious ? Severity.High : Severity.Medium,
            Category = d.Kind == KnownDriverKind.Legitimate ? "Execution" : "Privilege Escalation", MitreTechniqueId = d.Kind == KnownDriverKind.Vulnerable ? "T1068" : "",
            Classification = Classification.Direct, Confidence = Confidence.High, SemanticType = loads.Count > 0 ? SemanticType.Observation : SemanticType.Presence,
            Host = seen.Select(s => s.Host).FirstOrDefault(h => h.Length > 0) ?? host, File = path, FirstSeenUtc = first, LastSeenUtc = until,
            PlainWhat = loads.Count > 0 ? $"Windows a încărcat driverul {PlainPhrases.Q(name)}, care are amprenta unuia {known} ({from})"
                                        : $"Driverul {PlainPhrases.Q(name)} are amprenta unuia {known} ({from}); urmele din caz nu arată că a fost încărcat",
            Description = $"Amprenta {(cited[0].Print.Length == 64 ? "SHA-256" : "SHA-1")} {cited[0].Print}{(path.Length > 0 ? $" a fișierului {path}" : "")} este în lista publică LOLDrivers din {list.DateText} (versiunea {list.Commit[..12]}), " +
                          $"la driverele {(d.ListedAs == KnownDriverKind.Malicious ? "rău intenționate" : "vulnerabile")}, {(d.Name.Length > 0 ? $"cu numele {PlainPhrases.Q(d.Name)}" : "fără nume")}. {RoText.Capitalize(string.Join("; ", where))}. " +
                          (d.Kind == d.ListedAs ? "" : d.Kind switch
                          {
                              KnownDriverKind.Malicious => "Descrierea din listă arată însă un fișier rău intenționat sau adus de uneltele unor atacatori; aici este socotit după descriere. ",
                              KnownDriverKind.Vulnerable => "Descrierea din listă arată însă o greșeală a driverului, nu o folosire de către atacatori; aici este socotit după descriere. ",
                              _ => $"Descrierea din listă arată însă un driver legitim{(does.Length > 0 ? ", al unui program care " + does : "")}; aici este socotit după descriere. ",
                          }) +
                          d.Kind switch
                          {
                              KnownDriverKind.Malicious => "Un driver rău intenționat este de regulă un fișier folosit la atacuri sau făcut ca să ascundă programe ori să oprească antivirusul, nu un produs cu o greșeală; rulează cu cele mai mari drepturi pe calculator. " +
                                  "Numele lui poate fi al unui produs cunoscut, copiat de atacatori: contează amprenta, nu numele. ",
                              KnownDriverKind.Vulnerable => "Un driver vulnerabil este de obicei un produs legitim cu o greșeală, lăsat adesea de un program al producătorului calculatorului sau rămas dintr-o versiune neactualizată; " +
                                  "de greșeală se poate folosi cine are deja drepturi de administrator, iar la unele drivere și un cont obișnuit, de exemplu ca să oprească antivirusul. " +
                                  "Dacă fișierul este o componentă Windows, greșeala se repară prin instalarea actualizărilor Windows, nu prin dezinstalare; pe o stație izolată, administratorul le instalează de pe un suport aprobat. ",
                              // on a station with classified documents what records the keys and the screen is never nothing (review R37-2)
                              _ => (watches ? $"Driverul ține de un program de supraveghere, care poate înregistra parole și texte din documente; îl folosesc și atacatorii, {abused}. Prezența lui nu arată dacă a înregistrat ceva. " +
                                      "Dacă nu a fost aprobat în scris, anunțați imediat structura de securitate. "
                                  : $"Un astfel de driver nu arată singur nimic rău, dar îl folosesc și atacatorii{(abused.Length > 0 ? ", " + abused : "")}. ") + "Contează cine l-a pus pe stație și cu ce program. ",
                          } +
                          (d.Verified ? "" : "Chiar autorii listei notează că intrarea nu este verificată. ") +
                          "De verificat: potrivirea arată care este fișierul, nu că a fost folosit la un atac și nici cine l-a pus pe stație.",
            ClassificationReason = "Potrivire exactă de amprentă cu lista publică LOLDrivers din program.",
            SupportingEvidence = cited.GroupBy(s => s.How).Select(g => g.First()).Concat(cited).Distinct().Take(MaxRefs).Select(s => s.Ref()).ToList(),
            AlternativeExplanations = d.Kind switch
            {
                KnownDriverKind.Malicious => ["O copie păstrată pentru analiză sau între probele altui caz.", "Un test de securitate aprobat, care a folosit o astfel de unealtă.", "O intrare greșită a listei publice."],
                KnownDriverKind.Legitimate => ["Programul de care ține driverul, folosit cu aprobare de un tehnician sau de organizație.", "Un alt program legitim, livrat cu același driver."],
                _ => ["Driver pus de un program legitim: actualizarea BIOS, reglarea plăcii video sau a ventilatoarelor, un antivirus, un joc, o unealtă de administrare.", "O componentă Windows sau a producătorului rămasă neactualizată."],
            },
        };
    }

    /// <summary>
    /// What the honest program of a driver does and what attackers use it for, by the name the list gives the driver, from the list's own entries; "" for one that this version does not know. <c>Watches</c>: the
    /// program records what the user of the station types and sees.
    /// </summary>
    private static (string Does, string Abused, bool Watches) Purpose(string name) => name.ToLowerInvariant() switch
    {
        "windivert.sys" => ("captează și filtrează traficul de rețea", "ca să taie legătura antivirusului cu rețeaua", false),
        "gmer64.sys" => ("caută programe ascunse (rootkit)", "ca să oprească antivirusul", false),
        "tm_filter.sys" or "tmfsdrv2.sys" => ("înregistrează tastele apăsate și ecranul, pentru supravegherea calculatorului", "ca să supravegheze pe ascuns", true),
        _ => ("", "", false),
    };

    private static readonly string[] Single = ["SHA256", "SHA1"], Several = ["Hashes", "Hash"];

    /// <summary>The fingerprints a row carries: its own hash, and the fields of the parsers and of Sysmon.</summary>
    private static IEnumerable<string> Prints(TimelineEvent e)
    {
        if (e.Hash.Length > 0) yield return e.Hash.Trim();
        if (e.Fields.Count == 0) yield break;
        foreach (var field in Single)
            if (e.Fields.TryGetValue(field, out var one) && one.Length > 0) yield return one.Trim();
        foreach (var field in Several)
            if (e.Fields.TryGetValue(field, out var all) && all.Length > 0)
                foreach (var h in HashSetMatcher.ParseHashesField(all)) yield return h;
    }

    private static string Station(string host) => System.Net.IPAddress.TryParse(host, out _) || host.IndexOf('.') is not (> 0 and var dot) ? host : host[..dot];

    private static string Clean(string s) => Correlation.Visible(PlainPhrases.Cut(s, 300));
}
