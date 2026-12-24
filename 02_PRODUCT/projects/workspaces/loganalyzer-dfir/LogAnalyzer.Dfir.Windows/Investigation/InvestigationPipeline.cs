using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Graph;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Network;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Parsers;
using LogAnalyzer.Verification;

namespace LogAnalyzer.Dfir.Windows.Investigation;

public sealed record CollectionRow(string Collector, EvidenceStatus Status, int EvidenceCount, string Errors, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public static class InvestigationResultAcquisitionExtensions
{
    /// <summary>
    /// Fills <see cref="InvestigationResult.AcquisitionRuns"/> from the case. Cancellation propagates; an IO error is kept in
    /// <see cref="InvestigationResult.AcquisitionRunsError"/> (shown instead of "no records"), never turned into an empty list.
    /// </summary>
    public static void LoadAcquisitionRuns(this InvestigationResult r, CaseWorkspace ws, CancellationToken ct = default,
        IReadOnlyDictionary<string, string>? knownActualHashes = null, IReadOnlyDictionary<string, string>? registeredOutputs = null)
    {
        r.AcquisitionRuns.Clear();
        r.AcquisitionRunsError = "";
        try { r.AcquisitionRuns.AddRange(AcquisitionRunOverview.Load(ws, ct, knownActualHashes, registeredOutputs)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { r.AcquisitionRunsError = ErrorText.Of(ex); }
    }

    /// <summary>Fills <see cref="InvestigationResult.Custody"/> (tab 9) from the case custody chain. Cancellation propagates; an IO error is kept in <see cref="InvestigationResult.CustodyError"/>.</summary>
    public static void LoadCustody(this InvestigationResult r, CaseWorkspace ws, CancellationToken ct = default)
    {
        r.Custody = null;
        r.CustodyError = "";
        try { r.Custody = CustodyOverview.Load(ws, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException) { r.CustodyError = ErrorText.Of(ex); }   // review: never stop the case from opening
    }
}

public sealed class InvestigationResult
{
    public required CaseWorkspace Case { get; init; }
    public List<CollectionRow> Collection { get; } = [];
    /// <summary>R7c: the acquisition run records of the case with the verdict of their re-check (Logs/acquisition_runs); filled after the acquisition ended and when a case is opened.</summary>
    public List<AcquisitionRunRow> AcquisitionRuns { get; } = [];
    /// <summary>Why <see cref="AcquisitionRuns"/> could not be read ("" = it was read; an empty list then really means no records).</summary>
    public string AcquisitionRunsError { get; set; } = "";
    /// <summary>The case custody chain with its verdict (tab 9 "Istoricul probelor"); null until read or when <see cref="CustodyError"/> says why it could not be.</summary>
    public CustodyLedger? Custody { get; set; }
    public string CustodyError { get; set; } = "";
    public List<ParseResult> Parsing { get; } = [];
    /// <summary>Master plan 6.7: the evidence files that are Windows executables, read statically (Analysis/pe_triage.json).</summary>
    public List<LogAnalyzer.Dfir.Detection.PeTriageRow> PeTriage { get; } = [];
    /// <summary>Master plan 6.10: identities rebuilt from the Security events of this run (Analysis/identity.json); null on a case analysed before it existed.</summary>
    public LogAnalyzer.Dfir.Identity.IdentityReport? Identity { get; set; }
    public LogAnalyzer.Dfir.Identity.IdentityGraphReport? IdentityGraph { get; set; }
    /// <summary>Master plan 6.16: the immutable record of this run and its difference from the previous run (null for the first run or an opened case).</summary>
    public AnalysisRunManifest? Run { get; set; }
    public RunDiff? RunDiff { get; set; }
    public List<TimelineEvent> Timeline { get; } = [];
    public List<Finding> Findings { get; } = [];
    public List<EvidenceGap> Gaps { get; } = [];
    /// <summary>Findings refused because they did not point to evidence in the case (kept for review, never reported as findings).</summary>
    public List<RejectedFinding> RejectedFindings { get; } = [];
    /// <summary>Entities and relationships built from the timeline and findings (Analysis/graph.json).</summary>
    public EvidenceGraph? Graph { get; set; }
    /// <summary>Rule matches (IOC, Sigma, YARA) with rule identity and evidence (Analysis/detections.json).</summary>
    public List<DetectionResult> Detections { get; } = [];
    /// <summary>R7a: hashes of the case found in an operator-imported fingerprint set, known-good (label only) and known-bad (also a finding), Analysis/known_hashes.json.</summary>
    public List<LogAnalyzer.Dfir.HashSets.HashSetMatch> KnownHashMatches { get; } = [];
    /// <summary>Rules that were loaded for this run (Analysis/rules.json).</summary>
    public List<DetectionRule> RulesUsed { get; } = [];
    /// <summary>Loaded rules that had nothing to check (Analysis/rules_not_checked.json); null = not known (detection did not run, or an older case that did not keep it).</summary>
    public List<LogAnalyzer.Dfir.Detection.UncheckedRule>? RulesNotCheckable { get; set; }
    /// <summary>Set by the case loader when the detections of a reopened case are not available: the sentence that says so ("" = they are).</summary>
    public string DetectionsNotKept { get; set; } = "";
    /// <summary>The steps the investigation went on without, by name (<see cref="InvestigationPipeline.Optional"/>).</summary>
    public List<string> StepsNotEnded { get; } = [];
    /// <summary>Anti-forensics checks: DETECTED / NOT_DETECTED / UNDETERMINED per technique (Analysis/anti_forensics.json).</summary>
    public List<AntiForensicCheck> AntiForensics { get; } = [];
    /// <summary>Set by the case loader when the checks of <see cref="AntiForensics"/> are not available in a reopened case: the sentence that says so ("" = they are).</summary>
    public string AntiForensicsNotKept { get; set; } = "";
    /// <summary>The procedure profile used by this run (null = none: log clears stay NotAssessed). Its snapshot is Analysis/procedure_profile.json.</summary>
    public ProcedureProfile? Procedure { get; set; }
    /// <summary>E7: drive letters the station facts tie to removable media (a reopened case gets them back from Analysis/user_activity.json).</summary>
    public List<string> FactsRemovableLetters { get; } = [];
    /// <summary>E7: the classified folders of the profile this run used (Analysis/user_activity.json); null = take them from <see cref="Procedure"/>. A reopened case gets them from the file.</summary>
    public List<LogAnalyzer.Dfir.Profile.ClassifiedFolderRow>? ActivityFolders { get; set; }
    /// <summary>E7: set by the case loader for a reopened case that has user-activity rows but no saved context (written before it existed): the view then says it cannot be evaluated.</summary>
    public string ActivityUnevaluable { get; set; } = "";
    /// <summary>E7: ShellBags / RecentDocs / Office MRU / Recycle Bin rows of the timeline read against the profile's classified folders and the removable volumes (same view as the USER-ACTIVITY-* rules).</summary>
    public LogAnalyzer.Dfir.Analysis.UserActivityReport UserActivityView()
    {
        if (ActivityUnevaluable.Length > 0)
        {
            // rows are listed, but none is read against folders or letters that were not saved: no relevance, no "nedefinite în profil"
            var plain = LogAnalyzer.Dfir.Analysis.UserActivityAnalysis.Analyze(Timeline, [], [], evaluate: false);
            return plain.Total == 0 ? plain : new LogAnalyzer.Dfir.Analysis.UserActivityReport { Items = plain.Items, Unevaluable = ActivityUnevaluable };
        }
        return LogAnalyzer.Dfir.Analysis.Wp14Rules.UserActivityForCase(Timeline, ActivityFolders ?? Procedure?.ClassifiedFolders, FactsRemovableLetters);
    }
    /// <summary>„Ce s-a șters și de cine?” as the analysis answered it (Analysis/deletions.json); null when the case has no kept answer: it is then read from the timeline.</summary>
    public LogAnalyzer.Dfir.Analysis.DeletionReport? DeletedFiles { get; set; }
    /// <summary>WP15b: policy change timeline, configured/applied/enforced/observed levels, control gaps and unreliable-time windows (Analysis/policy_timeline.json).</summary>
    public PolicyTimelineResult? PolicyTimeline { get; set; }
    /// <summary>Set by the case loader when <see cref="PolicyTimeline"/> of a reopened case is not available: the sentence that says so ("" = it is).</summary>
    public string PolicyTimelineNotKept { get; set; } = "";
    public string PolicyTimelineLine => PolicyTimeline is null ? PolicyTimelineNotKept.Length > 0 ? PolicyTimelineNotKept : "Cronologie politici: nedefinită (nu a fost calculată)."
        : $"Cronologie politici: {LogAnalyzer.Dfir.Language.RoText.Count(PolicyTimeline.Changes.Count, "modificare", "modificări")} de politică, {LogAnalyzer.Dfir.Language.RoText.Count(PolicyTimeline.Applications.Count, "înregistrare", "înregistrări")} de aplicare GroupPolicy, {PolicyTimeline.Gaps.Count} decalaje de control, {PolicyTimeline.TimeWindows.Count} ferestre de oră nesigură."
          + (PolicyTimeline.ExpectedNote.Length > 0 ? " Politica așteptată: nedefinită." : "");
    /// <summary>WP14a: SHA-256 of the copies of the media / users registers in the case ("" = register not defined, nothing copied).</summary>
    public string MediaRegisterSha256 { get; set; } = "";
    public string UsersRegisterSha256 { get; set; } = "";
    /// <summary>What the report says about the registers: each defined (with the SHA-256 of its copy) or "nedefinit" (never "conform").</summary>
    public string RegisterLine { get; set; } = "Registre: nedefinite (nu au fost folosite).";
    public string ProcedureProfileSha256 { get; set; } = "";
    /// <summary>What the report says about the profile: each section defined or "nedefinit" (never "conform"), and the SHA-256 of the copy in the case.</summary>
    public string ProcedureProfileLine => "Profil de proceduri: " + (Procedure is null ? ProfileUnread.In(Gaps) ? "profilul nu a putut fi citit (regulile care depind de el au rulat fără el)" : "niciun profil (toate secțiunile nedefinite)" : LogAnalyzer.Dfir.Profile.ProfileOps.Describe(Procedure)
        + (ProcedureProfileSha256.Length > 0 ? $"; copie în caz Analysis/procedure_profile.json, SHA-256 {ProcedureProfileSha256}" : ""));
    /// <summary>
    /// WP4: the verdict on every finding and on the AI statements (Analysis/verification.json), from the separate verification module. Null for a run that
    /// did not get that far. The verdicts are also set on <see cref="Finding.Verification"/> in memory; findings.json on disk is never rewritten.
    /// </summary>
    public VerificationReport? Verification { get; set; }
    public string TimelineCsv { get; set; } = "";
    public string FindingsJson { get; set; } = "";
    /// <summary>How far the analysis got (UX contract §20). Not a verdict on any finding: see <see cref="Finding.Verification"/>.</summary>
    public OperationState State { get; set; } = OperationState.NotStarted;
    public string StateReason { get; set; } = "";
}

/// <summary>
/// The full investigation, as done by hand on a development PC: acquire (or import) evidence into a case, parse it with the
/// real parsers, build one timeline, correlate, record findings and evidence gaps. Every step leaves an audit trail.
/// </summary>
public sealed class InvestigationPipeline
{
    private const string Producer = "InvestigationPipeline";

    /// <summary>
    /// Master plan 6.12: the approved, verified offline threat-intelligence package of the station, loaded as one more rules root (null = none).
    /// The caller verifies it (signature, signer, file hashes) right before the run; a package that did not verify arrives with only a Problem.
    /// </summary>
    public LogAnalyzer.Dfir.Detection.ActiveThreatIntel? ThreatIntel { get; init; }
    private readonly ParserRegistry _registry;

    /// <summary>The procedure profile file to read when none is given; null = the one installed on this machine.</summary>
    public string? ProfilePath { get; init; }

    /// <summary>The collectors to run; null = <see cref="AllCollectors"/>. Tests give their own.</summary>
    internal IReadOnlyList<ICollector>? Collectors { get; init; }

    public InvestigationPipeline(ParserRegistry? registry = null) => _registry = registry ?? WindowsParsers.Registry;

    public static IReadOnlyList<ICollector> AllCollectors { get; } =
        [new LiveStateCollector(),
         // NtfsMetadata is second on purpose: the case folder usually sits on the system volume, so what the other collectors write rotates $LogFile
         // (measured window ~4.8 h / 64 MiB) before the shadow copy freezes it; live state stays first because it is the most volatile.
         new NtfsMetadataCollector(),
         new EventLogCollector(), new ArchivedLogsCollector(), new PrefetchCollector(), new ExecutionArtifactsCollector(), new SoftwareHiveCollector(), new SoftwareSubkeyHivesCollector(), new LocalSecurityStateCollector(), new BitLockerCollector(), new SrumCollector(), new AirGapFactsCollector(), new FirewallLogCollector(), new UserArtifactsCollector(), new PhoneLinkCollector(), new RemoteToolLogsCollector(), new UserHistoryCollector(), new CapabilityHistoryCollector(), new UsnJournalCollector(), new SetupApiLogCollector(), new RecentItemsCollector(), new DefenderDetectionHistoryCollector(), new WindowsSearchIndexCollector()];

    /// <summary>Creates a case. <paramref name="scope"/> is mandatory (owner decision 23): an incomplete scope is refused with <see cref="CaseScopeIncompleteException"/>.</summary>
    public static CaseWorkspace NewCase(string casesRoot, string name, CaseScope scope)
    {
        var started = $"CASE-{Environment.MachineName}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var id = started;
        for (int n = 2; Directory.Exists(Path.Combine(casesRoot, id)); n++) id = $"{started}-{n}";      // two investigations within one second
        return CaseWorkspace.Create(Path.Combine(casesRoot, id), new CaseInfo
        {
            CaseId = id, Name = name, Host = Environment.MachineName, User = Environment.UserName, CreatedAtUtc = DateTimeOffset.UtcNow,
            // tester T7-14: the person signed in to the application is the investigator; the Windows account only when nobody is
            Investigator = InvestigatorName(), Os = Environment.OSVersion.VersionString,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(), Timezone = TimeZoneInfo.Local.Id,
            CollectionMode = "investigation", Scope = scope,
            StationRole = LogAnalyzer.Core.Services.Edition.StationRoles.Name(LogAnalyzer.Core.Services.Edition.StationRoleContext.Role),
        });
    }

    private static string InvestigatorName() =>
        LogAnalyzer.Dfir.Auth.OperatorIdentity.SignedInAccount is not { } account ? $"{Environment.UserDomainName}\\{Environment.UserName}"
        : LogAnalyzer.Dfir.Auth.OperatorIdentity.Current?.Person is { Length: > 0 } person ? person : account;

    /// <summary>
    /// Imports existing evidence files — copies, never moves. Known artifacts get their type; anything else is type "file".
    /// <paramref name="zones"/>: the station time zone already decided for a file (path → Windows zone id, "" = not known), e.g. the target's zone
    /// from a remote package imported into the live case before the run; a file not listed gets the default below.
    /// </summary>
    /// <param name="carried">What the import of a remote package already decided for a file of the live case (path → evidence type and origin note).
    /// Lab 2026-11-16: the live case stores the package files in one folder, so a second NTUSER.DAT becomes "NTUSER_1.DAT"; re-typed by name in the run it
    /// became "file" and was never parsed, and the profile it came from was lost. The carried type is used only when the name gives no type.</param>
    public static List<EvidenceItem> Import(CaseWorkspace ws, IEnumerable<string> files, IReadOnlyDictionary<string, string>? zones = null,
        IReadOnlyDictionary<string, (string SourceType, string Note)>? carried = null)
    {
        var list = new List<EvidenceItem>();
        var srumFolders = new Dictionary<string, string>(StringComparer.Ordinal);
        var all = files.ToList();
        foreach (var f in all)
        {
            var type = ImportType(f);
            string carriedType = "", carriedNote = "";
            if (carried is not null && carried.TryGetValue(f, out var cv)) { carriedType = cv.SourceType ?? ""; carriedNote = cv.Note ?? ""; }
            if (type == "file" && carriedType.Length > 0 && carriedType != "file" && !carriedType.StartsWith("EventLog:", StringComparison.Ordinal)) type = carriedType;
            // the Windows Search index: Windows.db and the -wal beside it go together into one folder, so the parser finds the journal next to the database;
            // a -wal selected on its own beside a selected Windows.db is taken with it, not imported twice
            if (IsSearchDatabaseType(type)) { list.AddRange(ImportSearchIndex(ws, f, type)); continue; }
            // the history of the camera and of the microphone: the same, with its own -wal
            if (type == LogAnalyzer.Dfir.Windows.Parsers.CapabilityHistoryParser.SourceTypeName) { list.AddRange(LogAnalyzer.Dfir.Windows.Acquisition.CapabilityHistoryCollector.Import(ws, f)); continue; }
            if (LogAnalyzer.Dfir.Windows.Acquisition.CapabilityHistoryCollector.TakenWithDatabase(f, all)) continue;
            // a SRUM set that came from a remote package (its notes carry the set key) stays together, with the original names, in one folder per key:
            // SrumNetworkParser looks for the ESE logs beside the database and checks them against the case index
            if (type is "srum" or LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.SrumLogSourceType && SrumSetKey(carriedNote) is { } srumKey)
            {
                var folder = srumFolders.TryGetValue(srumKey, out var known0) ? known0 : srumFolders[srumKey] = Directory.CreateDirectory(Path.Combine(ws.RawDir("Import:srum"), "SRUM_" + srumKey)).FullName;
                var sdest = Path.Combine(folder, Path.GetFileName(f));
                using (var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var dst = new FileStream(sdest, FileMode.CreateNew, FileAccess.Write))
                    src.CopyTo(dst);
                File.SetLastWriteTimeUtc(sdest, File.GetLastWriteTimeUtc(f));
                list.Add(ws.RegisterStored(sdest, f, "Import:srum", type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported",
                    notes: "Importat de operator din: " + f + "; la importul pachetului: " + carriedNote,
                    timezone: zones is not null && zones.TryGetValue(f, out var szone) ? szone : null));
                continue;
            }
            if (f.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) && all.Any(x => x.Equals(f[..^4], StringComparison.OrdinalIgnoreCase) && IsSearchDatabaseType(ImportType(x)))) continue;
            // E1: an archived log ("Archive-Security-<date>.evtx") is the Security channel; E1/E10: the origin (archived log, Windows.old, shadow copy) goes into the notes and custody.
            var source = type == "evtx" ? LogAnalyzer.Dfir.Windows.Acquisition.HistoricalSources.ChannelFromFileName(f) : type;
            var origin = LogAnalyzer.Dfir.Analysis.EvidenceOrigin.Label(f);
            list.Add(ws.ImportFile(f, "Import:" + source, type == "evtx" ? "EventLog:" + source : type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion,
                notes: (origin.Length > 0 ? $"Sursă istorică ({origin}). " : "") + "Importat de operator din: " + f + (carriedNote.Length > 0 ? "; la importul pachetului: " + carriedNote : ""),
                // the zone decided where the file came from (a remote package: the target's zone from its manifest) is kept. Otherwise a session log of
                // AnyDesk / TeamViewer is in the local time of a station an operator import does not name: its times stay unconverted instead of being
                // read in this machine's zone. (Lab 2026-11-14: "Verifică și importă" put the package in the live case with the target's zone, then the
                // run re-imported those files as operator imports and the zone was lost.)
                timezone: zones is not null && zones.TryGetValue(f, out var known) ? known
                    : LogAnalyzer.Dfir.RemoteTools.RemoteToolLogFormats.IsKnown(type) ? "" : null));
            if (origin.Contains("VSS", StringComparison.Ordinal)) ws.Audit("vss.import", $"{list[^1].EvidenceId} din {f}");
        }
        return list;
    }

    /// <summary>
    /// The key of a remote SRUM set in the notes of an item: <see cref="LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumSetKeyPrefix"/> + 32 hex digits
    /// as the LAST segment of the notes, where the import writes it; null when there is none. Review 2026-11-16 MED: the notes also carry the user name from
    /// the target's manifest, so a "set SRUM: …" planted there must not be taken for the key (it would merge two sets into one folder).
    /// </summary>
    internal static string? SrumSetKey(string notes)
    {
        const string sep = "; ";
        var marker = sep + LogAnalyzer.Dfir.Windows.Acquisition.RemoteCollection.SrumSetKeyPrefix;
        var i = notes.LastIndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return null;
        var k = notes.AsSpan(i + marker.Length);
        return k.Length == 32 && Guid.TryParseExact(k, "N", out _) ? k.ToString() : null;
    }

    /// <summary>
    /// Imports a Windows Search Windows.db with the Windows.db-wal beside it (if any) into one new folder of the case, so the journal sits next to the
    /// database. The note says whether a journal was there; the pair still cannot be vouched for as one state (the parser writes that gap).
    /// </summary>

    private static bool IsSearchDatabaseType(string type) =>
        type == LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchIndexParser.SourceTypeName || type == LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.SourceTypeName;

    private static List<EvidenceItem> ImportSearchIndex(CaseWorkspace ws, string db, string type)
    {
        // Windows.db and Windows-gather.db go through the same pair logic; only the file name and the no-journal note differ
        var isGather = type == LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.SourceTypeName;
        var dbName = isGather ? LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.DatabaseFileName : LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchIndexParser.DatabaseFileName;
        var noWalNote = isGather ? LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.NoWalNote : LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchIndexParser.NoWalNote;
        var dir = Path.Combine(ws.RawDir("Import:" + type), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var items = new List<EvidenceItem>();
        var wal = db + "-wal";
        bool hasWal = File.Exists(wal);
        string Copy(string from, string name)
        {
            var dest = Path.Combine(dir, name);
            using (var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                src.CopyTo(dst);
            File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(from));
            return dest;
        }
        var origin = LogAnalyzer.Dfir.Analysis.EvidenceOrigin.Label(db);
        var note = (origin.Length > 0 ? $"Sursă istorică ({origin}). " : "") + "Importat de operator din: " + db + "." +
                   (hasWal ? $" Jurnalul {dbName}-wal de lângă bază a fost importat împreună cu ea." : " " + noWalNote);
        var dbItem = ws.RegisterStored(Copy(db, dbName), db, "Import:" + type, type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported", notes: note);
        items.Add(dbItem);
        if (hasWal)
            items.Add(ws.RegisterStored(Copy(wal, dbName + "-wal"), wal, "Import:" + type, LogAnalyzer.Dfir.Windows.Acquisition.WindowsSearchIndexCollector.WalSourceType,
                TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported", parentEvidenceId: dbItem.EvidenceId, notes: (isGather ? "Jurnalul WAL al bazei gather Windows Search, importat împreună cu " : "Jurnalul WAL al indexului Windows Search, importat împreună cu ") + db));
        if (origin.Contains("VSS", StringComparison.Ordinal)) ws.Audit("vss.import", $"{dbItem.EvidenceId} din {db}");
        return items;
    }

    /// <summary>The evidence type <see cref="Import"/> gives a file. Every file is evidence; one with no known type is "file" (hash IOCs, YARA). WP18: the intake screen uses the same rule.</summary>
    public static string ImportType(string f)
    {
            // A Recycle Bin $I record keeps the original extension ($IAB12CD.lnk, $IAB12CD.evtx): it is checked before the extension, by name and
            // content, or a deleted shortcut or event log would be typed by its extension and its deletion record lost (review round 2).
            if (Path.GetFileName(f).StartsWith("$I", StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "recycle_info") return "recycle_info";
            var ext = Path.GetExtension(f).ToLowerInvariant();
            return ext switch
            {
                ".evtx" => "evtx", ".pf" => "prefetch", ".pcapng" => "pcapng", ".lnk" => "lnk",
                _ when f.EndsWith(".automaticDestinations-ms", StringComparison.OrdinalIgnoreCase) => "jumplist_auto",
                _ when f.EndsWith(".customDestinations-ms", StringComparison.OrdinalIgnoreCase) => LogAnalyzer.Dfir.FileSystem.CustomJumpListParser.SourceTypeName,
                _ when Path.GetFileName(f).Equals("SRUDB.dat", StringComparison.OrdinalIgnoreCase) => "srum",
                // a Defender DetectionHistory file is named by a GUID, without extension: only a GUID name with the right content is typed
                _ when Guid.TryParse(Path.GetFileName(f), out _) && EvidenceFingerprint.Detect(f) == LogAnalyzer.Dfir.FileSystem.DefenderDetectionHistoryParser.FingerprintName => LogAnalyzer.Dfir.FileSystem.DefenderDetectionHistoryParser.SourceTypeName,
                // a Notepad tab file (<guid>.bin / .0.bin / .1.bin): only a GUID name with tab content; WindowState files have the same names and stay "file"
                _ when LogAnalyzer.Dfir.FileSystem.NotepadTabStateParser.TryTabFileName(Path.GetFileName(f), out _, out _) && EvidenceFingerprint.Detect(f) == LogAnalyzer.Dfir.FileSystem.NotepadTabStateParser.FingerprintName => LogAnalyzer.Dfir.FileSystem.NotepadTabStateParser.SourceTypeName,
                // the session logs of AnyDesk / TeamViewer: the exact file name AND the documented content (the type is the fingerprint name)
                _ when LogAnalyzer.Dfir.RemoteTools.RemoteToolLogFormats.ByName(Path.GetFileName(f)) is { } remoteLog && EvidenceFingerprint.Detect(f) == remoteLog => remoteLog,
                _ when Path.GetFileName(f).Equals("SYSTEM", StringComparison.OrdinalIgnoreCase)
                       || Path.GetFileName(f).EndsWith("SYSTEM.hiv", StringComparison.OrdinalIgnoreCase)
                       // the remote package writes "SYSTEM.hive" (audit 2026-11-16: it was never recognised); regf content required for this name
                       || Path.GetFileName(f).Equals("SYSTEM.hive", StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "regf" => "system_hive",
                _ when Path.GetFileName(f).Equals("Amcache.hve", StringComparison.OrdinalIgnoreCase) => "amcache",
                // the program lists of Windows 11 (PCA) are plain text: the exact name decides, before the content, so a hostile first line cannot give them to another parser
                _ when LogAnalyzer.Dfir.FileSystem.PcaLaunchParser.SourceTypeOf(Path.GetFileName(f)) is { } pca => pca,
                _ when EvidenceFingerprint.Detect(f) == "task_xml" => "task_xml",
                _ when EvidenceFingerprint.Detect(f) == "usn_fsutil" => "usn_journal",
                // the Windows Search index: the name Windows.db and an SQLite header; the tables are checked by the parser (another Windows.db is then refused there)
                _ when Path.GetFileName(f).Equals(LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchIndexParser.DatabaseFileName, StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "sqlite" => LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchIndexParser.SourceTypeName,
                // the gatherer database beside it: the name Windows-gather.db and an SQLite header (the parser checks the tables)
                _ when Path.GetFileName(f).Equals(LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.DatabaseFileName, StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "sqlite" => LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.SourceTypeName,
                _ when Path.GetFileName(f).Equals("History", StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "sqlite" => "chromium_history",
                _ when Path.GetFileName(f).Equals(LogAnalyzer.Dfir.Windows.Parsers.CapabilityHistoryParser.DatabaseFileName, StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "sqlite" => LogAnalyzer.Dfir.Windows.Parsers.CapabilityHistoryParser.SourceTypeName,
                // planner #13 D2: the files LocalSecurityStateCollector writes, recognised by content on import (B3 residual): the auditpol CSV by its GUID columns (the header is localized),
                // the local accounts snapshot by the keys of its first JSON object
                _ when EvidenceFingerprint.Detect(f) == "auditpol_csv" => LogAnalyzer.Dfir.Windows.Acquisition.LocalSecurityStateCollector.AuditSourceType,
                _ when LogAnalyzer.Dfir.Windows.Parsers.LocalAccountsParser.LooksLikeAccountsJson(f) => LogAnalyzer.Dfir.Windows.Acquisition.LocalSecurityStateCollector.AccountsSourceType,
                // planner #14 E8: the BitLocker snapshot, recognised by the "schema" key of its JSON
                _ when LogAnalyzer.Dfir.Windows.Parsers.BitLockerVolumesParser.LooksLikeBitLockerJson(f) => LogAnalyzer.Dfir.Windows.Parsers.BitLockerVolumesParser.SourceTypeName,
                // the snapshot of the linked phones, by the same key of its JSON
                _ when LogAnalyzer.Dfir.Windows.Parsers.PhoneLinkParser.LooksLikePhoneLinkJson(f) => LogAnalyzer.Dfir.Windows.Acquisition.PhoneLinkCollector.SourceType,
                // planner #11 A6: the PSReadLine history and the hosts file are plain text without a signature: the exact file name only (the parser reads any text)
                _ when LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.IsHistoryFileName(Path.GetFileName(f)) && EvidenceFingerprint.Detect(f) is "unknown" or "json" => LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.SourceTypeName,
                _ when Path.GetFileName(f).Equals("hosts", StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) is "unknown" or "json" => LogAnalyzer.Dfir.Network.HostsFileParser.SourceTypeName,
                _ when Path.GetFileName(f).Equals("places.sqlite", StringComparison.OrdinalIgnoreCase) && EvidenceFingerprint.Detect(f) == "sqlite" => "firefox_places",
                _ when RegistryHiveType(Path.GetFileName(f)) is { } hiveType && EvidenceFingerprint.Detect(f) == "regf" => hiveType,
                // Any other file is still evidence: copied, hashed, listed (no parser → SKIPPED_BY_DESIGN) and available to
                // hash IOCs and YARA rules.
                _ => "file",
            };
    }

    /// <summary>Hive kind from the usual file names of saved or copied hives.</summary>
    public static string? RegistryHiveType(string name)
    {
        var n = name.ToUpperInvariant();
        if (n is "NTUSER.DAT" or "HKCU.HIV" || n.StartsWith("NTUSER", StringComparison.Ordinal) && n.EndsWith(".HIV", StringComparison.Ordinal)) return "ntuser_hive";
        if (n is "SOFTWARE" or "SOFTWARE.HIV" or "SOFTWARE.HIVE" || n.EndsWith("_SOFTWARE.HIV", StringComparison.Ordinal)) return "software_hive";   // .HIVE: the remote package
        if (n is "USRCLASS.DAT" or "USRCLASS.HIV" || n.StartsWith("USRCLASS", StringComparison.Ordinal) && n.EndsWith(".HIV", StringComparison.Ordinal)) return "usrclass_hive";
        return null;
    }

    /// <param name="mediaRegister">WP14a: the media register to compare observed media with. When null the register installed on this machine
    /// (%PROGRAMDATA%\LogAnalyzer\registers) is loaded if there is one; without rows it is "registru nedefinit".</param>
    /// <param name="usersRegister">WP14a: users and clearances, loaded like the media register.</param>
    /// <param name="systemZone">WP14a: the zone of the analysed system, as the operator declares it ("" = not declared).</param>
    /// <param name="procedureProfile">The procedure profile to use. When null the profile installed on this machine (%PROGRAMDATA%\LogAnalyzer\profile) is loaded
    /// if there is one; with none, behaviour is exactly as before the profile existed (log clears are NotAssessed).</param>
    public InvestigationResult Run(CaseWorkspace ws, CollectionProfile profile, bool collect, IProgress<string>? progress = null, CancellationToken ct = default, ProcedureProfile? procedureProfile = null,
        MediaRegister? mediaRegister = null, UsersRegister? usersRegister = null, string systemZone = "", LogAnalyzer.Dfir.HashSets.HashSetLibrary? hashSets = null)
    {
        // before anything is written: the state file of a closed case stays the one of its last analysis
        if (ws.IsReadOnly) throw new InvalidOperationException("Cazul este deschis doar pentru citire: " + ws.ReadOnlyReason);
        var r = new InvestigationResult { Case = ws, State = OperationState.Running, StateReason = "Analiza rulează." };
        var times = progress is null ? null : new PhaseTimes(progress);
        try { MarkStarted(ws); var done = RunCore(r, ws, profile, collect, times, ct, procedureProfile, mediaRegister, usersRegister, systemZone, hashSets); times?.Finish(); return done; }
        catch (OperationCanceledException) { MarkEnded(r, ws, OperationState.Cancelled, "Oprit de operator; rezultatele parțiale nu sunt complete."); throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { MarkEnded(r, ws, OperationState.Failed, ErrorText.Of(ex)); throw; }
        // memory that ran out outside the reading of a file (there it is a gap of that file): the run is recorded as failed too, once the timeline is let go
        catch (OutOfMemoryException ex) { r.Timeline.Clear(); MarkEnded(r, ws, OperationState.Failed, ErrorText.Of(ex)); throw; }
        // evaluation 2026-11-05: a defect (ArgumentException in the evidence graph) left the case without run_state.json, read later as
        // "starea analizei este necunoscută"; the run is recorded as failed with what happened, then the exception goes on to the caller
        catch (Exception ex) { MarkEnded(r, ws, OperationState.Failed, $"Eroare internă în analiză ({ex.GetType().Name}): {ErrorText.Of(ex)}"); throw; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    /// <summary>Whether a rules folder still holds at least one rule file (ioc, yara or sigma).</summary>
    internal static bool HasRuleFiles(string root) =>
        new[] { "ioc", "yara", "sigma" }.Select(d => Path.Combine(root, d)).Any(d => Directory.Exists(d) && Directory.EnumerateFiles(d).Any());

    /// <summary>
    /// One parser over one file. Memory that runs out ends the reading of that file only: what was read of it is let go (it is what fills the memory) and the file is
    /// Failed, with the gap of <see cref="UnsaidGap"/>; the analysis goes on with the next file. The common base of the parsers turns every exception into a text,
    /// so the lack of memory is known by the name of the exception or by its Romanian sentence.
    /// </summary>
    internal static ParseResult RunParser(IEvidenceParser parser, EvidenceItem ev, string full, ListSink sink, CancellationToken ct)
    {
        int mark = sink.Events.Count;
        var noMemory = ErrorText.Of(new OutOfMemoryException()).TrimEnd('.');
        ParseResult? read = null;
        try { read = parser.Parse(ev, full, sink, ct); }
        catch (OutOfMemoryException) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sink.Events.RemoveRange(mark, sink.Events.Count - mark);
            return new ParseResult
            {
                EvidenceId = ev.EvidenceId, Parser = parser.Descriptor.ParserId, ParserVersion = parser.Descriptor.Version, ParserStatus = parser.Descriptor.StatusName, Status = EvidenceStatus.Failed,
                Error = $"citirea fișierului s-a oprit cu o eroare și nimic din el nu a fost păstrat: {ErrorText.Of(ex)}",
            };
        }
        if (read is not null && !read.Error.StartsWith(nameof(OutOfMemoryException), StringComparison.Ordinal) && !read.Error.Contains(noMemory, StringComparison.Ordinal)) return read;
        sink.Events.RemoveRange(mark, sink.Events.Count - mark);
        GC.Collect();
        var failed = new ParseResult
        {
            EvidenceId = ev.EvidenceId, Parser = parser.Descriptor.ParserId, ParserVersion = parser.Descriptor.Version, ParserStatus = parser.Descriptor.StatusName, Status = EvidenceStatus.Failed,
            Error = $"citirea fișierului a fost oprită și nimic din el nu a fost păstrat: {noMemory}",
        };
        failed.DerivedOutputs.AddRange(read?.DerivedOutputs ?? []);   // already in the case: they still get their line in the custody
        return failed;
    }

    /// <summary>The general gap of a file that was read in part or not at all; null when nothing is missing, or when the parser already said what is (a gap of its own and no error).</summary>
    internal static EvidenceGap? UnsaidGap(ParseResult pr, string file) =>
        pr.Status is EvidenceStatus.Failed or EvidenceStatus.Partial && (pr.Error.Length > 0 || pr.Gaps.All(g => g.IsNote))
            ? new EvidenceGap(file, pr.Status, pr.Error.Length > 0 ? pr.Error : $"{LogAnalyzer.Dfir.Language.RoText.Count(pr.MalformedRecords, "înregistrare", "înregistrări")} corupte",
                "Evenimente lipsă din cronologie", "Alt parser / copie a probei", "Posibil")
            : null;

    /// <summary>
    /// The custody line of one parser over one evidence item. The timeline is written after all of them, so no hash is recorded here (its own output line has
    /// it): hashing it per parser read the previous run's whole file again for every item, and recorded that old file.
    /// </summary>
    private static void RecordParsed(CaseWorkspace ws, string evidenceId, string parser, string version, string description) =>
        ws.Custody(new CustodyEntry(DateTimeOffset.UtcNow, LogAnalyzer.Dfir.Auth.OperatorIdentity.Who, "parsed", evidenceId, "", "Analysis/timeline.csv", "", parser, version, parser, description));

    private static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Security audit #17: an evidence index entry whose stored path resolves outside the case folder is reported and audited, never read.</summary>
    private static EvidenceGap OutsideCaseGap(CaseWorkspace ws, EvidenceItem ev)
    {
        ws.Audit("evidence.path_outside_case", $"{ev.EvidenceId} {ev.StoredPath}");
        return new EvidenceGap(ev.EvidenceId, EvidenceStatus.Failed, CaseWorkspace.OutsideCaseReason,
            "Proba nu a fost citită: indexul probelor indică un fișier din afara cazului (index modificat sau caz importat necorespunzător)",
            "Verificați indexul probelor și reimportați proba în caz", "Doar prin reachiziție");
    }

    /// <summary>The newest facts file of the case (adapters, burn tooling, printers, screenshots, virtual machines, archivers, camera / microphone), checked against its acquisition hash first; null when the case has none or it is unreadable.</summary>
    /// <summary>
    /// Planner #11 A5: the configuration audit over the stored SOFTWARE and SYSTEM hives of the case (the live "reg save" copies, VSS / Windows.old copies, imported hives).
    /// With neither hive in the case nothing is added (the coverage matrix already says the registry hives were not collected); with only one, the other is a gap.
    /// </summary>
    public static ConfigAuditResult ConfigurationFindings(CaseWorkspace ws, Func<string> nextId)
    {
        var hives = new List<ConfigHive>();
        foreach (var item in ws.LoadEvidence().Where(e => ConfigurationHiveReader.HiveOf(e) is not null))
        {
            var label = ConfigurationHiveReader.HiveOf(item)!;
            if (!ws.TryFullPath(item.StoredPath, out var full) || !File.Exists(full))
                hives.Add(new ConfigHive { Hive = label, EvidenceId = item.EvidenceId, Sha256 = item.Sha256, Error = $"copia hive-ului {label} din caz ({item.EvidenceId}) lipsește sau este în afara folderului cazului" });
            else hives.Add(ConfigurationHiveReader.Read(item, full));
        }
        // Quick profile: SOFTWARE subkey hives (reg save of 3 small keys). The full SOFTWARE hive is preferred whenever it is in the case and readable.
        if (!hives.Any(h => h.Hive == "SOFTWARE" && h.Error.Length == 0))
        {
            var subs = new List<(EvidenceItem Item, string FullPath)>();
            var absent = new List<(EvidenceItem Item, string FullPath)>();
            (EvidenceItem Item, string FullPath)? winlogon = null, windowsVersion = null;
            foreach (var item in ws.LoadEvidence().Where(e => (e.SourceType is ConfigurationHiveReader.SubkeyHiveType or ConfigurationHiveReader.AbsentType && ConfigurationHiveReader.SubkeyOf(e) is not null) || e.SourceType is ConfigurationHiveReader.WinlogonType or ConfigurationHiveReader.VersionType))
                if (ws.TryFullPath(item.StoredPath, out var full) && File.Exists(full))
                {
                    if (item.SourceType == ConfigurationHiveReader.WinlogonType) winlogon = (item, full);
                    else if (item.SourceType == ConfigurationHiveReader.VersionType) windowsVersion = (item, full);
                    else (item.SourceType == ConfigurationHiveReader.AbsentType ? absent : subs).Add((item, full));
                }
            if (subs.Count + absent.Count > 0 || winlogon is not null || windowsVersion is not null) hives.Add(ConfigurationHiveReader.ReadSoftwareSubkeys(subs, absent, winlogon, windowsVersion));
        }
        var res = ConfigurationAudit.Evaluate(hives, ws.Info.Host, nextId);
        if (hives.Count > 0)
            foreach (var missing in new[] { "SOFTWARE", "SYSTEM" }.Where(l => hives.All(h => h.Hive != l)))
                res.Gaps.Add(new EvidenceGap($"Configurație din hive-ul {missing}", EvidenceStatus.NotAvailable, $"hive-ul {missing} nu este în caz (nici hive-ul întreg, nici subcheile salvate de profilul Rapid: colectarea a eșuat sau a rulat fără drepturi de administrator)",
                    missing == "SOFTWARE" ? "UAC și Defender (protecție în timp real, excluderi) nu au putut fi verificate" : "SMB1, WDigest, protecția LSA și RDP/NLA nu au putut fi verificate",
                    $@"reg query pe stație sau o colectare Standard / Completă", "Da, printr-o nouă colectare"));
        return res;
    }

    private static AirGapFacts? LoadAirGapFacts(CaseWorkspace ws, InvestigationResult r)
    {
        var item = ws.LoadEvidence().Where(e => e.SourceType == AirGapFacts.SourceType).OrderByDescending(e => e.AcquiredAtUtc).FirstOrDefault();
        if (item is null) return null;
        if (!ws.TryFullPath(item.StoredPath, out var full))
        {
            r.Gaps.Add(OutsideCaseGap(ws, item));
            return null;
        }
        var pre = EvidencePreflight.Check(item, full);
        if (!pre.CanParse)
        {
            r.Gaps.Add(new EvidenceGap(Path.GetFileName(item.StoredPath), EvidenceStatus.Failed, $"{pre.Code}: {pre.Detail}", "Constatările despre adaptoare, imprimante, mașini virtuale, arhivatoare și echipamente lipsesc", "O nouă colectare a faptelor stației", "Doar prin reachiziție"));
            ws.Audit(pre.Code == "EVIDENCE_MUTATED" ? "evidence.mutated" : "evidence.preflight_failed", $"{item.EvidenceId} {pre.Code} {pre.Detail}");
            return null;
        }
        try
        {
            var facts = AirGapFacts.FromJson(File.ReadAllText(full));
            facts.EvidenceId = item.EvidenceId;
            return facts;
        }
        catch (JsonException ex)
        {
            r.Gaps.Add(new EvidenceGap(Path.GetFileName(item.StoredPath), EvidenceStatus.Failed, ErrorText.Of(ex), "Faptele stației nu au putut fi citite", "O nouă colectare", "Doar prin reachiziție"));
            return null;
        }
    }

    /// <summary>Why a transaction-log companion is not parsed on its own (evaluation 2026-11-05: „niciun parser înregistrat” read like a defect).</summary>
    internal static string? AuxiliaryNote(string sourceType) => sourceType switch
    {
        LogAnalyzer.Dfir.Windows.Acquisition.SrumCollector.SrumLogSourceType =>
            "jurnal de tranzacții ESE al bazei SRUM: nu se citește separat; parserul SRUM îl folosește la recuperarea unei copii „murdare”",
        LogAnalyzer.Dfir.Windows.Acquisition.WindowsSearchIndexCollector.WalSourceType or LogAnalyzer.Dfir.Windows.Acquisition.WindowsSearchIndexCollector.ShmSourceType =>
            "însoțitor (-wal / -shm) al indexului Windows Search: nu se citește separat; parserul îl pune lângă copia de lucru a bazei",
        LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.WalSourceType or LogAnalyzer.Dfir.Windows.Parsers.WindowsSearchGatherParser.ShmSourceType =>
            "însoțitor (-wal / -shm) al bazei gather Windows Search: nu se citește separat; parserul îl pune lângă copia de lucru a bazei",
        LogAnalyzer.Dfir.Windows.Acquisition.UserHistoryCollector.ChromiumWalSourceType or LogAnalyzer.Dfir.Windows.Acquisition.UserHistoryCollector.ChromiumJournalSourceType
            or LogAnalyzer.Dfir.Windows.Acquisition.UserHistoryCollector.FirefoxWalSourceType =>
            "însoțitor (-wal / -journal) al istoricului unui browser: nu se citește separat; parserul îl pune lângă copia de lucru a bazei sau, dacă nu îl poate folosi, o spune ca gol",
        LogAnalyzer.Dfir.Windows.Parsers.CapabilityHistoryParser.WalSourceType =>
            "însoțitor (-wal) al istoricului camerei și al microfonului: nu se citește separat; parserul îl pune lângă copia de lucru a bazei sau, dacă nu îl poate folosi, o spune ca gol",
        LogAnalyzer.Dfir.Windows.Acquisition.WindowsSearchIndexCollector.EdbSourceType =>
            "Windows.edb (ESE): păstrat doar ca probă; nu există parser pentru el",
        LogAnalyzer.Dfir.Windows.Acquisition.NtfsMetadataCollector.BootSourceType =>
            "sectorul de boot NTFS: nu se citește separat; MftParser și I30Parser îl folosesc când stă alături de $MFT",
        LogAnalyzer.Dfir.Windows.Acquisition.NtfsMetadataCollector.LogFileSourceType =>
            "$LogFile conservat brut din copia de umbră; nu are încă parser în această versiune",
        LogAnalyzer.Dfir.Windows.Acquisition.NtfsMetadataCollector.ManifestSourceType =>
            "manifestul colectării NTFS (SHA-256, copia de umbră, ora): document de proveniență, nu are parser",
        "amcache_log" => "jurnal de tranzacții al hive-ului Amcache: nu se citește separat; se reaplică pe o copie derivată a hive-ului (probă derivată, originalul rămâne nemodificat); dacă reaplicarea eșuează, motivul apare ca gol",
        _ => null,
    };

    /// <summary>
    /// A step the investigation can do without (tester T7-10: one broken service ended the whole run): what it throws becomes a gap under the name of the
    /// step, and the run goes on. Only the operator's stop and the lack of memory end it.
    /// </summary>
    /// <param name="outputs">The files this step writes in the case: what an earlier run left there goes first, so a step that fails leaves nothing that reads as its result.</param>
    internal static void Optional(InvestigationResult r, CaseWorkspace ws, string step, string lost, Action run, params string[] outputs)
    {
        try
        {
            foreach (var o in outputs) ws.WithdrawOutput(o, Producer, DfirInfo.ApplicationVersion);
            run();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            ws.Audit("investigation.step_failed", $"{step}: {ex.GetType().Name}: {ErrorText.Of(ex)}");
            r.Gaps.Add(new EvidenceGap(step, EvidenceStatus.Failed, $"pasul nu s-a încheiat: {ErrorText.Of(ex)}", lost, "Rulați din nou analiza", "Posibil"));
            r.StepsNotEnded.Add(step);
        }
    }

    /// <summary>The steps whose output a reopened case reads: with a failed gap under this name, the file is not the result of the last run.</summary>
    internal const string PolicyStep = "Cronologia politicilor", IdentityStep = "Identități și sesiuni", AntiForensicsStep = "Urme de ascundere", DeletionsStep = "Fișierele șterse",
                          VerificationStep = "Verificarea constatărilor", GraphStep = "Graful de probe";

    /// <summary>A run with a step that did not end is not a complete one. The reason names the steps, so a case opened later says it too.</summary>
    internal static (OperationState State, string Reason) LimitBySteps(OperationState state, string reason, IReadOnlyList<string> notEnded) =>
        notEnded.Count == 0 ? (state, reason)
        : state == OperationState.Completed ? (OperationState.Partial, $"Analiza s-a încheiat fără {(notEnded.Count == 1 ? "pasul" : "pașii")}: {string.Join("; ", notEnded)}. Aceasta nu verifică constatările.")
        : (state, $"{reason} Pași neîncheiați: {string.Join("; ", notEnded)}.");

    /// <summary>A step without which there is no result: the failure names the step. A file that cannot be read or written keeps its own exception.</summary>
    internal static T Necessary<T>(string step, Func<T> run)
    {
        try { return run(); }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException or IOException or UnauthorizedAccessException))
        {
            throw new InvalidOperationException($"pasul „{step}” nu a putut fi încheiat: {ErrorText.Of(ex)}", ex);
        }
    }

    /// <summary>
    /// The state an analysis leaves when nothing of it ends: a program that is closed or a computer that stops writes nothing more, and the case would keep the „Completed” of the analysis before
    /// (2026-12-23). <see cref="MarkEnded"/> replaces it. Read back by <see cref="CaseLoader"/>.
    /// </summary>
    internal static void MarkStarted(CaseWorkspace ws)
    {
        var now = DateTimeOffset.UtcNow;
        WriteState(ws, OperationState.Running, $"Analiza a început la {CaseClock.At(now, CaseClock.Of(ws.Info).Zone)} și nu s-a încheiat: programul a fost închis sau calculatorul s-a oprit.", now);
    }

    private static void WriteState(CaseWorkspace ws, OperationState state, string reason, DateTimeOffset at)
    {
        var path = Path.Combine(ws.Root, "Analysis", "run_state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        for (int attempt = 0; ; attempt++)
            try
            {
                // whole and on the disk before it takes the place of the old one: this is the file that is read after a power cut
                using (var fs = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    JsonSerializer.Serialize(fs, new RunState(ws.Info.CaseId, state, reason, at), new JsonSerializerOptions { WriteIndented = true });
                    fs.Flush(flushToDisk: true);
                }
                File.Move(path + ".tmp", path, overwrite: true);
                break;
            }
            // an antivirus that still reads the file: an end that is not written would be read as an analysis that was cut off
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(100); }
        ws.RecordOutput("Analysis/run_state.json", Producer, DfirInfo.ApplicationVersion);
    }

    private static void MarkEnded(InvestigationResult r, CaseWorkspace ws, OperationState state, string reason)
    {
        r.State = state;
        r.StateReason = reason;
        try
        {
            WriteState(ws, state, reason, DateTimeOffset.UtcNow);
            ws.Audit("investigation." + state.ToSpec().ToLowerInvariant(), reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the original failure is what the caller must see */ }
    }

    /// <summary>
    /// Writes the acquisition run record. A failure is audited and shown as a gap; it never throws, so it can neither mask the exception that ended
    /// the run nor fail an otherwise good run.
    /// </summary>
    internal static void CompleteRunRecord(AcquisitionRunRecorder recorder, CaseWorkspace ws, InvestigationResult r, OperationState state, string reason)
    {
        try { recorder.Complete(state, reason); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { ws.Audit("acquisition.run_record_failed", $"run={recorder.RunId} {ex.GetType().Name}: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}"); }
            catch (Exception ex2) when (ex2 is not OutOfMemoryException) { /* audit unavailable: the gap below still tells the operator; nothing may escape the finally */ }
            r.Gaps.Add(new EvidenceGap("Fișa colectării", EvidenceStatus.Failed, ErrorText.Of(ex), "Fișa colectării nu a putut fi scrisă; colectarea nu are înregistrare per rulare",
                "Repetarea colectării sau a scrierii fișei", "Posibil"));
        }
    }

    private InvestigationResult RunCore(InvestigationResult r, CaseWorkspace ws, CollectionProfile profile, bool collect, IProgress<string>? progress, CancellationToken ct, ProcedureProfile? procedureProfile = null,
        MediaRegister? mediaRegister = null, UsersRegister? usersRegister = null, string systemZone = "", LogAnalyzer.Dfir.HashSets.HashSetLibrary? hashSets = null)
    {
        using var clock = CaseClock.Use(CaseClock.Of(ws.Info).Zone);   // every sentence of this analysis tells its times in the zone of the case
        bool elevated = OperatingSystem.IsWindows() && IsAdministrator();
        var startedUtc = DateTimeOffset.UtcNow;   // master plan 6.16: the run manifest records when the run began
        var recorder = collect ? AcquisitionRunRecorder.Begin(ws, profile.ToString(), elevated) : null;
        ws.Audit("investigation.start", $"profile={profile} collect={collect} elevated={elevated}" + (recorder is null ? "" : $" run={recorder.RunId}"));
        if (collect && ScopeForm.PeriodEndsBeforeWarning(ws.Info.Scope, startedUtc) is { } periodWarning)
            ws.Audit("case.scope_period_before_collection", periodWarning);   // the approver's period is kept; the fact is recorded

        // 1. Acquisition. The run record is written when the loop ends, whatever way it ends.
        if (recorder is not null)
        {
            var runState = OperationState.Completed;
            var runReason = "";
            try
            {
                foreach (var c in (Collectors ?? AllCollectors).Where(c => (c.Profiles & profile) != 0))
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report($"Colectare: {LogAnalyzer.Dfir.Language.SourceNames.Of(c.Name)}");
                    var start = DateTimeOffset.UtcNow;
                    var mark = AcquisitionRunRecorder.EvidenceMark(ws);   // planner #9 item 2: index position, not the clock
                    CollectorOutcome o;
                    try { o = c.Collect(new CollectorContext { Case = ws, IsElevated = elevated }, ct); }
                    catch (OperationCanceledException)
                    {
                        // Whatever the collector had already stored belongs to the record even though it never returned an outcome.
                        recorder.AddInterrupted(c.Name, c.Version, EvidenceStatus.Partial, "colectare întreruptă (anulată)", start, DateTimeOffset.UtcNow, mark);
                        throw;
                    }
                    // tester T7-10: whatever one collector throws is a gap of its source (below), and the next one runs
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        o = new CollectorOutcome { Status = EvidenceStatus.Failed, Errors = { ErrorText.Of(ex) } };
                        o.Evidence.AddRange(AcquisitionRunRecorder.EvidenceSince(ws, c.Name, start, mark));
                    }
                    catch (Exception ex)
                    {
                        // Review round 2: the lack of memory still ends the run, but the evidence already stored is not left out of the record.
                        recorder.AddInterrupted(c.Name, c.Version, EvidenceStatus.Failed, ErrorText.Of(ex), start, DateTimeOffset.UtcNow, mark);
                        throw;
                    }
                    var end = DateTimeOffset.UtcNow;
                    var manifest = recorder.Add(c.Name, c.Version, o.Tool, o.ToolVersion, o.Status, o.Errors, o.Commands, o.Evidence, start, end);
                    r.Collection.Add(new CollectionRow(c.Name, o.Status, o.Evidence.Count, string.Join("; ", o.Errors), start, end));
                    ws.RecordCollection(new CollectionAuditRecord(c.Name, start, end, o.Status, o.ExitCode, o.Source, ws.Root, o.Evidence.Sum(e => e.Size),
                        manifest, o.Tool, o.ToolVersion, string.Join(" && ", o.Commands), string.Join("; ", o.Errors)));
                    if (o.Status is EvidenceStatus.NotAvailable or EvidenceStatus.Failed || o.Errors.Count > 0)
                        r.Gaps.Add(GapWording.Of(c.Name, o.Status, o.Errors, c.RequiresElevation, elevated, o.Absence));
                }
            }
            catch (OperationCanceledException) { runState = OperationState.Cancelled; runReason = "colectare anulată de operator"; throw; }
            catch (Exception ex) { runState = OperationState.Failed; runReason = ErrorText.Of(ex); throw; }
            finally { CompleteRunRecord(recorder, ws, r, runState, runReason); }
            r.LoadAcquisitionRuns(ws, ct);   // after the finally: a cancelled or failed run keeps its own exception
        }

        // 2. Parsing into one timeline.
        var analysisDir = Path.Combine(ws.Root, "Analysis");
        Directory.CreateDirectory(analysisDir);
        var sink = new ListSink();
        progress?.Report("Pregătire: jurnalele de tranzacții ale registrului");
        // Planner #13 C1: dirty hives with their transaction logs in the case are replayed onto a derived copy; the parsers read the copy, never the original
        var (replayed, rejectedCopies) = Necessary("Pregătirea registrului", () => (HiveLogReplay.Apply(ws, r, out var rejected0), rejected0));
        File.WriteAllText(Path.Combine(analysisDir, "parsers.json"), JsonSerializer.Serialize(_registry.Descriptors, new JsonSerializerOptions { WriteIndented = true }));
        ws.RecordOutput("Analysis/parsers.json", Producer, DfirInfo.ApplicationVersion);
        foreach (var ev in ws.LoadEvidence())
        {
            ct.ThrowIfCancellationRequested();
            if (!ws.TryFullPath(ev.StoredPath, out var full))
            {
                r.Parsing.Add(new ParseResult
                {
                    EvidenceId = ev.EvidenceId, Parser = "-", ParserVersion = "-", Status = EvidenceStatus.Failed,
                    Error = CaseWorkspace.OutsideCaseReason, ExpectedSha256 = ev.Sha256,
                });
                r.Gaps.Add(OutsideCaseGap(ws, ev));
                continue;
            }
            if (rejectedCopies.Contains(ev.EvidenceId))
            {
                r.Parsing.Add(new ParseResult
                {
                    EvidenceId = ev.EvidenceId, Parser = "-", ParserVersion = "-", Status = EvidenceStatus.SkippedByDesign,
                    Error = "copie derivată nefolosită: originalul ei sau copia s-a schimbat după reaplicarea jurnalelor (vezi golul EVIDENCE_MUTATED)", ExpectedSha256 = ev.Sha256,
                });
                continue;
            }
            if (replayed.TryGetValue(ev.EvidenceId, out var derivedCopy))
            {
                r.Parsing.Add(new ParseResult
                {
                    EvidenceId = ev.EvidenceId, Parser = "-", ParserVersion = "-", Status = EvidenceStatus.SkippedByDesign,
                    Error = $"înlocuit pentru parsare de copia derivată {derivedCopy.EvidenceId} (jurnalele de tranzacții aplicate); originalul rămâne nemodificat în caz", ExpectedSha256 = ev.Sha256,
                });
                continue;
            }
            var sel = _registry.Select(ev, full);
            if (!sel.HasCandidate)
            {
                // Live snapshots are read by LiveStateAnalyzer below; anything else is listed, never silently ignored.
                if (ev.SourceType is not ("live_snapshot" or "airgap_facts"))
                    r.Parsing.Add(new ParseResult
                    {
                        EvidenceId = ev.EvidenceId, Parser = "-", ParserVersion = "-", Status = EvidenceStatus.SkippedByDesign,
                        Error = AuxiliaryNote(ev.SourceType) ?? sel.Problem, ExpectedSha256 = ev.Sha256,
                    });
                continue;
            }
            if (sel.Parsers.Count == 0)
            {
                var pre0 = sel.Preflight!;
                var refused = new ParseResult
                {
                    EvidenceId = ev.EvidenceId, Parser = string.Join("|", _registry.Candidates(ev).Select(p => p.Descriptor.ParserId)), ParserVersion = "-",
                    Status = EvidenceStatus.Failed, Error = sel.Problem, ExpectedSha256 = ev.Sha256, SourceSha256Before = pre0.Sha256, SourceFingerprint = pre0.Fingerprint,
                };
                r.Parsing.Add(refused);
                // An empty or unexpected-format file that still matches its acquisition hash is the acquired file, only not interpreted.
                r.Gaps.Add(pre0.Status == PreflightStatus.FormatMismatch
                    ? new EvidenceGap(Path.GetFileName(ev.StoredPath), EvidenceStatus.Failed, refused.Error,
                        char.ToUpperInvariant(pre0.FormatNotice[0]) + pre0.FormatNotice[1..], "Verificați sursa originală; dacă acolo fișierul are conținut, reachiziție", "Doar prin reachiziție")
                    : new EvidenceGap(Path.GetFileName(ev.StoredPath), EvidenceStatus.Failed, refused.Error,
                        "Proba nu a fost parsată: rezultatele ar putea să nu provină din sursa achiziționată", "Reachiziție din sursa originală", "Doar prin reachiziție"));
                ws.Audit(pre0.Code == "EVIDENCE_MUTATED" ? "evidence.mutated" : "evidence.preflight_failed", $"{ev.EvidenceId} {sel.Problem}");
                continue;
            }
            var pre = sel.Preflight!;
            foreach (var parser in sel.Parsers)
            {
                progress?.Report($"Citire: {Path.GetFileName(ev.StoredPath)} · {LogAnalyzer.Dfir.Language.SourceNames.Of(parser.Descriptor.ParserId)}");
                var mark = sink.Events.Count;
                var pr = RunParser(parser, ev, full, sink, ct);
                // Derived files a parser kept in the case (e.g. a repaired EVTX, security audit #14) are hashed into custody, linked to their evidence.
                foreach (var derived in pr.DerivedOutputs)
                {
                    try { ws.RecordOutput(derived, parser.Descriptor.ParserId, parser.Descriptor.Version, [ev.EvidenceId]); }
                    catch (Exception dex) when (dex is ArgumentException or IOException or UnauthorizedAccessException)
                    { r.Gaps.Add(new EvidenceGap(derived, EvidenceStatus.Partial, $"proba derivată nu a putut fi înregistrată în custodie: {ErrorText.Of(dex)}", "Copia derivată nu are SHA-256 în lanțul de custodie", "Rularea din nou a analizei", "Posibil")); }
                }
                pr.ExpectedSha256 = ev.Sha256;
                pr.SourceSha256Before = pre.Sha256;
                pr.SourceFingerprint = pre.Fingerprint;
                var post = parser.Preflight(ev, full);
                pr.SourceSha256After = post.Sha256;
                if (!post.CanParse)
                {
                    // The source changed while it was being read: nothing extracted from it can be attributed to the acquired original.
                    sink.Events.RemoveRange(mark, sink.Events.Count - mark);
                    pr.Status = EvidenceStatus.Failed;
                    pr.Error = $"{post.Code} în timpul parsării: {post.Detail}" + (pr.Error.Length > 0 ? $" | {pr.Error}" : "");
                    ws.Audit("evidence.mutated", $"{ev.EvidenceId} during parse {post.Detail}");
                }
                else
                    ProvenanceBinder.BindEvents(sink.Events.Skip(mark), ev, parser.Descriptor.ParserId, parser.Descriptor.Version);
                r.Parsing.Add(pr);
                RecordParsed(ws, ev.EvidenceId, parser.Descriptor.ParserId, parser.Descriptor.Version, $"{LogAnalyzer.Dfir.Language.RoText.Count(pr.Records, "înregistrare", "înregistrări")}, stare {LogAnalyzer.Dfir.Language.RoLabels.Source(pr.Status)} ({pr.Status.ToSpec()})");
                r.Gaps.AddRange(pr.Gaps);
                if (UnsaidGap(pr, Path.GetFileName(ev.StoredPath)) is { } unsaid) r.Gaps.Add(unsaid);
            }
        }
        r.Timeline.AddRange(sink.Events.OrderBy(e => e.Time.Utc ?? DateTimeOffset.MaxValue));
        r.Gaps.AddRange(AuditCoverage.Gaps(r.Timeline));
        // testers T8-1, T8-14: what was not brought and, first of all, what was brought and not read; the report never says „nothing was found” about it in silence
        if (!collect && IncomingEvidence.NotBrought(ws.LoadEvidence(), r.Timeline) is { } notBrought) r.Gaps.Insert(0, notBrought);
        if (UnreadEvidence.Gap(ws, r.Parsing) is { } unread) r.Gaps.Insert(0, unread);

        // 3. Correlation (timeline) + live state.
        progress?.Report("Corelare");
        // WP15a: the procedure profile (explicit, or the one installed on this machine) turns log clears into Routine / Unexpected; without one they stay NotAssessed.
        var profileIssues = new List<ProfileIssue>();
        if (procedureProfile is null)
        {
            var loaded = new ProfileProvider(ProfilePath).Snapshot();
            if (loaded.Unreadable is not null)
                r.Gaps.Add(ProfileUnread.Gap(string.Join("; ", loaded.Issues.Where(i => i.IsError).Select(i => i.Message))));
            profileIssues.AddRange(loaded.Issues);
            procedureProfile = loaded.Profile;
            foreach (var i in loaded.Issues.Where(i => i.IsError)) ws.Audit("profile.issue", i.ToString());
        }
        else profileIssues.AddRange(ProfileOps.Validate(procedureProfile));
        LogMaintenancePolicy? maintenance = null;
        if (procedureProfile is not null)
        {
            r.Procedure = procedureProfile;
            r.ProcedureProfileSha256 = ProfileSnapshot.WriteTo(ws, procedureProfile, profileIssues);
            maintenance = ProfileSnapshot.MaintenancePolicyFor(procedureProfile, r.Timeline.Where(e => e.Time.Utc is not null).Select(e => e.Time.Utc!.Value), ws.Info.Timezone);
        }
        var unreadTexts = new List<TimelineEvent>();
        var found = Necessary("Corelarea evenimentelor", () => new List<Finding>(Correlation.Run(r.Timeline, maintenance, procedureProfile, unreadTexts)));
        if (UnreadTexts.Gap(unreadTexts) is { } unreadGap) r.Gaps.Add(unreadGap);
        // WP14a: removable media against the media register, CD/DVD, and NIC / Wi-Fi / Bluetooth / DHCP on an air-gapped or standalone scope.
        progress?.Report("Suporturi de stocare amovibile și integritate air-gap");
        int wp14No = LiveStateAnalyzer.MaxFindingNo(found);
        AirGapFacts? airGapFacts = null;
        Optional(r, ws, "Faptele stației", "Constatările despre adaptoare, imprimante, mașini virtuale și echipamente lipsesc", () => airGapFacts = LoadAirGapFacts(ws, r));
        r.FactsRemovableLetters.AddRange(airGapFacts?.RemovableLetters ?? []);
        Optional(r, ws, "Suporturi de stocare amovibile", "Constatările despre suporturile amovibile și izolarea stației lipsesc", () =>
        {
            var wp14 = Wp14Analysis.Run(ws, r.Timeline, () => $"F-{++wp14No:D4}", mediaRegister, usersRegister, procedureProfile, systemZone, facts: airGapFacts,
                srumLeftOut: string.Join("; ", r.Gaps.Where(g => g.Artifact == SrumNetworkParser.UndatedArtifact).Select(g => g.Reason).Distinct()));
            found.AddRange(wp14.Findings);
            r.MediaRegisterSha256 = wp14.MediaSha256; r.UsersRegisterSha256 = wp14.UsersSha256; r.RegisterLine = wp14.Line;
        });
        // a command that copies or packs files onto a removable medium („au plecat date?”), from the command lines, the transcripts and the typed history
        Optional(r, ws, "Copierea pe suporturi amovibile", "Comenzile de copiere pe suporturi nu au fost căutate", () =>
        {
            found.AddRange(Wp14Rules.CopyOut(r.Timeline, () => $"F-{++wp14No:D4}", new Wp14Input { Scope = ws.Info.Scope, Profile = procedureProfile, Facts = airGapFacts }));
        });
        // a command that deletes a user's files („cine mi-a șters fișierele?”), from the same records
        Optional(r, ws, "Comenzile de ștergere", "Comenzile care șterg fișiere nu au fost căutate", () => found.AddRange(DeletionFindings.Run(r.Timeline, () => $"F-{++wp14No:D4}")));
        progress?.Report("Constatări din configurație, conturi, BitLocker, actualizări și starea live");
        // Planner #11 A5: configuration findings (UAC, SMB1, WDigest, LSA, Defender, RDP/NLA) read from the STORED SOFTWARE / SYSTEM hives, so the evidence is a hashed copy in the case
        Optional(r, ws, "Configurația din registru", "Constatările despre configurație (UAC, SMB1, WDigest, LSA, Defender, RDP) lipsesc", () =>
        {
            int cfgNo = LiveStateAnalyzer.MaxFindingNo(found);
            var cfg = ConfigurationFindings(ws, () => $"F-{++cfgNo:D4}");
            found.AddRange(cfg.Findings); r.Gaps.AddRange(cfg.Gaps);
        });
        // Planner #12 B3: audit-policy, Guest and local-Administrators findings from the stored auditpol CSV / local accounts JSON (quote = the raw line)
        Optional(r, ws, "Audit, conturi și administratori", "Constatările despre politica de audit și conturile locale lipsesc", () =>
        {
            int lsNo = LiveStateAnalyzer.MaxFindingNo(found);
            var localSec = LocalSecurityAudit.Evaluate(r.Timeline, ws.Info.Host, () => $"F-{++lsNo:D4}");
            found.AddRange(localSec.Findings); r.Gaps.AddRange(localSec.Gaps);
        });
        // Planner #14 E8: BitLocker / device encryption of every volume from the stored WMI snapshot
        Optional(r, ws, "Criptarea discurilor", "Starea BitLocker nu a fost verificată", () =>
        {
            int blNo = LiveStateAnalyzer.MaxFindingNo(found);
            var bitLocker = BitLockerAudit.Evaluate(r.Timeline, ws.Info.Host, () => $"F-{++blNo:D4}");
            found.AddRange(bitLocker.Findings); r.Gaps.AddRange(bitLocker.Gaps);
        });
        // Planner #14 E4: no successful quality update for more than 60 days before the collection (System log, WindowsUpdateClient 19); a log shorter than 60 days is a gap
        Optional(r, ws, "Actualizările Windows", "Vechimea actualizărilor nu a fost verificată", () =>
        {
            int updNo = LiveStateAnalyzer.MaxFindingNo(found);
            var systemEvidence = r.Timeline.Where(e => e.Source.Equals("EventLog:System", StringComparison.OrdinalIgnoreCase)).Select(e => e.EvidenceId).ToHashSet(StringComparer.Ordinal);
            var collectedAt = ws.LoadEvidence().Where(e => systemEvidence.Contains(e.EvidenceId)).Select(e => e.AcquiredAtUtc).DefaultIfEmpty(ws.Info.CreatedAtUtc).Max();
            var updates = WindowsUpdateAudit.Evaluate(r.Timeline, collectedAt, ws.Info.Host, () => $"F-{++updNo:D4}");
            found.AddRange(updates.Findings); r.Gaps.AddRange(updates.Gaps);
        });
        // the drivers whose fingerprint is in the public list LOLDrivers (Amcache, Sysmon 6, the files of the case)
        Optional(r, ws, "Driverele cunoscute ca periculoase", KnownDriverFindings.Lost, () =>
        {
            int drvNo = LiveStateAnalyzer.MaxFindingNo(found);
            var drivers = KnownDriverFindings.Evaluate(ws.LoadEvidence(), r.Timeline, ws.Info.Host, () => $"F-{++drvNo:D4}");
            found.AddRange(drivers.Findings); r.Gaps.AddRange(drivers.Gaps);
        });
        if (RemoteAccessNames.Gap() is { } unreadList) r.Gaps.Add(unreadList);   // the list behind REMOTE-TOOL-LISTED
        foreach (var live in ws.LoadEvidence().Where(e => e.SourceType == "live_snapshot"))
        {
            if (!ws.TryFullPath(live.StoredPath, out var liveFull)) { r.Gaps.Add(OutsideCaseGap(ws, live)); continue; }
            var pre = EvidencePreflight.Check(live, liveFull);
            if (!pre.CanParse)
            {
                r.Gaps.Add(new EvidenceGap(Path.GetFileName(live.StoredPath), EvidenceStatus.Failed, $"{pre.Code}: {pre.Detail}",
                    "Constatările din starea live lipsesc", "Un nou instantaneu al stării live", "Doar prin reachiziție"));
                ws.Audit(pre.Code == "EVIDENCE_MUTATED" ? "evidence.mutated" : "evidence.preflight_failed", $"{live.EvidenceId} {pre.Code} {pre.Detail}");
                continue;
            }
            Optional(r, ws, "Starea live", "Constatările din starea live lipsesc", () => found.AddRange(LiveStateAnalyzer.Analyze(live, liveFull, LiveStateAnalyzer.MaxFindingNo(found)).ToList()));   // evaluation 2026-11-05: found.Count collided with a reserved id (F-0305 twice -> EvidenceGraph crash)
        }
        // tester T7-1: the audits above are given the case host; for what was brought from another computer the station is the one of the evidence
        var stations = Necessary("Stabilirea stației probelor", () => new EvidenceStations(ws, r.Timeline));
        found = found.Select(stations.Place).ToList();
        // the same service / task from the registry, the events and the live snapshot is one finding with the highest severity (before LiveFindingMerger, which keeps the stored copy)
        Optional(r, ws, "Unirea constatărilor despre același obiect", "Constatările despre același obiect pot apărea de mai multe ori sau nelegate", () =>
        {
            var sameObject = LogAnalyzer.Dfir.Analysis.SameObjectMerge.Merge(found, r.Timeline);
            if (sameObject.Merged > 0) ws.Audit("finding.same_object_merged", $"{sameObject.Merged} constatări despre același serviciu sau aceeași activitate planificată unite (același program)");
            found = sameObject.Findings;
        });
        // Planner #12 B2: one finding per task / Run value / Startup entry seen both live and in a stored copy (before sequences and the rest point at finding ids)
        Optional(r, ws, "Unirea stării live cu copiile stocate", "Constatările despre același obiect pot apărea de mai multe ori sau nelegate", () =>
        {
            var merged = LiveFindingMerger.Merge(found);
            if (merged.Merged > 0) { found = merged.Findings; ws.Audit("finding.live_merged", $"{merged.Merged} constatări din starea live unite cu copia stocată a aceluiași obiect"); }
        });
        // Planner #14 E3: an Add-MpPreference -ExclusionPath line of the PowerShell history that matches a listed Defender exclusion becomes evidence of CFG-DEFENDER-EXCL
        Optional(r, ws, "Legarea comenzilor de excluderile Defender", "Constatările despre același obiect pot apărea de mai multe ori sau nelegate", () =>
        {
            var exclMerged = DefenderExclusionHistoryMerger.Merge(found);
            if (exclMerged.Merged > 0) { found = exclMerged.Findings; ws.Audit("finding.exclusion_history_merged", $"{exclMerged.Merged} comenzi din istoricul PowerShell unite cu constatarea excluderilor Defender"); }
        });
        // G2: the Defender 5007 that added each listed exclusion path becomes evidence of CFG-DEFENDER-EXCL; DEF-DETECTION findings under that folder become related findings
        Optional(r, ws, "Legarea excluderilor Defender de detecții", "Constatările despre același obiect pot apărea de mai multe ori sau nelegate", () =>
        {
            var exclDetections = DefenderExclusionDetectionMerger.Merge(found, r.Timeline);
            if (exclDetections.Linked > 0) { found = exclDetections.Findings; ws.Audit("finding.exclusion_detection_linked", $"{exclDetections.Linked} căi excluse de la scanarea Defender legate de evenimentul 5007 și de detecțiile din acel folder"); }
        });
        // WP15b: policy change timeline, configured/applied/enforced/observed and control gaps, from the case timeline alone (EVTX is enough; the expected policy comes from the profile link).
        progress?.Report("Cronologie politici");
        Optional(r, ws, PolicyStep, "Schimbările de politică nu au fost urmărite", () =>
        {
            var expectedIssues = new List<string>();
            var expectedSettings = PolicyTimeline.ExpectedFromProfile(procedureProfile, expectedIssues);
            foreach (var issue in expectedIssues) ws.Audit("policy_timeline.expected_issue", issue);
            var policyTimeline = PolicyTimeline.Build(r.Timeline, new PolicyTimelineOptions
            {
                Expected = expectedSettings, ExpectedIssues = expectedIssues, Maintenance = maintenance,
                HighFindingTimesUtc = found.Where(x => x.Severity >= Severity.High && (x.FirstSeenUtc ?? x.LastSeenUtc) is not null).Select(x => (x.FirstSeenUtc ?? x.LastSeenUtc)!.Value).ToList(),
            });
            int lastFindingNo = LiveStateAnalyzer.MaxFindingNo(found);
            found.AddRange(policyTimeline.ToFindings(() => $"F-{++lastFindingNo:D4}"));
            r.PolicyTimeline = policyTimeline;
        }, "Analysis/policy_timeline.json");
        // WP14b: combined sequences (control gap + media, SMB + staging + USB, portable software + archive + USB) over the findings and rows above; they add no second detection.
        progress?.Report("Secvențe combinate");
        Optional(r, ws, "Secvențele combinate", "Secvențele de acțiuni nu au fost căutate", () =>
        {
            int sequenceNo = LiveStateAnalyzer.MaxFindingNo(found);
            var sequences = SequenceRules.Run(r.Timeline, found, () => $"F-{++sequenceNo:D4}", new SequenceInput { Scope = ws.Info.Scope });
            found.AddRange(sequences);
        });
        progress?.Report("Potrivire cu seturile de amprente, memoria și rețeaua");
        // R7a: fingerprint sets imported by the operator. Known-bad -> high finding; known-good -> label only (Analysis/known_hashes.json), the item stays in the case.
        var hashSetList = (hashSets ?? new LogAnalyzer.Dfir.HashSets.HashSetLibrary()).Load(out var hashSetProblems);
        foreach (var hp in hashSetProblems) { r.Gaps.Add(new EvidenceGap("Set de amprente", EvidenceStatus.Failed, hp, "Setul nu a fost folosit la potrivire", "Reimportați setul", "Da")); ws.Audit("hashset.problem", hp); }
        // Coverage, said plainly: the case's samples are compared by SHA-256 only; a set of MD5 / SHA-1 only reaches the event fields that carry those hashes.
        foreach (var hs in hashSetList.Where(h => !h.Info.CoversEvidenceSamples))
            r.Gaps.Add(new EvidenceGap("Set de amprente", EvidenceStatus.Partial, $"Setul „{hs.Info.Name}” conține doar {string.Join(", ", hs.Info.Algorithms)}. {LogAnalyzer.Dfir.HashSets.HashSetMatcher.CoverageNote}",
                "Probele din caz (fișierele importate) nu sunt comparate cu acest set", "Folosiți un set cu SHA-256 pentru probele din caz", "Da"));
        Optional(r, ws, "Potrivirea cu seturile de amprente", "Probele nu au fost comparate cu seturile de amprente", () =>
        {
            var hashMatches = LogAnalyzer.Dfir.HashSets.HashSetMatcher.Match(hashSetList, ws.LoadEvidence(), r.Timeline);
            int hashFindingNo = LiveStateAnalyzer.MaxFindingNo(found);
            found.AddRange(LogAnalyzer.Dfir.HashSets.HashSetMatcher.ToFindings(hashMatches, () => $"F-{++hashFindingNo:D4}"));
            r.KnownHashMatches.AddRange(hashMatches);
        });
        // Master plan 6.6: rules over Volatility rows and the memory/disk correlation, from the case timeline alone.
        Optional(r, ws, "Analiza memoriei", "Constatările din memorie lipsesc", () =>
        {
            int memFindingNo = LiveStateAnalyzer.MaxFindingNo(found);
            var memFindings = LogAnalyzer.Dfir.Memory.MemoryFindings.Run(r.Timeline, () => $"F-{++memFindingNo:D4}");
            found.AddRange(memFindings.Findings);
            r.Gaps.AddRange(memFindings.Gaps);
        });
        // Master plan 6.5: beaconing and scan heuristics over the connections, and the endpoint process behind a sensor-observed connection.
        Optional(r, ws, "Analiza conexiunilor de rețea", "Conexiunile repetate și scanările nu au fost căutate", () =>
        {
            int netFindingNo = LiveStateAnalyzer.MaxFindingNo(found);
            var net = LogAnalyzer.Dfir.Network.NetworkHeuristics.Run(r.Timeline, () => $"F-{++netFindingNo:D4}");
            found.AddRange(net.Findings);
            r.Gaps.AddRange(net.Gaps);
            LogAnalyzer.Dfir.IO.Json.Write(Path.Combine(analysisDir, "network_links.json"), net.Links);
            ws.RecordOutput(LogAnalyzer.Dfir.Network.NetworkHeuristicsResult.LinksRelPath, "NetworkHeuristics", "1", net.Links.Select(l => l.NetworkEvidenceId).Concat(net.Links.Select(l => l.EndpointEvidenceId)).Distinct());
        });
        if (collect)
        {
            progress?.Report("Verificarea semnăturilor fișierelor din constatări");
            // evaluation 2026-11-05: a signed per-user program is checked on this station before it is reported as high (see SignatureCalibration)
            // review 2026-11-05: only findings whose every piece of evidence was collected live on this host (not imported, not remote)
            Optional(r, ws, "Verificarea semnăturilor", "Nivelul constatărilor nu a fost ajustat după semnăturile fișierelor", () =>
            {
                var liveHere = ws.LoadEvidence().Where(e => e.Collector is { Length: > 0 } c && c != "Import" && !c.Contains("remote package", StringComparison.OrdinalIgnoreCase)
                                                     && !string.Equals(e.AcquisitionMethod, "imported", StringComparison.OrdinalIgnoreCase)   // review round 2 LOW-1: Host is the case host for every item
                                                     && !e.Source.StartsWith("Historical:", StringComparison.Ordinal)   // Windows.old and archived logs: of an earlier time, maybe of an earlier installation
                                                     && string.Equals(e.Host, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                                 .Select(e => e.EvidenceId).ToHashSet(StringComparer.Ordinal);
                var calibrated = SignatureCalibration.Apply(found, p => StationPath.OffStation(p).Length == 0 && File.Exists(p), Native.Authenticode.Verify, ArtifactPathResolver.ForThisStation().Resolve,
                    f => f.SupportingEvidence.Count > 0 && f.SupportingEvidence.All(e => liveHere.Contains(e.EvidenceId))).ToList();
                int lowered = calibrated.Where((x, i) => x.Severity != found[i].Severity).Count();
                if (lowered > 0) ws.Audit("finding.severity_calibrated", $"{lowered} constatări din locații în care utilizatorii pot scrie coborâte cu un nivel: fișier semnat valid, verificat pe stație, probe colectate pe stație");
                found = calibrated;
            });
        }
        // the chains, now that the rules for removable media have spoken: an incident begins with the program started from the stick, not with its child
        Optional(r, ws, "Înlănțuirea constatărilor", "Constatările nu au fost legate în incidente", () =>
        {
            int chainNo = LiveStateAnalyzer.MaxFindingNo(found);
            found = Correlation.Relink(found, () => $"F-{++chainNo:D4}");
        });
        progress?.Report("Legarea constatărilor de probe");
        var (kept, rejected) = Necessary("Legarea constatărilor de probe", () => ProvenanceBinder.BindFindings(found, ws.LoadEvidence().ToDictionary(e => e.EvidenceId, StringComparer.Ordinal), r.Timeline));
        Optional(r, ws, "Verificarea orelor", "Siguranța orelor din constatări nu a fost apreciată", () =>
        {
            LogAnalyzer.Dfir.Case.ClockMemory.Refresh();
            TimeReliability.Apply(kept, r.Timeline, LogAnalyzer.Dfir.Case.ClockMemory.StartupWarning.Length > 0);
        });
        // Finding contract: semantic type, standard state, limitations, provenance, audit trail (added beside Classification).
        var parsersByEvidence = r.Parsing.Where(p => p.Parser != "-" && p.Status is EvidenceStatus.Success or EvidenceStatus.Partial or EvidenceStatus.Empty)
                                         .GroupBy(p => p.EvidenceId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(p => p.Parser).Distinct().ToList(), StringComparer.Ordinal);
        // the plain sentence names the person an account belongs to (users register) and tells the time in the station's zone
        if (ProfileUnread.In(r.Gaps)) ProfileUnread.Correct(kept);
        kept = Necessary("Formularea constatărilor", () => FindingContract.Enrich(kept, new FindingContractContext { ParsersOf = e => parsersByEvidence.GetValueOrDefault(e) ?? [], NowUtc = DateTimeOffset.UtcNow,
            // the saved register when the caller passes none, as the media rules do (Wp14Analysis): the app passed none, so no person was ever named
            PersonOf = (usersRegister ?? LogAnalyzer.Dfir.Registers.RegisterStore.Load<LogAnalyzer.Dfir.Registers.UsersRegister>().Register) is { } ur ? ur.PersonOf : null, Zone = CaseClock.Zone,
            AccountOfSid = LogAnalyzer.Dfir.Language.AccountResolver.FromEvents(r.Timeline) }).ToList());
        // the catalogue says what is usually missing; what this case has (parent process, command line, account, runs) is not said to be missing
        Optional(r, ws, "Probele care lipsesc", "Lista probelor lipsă de la constatări poate numi și probe care există în caz", () => MissingEvidenceCheck.Correct(kept, r.Timeline));
        Optional(r, ws, "Actualizarea Windows", "Constatările de dinaintea ultimei actualizări Windows nu spun că ea reface jurnalele și alte urme", () => WindowsHistory.From(r.Timeline, ws.LoadEvidence()).Say(kept));
        Optional(r, ws, "Cine mai putea face faptele", "Constatările nu spun când o faptă putea fi și a celui conectat de la distanță sau a unui program", () => OtherHands.Say(kept, r.Timeline));
        r.Findings.AddRange(kept);
        foreach (var dup in kept.GroupBy(x => x.FindingId, StringComparer.Ordinal).Where(x => x.Count() > 1))
        {
            // numbering defect, said plainly instead of crashing later (EvidenceGraph, report): the findings stay, the id is ambiguous
            ws.Audit("finding.duplicate_id", $"{dup.Key} x{dup.Count()}: {string.Join(", ", dup.Select(x => x.RuleId))}");
            r.Gaps.Add(new EvidenceGap("Numerotarea constatărilor", EvidenceStatus.Partial, $"Identificatorul {dup.Key} a fost dat la {dup.Count()} constatări ({string.Join(", ", dup.Select(x => x.RuleId))})",
                "Trimiterile între constatări după acest identificator pot fi ambigue", "Raportați defectul; reluați analiza după actualizare", "Da"));
        }
        r.RejectedFindings.AddRange(rejected);
        foreach (var x in rejected) ws.Audit("finding.rejected", $"{x.Finding.FindingId} {x.Finding.RuleId}: {x.Reason}");

        // 4. Outputs, kept in the case and hashed into custody.
        progress?.Report("Scriere rezultate");
        // WP3b: every file written below is registered in the custody chain with its SHA-256 and the evidence it rests on.
        var evidenceIds = ws.LoadEvidence().Select(e => e.EvidenceId).ToList();
        r.TimelineCsv = Path.Combine(analysisDir, "timeline.csv");
        TimelineCsv.Write(r.TimelineCsv, r.Timeline);
        ws.RecordOutput("Analysis/timeline.csv", Producer, DfirInfo.ApplicationVersion, evidenceIds);
        // E7: what the user-activity view needs after the case is reopened (timeline.csv does not keep the parser fields, the profile or the station's removable letters).
        r.ActivityFolders = [.. r.Procedure?.ClassifiedFolders.Select(f => new LogAnalyzer.Dfir.Profile.ClassifiedFolderRow { Path = f.Path, Note = f.Note }) ?? []];
        LogAnalyzer.Dfir.Analysis.UserActivityContext.From(r.Timeline, r.ActivityFolders, r.FactsRemovableLetters).Write(Path.Combine(analysisDir, "user_activity.json"));
        ws.RecordOutput(LogAnalyzer.Dfir.Analysis.UserActivityContext.RelPath, Producer, DfirInfo.ApplicationVersion, evidenceIds);
        // answered now, while the records still have the account and the file in their fields
        Optional(r, ws, DeletionsStep, "Răspunsul la „Ce s-a șters și de cine?” nu este păstrat în caz", () =>
        {
            r.DeletedFiles = Deletions.Of(r.Timeline);
            if (SavedDeletions.From(r.DeletedFiles, r.Timeline, LogAnalyzer.Dfir.Language.AccountResolver.FromEvents(r.Timeline)) is not { } kept) return;
            kept.Write(Path.Combine(analysisDir, Path.GetFileName(SavedDeletions.RelPath)));
            ws.RecordOutput(SavedDeletions.RelPath, Producer, DfirInfo.ApplicationVersion, evidenceIds);
        }, SavedDeletions.RelPath);
        File.WriteAllText(Path.Combine(analysisDir, "parsing.json"), JsonSerializer.Serialize(r.Parsing, new JsonSerializerOptions { WriteIndented = true }));
        ws.RecordOutput("Analysis/parsing.json", Producer, DfirInfo.ApplicationVersion, evidenceIds);
        progress?.Report("Graf de probe");
        Optional(r, ws, GraphStep, "Legăturile dintre probe nu au fost construite", () =>
        {
            var graph = EvidenceGraph.Build(r.Timeline, r.Findings, stations.CaseStation);
            var (graphJson, graphSha) = graph.Snapshot(ws.Info.CaseId);
            File.WriteAllText(Path.Combine(analysisDir, "graph.json"), graphJson);
            ws.RecordOutput("Analysis/graph.json", "EvidenceGraph", "1.0", evidenceIds);
            ws.RecordTransformation("CASE", "EvidenceGraph", "1.0", "Analysis/graph.json", $"{graph.Entities.Count} entități, {graph.Relationships.Count} relații, SHA-256 {graphSha}");
            r.Graph = graph;   // last: a step that did not end leaves no result that its gap says was not made
        }, "Analysis/graph.json");
        // Detection: rules shipped with the application plus the case's own Rules folder (ioc / yara / sigma).
        progress?.Report("Detecție (IOC, Sigma, YARA)");
        // a package approved while the analysis runs removes the folder of the one this run was given: looked at before and after the reading
        var evidenceItems = ws.LoadEvidence();
        bool intelLost = false, detected = false;
        Optional(r, ws, "Detecția cu reguli (IOC, Sigma, YARA)", "Probele nu au fost verificate cu reguli de detecție: lipsa unei potriviri nu spune nimic", () =>
        {
            var intelRoot = ThreatIntel?.RulesRoot;
            bool intelThere = intelRoot is null || HasRuleFiles(intelRoot);
            var engine = DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules"), Path.Combine(ws.Root, "Rules"), ThreatIntel?.RulesRoot ?? "");
            if (ThreatIntel is { RulesRoot: null, Problem: { Length: > 0 } tiProblem } && !tiProblem.StartsWith("niciun pachet", StringComparison.Ordinal))
                r.Gaps.Add(new EvidenceGap("Pachetul de informații despre amenințări", EvidenceStatus.Failed, tiProblem,
                    "Regulile pachetului nu au fost folosite la această analiză", "Verificați pachetul în pagina Politici și reluați analiza", "Da"));
            intelLost = intelRoot is not null && !(intelThere && HasRuleFiles(intelRoot));
            if (intelLost)
            {
                ws.Audit("threat_intel.rules_missing", $"{ThreatIntel!.PackageId} v{ThreatIntel.Version}");
                r.Gaps.Add(new EvidenceGap("Pachetul de informații despre amenințări", EvidenceStatus.Failed,
                    $"regulile pachetului {ThreatIntel.PackageId} v{ThreatIntel.Version} lipseau de pe disc când trebuiau citite (de exemplu, un alt pachet a fost aprobat în timpul analizei)",
                    "Regulile de detecție ale pachetului nu au fost aplicate la această analiză (sau nu toate)", "Reluați analiza", "Da"));
            }
            else if (ThreatIntel?.RulesRoot is not null)
            {
                ws.Audit("threat_intel.used", $"{ThreatIntel.PackageId} v{ThreatIntel.Version}");
                if (ThreatIntel.Problem.Length > 0)   // used, but said: an expired package
                    r.Gaps.Add(new EvidenceGap("Pachetul de informații despre amenințări", EvidenceStatus.Partial, ThreatIntel.Problem,
                        "Regulile pachetului au fost folosite, dar pot fi depășite", "Un pachet nou de la publicator", "Da"));
            }
            engine.KnownHashSets = hashSetList;
            var scannable = new List<EvidenceItem>();
            foreach (var e in evidenceItems)
            {
                if (!ws.TryFullPath(e.StoredPath, out _)) continue; // already reported as a gap by the parsing loop (audit #17)
                if (e.SourceType != "file") { scannable.Add(e); continue; }
                var pre = EvidencePreflight.Check(e, ws.FullPath(e.StoredPath));
                if (pre.CanParse) scannable.Add(e);
                else r.Gaps.Add(new EvidenceGap(e.OriginalName, EvidenceStatus.Failed, $"{pre.Code}: {pre.Detail}", "Fișierul nu a fost scanat cu YARA", "Reachiziție", "Doar prin reachiziție"));
            }
            r.Detections.AddRange(engine.Run(r.Timeline, scannable, e => File.ReadAllBytes(ws.FullPath(e.StoredPath)), ct: ct));
            r.RulesUsed.AddRange(engine.Rules);
            detected = true;
            r.Gaps.AddRange(engine.LoadErrors);
            // tester T8-1: a log that may be in a file of the case that was not read is not „missing from the case”
            bool unreadFiles = UnreadEvidence.Sentence(r.Gaps).Length > 0;
            r.RulesNotCheckable = [.. engine.NotCheckable.Select(u => unreadFiles ? u with { Missing = u.Missing.Replace("(lipsește din caz)", "(nu este printre jurnalele citite)", StringComparison.Ordinal) } : u)];
            if (r.RulesNotCheckable.Count > 0)
                r.Gaps.Add(new EvidenceGap("Reguli de detecție fără ce verifica", EvidenceStatus.Partial,
                    $"{r.RulesNotCheckable.Count} din {RoText.Count(r.RulesUsed.Count, "regulă încărcată", "reguli încărcate")} nu {(r.RulesNotCheckable.Count == 1 ? "a" : "au")} avut ce verifica: {UncheckedRules.Describe(r.RulesNotCheckable)}",
                    "Lipsa unei potriviri de la aceste reguli nu spune nimic despre stație", "Jurnalele sau fișierele care lipsesc din caz sau nu au fost citite", "Numai dacă au fost păstrate"));
        });
        File.WriteAllText(Path.Combine(analysisDir, "detections.json"), JsonSerializer.Serialize(r.Detections, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(analysisDir, "rules.json"), JsonSerializer.Serialize(r.RulesUsed, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(analysisDir, "rules_not_checked.json"), JsonSerializer.Serialize(r.RulesNotCheckable, new JsonSerializerOptions { WriteIndented = true }));
        ws.RecordOutput("Analysis/rules_not_checked.json", "DetectionEngine", "1.0");
        File.WriteAllText(Path.Combine(analysisDir, "known_hashes.json"), JsonSerializer.Serialize(r.KnownHashMatches.Select(m => new { m.SetName, m.Category, m.Label, m.SetSourceFile, m.SetSourceSha256, m.EvidenceId, m.Path, m.Algorithm, m.Hash, m.Source }), new JsonSerializerOptions { WriteIndented = true }));
        ws.RecordOutput("Analysis/known_hashes.json", "HashSetMatcher", "1.0", evidenceIds);
        ws.RecordOutput("Analysis/detections.json", "DetectionEngine", "1.0", evidenceIds);
        ws.RecordOutput("Analysis/rules.json", "DetectionEngine", "1.0");
        ws.RecordTransformation("CASE", "DetectionEngine", "1.0", "Analysis/detections.json", $"{r.Detections.Count} potriviri, {r.RulesUsed.Count} reguli");
        // Master plan 6.7: every evidence file that is a Windows executable is read statically (never run) and its signature is checked on this
        // station (embedded or catalog, cache only, no network). Observations with their reasons, not verdicts.
        progress?.Report("Triaj executabile");
        foreach (var e in evidenceItems)
        {
            if (!ws.TryFullPath(e.StoredPath, out var full) || !File.Exists(full)) continue;
            try
            {
                using (var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (fs.Length < 64 || fs.ReadByte() != 'M' || fs.ReadByte() != 'Z') continue;
                var pe = LogAnalyzer.Dfir.Detection.PeTriage.Analyze(full);
                if (!pe.IsPe)
                {
                    // starts like an executable but cannot be read as one: malformed programs are the interesting ones, so it is said, not dropped
                    r.Gaps.Add(new EvidenceGap(e.OriginalName, EvidenceStatus.Partial, pe.Problem, "Fișierul începe ca un executabil Windows, dar nu a putut fi citit ca unul",
                        "Analiză manuală într-un mediu izolat", "Posibil"));
                    continue;
                }
                var sig = OperatingSystem.IsWindows() ? LogAnalyzer.Dfir.Windows.Native.Authenticode.Verify(full) : new LogAnalyzer.Dfir.Windows.Native.SignatureInfo(false, false, "none", "neverificat (nu este Windows)", "");
                r.PeTriage.Add(new LogAnalyzer.Dfir.Detection.PeTriageRow(e.EvidenceId, e.OriginalName, pe, sig.Kind, sig.Status, sig.Signer, sig.IsValid));
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                r.Gaps.Add(new EvidenceGap(e.OriginalName, EvidenceStatus.Failed, ErrorText.Of(ex), "Executabilul nu a putut fi citit pentru triaj", "Reachiziție", "Posibil"));
            }
        }
        // written also when empty, so a run with no executables never leaves an earlier run's list behind
        {
            LogAnalyzer.Dfir.Detection.PeTriageFile.Write(Path.Combine(analysisDir, "pe_triage.json"), r.PeTriage);
            ws.RecordOutput(LogAnalyzer.Dfir.Detection.PeTriageFile.RelPath, "PeTriage", "1", r.PeTriage.Select(p => p.EvidenceId));
        }
        // Master plan 6.10: identities by SID across DCs, servers and workstations, written always so a reopened case (whose timeline.csv has no
        // event fields) still has them.
        progress?.Report("Identități și sesiuni");
        Optional(r, ws, IdentityStep, "Identitățile și sesiunile nu au fost reconstruite", () =>
        {
            var identity = LogAnalyzer.Dfir.Identity.IdentityReconstruction.Build(r.Timeline);
            LogAnalyzer.Dfir.Identity.IdentityReport.Write(Path.Combine(analysisDir, "identity.json"), identity);
            ws.RecordOutput(LogAnalyzer.Dfir.Identity.IdentityReport.RelPath, "IdentityReconstruction", LogAnalyzer.Dfir.Identity.IdentityReconstruction.Version, evidenceIds);
            ws.RecordTransformation("CASE", "IdentityReconstruction", LogAnalyzer.Dfir.Identity.IdentityReconstruction.Version, LogAnalyzer.Dfir.Identity.IdentityReport.RelPath,
                $"{identity.Identities.Count} identități, {identity.Sessions.Count} sesiuni, {identity.DirectoryChanges.Count} modificări de director, {identity.DuplicatesDropped} duplicate eliminate");
            // the account's path (account → session → host → process → resource), by exact host + logon id and ProcessGuid only
            var paths = LogAnalyzer.Dfir.Identity.IdentityGraph.Build(identity, r.Timeline);
            LogAnalyzer.Dfir.Identity.IdentityGraphReport.Write(Path.Combine(analysisDir, "identity_graph.json"), paths);
            ws.RecordOutput(LogAnalyzer.Dfir.Identity.IdentityGraphReport.RelPath, "IdentityGraph", LogAnalyzer.Dfir.Identity.IdentityGraph.Version, evidenceIds);
            ws.RecordTransformation("CASE", "IdentityGraph", LogAnalyzer.Dfir.Identity.IdentityGraph.Version, LogAnalyzer.Dfir.Identity.IdentityGraphReport.RelPath,
                $"{paths.ProcessesLinked} procese și {paths.ResourcesLinked} resurse legate de sesiuni");
            (r.Identity, r.IdentityGraph) = (identity, paths);
        }, LogAnalyzer.Dfir.Identity.IdentityReport.RelPath, LogAnalyzer.Dfir.Identity.IdentityGraphReport.RelPath);
        Optional(r, ws, AntiForensicsStep, "Verificările de ascundere a urmelor nu au fost făcute", () =>
        {
            var checks = LogAnalyzer.Dfir.Analysis.AntiForensics.Evaluate(r.Timeline, r.Gaps, maintenance,
                found.Where(x => x.Severity >= Severity.High && x.RuleId != "LOG-TAMPER" && (x.FirstSeenUtc ?? x.LastSeenUtc) is not null).Select(x => (x.FirstSeenUtc ?? x.LastSeenUtc)!.Value).ToList(),
                r.Parsing.Count(p => p.Parser == "EvtxParser" && p.Status is EvidenceStatus.Success or EvidenceStatus.Partial or EvidenceStatus.Empty), LogAnalyzer.Dfir.Analysis.WindowsHistory.From(r.Timeline, ws.LoadEvidence()).Last).ToList();
            File.WriteAllText(Path.Combine(analysisDir, "anti_forensics.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
            ws.RecordOutput("Analysis/anti_forensics.json", "AntiForensics", "1.0", evidenceIds);
            ws.RecordTransformation("CASE", "AntiForensics", "1.0", "Analysis/anti_forensics.json",
                $"{checks.Count(c => c.Result == AntiForensicResult.Detected)} detectate, {checks.Count(c => c.Result == AntiForensicResult.Undetermined)} nedeterminate (verificări de ascundere a urmelor)");
            r.AntiForensics.AddRange(checks);
        }, "Analysis/anti_forensics.json");
        if (r.PolicyTimeline is { } policyTimeline)
        {
        File.WriteAllText(Path.Combine(analysisDir, "policy_timeline.json"), policyTimeline.ToJson());
        ws.RecordOutput("Analysis/policy_timeline.json", "PolicyTimeline", "1.0", evidenceIds);
        ws.RecordTransformation("CASE", "PolicyTimeline", "1.0", "Analysis/policy_timeline.json",
            $"{LogAnalyzer.Dfir.Language.RoText.Count(policyTimeline.Changes.Count, "modificare", "modificări")}, {policyTimeline.Applications.Count} aplicări, {policyTimeline.Gaps.Count} decalaje, {policyTimeline.TimeWindows.Count} ferestre de oră nesigură");
        }
        // written after the steps above, so that a refused rule, an unread program or a step that did not end is still listed when the case is reopened
        r.FindingsJson = Path.Combine(analysisDir, "findings.json");
        void WriteFindings()
        {
            File.WriteAllText(r.FindingsJson, SchemaVersions.WithVersion(new { r.Findings, r.Gaps, r.Collection, RejectedFindings = r.RejectedFindings.Select(x => new { x.Finding.FindingId, x.Finding.RuleId, x.Finding.Title, x.Reason }) }, SchemaVersions.Findings));
            ws.RecordOutput("Analysis/findings.json", Producer, DfirInfo.ApplicationVersion, evidenceIds);
        }
        WriteFindings();
        // WP4 verification layer (R9.7): after graph, detections and anti-forensics, before the Vault export. The verifier reads the case back from disk
        // (it is a separate module); dependencies.json is written first so it can confirm the finding -> evidence dependencies (rewritten with the proposals below).
        progress?.Report("Verificare");
        Optional(r, ws, VerificationStep, "Constatările nu au fost reverificate față de probe", () =>
        {
            ws.WriteDependencies(r.Findings, []);
            r.Verification = CaseVerifier.Verify(ws, ct: ct);
            var verdicts = r.Verification.ToContract();
            foreach (var f in r.Findings)
                if (verdicts.TryGetValue(f.FindingId, out var verdict)) f.Verification = verdict;   // in memory only: findings.json stays as it was written
        }, LogAnalyzer.Verification.VerificationReport.RelativePath);
        if (r.Verification is null) WriteFindings();   // no verdict rests on it, and the gap of the failed verification belongs in it
        // Memory Vault proposals (spec §24): written into the case only; submitting them is the operator's step, through the vault's gate.
        string[] vaultOutputs = ["Exports/vault_proposals.jsonl", "Exports/vault_refused.json", "Exports/export_manifest.json"];
        Optional(r, ws, "Propunerile pentru Vault", "Propunerile pentru memorie nu au fost scrise", () =>
        {
            var (proposals, refusedForVault) = LogAnalyzer.Dfir.Memory.VaultExport.FromCase(ws.Info.CaseId, ws.LoadEvidence(), r.Findings, r.AntiForensics, r.Gaps,
                $"LogAnalyzer {DfirInfo.ApplicationVersion} ({Environment.UserDomainName}\\{Environment.UserName})", r.Verification?.ToContract());
            var vaultFile = Path.Combine(ws.Root, "Exports", "vault_proposals.jsonl");
            // WP3b gate: a proposal that rests on evidence found MODIFIED or MISSING by the last re-check is refused, with the reason, not written for submission.
            var (releasedProposals, invalidatedProposals) = LogAnalyzer.Dfir.Memory.VaultExport.Release(ws, proposals);
            refusedForVault.AddRange(invalidatedProposals);
            LogAnalyzer.Dfir.Memory.VaultExport.Write(vaultFile, releasedProposals);
            File.WriteAllText(Path.Combine(ws.Root, "Exports", "vault_refused.json"), JsonSerializer.Serialize(refusedForVault, new JsonSerializerOptions { WriteIndented = true }));
            ws.RecordTransformation("CASE", "VaultExport", "1.0", "Exports/vault_proposals.jsonl", $"{releasedProposals.Count} propuneri, {refusedForVault.Count} refuzate");
            ws.WriteDependencies(r.Findings, proposals);   // Analysis/dependencies.json: finding and proposal id -> evidence ids
            ws.RecordOutput("Exports/vault_proposals.jsonl", "VaultExport", "1.0", evidenceIds);
            ws.RecordOutput("Exports/vault_refused.json", "VaultExport", "1.0", evidenceIds);
            ws.WriteManifest("Exports/export_manifest.json", ["Exports/vault_proposals.jsonl", "Exports/vault_refused.json", "Analysis/dependencies.json"], Producer, DfirInfo.ApplicationVersion);
        }, vaultOutputs);
        var (state, stateReason) = OperationStates.Summarize(r.Collection.Select(c => c.Status).ToList(), r.Parsing);
        (state, stateReason) = UnreadEvidence.Limit(state, stateReason, r.Gaps);
        (state, stateReason) = LimitBySteps(state, stateReason, r.StepsNotEnded);
        MarkEnded(r, ws, state, stateReason);
        progress?.Report("Fișa rulării analizei și ancora de custodie");
        // Master plan 6.16: the immutable run record (manifest, finding snapshot, diff with the previous run), BEFORE the anchor below so the anchor's
        // chain heads cover it (review 2026-11-08, P4). A failure of any kind is a gap, never a failed run (review P2: a duplicate rule id threw).
        try
        {
            static string Fingerprint(object? o) => o is null ? "nu" : "da " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o))))[..16];
            var settings = new Dictionary<string, string>
            {
                ["profil_colectare"] = profile.ToString(), ["colectare"] = collect ? "da" : "nu", ["fus_sistem"] = systemZone,
                ["profil_proceduri"] = Fingerprint(r.Procedure), ["registru_medii"] = Fingerprint(mediaRegister), ["registru_utilizatori"] = usersRegister is null ? "nu" : "da",
                ["seturi_amprente"] = hashSets is null ? "nu" : "da",
                ["pachet_ti"] = ThreatIntel?.RulesRoot is not null && detected && !intelLost ? $"{ThreatIntel.PackageId} v{ThreatIntel.Version}" : "nu",
            };
            var manifest = AnalysisRuns.Build(ws, startedUtc, r.Findings, r.Parsing, r.RulesUsed, r.Timeline.Count, state.ToSpec(), LogAnalyzer.Dfir.Analysis.FindingContract.Version, settings);
            (r.Run, r.RunDiff) = AnalysisRuns.Record(ws, manifest);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            try { ws.Audit("analysis.run_record_failed", $"{ex.GetType().Name}: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}"); }
            catch (Exception ex2) when (ex2 is not OutOfMemoryException) { /* the gap below still tells the operator */ }
            r.Gaps.Add(new EvidenceGap("Fișa rulării analizei", EvidenceStatus.Failed, ErrorText.Of(ex), "Rularea nu are manifest imuabil; nu poate fi comparată cu altele",
                "Reluarea analizei", "Da"));
        }
        var schemaManifest = SchemaManifest.ForRun();
        schemaManifest.Anchor = ws.Anchor();   // chain heads: a copy held outside the case makes truncation at the end detectable
        schemaManifest.Write(Path.Combine(analysisDir, SchemaVersions.ManifestFile));
        ws.RecordOutput("Analysis/" + SchemaVersions.ManifestFile, Producer, DfirInfo.ApplicationVersion);
        ws.Audit("investigation.end", $"{r.Timeline.Count} events, {r.Findings.Count} findings, {r.Gaps.Count(g => !g.IsNote)} gaps, state {state.ToSpec()}");
        r.LoadCustody(ws, CancellationToken.None);   // review round 2: never cancelled after investigation.end (a late cancel would rewrite a finished run as cancelled). Last: the tab shows every custody entry of this run (outputs, parsing), with or without collection
        return r;
    }
}

/// <summary>Findings from the live-state snapshot: what is running or set to start from user-writable locations, and unsigned.</summary>
public static class LiveStateAnalyzer
{
    /// <summary>Highest number among the "F-nnnn" ids already given; the next stage numbers from here. Correlation reserves ids ahead of
    /// building some findings, so the count of findings is not the next free number.</summary>
    public static int MaxFindingNo(IEnumerable<Finding> found) =>
        found.Select(x => x.FindingId.StartsWith("F-", StringComparison.Ordinal) && int.TryParse(x.FindingId.AsSpan(2), out var n) ? n : 0).DefaultIfEmpty(0).Max();

    public static IEnumerable<Finding> Analyze(EvidenceItem item, string path, int offset)
    {
        var snap = JsonSerializer.Deserialize<LiveStateCollector.Snapshot>(File.ReadAllText(path));
        if (snap is null) yield break;
        int n = offset;
        string Id() => $"F-{++n:D4}";
        var internet = snap.Connections.Where(c => c.State != "LISTEN" && IpClassifier.IsExternal(c.Remote.Address.ToString())).ToLookup(c => c.Pid);
        // planner #12 B2: one finding per executable (full path), not per process; the -NET variant wins for the exe, every PID stays as evidence (capped at MaxProcessRefs).
        // Order is the order of first appearance in the snapshot, so ids stay deterministic. A process without a path is its own group (keyed by pid).
        var groups = snap.Processes.Where(p => p.UserWritable && p.Signature.StartsWith("NESEMNAT", StringComparison.Ordinal))
            .GroupBy(p => p.Path.Length > 0 ? p.Path.Trim().ToLowerInvariant() : "pid:" + p.Pid.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal).ToList();
        foreach (var grp in groups)
        {
            var procs = grp.ToList();
            var p = procs[0];
            var conns = procs.SelectMany(x => internet[x.Pid]).Select(c => $"{c.Remote.Address}:{c.Remote.Port}").Distinct().ToList();
            int count = procs.Count;
            var shown = procs.Take(MaxProcessRefs).ToList();
            var more = count - shown.Count;
            var lines = shown.Select(x => $"PID {x.Pid}, părinte {x.Ppid}; linie de comandă: {x.CommandLine}");
            var limitations = new List<string>();
            if (more > 0) limitations.Add($"Sunt păstrate doar primele {MaxProcessRefs} referințe de probă; și încă {more} procese ale aceluiași program nu au referință proprie.");
            yield return new Finding
            {
                FindingId = Id(), RuleId = conns.Count > 0 ? "LIVE-UNSIGNED-USERPATH-NET" : "LIVE-UNSIGNED-USERPATH",
                Title = $"Proces nesemnat dintr-o locație în care utilizatorii pot scrie{(conns.Count > 0 ? ", cu conexiuni în Internet" : "")}: {p.Name}" + (count > 1 ? $" ({count} procese)" : ""),
                Severity = conns.Count > 0 ? Severity.High : Severity.Medium, Category = "Execution", Classification = Classification.Direct,
                Confidence = conns.Count > 0 ? Confidence.High : Confidence.Medium, Process = p.Name, Pid = count == 1 ? p.Pid : null, File = p.Path,
                Ip = string.Join(", ", conns.Take(10)), FirstSeenUtc = snap.TakenUtc,
                Description = (count > 1 ? $"{count} procese ale aceluiași program ({p.Path}). " : "") + string.Join(" | ", lines) + (more > 0 ? $" | și încă {more} procese" : "")
                              + (conns.Count > 0 ? $"; conexiuni: {string.Join(", ", conns.Take(10))}" : ""),
                ClassificationReason = "Observat în fotografia stării live (semnătură verificată, tabela TCP).",
                SupportingEvidence = [.. shown.Select(x => LiveRef(item, $"Processes[pid={x.Pid}]", "Stare live: procese", ("Name", x.Name), ("Pid", x.Pid.ToString(CultureInfo.InvariantCulture)), ("Path", x.Path), ("CommandLine", x.CommandLine), ("Signature", x.Signature)))],
                Limitations = limitations,
                AlternativeExplanations = ["Aplicație legitimă instalată per utilizator, fără semnătură."],
                // a program that is talking to the internet now is stopped at once; the other one waits for what must be kept (P3-10)
                RecommendedNextSteps = [conns.Count > 0 ? "Opriți programul din Windows (Manager de activități) sau izolați-l cu antivirusul stației, apoi scanați-l complet."
                    : LogAnalyzer.Dfir.Analysis.ConfigurationSteps.Gate + "opriți programul din Windows (Manager de activități) sau izolați-l cu antivirusul stației, apoi scanați-l complet."],
            };
        }
        foreach (var s in snap.Services.Where(s => s.UserWritable))
            yield return new Finding
            {
                FindingId = Id(), RuleId = "LIVE-SERVICE-USERPATH", Title = $"Serviciu configurat dintr-o locație în care utilizatorii pot scrie: {s.Name}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "T1543.003",
                File = s.Path, User = s.Account, FirstSeenUtc = snap.TakenUtc,
                Description = $"{s.DisplayName}: {s.Path} ({s.StartMode}, {s.State}, cont {s.Account}).",
                ClassificationReason = "Configurația curentă a serviciilor.",
                SupportingEvidence = [LiveRef(item, $"Services[{s.Name}]", "Stare live: servicii", ("ServiceName", s.Name), ("Path", s.Path), ("StartMode", s.StartMode), ("State", s.State), ("Account", s.Account))],
                ContradictingEvidence = s.StartMode.Equals("Disabled", StringComparison.OrdinalIgnoreCase) ? ["Serviciul este dezactivat (StartMode=Disabled): nu pornește singur."] : [],
            };
        foreach (var t in snap.Tasks.Where(t => t.UserWritable))
        {
            // lab 2026-11-10: Windows itself installs OneDrive per user and creates this task on every profile; at High it was a false alarm on every station
            bool oneDrive = IsDefaultOneDrivePath(t.Command);
            yield return new Finding
            {
                FindingId = Id(), RuleId = "LIVE-TASK-USERPATH", Title = $"Activitate planificată care rulează dintr-o locație în care utilizatorii pot scrie: {Path.GetFileName(t.Path)}",
                Severity = oneDrive ? Severity.Low : Severity.High, Category = "Persistence", Classification = oneDrive ? Classification.Candidate : Classification.Direct,
                Confidence = oneDrive ? Confidence.Low : Confidence.High, MitreTechniqueId = "T1053.005",
                File = t.Command, FirstSeenUtc = snap.TakenUtc, Description = $"{t.Path}: {t.Command}" + (oneDrive ? " " + DefaultOneDriveNote : ""),
                ClassificationReason = oneDrive ? "Definiția curentă a activității planificate; calea este cea implicită a OneDrive." : "Definiția curentă a activității planificate.",
                SupportingEvidence = [LiveRef(item, $"Tasks[{t.Path}]", "Stare live: activități planificate", ("TaskName", t.Path), ("Command", t.Command))],
                AlternativeExplanations = oneDrive ? ["Componenta OneDrive instalată de Windows pentru fiecare utilizator (comportament implicit)."] : [],
                RecommendedNextSteps = oneDrive ? ["Verificați semnătura digitală Microsoft a fișierului (Proprietăți → Semnături digitale)."] : [],
            };
        }
        foreach (var a in snap.Autoruns.Where(a => a.UserWritable))
        {
            bool oneDrive = IsDefaultOneDrivePath(a.Value);
            yield return new Finding
            {
                FindingId = Id(), RuleId = "LIVE-AUTORUN-USERPATH", Title = $"Pornire automată dintr-o locație în care utilizatorii pot scrie: {a.Name}",
                Severity = oneDrive ? Severity.Low : Severity.Medium, Category = "Persistence", Classification = oneDrive ? Classification.Candidate : Classification.Direct,
                Confidence = oneDrive ? Confidence.Low : Confidence.Medium, MitreTechniqueId = "T1547.001",
                File = a.Value, FirstSeenUtc = snap.TakenUtc, Description = $"{a.Location}\\{a.Name} = {a.Value}" + (oneDrive ? " " + DefaultOneDriveNote : ""),
                ClassificationReason = oneDrive ? "Cheile Run curente; calea este cea implicită a OneDrive." : "Cheile Run curente.",
                SupportingEvidence = [LiveRef(item, $"Autoruns[{a.Name}]", "Stare live: pornire automată", ("Location", a.Location), ("Name", a.Name), ("Value", a.Value))],
                AlternativeExplanations = oneDrive ? ["Componenta OneDrive instalată de Windows pentru fiecare utilizator (comportament implicit)."]
                    : ["Multe aplicații per utilizator (actualizatoare, sincronizare) pornesc legitim din AppData."],
                RecommendedNextSteps = oneDrive ? ["Verificați semnătura digitală Microsoft a fișierului (Proprietăți → Semnături digitale)."] : [],
            };
        }
        // planner #11 A8: permanent WMI subscriptions and Startup folders
        foreach (var w in (snap.WmiSubscriptions ?? []).Where(w => w.ConsumerClass is "CommandLineEventConsumer" or "ActiveScriptEventConsumer"))
            yield return new Finding
            {
                FindingId = Id(), RuleId = "LIVE-WMI-SUBSCRIPTION",
                Title = $"Abonament WMI permanent care rulează o comandă sau un script: {w.Consumer}",
                Severity = Severity.High, Category = "Persistence", Classification = Classification.Direct, Confidence = Confidence.High, MitreTechniqueId = "T1546.003",
                FirstSeenUtc = snap.TakenUtc,
                Description = $"Filtrul „{w.Filter}” (interogare: {w.FilterQuery}) este legat de consumatorul {w.ConsumerClass} „{w.Consumer}”, care rulează: {(w.Command.Length > 0 ? w.Command : "(conținut necitit)")}.",
                ClassificationReason = "Starea curentă a spațiului de nume root\\subscription (legătură activă filtru-consumator).",
                SupportingEvidence = [LiveRef(item, $"WmiSubscriptions[{w.Filter}->{w.Consumer}]", "Stare live: abonamente WMI",
                    ("Filter", w.Filter), ("FilterQuery", w.FilterQuery), ("Consumer", w.Consumer), ("ConsumerClass", w.ConsumerClass), ("Command", w.Command))],
                AlternativeExplanations = ["Unii producători de calculatoare și de produse de administrare folosesc abonamente WMI legitime; comparați comanda cu produsele instalate."],
                RecommendedNextSteps = ["Verificați comanda cu Get-CimInstance (pașii din secțiunea „Cum se verifică”) și identificați programul care a creat abonamentul."],
            };
        foreach (var st in snap.Startup ?? [])
        {
            if (LogAnalyzer.Dfir.Windows.Acquisition.StartupRules.Classify(st) is not { } c) continue;
            yield return new Finding
            {
                FindingId = Id(), RuleId = st.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? "LIVE-STARTUP-LNK" : "LIVE-STARTUP-FILE",
                Title = $"Intrare în folderul Startup ({st.Scope}): {st.Name}",
                Severity = c.Severity, Category = "Persistence", Classification = Classification.Direct, Confidence = c.Severity >= Severity.High ? Confidence.High : Confidence.Medium,
                MitreTechniqueId = "T1547.001", File = st.Path, FirstSeenUtc = snap.TakenUtc,
                Description = $"{st.Path}: {c.Reason}" + (st.Target.Length > 0 ? $"; țintă: {st.Target} {st.Arguments}".TrimEnd() : "") + $"; {st.Size} octeți, SHA-256 {st.Sha256}, modificat {st.ModifiedUtc}.",
                ClassificationReason = "Conținutul curent al folderului Startup (fișierul se execută la autentificarea utilizatorului).",
                SupportingEvidence = [LiveRef(item, $"Startup[{st.Path}]", "Stare live: foldere Startup",
                    ("Path", st.Path), ("Target", st.Target), ("Arguments", st.Arguments), ("Sha256", st.Sha256), ("Size", st.Size.ToString(CultureInfo.InvariantCulture)), ("Modified", st.ModifiedUtc), ("Signature", st.Signature))],
                AlternativeExplanations = ["Unele aplicații instalate de utilizator își pun scurtături în Startup pentru a porni cu sistemul."],
                RecommendedNextSteps = ["Verificați fișierul și ținta scurtăturii (pașii din „Cum se verifică”) și semnătura digitală a programului."],
            };
        }
    }

    /// <summary>Most process references kept on one grouped finding; the rest are counted in the description and the limitations.</summary>
    public const int MaxProcessRefs = 10;

    internal const string DefaultOneDriveNote = LogAnalyzer.Dfir.Analysis.KnownDefaults.OneDriveNote;

    /// <summary>Planner #11 A1: a live-snapshot reference quotes the properties the finding rests on; the time is the moment of collection.</summary>
    private static EvidenceRef LiveRef(EvidenceItem item, string locator, string channel, params (string Key, string Value)[] props) =>
        new(item.EvidenceId, locator, "instantaneu al stării live", "",
            EvidenceQuote.Truncate(string.Join("; ", props.Where(x => !string.IsNullOrWhiteSpace(x.Value)).Select(x => $"{x.Key}={System.Text.RegularExpressions.Regex.Replace(x.Value, @"[\r\n\t]+", " ")}")), EvidenceQuote.MaxQuoteLength),
            EvidenceQuote.SnapshotTime, channel);

    /// <summary>See <see cref="LogAnalyzer.Dfir.Analysis.KnownDefaults.IsDefaultOneDrivePath"/> (shared with the registry Run rule).</summary>
    internal static bool IsDefaultOneDrivePath(string? command) => LogAnalyzer.Dfir.Analysis.KnownDefaults.IsDefaultOneDrivePath(command);
}
