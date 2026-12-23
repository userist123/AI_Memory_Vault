using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Case;

/// <summary>Where the investigation is (master plan 6.1). Distinct from <see cref="CaseLifecycle"/>, which says whether the case folder may still change.</summary>
public enum CaseStage { New, Triage, Investigation, Review, Closed }

/// <summary>Case roles (master plan 6.1). One person may hold several; the four-eyes rule is checked on people, not on roles.</summary>
public enum CaseRole { Investigator, Reviewer, Approver, Auditor }

public enum CaseTaskStatus { Open, Done, Cancelled }

/// <summary>A reviewer's decision on one finding. <see cref="NeedsMoreEvidence"/> keeps the finding open; <see cref="Waived"/> is recorded only by an approver.</summary>
public enum FindingDecision { Confirmed, FalsePositive, NeedsMoreEvidence, Waived }

public enum ChecklistStatus { Pass, Warn, Fail }

/// <summary>
/// One line of <c>Logs/workflow.jsonl</c>. The log is hash-chained and append-only: nothing is edited in place, a correction is a new event
/// (a task re-assigned, a decision replaced by a later one). <see cref="Kind"/> values are listed on <see cref="CaseWorkflow"/>.
/// </summary>
public sealed record WorkflowEvent(DateTimeOffset TimestampUtc, string Actor, string Kind, string Subject, string Value, string Reason)
{
    public long Seq { get; init; }
    /// <summary>On a decision: the rule and the title of the finding it was given for. A number is given again by every analysis, so alone it does not say which finding was meant (R18B-5).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Rule { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Title { get; init; }
    /// <summary>On a decision: what the reviewer had seen of the finding, as <see cref="FindingPrint"/> computes it. Rule and title alone let a rejection hide new grave evidence (R21B-1).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EvidenceSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FindingSha256 { get; init; }
    /// <summary>On a participant added or taken out: whether the station had that account then. Null: not checked, or the log of an older version.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? AccountKnown { get; init; }
}

public sealed record CaseParticipant(string Account, CaseRole Role, string AddedBy, DateTimeOffset AddedUtc);

public sealed record CaseTaskItem(string TaskId, string Title, string Assignee, CaseTaskStatus Status, string CreatedBy, DateTimeOffset CreatedUtc, string? FindingId);

/// <summary>
/// What a decision was given for, in two SHA-256 values, so that the page can say what changed: the evidence that the finding cites, and the rest of what the reviewer saw of it. A rule that cites
/// only its first events changes the second one (description, times). Left out is what a new analysis of the same evidence may change: the confidence, the verification, the explanations, the
/// trail with the time of the run and the numbers of the findings, its own and of those that it cites.
/// </summary>
public static class FindingPrint
{
    public static string Evidence(Finding f) => Of(f.SupportingEvidence.Select(e => Joined(e.EvidenceId, e.Sha256, e.Locator, WithoutNumbers(f, e.Description), e.Quote)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    public static string Rest(Finding f) => Of([f.RuleId, f.Title, f.Severity.ToString(), WithoutNumbers(f, f.Description), At(f.FirstSeenUtc), At(f.LastSeenUtc), f.Host, f.User]);

    /// <summary>„Legături: F-0002, 2026-12-21 10:46: …” and „constatări F-0002, F-0003)” without the numbers of the cited findings: every analysis gives them again (R22B-1). The hour and the title stay.</summary>
    private static string WithoutNumbers(Finding f, string? text) =>
        f.RelatedFindingIds.Where(IsNumber).Aggregate(text ?? "", (t, id) => t.Replace($" {id},", " ,", StringComparison.Ordinal).Replace($" {id})", " )", StringComparison.Ordinal));
    /// <summary>„F-0002”; the list comes from a file, and no other word of a text may be passed over because it stands there.</summary>
    private static bool IsNumber(string? id) => id is ['F', '-', _, ..] && id.AsSpan(2).IndexOfAnyExceptInRange('0', '9') < 0;
    private static string At(DateTimeOffset? t) => t?.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
    /// <summary>Each text with its length before it: moving a character from one text to the next gives another value.</summary>
    private static string Joined(params IEnumerable<string?> texts) => string.Concat(texts.Select(t => $"{(t ?? "").Length}:{t}"));
    private static string Of(IEnumerable<string?> texts) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Joined(texts))));
}

public sealed record FindingReview(string FindingId, FindingDecision Decision, string Reviewer, string Reason, DateTimeOffset AtUtc)
{
    /// <summary>The finding the decision was given for; null in the logs written before 23.12.2026.</summary>
    public string? RuleId { get; init; }
    public string? Title { get; init; }
    /// <summary>What the reviewer had seen (<see cref="FindingPrint"/>); null in the logs of older versions.</summary>
    public string? EvidenceSha256 { get; init; }
    public string? FindingSha256 { get; init; }
    /// <summary>The case was analysed again after the decision.</summary>
    public bool BeforeLastAnalysis { get; init; }

    /// <summary>What it was given for, as one value; null when it does not hold both: it then holds for a number only.</summary>
    internal (string Evidence, string Finding)? Content => string.IsNullOrEmpty(EvidenceSha256) || string.IsNullOrEmpty(FindingSha256) ? null : (EvidenceSha256, FindingSha256);

    /// <summary>
    /// Why the decision under the number of this finding was not given for it; null when it was. An old decision, which does not say what evidence the reviewer had seen, holds only until the case is
    /// analysed again: afterwards its number may be another finding's, or the same finding may rest on other evidence.
    /// </summary>
    internal string? NotFor(Finding f) =>
        RuleId is not null && (RuleId != f.RuleId || Title != f.Title) ? $"decizia dată era pentru altă constatare („{Title}”)"
        : EvidenceSha256 is null || FindingSha256 is null
            ? !BeforeLastAnalysis ? null : RuleId is null ? "decizia dată înaintea ultimei analize nu spune pentru care constatare a fost" : "decizia dată înaintea ultimei analize nu spune pentru ce probe a fost; hotărâți din nou"
        : EvidenceSha256 != FindingPrint.Evidence(f) ? "decizia dată era pentru alte probe; hotărâți din nou"
        : FindingSha256 != FindingPrint.Rest(f) ? "după decizie s-a schimbat constatarea (severitatea, orele, stația, persoana sau descrierea ei); hotărâți din nou"
        : null;
}

public sealed record CaseNote(string Author, string Text, DateTimeOffset AtUtc);

public sealed record ChecklistItem(string Id, string Title, ChecklistStatus Status, string Detail);

public sealed record ClosureChecklist(IReadOnlyList<ChecklistItem> Items)
{
    public bool CanClose => Items.All(i => i.Status != ChecklistStatus.Fail);
    public IEnumerable<ChecklistItem> Blocking => Items.Where(i => i.Status == ChecklistStatus.Fail);
}

