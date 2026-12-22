using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Time and result limits of a detection run: what was not evaluated or not kept is said, and cancelling stops the rules.</summary>
public sealed class DetectionBudgetTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("budget-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>A clock that moves one second each time it is read.</summary>
    private sealed class TickingClock : TimeProvider
    {
        private long _now;
        public Action? OnRead { get; init; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() { OnRead?.Invoke(); return _now++; }
    }

    private static List<TimelineEvent> Events(int n) => Enumerable.Range(0, n).Select(i => new TimelineEvent
    {
        Time = Timestamp.Unknown(), Source = "EventLog:System", EventId = "1", EvidenceId = "EV-1", Locator = $"EventRecordID={i}", Summary = "s",
    }).ToList();

    private static string Rule(string id) =>
        $"title: {id}\nid: {id}\nlogsource: {{ product: windows, service: system }}\ndetection:\n  sel: {{ EventID: 1 }}\n  condition: sel\n";

    private DetectionEngine Load(params (string File, string Text)[] files)
    {
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return DetectionEngine.Load(_root);
    }

    private static List<DetectionResult> Run(DetectionEngine e, int events, DetectionBudget? budget = null, CancellationToken ct = default) =>
        e.Run(Events(events), [], _ => [], budget, ct);

    [Fact]
    public void A_rule_out_of_time_says_on_how_many_events_it_was_evaluated()
    {
        var engine = Load(("sigma/a.yml", Rule("a")));
        var results = Run(engine, 2000, new DetectionBudget { PerRule = TimeSpan.FromSeconds(2.5), Clock = new TickingClock() });
        Assert.InRange(results.Count, 1, 1999);
        var gap = Assert.Single(engine.LoadErrors);
        Assert.Equal(EvidenceStatus.Partial, gap.Status);
        Assert.Contains($"evaluată pe {LogAnalyzer.Dfir.Language.RoText.Number(results.Count)} din 2.000 de evenimente", gap.Reason);
        Assert.Contains("nu înseamnă că este curat", gap.Impact);
    }

    [Fact]
    public void Rules_not_started_within_the_total_time_each_get_a_gap()
    {
        var engine = Load(("sigma/a.yml", Rule("a")), ("sigma/b.yml", Rule("b")), ("ioc/l.csv", "type,value\nip,192.0.2.1\n"));
        Assert.Empty(Run(engine, 500, new DetectionBudget { Total = TimeSpan.Zero, Clock = new TickingClock() }));
        Assert.Equal(3, engine.LoadErrors.Count(g => g.Reason.Contains($"evaluată pe 0 din 500 de evenimente")));
    }

    [Fact]
    public void A_normal_run_reaches_no_limit_and_is_repeatable()
    {
        var engine = Load(("sigma/a.yml", Rule("a")), ("sigma/b.yml", Rule("b")));
        Assert.Equal(Run(engine, 3000), Run(engine, 3000));
        Assert.Empty(engine.LoadErrors);
    }

    [Fact]
    public void A_rule_that_matches_everything_is_capped_and_the_cut_is_stated()
    {
        var engine = Load(("sigma/a.yml", Rule("a")), ("sigma/b.yml", Rule("b")));
        Assert.Equal(10, Run(engine, 100, new DetectionBudget { MaxResultsPerRule = 10 }).Count(r => r.RuleId == "SIGMA:b"));
        Assert.Equal(2, engine.LoadErrors.Count(g => g.Reason.Contains("s-a potrivit de 100 de ori; în rezultat sunt păstrate numai primele 10")));
    }

    [Fact]
    public void Cancelling_stops_the_rules()
    {
        var engine = Load(("sigma/a.yml", Rule("a")));
        using var cts = new CancellationTokenSource();
        int reads = 0;
        var budget = new DetectionBudget { Clock = new TickingClock { OnRead = () => { if (++reads == 4) cts.Cancel(); } } };
        Assert.ThrowsAny<OperationCanceledException>(() => Run(engine, 100_000, budget, cts.Token));
        Assert.True(reads < 20, reads.ToString());
    }

    [Fact]
    public void A_YARA_rule_out_of_time_says_on_how_many_files()
    {
        var engine = Load(("yara/r.yar", "rule r { strings: $a = \"x\" condition: $a }"));
        var files = Enumerable.Range(0, 10).Select(i => new EvidenceItem
        {
            EvidenceId = $"EV-{i}", CaseId = "C-1", Source = "Import", SourceType = "file", OriginalName = $"f{i}", StoredPath = $"f{i}", Sha256 = "00", Size = 1,
        }).ToList();
        var results = engine.Run([], files, _ => "x"u8.ToArray(), new DetectionBudget { PerRule = TimeSpan.FromSeconds(6), Clock = new TickingClock() });
        Assert.InRange(results.Count, 1, 9);
        Assert.Contains($"evaluată pe {results.Count} din 10 fișiere", Assert.Single(engine.LoadErrors).Reason);
    }

    [Fact]
    public void Two_different_rules_under_one_id_are_said()
    {
        var engine = Load(("sigma/a.yml", Rule("same")), ("sigma/b.yml", Rule("same") + "level: low\n"));
        var gap = Assert.Single(engine.LoadErrors);
        Assert.Contains("a.yml", gap.Reason);
        Assert.Contains("b.yml", gap.Reason);
    }
}
