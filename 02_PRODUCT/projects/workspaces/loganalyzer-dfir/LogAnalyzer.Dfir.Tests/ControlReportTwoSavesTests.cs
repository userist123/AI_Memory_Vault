using System.Diagnostics;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Saving the same control twice never rewrites a registered file (review Z2-2).</summary>
public class ControlReportTwoSavesTests
{
    private static ControlReport Report(DateTimeOffset at)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30) } };
        r.Checks.Add(new ControlCheck("P01", "Parole", "Lungimea parolei", ControlStatus.Neconform, "prea scurtă", [], ""));
        return r;
    }

    private static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static string? Text(string pdf)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("pdftotext")
            {
                ArgumentList = { "-enc", "UTF-8", "-layout", pdf, "-" }, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8,   // the one of Git for Windows writes Latin-1 by default
            })!;
            var text = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        }
        catch (System.ComponentModel.Win32Exception) { return null; }   // no pdftotext on this machine: the printed lines are checked through the observer
    }

    [Fact]
    public void A_second_save_writes_new_files_and_the_case_still_verifies()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-two-saves-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = CaseWorkspace.Create(root, new CaseInfo { CaseId = "CASE-CTRL", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });
            var now = DateTimeOffset.UtcNow;
            ControlReportPdf.SaveToCase(Report(now.AddDays(-30)), ws, "inspector");
            var previous = Assert.Single(ControlArchive.List(root, out _));

            var report = Report(now);
            var actions = CorrectiveActions.Plan(report.Checks, now, previous);
            var comparison = ControlComparison.Compare(previous, report.Checks);
            void Fill(string measure) { foreach (var a in actions) { a.Measure = measure; a.Responsible = "responsabil"; a.Deadline = "31.12.2099"; } }

            Fill("prima măsură");
            var (json1, pdf1) = ControlReportPdf.SaveToCase(report, ws, "inspector", actions: actions, comparison: comparison);
            var folder = Path.GetDirectoryName(pdf1)!;
            var first = Directory.GetFiles(folder).ToDictionary(f => f, Sha);

            Fill("a doua măsură");
            var printed = new List<string>();
            ControlReportPdf.TextObserver.Value = printed.Add;
            var (json2, pdf2) = ControlReportPdf.SaveToCase(report, ws, "inspector", actions: actions, comparison: comparison);
            ControlReportPdf.TextObserver.Value = null;

            Assert.NotEqual(pdf1, pdf2);
            Assert.NotEqual(json1, json2);
            Assert.EndsWith("_2.pdf", pdf2);
            foreach (var (file, sha) in first) Assert.Equal(sha, Sha(file));
            Assert.Contains(printed, t => t.StartsWith("Versiunea 2 ", StringComparison.Ordinal) && t.Contains(Path.GetFileName(pdf1)));

            var check = ws.Recheck();
            Assert.Equal((RecheckVerdict.Valid, 0, 0), (check.Verdict, check.ModifiedCount, check.OutputsModifiedCount));

            // the next control takes the latest measures of this one, and this control is listed once
            var list = ControlArchive.List(root, out var problems);
            Assert.Empty(problems);
            Assert.Equal(2, list.Count);
            Assert.Equal("a doua măsură", Assert.Single(list[0].Actions!).Measure);

            if (Text(pdf2) is { } text)
            {
                Assert.Contains("a doua măsură", text);
                Assert.Contains("Versiunea 2", text);
                Assert.Contains("1 neschimbată", text);                       // 3e: against the previous control, not against itself
                Assert.Contains(ReportClock.Day(previous.CollectedUtc), text);
                Assert.DoesNotContain("1 modificate", text);
                Assert.DoesNotContain("probele de încredere? NU", text);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
        }
    }
}
