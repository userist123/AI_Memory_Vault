using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Presentation;

/// <summary>
/// What the presentation models read besides the finding itself: the case's evidence items, timeline rows, parse results and evidence gaps.
/// All of it is already produced by the pipeline (or read back by the case loader); the models only look things up. A missing piece is shown
/// as unknown, never filled in.
/// </summary>
public sealed class EvidenceContext
{
    public static readonly EvidenceContext Empty = new();

    /// <summary>Absolute case folder (for the stored-copy paths in the manual verification steps); null = unknown.</summary>
    public string? CaseRoot { get; init; }
    public IReadOnlyList<EvidenceItem> Items { get; init; } = [];
    public IReadOnlyList<TimelineEvent> Timeline { get; init; } = [];
    public IReadOnlyList<ParseResult> Parsing { get; init; } = [];
    public IReadOnlyList<EvidenceGap> Gaps { get; init; } = [];
    /// <summary>Start of the controlled period of the case (scope); null = not set. Used by the EVTX completeness check (a log that starts after it wrapped).</summary>
    public DateTimeOffset? PeriodFromUtc { get; init; }
    /// <summary>End of the controlled period; null = open (the EVTX check then uses the time the channel's log was acquired).</summary>
    public DateTimeOffset? PeriodToUtc { get; init; }

    private LogAnalyzer.Dfir.Analysis.WindowsHistory? _windows;
    /// <summary>When Windows was installed and updated, from the timeline of the case; read once.</summary>
    public LogAnalyzer.Dfir.Analysis.WindowsHistory Windows => _windows ??= LogAnalyzer.Dfir.Analysis.WindowsHistory.From(Timeline, Items);

    public EvidenceItem? ItemOf(string evidenceId) => Items.FirstOrDefault(i => i.EvidenceId == evidenceId);

    /// <summary>The timeline row an evidence reference points at (same evidence item, same locator), or null.</summary>
    public TimelineEvent? EventOf(EvidenceRef r) => Timeline.FirstOrDefault(e => e.EvidenceId == r.EvidenceId && e.Locator == r.Locator);

    public ParseResult? ParseOf(string evidenceId) => Parsing.FirstOrDefault(p => p.EvidenceId == evidenceId);
}
