using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// A case folder (spec §7) with its evidence index, chain of custody (§9), collection audit (§11)
/// and application audit log (§81). Raw evidence is stored once, hashed, and marked read-only.
/// </summary>
public sealed partial class CaseWorkspace
{
    public static readonly string[] Folders = ["Evidence", "Raw", "Parsed", "Derived", "Reports", "Exports", "Logs", "Hashes", "Tools"];

    private readonly object _gate = new();
    private int _evidenceCounter;
    private readonly HashChain _custodyChain;
    private readonly HashChain _auditChain;
    private CollectionContext? _context;
    private bool _adminWarned;

    public string Root { get; }
    public CaseInfo Info { get; private set; }
    public TimeZoneInfo Zone { get; }

    private volatile string? _readOnlyReason;

    /// <summary>
    /// WP5: set by the case loader when an existing case is opened sealed, archived, invalidated or with a failed integrity re-check. A read-only
    /// case refuses everything that adds or changes evidence, outputs, scope, state, hold or retention; auditing the open and re-checking still work.
    /// </summary>
    public bool IsReadOnly => _readOnlyReason is not null;
    public string? ReadOnlyReason => _readOnlyReason;
    /// <summary>True when the case is read-only for one reason alone: an operator closed it. Its approver may reopen it (<see cref="CaseWorkflow.Move"/>); nothing else is written until then.</summary>
    public bool IsReadOnlyBecauseClosed => IsReadOnly && _closedOnly;
    private volatile bool _closedOnly;

    /// <param name="closedOnly">The closing is the only reason.</param>
    public void MarkReadOnly(string reason, bool closedOnly = false)
    {
        _closedOnly = closedOnly;
        _readOnlyReason = string.IsNullOrWhiteSpace(reason) ? "caz doar pentru citire" : reason;
    }

    /// <summary>The approver reopened the closed case: it is written again. A case that is read-only for another reason stays so.</summary>
    internal void MarkReopened() { if (_closedOnly) { _readOnlyReason = null; _closedOnly = false; } }

    private void ThrowIfReadOnly()
    {
        if (_readOnlyReason is { } r) throw new InvalidOperationException("Cazul este deschis doar pentru citire: " + r);
    }

    public string EvidenceIndexPath => Path.Combine(Root, "Evidence", "evidence_index.jsonl");
    public string CustodyCsvPath => Path.Combine(Root, "Logs", "chain_of_custody.csv");
    public string CustodyJsonlPath => Path.Combine(Root, "Logs", "chain_of_custody.jsonl");
    public string CollectionAuditPath => Path.Combine(Root, "Logs", "collection_audit.csv");
    public string AuditChainPath => Path.Combine(Root, "Logs", "audit_chain.jsonl");
    public string AppAuditLogPath => Path.Combine(Root, "Logs", "LogAnalyzer_Audit.log");

    private CaseWorkspace(string root, CaseInfo info)
    {
        Root = Path.GetFullPath(root);
        Info = info;
        Zone = TryZone(info.Timezone);
        _custodyChain = new HashChain(Path.Combine(Root, "Logs", "chain_of_custody.jsonl"));
        _auditChain = new HashChain(Path.Combine(Root, "Logs", "audit_chain.jsonl"));
        _evidenceCounter = CountEvidence(EvidenceIndexPath);
    }

