using System.IO;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Copying rows of a table is audited like an export; the scenarios of several events are listed; a registry level reads as it is.</summary>
public sealed class Y2CopyAndScenarioTests
{
    private static TableCopyGuard.Decision Decide(int cells, string? refusal = null, string? auditError = null, bool insideText = false, List<int>? audited = null) =>
        TableCopyGuard.Decide(insideText, cells, () => 3, () => refusal, rows => { audited?.Add(rows); return auditError; });

    [Fact]
    public void One_cell_or_selected_text_is_free_and_leaves_no_line()
    {
        var audited = new List<int>();
        Assert.True(Decide(1, refusal: "no", audited: audited).Allowed);
        Assert.True(Decide(9, refusal: "no", insideText: true, audited: audited).Allowed);
        Assert.Empty(audited);
    }

    [Fact]
    public void Rows_leave_only_after_the_conditions_hold_and_the_audit_is_written()
    {
        var audited = new List<int>();
        Assert.True(Decide(6, audited: audited).Allowed);
        Assert.Equal([3], audited);
        Assert.Equal(new TableCopyGuard.Decision(false, "fără drept"), Decide(6, refusal: "fără drept", audited: audited));
        Assert.Single(audited);
        Assert.Equal(new TableCopyGuard.Decision(false, "jurnal"), Decide(6, auditError: "jurnal"));
    }

    [Fact]
    public void No_session_and_loading_refuse()
    {
        Assert.Contains("sesiune", TableCopyGuard.Refusal(signedIn: false, loading: null));
        Assert.Contains("Încărcarea datelor", TableCopyGuard.Refusal(signedIn: true, loading: "se încarcă"));
        Assert.Null(TableCopyGuard.Refusal(signedIn: true, loading: null));
    }

    [Fact]
    public void A_copy_without_a_writable_audit_is_refused()
    {
        Assert.StartsWith(ExportAudit.CopyRefusedPrefix, ExportAudit.CopyRows("caz", "4 Cronologie", 12));
    }

    [Theory]
    [InlineData("Medium", "Medie")]
    [InlineData("High", "Ridicată")]
    [InlineData("Low", "Scăzută")]
    [InlineData("None", "Niciunul")]
    [InlineData(null, "Niciunul")]
    public void A_registry_level_reads_as_the_row_says(string? level, string shown) => Assert.Equal(shown, MainViewModel.RegistryLevelText(level));

    [Fact]
    public void The_empty_scenario_list_says_what_was_looked_for_and_what_was_not_there()
    {
        var none = MainViewModel.ScenarioSentence(0, 120, analysed: true, securityRead: false);
        Assert.Contains("Niciun scenariu găsit în cele 120", none);
        Assert.Contains("parole greșite", none);
        Assert.Contains("Jurnalul de securitate nu a fost încărcat", none);
        Assert.StartsWith("Nu există evenimente analizate.", MainViewModel.ScenarioSentence(0, 0, analysed: false, securityRead: true));
        Assert.StartsWith("Nicio analiză", MainViewModel.ScenarioSentence(0, 5, analysed: false, securityRead: true));
    }

    /// <summary>Tester T14: „Scenarii din mai multe evenimente” was the title over a scenario of one event (the command that deletes the backup copies).</summary>
    [Fact]
    public void A_scenario_of_one_event_is_told_as_what_it_is()
    {
        var command = Assert.Single(new SigmaCorrelationEngine().CorrelateEvents([new LogAnalyzer.Core.Models.ParsedEvent
        {
            EventId = 4688, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = new DateTime(2026, 11, 12, 6, 20, 0, DateTimeKind.Utc), Message = "A new process has been created.",
            XmlData = "<Event><EventData><Data Name='SubjectUserName'>operator.demo</Data><Data Name='NewProcessName'>C:\\Windows\\System32\\vssadmin.exe</Data><Data Name='CommandLine'>vssadmin.exe delete shadows /all /quiet</Data></EventData></Event>",
        }]));
        Assert.Equal(1, MainViewModel.Row(command).Events);
        var one = MainViewModel.ScenarioSentence(1, 120, analysed: true, securityRead: true, ofOneEvent: true);
        Assert.Equal("Scenarii găsite în cele 120 de evenimente analizate: 1. Sunt de verificat, nu dovezi. Un scenariu cu un singur eveniment este o comandă care, și singură, șterge copiile de siguranță sau oprește recuperarea.", one);
        Assert.DoesNotContain("un singur eveniment", MainViewModel.ScenarioSentence(1, 120, analysed: true, securityRead: true));
        // more events are loaded than were looked at: the sentence says which ones were (T16-2)
        foreach (var part in new[] { MainViewModel.ScenarioSentence(1, 500, true, true, total: 900), MainViewModel.ScenarioSentence(0, 500, true, true, total: 900) })
            Assert.Contains(" în cele mai noi 500 din 900 de evenimente", part);
        Assert.Contains(" în cele 900 de evenimente analizate", MainViewModel.ScenarioSentence(1, 900, true, true, total: 900));
        Assert.Contains(" în singurul eveniment analizat", MainViewModel.ScenarioSentence(0, 1, true, true));
        var page = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "RiskAnalysisView.xaml"));
        Assert.DoesNotContain("Text=\"Scenarii din mai multe evenimente\"", page);
        Assert.Contains("Text=\"Scenarii posibile de atac\"", page);
        Assert.Contains("CorrelationScenarios.Any(s => s.Events == 1)", File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.Scenarios.cs")));
    }

    /// <summary>Tester T14-8: a row of this table is taller than its place in a window of the usual size; a table that scrolls by whole rows never shows the end of it.</summary>
    [Fact]
    public void The_end_of_a_tall_scenario_can_be_scrolled_to()
    {
        var page = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "RiskAnalysisView.xaml"));
        Assert.Matches(@"<DataGrid[^>]*ItemsSource=""\{Binding CorrelationScenarios\}""[^>]*VirtualizingPanel\.ScrollUnit=""Pixel""", page);
    }

    [Fact]
    public void A_scenario_row_carries_the_time_the_cause_and_what_to_check()
    {
        var at = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        var row = MainViewModel.Row(new MultiEventCorrelationFinding
        {
            AttackScenario = "Parole greșite", Severity = "High", Description = "contul „ion”", InvolvedEventsCount = 6,
            FirstEventUtc = at, LastEventUtc = at.AddMinutes(2), ContainmentActionRo = "întrebați titularul",
        });
        Assert.Equal("2026-03-01 10:00:00 UTC – 2026-03-01 10:02:00 UTC", row.When);
        Assert.Equal(("Ridicată", "contul „ion”", 6, "întrebați titularul"), (row.Severity, row.Seen, row.Events, row.Check));
    }
}
