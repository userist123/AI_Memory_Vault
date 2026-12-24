using System.Text.Json;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A reopened case shows the detections of its run, or says they are not there; never "no match" for what was not read.</summary>
public sealed class ReopenedDetectionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_rd_{Guid.NewGuid():N}");
    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private (string Root, string Analysis) Case()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "det", TestScopes.Valid());
        var analysis = Path.Combine(ws.Root, "Analysis");
        Directory.CreateDirectory(analysis);
        File.WriteAllText(Path.Combine(analysis, "findings.json"), "{\"schemaVersion\":\"2.0\",\"Findings\":[],\"Gaps\":[],\"Collection\":[]}");
        return (ws.Root, analysis);
    }

    private static InvestigationResult Open(string root) => CaseLoader.Open(root, recheck: false).Case!.Result;

    [Fact]
    public void Detections_and_rules_are_read_back()
    {
        var (root, analysis) = Case();
        File.WriteAllText(Path.Combine(analysis, "detections.json"), JsonSerializer.Serialize(new[] { new DetectionResult("SIGMA:a", "1", "AB", DetectionKind.Sigma, "t", "EV-1",
            "EventRecordID=1", "CD", "m", Classification.Direct, Confidence.High, "x") }));
        File.WriteAllText(Path.Combine(analysis, "rules.json"), JsonSerializer.Serialize(new[] { new DetectionRule("SIGMA:a", "1", DetectionKind.Sigma, "t", "AB", "a.yml") }));
        File.WriteAllText(Path.Combine(analysis, "rules_not_checked.json"), "[]");
        var r = Open(root);
        Assert.Equal("", r.DetectionsNotKept);
        Assert.Equal(("SIGMA:a", 1, 0), (Assert.Single(r.Detections).RuleId, r.RulesUsed.Count, r.RulesNotCheckable!.Count));
    }

    [Theory]
    [InlineData(null, "nu au fost păstrate în acest caz")]
    [InlineData("[{", "nu au putut fi citite")]
    [InlineData("[null]", "nu au putut fi citite")]
    [InlineData("[{\"RuleId\":\"x\"}]", "nu au putut fi citite")]
    public void Without_readable_files_the_report_does_not_say_no_match(string? detections, string said)
    {
        var (root, analysis) = Case();
        if (detections is not null)
        {
            File.WriteAllText(Path.Combine(analysis, "detections.json"), detections);
            File.WriteAllText(Path.Combine(analysis, "rules.json"), "[]");
        }
        var line = Assert.Single(InvestigationReportText.DetectionStatusLines(Open(root)));
        Assert.Contains(said, line);
        Assert.DoesNotContain("Nicio potrivire", line);
    }

    [Fact]
    public void The_report_says_how_much_is_not_printed_and_what_had_nothing_to_check()
    {
        Assert.Null(InvestigationReportText.OmittedRulesText(Enumerable.Repeat(1, 25).ToList()));
        Assert.Contains("(4 potriviri)", InvestigationReportText.OmittedRulesText(Enumerable.Repeat(2, 27).ToList()));
        Assert.Contains("Niciuna dintre cele 3 reguli", InvestigationReportText.DetectionsNoneText(3, 3));
        Assert.Contains("2 reguli aplicate; alte 1", InvestigationReportText.DetectionsNoneText(3, 1));
        Assert.DoesNotContain("Nicio potrivire", InvestigationReportText.DetectionsNoneText(0));
    }
}
