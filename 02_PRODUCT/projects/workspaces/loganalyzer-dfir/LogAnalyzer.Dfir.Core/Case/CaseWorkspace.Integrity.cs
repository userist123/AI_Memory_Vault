using LogAnalyzer.Dfir.Auth;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Memory;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Case;

/// <summary>WP3b: outputs in custody, dependency index, re-check on open, exact invalidation, head anchor.</summary>
public sealed partial class CaseWorkspace
{
    private const string OutputAction = "output.written", WithdrawnAction = "output.withdrawn";
    private const string DependsPrefix = "depends=";

    public string DependenciesPath => Path.Combine(Root, "Analysis", "dependencies.json");
    public string InvalidationsPath => Path.Combine(Root, "Analysis", "invalidations.json");
    public string RecheckPath => Path.Combine(Root, "Analysis", "integrity_recheck.json");

    /// <summary>Result of the re-check run by <see cref="Open"/> (null when the case was opened with recheck: false or not yet checked).</summary>
    public RecheckResult? LastRecheck { get; private set; }

    // ---- 1. outputs in custody ----

    private string RelativeInside(string relPath)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relPath));
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Output must live inside the case: {relPath}");
        return Path.GetRelativePath(Root, full).Replace('\\', '/');
    }

    /// <summary>
    /// Registers a file written by the pipeline, a report or an export in the custody chain (action <c>output.written</c>, one entry per call)
    /// with its SHA-256, producer, version and the evidence ids it was derived from. The file is not changed. Registering the same path again
    /// after it was rewritten supersedes the earlier entry for the re-check.
    /// </summary>
    public OutputRecord RecordOutput(string relPath, string producer, string version, IEnumerable<string>? dependsOnEvidenceIds = null)
    {
        ThrowIfReadOnly();
        var rel = RelativeInside(relPath);
        var full = FullPath(rel);
        if (!File.Exists(full)) throw new FileNotFoundException("Output file not found in the case.", full);
        var sha = Hashing.Sha256File(full);
        var size = new FileInfo(full).Length;
        var deps = (dependsOnEvidenceIds ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).OrderBy(d => d, StringComparer.Ordinal).ToList();
        Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, OutputAction, "", "", rel, sha, producer, version, "",
            deps.Count > 0 ? DependsPrefix + string.Join(";", deps) : ""));
        return new OutputRecord(rel, sha, size, producer, version, deps);
    }

    /// <summary>
    /// Takes an output of an earlier run out of the case before the step that makes it runs again (action <c>output.withdrawn</c>): a step that then fails leaves nothing that would be read as
    /// its result. Nothing happens when there is no such file. The re-check does not look for it any more.
    /// </summary>
    public void WithdrawOutput(string relPath, string producer, string version)
    {
        ThrowIfReadOnly();
        var rel = RelativeInside(relPath);
        var full = FullPath(rel);
        if (!File.Exists(full)) return;
        var sha = Hashing.Sha256File(full);
        File.Delete(full);
        Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, WithdrawnAction, "", rel, "", sha, producer, version, "", ""));
    }

    /// <summary>Writes <paramref name="relManifestPath"/> listing <paramref name="relFiles"/> with SHA-256 and the current chain heads, then registers it as an output.</summary>
    public OutputManifest WriteManifest(string relManifestPath, IEnumerable<string> relFiles, string producer, string version)
    {
        var m = new OutputManifest { CaseId = Info.CaseId, CreatedUtc = DateTimeOffset.UtcNow, Producer = producer, Version = version, Anchor = Anchor(), ScopeNote = ScopeNote ?? "" };
        foreach (var f in relFiles)
        {
            var rel = RelativeInside(f);
            var full = FullPath(rel);
            if (!File.Exists(full)) throw new FileNotFoundException("Manifest entry not found in the case.", full);
            m.Files.Add(new OutputManifestFile(rel, Hashing.Sha256File(full), new FileInfo(full).Length));
        }
        Json.Write(FullPath(RelativeInside(relManifestPath)), m);
        RecordOutput(relManifestPath, producer, version);
        return m;
    }

    // ---- 2. dependency index ----

    /// <summary>Builds and writes Analysis/dependencies.json (finding and Vault proposal id → evidence ids) and registers it as an output.</summary>
    public DependencyIndex WriteDependencies(IReadOnlyList<Finding> findings, IReadOnlyList<VaultProposal> proposals)
    {
        var idx = DependencyIndex.Build(Info.CaseId, LoadEvidence(), findings, proposals);
        idx.Write(DependenciesPath);
        RecordOutput("Analysis/dependencies.json", "DependencyIndex", DfirInfo.ApplicationVersion, idx.AllEvidenceIds());
        return idx;
    }

    private (DependencyIndex? Index, string Source) LoadDependencies(List<string> notes)
    {
        try
        {
            if (DependencyIndex.Read(DependenciesPath) is { } idx) return (idx, "dependencies.json");
            var findingsPath = Path.Combine(Root, "Analysis", "findings.json");
            if (!File.Exists(findingsPath)) return (null, "indisponibil (fără dependencies.json și fără findings.json)");
            var ff = FindingsFile.Read(findingsPath);
            var proposals = VaultExport.Read(Path.Combine(Root, "Exports", "vault_proposals.jsonl"));
            return (DependencyIndex.Build(Info.CaseId, LoadEvidence(), ff.Findings, proposals), "derivat din findings.json (caz fără dependencies.json)");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            notes.Add("dependențele nu au putut fi citite: " + ErrorText.Of(ex));
            return (null, "indisponibil (" + ex.GetType().Name + ")");
        }
    }

    // ---- 5. external head anchor ----

    public ChainAnchor Anchor()
    {
        lock (_gate)
        {
            var c = _custodyChain.Head(); var a = _auditChain.Head();
            return new ChainAnchor(c.Seq, c.Head, a.Seq, a.Head);
        }
    }

    /// <summary>
    /// Compares a head held outside the case with the logs: both chains must still contain the anchored entry. A chain cut back below
    /// the anchor (or rewritten) fails. A chain cut back only to entries newer than the anchor cannot be detected.
    /// </summary>
    public StateResult CheckAnchor(ChainAnchor anchor)
    {
        lock (_gate)
        {
            if (anchor.CustodySeq > 0 && !_custodyChain.Contains(anchor.CustodySeq, anchor.CustodyHead))
                return StateResult.Refuse($"lanțul de custodie nu mai conține intrarea Seq {anchor.CustodySeq} din ancoră (sfârșit tăiat sau lanț rescris)");
            if (anchor.AuditSeq > 0 && !_auditChain.Contains(anchor.AuditSeq, anchor.AuditHead))
                return StateResult.Refuse($"lanțul de audit nu mai conține intrarea Seq {anchor.AuditSeq} din ancoră (sfârșit tăiat sau lanț rescris)");
            return StateResult.Success;
        }
    }

    // ---- 3. re-check ----

    /// <summary>
    /// Re-hashes every stored evidence file against evidence_index.jsonl, verifies both chains, re-hashes the registered outputs, derives the exact
    /// invalidations, writes Analysis/integrity_recheck.json and Analysis/invalidations.json and the audit entry <c>case.recheck</c>.
    /// MISSING and MODIFIED are reported; nothing is repaired, moved or deleted. Hashing streams and honours <paramref name="ct"/>.
    /// </summary>
    public RecheckResult Recheck(CancellationToken ct = default)
    {
        var r = new RecheckResult { AtUtc = DateTimeOffset.UtcNow };
        var evidence = LoadEvidence();
        foreach (var e in evidence)
        {
            ct.ThrowIfCancellationRequested();
            r.Evidence.Add(CheckEvidence(e, ct));
        }
        r.Chains = EffectiveChains();
        foreach (var o in RegisteredOutputs())
        {
            ct.ThrowIfCancellationRequested();
            r.Outputs.Add(CheckOutput(o, ct));
        }
        r.Anchor = Anchor();

        r.ModifiedCount = r.Evidence.Count(c => c.Status == EvidenceCheckStatus.Modified);
        r.MissingCount = r.Evidence.Count(c => c.Status == EvidenceCheckStatus.Missing);
        r.UnverifiedCount = r.Evidence.Count(c => c.Status is EvidenceCheckStatus.NoBaseline or EvidenceCheckStatus.Unreadable)
                          + r.Outputs.Count(c => c.Status == OutputCheckStatus.Unreadable);
        r.OutputsModifiedCount = r.Outputs.Count(c => c.Status == OutputCheckStatus.Modified);
        r.OutputsMissingCount = r.Outputs.Count(c => c.Status == OutputCheckStatus.Missing);

        var (index, source) = LoadDependencies(r.Notes);
        r.Invalidations = ComputeInvalidations(index, r.Evidence);
        r.InvalidatedCount = r.Invalidations.Count;

        // R7b: acquisition run records are outputs (covered above); the verifier adds what they promise about the evidence files and refuses
        // records the custody chain does not know. Its problems only ever raise the verdict.
        int acqModified = 0, acqMissing = 0, acqUnverified = 0;
        try
        {
            var (known, registeredMap) = AcquisitionRunVerifier.MapsFrom(this, r);
            foreach (var f in AcquisitionRunVerifier.Verify(this, ct, known, registeredMap).Where(f => f.IsProblem))
            {
                r.Notes.Add($"fișa colectării {f.RunId}: {f.Detail}");
                if (f.Kind == AcquisitionFindingKind.ItemMissing) acqMissing++;
                else if (f.Kind == AcquisitionFindingKind.ItemUnreadable) acqUnverified++;
                else acqModified++;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            r.Notes.Add("fișele colectării nu au putut fi verificate: " + ErrorText.Of(ex));
            acqModified++;
        }
        r.AcquisitionProblemsCount = acqModified + acqMissing + acqUnverified;

        bool brokenChain = r.Chains.Custody.Status == ChainStatus.Broken || r.Chains.Audit.Status == ChainStatus.Broken;
        bool legacy = r.Chains.Custody.Status == ChainStatus.Legacy || r.Chains.Audit.Status == ChainStatus.Legacy
                      || r.Chains.Custody.LegacyLines > 0 || r.Chains.Audit.LegacyLines > 0;
        r.Verdict = brokenChain ? RecheckVerdict.ChainBroken
                  : r.ModifiedCount + r.OutputsModifiedCount + acqModified > 0 ? RecheckVerdict.Modified
                  : r.MissingCount + r.OutputsMissingCount + acqMissing > 0 ? RecheckVerdict.Missing
                  : r.UnverifiedCount + acqUnverified > 0 ? RecheckVerdict.Unverified
                  : legacy ? RecheckVerdict.Legacy : RecheckVerdict.Valid;
        r.Summary = Summarize(r, legacy);

        try
        {
            Directory.CreateDirectory(Own(Path.Combine(Root, "Analysis")));
            Json.Write(Own(InvalidationsPath), new InvalidationsFile { CaseId = Info.CaseId, GeneratedUtc = r.AtUtc, DependenciesSource = source, Items = r.Invalidations });
            Json.Write(Own(RecheckPath), r);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            r.Notes.Add("rezultatul reverificării nu a putut fi scris în caz: " + ErrorText.Of(ex));
        }
        Audit("case.recheck", $"{r.Verdict} modified={r.ModifiedCount} missing={r.MissingCount} outputs_modified={r.OutputsModifiedCount} outputs_missing={r.OutputsMissingCount} " +
                              $"invalidated={r.InvalidatedCount} custody_head={r.Anchor.CustodySeq}:{r.Anchor.CustodyHead} audit_head={r.Anchor.AuditSeq}:{r.Anchor.AuditHead}");
        LastRecheck = r;
        return r;
    }

    private EvidenceCheck CheckEvidence(EvidenceItem e, CancellationToken ct)
    {
        if (!TryFullPath(e.StoredPath, out var full))
            return new(e.EvidenceId, e.StoredPath, e.Sha256, null, EvidenceCheckStatus.Missing,
                Inside(e.StoredPath, out var led) && LinkOnTheWay(led) is { } link ? $"{OutsideCaseReason} prin legătura „{RoText.ReadablePath(link)}”" : OutsideCaseReason);
        if (!File.Exists(full)) return new(e.EvidenceId, e.StoredPath, e.Sha256, null, EvidenceCheckStatus.Missing);
        if (e.Sha256.Length == 0) return new(e.EvidenceId, e.StoredPath, e.Sha256, null, EvidenceCheckStatus.NoBaseline, "indexul nu are SHA-256 de referință");
        try
        {
            var actual = Hashing.Sha256File(full, ct);
            return new(e.EvidenceId, e.StoredPath, e.Sha256, actual,
                string.Equals(actual, e.Sha256, StringComparison.OrdinalIgnoreCase) ? EvidenceCheckStatus.Intact : EvidenceCheckStatus.Modified);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(e.EvidenceId, e.StoredPath, e.Sha256, null, EvidenceCheckStatus.Unreadable, ErrorText.Of(ex)); }
    }

    private OutputCheck CheckOutput(OutputRecord o, CancellationToken ct)
    {
        var deps = o.DependsOn;
        if (!TryFullPath(o.Path, out var full) || !File.Exists(full)) return new(o.Path, o.Producer, o.Sha256, null, OutputCheckStatus.Missing, deps);
        try
        {
            var actual = Hashing.Sha256File(full, ct);
            return new(o.Path, o.Producer, o.Sha256, actual, string.Equals(actual, o.Sha256, StringComparison.OrdinalIgnoreCase) ? OutputCheckStatus.Intact : OutputCheckStatus.Modified, deps);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(o.Path, o.Producer, o.Sha256, null, OutputCheckStatus.Unreadable, deps); }
    }

    internal List<string> RegisteredOutputPaths() => RegisteredOutputs().Select(o => o.Path).ToList();

    /// <summary>Latest <c>output.written</c> custody entry per path. Lines that are not JSON are skipped here; <see cref="VerifyChains"/> reports them.</summary>
    internal List<OutputRecord> RegisteredOutputs()
    {
        var latest = new Dictionary<string, OutputRecord>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(CustodyJsonlPath)) return [];
        foreach (var line in SharedRead.Lines(CustodyJsonlPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var o = JsonNode.Parse(line)!.AsObject();
                if (o["action"]?.GetValue<string>() == WithdrawnAction && o["from"]?.GetValue<string>() is { } gone) { latest.Remove(gone); continue; }
                if (o["action"]?.GetValue<string>() != OutputAction || o["to"]?.GetValue<string>() is not { Length: > 0 } to) continue;
                var trans = o["transformation"]?.GetValue<string>() ?? "";
                var deps = trans.StartsWith(DependsPrefix, StringComparison.Ordinal) ? trans[DependsPrefix.Length..].Split(';', StringSplitOptions.RemoveEmptyEntries) : [];
                latest[to] = new OutputRecord(to, o["sha256"]?.GetValue<string>() ?? "", 0, o["tool"]?.GetValue<string>() ?? "", o["toolVersion"]?.GetValue<string>() ?? "", deps);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        }
        return latest.Values.ToList();
    }

    /// <summary>
    /// <see cref="VerifyChains"/> plus the honest reading of a case created before WP3: a missing or empty chain next to a non-empty CSV custody
    /// or audit log is "legacy", not an empty valid chain.
    /// </summary>
    private ChainReport EffectiveChains()
    {
        var rep = VerifyChains();
        var custody = rep.Custody;
        if (custody.Status == ChainStatus.Valid && custody.Entries == 0)
        {
            int rows = Math.Max(0, CountLines(CustodyCsvPath) - 1);   // minus the header
            if (rows > 0) custody = custody with { Status = ChainStatus.Legacy, LegacyLines = rows, Message = HashChain.LegacyMessage };
        }
        var audit = rep.Audit;
        if (audit.Status == ChainStatus.Valid)
        {
            // planner #7, 2026-11-17: only plain lines OLDER than the first chained entry are "anterioare" (a case from before the chain). Audit writes the
            // plain line and then the chain entry with the same timestamp, so a line another instance is writing right now (or a line added after the chain
            // was verified) was counted as a legacy line; a newer unchained line is in progress, not legacy. Without a readable first chained time: as before.
            int old = audit.Entries > 0 && FirstChainedTime(AuditChainPath) is { } first
                ? Math.Max(0, PlainLinesBefore(AppAuditLogPath, first) - audit.LegacyLines)
                : Math.Max(0, CountLines(AppAuditLogPath) - audit.Entries - audit.LegacyLines);
            if (old > 0)
            {
                audit = audit with
                {
                    Status = audit.Entries == 0 ? ChainStatus.Legacy : ChainStatus.Valid, LegacyLines = audit.LegacyLines + old,
                    Message = audit.Entries == 0 ? HashChain.LegacyMessage : $"{LogAnalyzer.Dfir.Language.RoText.Count(audit.Entries, "intrare", "intrări")} verificate; {old} linii anterioare: {HashChain.LegacyMessage}",
                };
            }
        }
        return new ChainReport(custody, audit);
    }

    /// <summary>The time of the first chained entry (to the millisecond, as the plain log writes it), or null when it cannot be read.</summary>
    private static DateTimeOffset? FirstChainedTime(string chainPath)
    {
        if (!File.Exists(chainPath)) return null;
        try
        {
            foreach (var l in SharedRead.Lines(chainPath))
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(l);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("seq", out _)
                    && doc.RootElement.TryGetProperty("timestampUtc", out var t) && t.TryGetDateTimeOffset(out var ts))
                    return new DateTimeOffset(ts.UtcTicks - ts.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
            }
        }
        catch (Exception e) when (e is System.Text.Json.JsonException || (e is IOException io && !SharedAppend.IsSharingViolation(io))) { }
        return null;
    }

    /// <summary>Non-empty plain audit lines whose leading timestamp is earlier than <paramref name="first"/>; a line without a readable timestamp counts too (old format).</summary>
    private static int PlainLinesBefore(string path, DateTimeOffset first)
    {
        if (!File.Exists(path)) return 0;
        int n = 0;
        try
        {
            foreach (var l in SharedRead.Lines(path))
            {
                if (string.IsNullOrWhiteSpace(l)) continue;
                var tab = l.IndexOf('\t');
                if (tab <= 0 || !DateTimeOffset.TryParseExact(l[..tab], "yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var ts) || ts < first) n++;
            }
        }
        catch (IOException e) when (!SharedAppend.IsSharingViolation(e)) { }
        return n;
    }

    private static int CountLines(string path)
    {
        if (!File.Exists(path)) return 0;
        int n = 0;
        try { foreach (var l in SharedRead.Lines(path)) if (!string.IsNullOrWhiteSpace(l)) n++; }
        catch (IOException e) when (!SharedAppend.IsSharingViolation(e)) { }
        return n;
    }

    // ---- 4. exact invalidation ----

    private static List<Invalidation> ComputeInvalidations(DependencyIndex? index, IReadOnlyList<EvidenceCheck> checks)
    {
        var bad = checks.Where(c => c.Status is EvidenceCheckStatus.Modified or EvidenceCheckStatus.Missing)
                        .ToDictionary(c => c.EvidenceId, c => c, StringComparer.Ordinal);
        var result = new List<Invalidation>();
        if (index is null || bad.Count == 0) return result;

        void Scan(string kind, IEnumerable<KeyValuePair<string, List<string>>> deps)
        {
            foreach (var (id, evidenceIds) in deps)
            {
                var hit = evidenceIds.Where(bad.ContainsKey).OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (hit.Count == 0) continue;
                var reason = string.Join("; ", hit.Select(h => bad[h].Status == EvidenceCheckStatus.Modified
                    ? $"dovada {h} MODIFICATĂ (SHA-256 diferit de cel de la achiziție)"
                    : $"dovada {h} LIPSĂ din caz"));
                result.Add(new Invalidation(kind, id, Invalidation.Invalidated, reason, hit));
            }
        }
        Scan("finding", index.Findings);
        Scan("vault_proposal", index.VaultProposals);
        return result;
    }

    /// <summary>Invalidations written by the last re-check (empty when none or when the case was never re-checked). A corrupt file throws: the Vault gate must not guess.</summary>
    public InvalidationsFile LoadInvalidations()
    {
        if (!File.Exists(InvalidationsPath)) return new InvalidationsFile { CaseId = Info.CaseId };
        var f = Json.Read<InvalidationsFile>(InvalidationsPath);
        f.SchemaVersion = SchemaVersions.Accept(f.SchemaVersion, "invalidations.json");
        return f;
    }

    private static string Summarize(RecheckResult r, bool legacy)
    {
        var parts = new List<string>();
        if (r.Chains.Custody.Status == ChainStatus.Broken) parts.Add($"lanț rupt (custodie: {r.Chains.Custody.Message})");
        if (r.Chains.Audit.Status == ChainStatus.Broken) parts.Add($"lanț rupt (audit: {r.Chains.Audit.Message})");
        if (r.ModifiedCount > 0) parts.Add($"Modificate: {r.ModifiedCount}");
        if (r.MissingCount > 0) parts.Add($"Lipsă: {r.MissingCount}");
        if (r.OutputsModifiedCount > 0) parts.Add($"rezultate modificate: {r.OutputsModifiedCount}");
        if (r.OutputsMissingCount > 0) parts.Add($"rezultate lipsă: {r.OutputsMissingCount}");
        if (r.AcquisitionProblemsCount > 0) parts.Add($"probleme în fișele colectării: {r.AcquisitionProblemsCount}");
        if (r.UnverifiedCount > 0) parts.Add($"neverificabile: {r.UnverifiedCount}");
        if (r.InvalidatedCount > 0) parts.Add($"invalidate: {r.InvalidatedCount}");
        if (legacy) parts.Add(HashChain.LegacyMessage);
        if (parts.Count == 0) return $"Reverificare: valid ({LogAnalyzer.Dfir.Language.RoText.Count(r.Evidence.Count, "probă", "probe")}, {LogAnalyzer.Dfir.Language.RoText.Count(r.Outputs.Count, "rezultat", "rezultate")}, lanțuri intacte)";
        return "Reverificare: " + string.Join("; ", parts);
    }
}
