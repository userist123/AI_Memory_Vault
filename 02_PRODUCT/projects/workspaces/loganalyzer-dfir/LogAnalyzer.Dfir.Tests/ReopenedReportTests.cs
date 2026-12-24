using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Tests.Demo;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The report made after a case is reopened from disk says what the report of the analysis said (demonstration case).</summary>
public sealed class ReopenedReportTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_reopened_" + Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_dir);
        DemoFixture.Delete(_dir + "_out");
    }

    private string Print(InvestigationResult r)
    {
        Directory.CreateDirectory(_dir + "_out");
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        InvestigationReportPdf.Write(r, Path.Combine(_dir + "_out", Guid.NewGuid().ToString("N") + ".pdf"), "investigator");
        InvestigationReportPdf.TextObserver.Value = null;
        return text;
    }

    [Fact]
    public void The_reopened_case_prints_the_same_lines_as_the_analysis()
    {
        var made = DemoPackage.Write(_dir);
        var before = Print(made).Split('\n');
        var loaded = CaseLoader.Open(made.Case.Root, recheck: false).Case!;
        var after = Print(loaded.Result).Split('\n');
        var lost = before.Except(after).ToList();
        var added = after.Except(before).ToList();
        foreach (var l in lost) output.WriteLine("LOST  " + l);
        foreach (var l in added) output.WriteLine("ADDED " + l);
        Assert.Empty(lost);
        Assert.Empty(added);
        Assert.Equal(before, after);   // same lines, same order, none twice
        var home = HomeBuilder.Build(made, made.Case);
        var reopenedHome = loaded.Home;
        Assert.Equal((home.AttentionLabel, home.Problem, home.Seriousness, home.Found, home.CoverageLine),
                     (reopenedHome.AttentionLabel, reopenedHome.Problem, reopenedHome.Seriousness, reopenedHome.Found, reopenedHome.CoverageLine));
        Assert.Equal(home.NextSteps, reopenedHome.NextSteps);
    }

    [Theory]
    [InlineData(null, "lipsește")]
    [InlineData("[{", "nu a putut fi citită")]
    [InlineData("{}", "nu a putut fi citită")]
    [InlineData("{\"schema_version\":\"9.0\"}", "nu a putut fi citită")]
    [InlineData("chains-null", "nu a putut fi citită")]
    [InlineData("jump-source", "nu a putut fi citită")]
    [InlineData("cut", "numai 0 din 3000")]
    public void A_missing_damaged_or_cut_policy_file_is_said_never_an_empty_timeline(string? saved, string said)
    {
        var made = DemoPackage.Write(_dir);
        var path = Path.Combine(made.Case.Root, "Analysis", "policy_timeline.json");
        var real = File.ReadAllText(path);
        File.SetAttributes(path, FileAttributes.Normal);
        string Edit(Action<System.Text.Json.Nodes.JsonObject> change)
        {
            var o = System.Text.Json.Nodes.JsonNode.Parse(real)!.AsObject();
            change(o);
            return o.ToJsonString();
        }
        if (saved is null) File.Delete(path);
        else File.WriteAllText(path, saved switch
        {
            "chains-null" => Edit(o => o["Chains"] = new System.Text.Json.Nodes.JsonArray((System.Text.Json.Nodes.JsonNode?)null)),
            "jump-source" => Edit(o => o["ClockJumps"] = System.Text.Json.Nodes.JsonNode.Parse("[{\"Source\":\"x\"}]")),
            "cut" => Edit(o => o["ApplicationsTotal"] = 3000),
            _ => saved,
        });
        var r = CaseLoader.Open(made.Case.Root, recheck: false).Case!.Result;
        Assert.Null(r.PolicyTimeline);
        Assert.Contains(said, r.PolicyTimelineNotKept);
        Assert.Equal(r.PolicyTimelineNotKept, r.PolicyTimelineLine);
        var notes = string.Join("\n", CaseLoader.Open(made.Case.Root, recheck: false).Case!.Notes);
        Assert.DoesNotContain("LineNumber", notes);   // no English message of the JSON reader on the page
    }

    [Fact]
    public void The_policy_timeline_is_read_back_as_the_analysis_made_it()
    {
        var made = DemoPackage.Write(_dir);
        Assert.NotNull(made.PolicyTimeline);
        var r = CaseLoader.Open(made.Case.Root, recheck: false).Case!.Result;
        Assert.Equal("", r.PolicyTimelineNotKept);
        Assert.NotNull(r.PolicyTimeline);
        Assert.Equal(made.PolicyTimelineLine, r.PolicyTimelineLine);
        Assert.Equal(PolicyTimelineReport.Lines(made.PolicyTimeline!), PolicyTimelineReport.Lines(r.PolicyTimeline!));
    }
}
