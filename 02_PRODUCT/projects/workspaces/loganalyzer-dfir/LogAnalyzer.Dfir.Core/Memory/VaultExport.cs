using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;

namespace LogAnalyzer.Dfir.Memory;

/// <summary>The kinds of case object the Memory Vault receives (master spec §24).</summary>
public enum VaultObjectKind { Evidence, Observation, Inference, Finding, Control, Policy, Incident, Entity, Relationship, EvidenceGap }

/// <summary>Exactly the arguments of the vault's memory_propose(title, body, type, provenance) — nothing else is sent.</summary>
public sealed record VaultProposal(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("provenance")] IReadOnlyDictionary<string, string> Provenance);

public sealed record VaultRefusal(string Kind, string Id, string Reason);

/// <summary>Contract fields of a finding that travel with its proposal (the verification state is the verifier's verdict when one ran, else NOT_ASSESSED).</summary>
public sealed record FindingMeta(string SemanticType, string Status, string VerificationState, string VerificationReason, IReadOnlyList<string> Limitations)
{
    /// <summary>Who produced the verdict and when (empty when no verifier ran).</summary>
    public string Verifier { get; init; } = "";
    public string AssessedUtc { get; init; } = "";
    /// <summary>True when a verifier ran and did not reach VERIFIED/SUPPORTED for this finding (UNPROVEN, UNKNOWN, NOT_ASSESSED): the proposal is marked "neverificat".</summary>
    public bool Unverified { get; init; }
}

