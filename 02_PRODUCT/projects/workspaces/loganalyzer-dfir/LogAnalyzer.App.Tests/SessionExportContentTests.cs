using System.IO;
using System.Text.Json;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Audit 2026-12-22: the CSV holds every row with safe cells; STIX and MISP hold the indicators of all alerts, none called malicious.</summary>
public sealed class SessionExportContentTests
{
    [Fact]
    public void The_csv_holds_every_row_of_the_filter_not_the_first_ten_thousand()
    {
        var rows = Enumerable.Range(0, 12001).Select(i => new TimelineItem { Description = "rand-" + i }).ToList();
        var w = new StringWriter();
        var written = MainViewModel.WriteTimelineCsv(w, (limit, offset) => rows.Skip(offset).Take(limit).ToList());
        Assert.Equal(12001, written);
        var text = w.ToString();
        Assert.Contains("rand-12000", text);
        Assert.Equal(12002, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+cmd", "'+cmd")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@x", "'@x")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    [InlineData("a\r\nb", "\"a\r\nb\"")]
    [InlineData("a;=1+1", "\"a;=1+1\"")]
    public void Cells_are_safe_for_a_spreadsheet(string value, string cell) => Assert.Equal(cell, MainViewModel.CsvCell(value));

    private static DetectedIssue Issue(string text, bool test = false) => new() { Title = "t", Explanation = text, Severity = "High", IsTestAlert = test };

    [Fact]
    public void Indicators_come_from_every_alert_once_and_never_from_a_test_alert()
    {
        var hash = new string('a', 64);
        var r = SessionIndicators.Collect([Issue("din 10.0.0.5 " + hash), Issue("iar 10.0.0.5 si 10.0.0.6, nu 999.1.1.1"), Issue("9.9.9.9", test: true)]);
        Assert.Equal(["10.0.0.5", hash, "10.0.0.6"], r.Indicators.Select(i => i.Value));
        Assert.Equal(2, r.IssueCount);
        Assert.Contains("2 alerte, 3 indicatori", r.Summary);
    }

    [Fact]
    public void A_capped_list_says_how_many_were_found()
    {
        var many = string.Join(" ", Enumerable.Range(0, SessionIndicators.Cap + 5).Select(i => $"10.1.{i / 250}.{i % 250}"));
        var r = SessionIndicators.Collect([Issue(many)]);
        Assert.Equal(SessionIndicators.Cap, r.Indicators.Count);
        Assert.Contains($"{SessionIndicators.Cap} din {SessionIndicators.Cap + 5}", r.Summary);
    }

    [Fact]
    public void No_extracted_value_is_exported_as_malicious()
    {
        var iocs = new List<IocItem> { new() { Type = IocType.IPv4, Value = "10.0.0.5" } };
        var stix = StixMispExportService.BuildStix21([Issue("x")], iocs, coverage: "1 alerte, 1 indicatori");
        Assert.DoesNotContain("malicious-activity", stix);
        Assert.Contains("anomalous-activity", stix);
        Assert.Contains("valid_from", stix);
        using var misp = JsonDocument.Parse(StixMispExportService.BuildMispJson([Issue("x")], iocs, "analist", "1 alerte, 1 indicatori"));
        var ev = misp.RootElement.GetProperty("Event");
        Assert.All(ev.GetProperty("Attribute").EnumerateArray(), a => Assert.False(a.GetProperty("to_ids").GetBoolean()));
        Assert.Contains("1 alerte, 1 indicatori", ev.GetProperty("info").GetString());
    }
}
