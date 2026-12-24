using System.Text.Json.Serialization;

namespace LogAnalyzer.Dfir.Model;

/// <summary>Normalized timeline row (spec §54). Every row points back to its evidence (§70).</summary>
public sealed class TimelineEvent
{
    public required Timestamp Time { get; init; }
    public required string Source { get; init; }
    public required string EvidenceId { get; init; }
    public string EventId { get; init; } = "";
    public string Provider { get; init; } = "";
    public string Host { get; init; } = "";
    public string User { get; init; } = "";
    public string Process { get; init; } = "";
    public int? Pid { get; init; }
    public int? Ppid { get; init; }
    public string Path { get; init; } = "";
    public string RemoteIp { get; init; } = "";
    public int? RemotePort { get; init; }
    public string Dns { get; init; } = "";
    public string Task { get; init; } = "";
    public string Service { get; init; } = "";
    public string Hash { get; init; } = "";
    public required string Summary { get; init; }
    /// <summary>Meaning of the timestamp, e.g. "event recorded", "last run", "file created", "SRUM hour end".</summary>
    public string TimeSemantics { get; init; } = "recorded";
    public TemporalType TemporalType { get; init; } = TemporalType.Historical;
    public Classification Classification { get; set; } = Classification.Unproven;
    public Confidence Confidence { get; set; } = Confidence.Low;
    /// <summary>Locator inside the evidence: record id, frame number, row, offset.</summary>
    public string Locator { get; init; } = "";
    public Dictionary<string, string> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string Notes { get; set; } = "";
    /// <summary>Provenance bound by the pipeline after parsing: SHA-256 of the source and the parser that produced the row.</summary>
    public string SourceSha256 { get; set; } = "";
    public string ParserId { get; set; } = "";
    public string ParserVersion { get; set; } = "";
    /// <summary>What this row is about: an observation, mere presence, execution, configuration (program requirements §5). Set by the pipeline from the source.</summary>
    public SemanticType SemanticType { get; set; } = SemanticType.Observation;
    /// <summary>Timezone basis of <see cref="Time"/> where the source says it (e.g. "UTC (native)"); empty = not stated by the source.</summary>
    public string TimeZoneBasis { get; set; } = "";
    /// <summary>Known imprecision of the time (aggregate interval, key-level time, ambiguous local time); empty = none known.</summary>
    public string TimeUncertainty { get; set; } = "";
}

/// <summary>A pointer from a finding to the exact evidence behind it.</summary>
/// <remarks>
/// <see cref="Sha256"/> is the source hash at acquisition, bound by <c>ProvenanceBinder</c>. The three trailing members (planner #11 A1) let the owner compare the report with the
/// original on paper: <see cref="Quote"/> is the quoted raw content (at most 400 characters), <see cref="TimeSource"/> says where the time of that row comes from, and
/// <see cref="Channel"/> is the event channel or the source kind. They are bound from the timeline row the reference points to (never invented): without that row
/// the quote stays empty and the time source is <see cref="LogAnalyzer.Dfir.Integrity.EvidenceQuote.UnknownTimeSource"/>. A findings.json written before they existed reads back with exactly those defaults.
/// </remarks>
public sealed record EvidenceRef(string EvidenceId, string Locator, string Description, string Sha256 = "", string Quote = "", string TimeSource = "Necunoscut", string Channel = "");

/// <summary>Finding (spec §52). Severity and confidence are deliberately separate.</summary>
public sealed class Finding
{
    public required string FindingId { get; init; }
    public required string RuleId { get; init; }
    public required string Title { get; init; }
    private Severity _severity;
    public Severity Severity { get => _severity; init => _severity = value; }

    /// <summary>
    /// A copy with another severity and the reason written into its limitations, so a recalibration is visible in the finding itself
    /// (evaluation 2026-11-05: programs signed by their publisher and installed in the profile were raised as high).
    /// </summary>
    public Finding WithSeverity(Severity severity, string reason)
    {
        var copy = (Finding)MemberwiseClone();
        copy._severity = severity;
        copy.Limitations = [.. Limitations, reason];   // new lists: the shallow copy shares the others with the original, which the caller replaces
        copy.AuditTrail = [.. AuditTrail, new FindingAuditEntry("severity.calibrated", "LogAnalyzer", $"{_severity} -> {severity}: {reason}", DateTimeOffset.UtcNow)];
        return copy;
    }
    public string Category { get; init; } = "";
    public Classification Classification { get; init; }
    public Confidence Confidence { get; set; }
    public DateTimeOffset? FirstSeenUtc { get; init; }
    public DateTimeOffset? LastSeenUtc { get; init; }
    private string _host = "";
    public string Host { get => _host; init => _host = value; }

