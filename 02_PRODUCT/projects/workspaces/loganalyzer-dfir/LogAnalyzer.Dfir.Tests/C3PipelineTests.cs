using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class C3PipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("c3pipe_").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void Rules_of_a_package_that_disappeared_are_said_as_a_gap()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "ti", TestScopes.Valid());
        var active = new ActiveThreatIntel(Path.Combine(_dir, "gone"), "pkg", 2, "");
        var r = new InvestigationPipeline { ThreatIntel = active }.Run(ws, CollectionProfile.Quick, collect: false);
        var gap = Assert.Single(r.Gaps, g => g.Artifact == "Pachetul de informații despre amenințări");
        Assert.Contains("nu au fost aplicate", gap.Impact);
    }
}

public sealed class C3TimingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("c3time_").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private sealed class Lines : IProgress<string>
    {
        public List<string> All { get; } = [];
        public void Report(string value) => All.Add(value);
    }

    [Fact]
    public void Only_a_phase_longer_than_one_second_gets_its_time()
    {
        var now = TimeSpan.Zero;
        var lines = new Lines();
        var t = new PhaseTimes(lines, () => now);
        t.Report("Corelare"); now += TimeSpan.FromSeconds(5.5);
        t.Report("Verificare"); now += TimeSpan.FromMilliseconds(200);
        t.Finish();
        Assert.Equal(["Corelare", "Durată: 5,5 s pentru „Corelare”", "Verificare"], lines.All);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_second_analysis_does_not_hash_the_old_timeline_for_every_parsed_item(int files)
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "h" + files, TestScopes.Valid());
        var inputs = Enumerable.Range(0, files).Select(i => Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, $"u{files}_{i}")).FullName, "ConsoleHost_history.txt")).ToList();
        foreach (var f in inputs) File.WriteAllText(f, "whoami\n" + f + "\n");
        InvestigationPipeline.Import(ws, inputs);
        var pipeline = new InvestigationPipeline();
        pipeline.Run(ws, CollectionProfile.Quick, collect: false);
        pipeline.Run(ws, CollectionProfile.Quick, collect: false);
        var parsed = File.ReadAllLines(ws.CustodyJsonlPath).Select(l => System.Text.Json.Nodes.JsonNode.Parse(l)!.AsObject())
            .Where(o => o["action"]?.GetValue<string>() == "parsed" && o["to"]?.GetValue<string>() == "Analysis/timeline.csv").ToList();
        Assert.True(parsed.Count >= 2 * files, parsed.Count + " " + File.ReadAllLines(ws.CustodyJsonlPath)[0]);
        Assert.All(parsed, o => Assert.Equal("", o["sha256"]?.GetValue<string>() ?? ""));
    }
}