/// <summary>
/// Administrator setting. With <see cref="FourEyesClosure"/> off, or with <see cref="SoloCaseAllowed"/> on a case that has a single person in it
/// (one analyst on an isolated station), a self-reviewed and self-approved close is allowed and the checklist says so; a team case always needs a
/// second person.
/// </summary>
public sealed record WorkflowPolicy(bool FourEyesClosure = true, Severity ReviewFrom = Severity.High, bool SoloCaseAllowed = true);

/// <summary>The state folded from the workflow log. Never stored: always recomputed from the chain.</summary>
public sealed class CaseWorkflowState
{
    public CaseStage Stage { get; internal set; } = CaseStage.New;
    public List<CaseParticipant> Participants { get; } = [];
    public Dictionary<string, CaseTaskItem> Tasks { get; } = new(StringComparer.Ordinal);
    /// <summary>The latest decision per finding number; earlier ones stay in the log. After a new analysis the number may be another finding's: <see cref="ReviewOf"/> says what counts for a finding.</summary>
    public Dictionary<string, FindingReview> Reviews { get; } = new(StringComparer.Ordinal);
    /// <summary>The latest decision for each content (the two values of <see cref="FindingPrint"/>), whatever number the finding had: one new finding moves the numbers of the others (R22B-1).</summary>
    internal Dictionary<(string Evidence, string Finding), FindingReview> ByContent { get; } = [];
    /// <summary>
    /// The decisions given before one that does not say its content, which an older version wrote: that one may have replaced any of them, so they count only under their own number, as that version
    /// read them.
    /// </summary>
    internal HashSet<FindingReview> OnlyByNumber { get; } = [];
    /// <summary>The latest decision under each number, without those that a later one for the same content replaced under another number.</summary>
    public IEnumerable<FindingReview> InForce => Reviews.Values.Where(r => r.Content is not { } seen || ByContent[seen] == r);
    /// <summary>
    /// The latest decision given for this finding: for its evidence and for what it says now, under any number; or, in the log of an older version, under its number since the last analysis. Null when
    /// there is none. Whether it counts, <see cref="ReviewOf"/> says.
    /// </summary>
    public FindingReview? GivenFor(Finding f)
    {
        var number = Reviews.GetValueOrDefault(f.FindingId);
        if (ByContent.Count > 0 && ByContent.TryGetValue((FindingPrint.Evidence(f), FindingPrint.Rest(f)), out var given) && (given == number || !OnlyByNumber.Contains(given))) return given;
        return number is { Content: null } && number.NotFor(f) is null ? number : null;
    }
    /// <summary>
    /// The decision that counts for this finding: the one rule of the closing list, of the report and of every page (R21B-2: the report took off its first page a finding whose rejection the closing
    /// refused). Null when there is none, or when it does not count; <see cref="OtherDecision"/> says why.
    /// </summary>
    public FindingReview? ReviewOf(Finding f) => GivenFor(f) is { } r && NotCounted(r, f, r) is null ? r : null;
    /// <summary>
    /// Why the decision given for this finding, or else the one under its number, is not counted for it: the log cannot be relied on, it was given for something else, or, under four-eyes, by somebody
    /// who investigated the case. Null when it counts, or when there is none.
    /// </summary>
    public string? OtherDecision(Finding f) => GivenFor(f) is var given && (given ?? Reviews.GetValueOrDefault(f.FindingId)) is { } r ? NotCounted(r, f, given) : null;
    /// <summary>The same for one decision of the list in the report, given for this finding or under the number that it has now.</summary>
    public string? NotCounted(FindingReview r, Finding f) => NotCounted(r, f, GivenFor(f));

    private string? NotCounted(FindingReview r, Finding f, FindingReview? given) =>
        Chain is { Status: ChainStatus.Broken } ? "jurnalul fluxului de lucru este compromis"
        : r == given ? FourEyes && IsSubmitter(r.Reviewer) ? $"{r.Reviewer} a investigat cazul, iar asupra constatărilor hotărăște altă persoană" : null
        : given is null ? r.NotFor(f)
        : (r.NotFor(f) ?? "pentru ea s-a dat altă decizie").Replace("; hotărâți din nou", "", StringComparison.Ordinal);   // it has its own decision, under another number: nobody has to decide again

    /// <summary>The setting under which the log was read.</summary>
    internal WorkflowPolicy Policy { get; init; } = new();
    /// <summary>Whether this case needs a second person: always with four-eyes on, unless solo cases are allowed and only one person takes part.</summary>
    internal bool FourEyes => Policy.FourEyesClosure && !(Policy.SoloCaseAllowed && People <= 1);
    /// <summary>
    /// The investigation side of the case: whoever submitted it and whoever ever held the investigator role (review round 2, probe K: comparing only
    /// with the person who clicked "submit" let an investigator review his own work once a colleague submitted it).
    /// </summary>
    internal bool IsSubmitter(string account) => (SubmittedBy is { } sub && Same(sub, account))
        || History.Any(e => e.Kind == "participant.add" && e.Value == nameof(CaseRole.Investigator) && Same(e.Subject, account));
    public List<CaseNote> Notes { get; } = [];
    public List<WorkflowEvent> History { get; } = [];
    /// <summary>Who moved the case into Review the last time (the four-eyes rule compares the closer with this person).</summary>
    public string? SubmittedBy { get; internal set; }
    public int Reopened { get; internal set; }
    /// <summary>Who closed the case and when; null while it is not closed.</summary>
    public string? ClosedBy { get; internal set; }
    public DateTimeOffset? ClosedUtc { get; internal set; }
    public ChainVerification? Chain { get; internal set; }
    /// <summary>The last analysis of the case, from its audit: how many workflow events were recorded before it, and its time.</summary>
    internal int EventsBeforeAnalysis { get; set; }
    internal DateTimeOffset? LastAnalysisUtc { get; set; }