    /// <summary>
    /// Number of index entries. A damaged index stops the case from opening with a message that says where the rewrite backup is (a crash in the middle
    /// of a state change can leave the index damaged, review 2026-11-17); the case is never repaired here, the operator decides.
    /// </summary>
    private static int CountEvidence(string index)
    {
        try { return Json.ReadLines<EvidenceItem>(index).Count(); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        {
            throw new InvalidDataException(DamagedIndexMessage(index, File.Exists(index + ".tmp")), ex);
        }
    }

    internal static string DamagedIndexMessage(string index, bool backupExists) =>
        $"Indexul probelor cazului este deteriorat ({index}); cazul nu se deschide, iar aplicația nu îl repară. " +
        (backupExists
            ? $"Lângă el există copia completă scrisă chiar înainte de ultima schimbare de stare a unei probe ({index}.tmp); o oprire bruscă în timpul acelei " +
              "schimbări poate lăsa indexul astfel. Comparați cele două fișiere; dacă copia este cea bună, puneți-o în locul indexului (păstrați indexul " +
              "deteriorat ca probă) și deschideți din nou cazul. Schimbarea de stare din copie poate să nu aibă intrare în lanțul de custodie."
            : "Nu există o copie de rescriere (.tmp); verificați fișierul și lanțul de custodie al cazului.");

    /// <summary>Set when the case has no complete scope (a case created before WP3: "scop incomplet (caz vechi)") or only a provisional one.</summary>
    public string? ScopeNote => Info.Scope.MissingFields().Count > 0 ? "scop incomplet (caz vechi)"
                              : Info.Scope.Provisional ? "scop provizoriu, neconfirmat de operator: aprobatorul, perioada și categoria sistemului trebuie confirmate"
                              : null;

    /// <summary>
    /// Owner decision 28: the operator confirms (or replaces) the case scope. A provisional or incomplete scope is refused. The change goes to the audit chain as
    /// <c>case.scope_confirmed</c>, with the changed fields (old value, new value) and the scope before and after, then case.json is rewritten. The record comes first, so
    /// a scope never changes without one; a case.json that cannot be written leaves the case with the scope it had and a second record that says so.
    /// </summary>
    public void ConfirmScope(CaseScope scope, string confirmedBy)
    {
        ThrowIfReadOnly();
        var missing = scope.MissingFields();
        if (missing.Count > 0) throw new CaseScopeIncompleteException(missing);
        if (scope.Provisional) throw new ArgumentException("A provisional scope cannot confirm the case scope.", nameof(scope));
        lock (_gate)
        {
            Audit("case.scope_confirmed", $"by={confirmedBy}; {ScopeChangeText(Info.Scope, scope)}; before: {Describe(Info.Scope)}; after: {Describe(scope)}");
            var next = Info.WithScope(scope);
            try { Json.Write(Own(Path.Combine(Root, "case.json")), next); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Audit("case.scope_not_saved", $"by={confirmedBy}; the case keeps the scope it had: {Describe(Info.Scope)}");
                throw;
            }
            Info = next;
        }
    }

    /// <summary>The changed fields of a confirmed scope, as the audit records them.</summary>
    public static string ScopeChangeText(CaseScope before, CaseScope after)
    {
        var changes = ScopeForm.Changes(before, after);
        return "changed: " + (changes.Count == 0 ? "no field" : string.Join("; ", changes)) + (before.Provisional && !after.Provisional ? "; the provisional scope is now confirmed" : "");
    }

    private static string Describe(CaseScope s) =>
        $"{(s.Provisional ? "PROVIZORIU " : "")}purpose={s.Purpose}; period={s.PeriodFromUtc:yyyy-MM-dd}..{s.PeriodToUtc:yyyy-MM-dd}; systems={string.Join(",", s.SystemsInScope)}; approver={s.Approver}; basis={s.LegalBasis}; network={s.Network}; classification={s.Classification}; act={s.AuthorizingAct}; marking={s.Marking}; notes={s.Notes}";

    /// <summary>Who collects, from which machine, which source system and removable medium. Unknown parts are written as "necunoscut".</summary>
    public void SetCollectionContext(CollectionContext context) { lock (_gate) _context = context; }

    /// <summary>Whether the collecting account is a local administrator. Replaceable for tests.</summary>
    public Func<bool> IsLocalAdministrator { get; set; } = CollectionContext.CurrentUserIsLocalAdministrator;

    public static CaseWorkspace Create(string root, CaseInfo info)
    {
        var missing = info.Scope.MissingFields();
        if (missing.Count > 0) throw new CaseScopeIncompleteException(missing);
        // a case made in a linked folder could not be opened again (RefuseLinks)
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) is var folder && IsLink(folder)) throw LinkRefused(folder);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException($"Case folder is not empty: {root}");
        foreach (var f in Folders) Directory.CreateDirectory(Path.Combine(root, f));
        Json.Write(Path.Combine(root, "case.json"), info);
        var ws = new CaseWorkspace(root, info);
        ws.Audit("case.created", $"name={info.Name} host={info.Host}");
        if (info.Scope.Provisional) ws.Audit("case.scope_provisional", ws.ScopeNote!);
        return ws;
    }

    /// <summary>
    /// <see cref="Create"/> for a folder that a component of the application wrote to before the case existed (the live device journal of the station's
    /// LIVE case, lab 2026-11-09: once it existed, every later report and officer export of that station failed with "Case folder is not empty").
    /// Only plain files named in <paramref name="preCaseFiles"/> are accepted: they are set aside, the case is created in the empty folder, and they are
    /// put back unchanged (the case audit records each one). Any other content is refused exactly as <see cref="Create"/> refuses it.
    /// </summary>
    public static CaseWorkspace CreateKeepingPreCaseFiles(string root, CaseInfo info, IReadOnlyCollection<string> preCaseFiles)
    {
        if (!Directory.Exists(root)) return Create(root, info);
        var entries = Directory.EnumerateFileSystemEntries(root).ToList();
        if (entries.Count == 0) return Create(root, info);
        if (!entries.All(e => File.Exists(e) && new FileInfo(e).LinkTarget is null && preCaseFiles.Contains(Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)))
            throw new IOException($"Case folder is not empty: {root}");
        var aside = root.TrimEnd(Path.DirectorySeparatorChar) + ".precase-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(aside);
        var moved = new List<(string From, string To)>();
        try
        {
            foreach (var e in entries) { var to = Path.Combine(aside, Path.GetFileName(e)); File.Move(e, to); moved.Add((e, to)); }
            var ws = Create(root, info);
            foreach (var (from, to) in moved)
            {
                File.Move(to, from);
                ws.Audit("case.precase_file_kept", $"{Path.GetFileName(from)} sha256={Hashing.Sha256File(from)} (scris de aplicație înainte de crearea cazului)");
            }
            moved.Clear();
            return ws;
        }
        finally
        {
            foreach (var (from, to) in moved) if (File.Exists(to) && !File.Exists(from)) File.Move(to, from);   // creation failed: put everything back
            try { if (!Directory.EnumerateFileSystemEntries(aside).Any()) Directory.Delete(aside); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Opens a case. Unless <paramref name="recheck"/> is false, it then runs <see cref="Recheck"/> (WP3b): evidence and registered outputs are
    /// re-hashed and both chains verified; the verdict is in <see cref="LastRecheck"/>. Nothing is ever repaired. Hashing is streamed and
    /// <paramref name="ct"/> cancels it (the exception propagates; the case folder is left as it was apart from the audit entries already written).
    /// A case folder with a link in it is refused before the first write (<see cref="RefuseLinks"/>).
    /// </summary>
    public static CaseWorkspace Open(string root, bool recheck = true, CancellationToken ct = default)
    {
        RefuseLinks(root, ct);
        var info = Json.Read<CaseInfo>(Path.Combine(root, "case.json"));
        var ws = new CaseWorkspace(root, info);
        ws.Audit("case.opened", "");
        if (ws.ScopeNote is { } note) ws.Audit(info.Scope.Provisional ? "case.scope_provisional" : "case.scope_incomplete", note);
        if (ws.RetentionWarning(DateTimeOffset.UtcNow) is { } warn) ws.Audit("case.retention_exceeded", warn);
        if (recheck) ws.Recheck(ct);
        return ws;
    }

    public IReadOnlyList<EvidenceItem> LoadEvidence() => Json.ReadLines<EvidenceItem>(EvidenceIndexPath).ToList();

    /// <summary>
    /// Resolves a path stored in the case metadata (evidence index, outputs) against <see cref="Root"/>. Stored paths come from files that can be
    /// imported or tampered with, so an absolute path, a UNC path or a <c>..\</c> path that resolves outside the case folder is refused
    /// with <see cref="ArgumentException"/> (security audit #17): nothing outside the case is ever analysed or hashed as evidence. A path that a link made
    /// after the opening takes elsewhere is refused with an <see cref="IOException"/> that names the link.
    /// </summary>
    public string FullPath(string storedPath) =>
        Inside(storedPath, out var full) ? Own(full) : throw new ArgumentException($"Calea probei iese din folderul cazului: {storedPath}", nameof(storedPath));

    /// <summary>As <see cref="FullPath"/>, but returns false instead of throwing when the path is invalid, resolves outside the case folder or goes through a link.</summary>
    public bool TryFullPath(string storedPath, out string full)
    {
        if (Inside(storedPath, out full) && LinkOnTheWay(full) is null) return true;
        full = "";
        return false;
    }

    private bool Inside(string storedPath, out string full)
    {
        full = "";
        if (string.IsNullOrEmpty(storedPath)) return false;
        string candidate;
        try { candidate = Path.GetFullPath(Path.Combine(Root, storedPath)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        if (!candidate.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        full = candidate;
        return true;
    }

    /// <summary>Gap reason used by the pipeline when a stored path resolves outside the case folder.</summary>
    public const string OutsideCaseReason = "calea probei iese din folderul cazului";

    /// <summary>Folder for raw evidence of one logical source; collectors write here, then call <see cref="RegisterStored"/>.</summary>
    public string RawDir(string source)
    {
        var d = Own(Path.Combine(Root, "Raw", SafeName(source)));
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Copies a file that somebody brought into Raw/ (never moves the original) and registers it as imported: the case does not know what happened to it before.</summary>
    public EvidenceItem ImportFile(string originalPath, string source, string sourceType, TemporalType temporal,
                                   string collector, string collectorVersion, Sensitivity sensitivity = Sensitivity.Confidential,
                                   string? parentEvidenceId = null, string notes = "", string? timezone = null) =>
        CopyIn(originalPath, source, sourceType, temporal, collector, collectorVersion, "imported", sensitivity, parentEvidenceId, notes, timezone);

    /// <summary>
    /// The same copy for a file that a collector takes itself from its place on this station. It is registered as acquired, like the logs and the registry: nobody brought it,
    /// and the report must not say that its history is unknown (first run on a Windows 11 desktop: 107 collected files were told as brought).
    /// </summary>
    public EvidenceItem CollectFile(string path, string source, string sourceType, TemporalType temporal,
                                    string collector, string collectorVersion, Sensitivity sensitivity = Sensitivity.Confidential, string notes = "") =>
        CopyIn(path, source, sourceType, temporal, collector, collectorVersion, "acquired", sensitivity, null, notes, null);

    private EvidenceItem CopyIn(string originalPath, string source, string sourceType, TemporalType temporal, string collector, string collectorVersion,
                                string action, Sensitivity sensitivity, string? parentEvidenceId, string notes, string? timezone)
    {
        ThrowIfReadOnly();
        var dir = RawDir(source);
        var dest = Own(UniquePath(Path.Combine(dir, SafeName(Path.GetFileName(originalPath)))));
        using (var src = new FileStream(originalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
            src.CopyTo(dst);
        File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(originalPath));
        return RegisterStored(dest, originalPath, source, sourceType, temporal, collector, collectorVersion, action, sensitivity, parentEvidenceId, notes, timezone: timezone);
    }

    /// <summary>Registers a file already written inside the case (e.g. by wevtutil). Hashes it and makes it read-only.</summary>
    public EvidenceItem RegisterStored(string storedFullPath, string originalPath, string source, string sourceType, TemporalType temporal,
                                       string collector, string collectorVersion, string action = "acquired",
                                       Sensitivity sensitivity = Sensitivity.Confidential, string? parentEvidenceId = null, string notes = "",
                                       EvidenceStatus status = EvidenceStatus.Success, string? timezone = null, DateTimeOffset? acquiredAtUtc = null)
    {
        ThrowIfReadOnly();
        var full = Path.GetFullPath(storedFullPath);
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Stored evidence must live inside the case: {full}");
        var fi = new FileInfo(Own(full));
        var sha = Hashing.Sha256File(full);
        fi.Attributes |= FileAttributes.ReadOnly;

        EvidenceItem item;
        lock (_gate)
        {
            // the id is allocated under the index file's write handle, so two processes (or two workspace objects) on one case never issue the same id
            EvidenceItem? built = null;
            SharedAppend.WriteAfterLastLine(Own(EvidenceIndexPath), lastLine =>
            {
                _evidenceCounter = Math.Max(_evidenceCounter, LastEvidenceNumber(lastLine)) + 1;
                built = new EvidenceItem
            {
                EvidenceId = $"EV-{_evidenceCounter:D6}",
                CaseId = Info.CaseId,
                Source = source,
                SourceType = sourceType,
                OriginalPath = originalPath,
                StoredPath = Path.GetRelativePath(Root, full),
                OriginalName = Path.GetFileName(originalPath),
                Size = fi.Length,
                Sha256 = sha,
                AcquiredAtUtc = acquiredAtUtc ?? DateTimeOffset.UtcNow,
                Host = Info.Host,
                User = Info.User,
                // the zone of the station the file came from: the case machine's zone unless the caller knows better ("" = not known, e.g. a file imported from elsewhere)
                Timezone = timezone ?? Info.Timezone,
                Collector = collector,
                CollectorVersion = collectorVersion,
                AcquisitionMethod = action,
                ReadOnly = File.GetAttributes(full).HasFlag(FileAttributes.ReadOnly),
                Status = status,
                TemporalType = temporal,
                Sensitivity = sensitivity,
                ParentEvidenceId = parentEvidenceId,
                Notes = notes,
            };
                return System.Text.Json.JsonSerializer.Serialize(built, Json.Line) + "\n";
            });
            item = built!;
        }
        WarnIfCollectorIsAdministrator();
        Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, action, item.EvidenceId, originalPath, item.StoredPath, sha, collector, collectorVersion, "", ""));
        Audit("evidence.registered", $"{item.EvidenceId} {item.Source} {item.StoredPath} sha256={sha}");
        return item;
    }

    /// <summary>The number in "EV-nnnnnn" of the last index line; 0 when the line is missing or does not parse (the in-memory counter then applies).</summary>
    private static int LastEvidenceNumber(string? lastLine)
    {
        if (lastLine is null) return 0;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(lastLine);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && doc.RootElement.TryGetProperty("evidenceId", out var id) && id.ValueKind == System.Text.Json.JsonValueKind.String
                && id.GetString() is { } v && v.StartsWith("EV-", StringComparison.Ordinal) && int.TryParse(v.AsSpan(3), out var n) && n > 0) return n;
        }
        catch (System.Text.Json.JsonException) { }
        return 0;
    }

    /// <summary>Records a parser or transformation applied to existing evidence (custody of derived data).</summary>
    public void RecordTransformation(string evidenceId, string parser, string parserVersion, string outputRelPath, string description)
    {
        var full = FullPath(outputRelPath);
        var sha = File.Exists(full) ? Hashing.Sha256File(full) : "";
        Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, "parsed", evidenceId, "", outputRelPath, sha, parser, parserVersion, parser, description));
    }

    public void Custody(CustodyEntry e)
    {
        lock (_gate)
        {
            // Custody context (who/from where/which medium) goes to the chained JSONL only; the CSV keeps its original columns.
            var ctx = _context ?? CollectionContext.Default(Info.Host);
            if (string.IsNullOrEmpty(e.CollectorAccount) && e.Action is not ("state.transition" or "state.disposed" or "warning.collector_admin"))
                e = e with { CollectorAccount = ctx.Account, CollectorMachine = ctx.Machine, SourceSystem = ctx.SourceSystem, MediaId = ctx.MediaId };
            e = e with
            {
                CollectorAccount = Unknown(e.CollectorAccount), CollectorMachine = Unknown(e.CollectorMachine),
                SourceSystem = Unknown(e.SourceSystem), MediaId = Unknown(e.MediaId),
            };
            Own(CustodyJsonlPath);
            CsvWriter.AppendShared(Own(CustodyCsvPath), CustodyEntry.Header, e.Row());
            _custodyChain.Append(e);
        }
    }

    private static string Unknown(string s) => string.IsNullOrWhiteSpace(s) ? "necunoscut" : s;

    /// <summary>Warning, never a block: the collecting account is a local administrator of the audited system itself.</summary>
    private void WarnIfCollectorIsAdministrator()
    {
        var ctx = _context ?? CollectionContext.Default(Info.Host);
        lock (_gate)
        {
            if (_adminWarned) return;
            if (!string.Equals(ctx.Machine, Info.Host, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Info.Host)) return;
            if (!IsLocalAdministrator()) return;
            _adminWarned = true;
        }
        Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, "warning.collector_admin", "", "", "", "", "", "", "",
            $"colectorul este administrator al sistemului auditat ({ctx.Account} pe {ctx.Machine})"));
        Audit("warning.collector_admin", "colectorul este administrator al sistemului auditat");
    }

    /// <summary>Verifies the hash chains of the custody log and of the audit chain (WP3a). Legacy logs are reported as such, never as valid.</summary>
    public ChainReport VerifyChains()
    {
        lock (_gate) return new ChainReport(_custodyChain.Verify(), _auditChain.Verify());
    }

    // ---- evidence lifecycle (owner decision 11): states only, no deletion anywhere ----

    private static readonly Dictionary<EvidenceState, EvidenceState> NextState = new()
    {
        [EvidenceState.Acquired] = EvidenceState.Verified,
        [EvidenceState.Verified] = EvidenceState.InAnalysis,
        [EvidenceState.InAnalysis] = EvidenceState.Archived,
    };

    private static string Label(EvidenceState s) => s switch
    {
        EvidenceState.Acquired => "ACQUIRED", EvidenceState.Verified => "VERIFIED", EvidenceState.InAnalysis => "IN_ANALYSIS",
        EvidenceState.Archived => "ARCHIVED", _ => "DISPOSED",
    };

    /// <summary>ACQUIRED → VERIFIED → IN_ANALYSIS → ARCHIVED, one step at a time. DISPOSED is reached only through <see cref="MarkDisposed"/>.</summary>
    public StateResult TransitionState(string evidenceId, EvidenceState to, string actor)
    {
        if (_readOnlyReason is { } ro) return StateResult.Refuse("caz doar pentru citire: " + ro);
        lock (_gate)
        {
            var from = EvidenceState.Acquired;
            var refused = UpdateEvidenceIndex(evidenceId, e =>
            {
                if (to == EvidenceState.Disposed) return "DISPOSED se setează doar manual, cu doi aprobatori (MarkDisposed)";
                if (e.State == EvidenceState.Disposed) return "evidența este DISPOSED (stare finală)";
                if (!NextState.TryGetValue(e.State, out var allowed) || allowed != to)
                    return $"tranziție nepermisă {Label(e.State)} -> {Label(to)}" + (NextState.TryGetValue(e.State, out var a) ? $" (permis doar -> {Label(a)})" : "");
                from = e.State;
                e.State = to;
                return null;
            }, out var item);
            if (refused is not null) return StateResult.Refuse(refused);
            Custody(new CustodyEntry(DateTimeOffset.UtcNow, string.IsNullOrWhiteSpace(actor) ? OperatorIdentity.Who : actor, "state.transition", evidenceId, "", item.StoredPath,
                item.Sha256, "", "", "", $"{Label(from)}->{Label(to)}"));
            Audit("evidence.state", $"{evidenceId} {Label(from)}->{Label(to)}");
            return StateResult.Success;
        }
    }

    /// <summary>
    /// Marks evidence DISPOSED. This is only a mark: nothing is deleted. Requires two distinct approvers, state ARCHIVED, and no legal hold.
    /// </summary>
    public StateResult MarkDisposed(string evidenceId, string approver1, string approver2, string reason)
    {
        if (_readOnlyReason is { } ro) return StateResult.Refuse("caz doar pentru citire: " + ro);
        lock (_gate)
        {
            if (Info.LegalHold) return StateResult.Refuse("cazul are LegalHold: marcarea DISPOSED este refuzată");
            var a1 = (approver1 ?? "").Trim(); var a2 = (approver2 ?? "").Trim();
            if (a1.Length == 0 || a2.Length == 0) return StateResult.Refuse("sunt necesari doi aprobatori");
            if (string.Equals(a1, a2, StringComparison.OrdinalIgnoreCase)) return StateResult.Refuse("cei doi aprobatori trebuie să fie persoane distincte");
            var refused = UpdateEvidenceIndex(evidenceId, e =>
            {
                if (e.State != EvidenceState.Archived) return $"DISPOSED se poate marca doar din ARCHIVED (acum {Label(e.State)})";
                e.State = EvidenceState.Disposed;
                return null;
            }, out var item);
            if (refused is not null) return StateResult.Refuse(refused);
            Custody(new CustodyEntry(DateTimeOffset.UtcNow, OperatorIdentity.Who, "state.disposed", evidenceId, "", item.StoredPath, item.Sha256, "", "", "",
                $"ARCHIVED->DISPOSED approvers={a1};{a2} reason={reason}".ReplaceLineEndings(" ")));
            Audit("evidence.disposed_mark", $"{evidenceId} approvers={a1};{a2}");
            return StateResult.Success;
        }
    }

    /// <summary>
    /// Changes one evidence entry of the index under the index file's write handle, so an entry another process appends meanwhile is neither dropped nor
    /// given a duplicate id (a temp file + move replaced the whole index). <paramref name="change"/> returns the refusal reason, or null after it changed
    /// the entry; nothing is written on a refusal. Returns the refusal, or null with <paramref name="item"/> = the changed entry. Same line format as before.
    /// </summary>
    private string? UpdateEvidenceIndex(string evidenceId, Func<EvidenceItem, string?> change, out EvidenceItem item)
    {
        string? refusal = $"evidență necunoscută: {evidenceId}";
        EvidenceItem? found = null;
        if (File.Exists(EvidenceIndexPath))
            SharedAppend.RewriteUnderHandle(Own(EvidenceIndexPath), text =>
            {
                var all = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l))
                    .Select(l => System.Text.Json.JsonSerializer.Deserialize<EvidenceItem>(l, Json.Line) ?? throw new InvalidDataException($"Bad JSONL line in {EvidenceIndexPath}"))
                    .ToList();
                found = all.FirstOrDefault(e => e.EvidenceId == evidenceId);
                if (found is null) return null;
                refusal = change(found);
                if (refusal is not null) return null;
                return string.Concat(all.Select(i => System.Text.Json.JsonSerializer.Serialize(i, Json.Line) + Environment.NewLine));
            });
        item = found!;
        return refusal;
    }

    public void SetLegalHold(bool on, string reason)
    {
        ThrowIfReadOnly();
        lock (_gate)
        {
            Info.LegalHold = on;
            Json.Write(Own(Path.Combine(Root, "case.json")), Info);
        }
        Audit(on ? "case.legal_hold_set" : "case.legal_hold_released", reason);
    }

    public void SetRetention(DateTimeOffset? until)
    {
        ThrowIfReadOnly();
        lock (_gate)
        {
            Info.RetentionUntilUtc = until;
            Json.Write(Own(Path.Combine(Root, "case.json")), Info);
        }
        Audit("case.retention_set", until?.ToString("O") ?? "(none)");
    }

    /// <summary>Warning text when the retention date has passed and evidence is not yet DISPOSED; otherwise null. The application never deletes anything.</summary>
    public string? RetentionWarning(DateTimeOffset now)
    {
        if (Info.RetentionUntilUtc is not { } until || now <= until) return null;
        var pending = LoadEvidence().Count(e => e.State != EvidenceState.Disposed);
        return $"perioada de retenție a expirat la {until:yyyy-MM-dd}; {pending} evidențe nu sunt marcate DISPOSED (nimic nu se șterge automat)" +
               (Info.LegalHold ? "; cazul are LegalHold" : "");
    }

    public void RecordCollection(CollectionAuditRecord r)
    {
        lock (_gate) CsvWriter.AppendShared(Own(CollectionAuditPath), CollectionAuditRecord.Header, r.Row());
        Audit("collector.finished", $"{r.Collector} status={r.Status.ToSpec()} exit={r.ExitCode} {r.Error}");
    }

    /// <summary>Application audit log (spec §81). Never pass secrets here.</summary>
    public void Audit(string action, string detail)
    {
        var now = DateTimeOffset.UtcNow;
        var d = detail.ReplaceLineEndings(" ");
        lock (_gate)
        {
            Own(AuditChainPath);
            SharedAppend.WriteText(Own(AppAuditLogPath), $"{now:yyyy-MM-ddTHH:mm:ss.fffZ}\t{OperatorIdentity.Who}\t{action}\t{d}\n");
            _auditChain.Append(new AuditEntry(now, OperatorIdentity.Who, action, d));
        }
    }

    /// <summary>Characters and names that Windows refuses. A fixed list, not the one of the machine that writes: a case written anywhere must open and travel on Windows.</summary>
    private static readonly System.Buffers.SearchValues<char> RefusedInNames = System.Buffers.SearchValues.Create("<>:\"/\\|?*");
    private static readonly HashSet<string> DeviceNames = new(["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })], StringComparer.OrdinalIgnoreCase);

    public static string SafeName(string name)
    {
        var s = new string(name.Select(c => char.IsControl(c) || RefusedInNames.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (string.IsNullOrEmpty(s)) return "_";
        return DeviceNames.Contains(s.Split('.')[0].TrimEnd()) ? "_" + s : s;   // „aux.log” would open the device, not the file
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var stem = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 1; ; i++) { var p = Path.Combine(dir, $"{stem}_{i}{ext}"); if (!File.Exists(p)) return p; }
    }

    private static TimeZoneInfo TryZone(string id)
    {
        if (string.IsNullOrEmpty(id)) return TimeZoneInfo.Local;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Local; }
    }
}

public sealed record AuditEntry(DateTimeOffset TimestampUtc, string Who, string Action, string Detail);

public sealed record StateResult(bool Ok, string Reason)
{
    public static readonly StateResult Success = new(true, "");
    public static StateResult Refuse(string reason) => new(false, reason);
}

/// <summary>Who collects, from which machine, which source system, which removable medium ("" = unknown, written as "necunoscut").</summary>
public sealed record CollectionContext(string Account, string Machine, string SourceSystem, string MediaId)
{
    public static CollectionContext Default(string auditedHost) => new(
        $"{Environment.UserDomainName}\\{Environment.UserName}", Environment.MachineName, auditedHost, "");

    /// <summary>True when the current process runs as a local administrator (Windows token check; false elsewhere).</summary>
    public static bool CurrentUserIsLocalAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException) { return false; }
    }
}

