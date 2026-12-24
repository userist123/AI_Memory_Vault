namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// Limits of one detection run. The defaults are far above a normal run (measured: see docs/dfir/DETECTION.md); when one is reached, the run
/// says in a gap how much was evaluated or kept, so a partial result is never read as "clean".
/// </summary>
public sealed record DetectionBudget
{
    public static readonly DetectionBudget Default = new();

    /// <summary>Total time of one rule (one rule set for IOC) over all events or files.</summary>
    public TimeSpan PerRule { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Time of the whole run.</summary>
    public TimeSpan Total { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>Matches of one Sigma rule kept in the result.</summary>
    public int MaxResultsPerRule { get; init; } = 50_000;
    /// <summary>Sigma and IOC matches kept in the result, all rules together.</summary>
    public int MaxResults { get; init; } = 200_000;
    /// <summary>Base-rule matches handed to the correlations.</summary>
    public int MaxCorrelationMatches { get; init; } = 1_000_000;
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>The time of one rule inside a run. <see cref="Expired"/> also observes the cancellation token.</summary>
internal sealed class RuleMeter(DetectionBudget budget, long runStart, CancellationToken ct)
{
    private long _ruleStart = budget.Clock.GetTimestamp();
    private TimeSpan _used;

    /// <summary>Why the rule was stopped; null while it may go on.</summary>
    public string? Stopped { get; private set; }
    /// <summary>Events or files the rule was evaluated on.</summary>
    public int Evaluated { get; set; }

    /// <summary>Starts counting the rule's time again (YARA: a rule runs in slices, one per file).</summary>
    public void Resume() => _ruleStart = budget.Clock.GetTimestamp();
    public void Pause() => _used += budget.Clock.GetElapsedTime(_ruleStart);

    public bool Expired()
    {
        ct.ThrowIfCancellationRequested();
        if (Stopped is not null) return true;
        var now = budget.Clock.GetTimestamp();
        if (budget.Clock.GetElapsedTime(runStart, now) > budget.Total) Stopped = $"limita de timp a întregii rulări ({Span(budget.Total)})";
        else if (_used + budget.Clock.GetElapsedTime(_ruleStart, now) > budget.PerRule) Stopped = $"limita de timp a unei reguli ({Span(budget.PerRule)})";
        return Stopped is not null;
    }

    private static string Span(TimeSpan t) => t.TotalMinutes >= 1 ? $"{LogAnalyzer.Dfir.Language.RoText.Number(t.TotalMinutes, "0.#")} min" : $"{LogAnalyzer.Dfir.Language.RoText.Number(t.TotalSeconds, "0.###")} s";
}
