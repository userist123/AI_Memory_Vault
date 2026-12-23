using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>
/// WP4 verification layer v1. Reads a case's outputs from disk (the evidence index, Analysis/findings.json, timeline.csv, graph.json,
/// dependencies.json, parsing.json, invalidations.json, ai_reasoning.json), checks every finding and writes Analysis/verification.json.
/// It never edits findings.json, never calls producer code (parsers, correlation, rules) and starts no process and opens no connection.
/// It is a separate module of the same application: its verdicts are an automatic cross-check, not an external or human verification
/// (see docs/dfir/VERIFICATION.md).
/// </summary>
public static class CaseVerifier
{
    private static readonly StandardState[] Precedence = [StandardState.Rejected, StandardState.Contradicted, StandardState.Unproven, StandardState.Unknown];

    /// <summary>Runs the checks, writes Analysis/verification.json, registers it in custody and writes the audit entry <c>verification.run</c>.</summary>
    public static VerificationReport Verify(CaseWorkspace ws, VerificationOptions? options = null, CancellationToken ct = default)
    {
        var o = options ?? new VerificationOptions();
        var report = Evaluate(ws, o, ct);
        var dir = Path.Combine(ws.Root, "Analysis");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, VerificationReport.FileName), report.ToJson(), new System.Text.UTF8Encoding(false));
        var evidenceIds = ws.LoadEvidence().Select(e => e.EvidenceId);
        ws.RecordOutput(VerificationReport.RelativePath, "LogAnalyzer.Verification", VerificationReport.VerifierId, evidenceIds);
        ws.Audit("verification.run", $"{LogAnalyzer.Dfir.Language.RoText.Count(report.Findings.Count, "constatare", "constatări")}, {report.AiStatements.Count} afirmații AI; " +
                 string.Join(" ", VerificationReport.VerdictOrder.Select(v => $"{v.ToSpec()}={report.Count(v)}")));
        return report;
    }

    /// <summary>The same checks without writing anything (used by <see cref="Verify"/> and by tests).</summary>
    public static VerificationReport Evaluate(CaseWorkspace ws, VerificationOptions o, CancellationToken ct = default)
    {
        // Evidence to re-hash: what the findings cite and what the AI analysis cites.
        var findings0 = TryReadFindings(ws);
        var toHash = findings0.SelectMany(f => f.SupportingEvidence.Select(r => r.EvidenceId)).Concat(AiCitedEvidence(ws));
        var facts = CaseFacts.Load(ws, o, toHash, ct);
        var list = facts.FindingsFile?.Findings ?? [];
        var report = new VerificationReport { CaseId = ws.Info.CaseId, GeneratedUtc = o.Clock(), Inputs = facts.Inputs, Notes = facts.Notes };

        if (facts.FindingsFile is null)
            report.Notes.Add(facts.Inputs.GetValueOrDefault("Analysis/findings.json") == "prezent"
                ? "Analysis/findings.json nu a putut fi citit: nicio constatare verificată."
                : "Analysis/findings.json lipsește: nu există constatări de verificat (caz fără investigație).");

        foreach (var f in list)
        {
            ct.ThrowIfCancellationRequested();
            report.Findings.Add(VerifyOne(f, facts, o));
        }
        report.Counts = VerificationReport.CountVerdicts(report.Findings.Select(v => v.Verdict));
        report.AiStatements = AiClaims.Evaluate(facts, report.Findings.GroupBy(v => v.FindingId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal));
        facts.AiReasoning?.Dispose();
        return report;
    }

    private static List<Finding> TryReadFindings(CaseWorkspace ws)
    {
        var p = Path.Combine(ws.Root, "Analysis", "findings.json");
        if (!File.Exists(p)) return [];
        try { return LogAnalyzer.Dfir.IO.FindingsFile.Read(p).Findings; }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Evidence ids the AI analysis cites (Analysis/ai_reasoning.json), so their integrity is checked too.</summary>
    private static List<string> AiCitedEvidence(CaseWorkspace ws)
    {
        var p = Path.Combine(ws.Root, "Analysis", "ai_reasoning.json");
        var ids = new List<string>();
        if (!File.Exists(p)) return ids;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(p));
            void Walk(System.Text.Json.JsonElement e)
            {
                switch (e.ValueKind)
                {
                    case System.Text.Json.JsonValueKind.Object:
                        foreach (var prop in e.EnumerateObject())
                            if (prop.Name.Equals("evidenceId", StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == System.Text.Json.JsonValueKind.String) ids.Add(prop.Value.GetString()!);
                            else Walk(prop.Value);
                        break;
                    case System.Text.Json.JsonValueKind.Array:
                        foreach (var x in e.EnumerateArray()) Walk(x);
                        break;
                }
            }
            Walk(doc.RootElement);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { /* reported by CaseFacts.Load as a note */ }
        return ids;
    }

    internal static FindingVerdict VerifyOne(Finding f, CaseFacts facts, VerificationOptions o)
    {
        var refs = f.SupportingEvidence.GroupBy(r => (r.EvidenceId, r.Locator)).Select(g => ArtifactKinds.Resolve(g.First(), facts)).ToList();
        var v = new FindingVerdict
        {
            FindingId = f.FindingId, RuleId = f.RuleId, Title = f.Title,
            SemanticType = f.HasSemanticType ? f.SemanticType.ToSpec() : "NECUNOSCUT",
            EvidenceKinds = refs.Select(r => r.Kind).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList(),
        };
        var unsupported = Checks.Unsupported(f);
        v.Checks.Add(unsupported);
        v.Checks.Add(Checks.Provenance(f, refs, facts));
        v.Checks.Add(Checks.Dependencies(f, facts));
        v.Checks.Add(Checks.Sufficiency(f, refs));
        v.Checks.Add(Checks.Temporal(f, refs, facts, o));
        v.Checks.Add(Checks.Graph(f, refs, facts));
        var (contra, found) = Checks.Contradictions(f, refs, facts, o);
        v.Checks.Add(contra);
        v.ContradictingEvidence = found;
        var (missing, missingList) = Checks.MissingEvidence(f, facts);
        v.Checks.Add(missing);
        v.MissingEvidence = missingList;

        (v.Verdict, v.Reason) = Decide(f, v, refs, facts, o);
        return v;
    }

    /// <summary>
    /// The independent sources that show the same fact about ONE object, and, when there are fewer than two, why the others do not count.
    /// Fail closed: a source counts only when the rule's own key says it speaks about that object (<see cref="RuleContracts.OneObjectKey"/>), or when every cited row names the
    /// same whole path. A row without a path proves nothing about which object it is, and a file name alone never does. Whatever the rule, only sources known to be from one
    /// station count (<see cref="CaseStations"/>). <c>OnlyTheRun</c>: what exactly is confirmed, when the sources show runs at different times or by different accounts.
    /// </summary>
    private static (List<List<string>> Sources, string Why, string OnlyTheRun) SameFact(Finding f, IReadOnlyList<ResolvedRef> refs, CaseFacts facts, VerificationOptions o)
    {
        var all = ArtifactKinds.Sources(refs);
        if (all.Count < 2) return (all, "", "");
        if (RuleContracts.SeveralActs.TryGetValue(f.RuleId, out var several))
            return ([], $"constatarea adună {several}, iar două surse dintr-o astfel de listă pot arăta fapte diferite, deci niciuna nu o confirmă pe cealaltă", "");
        var placed = refs.Where(r => r.IsResolved).Select(r => (Ref: r, Station: facts.Stations.Of(r))).ToList();
        var stations = placed.Select(p => p.Station).OfType<string>().Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (stations.Count > 1)
            return ([], $"probele citate sunt de pe stații cu nume diferite ({Some(stations)}), iar ce s-a petrecut pe o stație nu confirmă ce s-a petrecut pe alta", "");
        var station = stations.Count == 1 ? stations[0] : "";   // "" = the only station of the case, which nothing names
        var here = placed.Where(p => station.Equals(p.Station, StringComparison.OrdinalIgnoreCase)).Select(p => p.Ref).ToList();
        all = ArtifactKinds.Sources(here);
        if (all.Count < 2)
            return ([], $"nu se știe de pe ce stație sunt probele care nu o numesc ({Some(placed.Select(p => p.Ref).Except(here).Select(r => ArtifactKinds.FamilyLabel(r.Family)))}), " +
                        (facts.Stations.Names.Count > 1 ? $"iar cazul are urme de pe mai multe stații ({Some(facts.Stations.Names)})"
                            : facts.Stations.InScope.Count > 1 ? $"iar cazul a fost deschis pentru {LogAnalyzer.Dfir.Language.RoText.Count(facts.Stations.InScope.Count, "sistem", "sisteme")}" : "fiind aduse în caz din altă parte") + ", deci nu pot confirma ce arată celelalte", "");
        if (RuleContracts.OneObjectKey(f) is null)
        {
            var written = refs.Where(r => r.IsResolved).SelectMany(r => r.Rows.Count > 0 ? r.Rows.Select(x => x.Path) : [""]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var paths = written.Select(ObjectPath.Of).OfType<ObjectPath>().Distinct().ToList();
            if (written.Any(p => ObjectPath.Of(p) is null))
                return ([], $"{(paths.Count == 0 ? "nicio probă citată nu scrie" : "nu toate probele citate scriu")} calea completă a obiectului, deci nu se poate spune că sursele confirmă același fapt", "");
            if (paths.Any(x => paths.Any(y => !x.SameAs(y))))
                return ([], $"probele citate numesc căi diferite ({string.Join(", ", written.Take(3).Select(p => p.Trim().Trim('"')))}{(written.Count > 3 ? $" și încă {written.Count - 3}" : "")}), " +
                            "deci nu se poate spune că sursele confirmă același fapt", "");
        }
        if (f.SemanticType != SemanticType.Execution) return (all, "", "");
        // „a rulat” is confirmed only by artifacts that record a run: Amcache or ShimCache show that the file was there, which is another fact
        var ran = ArtifactKinds.Groups(here.Where(ArtifactKinds.IsExecution));
        if (ran.Count < 2)
            return ([], $"o singură sursă arată că programul a rulat{(ran.Count == 1 ? $" ({SourceLabel(ran[0].Families)})" : "")}; celelalte arată altceva, de exemplu că fișierul a existat", "");
        var (blocks, note) = RunAgreement.Of(f, ran, o.ClockSkewTolerance);
        return blocks.Length > 0 ? ([], blocks, "") : (ran.Select(g => g.Families).ToList(), "", note);
    }

    private static string Some(IEnumerable<string> names)
    {
        var all = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return string.Join(", ", all.Take(3)) + (all.Count > 3 ? $" și încă {all.Count - 3}" : "");
    }

    internal static string SourceLabel(List<string> families) => string.Join(" și ", families.Select(ArtifactKinds.FamilyLabel).Distinct(StringComparer.Ordinal));

    /// <summary>Most severe check effect wins; with none, SUPPORTED, or VERIFIED when at least two independent sources confirm the same fact.</summary>
    private static (StandardState, string) Decide(Finding f, FindingVerdict v, IReadOnlyList<ResolvedRef> refs, CaseFacts facts, VerificationOptions o)
    {
        foreach (var s in Precedence)
        {
            var hits = v.Checks.Where(c => c.Effect == s).ToList();
            if (hits.Count > 0) return (s, string.Join(" ", hits.Select(h => $"[{CheckIds.Romanian(h.CheckId)}] {h.Reason}")));
        }
        var suff = v.Checks.First(c => c.CheckId == CheckIds.Sufficiency);
        if (suff.Outcome == CheckOutcome.NotApplicable)
            return (StandardState.NotAssessed, $"[{CheckIds.Sufficiency}] {suff.Reason} Nicio altă verificare nu a găsit probleme, dar fără tipul semantic nu se poate da un verdict mai tare.");
        var families = refs.Where(r => r.IsResolved).Select(r => r.Family).Distinct(StringComparer.Ordinal).ToList();
        var sources = ArtifactKinds.Sources(refs);
        // „coroborată” = independent sources confirm the SAME fact: an association is not a fact, and a finding about several acts or objects has no one fact to confirm
        bool association = f.SemanticType == SemanticType.Correlation || f.Classification == Classification.Correlated;
        var (confirming, notOne, onlyTheRun) = SameFact(f, refs, facts, o);
        if (confirming.Count >= 2 && !association)
            return (StandardState.Verified, $"Probe suficiente, intacte și consecvente, din {confirming.Count} surse independente: {string.Join("; ", confirming.Select(SourceLabel))}. " +
                                             (onlyTheRun.Length > 0 ? $"Atenție: {onlyTheRun}. " : "") + "Verificare automată, nu externă.");
        var one = sources.Count != 1 ? "un singur tip de artefact (neidentificat)"
            : families.Count == 1 ? $"un singur tip de artefact ({ArtifactKinds.FamilyLabel(families[0])})"
            : $"o singură sursă ({SourceLabel(sources[0])}: vederi ale aceleiași configurații sau ale aceluiași fișier)";
        var why = f.SemanticType == SemanticType.Correlation
            ? "o corelație nu devine „coroborată” (corelația nu este dovadă)"
            : association ? "constatarea este o asociere (în timp, în cale sau între surse), iar o asociere nu devine „coroborată”"
            : notOne.Length > 0 ? notOne
            : one + "; starea „coroborată” cere cel puțin două surse independente care arată același fapt";
        return (StandardState.Supported, $"Probe suficiente, intacte și consecvente; rămâne „susținută”, nu „coroborată”: {why}.");
    }
}