    /// <summary>A copy on the station its evidence is from (tester T7-1: a hive copied from another computer was reported on the one the analysis ran on).</summary>
    public Finding WithHost(string host, string limitation = "")
    {
        var copy = (Finding)MemberwiseClone();
        copy._host = host;
        if (limitation.Length > 0) copy.Limitations = [.. Limitations, limitation];
        return copy;
    }
    public string User { get; init; } = "";
    public string Process { get; init; } = "";
    public int? Pid { get; init; }
    public string File { get; init; } = "";
    public string Ip { get; init; } = "";
    public string Domain { get; init; } = "";
    public required string Description { get; init; }
    public List<EvidenceRef> SupportingEvidence { get; init; } = [];
    /// <summary>Findings this one is built from (an incident chain lists its steps).</summary>
    public List<string> RelatedFindingIds { get; init; } = [];
    public List<string> ContradictingEvidence { get; init; } = [];
    public List<string> AlternativeExplanations { get; init; } = [];
    public List<string> MissingEvidence { get; init; } = [];
    public List<string> RecommendedNextSteps { get; init; } = [];
    public string MitreTechniqueId { get; init; } = "";
    /// <summary>Why this classification was assigned (spec §68).</summary>
    public string ClassificationReason { get; init; } = "";

    // ---- Finding contract (program requirements §19, UX contract §19). Everything below is additive; the fields above are unchanged. ----

    /// <summary>"" = the contract was not applied to this finding (legacy or hand-built); the pipeline applies it to every finding it emits.</summary>
    public string ContractVersion { get; set; } = "";
    private SemanticType? _semanticType;
    /// <summary>What the claim is about. Defaults to the weakest honest value (OBSERVATION) until set.</summary>
    public SemanticType SemanticType { get => _semanticType ?? SemanticType.Observation; set => _semanticType = value; }
    [JsonIgnore] public bool HasSemanticType => _semanticType is not null;
    /// <summary>Standard state (section 20), derived from <see cref="Classification"/> by <c>FindingContract</c>. Default NOT_ASSESSED.</summary>
    public StandardState Status { get; set; } = StandardState.NotAssessed;
    public FindingVerification Verification { get; set; } = FindingVerification.NotAssessed();
    public List<string> Limitations { get; set; } = [];
    public FindingProvenance? Provenance { get; set; }
    public List<FindingAuditEntry> AuditTrail { get; set; } = [];
    /// <summary>Localisation keys (UX contract §19); the Romanian text in Title/Description stays the display fallback.</summary>
    public string TitleKey { get; set; } = "";
    public string SummaryKey { get; set; } = "";
    public string HumanSummary { get; set; } = "";
    public string TechnicalSummary { get; set; } = "";
    /// <summary>
    /// What was done, in plain words, without the subject and the time (owner 2026-11-06: no event codes, no technical terms): „a introdus stick-ul
    /// «SanDisk Cruzer Blade» și a scris pe el «Plan.docx»”. A text that starts with a capital letter is a whole clause with its own subject („Windows a…”).
    /// "" = the rule does not tell its own story yet; <see cref="Plain"/> then says the title without technical words.
    /// </summary>
    public string PlainWhat { get; init; } = "";
    /// <summary>The whole sentence a non-specialist reads first: when, on which computer, who (the person from the users register, else the account), what. Set by the finding contract.</summary>
    public string Plain { get; set; } = "";
    /// <summary>Air-gap integrity detail (WP14a): channel, authorised?, observed, when, who, object, classification, transfer direction, destination, evidence. Null for every other finding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AirGapDetail? AirGap { get; set; }
    /// <summary>Combined-sequence detail (WP14b): the ordered steps, observed or not, with time, account, object, source and the findings each step comes from. Null for every other finding.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public SequenceDetail? Sequence { get; set; }
    /// <summary>Machine-readable signals a finding raises for other rules and for the reader (for example <c>TRACES_MAY_BE_CLEANED</c>). Null when the finding raises none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Signals { get; init; }
    /// <summary>The contract's Contradictions[] is <see cref="ContradictingEvidence"/> (same list, contract name).</summary>
    [JsonIgnore] public List<string> Contradictions => ContradictingEvidence;
}

/// <summary>Whether a channel / destination is approved by the procedure profile (decision 19). Without a profile section it is Undefined, never "authorised".</summary>
[JsonConverter(typeof(SpecEnumConverter<AirGapAuthorization>))]
public enum AirGapAuthorization { Authorized, NotAuthorized, Undefined }

/// <summary>
/// What an AIR-GAP INTEGRITY finding carries (lessons-learned rows 50 and 103): <see cref="Subcategory"/> (one of the 19), the channel, whether the profile
/// authorises it, what was observed, when, who, the object, the classification (case and register), the transfer direction, the destination and the evidence.
/// A field the sources do not give says so in words ("necunoscut: ...") instead of being left to look like a "no".
/// </summary>
public sealed record AirGapDetail(
    string Subcategory, string Channel, AirGapAuthorization Authorized, string AuthorizedBasis, string Observed, DateTimeOffset? WhenUtc, string Who,
    string ObjectName, string CaseClassification, string RegisterClassification, string TransferDirection, string Destination, IReadOnlyList<string> Evidence);

