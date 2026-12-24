using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Audit 2026-12-22: the session reports state only what this run established.</summary>
public sealed class SessionReportTests
{
    private static void AssertNoClaim(string text)
    {
        foreach (var word in new[] { "confirmat", "OFICIAL", "Oficial", "SECURIZATE", "VERIFIED", "Fără fișiere externe modificate" })
            Assert.DoesNotContain(word, text);
    }

    [Fact]
    public void Without_hashes_the_report_says_unverified_and_claims_nothing()
    {
        var text = SessionReportText.Integrity("");
        Assert.Contains("Neverificat", text);
        AssertNoClaim(text + SessionReportText.Scope);
        Assert.Contains("Nu este raportul cazului", SessionReportText.Scope);
    }

    [Fact]
    public void With_hashes_the_report_lists_them_and_says_they_were_not_checked_again()
    {
        var text = SessionReportText.Integrity("[SHA-256] abc123  |  a.evtx");
        Assert.Contains("[SHA-256] abc123", text);
        Assert.Contains("Nu au fost verificate din nou", text);
        AssertNoClaim(text);
    }

    [Fact]
    public void The_pdf_uses_the_same_wording_and_states_its_cut()
    {
        Assert.Equal("Lista este trunchiată: sunt afișate 100 din 101 rânduri din cronologie (cele mai recente).", SessionReportText.CutNotice(PdfReportService.TimelineRows, 101));
        Assert.Null(SessionReportText.CutNotice(100, 100));
        AssertNoClaim(Source("LogAnalyzer.Core", "Services", "PdfReportService.cs"));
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

    [Fact]
    public void The_line_of_an_open_case_is_not_said_to_be_a_list_of_import_hashes()
    {
        var text = SessionReportText.Integrity("Cazul CASE-1: probele au fost reverificate la deschidere.");
        Assert.Equal("Cazul CASE-1: probele au fost reverificate la deschidere.", text);
        Assert.Equal("1. Integritatea datelor", SessionReportText.IntegrityHeading);
    }
}
