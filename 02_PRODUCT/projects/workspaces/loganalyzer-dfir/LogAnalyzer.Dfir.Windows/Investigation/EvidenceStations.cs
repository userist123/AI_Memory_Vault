using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The computer each piece of evidence is from (tester T7-1). The case host is the computer the case was made on: it is the station of the evidence only
/// for what the application collected there. A file brought from elsewhere is of the computer it names itself (its records, a SYSTEM hive, the SYSTEM
/// hive beside it), else of the only computer the brought files name; else of none that can be told.
/// </summary>
internal sealed class EvidenceStations
{
    public const string Unknown = "stație neprecizată";
    public const string UnknownLimitation = "Stație neprecizată: probele nu spun de pe ce calculator provine această constatare.";

    private readonly string _caseHost;
    private readonly Dictionary<string, List<string>> _names = new(StringComparer.Ordinal);
    private readonly string? _onlyBrought;
    /// <summary>The station of the case as a whole, or <see cref="Unknown"/>.</summary>
    public string CaseStation { get; }

    public EvidenceStations(CaseWorkspace ws, IReadOnlyList<TimelineEvent> timeline)
    {
        _caseHost = ws.Info.Host;
        var evidence = ws.LoadEvidence().ToDictionary(e => e.EvidenceId, StringComparer.Ordinal);
        var written = timeline.Where(e => e.Source != "JumpList" && e.Host.Trim() is not ("" or "-"))   // a Jump List names the computer of the opened file
            .ToLookup(e => e.EvidenceId, e => e.Host.Trim(), StringComparer.Ordinal);
        var here = evidence.Values.Where(e => CollectedHere(e, evidence)).Select(e => e.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var besideSystem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in evidence.Values)
        {
            if (here.Contains(e.EvidenceId)) { _names[e.EvidenceId] = [_caseHost]; continue; }
            var names = written[e.EvidenceId].ToList();
            if (e.SourceType == "system_hive" && ComputerName(ws, e) is { } own)
            {
                names.Add(own);
                if (Folder(e) is { } f) (besideSystem.TryGetValue(f, out var l) ? l : besideSystem[f] = []).Add(own);
            }
            _names[e.EvidenceId] = Distinct(names);
        }
        foreach (var e in evidence.Values.Where(e => e.SourceType == "software_hive" && _names[e.EvidenceId].Count == 0))
            if (Folder(e) is { } f && besideSystem.TryGetValue(f, out var beside)) _names[e.EvidenceId] = Distinct(beside);
        var brought = Distinct(_names.Where(n => !here.Contains(n.Key)).SelectMany(n => n.Value));
        bool oneSystem = ws.Info.Scope.SystemsInScope.Count(s => s.Trim().Length > 0) <= 1;
        _onlyBrought = oneSystem && brought.Count == 1 && (here.Count == 0 || Same(brought[0], _caseHost)) ? brought[0] : null;
        CaseStation = here.Count > 0 && brought.All(n => Same(n, _caseHost)) ? _caseHost : _onlyBrought ?? Unknown;
    }

    /// <summary>
    /// A finding that was given the case host is moved to the station its evidence is from; one whose station the evidence does not tell, to none,
    /// with the reason in its limitations. A finding that names another computer keeps it: its records said it.
    /// </summary>
    public Finding Place(Finding f)
    {
        if (f.Host.Length == 0 || !Same(f.Host, _caseHost) || f.SupportingEvidence.Count == 0) return f;
        var names = Distinct(f.SupportingEvidence.SelectMany(r => _names.GetValueOrDefault(r.EvidenceId) ?? []));
        if (names.Any(n => Same(n, _caseHost))) return f;
        if (names.Count == 0 && _onlyBrought is { } only) names = [only];
        return names.Count == 1 ? Same(names[0], _caseHost) ? f : f.WithHost(names[0]) : f.WithHost("", UnknownLimitation);
    }

    private static string Short(string h) => h.Split('.')[0];
    private static bool Same(string a, string b) => Short(a).Equals(Short(b), StringComparison.OrdinalIgnoreCase);
    private static List<string> Distinct(IEnumerable<string> names) => names.DistinctBy(Short, StringComparer.OrdinalIgnoreCase).ToList();
    private static string? Folder(EvidenceItem e) => e.OriginalPath.Length > 0 ? Path.GetDirectoryName(e.OriginalPath) : null;

    /// <summary>Collected by the application on the computer of the case; a derived copy is from where its parent is.</summary>
    private static bool CollectedHere(EvidenceItem? e, Dictionary<string, EvidenceItem> all)
    {
        for (int depth = 0; e is not null && depth < 8; depth++)
        {
            if (e.AcquisitionMethod.Equals("derived", StringComparison.OrdinalIgnoreCase)) { e = all.GetValueOrDefault(e.ParentEvidenceId ?? ""); continue; }
            return e.Collector.Length > 0 && e.Collector != "Import" && !e.Collector.Contains("remote package", StringComparison.OrdinalIgnoreCase)
                && !e.AcquisitionMethod.Equals("imported", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static string? ComputerName(CaseWorkspace ws, EvidenceItem e)
    {
        if (!ws.TryFullPath(e.StoredPath, out var full) || !File.Exists(full)) return null;
        try
        {
            using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var reg = new RawRegistry(fs);
            var set = reg.OpenKey("Select")?.Value("Current") is { Type: RawValue.RegDword } cur && uint.TryParse(cur.AsText, out var n) && n is >= 1 and <= 999 ? n : 1;
            var name = reg.OpenKey($@"ControlSet{set:000}\Control\ComputerName\ComputerName")?.Value("ComputerName")?.AsText.Trim();
            return string.IsNullOrEmpty(name) ? null : name;
        }
        // an unreadable hive is already a gap of the configuration audit: here it only names no computer
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}
