using System;
using System.Globalization;
using System.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A severity in a table or in the list of the grave findings has its colour, with the sign and the word (T9-1).</summary>
public class SeverityColourTests
{
    private static string App(string file) => File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), file));

    [Fact]
    public void Every_severity_word_of_a_table_has_a_colour_in_the_shared_style()
    {
        var theme = App("Themes/Components/DataGrids.xaml");
        foreach (var severity in Enum.GetValues<Severity>())
            Assert.Contains($"<Trigger Property=\"Text\" Value=\"{SeverityLabels.Icon(severity)} {SeverityLabels.Romanian(severity)}\">", theme);
    }

    [Theory]
    [InlineData("Views/InvestigationView.xaml", 4)]   // the table of the reviewer too (T10-29)
    [InlineData("Views/DashboardView.xaml", 1)]
    [InlineData("Views/AlertsAndRulesView.xaml", 1)]
    [InlineData("Views/RiskAnalysisView.xaml", 1)]
    [InlineData("Views/ActiveDirectoryAuditView.xaml", 4)]          // T11-11: „High” as a plain word
    [InlineData("Views/KerberosAndLateralMovementView.xaml", 3)]
    public void The_severity_columns_use_it(string file, int columns) =>
        Assert.Equal(columns, App(file).Split("ElementStyle=\"{StaticResource SeverityCellStyle}\"").Length - 1);

    /// <summary>A scenario of „Analiza riscului” holds its severity as a Romanian word: it was shown in plain black, because the style colours only the word with its sign (T11-11).</summary>
    [Fact]
    public void A_severity_already_written_in_Romanian_gets_its_sign()
    {
        string Shown(string severity) => (string)SeverityWordConverter.Instance.Convert(severity, typeof(string), "", CultureInfo.InvariantCulture);
        foreach (var severity in Enum.GetValues<Severity>())
        {
            var expected = $"{SeverityLabels.Icon(severity)} {SeverityLabels.Romanian(severity)}";
            Assert.Equal((expected, expected), (Shown(SeverityLabels.Romanian(severity)), Shown(severity.ToString())));
        }
        Assert.Equal("Necunoscut", Shown("Necunoscut"));
        Assert.Contains("SeverityWordConverter.Instance", App("Views/RiskAnalysisView.xaml"));
    }

    [Fact]
    public void A_grave_line_gives_its_severity_to_the_badge_and_keeps_every_other_line_whole()
    {
        string Part(string line, string? part) => (string)SeverityLineConverter.Instance.Convert(line, typeof(string), part, CultureInfo.InvariantCulture);
        var line = $"{RoLabels.Severity(Severity.High)} · Pe stație s-a oprit jurnalul.";
        Assert.Equal("High", Part(line, "level"));
        Assert.Equal("Pe stație s-a oprit jurnalul.", Part(line, null));
        Assert.Equal("", Part("Au plecat date? · necunoscut", "level"));
        Assert.Equal("Au plecat date? · necunoscut", Part("Au plecat date? · necunoscut", null));
    }
}

/// <summary>„Constatări”: one column for the kind of evidence, and the verification, which tells the rows apart, is never hidden (T9-15).</summary>
public class FindingsColumnsTests
{
    [Fact]
    public void The_state_that_repeats_the_kind_of_evidence_is_gone_and_the_verification_stays()
    {
        var page = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Views/InvestigationView.xaml"));
        var at = page.IndexOf("x:Name=\"FindingsGrid\"", StringComparison.Ordinal);
        Assert.DoesNotContain("{Binding Status", page[at..page.IndexOf("</DataGrid>", at, StringComparison.Ordinal)]);
        Assert.DoesNotContain(CaseTableLayout.Hidden(CaseTableLayout.Findings, 400), c => c.Path == "Verification.State");
    }
}
