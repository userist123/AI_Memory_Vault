using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Home;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What the Home page says about an open case is Romanian with right agreement: no state codes, no class names.</summary>
public sealed class HomeWordsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_words_" + Guid.NewGuid().ToString("N"));
    public void Dispose() => DemoFixture.Delete(_dir);

    private static readonly string[] Codes = ["COLLECTED", "NOT_", "VALIDATED", "TESTED", "(HIGH)", "(MEDIUM)", "Collector", "AirGapFacts", "UNAVAILABLE", "PARTIAL"];

    [Fact]
    public void The_demonstration_case_is_told_without_codes_or_class_names()
    {
        var r = DemoPackage.Write(_dir);
        var home = HomeBuilder.Build(r, r.Case);
        var all = new List<string> { home.AttentionLabel, home.Problem, home.Seriousness, home.Found, home.CoverageLine };
        all.AddRange(home.NextSteps);
        all.AddRange(CoverageStory.Lines(home.Coverage));
        all.AddRange(home.Coverage.Rows.SelectMany(x => new[] { x.StateLabel, x.Reason, x.ParserStatusLabel }));
        foreach (var code in Codes) Assert.DoesNotContain(all, t => t.Contains(code, StringComparison.Ordinal));
        Assert.Contains("5 ridicate, 5 medii", home.Found);   // the demonstration is not declared classified: what concerns the removable medium is of medium severity
        Assert.Contains("1 familie pe care aplicația nu o citește", home.CoverageLine);
        Assert.Contains("din 21 de familii de surse", home.CoverageLine);
        Assert.Contains(CoverageStory.Lines(home.Coverage), l => l.StartsWith("Ce înseamnă:", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_collection_is_said_with_the_name_of_the_source()
    {
        var m = CoverageMatrix.Build(new CoverageInputs([], [], [new CollectorRun("EventLogCollector", EvidenceStatus.Failed, 0, "acces refuzat")], [],
            Windows.Parsers.WindowsParsers.Registry.Descriptors));
        var evtx = m.Rows.Single(x => x.FamilyId == "evtx");
        Assert.Equal("colectarea nu a reușit: jurnalele Windows: a eșuat (acces refuzat)", evtx.Reason);
    }

    [Fact]
    public void A_case_with_nothing_read_says_so()
    {
        var lines = CoverageStory.Lines(CoverageMatrix.Unknown(Windows.Parsers.WindowsParsers.Registry.Descriptors));
        Assert.Contains("Nu se știe ce s-a citit", Assert.Single(lines));
    }
}