public sealed record CustodyEntry(DateTimeOffset TimestampUtc, string Who, string Action, string EvidenceId, string From, string To,
                                  string Sha256, string Tool, string ToolVersion, string Parser, string Transformation)
{
    /// <summary>Account that collected, collecting machine, audited source system, removable medium id (WP3a). JSONL only.</summary>
    public string CollectorAccount { get; init; } = "";
    public string CollectorMachine { get; init; } = "";
    public string SourceSystem { get; init; } = "";
    public string MediaId { get; init; } = "";

    public static readonly string[] Header = ["TimestampUtc", "Who", "Action", "EvidenceId", "From", "To", "Sha256", "Tool", "ToolVersion", "Parser", "Transformation"];
    public object?[] Row() => [TimestampUtc, Who, Action, EvidenceId, From, To, Sha256, Tool, ToolVersion, Parser, Transformation];
}

/// <summary>One collector run (spec §11, §120).</summary>
public sealed record CollectionAuditRecord(string Collector, DateTimeOffset StartUtc, DateTimeOffset EndUtc, EvidenceStatus Status, int? ExitCode,
                                           string Source, string Destination, long Bytes, string Sha256, string Tool, string ToolVersion,
                                           string CommandLine, string Error)
{
    public static readonly string[] Header = ["Collector", "StartUTC", "EndUTC", "DurationSeconds", "Status", "ExitCode", "Source", "Destination", "Bytes", "SHA256", "Tool", "ToolVersion", "CommandLine", "Error"];
    public object?[] Row() => [Collector, StartUtc, EndUtc, Math.Round((EndUtc - StartUtc).TotalSeconds, 3), Status.ToSpec(), ExitCode, Source, Destination, Bytes, Sha256, Tool, ToolVersion, CommandLine, Error];
}
