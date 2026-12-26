using System.Text;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>R31-3: the report of a case that another version analysed says so, masked or not; its footer names only the version that writes it.</summary>
[Collection("PlainStory.CurrentPersonOf")]
public sealed class AnalysisVersionLineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_version_line_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_dir);
    }

    private const string Now = DfirInfo.ApplicationVersion;

    /// <summary>A case analysed by this version, then recorded as analysed by <paramref name="version"/> (the last run is the one whose results the case holds), and opened again.</summary>
    private InvestigationResult Opened(string? version)
    {
        var ws = CaseWorkspace.Create(Path.Combine(_dir, "caz"), new CaseInfo
        {
            CaseId = "CAZ-VERSIUNE", Name = "Verificare", Host = "LAB-WS02", User = "", Investigator = "", Timezone = "GTB Standard Time", CreatedAtUtc = new DateTimeOffset(2026, 11, 12, 8, 0, 0, TimeSpan.Zero), Scope = TestScopes.Valid(),
        });
        var made = new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: "GTB Standard Time");
        if (version is not null)
        {
            var m = AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, made.Findings, [], [], 0, "COMPLETE", "1.0");
            m.ApplicationVersion = version;
            AnalysisRuns.Record(ws, m);
        }
        var opened = CaseLoader.Open(ws.Root, recheck: false);
        Assert.True(opened.Case is not null, opened.RefusedReason);
        return opened.Case!.Result;
    }

    private string Printed(InvestigationResult r, bool masked, ReportAudience audience)
    {
        var all = new StringBuilder();
        InvestigationReportPdf.TextObserver.Value = t => all.AppendLine(t);
        InvestigationReportPdf.Write(r, Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf"), "operator", audience: audience, masker: masked ? InvestigationMasking.MaskerFor(r, "operator") : null);
        InvestigationReportPdf.TextObserver.Value = null;
        return all.ToString();
    }

    private static string[] About(string text) => text.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("Analiza a fost făcută cu LogAnalyzer", StringComparison.Ordinal)).ToArray();

    [Theory]
    [InlineData("1.0.0", "Analiza a fost făcută cu LogAnalyzer 1.0.0, iar raportul este scris cu LogAnalyzer " + Now + ". Ce caută în plus versiunea " + Now + " nu a fost încă căutat în probele acestui caz. Este nevoie de „Reanalizează cazul deschis”, iar pentru unele urme și de o colectare nouă.")]
    [InlineData("99.0.0", "Analiza a fost făcută cu LogAnalyzer 99.0.0, iar raportul este scris cu o versiune mai veche, LogAnalyzer " + Now + ".")]
    [InlineData("x\n\u202Ey", "Analiza a fost făcută cu LogAnalyzer x\\u000A\\u202Ey, iar raportul este scris cu LogAnalyzer " + Now + ".")]
    public void The_report_of_a_case_analysed_by_another_version_says_which(string version, string line)
    {
        var r = Opened(version);
        foreach (var audience in Enum.GetValues<ReportAudience>())
            foreach (var masked in new[] { false, true })
                Assert.Equal([line], About(Printed(r, masked, audience)));
    }

    [Fact]
    public void Nothing_is_said_when_the_versions_are_the_same() => Assert.Empty(About(Printed(Opened(null), masked: false, ReportAudience.Everything)));
}