    public bool Holds(string account, CaseRole role) =>
        Participants.Any(p => p.Role == role && string.Equals(p.Account, account, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<string> Holders(CaseRole role) => Participants.Where(p => p.Role == role).Select(p => p.Account);
    public IEnumerable<CaseTaskItem> OpenTasks => Tasks.Values.Where(t => t.Status == CaseTaskStatus.Open);
    /// <summary>
    /// Every person who ever took part, removed ones included (review 2026-11-07: counting only current participants let an investigator remove the
    /// reviewer and then close "alone"), except a name nobody could have worked with (<see cref="NeverCouldAct"/>).
    /// </summary>
    public int People => Added.Count(a => !NeverCouldAct(a));
    /// <summary>The names taken out as accounts that did not exist: the closure checklist, and so the closing itself, says that they were not counted.</summary>
    public IReadOnlyList<string> TakenOutWithoutAccount => Added.Where(NeverCouldAct).ToList();
    private IEnumerable<string> Added => History.Where(e => e.Kind == "participant.add").Select(e => e.Subject).Distinct(StringComparer.OrdinalIgnoreCase);
    /// <summary>The first person added to the case, unless taken out before doing anything; until an approver exists only this person manages participants.</summary>
    public string? Founder => Added.FirstOrDefault(a => IsIn(a) || Acted(a));

    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private bool IsIn(string account) => Participants.Any(p => Same(p.Account, account));
    internal bool Acted(string account) => History.Any(e => Same(e.Actor, account));

    /// <summary>
    /// Taken out as an account that did not exist, and no station ever said that it did. It is not a second person, because nobody could sign in with it and check anything: were it counted, one
    /// name written wrongly would leave the only analyst of a station without a way to close the case (tester T10-3). A real account that was taken out still counts.
    /// </summary>
    private bool NeverCouldAct(string account) => !IsIn(account) && !Acted(account)
        && !History.Any(e => e.Kind == "participant.add" && Same(e.Subject, account) && e.AccountKnown == true)
        && History.LastOrDefault(e => e.Kind == "participant.remove" && Same(e.Subject, account))?.AccountKnown == false;
}

/// <summary>
/// Case workflow (master plan 6.1): stage machine, roles, task queue, finding review and the closure checklist, in a hash-chained append-only log
/// next to the custody and audit chains. Every refused action is written to the case audit as <c>workflow.refused</c>, so an attempt leaves a trace.
/// Event kinds: <c>participant.add</c>, <c>participant.remove</c>, <c>stage</c>, <c>task.create</c>, <c>task.assign</c>, <c>task.status</c>,
/// <c>finding.review</c>, <c>note</c>.
/// Permissions are checked here, never in the UI: the UI only disables what this class would refuse.
/// </summary>
public sealed class CaseWorkflow
{
    public const string FileName = "workflow.jsonl";

    private readonly CaseWorkspace _ws;
    private readonly HashChain _chain;
    private readonly object _gate = new();

    public WorkflowPolicy Policy { get; }
    public string LogPath { get; }

    public CaseWorkflow(CaseWorkspace ws, WorkflowPolicy? policy = null)
    {
        _ws = ws;
        Policy = policy ?? new WorkflowPolicy();
        LogPath = Path.Combine(ws.Root, "Logs", FileName);
        _chain = new HashChain(LogPath);
    }

    /// <summary>Allowed moves, and the role the actor must hold for each. Anything else is refused.</summary>
    private static readonly Dictionary<(CaseStage From, CaseStage To), CaseRole> Moves = new()
    {
        [(CaseStage.New, CaseStage.Triage)] = CaseRole.Investigator,
        [(CaseStage.Triage, CaseStage.Investigation)] = CaseRole.Investigator,
        [(CaseStage.Investigation, CaseStage.Review)] = CaseRole.Investigator,
        [(CaseStage.Review, CaseStage.Investigation)] = CaseRole.Reviewer,     // returned for more work, reason required
        [(CaseStage.Review, CaseStage.Closed)] = CaseRole.Approver,            // through Close(), checklist required
        [(CaseStage.Closed, CaseStage.Investigation)] = CaseRole.Approver,     // reopen, reason required
    };

    /// <summary>The steps allowed from a stage, the one forward first (T10-29: „Revizuire” proposed the step back).</summary>
    public static IReadOnlyList<CaseStage> NextStages(CaseStage from) => Moves.Keys.Where(k => k.From == from).Select(k => k.To).OrderByDescending(t => t).ToList();

    public static string Label(CaseStage s) => s switch
    {
        CaseStage.New => "Nou", CaseStage.Triage => "Triere", CaseStage.Investigation => "Investigație", CaseStage.Review => "Revizuire", _ => "Închis",
    };

    public static string Label(CaseRole r) => r switch
    {
        CaseRole.Investigator => "investigator", CaseRole.Reviewer => "revizor", CaseRole.Approver => "aprobator", _ => "auditor",
    };

    public static string Label(FindingDecision d) => d switch
    {
        FindingDecision.Confirmed => "confirmată", FindingDecision.FalsePositive => "fals pozitiv", FindingDecision.NeedsMoreEvidence => "necesită probe suplimentare",
        _ => "exceptată cu aprobare",
    };

    // ---- reading ----

    /// <summary>
    /// Folds the log into the state. The chain verdict is <see cref="ChainStatus.Broken"/> also when the log is missing or shorter than the
    /// workflow events the (separately chained) case audit recorded: removing lines from the end, or the whole file, leaves a valid chain on its own
    /// (review 2026-11-07, probes D and E), so the audit copy is the cross-check.
    /// </summary>
    public CaseWorkflowState Load()
    {
        var s = new CaseWorkflowState { Policy = Policy };
        int audited = AuditedEvents(s);
        if (!File.Exists(LogPath))
        {
            if (audited > 0) s.Chain = new ChainVerification(FileName, ChainStatus.Broken, 0, 0, 1, "jurnal lipsă", $"jurnalul fluxului lipsește, dar auditul cazului are {audited} evenimente de flux");
            return s;
        }
        var bytes = ReadShared(LogPath);   // one read: the verdict and the state come from the same bytes
        s.Chain = _chain.Verify(bytes);
        if (s.Chain is { Status: not ChainStatus.Broken, LegacyLines: > 0 and var bare })   // this log was born with a hash on every line: a line without one was written by another hand
            s.Chain = s.Chain with { Status = ChainStatus.Broken, Reason = "linii fără amprentă", Message = $"jurnalul fluxului are {RoText.Count(bare, "linie", "linii")} fără amprentă, deși aplicația o scrie pe fiecare linie" };
        foreach (var line in System.Text.Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            WorkflowEvent? e;
            try { e = JsonSerializer.Deserialize<WorkflowEvent>(line, Json.Options); }
            catch (JsonException) { continue; }   // the verdict already reports the broken line
            if (e is not null) Apply(s, e);
        }
        if (s.Chain.Status != ChainStatus.Broken && s.History.Count < audited)
            s.Chain = s.Chain with { Status = ChainStatus.Broken, Reason = "jurnal trunchiat", Message = $"jurnalul fluxului are {s.History.Count} evenimente, auditul cazului {audited}" };
        return s;
    }

    private static byte[] ReadShared(string path) => HashChain.ReadAllShared(path);

    /// <summary>How many workflow events the case audit chain recorded (refusals excluded); on the way, where among them the last analysis of the case began.</summary>
    private int AuditedEvents(CaseWorkflowState s)
    {
        int n = 0;
        foreach (var line in AuditLines())
            if (line.Contains("\"action\":\"workflow.", StringComparison.Ordinal) && !line.Contains("\"action\":\"workflow.refused\"", StringComparison.Ordinal)) n++;
            else if (line.Contains("\"action\":\"investigation.start\"", StringComparison.Ordinal)) (s.EventsBeforeAnalysis, s.LastAnalysisUtc) = (n, AuditOf(line)?.TimestampUtc ?? s.LastAnalysisUtc);
        return n;
    }

    private string[] AuditLines() => File.Exists(_ws.AuditChainPath) ? System.Text.Encoding.UTF8.GetString(ReadShared(_ws.AuditChainPath)).Split('\n') : [];

    private static AuditEntry? AuditOf(string line)
    {
        try { return string.IsNullOrWhiteSpace(line) ? null : JsonSerializer.Deserialize<AuditEntry>(line, Json.Options); }
        catch (JsonException) { return null; }   // the verdict of the audit chain reports the broken line
    }

    /// <summary>Whether the account left any trace in the case: a step of the workflow or any entry of the case audit (opening the case is one).</summary>
    private bool LeftATrace(CaseWorkflowState s, string account) => s.Acted(account) || AuditLines().Any(l => AuditOf(l) is { Who: { } who } && CaseWorkflowState.Same(who, account));

    private static void Apply(CaseWorkflowState s, WorkflowEvent e)
    {
        s.History.Add(e);
        switch (e.Kind)
        {
            case "participant.add" when Enum.TryParse<CaseRole>(e.Value, out var r):
                if (!s.Holds(e.Subject, r)) s.Participants.Add(new CaseParticipant(e.Subject, r, e.Actor, e.TimestampUtc));
                break;
            case "participant.remove" when Enum.TryParse<CaseRole>(e.Value, out var r):
                s.Participants.RemoveAll(p => p.Role == r && string.Equals(p.Account, e.Subject, StringComparison.OrdinalIgnoreCase));
                break;
            case "stage" when Enum.TryParse<CaseStage>(e.Value, out var st):
                if (st == CaseStage.Review) s.SubmittedBy = e.Actor;
                s.ClosedBy = st == CaseStage.Closed ? e.Actor : null;
                s.ClosedUtc = st == CaseStage.Closed ? e.TimestampUtc : null;
                if (s.Stage == CaseStage.Closed && st == CaseStage.Investigation) s.Reopened++;
                s.Stage = st;
                break;
            case "task.create":
                var (title, finding) = SplitTask(e.Reason);
                s.Tasks[e.Subject] = new CaseTaskItem(e.Subject, title, e.Value, CaseTaskStatus.Open, e.Actor, e.TimestampUtc, finding);
                break;
            case "task.assign" when s.Tasks.TryGetValue(e.Subject, out var t):
                s.Tasks[e.Subject] = t with { Assignee = e.Value };
                break;
            case "task.status" when s.Tasks.TryGetValue(e.Subject, out var t) && Enum.TryParse<CaseTaskStatus>(e.Value, out var ts):
                s.Tasks[e.Subject] = t with { Status = ts };
                break;
            case "finding.review" when Enum.TryParse<FindingDecision>(e.Value, out var d):
                var review = s.Reviews[e.Subject] = new FindingReview(e.Subject, d, e.Actor, e.Reason, e.TimestampUtc)
                {
                    // the order in the audit chain, and the clock too: an event the audit does not hold (a stop between the two writes) is never taken for a later one
                    RuleId = e.Rule, Title = e.Title, EvidenceSha256 = e.EvidenceSha256, FindingSha256 = e.FindingSha256, BeforeLastAnalysis = s.History.Count <= s.EventsBeforeAnalysis || e.TimestampUtc < s.LastAnalysisUtc,
                };
                if (review.Content is { } seen) s.ByContent[seen] = review; else s.OnlyByNumber.UnionWith(s.ByContent.Values);
                break;
            case "note":
                s.Notes.Add(new CaseNote(e.Actor, e.Reason, e.TimestampUtc));
                break;
        }
    }

    // The task title and the optional finding it serves travel in one field: "<finding id>\u001f<title>".
    private static string JoinTask(string title, string? findingId) => string.IsNullOrEmpty(findingId) ? title : findingId + '\u001f' + title;
    private static (string Title, string? FindingId) SplitTask(string reason) =>
        reason.IndexOf('\u001f') is var i and >= 0 ? (reason[(i + 1)..], reason[..i]) : (reason, null);

    /// <summary>
    /// Whether the approver can reopen this case: exactly when <see cref="Move"/> would accept it from them, that is closed by <see cref="Close"/>, with its log intact and the closing as the only
    /// reason it is read-only. Otherwise the reason, so that no page promises a step that is refused (R18B-4).
    /// </summary>
    public StateResult Reopening
    {
        get
        {
            var s = Load();
            return s.Chain is { Status: ChainStatus.Broken } c ? StateResult.Refuse("jurnalul fluxului de lucru este compromis (" + c.Reason + ")")
                : s.Stage != CaseStage.Closed ? StateResult.Refuse("nu a fost închis din „Flux de lucru”")
                : _ws.IsReadOnly && !_ws.IsReadOnlyBecauseClosed ? StateResult.Refuse(_ws.ReadOnlyReason ?? "")
                : StateResult.Success;
        }
    }

    /// <summary>
    /// Whether the workflow log on the disk says now that the case is closed. Only that log is read, so it can stand before every write of evidence or of an output that does not go through this class:
    /// a second program that had the case open before the closing does not know of it (R18B-6).
    /// </summary>
    internal static bool ClosedOnDisk(string caseRoot)
    {
        var log = Path.Combine(caseRoot, "Logs", FileName);
        // a quote inside a text is escaped, so these two are always the fields of the event
        return File.Exists(log) && System.Text.Encoding.UTF8.GetString(ReadShared(log)).Split('\n').LastOrDefault(l => l.Contains("\"kind\":\"stage\"", StringComparison.Ordinal))
            ?.Contains($"\"value\":\"{nameof(CaseStage.Closed)}\"", StringComparison.Ordinal) == true;
    }

    // ---- writing: every method validates against the current state, under the log's own lock file ----

    /// <summary>What a case closed by its workflow says about being read-only. Its audit log still grows (T13-2): openings, re-checks and reports are added after the record of the closing.</summary>
    public const string ClosedReason = "cazul a fost închis; nu i se mai schimbă probele, constatările și deciziile";

    /// <param name="reopens">The one step allowed on a case that is read-only because it was closed.</param>
    private StateResult Write(string actor, string action, Func<CaseWorkflowState, StateResult> check, Func<CaseWorkflowState, WorkflowEvent> make, bool reopens = false)
    {
        actor ??= "";
        StateResult result;
        if (_ws.IsReadOnly && !(reopens && _ws.IsReadOnlyBecauseClosed)) result = StateResult.Refuse("caz doar pentru citire: " + _ws.ReadOnlyReason);
        else if (actor.Trim().Length == 0) result = StateResult.Refuse("acțiune fără cont de operator");
        else if (actor != actor.Trim()) result = StateResult.Refuse("contul operatorului are spații la început sau la sfârșit");   // the checks and the log must see one spelling
        else
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                using var lockFile = OpenLock();
                var s = Load();
                if (s.Chain is { Status: ChainStatus.Broken } c) result = StateResult.Refuse("jurnalul fluxului de lucru este compromis (" + c.Reason + "); nu se mai scrie nimic în el");
                else
                {
                    // read from the disk under the lock: another program may have closed the case since it was opened here (R18B-6); from now on this one writes nothing in it either
                    bool closed = s.Stage == CaseStage.Closed;
                    if (closed && !_ws.IsReadOnly) _ws.MarkReadOnly(ClosedReason, closedOnly: true);
                    result = closed && !reopens ? StateResult.Refuse("cazul este închis: probele, constatările și deciziile nu se mai schimbă până când aprobatorul lui îl redeschide, cu motiv") : check(s);
                }
                if (result.Ok)
                {
                    var e = make(s) with { Actor = actor };
                    _chain.Append(e);
                    _ws.Audit("workflow." + e.Kind, $"{e.Subject} {e.Value} {e.Reason}".Trim() + (e.AccountKnown == false ? " [contul nu exista pe stația de lucru]" : ""));
                    if (reopens) _ws.MarkReopened();
                    return result;
                }
            }
        }
        _ws.Audit("workflow.refused", $"{action} by={actor}: {result.Reason}");
        return result;
    }

