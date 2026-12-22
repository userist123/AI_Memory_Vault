using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Integrity;

public sealed record RejectedFinding(Finding Finding, string Reason);

/// <summary>
/// Binds the source hash (and parser identity) to everything derived from a source, and refuses findings that do not
/// point to evidence in the case. A finding is emitted only if every reference resolves to an acquired item.
/// </summary>
public static class ProvenanceBinder
{
    /// <summary>Stamps events produced by one parser run over one evidence item.</summary>
    public static void BindEvents(IEnumerable<TimelineEvent> events, EvidenceItem source, string parserId, string parserVersion)
    {
        foreach (var e in events)
        {
            if (!e.EvidenceId.Equals(source.EvidenceId, StringComparison.Ordinal))
                throw new InvalidOperationException($"Parserul {parserId} a produs un eveniment pentru {e.EvidenceId} în timp ce citea {source.EvidenceId}.");
            e.SourceSha256 = source.Sha256;
            e.ParserId = parserId;
            e.ParserVersion = parserVersion;
            TimeFacts.Annotate(e);
        }
    }

    public static (List<Finding> Kept, List<RejectedFinding> Rejected) BindFindings(
        IEnumerable<Finding> findings, IReadOnlyDictionary<string, EvidenceItem> evidence, IEnumerable<TimelineEvent>? timeline = null)
    {
        var rows = timeline is null ? null : EvidenceQuote.Index(timeline);   // planner #11 A1: the quote, its time source and channel come from the row the reference points to
        // where an imported file lay on the machine that did the import is not a fact of the case: a quote names the file only (station paths are untouched)
        var imported = evidence.Values.Where(e => e.AcquisitionMethod == "imported" && e.OriginalPath.Length > e.OriginalName.Length)
            .OrderByDescending(e => e.OriginalPath.Length).ToList();
        string Hide(string value)
        {
            foreach (var e in imported) value = value.Replace(e.OriginalPath, e.OriginalName, StringComparison.OrdinalIgnoreCase);
            return value;
        }
        var kept = new List<Finding>();
        var rejected = new List<RejectedFinding>();
        foreach (var f in findings)
        {
            if (f.SupportingEvidence.Count == 0)
            {
                rejected.Add(new(SecretMask.Of(f), "constatare fără probă de susținere"));
                continue;
            }
            var unknown = f.SupportingEvidence.Select(r => r.EvidenceId).Where(id => !evidence.ContainsKey(id)).Distinct().ToList();
            if (unknown.Count > 0)
            {
                rejected.Add(new(SecretMask.Of(f), $"trimite la probe care nu există în caz: {string.Join(", ", unknown)}"));
                continue;
            }
            for (int i = 0; i < f.SupportingEvidence.Count; i++)
            {
                var r = f.SupportingEvidence[i];
                f.SupportingEvidence[i] = r with { Sha256 = evidence[r.EvidenceId].Sha256 };
            }
            if (rows is not null) EvidenceQuote.Bind(f.SupportingEvidence, rows, Hide);
            kept.Add(SecretMask.Of(f));   // the rules have finished: from here on a finding is shown and written
        }
        return (kept, rejected);
    }
}
