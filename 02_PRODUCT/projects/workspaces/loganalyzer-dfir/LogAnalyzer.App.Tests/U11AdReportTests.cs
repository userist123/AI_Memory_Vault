using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class U11AdReportTests
{
    [Fact]
    public void The_matrix_cites_no_reference_it_calls_unconfirmed()
    {
        var rows = new ComplianceAuditEngine().Evaluate([], new AdAuditSummary(), new StandaloneSamSummary(), 0, 0);
        Assert.Equal(5, rows.Count);
        Assert.DoesNotContain(rows, r => (r.Framework + r.ArticleOrControl + r.ControlTitle).Contains("neconfirmat"));
        Assert.DoesNotContain(rows, r => r.ArticleOrControl.Contains("Incident Response"));
    }

    [Fact]
    public void The_header_names_station_unit_author_and_the_clock()
    {
        var line = new AdReportHeader("SECRET", "LAB-PC", "", "user").Line(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero));
        Assert.Contains("Stația: LAB-PC", line);
        Assert.Contains("Unitatea: necompletat", line);
        Assert.Contains("Întocmit de: user", line);
        Assert.Contains("(", line);
        var html = new AdAuditHtmlReportService().GenerateHtmlReport(new AdAuditSummary(), new StandaloneSamSummary(), [], [], [], [],
            header: new AdReportHeader("SECRET", "LAB-PC", "Unitatea de probă", "user"));
        Assert.Contains("SECRET</div>", html);
        Assert.Contains("LAB-PC", html);
    }
}

public sealed class U11DomainPageTests
{
    [Fact]
    public void A_station_in_no_domain_is_said_to_be_in_no_domain()
    {
        var line = LogAnalyzer.UI.ViewModels.DomainInvestigationViewModel.NoDomainLine(false, " ");
        Assert.StartsWith("Stația nu face parte dintr-un domeniu", line);
        Assert.Contains("Conturi locale și USB", line);
        Assert.Null(LogAnalyzer.UI.ViewModels.DomainInvestigationViewModel.NoDomainLine(false, "dc01"));
        Assert.Null(LogAnalyzer.UI.ViewModels.DomainInvestigationViewModel.NoDomainLine(true, ""));
    }
}

public sealed class U11WordsTests
{
    [Theory]
    [InlineData("benchmark")]
    [InlineData("OSCAL")]
    [InlineData("hive-urile")]
    public void The_glossary_knows_the_words_the_program_writes(string word) => Assert.NotNull(LogAnalyzer.Dfir.Language.Glossary.Lookup(word));

    [Theory]
    [InlineData("Audit anchor code", "Cod de ancorare (")]
    [InlineData("Certificate SHA-256 fingerprint", "Amprenta SHA-256")]
    public void The_heads_of_the_report_glossary_are_Romanian(string english, string head) =>
        Assert.StartsWith(head, LogAnalyzer.Dfir.Language.Glossary.Lookup(english)!.Technical);

    [Fact]
    public void No_alerts_is_said_of_what_could_be_read_when_the_import_left_something_out()
    {
        Assert.Contains("În ce s-a putut citi", LogAnalyzer.UI.ViewModels.MainViewModel.AnalysisLine(0, 0, 0, 0, 0, partly: true));
        Assert.DoesNotContain("În ce s-a putut citi", LogAnalyzer.UI.ViewModels.MainViewModel.AnalysisLine(0, 0, 0, 0, 0));
    }
}
