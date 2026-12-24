using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Graph;

/// <summary>One edge seen from a chosen entity: which way it points, what it links to, and what supports it.</summary>
public sealed record GraphEdgeRow(
    string Direction, string Relation, string OtherId, string OtherType, string OtherLabel, string TimeUtc, string Classification,
    string Confidence, string Support, string Reason);

/// <summary>
/// Read-only queries the application shows over an Evidence Graph: find entities by text, list an entity's edges with their
/// evidence (EvidenceId + locator) or derivation, and the shortest path between two entities. The classification of an edge is shown with the Romanian
/// state label of <see cref="StateLabels.ForClassification"/> (Observat, Corelat, Deducție, Nedemonstrat): one mapping for the whole application.
/// </summary>
public static class GraphExplorer
{
    /// <summary>The Romanian name of an entity type. The graph and its snapshot keep the code; only what a person reads is translated.</summary>
    public static string TypeLabel(string type) => type switch
    {
        "Host" or "Computer" => "Calculator", "File" => "Fișier", "Finding" => "Constatare", "Device" => "Dispozitiv", "User" or "Account" => "Cont",
        "Group" => "Grup", "Service" => "Serviciu", "Task" => "Sarcină planificată", "RegistryKey" => "Cheie de registru",
        "Domain" => "Nume de internet", "AdDomain" => "Domeniu Windows", "IpAddress" => "Adresă IP", "Threat" => "Amenințare", "Control" => "Cerință",
        _ => type,
    };

    /// <summary>The Romanian name of a relation, read from the source to the target (the arrow of the row says which end is the chosen entity).</summary>
    public static string RelationLabel(RelationType type) => type switch
    {
        RelationType.Executed => "a rulat", RelationType.Spawned => "a pornit", RelationType.ConnectedTo => "conectat la", RelationType.Resolved => "are adresa",
        RelationType.Authenticated => "autentificat la", RelationType.Created => "a creat", RelationType.Modified => "a modificat", RelationType.Deleted => "a șters",
        RelationType.Persisted => "pornește prin", RelationType.Loaded => "a accesat la pornire", RelationType.Installed => "instalat pe", RelationType.LoggedOn => "conectat în",
        RelationType.MemberOf => "membru al", RelationType.AuthorizedBy => "autorizat de", RelationType.Violates => "încalcă", RelationType.Satisfies => "îndeplinește",
        RelationType.Supports => "susține", RelationType.Contradicts => "contrazice", RelationType.DerivedFrom => "provine din", RelationType.PartOf => "parte din",
        RelationType.DependsOn => "depinde de", RelationType.Downloaded => "sursă pentru", RelationType.Opened => "a deschis", RelationType.Detected => "detectată în",
        RelationType.HasShortcutTo => "are o scurtătură spre",
        RelationType.Accessed => "a accesat", RelationType.Copied => "a copiat", RelationType.Changed => "a schimbat", RelationType.Transmitted => "a transmis",
        RelationType.Printed => "a tipărit", RelationType.Mounted => "a montat", RelationType.Unmounted => "a demontat",
        _ => type.ToString(),
    };

    /// <summary>
    /// The verb, the hour and the reason of one edge. Two types say another thing from another source: a captured flow between two addresses may be only an attempt, and a station downloads, it
    /// is not where the file came from. A graph.json saved before 23.12.2026 says „a deschis” about a shortcut, at the last write of the file it points to: an old case is told right too (T14-3).
    /// </summary>
    private static (string Relation, string TimeUtc, string Reason) Said(Relationship r, Entity source)
    {
        bool lnk = r.Locator == "MS-SHLLINK", shortcut = lnk || r.Type == RelationType.Opened && r.Locator.StartsWith("offset 0x", StringComparison.Ordinal);   // the locators of LnkParser and CustomJumpListParser
        bool opened = shortcut && r.Type == RelationType.Opened;
        var reason = opened ? lnk ? EvidenceGraph.ShortcutReason : EvidenceGraph.ListShortcutReason : r.Reason;
        if (shortcut && r.Timestamp.Utc is { } hour) reason = EvidenceGraph.WithNamedHour(reason, TimeSources.Ro("target file last modified, as recorded in the link header"), hour);
        var relation = opened ? RelationLabel(RelationType.HasShortcutTo)
            : r.Type == RelationType.ConnectedTo && source.Type == "IpAddress" ? "trafic spre"
            : r.Type == RelationType.Downloaded && source.Type == "Host" ? "a descărcat"
            : RelationLabel(r.Type);
        return (relation, shortcut ? "" : r.Timestamp.UtcIso, reason);
    }

    private static string ConfidenceLabel(Confidence c) => c switch { Confidence.High => "ridicată", Confidence.Medium => "medie", _ => "scăzută" };

    /// <summary>Entities whose key or label contains the text (case-insensitive), the most connected first.</summary>
    public static IReadOnlyList<Entity> Search(EvidenceGraph g, string text, int limit = 200)
    {
        var t = text.Trim();
        return g.Entities.Where(e => t.Length == 0 || e.Key.Contains(t, StringComparison.OrdinalIgnoreCase) || e.Label.Contains(t, StringComparison.OrdinalIgnoreCase)
                                      || e.Type.Equals(t, StringComparison.OrdinalIgnoreCase) || TypeLabel(e.Type).Equals(t, StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(e => g.Edges(e.Id).Count).ThenBy(e => e.Id, StringComparer.Ordinal).Take(limit)
                         .Select(e => e with { Type = TypeLabel(e.Type) }).ToList();   // the id keeps the code; the column shows the name
    }

    public static IReadOnlyList<GraphEdgeRow> EdgesOf(EvidenceGraph g, string entityId)
    {
        var byId = g.Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
        return g.Edges(entityId).Select(r => Row(r, entityId, byId)).OrderBy(x => x.TimeUtc.Length == 0).ThenBy(x => x.TimeUtc, StringComparer.Ordinal).ToList();
    }

    /// <summary>One edge as it is seen from <paramref name="entityId"/>, one of its two ends.</summary>
    private static GraphEdgeRow Row(Relationship r, string entityId, Dictionary<string, Entity> byId)
    {
        bool outgoing = r.SourceEntity == entityId;
        var other = byId[outgoing ? r.TargetEntity : r.SourceEntity];
        var support = r.EvidenceId.Length > 0 ? $"{r.EvidenceId} · {r.Locator}" : "";
        if (r.Derivation.Length > 0)
        {
            // "RULE F-0001" is said with the title of that finding, the code of the rule after it
            var finding = byId.GetValueOrDefault("Finding:" + r.Derivation[(r.Derivation.LastIndexOf(' ') + 1)..].ToLowerInvariant());
            support += (support.Length > 0 ? " · " : "") + "derivat: " + (finding is null ? r.Derivation : $"{finding.Key}, {finding.Label}");
        }
        var (relation, time, reason) = Said(r, byId[r.SourceEntity]);
        return new GraphEdgeRow(outgoing ? "→" : "←", relation, other.Id, TypeLabel(other.Type), other.Label, time, StateLabels.ForClassification(r.Classification), ConfidenceLabel(r.Confidence), support, reason);
    }

    /// <summary>The shortest path between two entities, one row per edge in order; empty when they are not connected.</summary>
    public static IReadOnlyList<GraphEdgeRow> PathBetween(EvidenceGraph g, string fromId, string toId)
    {
        var rows = new List<GraphEdgeRow>();
        var byId = g.Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var at = fromId;
        foreach (var r in g.Path(fromId, toId))
        {
            var row = Row(r, at, byId);
            rows.Add(row);
            at = row.OtherId;
        }
        return rows;
    }
}