    private FileStream OpenLock()
    {
        var p = LogPath + ".lock";
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(p, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            // another station writes the same case on a share; a lock file still pending delete (antivirus, SMB) answers access denied
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 150) { Thread.Sleep(20); }
        }
    }

    private static WorkflowEvent Ev(string kind, string subject, string value, string reason = "") =>
        new(DateTimeOffset.UtcNow, "", kind, subject, value, reason.ReplaceLineEndings(" ").Trim());

    /// <summary>
    /// Adds a person to a role. The first participant of a case may be added by anyone (the operator who opened it, the founder); after that only an
    /// approver manages participants, or the founder while the case has no approver. An investigator who is not the founder cannot name himself
    /// approver (review 2026-11-07, probe A).
    /// </summary>
    /// <param name="known">Whether this station has the account; null when it could not be checked. Kept in the log.</param>
    public StateResult AddParticipant(string actor, string account, CaseRole role, bool? known = null) => Write(actor, $"participant.add {account} {role}", s =>
    {
        if (string.IsNullOrWhiteSpace(account)) return StateResult.Refuse("contul participantului lipsește");
        if (s.Holds(account, role)) return StateResult.Refuse($"{account} are deja rolul de {Label(role)}");
        return MayManage(s, actor);
    }, _ => Ev("participant.add", account.Trim(), role.ToString()) with { AccountKnown = known });

    /// <param name="known">Whether this station has the account; null when it could not be checked, and then it is treated as a real one.</param>
    public StateResult RemoveParticipant(string actor, string account, CaseRole role, string reason, bool? known = null) => Write(actor, $"participant.remove {account} {role}", s =>
    {
        if (!s.Holds(account, role)) return StateResult.Refuse($"{account} nu are rolul de {Label(role)}");
        if (string.IsNullOrWhiteSpace(reason)) return StateResult.Refuse("motivul retragerii lipsește");
        return MayRemove(s, actor, account, role, known);
    }, _ => Ev("participant.remove", account.Trim(), role.ToString(), reason) with { AccountKnown = known });

    /// <summary>
    /// Whether <see cref="RemoveParticipant"/> would accept this removal, apart from its reason. Whoever added a person who did nothing in the case may take the mistake back, the only approver too: a name
    /// written instead of an account locked the case for ever (tester T10-3). During the review this holds only for an account that the station does not have: a real reviewer stays (probe B), and a
    /// real person who was taken out still counts (<see cref="CaseWorkflowState.People"/>), so nobody comes to close alone this way.
    /// </summary>
    public StateResult MayRemove(CaseWorkflowState s, string actor, string account, CaseRole role, bool? known = null)
    {
        bool ownMistake = s.Participants.Any(p => p.Role == role && CaseWorkflowState.Same(p.Account, account) && CaseWorkflowState.Same(p.AddedBy, actor)) && !LeftATrace(s, account);
        if (s.Stage is CaseStage.Review or CaseStage.Closed && !(ownMistake && known == false && s.Stage == CaseStage.Review))
            return StateResult.Refuse("participanții nu se retrag cât cazul este în revizuire sau închis");   // probe B: removing the reviewer to close alone
        if (ownMistake) return StateResult.Success;
        if (role == CaseRole.Approver && s.Holders(CaseRole.Approver).Count() == 1)
            return StateResult.Refuse("ultimul aprobator nu poate fi retras; adăugați întâi alt aprobator");   // probe F: it would reopen the bootstrap
        return MayManage(s, actor);
    }

    private static StateResult MayManage(CaseWorkflowState s, string actor)
    {
        if (s.Founder is null) return StateResult.Success;
        if (s.Holds(actor, CaseRole.Approver)) return StateResult.Success;
        if (!s.Holders(CaseRole.Approver).Any() && string.Equals(s.Founder, actor, StringComparison.OrdinalIgnoreCase)) return StateResult.Success;
        return StateResult.Refuse(s.Holders(CaseRole.Approver).Any() ? "doar aprobatorul cazului gestionează participanții"
                                                                       : $"până la numirea unui aprobator, participanții îi gestionează doar {s.Founder}, care a pornit fluxul");
    }

    /// <summary>The refusal says where the role is given and by whom (T10-9): „nu are rolul de revizor” alone left the person without a next step.</summary>
    private static StateResult Needs(CaseWorkflowState s, string actor, CaseRole role)
    {
        if (s.Holds(actor, role)) return StateResult.Success;
        var no = $"{actor} nu are rolul de {Label(role)} în acest caz";
        var approvers = string.Join(", ", s.Holders(CaseRole.Approver));
        if (s.Stage == CaseStage.Closed) return StateResult.Refuse($"{no}; un caz închis îl redeschide numai aprobatorul lui: {approvers}");
        return StateResult.Refuse($"{no}. Rolul se dă în „Flux de lucru”, la „Participanți și roluri”; " +
                                  (MayManage(s, actor).Ok ? "îl puteți da chiar dumneavoastră" : approvers.Length > 0 ? $"îl dă aprobatorul cazului: {approvers}" : $"îl dă {s.Founder}, care a pornit fluxul"));
    }

    /// <summary>Moves the case one step. Closing goes through <see cref="Close"/>, which runs the checklist.</summary>
    public StateResult Move(string actor, CaseStage to, string reason = "") => Write(actor, $"stage -> {to}", s =>
    {
        if (to == CaseStage.Closed) return StateResult.Refuse("închiderea se face doar prin „Închide cazul”, după lista de închidere");
        if (_ws.IsReadOnly && s.Stage != CaseStage.Closed) return StateResult.Refuse("caz doar pentru citire: " + _ws.ReadOnlyReason);   // closed outside the workflow
        if (!Moves.TryGetValue((s.Stage, to), out var role))
            return StateResult.Refuse($"tranziție nepermisă {Label(s.Stage)} -> {Label(to)}" +
                                      (NextStages(s.Stage) is { Count: > 0 } n ? $" (permis: {string.Join(", ", n.Select(Label))})" : ""));
        var who = Needs(s, actor, role);
        if (!who.Ok) return who;
        bool backwards = s.Stage is CaseStage.Review or CaseStage.Closed;
        if (backwards && string.IsNullOrWhiteSpace(reason))
            return StateResult.Refuse(s.Stage == CaseStage.Closed ? "redeschiderea cere un motiv" : "returnarea la investigație cere un motiv");
        if (to == CaseStage.Review && s.OpenTasks.Any())
            return StateResult.Refuse($"{s.OpenTasks.Count()} sarcini sunt încă deschise; finalizați-le sau anulați-le cu motiv");
        return StateResult.Success;
    }, s => Ev("stage", Label(s.Stage), to.ToString(), reason), reopens: to == CaseStage.Investigation);

    public StateResult AddTask(string actor, string title, string assignee, string? findingId = null) => Write(actor, "task.create", s =>
    {
        if (string.IsNullOrWhiteSpace(title)) return StateResult.Refuse("titlul sarcinii lipsește");
        if (!s.Holds(actor, CaseRole.Investigator) && !s.Holds(actor, CaseRole.Reviewer) && !s.Holds(actor, CaseRole.Approver))
            return StateResult.Refuse($"{actor} nu participă la caz ca investigator, revizor sau aprobator");
        if (!string.IsNullOrWhiteSpace(assignee) && !s.Participants.Any(p => string.Equals(p.Account, assignee, StringComparison.OrdinalIgnoreCase)))
            return StateResult.Refuse($"{assignee} nu participă la caz");
        return StateResult.Success;
    }, s => Ev("task.create", $"T{s.Tasks.Count + 1:D3}", (assignee ?? "").Trim(), JoinTask(title.Trim(), findingId)));

    public StateResult AssignTask(string actor, string taskId, string assignee) => Write(actor, $"task.assign {taskId}", s =>
    {
        if (!s.Tasks.TryGetValue(taskId, out var t)) return StateResult.Refuse($"sarcină necunoscută: {taskId}");
        if (t.Status != CaseTaskStatus.Open) return StateResult.Refuse($"sarcina {taskId} nu mai este deschisă");
        if (!s.Participants.Any(p => string.Equals(p.Account, assignee, StringComparison.OrdinalIgnoreCase))) return StateResult.Refuse($"{assignee} nu participă la caz");
        return s.Holds(actor, CaseRole.Approver) || string.Equals(t.CreatedBy, actor, StringComparison.OrdinalIgnoreCase)
            ? StateResult.Success : StateResult.Refuse("doar autorul sarcinii sau aprobatorul o reatribuie");
    }, _ => Ev("task.assign", taskId, assignee.Trim()));

    /// <summary>Done by the assignee (or the creator when unassigned); Cancelled by its creator or an approver, with a reason.</summary>
    public StateResult SetTaskStatus(string actor, string taskId, CaseTaskStatus status, string reason = "") => Write(actor, $"task.status {taskId} {status}", s =>
    {
        if (!s.Tasks.TryGetValue(taskId, out var t)) return StateResult.Refuse($"sarcină necunoscută: {taskId}");
        if (t.Status != CaseTaskStatus.Open) return StateResult.Refuse($"sarcina {taskId} nu mai este deschisă");
        if (status == CaseTaskStatus.Open) return StateResult.Refuse("sarcina este deja deschisă");
        bool owner = string.Equals(string.IsNullOrEmpty(t.Assignee) ? t.CreatedBy : t.Assignee, actor, StringComparison.OrdinalIgnoreCase);
        if (status == CaseTaskStatus.Done)
            return owner || s.Holds(actor, CaseRole.Approver) ? StateResult.Success : StateResult.Refuse($"sarcina {taskId} este atribuită lui {t.Assignee}");
        if (string.IsNullOrWhiteSpace(reason)) return StateResult.Refuse("anularea unei sarcini cere un motiv: scrieți-l în „Motiv, justificare sau notă”, la începutul secțiunii „Flux de lucru”");
        return string.Equals(t.CreatedBy, actor, StringComparison.OrdinalIgnoreCase) || s.Holds(actor, CaseRole.Approver)
            ? StateResult.Success : StateResult.Refuse("doar autorul sarcinii sau aprobatorul o anulează");
    }, _ => Ev("task.status", taskId, status.ToString(), reason));

    /// <summary>
    /// A decision on one finding. A reviewer decides Confirmed / FalsePositive / NeedsMoreEvidence; only an approver records a waiver, and the
    /// investigator who submitted the case can neither review nor waive its findings under the four-eyes policy. Decisions are taken only in Review,
    /// once the submitter is known (review 2026-11-07, probe C: a decision taken before submitting escaped the check). A later decision replaces the
    /// earlier one in the state; both stay in the log. The rule, the title and what the reviewer saw are kept with the decision, so it is never counted for another finding (R18B-5) or for other
    /// evidence (R21B-1).
    /// </summary>
    public StateResult ReviewFinding(string actor, Finding finding, FindingDecision decision, string reason) => Review(actor, finding.FindingId, decision, reason, finding);

    /// <summary>A decision that names its finding by number alone, as older versions wrote it: it counts only until the case is analysed again.</summary>
    public StateResult ReviewFinding(string actor, string findingId, FindingDecision decision, string reason) => Review(actor, findingId, decision, reason, null);

    private StateResult Review(string actor, string findingId, FindingDecision decision, string reason, Finding? seen) => Write(actor, $"finding.review {findingId} {decision}", s =>
    {
        if (string.IsNullOrWhiteSpace(findingId)) return StateResult.Refuse("constatarea lipsește");
        if (s.Stage != CaseStage.Review) return StateResult.Refuse($"deciziile asupra constatărilor se iau în etapa Revizuire (acum {Label(s.Stage)})");
        if (string.IsNullOrWhiteSpace(reason)) return StateResult.Refuse("decizia asupra unei constatări cere o justificare: scrieți-o în „Motiv, justificare sau notă”, la începutul secțiunii „Flux de lucru”");
        var role = decision == FindingDecision.Waived ? CaseRole.Approver : CaseRole.Reviewer;
        var who = Needs(s, actor, role);
        if (!who.Ok) return who;
        if (s.FourEyes && s.IsSubmitter(actor))
            return StateResult.Refuse("investigatorul care a trimis cazul la revizuire nu decide asupra propriilor constatări");
        return StateResult.Success;
    }, _ => Ev("finding.review", findingId.Trim(), decision.ToString(), reason) with
    {
        Rule = seen?.RuleId, Title = seen?.Title, EvidenceSha256 = seen is null ? null : FindingPrint.Evidence(seen), FindingSha256 = seen is null ? null : FindingPrint.Rest(seen),
    });

    public StateResult AddNote(string actor, string text) => Write(actor, "note", s =>
    {
        if (string.IsNullOrWhiteSpace(text)) return StateResult.Refuse("nota este goală");
        return s.Participants.Any(p => string.Equals(p.Account, actor, StringComparison.OrdinalIgnoreCase))
            ? StateResult.Success : StateResult.Refuse($"{actor} nu participă la caz");
    }, _ => Ev("note", "", "", text));

    // ---- closure ----

    /// <summary>
    /// The closure checklist. A finding at or above <see cref="WorkflowPolicy.ReviewFrom"/> blocks the close until it carries a decision other than
    /// "needs more evidence" (a waiver counts). Legacy chains warn, broken chains block.
    /// </summary>
    public ClosureChecklist Checklist(IReadOnlyList<Finding> findings, CaseWorkflowState? state = null, string? closer = null)
    {
        var s = state ?? Load();
        var items = new List<ChecklistItem>();
        void Add(string id, string title, ChecklistStatus st, string detail) => items.Add(new ChecklistItem(id, title, st, detail));

        // a closed case passed its review, and the person who closed it is the one in the log, not the one who reads the list now (T10-6)
        bool isClosed = s.Stage == CaseStage.Closed;
        if (isClosed) closer = s.ClosedBy;
        Add("stage", "Cazul a trecut prin revizuire", isClosed || s.Stage == CaseStage.Review ? ChecklistStatus.Pass : ChecklistStatus.Fail,
            isClosed ? $"închis la {StationClock.Shown(s.ClosedUtc ?? default)} de {s.ClosedBy}" : s.Stage == CaseStage.Review ? "în revizuire" : $"etapa curentă: {Label(s.Stage)}");

        Add("scope", "Scopul cazului este confirmat", _ws.ScopeNote is null ? ChecklistStatus.Pass : ChecklistStatus.Fail, _ws.ScopeNote ?? "confirmat");

        var chains = _ws.VerifyChains();
        var all = new[] { chains.Custody, chains.Audit }.Concat(s.Chain is { } w ? [w] : Array.Empty<ChainVerification>()).ToList();
        var broken = all.Where(c => c.Status == ChainStatus.Broken).ToList();
        var legacy = all.Where(c => c.Status == ChainStatus.Legacy).ToList();
        Add("chains", "Jurnalele de custodie, audit și flux sunt intacte",
            broken.Count > 0 ? ChecklistStatus.Fail : legacy.Count > 0 ? ChecklistStatus.Warn : ChecklistStatus.Pass,
            broken.Count > 0 ? string.Join("; ", broken.Select(c => $"{c.Log}: {c.Reason}")) : legacy.Count > 0 ? HashChain.LegacyMessage : "lanțuri valide");

        var rc = _ws.LastRecheck;
        Add("integrity", "Reverificarea probelor la deschidere",
            rc is null ? ChecklistStatus.Warn : rc.Verdict is RecheckVerdict.Valid ? ChecklistStatus.Pass : rc.Verdict is RecheckVerdict.Legacy ? ChecklistStatus.Warn : ChecklistStatus.Fail,
            rc is null ? "nereverificat în această sesiune" : rc.Summary);

        var open = s.OpenTasks.ToList();
        Add("tasks", "Nu există sarcini deschise", open.Count == 0 ? ChecklistStatus.Pass : ChecklistStatus.Fail,
            open.Count == 0 ? $"{RoText.CountFem(s.Tasks.Count, "sarcină", "sarcini")}, toate încheiate" : string.Join("; ", open.Select(t => $"{t.TaskId} {t.Title} ({(t.Assignee == "" ? "neatribuită" : t.Assignee)})")));

        // master plan 6.11: a finding the verification contradicted or rejected is reviewed whatever its severity (a contradiction is a candidate
        // for review, never an automatic verdict: the reviewer decides, and the original claim stays)
        var mustReview = findings.Where(f => f.Severity >= Policy.ReviewFrom || f.Verification?.State is StandardState.Contradicted or StandardState.Rejected).ToList();
        var pending = mustReview.Where(f => s.ReviewOf(f) is null or { Decision: FindingDecision.NeedsMoreEvidence }).ToList();
        Add("findings", $"Constatările de la «{Presentation.SeverityLabels.Romanian(Policy.ReviewFrom)}» în sus și cele contrazise de verificare au o decizie", pending.Count == 0 ? ChecklistStatus.Pass : ChecklistStatus.Fail,
            pending.Count == 0 ? $"Revizuite: {RoText.CountFem(mustReview.Count, "constatare", "constatări")}" : $"{pending.Count} din {mustReview.Count} fără decizie: " + string.Join(", ", pending.Take(8).Select(f => f.FindingId)) + (pending.Count > 8 ? " …" : "")
                + string.Concat(pending.Take(8).Where(f => s.OtherDecision(f) is not null).Select(f => $"; {f.FindingId}: {s.OtherDecision(f)}")));

        var waived = findings.Count(f => s.ReviewOf(f)?.Decision == FindingDecision.Waived);
        if (waived > 0) Add("waivers", "Excepții aprobate", ChecklistStatus.Warn, RoText.CountFem(waived, "constatare închisă prin excepție aprobată; apare ca atare în raport", "constatări închise prin excepție aprobată; apar ca atare în raport"));

        if (s.TakenOutWithoutAccount is { Count: > 0 } gone)
            Add("taken-out", "Scos din caz, fără cont pe stație: " + string.Join(", ", gone), ChecklistStatus.Warn, "nu se numără ca a doua persoană; motivul este în istoricul fluxului");

        if (!s.Holders(CaseRole.Approver).Any()) Add("approver", "Cazul are un aprobator", ChecklistStatus.Fail, "niciun aprobator desemnat");
        if (closer is not null)
        {
            bool self = s.IsSubmitter(closer);
            Add("four-eyes", "Închiderea o face altă persoană decât investigatorul",
                !self ? ChecklistStatus.Pass : s.FourEyes ? ChecklistStatus.Fail : ChecklistStatus.Warn,
                !self ? $"trimis de {s.SubmittedBy ?? "?"}, închis de {closer}" : s.FourEyes ? "aceeași persoană a trimis și ar închide cazul" : "închis fără a doua persoană (caz cu un singur analist); raportul o spune");
        }
        return new ClosureChecklist(items);
    }

    /// <summary>
    /// Closes the case: the approver's checklist must pass, then the stage moves to Closed and <see cref="CaseClosure.Close"/> records the chain heads.
    /// The case folder itself is not sealed here.
    /// </summary>
    public (StateResult Result, ClosureChecklist Checklist, CaseClosure? Closure) Close(string actor, IReadOnlyList<Finding> findings)
    {
        ClosureChecklist list = new([]);
        var r = Write(actor, "stage -> Closed", s =>
        {
            var who = Needs(s, actor, CaseRole.Approver);
            if (!who.Ok) return who;
            list = Checklist(findings, s, actor.Trim());
            return list.CanClose ? StateResult.Success
                : StateResult.Refuse("lista de închidere nu este îndeplinită: " + string.Join("; ", list.Blocking.Select(i => $"{i.Title} ({i.Detail})")));
        }, s => Ev("stage", Label(s.Stage), nameof(CaseStage.Closed), string.Join("; ", list.Items.Where(i => i.Status != ChecklistStatus.Pass).Select(i => "de reținut: " + i.Title))));
        if (!r.Ok) return (r, list, null);
        // the Closed event is already in both chains; a failure to read the heads afterwards is reported, the close itself stands
        try
        {
            var closure = CaseClosure.Close(_ws, actor);
            var (seq, head) = _chain.Head();   // the workflow head goes to the register too, so a later truncation of this log is detectable on paper
            return (r, list, closure with { RegisterText = closure.RegisterText.Replace("Se înscriu", $"Flux:     înregistrarea nr. {seq}  {head}{Environment.NewLine}Se înscriu", StringComparison.Ordinal) });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ok: the case IS closed; only the register text is missing, and the reason says so
            return (new StateResult(true, "cazul este închis, dar capetele lanțurilor nu au putut fi citite pentru registru: " + ErrorText.Of(ex)), list, null);
        }
    }

    /// <summary>
    /// The codes of the last closing, for the custody register, read from the logs of a closed case; nothing is written (tester T13-3: they were seen once, at the closing). The audit code is the one
    /// of the record <c>case.closed</c>; the custody and workflow codes are the last ones written until then, as <see cref="Close"/> gave them. No codes from a log that is not intact: nobody could
    /// say that they are the ones of that moment.
    /// </summary>
    /// <returns>The text, or null and why there is none.</returns>
    public (string? Text, string Reason) ClosingPrints()
    {
        var s = Load();
        var audit = AuditLines();
        int at = Array.FindLastIndex(audit, l => l.Contains("\"action\":\"case.closed\"", StringComparison.Ordinal));
        var record = at < 0 ? null : audit[at];
        // a closing made with the button of an older version has no step in the workflow log; one that was reopened since is not a closing any more
        if (s.Stage != CaseStage.Closed && (s.Reopened > 0 || record is null)) return (null, "cazul nu este închis");
        if (record is null) return (null, "jurnalul de audit nu are înregistrarea închiderii");
        if (LinkOf(record) is not { } closing) return (null, "înregistrarea închiderii nu are cod în jurnalul de audit, care este al unei versiuni vechi");
        var chains = _ws.VerifyChains();
        foreach (var c in new[] { chains.Audit, chains.Custody }.Concat(s.Chain is { } w ? [w] : Array.Empty<ChainVerification>()))
            if (c.Status == ChainStatus.Broken) return (null, $"jurnalul {c.Log} nu este intact ({c.Reason})");

        var custody = (File.Exists(_ws.CustodyJsonlPath) ? System.Text.Encoding.UTF8.GetString(ReadShared(_ws.CustodyJsonlPath)).Split('\n') : []).Select(LinkOf).OfType<ChainLink>().ToList();
        // The order of the chain says which record was the last one; the hours of this station only say after which of them the case was closed. A file collected on another station has the hour of that
        // one in its record (review R20A, 2), which stands right after the one of its import and goes with it.
        int last = custody.FindLastIndex(l => !l.OfAnotherClock && l.AtUtc <= closing.AtUtc);
        bool setBack = audit.Take(at).Select(LinkOf).Any(l => l?.AtUtc > closing.AtUtc);   // the clock of this station was moved before the closing: a later hour is not a later record
        if (custody.Take(Math.Max(last, 0)).Concat(setBack ? custody.Skip(last + 1) : []).Any(l => !l.OfAnotherClock && l.AtUtc > closing.AtUtc)) return (null, "orele din lanțul de custodie nu sunt în ordine, deci nu se știe care era ultima lui înregistrare la închidere");
        while (last + 1 < custody.Count && custody[last + 1].OfAnotherClock) last++;
        var end = last < 0 ? null : custody[last];
        var flow = s.Stage != CaseStage.Closed ? null
            : System.Text.Encoding.UTF8.GetString(ReadShared(LogPath)).Split('\n').Where(l => l.Contains("\"kind\":\"stage\"", StringComparison.Ordinal)).Select(LinkOf).LastOrDefault();
        var by = closing.Detail.StartsWith("by=", StringComparison.Ordinal) ? closing.Detail[3..] : closing.Detail;
        return (string.Join(Environment.NewLine, new[]
        {
            $"ÎNCHIDERE CAZ {_ws.Info.CaseId} ({_ws.Info.Name})",
            $"Data: {StationClock.Romanian(closing.AtUtc, "yyyy-MM-dd HH:mm")} (ora României), {closing.AtUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC   Operator: {by}",
            $"Custodie: înregistrarea nr. {end?.Seq ?? 0}  {end?.Hash ?? HashChain.Genesis}",
            $"Audit:    înregistrarea nr. {closing.Seq}  {closing.Hash}",
            flow is null ? "" : $"Flux:     înregistrarea nr. {flow.Seq}  {flow.Hash}",
            _ws.ScopeNote ?? "Scop: confirmat",
            "Codurile sunt citite din jurnalele cazului, de la înregistrarea închiderii; afișarea lor nu scrie nimic în caz.",
            "Se înscriu în registrul de custodie (pe hârtie sau electronic) cu semnătură și dată.",
        }.Where(l => l.Length > 0)), "");
    }

    /// <param name="OfAnotherClock">The record of a file collected on another station: its hour is the one written there, not that of the import (no other record is written so).</param>
    private sealed record ChainLink(long Seq, string Hash, DateTimeOffset AtUtc, string Detail, bool OfAnotherClock);

    /// <summary>The number, the code and the time of one line of a chained log; null for a line without a code (an older version) or one that cannot be read.</summary>
    private static ChainLink? LinkOf(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var d = JsonDocument.Parse(line);
            var r = d.RootElement;
            return r.TryGetProperty("seq", out var seq) && r.TryGetProperty("hash", out var hash) && r.TryGetProperty("timestampUtc", out var at)
                ? new ChainLink(seq.GetInt64(), hash.GetString() ?? "", at.GetDateTimeOffset(), r.TryGetProperty("detail", out var detail) ? detail.GetString() ?? "" : "",
                    r.TryGetProperty("action", out var action) && action.ValueEquals("remote-collected")) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
