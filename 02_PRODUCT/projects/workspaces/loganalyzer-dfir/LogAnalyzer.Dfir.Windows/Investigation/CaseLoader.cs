using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Home;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Parsers;
using LogAnalyzer.Verification;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>An existing case, rebuilt from the files the pipeline wrote (R9.1).</summary>
public sealed class LoadedCase
{
    public required CaseWorkspace Workspace { get; init; }
    public required InvestigationResult Result { get; init; }
    public CaseLifecycle Lifecycle { get; init; }
    /// <summary>True when the case may not be changed: sealed, archived, invalidated or the integrity re-check failed. The workspace itself refuses writes.</summary>
    public bool ReadOnly { get; init; }
    public IReadOnlyList<string> ReadOnlyReasons { get; init; } = [];
    /// <summary>What could not be restored, in words (e.g. files absent, gaps not stored). Never empty when something was lost.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>Verdict of the re-check run on open (null only when the open was asked to skip it).</summary>
    public RecheckResult? Recheck => Workspace.LastRecheck;
    public required CoverageMatrix Coverage { get; init; }
    public required HomeSummary Home { get; init; }
}

/// <summary>Outcome of opening a case folder: either a <see cref="LoadedCase"/> or the reason it was refused.</summary>
public sealed record CaseLoadResult(LoadedCase? Case, string? RefusedReason)
{
    public bool Opened => Case is not null;
}

/// <summary>
/// WP5 / R9.1: opens an existing case folder. It reads back findings, gaps, collection rows, parse results, timeline, scope and verification from
/// the files the pipeline wrote, runs the integrity re-check (WP3b), audits the open as the signed-in account and decides whether the case is
/// shown read-only. Nothing is repaired or rewritten; a file of an unknown version refuses the whole open with the reason.
/// </summary>
public static class CaseLoader
{
    public static Task<CaseLoadResult> OpenAsync(string root, RecentCases? recent = null, CancellationToken ct = default) =>
        Task.Run(() => Open(root, recent, ct), ct);

