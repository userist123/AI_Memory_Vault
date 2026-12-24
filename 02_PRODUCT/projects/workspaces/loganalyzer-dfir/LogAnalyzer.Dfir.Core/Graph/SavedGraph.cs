using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Graph;

/// <summary>
/// Analysis/graph.json read back: what <see cref="EvidenceGraph.Snapshot"/> wrote, so a case opened the next day shows the links of its analysis (2026-12-23). The content is data: a file that is not
/// a whole snapshot throws and there is no graph, never a part of one that would read as „these two are not linked”.
/// </summary>
public static class SavedGraph
{
    public const string RelPath = "Analysis/graph.json";
    public const long MaxFileBytes = 256L * 1024 * 1024;

    private sealed class Snapshot
    {
        [JsonPropertyName("schema_version")] public string? SchemaVersion { get; set; }
        public List<Node?>? Entities { get; set; }
        public List<Edge?>? Relationships { get; set; }
    }

    private sealed record Node(string? Id, string? Type, string? Key, string? Label);

    private sealed record Edge(string? RelationshipId, string? SourceEntity, string? TargetEntity, string? Type, string? TimeUtc, string? EvidenceId, string? Locator,
        string? Derivation, string? Classification, string? Confidence, string? Reason);

    private static readonly Dictionary<string, RelationType> Types = Enum.GetValues<RelationType>().ToDictionary(t => ContractNames.Snake(t.ToString()), StringComparer.Ordinal);
    private static readonly Dictionary<string, Classification> Classifications = Enum.GetValues<Classification>().ToDictionary(c => c.ToSpec(), StringComparer.Ordinal);
    private static readonly Dictionary<string, Confidence> Confidences = Enum.GetValues<Confidence>().ToDictionary(c => c.ToSpec(), StringComparer.Ordinal);

    /// <summary>The graph, or null when the file does not exist.</summary>
    /// <exception cref="InvalidDataException">The file is too large, of a newer version or not a whole snapshot.</exception>
    public static EvidenceGraph? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var size = new FileInfo(path).Length;
        if (size > MaxFileBytes) throw new InvalidDataException($"graph.json are {LogAnalyzer.Dfir.Language.RoText.Count(size, "octet", "octeți")}, peste limita de {LogAnalyzer.Dfir.Language.RoText.Number(MaxFileBytes)}; nu a fost citit");
        Snapshot? s;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) s = JsonSerializer.Deserialize<Snapshot>(fs);
        if (s is not { Entities: { } nodes, Relationships: { } edges }) throw new InvalidDataException("graph.json nu are lista entităților sau a legăturilor");
        SchemaVersions.Accept(s.SchemaVersion, "graph.json");
        var g = new EvidenceGraph();
        var byId = new Dictionary<string, Entity>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            if (n is not { Id: { } id, Type: { } type, Key: { } key, Label: { } label }) throw Incomplete();
            var e = g.Add(type, key, label);
            if (e.Id != id || !byId.TryAdd(id, e)) throw new InvalidDataException("graph.json are o entitate al cărei identificator nu este al ei");
        }
        foreach (var x in edges)
        {
            if (x is not { SourceEntity: { } source, TargetEntity: { } target, EvidenceId: { } evidence, Locator: { } locator, Derivation: { } derivation, Reason: { } reason }
                || !byId.TryGetValue(source, out var from) || !byId.TryGetValue(target, out var to) || !Types.TryGetValue(x.Type ?? "", out var type)
                || !Classifications.TryGetValue(x.Classification ?? "", out var classification) || !Confidences.TryGetValue(x.Confidence ?? "", out var confidence)) throw Incomplete();
            var time = Timestamp.Unknown();
            if (!string.IsNullOrEmpty(x.TimeUtc))
                time = DateTimeOffset.TryParse(x.TimeUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? new Timestamp(t, x.TimeUtc, "graph.json") : throw Incomplete();
            try { g.LinkStored(from, type, to, time, evidence, locator, derivation, classification, confidence, reason); }
            catch (ArgumentException) { throw Incomplete(); }   // neither evidence nor a derivation
        }
        return g;
    }

    private static InvalidDataException Incomplete() => new("graph.json are o intrare incompletă");
}
