using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class C3PipelineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("c3pipe_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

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