/// <summary>One step of a combined sequence. A step whose source was not collected, or that left no matching record, is <see cref="Observed"/> = false and says so in <see cref="Note"/> ("pas neobservat"); never "absent".</summary>
public sealed record SequenceStepInfo(int Order, string Name, bool Observed, DateTimeOffset? WhenUtc, string Account, string ObjectName, string Source, IReadOnlyList<string> FindingIds, string Note);

/// <summary>WP14b: what a SEQ-* finding carries: the window used, how the steps are linked (file name proven or only in time), and the ordered steps.</summary>
public sealed record SequenceDetail(string Window, string Link, IReadOnlyList<SequenceStepInfo> Steps);

/// <summary>Evidence gap (spec §48, §67). "Not available" never means "did not happen".</summary>
public sealed record EvidenceGap(string Artifact, EvidenceStatus Status, string Reason, string Impact, string AlternativeSource, string Recoverability, string Notes = "")
{
    /// <summary>
    /// A note about how a source was read, when nothing is missing because of it (the fast engine stopped and Windows read the rest of the log): it is said once
    /// and never counted among the missing sources.
    /// </summary>
    [JsonIgnore] public bool IsNote => Status == EvidenceStatus.Success;
}

/// <summary>Outcome of one parser over one evidence item (spec §75). Exceptions become FAILED, never EMPTY.</summary>
public sealed class ParseResult
{
    public required string EvidenceId { get; init; }
    public required string Parser { get; init; }
    public required string ParserVersion { get; init; }
    /// <summary>Parser maturity at the time of the run (VALIDATED / TESTED / EXPERIMENTAL), from its descriptor.</summary>
    public string ParserStatus { get; set; } = "";
    public EvidenceStatus Status { get; set; }
    /// <summary>What went wrong, in words for a person.</summary>
    public string Error { get; set; } = "";
    /// <summary>The type of the error that ended the reading (InvalidDataException = the file is damaged), for support and for the tests; empty when no error ended it.</summary>
    public string ErrorType { get; set; } = "";
    public int Records { get; set; }
    public int MalformedRecords { get; set; }
    /// <summary>Rows of the source that are neither kept nor counted as unreadable: the reason and how many. Read = Records + MalformedRecords + the sum of these.</summary>
    public Dictionary<string, int> LeftAside { get; set; } = [];
    public void Aside(string why) => LeftAside[why] = LeftAside.GetValueOrDefault(why) + 1;
    /// <summary>„ (+3 lăsate deoparte: 2 fără Close, 1 cu # în față)”; empty when nothing was left aside.</summary>
    public static string AsideText(IEnumerable<ParseResult> results)
    {
        var by = results.SelectMany(r => r.LeftAside).GroupBy(x => x.Key, StringComparer.Ordinal).Select(g => (Why: g.Key, N: g.Sum(x => x.Value))).OrderByDescending(x => x.N).ToList();
        int n = by.Sum(x => x.N);
        return n == 0 ? "" : $" (+{LogAnalyzer.Dfir.Language.RoText.Number(n)} {(n == 1 ? "lăsat" : "lăsate")} deoparte: {string.Join(", ", by.Select(x => $"{LogAnalyzer.Dfir.Language.RoText.Number(x.N)} {x.Why}"))})";
    }
    public List<EvidenceGap> Gaps { get; } = [];
    /// <summary>Case-relative paths of derived files this parser produced (each hashed into custody).</summary>
    public List<string> DerivedOutputs { get; } = [];
    /// <summary>SHA-256 recorded at acquisition.</summary>
    public string ExpectedSha256 { get; set; } = "";
    /// <summary>SHA-256 of the source right before parsing (preflight) and right after; all three must match.</summary>
    public string SourceSha256Before { get; set; } = "";
    public string SourceSha256After { get; set; } = "";
    /// <summary>Format recognised from content (<c>EvidenceFingerprint</c>), e.g. "evtx", "regf", "ese".</summary>
    public string SourceFingerprint { get; set; } = "";
    /// <summary>Which reader read the file, in words for a person, when the parser has more than one (event logs: the engine of the package or Windows); empty = one reader only.</summary>
    public string Reader { get; set; } = "";

    public ParseResult Finish()
    {
        if (Status is EvidenceStatus.Failed or EvidenceStatus.NotAvailable or EvidenceStatus.SkippedByDesign) return this;
        // records that could not be read are not „no records”: a file where none could be read is partial, never empty
        Status = MalformedRecords > 0 ? EvidenceStatus.Partial : Records == 0 ? EvidenceStatus.Empty : EvidenceStatus.Success;
        return this;
    }
}