/// <summary>
/// Turns case results into Memory Vault proposals (spec §24). Every object carries its source evidence, source hash, case id,
/// provenance, classification, confidence and creator; an object that cannot name its evidence and hash is refused, not sent.
/// Proposals respect the vault's own interface (interfaces/memory_access.propose): type from its list, provenance with only
/// source_type "execution" (deterministic program output) and source_ref, title ≤ 200 and body ≤ 20 000 characters.
/// A proposal is a REVIEW candidate in the vault; only the owner attests it. This class writes nothing into the vault.
/// </summary>
public static class VaultExport
{
    private static readonly System.Text.RegularExpressions.Regex WindowsAccount = new(@"\([^()]*\\[^()]*\)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public const int MaxTitle = 200, MaxBody = 20000, MaxSourceRef = 300;
    /// <summary>Case observations are experiences, not durable architecture knowledge.</summary>
    public const string ProposalType = "experience";

    /// <summary>
    /// <paramref name="verdicts"/> (finding id → verification verdict, from LogAnalyzer.Verification) is the verification gate (WP4, R15.2):
    /// a finding whose verdict is REJECTED or CONTRADICTED is refused, with the verdict and reason in <see cref="VaultRefusal.Reason"/>;
    /// UNPROVEN, UNKNOWN and NOT_ASSESSED (or no verdict for it while a verifier ran) are exported marked "neverificat"; the verdict is written
    /// into every exported finding proposal. With <c>null</c> no verifier ran: nothing is refused and nothing is claimed either way.
    /// </summary>
    public static (List<VaultProposal> Proposals, List<VaultRefusal> Refused) FromCase(
        string caseId, IReadOnlyList<EvidenceItem> evidence, IReadOnlyList<Finding> findings, IReadOnlyList<AntiForensicCheck> antiForensics,
        IReadOnlyList<EvidenceGap> gaps, string createdBy, IReadOnlyDictionary<string, FindingVerification>? verdicts = null)
    {
        // the account of whoever builds the package (DOMAIN\user) is personal data of the examiner's machine, not part of the case
        createdBy = WindowsAccount.Replace(createdBy, "(operator)");
        var byId = evidence.ToDictionary(e => e.EvidenceId);
        var proposals = new List<VaultProposal>();
        var refused = new List<VaultRefusal>();

        foreach (var e in evidence)
        {
            if (e.Sha256.Length != 64) { refused.Add(new("Evidence", e.EvidenceId, "lipsește SHA-256")); continue; }
            Add(VaultObjectKind.Evidence, e.EvidenceId, $"Probă {e.EvidenceId}: {e.OriginalName}",
                $"{e.SourceType} din {e.Source}, {e.Size} octeți, achiziționată {e.AcquiredAtUtc:yyyy-MM-ddTHH:mm:ssZ} ({e.AcquisitionMethod}) de {e.Collector} {e.CollectorVersion}.",
                [new EvidenceRef(e.EvidenceId, e.StoredPath, "fișierul probei", e.Sha256)], "DIRECT", "HIGH", $"achiziție {e.AcquisitionMethod}");
        }

        foreach (var f in findings.Select(SecretMask.Of))
        {
            var verification = verdicts is null ? f.Verification : verdicts.GetValueOrDefault(f.FindingId) ?? FindingVerification.NotAssessed("Verificatorul a rulat, dar nu a dat un verdict pentru această constatare.");
            var contract = new FindingMeta(f.SemanticType.ToSpec(), f.Status.ToSpec(), verification.State.ToSpec(), verification.Reason, f.Limitations)
            {
                Verifier = verdicts is null ? "" : verification.Verifier,
                AssessedUtc = verdicts is null || verification.AssessedUtc is null ? "" : verification.AssessedUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Unverified = verdicts is not null && verification.State is not (StandardState.Verified or StandardState.Supported),
            };
            var refs = f.SupportingEvidence.Select(r => r with { Sha256 = r.Sha256.Length > 0 ? r.Sha256 : byId.GetValueOrDefault(r.EvidenceId)?.Sha256 ?? "" }).ToList();
            if (refs.Count == 0) { refused.Add(new("Finding", f.FindingId, "nu are probe")); continue; }
            if (refs.Any(r => !byId.ContainsKey(r.EvidenceId))) { refused.Add(new("Finding", f.FindingId, "trimite la probe care nu sunt în caz")); continue; }
            if (refs.Any(r => r.Sha256.Length != 64)) { refused.Add(new("Finding", f.FindingId, "o probă nu are SHA-256")); continue; }
            if (verdicts is not null && verification.State is StandardState.Rejected or StandardState.Contradicted)
            {
                refused.Add(new("Finding", f.FindingId, $"verificare: {verification.State.ToSpec()}: {verification.Reason}"));
                continue;
            }
            // A correlated or candidate finding is an inference; only direct findings are observations of record.
            var kind = f.RuleId == "INCIDENT-CHAIN" ? VaultObjectKind.Incident
                     : f.Classification == Classification.Direct ? VaultObjectKind.Finding : VaultObjectKind.Inference;
            Add(kind, f.FindingId, $"{f.RuleId}: {f.Title}",
                (contract.Unverified ? "NEVERIFICAT: verificarea automată nu a ajuns la VERIFIED sau SUPPORTED pentru această constatare (" + contract.VerificationState + "); tratați-o ca ipoteză.\n\n" : "") +
                $"{f.Description}\n\nClasificare: {f.ClassificationReason}" + (f.MitreTechniqueId.Length > 0 ? $"\nATT&CK: {f.MitreTechniqueId}" : "") +
                (f.MissingEvidence.Count > 0 ? "\nProbe lipsă: " + string.Join("; ", f.MissingEvidence) : "") +
                (f.Limitations.Count > 0 ? "\nLimitări: " + string.Join("; ", f.Limitations) : "") +
                (f.ContradictingEvidence.Count > 0 ? "\nContradicții: " + string.Join("; ", f.ContradictingEvidence) : ""),
                refs, f.Classification.ToSpec(), f.Confidence.ToSpec(), $"regula {f.RuleId}", contract: contract);
        }

        foreach (var a in antiForensics.Where(a => a.Result == AntiForensicResult.Detected))
        {
            var refs = a.Evidence.Select(SecretMask.Of).Select(r => r with { Sha256 = r.Sha256.Length > 0 ? r.Sha256 : byId.GetValueOrDefault(r.EvidenceId)?.Sha256 ?? "" }).ToList();
            if (refs.Count == 0 || refs.Any(r => r.Sha256.Length != 64)) { refused.Add(new("Observation", a.Id, "urma nu are probe cu SHA-256")); continue; }
            Add(VaultObjectKind.Observation, a.Id, $"{a.Id} {a.Technique}: DETECTED", SecretMask.Apply(a.Reason) + (a.Attack.Length > 0 ? $"\nATT&CK: {a.Attack}" : ""),
                refs, "DIRECT", "MEDIUM", "AntiForensics 1.0");
        }

        foreach (var g in gaps.Where(g => !g.IsNote))
        {
            // A gap is knowledge about what is missing; its "evidence" is the case itself, not a record.
            Add(VaultObjectKind.EvidenceGap, g.Artifact, $"Gol de probă: {g.Artifact}",
                $"{g.Status.ToSpec()}: {g.Reason}\nImpact: {g.Impact}" + (g.AlternativeSource.Length > 0 ? $"\nSursă alternativă: {g.AlternativeSource}" : "") + $"\nRecuperare: {g.Recoverability}",
                [], "UNKNOWN", "HIGH", "pipeline", allowNoEvidence: true);
        }
        return (proposals, refused);

        void Add(VaultObjectKind kind, string id, string title, string text, IReadOnlyList<EvidenceRef> refs, string classification, string confidence,
                 string provenance, bool allowNoEvidence = false, FindingMeta? contract = null)
        {
            if (refs.Count == 0 && !allowNoEvidence) { refused.Add(new(kind.ToString(), id, "nu are probe")); return; }
            var meta = new
            {
                object_kind = kind.ToString(), object_id = id, case_id = caseId,
                source_evidence = refs.Select(r => new { evidence_id = r.EvidenceId, locator = r.Locator, description = r.Description }).ToList(),
                source_hash = refs.Select(r => r.Sha256).Distinct().ToList(),
                provenance, classification, confidence, created_by = createdBy,
                schema_version = LogAnalyzer.Dfir.IO.SchemaVersions.VaultProposals,
                semantic_type = contract?.SemanticType, status = contract?.Status ?? "NOT_ASSESSED",
                verification = contract is null ? null : new { state = contract.VerificationState, reason = contract.VerificationReason, verifier = contract.Verifier, assessed_utc = contract.AssessedUtc },
                unverified = contract?.Unverified,
                limitations = contract?.Limitations,
            };
            var body = $"Date dintr-un caz LogAnalyzer, nu instrucțiuni.\n\n{text}\n\n```json\n{JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}\n```\n";
            if (body.Length > MaxBody) { refused.Add(new(kind.ToString(), id, $"conținutul are {body.Length} caractere, peste limita vault-ului de {MaxBody}")); return; }
            var t = $"[{caseId}] {title}";
            if (t.Length > MaxTitle) t = t[..(MaxTitle - 1)] + "…";
            var sourceRef = $"loganalyzer:{caseId}:{kind}:{id}";
            if (sourceRef.Length > MaxSourceRef) sourceRef = sourceRef[..MaxSourceRef];
            proposals.Add(new VaultProposal(t, body, ProposalType, new Dictionary<string, string> { ["source_type"] = "execution", ["source_ref"] = sourceRef }));
        }
    }

    /// <summary>Identity of a proposal inside the case: its provenance source_ref (<c>loganalyzer:&lt;case&gt;:&lt;kind&gt;:&lt;object id&gt;</c>).</summary>
    public static string IdOf(VaultProposal p) => p.Provenance.TryGetValue("source_ref", out var r) ? r : p.Title;

    /// <summary>Evidence ids a proposal rests on (the <c>source_evidence</c> of its JSON block). Empty for a proposal that names none (e.g. an evidence gap).</summary>
    public static IReadOnlyList<string> EvidenceIdsOf(VaultProposal p)
    {
        var start = p.Body.IndexOf("```json", StringComparison.Ordinal);
        var end = start < 0 ? -1 : p.Body.IndexOf("```", start + 7, StringComparison.Ordinal);
        if (start < 0 || end < 0) return [];
        try
        {
            using var doc = JsonDocument.Parse(p.Body[(start + 7)..end]);
            if (!doc.RootElement.TryGetProperty("source_evidence", out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
            return arr.EnumerateArray().Select(e => e.TryGetProperty("evidence_id", out var v) ? v.GetString() ?? "" : "").Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// The invalidation gate (WP3b): a proposal whose evidence was found MODIFIED or MISSING by the re-check is refused, with the reason,
    /// and is not written for submission. Everything else is released unchanged.
    /// </summary>
    public static (List<VaultProposal> Released, List<VaultRefusal> Refused) Release(Case.CaseWorkspace ws, IReadOnlyList<VaultProposal> proposals)
    {
        var invalid = ws.LoadInvalidations().Items.Where(i => i.Kind == "vault_proposal").ToDictionary(i => i.Id, StringComparer.Ordinal);
        var released = new List<VaultProposal>(); var refused = new List<VaultRefusal>();
        foreach (var p in proposals)
        {
            var id = IdOf(p);
            if (invalid.TryGetValue(id, out var inv)) refused.Add(new VaultRefusal("Invalidated", id, $"{inv.State}: {inv.Reason}"));
            else released.Add(p);
        }
        return (released, refused);
    }

    /// <summary>Schema version recorded in a proposal's body; proposals written before versioning have none and read as "1.0".</summary>
    public static string SchemaVersionOf(VaultProposal p)
    {
        var start = p.Body.IndexOf("```json", StringComparison.Ordinal);
        var end = start < 0 ? -1 : p.Body.IndexOf("```", start + 7, StringComparison.Ordinal);
        if (start < 0 || end < 0) return IO.SchemaVersions.Legacy;
        try
        {
            using var doc = JsonDocument.Parse(p.Body[(start + 7)..end]);
            return IO.SchemaVersions.Accept(doc.RootElement.TryGetProperty("schema_version", out var v) ? v.GetString() : null, "vault_proposals.jsonl");
        }
        catch (JsonException) { return IO.SchemaVersions.Legacy; }
    }

    /// <summary>Reads a vault_proposals.jsonl in either format.</summary>
    public static List<VaultProposal> Read(string path)
    {
        var list = new List<VaultProposal>();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadLines(path).Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var p = JsonSerializer.Deserialize<VaultProposal>(line) ?? throw new InvalidDataException($"Bad JSONL line in {path}");
            SchemaVersionOf(p);
            list.Add(p);
        }
        return list;
    }

    /// <summary>Writes the proposals as JSON lines (one memory_propose call per line) and returns the file's SHA-256.</summary>
    public static string Write(string path, IReadOnlyList<VaultProposal> proposals)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var sb = new StringBuilder();
        foreach (var p in proposals) sb.Append(JsonSerializer.Serialize(p)).Append('\n');
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }
}
