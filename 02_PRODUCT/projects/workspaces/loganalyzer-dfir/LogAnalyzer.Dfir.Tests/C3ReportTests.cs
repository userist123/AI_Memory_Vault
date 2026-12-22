using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class C3ReportTests
{
    private static Finding F(string id, StandardState state) => new()
    {
        FindingId = id, RuleId = "X", Title = "t", Description = "d", Classification = Classification.Direct, Confidence = Confidence.Medium,
        Verification = new FindingVerification(state, "", "", null),
    };

    [Fact]
    public void The_story_of_a_person_marks_a_contradicted_finding()
    {
        Finding[] all = [F("F-0001", StandardState.Contradicted), F("F-0002", StandardState.Supported), F("F-0003", StandardState.Rejected)];
        Assert.Contains("CONTRAZISĂ", InvestigationReportText.PeopleLine(new PersonStoryLine(null, "Stick conectat.", Severity.Low, "F-0001"), all));
        Assert.Equal("Alt fapt.", InvestigationReportText.PeopleLine(new PersonStoryLine(null, "Alt fapt.", Severity.Low, "F-0002"), all));
        Assert.EndsWith("dintre ele: F-0003", InvestigationReportText.PeopleLine(new PersonStoryLine(null, "La fel în 2 (F-0002, F-0003).", Severity.Low, "F-0002"), all));
    }
}
