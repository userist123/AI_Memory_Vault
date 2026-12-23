using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>
/// The computer each record of the case is about (review 2026-12-23, H2): two sources confirm each other only when they are from the same one. A record says it itself (an event, a
/// transcript), or its file was collected on the station of the case. A file brought from elsewhere that names no computer is of the only station of the case, and of an unknown one
/// as soon as the case holds several or was opened for several: then it proves nothing together with another source.
/// </summary>
public sealed class CaseStations
{
    private readonly string _caseHost;
    private readonly IReadOnlyDictionary<string, EvidenceItem> _evidence;
    /// <summary>Which names are of one computer, as the analysis reads them too; the scope of the case is read with the records.</summary>
    private readonly StationNames _names;
    /// <summary>The last name a log gives to its computer, for each earlier one it holds.</summary>
    private readonly Dictionary<(string EvidenceId, string Name), string> _lastInLog = [];
    /// <summary>The case holds files collected on its own station, and nothing that was brought into it names a computer.</summary>
    private readonly bool _broughtFilesNameNone;

    /// <summary>The stations the case holds records of, one name each.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>The systems the case was opened for (its scope). With several, a brought file that names no computer may be of any of them, also when the records name only one.</summary>
    public IReadOnlyList<string> InScope { get; }

    public CaseStations(CaseInfo info, IReadOnlyDictionary<string, EvidenceItem> evidence, IEnumerable<TimelineRow> rows)
    {
        _caseHost = StationNames.Clean(info.Host); _evidence = evidence;
        var scope = info.Scope.SystemsInScope.Select(StationNames.Clean).Where(s => s.Length > 0).ToList();
        // a snapshot of the station has no rows of its own
        bool collectedHere = evidence.Values.Any(e => e.SourceType is "live_snapshot" or "airgap_facts" && CollectedHere(e)), broughtNamed = false;
        var logs = new List<(string EvidenceId, List<(string Name, TimelineRow Row)> Named)>();
        foreach (var log in rows.GroupBy(r => r.EvidenceId, StringComparer.Ordinal))
        {
            bool here = CollectedHere(evidence.GetValueOrDefault(log.Key));
            collectedHere |= here;
            var named = log.Select(r => (Name: NameIn(r), Row: r)).Where(x => x.Name.Length > 0).ToList();
            if (named.Count == 0) continue;
            broughtNamed |= !here;
            logs.Add((log.Key, named));
        }
        _broughtFilesNameNone = collectedHere && !broughtNamed;
        List<string> station = collectedHere && _caseHost.Length > 0 ? [_caseHost] : [];
        _names = new(logs.SelectMany(l => l.Named).Select(x => (x.Name, x.Row.Time)), [.. station, .. scope]);
        if (!HoldsTwoRegistries())
            foreach (var (evidenceId, named) in logs) Renamed(evidenceId, named);
        Names = _names.InRecords.Concat(station).Select(_names.Of).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        InScope = scope.Select(s => _names.Of(s) ?? s).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The station a cited record is from: "" = the only station of the case, which nothing names; null = not known.</summary>
    public string? Of(ResolvedRef r)
    {
        var named = r.Rows.Select(row => (row.EvidenceId, Name: NameIn(row))).Where(x => x.Name.Length > 0)
            .Select(x => _names.Of(_lastInLog.GetValueOrDefault((x.EvidenceId, _names.Whole(x.Name).ToUpperInvariant()), x.Name))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (named.Count > 0) return named.Count == 1 ? named[0] : null;
        if (CollectedHere(r.Item) && _caseHost.Length > 0) return _names.Of(_caseHost);
        if (InScope.Count > 1) return null;
        return Names.Count == 0 ? "" : Names.Count == 1 && !_broughtFilesNameNone ? Names[0] : null;
    }

    /// <summary>Collected by the application on the station of the case (the pipeline's own test); a derived file is from where its parent is.</summary>
    private bool CollectedHere(EvidenceItem? e)
    {
        for (int depth = 0; e is not null && depth < 8; depth++)
        {
            if (e.AcquisitionMethod.Equals("derived", StringComparison.OrdinalIgnoreCase)) { e = _evidence.GetValueOrDefault(e.ParentEvidenceId ?? ""); continue; }
            return e.Collector.Length > 0 && e.Collector != "Import" && !e.Collector.Contains("remote package", StringComparison.OrdinalIgnoreCase)
                && !e.AcquisitionMethod.Equals("imported", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>The computer a record is about. A Jump List writes the computer on which the opened file was, which is another thing.</summary>
    private static string NameIn(TimelineRow r) => r.Source == "JumpList" ? "" : StationNames.Clean(r.Host);

    /// <summary>
    /// A station was renamed when its own log shows it: the file is the log of one channel, and its records say it by their order (<see cref="StationNames.RenamedIn"/>). Records gathered from
    /// several computers (forwarded events, a merged table) show no rename, whatever the order of the names. The doubt keeps the names apart: one station taken for two loses a confirmation, two
    /// taken for one would give a false one.
    /// </summary>
    private void Renamed(string evidenceId, List<(string Name, TimelineRow Row)> named)
    {
        if (named.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() < 2) return;
        if (!IsLogOfOneChannel(_evidence.GetValueOrDefault(evidenceId), named)) return;
        var names = _names.RenamedIn(named.ConvertAll(x => (x.Name, x.Row.Locator)));
        foreach (var older in names.SkipLast(1)) _lastInLog[(evidenceId, older.ToUpperInvariant())] = names[^1];
    }

    /// <summary>
    /// The log Windows itself keeps for one channel: the name of the file (or the collector) says the channel, and its records say the same one. The records of a log of forwarded events keep the
    /// channel they were first written in.
    /// </summary>
    private static bool IsLogOfOneChannel(EvidenceItem? e, List<(string Name, TimelineRow Row)> named)
    {
        const string log = "EventLog:";
        var channel = named[0].Row.Source;
        if (e is null || !channel.StartsWith(log, StringComparison.OrdinalIgnoreCase) || named.Any(x => !x.Row.Source.Equals(channel, StringComparison.OrdinalIgnoreCase))) return false;
        if (new[] { e.SourceType, e.OriginalName, e.StoredPath, channel }.Any(n => n.Contains("Forwarded", StringComparison.OrdinalIgnoreCase))) return false;
        return e.SourceType.Equals(channel, StringComparison.OrdinalIgnoreCase) || e.SourceType == "evtx";   // the type of the logs a remote package takes from its station
    }

    /// <summary>
    /// A computer has one SYSTEM and one SOFTWARE hive, with its name and its product identifier: with two in the case, two names are two computers. The hives of the station of the case, taken more
    /// than once, and the older copies Windows keeps (backup, shadow copy, Windows.old) are of one.
    /// </summary>
    private bool HoldsTwoRegistries() => new[] { "system_hive", "software_hive" }.Any(type =>
        _evidence.Values.Where(e => e.SourceType == type && !e.Notes.Contains("Sursă istorică", StringComparison.Ordinal))
            .Select(e => CollectedHere(e) ? "" : e.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() > 1);
}