    public static CaseLoadResult Open(string root, RecentCases? recent = null, CancellationToken ct = default, bool recheck = true)
    {
        string full;
        try { full = Path.GetFullPath(root); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return Refuse("calea cazului nu este validă: " + ErrorText.Of(ex)); }
        if (!Directory.Exists(full)) return Refuse($"folderul cazului nu există: {full}");
        var caseJson = Path.Combine(full, "case.json");
        if (!File.Exists(caseJson)) return Refuse("folderul nu conține case.json: nu este un caz LogAnalyzer");
        // before the first file of the case is read, case.json too: a prepared folder may lead through a link to a file, or to a computer, that is not of the case
        try { CaseWorkspace.RefuseLinks(full, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Refuse("cazul nu poate fi deschis: " + Why(ex)); }

        // Everything that can refuse is read BEFORE the workspace is opened, so a refused folder is not written to (no audit entry in a folder that is not ours).
        var notes = new List<string>();
        CaseInfo info;
        FindingsFile? ff = null;
        List<TimelineEvent> timeline = [];
        List<ParseResult> parsing = [];
        List<CollectionRow> collection = [];
        VerificationReport? verification = null;
        RunState? run = null;
        LogAnalyzer.Dfir.Analysis.UserActivityContext? activity = null;
        bool activityRestored = false;
        string? activityProblem = null;
        var analysis = Path.Combine(full, "Analysis");
        RegisteredAnalysisFiles files = null!;
        // every file of the analysis that a case can do without is read only as the analysis wrote it; an open that was asked to skip the re-check does not ask the custody either
        bool Ours(string name) => !recheck || files.IsOurs(name);
        try
        {
            info = Json.Read<CaseInfo>(caseJson);
            if (SchemaVersions.Major(info.SchemaVersion) is < 1 or > 1)
                return Refuse($"case.json: versiunea de caz '{info.SchemaVersion}' nu este cunoscută (această aplicație citește 1.x); cazul nu a fost deschis.");

            files = RegisteredAnalysisFiles.Of(full);
            var runPath = Path.Combine(analysis, "run_state.json");
            if (File.Exists(runPath) && Ours("run_state.json")) run = JsonSerializer.Deserialize<RunState>(File.ReadAllText(runPath));

            var manifest = SchemaManifest.Read(analysis);
            var findingsPath = Path.Combine(analysis, "findings.json");
            if (File.Exists(findingsPath))
            {
                ff = FindingsFile.Read(findingsPath);
                if (SchemaVersions.Major(ff.SchemaVersion) < 2) notes.Add($"findings.json este în formatul vechi {ff.SchemaVersion}: câmpurile contractului de constatare lipsesc și au valori implicite (NOT_ASSESSED).");
                if (ff.Collection is { ValueKind: JsonValueKind.Array } c) collection = JsonSerializer.Deserialize<List<CollectionRow>>(c.GetRawText()) ?? [];
            }
            else notes.Add(run is null || CameToEnd(run.State)
                ? "Analysis/findings.json lipsește: analiza nu a fost rulată pentru acest caz sau fișierul a fost șters; nu există constatări de arătat."
                : "Analysis/findings.json lipsește: ultima analiză nu a ajuns la constatări; nu există constatări de arătat.");

            var timelinePath = Path.Combine(analysis, "timeline.csv");
            if (File.Exists(timelinePath))
            {
                SchemaVersions.Accept(manifest.VersionOf("timeline.csv"), "timeline.csv");
                timeline = TimelineCsv.Read(timelinePath);
                // optional file: a malformed, oversized or unreadable one makes only the user-activity view unevaluable, it never refuses the case
                try
                {
                    if (Ours("user_activity.json")) activity = LogAnalyzer.Dfir.Analysis.UserActivityContext.Read(Path.Combine(analysis, "user_activity.json"));
                    else activityProblem = LogAnalyzer.Dfir.Analysis.UserActivityContext.UnevaluableBecause("user_activity.json nu este cel scris de analiza acestui caz și nu a fost citit.");
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    activityProblem = LogAnalyzer.Dfir.Analysis.UserActivityContext.UnevaluableBecause($"user_activity.json nu a putut fi citit ({Why(ex)})");
                }
                activityRestored = activity is not null && activity.TryRestoreFields(timeline);
                notes.Add("Cronologia este citită din fișierul cazului (Analysis/timeline.csv), care păstrează numai coloanele ei; celelalte amănunte ale fiecărei înregistrări rămân în probe.");
            }
            else if (ff is not null) notes.Add("Analysis/timeline.csv lipsește: cronologia nu poate fi arătată.");

            var parsingPath = Path.Combine(analysis, "parsing.json");
            if (File.Exists(parsingPath)) parsing = JsonSerializer.Deserialize<List<ParseResult>>(File.ReadAllText(parsingPath)) ?? [];
            else if (ff is not null) notes.Add("Analysis/parsing.json lipsește: starea parserelor nu este cunoscută.");

            if (Ours(VerificationReport.FileName)) verification = VerificationReport.Read(Path.Combine(analysis, VerificationReport.FileName));
            if (verification is null && ff is not null)
                notes.Add(Ours(VerificationReport.FileName) ? "Analysis/verification.json lipsește: verificarea automată este nedeterminată pentru acest caz."
                    : "Verificarea automată este nedeterminată pentru acest caz: fișierul ei nu este cel scris de analiză.");
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or FormatException)
        {
            return Refuse("cazul nu poate fi citit: " + Why(ex));
        }

        // a verification that did not end at the last run left no verdict of its own
        if (ff is not null && ff.Gaps.Any(g => g.Artifact == InvestigationPipeline.VerificationStep && g.Status == EvidenceStatus.Failed)) verification = null;

        // Open: audited as the signed-in account (OperatorIdentity), then re-checked.
        CaseWorkspace ws;
        try { ws = CaseWorkspace.Open(full, recheck: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return Refuse("cazul nu poate fi deschis: " + Why(ex)); }
        var rechecked = recheck ? ws.Recheck(ct) : null;

        var (lifecycle, reasons, canReopen) = Classify(ws);
        if (reasons.Count > 0)
        {
            ws.MarkReadOnly(string.Join("; ", reasons), closedOnly: canReopen);
            ws.Audit("case.opened_readonly", $"{CaseLifecycleNames.Spec(lifecycle)}: {string.Join("; ", reasons)}");
        }

        var result = new InvestigationResult { Case = ws };
        if (ff is not null)
        {
            result.Findings.AddRange(ff.Findings.Select(LogAnalyzer.Dfir.Privacy.SecretMask.Of));   // a case of an older version has the passwords in its file
            result.Gaps.AddRange(ff.Gaps);
            result.FindingsJson = Path.Combine(analysis, "findings.json");
            if (Ours("pe_triage.json"))
            try { result.PeTriage.AddRange(LogAnalyzer.Dfir.Detection.PeTriageFile.Read(Path.Combine(analysis, "pe_triage.json"))); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { notes.Add("Analysis/pe_triage.json nu a putut fi citit: " + Why(ex)); }
            // each is asked, so each one that is not read is named
            bool blindOurs = Ours("rules_not_checked.json");
            if (Ours("detections.json") & Ours("rules.json")) RestoreDetections(analysis, result, notes, blindOurs);
            else notes.Add(result.DetectionsNotKept = "Detecțiile din acest caz nu au fost citite, fișierele lor nu sunt cele scrise de analiză: nu se știe dacă au existat potriviri.");
            // a step that did not end at the last run: a file under its name is not its result
            bool Ended(string step) => !ff.Gaps.Any(g => g.Artifact == step && g.Status == EvidenceStatus.Failed);
            if (Ended(InvestigationPipeline.AntiForensicsStep))
            {
                if (Ours("anti_forensics.json")) RestoreAntiForensics(analysis, result, notes);
                else notes.Add(result.AntiForensicsNotKept = "Verificările de ascundere a urmelor din acest caz nu au fost citite, fișierul lor nu este cel scris de analiză: nu se știe ce au găsit.");
            }
            else notes.Add(result.AntiForensicsNotKept = "Verificările de ascundere a urmelor nu s-au încheiat la ultima analiză: nu se știe ce ar fi găsit. Rulați din nou analiza.");
            if (Ended(InvestigationPipeline.PolicyStep))
            {
                if (Ours("policy_timeline.json")) RestorePolicyTimeline(analysis, result, notes);
                else notes.Add(result.PolicyTimelineNotKept = "Cronologia politicilor din acest caz nu a fost citită, fișierul ei nu este cel scris de analiză: nu se știe ce a arătat la analiză.");
            }
            else notes.Add(result.PolicyTimelineNotKept = "Cronologia politicilor nu s-a încheiat la ultima analiză: nu se știe ce ar fi arătat. Rulați din nou analiza.");
            if (Ended(InvestigationPipeline.GraphStep) && Ours("graph.json"))
            try
            {
                result.Graph = LogAnalyzer.Dfir.Graph.SavedGraph.Read(Path.Combine(analysis, "graph.json"));
                if (result.Graph is null) notes.Add("Analysis/graph.json lipsește: legăturile dintre probe nu pot fi arătate.");
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                notes.Add($"Analysis/graph.json nu a putut fi citit, legăturile dintre probe nu pot fi arătate: {Why(ex)}");
            }
            if (Ended(InvestigationPipeline.IdentityStep))
            {
            if (Ours("identity.json"))
            try { result.Identity = LogAnalyzer.Dfir.Identity.IdentityReport.Read(Path.Combine(analysis, "identity.json")); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { notes.Add("Analysis/identity.json nu a putut fi citit: " + Why(ex)); }
            if (Ours("identity_graph.json"))
            try { result.IdentityGraph = LogAnalyzer.Dfir.Identity.IdentityGraphReport.Read(Path.Combine(analysis, "identity_graph.json")); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { notes.Add("Analysis/identity_graph.json nu a putut fi citit: " + Why(ex)); }
            }
        }
        result.Collection.AddRange(collection);
        if (rechecked is not null)
        {
            var (known, registeredMap) = AcquisitionRunVerifier.MapsFrom(ws, rechecked);   // the re-check already hashed everything: no second pass
            result.LoadAcquisitionRuns(ws, ct, known, registeredMap);
        }
        else result.LoadAcquisitionRuns(ws, ct);
        result.LoadCustody(ws, ct);
        result.Parsing.AddRange(parsing);
        result.Timeline.AddRange(timeline);
        if (activityRestored)
        {
            result.ActivityFolders = activity!.ClassifiedFolders;
            result.FactsRemovableLetters.AddRange(activity.RemovableLetters);
        }
        else
        {
            var why = activityProblem ?? (activity is not null ? LogAnalyzer.Dfir.Analysis.UserActivityContext.MismatchText : LogAnalyzer.Dfir.Analysis.UserActivityContext.UnevaluableText);
            result.ActivityUnevaluable = why;
            if (timeline.Any(e => LogAnalyzer.Dfir.Analysis.UserActivityAnalysis.IsSource(e.Source)))
                notes.Add("Activitatea utilizatorului: " + why);
        }
        if (ff is not null && !ff.Gaps.Any(g => g.Artifact == InvestigationPipeline.DeletionsStep && g.Status == EvidenceStatus.Failed))
        {
            if (Ours("deletions.json")) RestoreDeletedFiles(analysis, result, notes);
            else notes.Add(DeletionsAgain + ".");
        }
        if (File.Exists(Path.Combine(analysis, "timeline.csv"))) result.TimelineCsv = Path.Combine(analysis, "timeline.csv");
        result.Verification = verification;
        if (verification is not null) JoinVerdicts(result.Findings, ff?.Findings ?? [], verification, notes);
        (result.State, result.StateReason) = StateOf(run, ff is not null, Ours("run_state.json"));
        if (ff is not null && run is null && Ours("run_state.json")) notes.Add("Analysis/run_state.json lipsește: starea analizei este nedeterminată.");
        // an analysis that did not end leaves the findings of the one before it: they are said to be of that one
        if (ff is not null && run is not null && !CameToEnd(run.State) && files.FindingsAreOlder(run.State == OperationState.Running))
        {
            result.StateReason = $"{result.StateReason} {OlderFindings}";
            notes.Add($"Ultima analiză nu a ajuns la constatări. {OlderFindings}");
        }

        notes.AddRange(files.Notes());
        // a case cannot be shown without these three: they are read, and it is said when nothing shows that the analysis wrote them
        if (recheck && new[] { "findings.json", "timeline.csv", "parsing.json" }.Where(files.IsUnknown).ToList() is { Count: > 0 } unknown)
            notes.Add($"{string.Join(", ", unknown.Select(n => "Analysis/" + n))}: custodia nu arată că {(unknown.Count == 1 ? "este scris" : "sunt scrise")} de analiza acestui caz.");
        var loaded = Describe(result, ws, lifecycle, reasons, notes);
        recent?.Record(ws.Root, ws.Info.Name, lifecycle);
        return new CaseLoadResult(loaded, null);
    }

    /// <summary>
    /// Gives each finding the verdict that was made for it. The findings are numbered again at every analysis, so the number alone does not say it: the rule and the title must be the same too. When the
    /// last analysis stopped before its verification, the case still holds the verdicts of the one before; those of other findings are left out, also of the counts on page 1 and on the first screen.
    /// </summary>
    /// <param name="saved">The findings as the file has them, in the same order: the title that is shown can have a password hidden in it.</param>
    private static void JoinVerdicts(List<Finding> findings, List<Finding> saved, VerificationReport verification, List<string> notes)
    {
        var verdicts = verification.ToContract();
        var made = verification.Findings.GroupBy(v => v.FindingId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var own = new List<FindingVerdict>();
        foreach (var (f, title) in findings.Zip(saved, (f, s) => (f, s.Title)))
            if (made.TryGetValue(f.FindingId, out var v) && v.RuleId == f.RuleId && v.Title == title) { f.Verification = verdicts[f.FindingId]; own.Add(v); }
            else f.Verification = FindingVerification.NotAssessed("Constatarea este neverificată: verificarea automată păstrată în caz este a altei analize și nu a fost făcută pentru ea. Rulați din nou analiza.");
        if (own.Count == findings.Count && own.Count == verification.Findings.Count) return;
        verification.Findings = own;
        verification.Counts = VerificationReport.CountVerdicts(findings.Select(f => f.Verification.State));
        if (own.Count < findings.Count)
            notes.Add($"Verificarea automată păstrată în caz este a altei analize: {RoText.CountFem(findings.Count - own.Count, "constatare", "constatări")} din {RoText.Number(findings.Count)} "
                + $"{(findings.Count - own.Count == 1 ? "nu are verdictul ei și este arătată ca neverificată" : "nu au verdictul lor și sunt arătate ca neverificate")}. Rulați din nou analiza.");
    }

    private const string OlderFindings = "Constatările arătate sunt ale analizei dinainte.";

    private static bool CameToEnd(OperationState s) => s is OperationState.Completed or OperationState.Partial;

    /// <summary>
    /// The state the last analysis recorded. One that only began (<see cref="InvestigationPipeline.MarkStarted"/>) is not under way in a case opened from its folder: nothing wrote its end, so it is
    /// said as one that failed. Without findings.json no analysis can be said to have ended.
    /// </summary>
    private static (OperationState State, string Reason) StateOf(RunState? run, bool findings, bool ours)
    {
        if (run is null)
            return (OperationState.NotStarted, !ours ? "Starea analizei este necunoscută: run_state.json nu este cel scris de analiza acestui caz și nu a fost citit."
                : findings ? "run_state.json lipsește: starea analizei este necunoscută." : "Analiza nu a fost rulată pentru acest caz.");
        if (!findings && CameToEnd(run.State)) return (OperationState.Failed, "Constatările ultimei analize nu mai sunt în caz (Analysis/findings.json lipsește): rulați din nou analiza.");
        return (run.State == OperationState.Running ? OperationState.Failed : run.State, run.Reason ?? "");
    }

    /// <summary>The cause in the reader's language: the JSON reader's own message is English and names positions no operator can use.</summary>
    private static string Why(Exception ex) => ex is JsonException ? "fișierul nu are formatul așteptat (deteriorat sau modificat)" : ErrorText.Of(ex);

    private const long MaxDetectionFileBytes = 256L * 1024 * 1024;

    /// <summary>A list the analysis saved in the case, with every entry complete; anything else is an exception that names the cause.</summary>
    private static List<T> ReadSaved<T>(string path, Func<T, bool> complete)
    {
        if (new FileInfo(path).Length > MaxDetectionFileBytes) throw new InvalidDataException("fișierul este prea mare");
        var list = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path)) ?? throw new InvalidDataException("fișierul nu conține o listă");
        return list.All(x => x is not null && complete(x)) ? list : throw new InvalidDataException("o intrare este incompletă");
    }

    /// <summary>anti_forensics.json: the report made after reopening has the same section as the one made after the analysis. A missing or malformed file is
    /// a sentence on page 1 and in the section, never an empty list that reads as "nothing found".</summary>
    private static void RestoreAntiForensics(string analysis, InvestigationResult result, List<string> notes)
    {
        var path = Path.Combine(analysis, "anti_forensics.json");
        if (!File.Exists(path))
        {
            result.AntiForensicsNotKept = "Verificările de ascundere a urmelor nu au fost păstrate în acest caz (anti_forensics.json lipsește): nu se știe ce au găsit.";
            notes.Add(result.AntiForensicsNotKept);
            return;
        }
        try
        {
            result.AntiForensics.AddRange(ReadSaved<AntiForensicCheck>(path, a => a is { Id.Length: > 0, Technique.Length: > 0, Attack: not null, Reason: not null, Evidence: not null, Detail: not null, Plain: not null }
                && Enum.IsDefined(a.Result) && a.Evidence.All(e => e is { EvidenceId: not null, Locator: not null })));
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            result.AntiForensicsNotKept = "Verificările de ascundere a urmelor păstrate în acest caz nu au putut fi citite: nu se știe ce au găsit.";
            notes.Add($"{result.AntiForensicsNotKept} ({Why(ex)})");
        }
    }

    private const string DeletionsAgain = "Răspunsul la „Ce s-a șters și de cine?” este refăcut din cronologie, care nu păstrează toate conturile și comenzile";

    /// <summary>deletions.json: with it, the reopened case still says which account deleted what. Without it the answer is read from the timeline, which says itself what it no longer keeps.</summary>
    private static void RestoreDeletedFiles(string analysis, InvestigationResult result, List<string> notes)
    {
        const string again = DeletionsAgain;
        try
        {
            if (SavedDeletions.ReadFile(Path.Combine(analysis, Path.GetFileName(SavedDeletions.RelPath))) is not { } kept) return;
            result.DeletedFiles = kept.Over(result.Timeline);
            if (result.DeletedFiles is null) notes.Add($"{again}: cel păstrat în caz (Analysis/deletions.json) nu corespunde cu timeline.csv.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            notes.Add($"{again}: cel păstrat în caz (Analysis/deletions.json) nu a putut fi citit ({Why(ex)}).");
        }
    }

    internal sealed class SavedPolicyTimeline
    {
        public string? ExpectedNote { get; set; }
        public List<PolicyChange>? Changes { get; set; }
        public List<PolicyApplication>? Applications { get; set; }
        public int ApplicationsTotal { get; set; } = -1;
        public List<PolicyChain>? Chains { get; set; }
        public List<SettingLevels>? Levels { get; set; }
        public List<ControlGap>? Gaps { get; set; }
        public List<ManipulatedWindow>? TimeWindows { get; set; }
        public List<ClockJump>? ClockJumps { get; set; }
        public List<ZoneChange>? ZoneChanges { get; set; }
        public List<RecordOrderInversion>? RecordOrderInversions { get; set; }
        public List<string>? Limitations { get; set; }
    }

    private static readonly JsonSerializerOptions PolicyJson = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <summary>policy_timeline.json: the report made after reopening has the same section as the one made after the analysis. A missing, damaged or cut file is
    /// a sentence, never an empty timeline that reads as "no policy change".</summary>
    private static void RestorePolicyTimeline(string analysis, InvestigationResult result, List<string> notes)
    {
        var path = Path.Combine(analysis, "policy_timeline.json");
        void NotKept(string why, string detail = "")
        {
            result.PolicyTimelineNotKept = why;
            notes.Add(detail.Length > 0 ? $"{why} ({detail})" : why);
        }
        if (!File.Exists(path))
        {
            NotKept("Cronologia politicilor nu a fost păstrată în acest caz (Analysis/policy_timeline.json lipsește): nu se știe ce a arătat la analiză.");
            return;
        }
        try
        {
            if (new FileInfo(path).Length > MaxDetectionFileBytes) throw new InvalidDataException("fișierul este prea mare");
            var text = File.ReadAllText(path);
            SchemaVersions.ReadVersion(path);
            var t = JsonSerializer.Deserialize<SavedPolicyTimeline>(text, PolicyJson);
            if (t is null || !Complete(t)) throw new InvalidDataException("conținutul este incomplet");
            if (t.ApplicationsTotal > t.Applications!.Count)
            {
                NotKept($"Cronologia politicilor nu este reîncărcată din caz: fișierul păstrează numai {t.Applications.Count} din {t.ApplicationsTotal} înregistrări de aplicare; cea de la analiză este în Analysis/policy_timeline.json.");
                return;
            }
            var time = new TimeManipulationResult { Jumps = t.ClockJumps!, ZoneChanges = t.ZoneChanges!, Inversions = t.RecordOrderInversions!, Windows = t.TimeWindows! };
            result.PolicyTimeline = new PolicyTimelineResult
            {
                Changes = t.Changes!, Applications = t.Applications, Chains = t.Chains!, Levels = t.Levels!, Gaps = t.Gaps!,
                ExpectedNote = t.ExpectedNote!, Time = time, Limitations = t.Limitations!,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            NotKept("Cronologia politicilor păstrată în acest caz (Analysis/policy_timeline.json) nu a putut fi citită: nu se știe ce a arătat la analiză.", Why(ex));
        }
    }

    /// <summary>Every list is there and every entry has what the report prints: a hostile file is refused here, not by an exception while the report is written.</summary>
    internal static bool Complete(SavedPolicyTimeline t)
    {
        static bool All<T>(List<T>? l, Func<T, bool> ok) => l is not null && l.All(x => x is not null && ok(x));
        static bool Change(PolicyChange? c) => c is { ChangeId: not null, Kind: not null, EventId: not null, Who: not null, TargetKind: not null, TargetId: not null,
            TargetName: not null, Attribute: not null, OldValue: not null, NewValue: not null, Lifecycle: not null };
        static bool Level(LevelEvidence? l) => l is { Reason: not null } && Enum.IsDefined(l.State);
        static bool Channel(string? s) => s is not null && s.StartsWith("EventLog:", StringComparison.Ordinal);
        return t.ExpectedNote is not null && t.ApplicationsTotal >= 0 && All(t.Changes, Change) && All(t.Applications, _ => true)
            && All(t.Chains, c => Change(c.Change) && c.ApplicationReason is not null && c.BehaviorReason is not null && Enum.IsDefined(c.ApplicationState) && Enum.IsDefined(c.Behavior))
            && All(t.Levels, l => l.Setting is { Id: not null, Title: not null, Source: not null, DesiredDisplay: not null }
                && Level(l.Configured) && Level(l.Applied) && Level(l.Enforced) && Level(l.Observed))
            && All(t.Gaps, g => g is { SettingId: not null, Title: not null, BrokenLevel: not null, Reason: not null } && Enum.IsDefined(g.Severity))
            && All(t.TimeWindows, _ => true) && All(t.ClockJumps, j => j.Delta != TimeSpan.MinValue && Channel(j.Source) && j.EventId is not null && j.Actor is not null && j.Process is not null && j.Direction is not null)
            && All(t.ZoneChanges, z => z.Detail is not null) && All(t.RecordOrderInversions, i => Channel(i.Source)) && All(t.Limitations, _ => true);
    }

    /// <summary>detections.json, rules.json and rules_not_checked.json. The content is data: a malformed file is a note and a sentence in the report,
    /// never a refusal, and never "no match".</summary>
    private static void RestoreDetections(string analysis, InvestigationResult result, List<string> notes, bool uncheckedOurs)
    {
        var detections = Path.Combine(analysis, "detections.json");
        var rules = Path.Combine(analysis, "rules.json");
        if (!File.Exists(detections) || !File.Exists(rules))
        {
            result.DetectionsNotKept = "Detecțiile nu au fost păstrate în acest caz (detections.json sau rules.json lipsește): nu se știe dacă au existat potriviri.";
            notes.Add(result.DetectionsNotKept);
            return;
        }
        try
        {
            var found = ReadSaved<LogAnalyzer.Dfir.Detection.DetectionResult>(detections, d => d is { RuleId: not null, RuleVersion: not null, RuleSha256: not null, Title: not null,
                EvidenceId: not null, Locator: not null, EvidenceSha256: not null, Match: not null, Explanation: not null });
            var used = ReadSaved<LogAnalyzer.Dfir.Detection.DetectionRule>(rules, x => x is { RuleId: not null, Version: not null, Title: not null, Sha256: not null, Source: not null,
                MitreTechniqueId: not null, Level: not null, FalsePositives: not null });
            result.Detections.AddRange(found);
            result.RulesUsed.AddRange(used);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            result.DetectionsNotKept = "Detecțiile păstrate în acest caz nu au putut fi citite: nu se știe dacă au existat potriviri.";
            notes.Add($"{result.DetectionsNotKept} ({Why(ex)})");
            return;
        }
        var unchecked_ = Path.Combine(analysis, "rules_not_checked.json");
        if (uncheckedOurs && File.Exists(unchecked_))
            try { result.RulesNotCheckable = ReadSaved<LogAnalyzer.Dfir.Detection.UncheckedRule>(unchecked_, u => u is { RuleId: not null, Title: not null, Missing: not null }); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                notes.Add("Analysis/rules_not_checked.json nu a putut fi citit: " + Why(ex));
            }
        notes.Add($"Detecții citite din caz: {LogAnalyzer.Dfir.Language.RoText.Count(result.Detections.Count, "potrivire", "potriviri")}, {LogAnalyzer.Dfir.Language.RoText.Count(result.RulesUsed.Count, "regulă încărcată", "reguli încărcate")} la analiză"
            + (result.RulesNotCheckable is { } n ? $", dintre care {n.Count} fără ce verifica." : "; nu s-a păstrat câte au avut ce verifica."));
    }

    /// <summary>Coverage matrix and Home summary for a result (a loaded case or a run that just finished).</summary>
    public static LoadedCase Describe(InvestigationResult r, CaseWorkspace ws, CaseLifecycle lifecycle, IReadOnlyList<string> readOnlyReasons, IReadOnlyList<string> notes)
    {
        var coverage = CoverageOf(r, ws);
        var home = HomeBuilder.Build(r, ws, coverage, readOnlyReasons);
        return new LoadedCase
        {
            Workspace = ws, Result = r, Lifecycle = lifecycle, ReadOnly = readOnlyReasons.Count > 0, ReadOnlyReasons = readOnlyReasons, Notes = notes,
            Coverage = coverage, Home = home,
        };
    }

    public static CoverageMatrix CoverageOf(InvestigationResult r, CaseWorkspace ws) =>
        CoverageMatrix.Build(new CoverageInputs(ws.LoadEvidence(), r.Parsing, r.Collection.Select(c => new CollectorRun(c.Collector, c.Status, c.EvidenceCount, c.Errors)).ToList(),
                                                r.Gaps, WindowsParsers.Registry.Descriptors)
            { LogRowsInTimeline = r.Timeline.Any(e => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase)) });

    private static CaseLoadResult Refuse(string reason) => new(null, reason);

    /// <summary>The lifecycle of an opened case and the reasons it is read-only. An active case with a sound re-check has no reasons.</summary>
    private static (CaseLifecycle Life, List<string> Reasons, bool CanReopen) Classify(CaseWorkspace ws)
    {
        var reasons = new List<string>();
        var life = CaseLifecycle.Active;
        bool canReopen = false;
        var (closing, flow) = (LastClosing(ws), WorkflowOf(ws));
        if (IsClosed(ws, closing, flow))
        {
            life = CaseLifecycle.Sealed;
            var whyNot = WhyNotReopened(closing, flow);
            canReopen = whyNot is null;
            reasons.Add(ClosedSentence(ws, closing, flow) + (whyNot is null ? "" : $" și nu poate fi redeschis: {whyNot}"));
        }
        var evidence = ws.LoadEvidence();
        if (evidence.Count > 0 && evidence.All(e => e.State is EvidenceState.Archived or EvidenceState.Disposed))
        {
            if (life == CaseLifecycle.Active) life = CaseLifecycle.Archived;
            reasons.Add("toate probele sunt ARCHIVED sau DISPOSED");
        }
        if (ws.LastRecheck is { } rc)
        {
            if (rc.InvalidatedCount > 0)
            {
                life = CaseLifecycle.Invalidated;
                reasons.Add($"{rc.InvalidatedCount} rezultate sunt INVALIDATED de reverificare (probe modificate sau lipsă)");
            }
            if (rc.Verdict is RecheckVerdict.ChainBroken or RecheckVerdict.Modified or RecheckVerdict.Missing)
            {
                if (life != CaseLifecycle.Invalidated) life = CaseLifecycle.IntegrityFailed;
                reasons.Add("reverificarea integrității a eșuat: " + rc.Summary);
            }
        }
        return (life, reasons, canReopen && reasons.Count == 1);   // any other reason keeps the case read-only for the approver too
    }

    /// <summary>One sentence for a closed case, with the operator and the time when a log holds them.</summary>
    private static string ClosedSentence(CaseWorkspace ws, Closing? closing, CaseWorkflowState? flow)
    {
        var step = flow?.History.LastOrDefault(e => e.Kind == "stage" && e.Value == nameof(CaseStage.Closed));
        var (by, at) = closing is not null ? (closing.By, closing.At) : (step?.Actor ?? "", step?.TimestampUtc);
        return "cazul a fost închis" + (by.Length > 0 ? $" de {by}" : "") + (at is null ? "" : $" la {CaseClock.At(at, CaseClock.Of(ws.Info).Zone)}") + "; nu i se mai schimbă probele, constatările și deciziile";
    }

    /// <summary>Null when <see cref="CaseWorkflow.Move"/> lets the approver reopen the closed case; else why it refuses.</summary>
    private static string? WhyNotReopened(Closing? closing, CaseWorkflowState? flow) =>
        flow is null ? "jurnalul fluxului de lucru nu poate fi citit"
        : flow.Chain is not null && !Intact(flow) ? "jurnalul fluxului de lucru lipsește sau a fost modificat"
        : flow is { Reopened: > 0, Stage: not CaseStage.Closed } && closing is not { Reopened: true } ? "fluxul de lucru arată o redeschidere pe care jurnalul de audit nu o are"
        : flow.Stage != CaseStage.Closed && closing is { Reopened: true } ? "redeschiderea scrisă în jurnalul de audit nu poate fi confirmată"
        : flow.Stage != CaseStage.Closed ? "nu a fost închis din „Flux de lucru”"
        : !flow.Holders(CaseRole.Approver).Any() ? "nu are un aprobator"
        : null;

    /// <summary>True when the case was closed and was not reopened since.</summary>
    internal static bool IsClosed(CaseWorkspace ws) => IsClosed(ws, LastClosing(ws), WorkflowOf(ws));

    /// <summary>
    /// Closed: the audit chain holds a <c>case.closed</c> (<see cref="CaseClosure.Close"/>) or the workflow log ends in Closed. Reopened: the audit chain, valid, holds after its last closing the step
    /// of the approver back to Investigation, and the workflow log, valid too, says the same. One line added to the workflow log reopened a closed case (2026-12-23): anything less than both is closed.
    /// </summary>
    private static bool IsClosed(CaseWorkspace ws, Closing? closing, CaseWorkflowState? flow)
    {
        if (closing is null) return flow is { Stage: CaseStage.Closed };
        return !(closing.Reopened && flow is { Reopened: > 0, Stage: not CaseStage.Closed } && Intact(flow) && ws.VerifyChains().Audit.Status == ChainStatus.Valid);
    }

    /// <summary>Every line of the workflow log is in its chain: the log was chained from its first version, so a line without a hash is one that somebody wrote there.</summary>
    private static bool Intact(CaseWorkflowState flow) => flow.Chain is { Status: ChainStatus.Valid, LegacyLines: 0 };

    /// <summary>The last closing in the audit chain: who and when (empty when the line does not say it) and whether a reopening follows it.</summary>
    private sealed record Closing(string By, DateTimeOffset? At, bool Reopened);

    private static readonly string Reopening = $"{CaseWorkflow.Label(CaseStage.Closed)} {CaseStage.Investigation}";

    /// <summary>Read from the chain file, not from the plain log.</summary>
    private static Closing? LastClosing(CaseWorkspace ws)
    {
        Closing? last = null;
        try
        {
            if (!File.Exists(ws.AuditChainPath)) return null;
            foreach (var line in SharedRead.Lines(ws.AuditChainPath))
            {
                bool closes = line.Contains("\"action\":\"case.closed\"", StringComparison.Ordinal);
                if (!closes && (last is null || !line.Contains("\"action\":\"workflow.stage\"", StringComparison.Ordinal))) continue;
                string detail = "", who = "";
                DateTimeOffset? at = null;
                try
                {
                    using var d = JsonDocument.Parse(line);
                    string Text(string name) => d.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                    (detail, who) = (Text("detail"), Text("who"));
                    if (DateTimeOffset.TryParse(Text("timestampUtc"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) at = t;
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }   // a closing that cannot be read is still a closing
                if (closes) last = new Closing(detail.StartsWith("by=", StringComparison.Ordinal) ? detail[3..] : who, at, false);
                else if (detail == Reopening || detail.StartsWith(Reopening + " ", StringComparison.Ordinal)) last = last! with { Reopened = true };
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return last;
    }

    /// <summary>Null when the workflow log cannot be read: it then reopens nothing.</summary>
    private static CaseWorkflowState? WorkflowOf(CaseWorkspace ws)
    {
        try { return new CaseWorkflow(ws).Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
