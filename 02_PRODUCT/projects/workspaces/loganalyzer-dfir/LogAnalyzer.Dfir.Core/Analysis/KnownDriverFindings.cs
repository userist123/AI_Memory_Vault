using System.Text.Json;
using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// DRIVER-KNOWN-VULNERABLE (Medium) and DRIVER-KNOWN-MALICIOUS (High): a driver whose fingerprint, as the case already has it (the driver inventory of Amcache, Sysmon 6 and any other
/// row or file with a SHA-1 or SHA-256), is in the public list <see cref="KnownDrivers"/>. One lookup for each fingerprint and one finding for each driver file of a station, whatever
/// the number of traces. The fingerprint says which file it is; it never says that the weakness was used. A driver without a fingerprint is not compared: the limits of the rule say so.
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
            .OrderByDescending(g => g.Key.Driver.Malicious).ThenBy(g => g.Key.Driver.Name, StringComparer.OrdinalIgnoreCase)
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
        var known = d.Malicious ? "rău intenționat" : "vulnerabil";
        var from = $"lista LOLDrivers din {list.DateText}";
        var where = new List<string>();
        if (loads.Count > 0) where.Add($"Windows l-a încărcat {(loads.Count > 1 ? "de " : "")}{RoText.Times(loads.Count)} ({CaseClock.Span(first, until)}; Sysmon 6)");
        if (seen.Find(s => s.How == Seen.Inventory) is { } kept) where.Add($"este în inventarul de {kept.Kind} al Windows (Amcache), într-o intrare scrisă la {CaseClock.At(kept.At)}");
        if (seen.Exists(s => s.How == Seen.File)) where.Add("fișierul este între probele cazului");
        if (seen.Where(s => s.How == Seen.Record).Select(s => $"{(s.Row!.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) ? s.Row.Source[9..] : s.Row.Source)} {s.Row.EventId}".Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(Clean).ToList() is { Count: > 0 } others)
            where.Add($"amprenta lui apare în {PlainPhrases.List(others, 3, ("sursă", "surse"))}");
        return new Finding
        {
            FindingId = id, RuleId = d.Malicious ? "DRIVER-KNOWN-MALICIOUS" : "DRIVER-KNOWN-VULNERABLE", Title = $"Driver cunoscut ca {known}: {name}",
            Severity = d.Malicious ? Severity.High : Severity.Medium, Category = "Privilege Escalation", MitreTechniqueId = d.Malicious ? "" : "T1068",
            Classification = Classification.Direct, Confidence = Confidence.High, SemanticType = loads.Count > 0 ? SemanticType.Observation : SemanticType.Presence,
            Host = seen.Select(s => s.Host).FirstOrDefault(h => h.Length > 0) ?? host, File = path, FirstSeenUtc = first, LastSeenUtc = until,
            PlainWhat = loads.Count > 0 ? $"Windows a încărcat driverul {PlainPhrases.Q(name)}, care are amprenta unuia cunoscut ca {known} ({from})"
                                        : $"Driverul {PlainPhrases.Q(name)} are amprenta unuia cunoscut ca {known} ({from}); urmele din caz nu arată că a fost încărcat",
            Description = $"Amprenta {(cited[0].Print.Length == 64 ? "SHA-256" : "SHA-1")} {cited[0].Print}{(path.Length > 0 ? $" a fișierului {path}" : "")} este în lista publică LOLDrivers din {list.DateText} (versiunea {list.Commit[..12]}), " +
                          $"la driverele {(d.Malicious ? "rău intenționate" : "vulnerabile")}, {(d.Name.Length > 0 ? $"cu numele {PlainPhrases.Q(d.Name)}" : "fără nume")}. {RoText.Capitalize(string.Join("; ", where))}. " +
                          (d.Malicious ? "Un astfel de driver nu este un produs cu o greșeală, ci unul folosit de atacatori: rulează cu cele mai mari drepturi și poate opri antivirusul sau ascunde programe. "
                                       : "Un driver vulnerabil este de obicei un produs legitim cu o greșeală, lăsat adesea de un program al producătorului calculatorului sau rămas dintr-o versiune neactualizată; cine are deja drepturi de administrator se poate folosi de greșeală ca să oprească antivirusul. ") +
                          (d.Verified ? "" : "Chiar autorii listei notează că intrarea nu este verificată. ") +
                          "De verificat: potrivirea arată care este fișierul, nu că a fost folosit la un atac și nici cine l-a pus pe stație.",
            ClassificationReason = "Potrivire exactă de amprentă cu lista publică LOLDrivers din program.",
            SupportingEvidence = cited.GroupBy(s => s.How).Select(g => g.First()).Concat(cited).Distinct().Take(MaxRefs).Select(s => s.Ref()).ToList(),
            AlternativeExplanations = d.Malicious
                ? ["O copie păstrată pentru analiză sau între probele altui caz.", "O intrare greșită a listei publice."]
                : ["Driver pus de un program legitim: actualizarea BIOS, reglarea plăcii video sau a ventilatoarelor, un antivirus, un joc, o unealtă de administrare.", "O componentă Windows sau a producătorului rămasă neactualizată."],
        };
    }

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
