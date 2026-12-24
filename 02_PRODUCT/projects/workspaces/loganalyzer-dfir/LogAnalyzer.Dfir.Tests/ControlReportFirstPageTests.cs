using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The control report as a department head reads it: page 1 says who does what by when, and the source block never reassures when the logs are partial.</summary>
public sealed class ControlReportFirstPageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static StationFacts Facts(int logDays, bool cleared = false)
    {
        var f = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-90), PeriodEndUtc = Now, IsAdministrator = true };
        foreach (var ch in new[] { "Security", "System" }) f.Coverage.Add(new ChannelCoverage(ch, Now.AddDays(-logDays), 10, true, ""));
        if (cleared) f.Logs.Add(new LogFact("Security", 1102, Now.AddDays(-2), 1, "", new Dictionary<string, string>()));
        return f;
    }

    [Fact]
    public void The_source_block_reassures_only_when_nothing_limits_the_sources()
    {
        Assert.Equal(("Niciun gol raportat; toate sursele au fost citite.", false), Assert.Single(ControlReportPdf.SourceLines(Facts(100))));
        var partial = ControlReportPdf.SourceLines(Facts(8, cleared: true));
        Assert.All(partial, l => Assert.True(l.Warn));
        Assert.Contains(partial, l => l.Text.Contains("8 din cele 90 de zile"));
        Assert.Contains(partial, l => l.Text.Contains("șterse"));
        Assert.DoesNotContain(partial, l => l.Text.Contains("toate sursele au fost citite"));
    }

    [Fact]
    public void Page_one_says_who_does_what_by_when_and_invents_nothing()
    {
        var today = new DateOnly(2026, 12, 22);
        Assert.Contains("nu sunt stabilite", Assert.Single(ControlReportPdf.MeasuresSummary(null, today)));
        Assert.Equal("Nicio neconformitate deschisă.", Assert.Single(ControlReportPdf.MeasuresSummary([], today)));

        var actions = new List<CorrectiveAction>
        {
            new() { CheckId = "P01", Title = "a", OpenedUtc = Now, Measure = "m", Responsible = "Administrator", Deadline = "20.01.2027" },
            new() { CheckId = "P02", Title = "b", OpenedUtc = Now, Measure = "m", Responsible = "Administrator", Deadline = "20.02.2027" },
        };
        var lines = ControlReportPdf.MeasuresSummary(actions, today);
        Assert.Contains("toate cu măsură, responsabil și termen", lines[0]);
        Assert.Contains("Responsabili: Administrator (2).", lines);
        Assert.Contains(lines, l => l.Contains("20.01.2027") && l.Contains("20.02.2027"));

        actions[1].Responsible = "";
        Assert.Contains("fără măsură, responsabil sau termen complet: 1", ControlReportPdf.MeasuresSummary(actions, today)[0]);
    }
}
