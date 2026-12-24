using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Verification;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R19B-3: the findings are numbered again at every analysis. When the program stops after the findings of a new analysis were written and before their verification, the case holds the verdicts of
/// the analysis before: joined by the number alone, the finding about AnyDesk was printed with the verdict of the one about TeamViewer.
/// </summary>
public sealed class VerdictsOfAnotherAnalysisTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_verdicts_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_dir);
    }

    private sealed class AtStep(string step, Action then) : IProgress<string>
    {
        public bool Reached { get; private set; }
        public void Report(string value)
        {
            if (Reached || !value.StartsWith(step, StringComparison.Ordinal)) return;
            Reached = true;
            then();
        }
    }

    private void Import(CaseWorkspace ws, string name, string text)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, name), text);
        InvestigationPipeline.Import(ws, [Path.Combine(_dir, name)]);
    }

    private static InvestigationResult Run(CaseWorkspace ws, IProgress<string>? progress = null) =>
        new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, progress, default, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister());

    private CaseWorkspace WithTeamViewer()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cazuri"), "verdicte", TestScopes.Valid());
        Import(ws, "Connections_incoming.txt", "734561208\tPC-CASA\t11-11-2026 08:10:00\t11-11-2026 08:40:00\tuser\tRemoteControl\t{0a1b2c3d-0000-4000-8000-000000000001}\r\n");
        return ws;
    }

    [Fact]
    public void A_verdict_is_given_only_to_the_finding_it_was_made_for()
    {
        var ws = WithTeamViewer();
        Run(ws);
        Import(ws, "connection_trace.txt", "Incoming    2026-11-11, 11:05    User    512884301    512884301\r\n");
        var copy = Path.Combine(_dir, "ramas");
        var kill = new AtStep("Verificare", () =>
        {
            foreach (var f in Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(copy, Path.GetRelativePath(ws.Root, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
        });
        Run(ws, kill);
        Assert.True(kill.Reached);

        var before = VerificationReport.Read(Path.Combine(copy, "Analysis", VerificationReport.FileName))!;
        var opened = CaseLoader.Open(copy).Case!;
        var r = opened.Result;
        bool Made(Finding f, FindingVerdict v) => v.FindingId == f.FindingId && v.RuleId == f.RuleId && v.Title == f.Title;
        var others = r.Findings.Where(f => before.Findings.Any(v => v.FindingId == f.FindingId) && !before.Findings.Any(v => Made(f, v))).ToList();
        Assert.NotEmpty(others);   // the numbers moved: this is the state the test is about
        foreach (var f in r.Findings)
            if (before.Findings.FirstOrDefault(v => Made(f, v)) is { } own) Assert.Equal(own.Verdict, f.Verification.State);
            else
            {
                Assert.Equal(StandardState.NotAssessed, f.Verification.State);
                Assert.Contains("neverificată", f.Verification.Reason);
            }

        // page 1 and the first screen count the same verdicts as the cards of the findings
        foreach (var state in VerificationReport.VerdictOrder)
            Assert.Equal(r.Findings.Count(f => f.Verification.State == state), r.Verification!.Counts.GetValueOrDefault(state.ToSpec()));
        Assert.All(r.Verification!.Findings, v => Assert.Contains(r.Findings, f => Made(f, v)));
        Assert.Contains(opened.Notes, n => n.Contains("verificarea automată", StringComparison.OrdinalIgnoreCase) && n.Contains("altei analize", StringComparison.Ordinal));
    }

    [Fact]
    public void A_case_whose_analysis_ended_keeps_every_verdict_after_reopening()
    {
        var ws = WithTeamViewer();
        Import(ws, "connection_trace.txt", "Incoming    2026-11-11, 11:05    User    512884301    512884301\r\n");
        var made = Run(ws);
        var opened = CaseLoader.Open(ws.Root).Case!;
        Assert.NotEmpty(made.Findings);
        Assert.Equal(made.Findings.Select(f => (f.FindingId, f.Verification.State, f.Verification.Reason)), opened.Result.Findings.Select(f => (f.FindingId, f.Verification.State, f.Verification.Reason)));
        Assert.Equal(made.Verification!.Counts, opened.Result.Verification!.Counts);
        Assert.DoesNotContain(opened.Notes, n => n.Contains("altei analize", StringComparison.Ordinal));
    }
}
