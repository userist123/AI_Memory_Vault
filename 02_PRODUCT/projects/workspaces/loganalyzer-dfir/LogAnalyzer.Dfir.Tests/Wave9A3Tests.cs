using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 9, A3: the investigation report as a document.</summary>
public sealed class Wave9A3Tests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-w9a3-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Print(InvestigationResult r, LogAnalyzer.Dfir.Privacy.PiiMasker? masker = null)
    {
        string text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { InvestigationReportPdf.Write(r, Path.Combine(_root, "r.pdf"), "Investigator", masker: masker); }
        finally { InvestigationReportPdf.TextObserver.Value = null; }
        return text;
    }

    private InvestigationResult Case(int findings, string id = "W9A3")
    {
        var ws = LogAnalyzer.Dfir.Case.CaseWorkspace.Create(Path.Combine(_root, "case"), new CaseInfo { CaseId = id, Name = "Test", Host = "LAB-PC", Timezone = "UTC", Scope = TestScopes.Valid() });
        var src = Path.Combine(_root, "proba.bin");
        File.WriteAllText(src, "x");
        InvestigationPipeline.Import(ws, [src]);
        var item = ws.LoadEvidence()[0];
        var r = new InvestigationResult { Case = ws };
        for (int i = 1; i <= findings; i++)
        {
            var f = new Finding
            {
                FindingId = $"F-{2000 + i}", RuleId = "TEST-RULE", Title = $"Titlu {i}", Description = "d", Severity = Severity.High, Classification = Classification.Direct,
                Confidence = Confidence.High, ClassificationReason = $"motiv {i}", FirstSeenUtc = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(i),
                SupportingEvidence = [new EvidenceRef(item.EvidenceId, $"line={i}", "rând", item.Sha256)],
            };
            f.ContradictingEvidence.Add($"contradicția numărul {i};");
            f.Limitations.Add($"limita proprie {i};");
            r.Findings.Add(f);
        }
        return r;
    }

    [Fact]
    public void Beyond_fifty_groups_every_contradiction_and_limit_is_still_printed()
    {
        var text = Print(Case(70));
        for (int i = 1; i <= 70; i++)
        {
            Assert.Contains($"contradicția numărul {i};", text);
            Assert.Contains($"limita proprie {i};", text);
            Assert.Contains($"Pentru specialiști: F-{2000 + i} ·", text);   // the card the checklist points to
        }
        Assert.DoesNotContain("nu sunt afișate aici în întregime", text);
    }

    [Fact]
    public void Four_hundred_findings_report_is_produced()
    {
        var r = Case(400);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Print(r);
        sw.Stop();
        var pdf = File.ReadAllBytes(Path.Combine(_root, "r.pdf"));
        var pages = System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]").Count;
        output.WriteLine($"400 findings: {pages} pages, {sw.Elapsed.TotalSeconds:F1} s");
    }
}
