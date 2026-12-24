using System.Text.Json;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 10: the AD reports of a case without .evtx, the last time of a finding in STIX / MISP, the live status line.</summary>
public sealed class Wave10ExportTests
{
    private static readonly ParsedEvent Row = new() { EventId = 4624, XmlData = AdvancedCaseData.CaseTimelineMarker };
    private static readonly ParsedEvent Read = new() { EventId = 4624 };

    [Fact]
    public void Timeline_rows_are_not_counted_and_a_case_without_evtx_is_told_the_true_reason()
    {
        Assert.Equal(MainViewModel.NoEvtxForAdReport, MainViewModel.AdEvents([Row, Row], 0).Refusal);
        var mixed = MainViewModel.AdEvents([Row, Read], 1);
        Assert.Null(mixed.Refusal);
        Assert.Same(Read, Assert.Single(mixed.Read));
        Assert.Null(MainViewModel.AdEvents([], 0).Refusal);
        Assert.Contains("nu mai sunt cele analizate", MainViewModel.AdEvents([Read], 2).Refusal);
    }

    [Fact]
    public void Stix_and_misp_give_the_last_time_the_finding_is_seen()
    {
        var first = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var finding = new Finding
        {
            FindingId = "F-1", RuleId = "R-1", Title = "t", Description = "d", Category = "Execution", Severity = Severity.High,
            FirstSeenUtc = first, LastSeenUtc = first.AddDays(2), SupportingEvidence = [],
        };
        var issues = MainViewModel.IssuesFromFindings([finding]);
        var misp = JsonDocument.Parse(StixMispExportService.BuildMispJson(issues, [], "op")).RootElement.GetProperty("Event").GetProperty("Attribute").EnumerateArray().Single();
        Assert.Equal("2026-03-01T10:00:00Z", misp.GetProperty("first_seen").GetString());
        Assert.Equal("2026-03-03T10:00:00Z", misp.GetProperty("last_seen").GetString());
        Assert.Contains("ultimul: 2026-03-03T10:00:00Z", misp.GetProperty("comment").GetString());
        Assert.Contains("ultimul: 2026-03-03T10:00:00Z", StixMispExportService.BuildStix21(issues, []));
    }

    [Fact]
    public void The_note_about_removed_alerts_stays_once_at_the_end_of_the_status()
    {
        var note = LogAnalyzer.Core.Services.Network.LiveAlertList.NoteStart + " (2).";
        var newer = LogAnalyzer.Core.Services.Network.LiveAlertList.NoteStart + " (3).";
        var one = MainViewModel.WithNote("Oprită.", note);
        Assert.Equal("Oprită. " + note, one);
        Assert.Equal(one, MainViewModel.WithNote(one, note));
        Assert.Equal("Oprită. " + newer, MainViewModel.WithNote(one, newer));
    }
}
