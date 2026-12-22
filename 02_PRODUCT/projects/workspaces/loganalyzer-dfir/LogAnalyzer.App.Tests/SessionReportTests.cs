using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Audit 2026-12-22: the session reports state only what this run established.</summary>
public sealed class SessionReportTests
{
    private static string Html(string hashes, int rows, int? total = null)
    {
        var timeline = Enumerable.Range(0, rows).Select(i => new TimelineItem { Timestamp = DateTime.UtcNow, Description = "rand-" + i }).ToList();
        var path = Path.Combine(Path.GetTempPath(), "la-session-" + Guid.NewGuid().ToString("N") + ".html");
        try
        {
            HtmlReportService.GenerateReport(path, new List<DetectedIssue>(), timeline, hashes, 0, 0, 0, "analist", total);
            return File.ReadAllText(path);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void AssertNoClaim(string text)
    {
        foreach (var word in new[] { "confirmat", "OFICIAL", "Oficial", "SECURIZATE", "VERIFIED", "Fără fișiere externe modificate" })
            Assert.DoesNotContain(word, text);
    }

    [Fact]
    public void Without_hashes_the_report_says_unverified_and_claims_nothing()
    {
        var html = Html("", 1);
        Assert.Contains("Neverificat", System.Net.WebUtility.HtmlDecode(html));
        AssertNoClaim(System.Net.WebUtility.HtmlDecode(html));
        Assert.Contains("Nu este raportul cazului", System.Net.WebUtility.HtmlDecode(html));
    }

    [Fact]
    public void With_hashes_the_report_lists_them_and_says_they_were_not_checked_again()
    {
        var html = System.Net.WebUtility.HtmlDecode(Html("[SHA-256] abc123  |  a.evtx", 1));
        Assert.Contains("[SHA-256] abc123", html);
        Assert.Contains("Nu au fost verificate din nou", html);
        AssertNoClaim(html);
    }

    [Fact]
    public void A_cut_timeline_says_how_many_of_how_many_are_shown()
    {
        var html = System.Net.WebUtility.HtmlDecode(Html("", 500, 1234));
        Assert.Contains("sunt afișate 250 din 1234", html);
        Assert.DoesNotContain("trunchiată", System.Net.WebUtility.HtmlDecode(Html("", 250, 250)));
    }

    [Fact]
    public void The_pdf_uses_the_same_wording_and_states_its_cut()
    {
        Assert.Equal("Lista este trunchiată: sunt afișate 100 din 101 rânduri din cronologie (cele mai recente).", SessionReportText.CutNotice(PdfReportService.TimelineRows, 101));
        Assert.Null(SessionReportText.CutNotice(100, 100));
        foreach (var file in new[] { "PdfReportService.cs", "HtmlReportService.cs" })
            AssertNoClaim(Source("LogAnalyzer.Core", "Services", file));
        Assert.DoesNotContain("Integritate probatorie", SessionExportsRemovedTests.MainViewModelSource());
    }

    [Fact]
    public void Import_hashes_are_not_attributed_to_the_data_of_a_case()
    {
        Assert.Equal("h", MainViewModel.HashesForReport(MainViewModel.NoCaseSourceLine, "h"));
        Assert.Equal("", MainViewModel.HashesForReport("Paginile avansate arată cazul CASE-1", "h"));
    }

    private static string Source(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "LogAnalyzer.slnx"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!, .. parts]));
    }
}
