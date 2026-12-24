using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The report of a reopened case has the checks for hidden traces of its analysis, or says that they are not there; it never drops them silently.</summary>
public sealed class ReopenedAntiForensicsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_ra_{Guid.NewGuid():N}");
    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private InvestigationResult Reopen(string? saved)
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "urme", TestScopes.Valid());
        var analysis = Path.Combine(ws.Root, "Analysis");
        Directory.CreateDirectory(analysis);
        File.WriteAllText(Path.Combine(analysis, "findings.json"), "{\"schemaVersion\":\"2.0\",\"Findings\":[],\"Gaps\":[],\"Collection\":[]}");
        if (saved is not null) File.WriteAllText(Path.Combine(analysis, "anti_forensics.json"), saved);
        return CaseLoader.Open(ws.Root, recheck: false).Case!.Result;
    }

    private static ReportSummary Page1(InvestigationResult r) => InvestigationReportText.Summarize(r, ReportIntegrity.Check(r));

    [Fact]
    public void The_checks_of_the_analysis_are_read_back_as_they_were_saved()
    {
        AntiForensicCheck[] made =
        [
            new("AF1", "Ștergerea jurnalelor", "T1070.001", AntiForensicResult.Detected, "1102 în Security", [new EvidenceRef("EV-1", "EventRecordID=9", "Jurnal golit")]) { Plain = "Jurnalul de securitate a fost golit." },
            new("AF2", "Ora schimbată", "T1070.006", AntiForensicResult.Undetermined, "sursa lipsește", []),
        ];
        // written exactly as the analysis writes it
        var r = Reopen(JsonSerializer.Serialize(made.ToList(), new JsonSerializerOptions { WriteIndented = true }));
        Assert.Equal("", r.AntiForensicsNotKept);
        Assert.Equal(JsonSerializer.Serialize(made), JsonSerializer.Serialize(r.AntiForensics));
        var page = Page1(r);
        Assert.Contains("O urmă poate arăta ascundere sau ștergere: Ștergerea jurnalelor. Nu dovedește singură intenția.", page.Serious);   // it names the trace (P3-18)
        Assert.Contains(page.NotChecked, s => s.Contains("ascundere a urmelor", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "nu au fost păstrate în acest caz")]
    [InlineData("[{", "nu au putut fi citite")]
    [InlineData("[null]", "nu au putut fi citite")]
    [InlineData("[{\"Id\":\"AF1\",\"Technique\":\"x\",\"Attack\":\"\",\"Result\":7,\"Reason\":\"\",\"Evidence\":[]}]", "nu au putut fi citite")]
    [InlineData("[{\"Id\":\"AF1\",\"Technique\":\"x\",\"Attack\":\"\",\"Result\":0,\"Reason\":\"\"}]", "nu au putut fi citite")]
    public void What_cannot_be_read_back_is_said_on_page_one(string? saved, string said)
    {
        var r = Reopen(saved);
        Assert.Empty(r.AntiForensics);
        Assert.Contains(said, r.AntiForensicsNotKept);
        Assert.Contains(r.AntiForensicsNotKept, Page1(r).NotChecked);
    }

    [Fact]
    public void The_policy_timeline_that_is_not_read_back_is_not_called_never_calculated()
    {
        var r = Reopen("[]");
        Assert.DoesNotContain("nu a fost calculată", r.PolicyTimelineLine);
        Assert.Contains("Analysis/policy_timeline.json", r.PolicyTimelineLine);
    }
}
