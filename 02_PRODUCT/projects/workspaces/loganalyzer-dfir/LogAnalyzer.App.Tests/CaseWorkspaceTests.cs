using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Evaluation 2026-11-05: the advanced pages showed 16 161 events, 0 alerts and „niciun atac” next to a case with 67 123 events and a critical
/// incident chain, because they read a working database the case never filled. Now the open case is their source.
/// </summary>
public sealed class CaseWorkspaceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la_casews_" + Guid.NewGuid().ToString("N"));
    public CaseWorkspaceTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static CaseScope Scope() => new()
    {
        Purpose = "test", PeriodFromUtc = DateTimeOffset.UtcNow.AddDays(-1), PeriodToUtc = DateTimeOffset.UtcNow.AddDays(1), SystemsInScope = ["H"], Approver = "a",
        LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified,
    };

    private static Finding F(string id, Severity s, string mitre = "T1059.001") =>
        new() { FindingId = id, RuleId = "R", Title = "titlu " + id, Description = "descriere " + id, Severity = s, MitreTechniqueId = mitre, FirstSeenUtc = DateTimeOffset.UtcNow };

    [Fact]
    public void The_alerts_are_the_case_findings_with_the_same_ids_and_severities()
    {
        var stepped = new Finding { FindingId = "F-0009", RuleId = "R", Title = "t", Description = "d", Severity = Severity.High, Classification = Classification.Candidate, RecommendedNextSteps = ["Verificați contul.", "Păstrați jurnalul."] };
        var withSteps = Assert.Single(MainViewModel.IssuesFromFindings([stepped]));      // T10-11: „Ce faceți” of the finding, also in the window of its alert
        Assert.Equal(string.Join(Environment.NewLine, "1. Verificați contul.", "2. Păstrați jurnalul."), MainViewModel.StepsOf(withSteps));
        Assert.Equal("", MainViewModel.StepsOf(new LogAnalyzer.Core.Models.DetectedIssue { Title = "din fișiere", Explanation = "Verificați." }));

        var issues = MainViewModel.IssuesFromFindings([F("F-0001", Severity.Critical), F("F-0002", Severity.High), F("F-0003", Severity.Info, "")]);
        Assert.Equal(["F-0001 · titlu F-0001", "F-0002 · titlu F-0002", "F-0003 · titlu F-0003"], issues.Select(i => i.Title));
        var d = SeverityDistribution.Count(issues);
        Assert.Equal((1, 1, 0, 1, 0), (d.Critical, d.High, d.Medium, d.LowOrInfo, d.Other));
        Assert.Equal("descriere F-0001", issues[0].Explanation);
        Assert.Equal("T1059.001", issues[0].MitreTechniqueId);
        Assert.Equal("", issues[2].MitreTechniqueId);
    }

    /// <summary>T17-2: the advanced pages counted among the grave alerts a finding that the reviewer had rejected.</summary>
    [Fact]
    public void A_finding_rejected_by_the_reviewer_stays_an_alert_that_says_so_and_is_not_grave()
    {
        var findings = new[] { F("F-0001", Severity.High), F("F-0002", Severity.High) };
        var rejected = new Dictionary<string, FindingReview> { ["F-0002"] = new("F-0002", FindingDecision.FalsePositive, "user.test", "", DateTimeOffset.UtcNow) };
        var issues = MainViewModel.IssuesFromFindings(findings, rejected: rejected);
        Assert.Equal([("F-0001 · titlu F-0001", "High"), ("F-0002 · titlu F-0002 (respinsă de revizor ca fals pozitiv: user.test)", "Info")], issues.Select(i => (i.Title, i.Severity)));
        var d = SeverityDistribution.Count(issues);
        Assert.Equal((1, 1), (d.High, d.LowOrInfo));
        Assert.Equal(("F-0002 · titlu F-0002", "High"), MainViewModel.Told(findings[1], null));   // the decision taken back
        // the alert is told again when the decision is recorded, not only when the case is opened again
        Assert.Contains("Investigation.Decided += OnInvestigationDecided;", SmallScreenPagesTests.Source("ViewModels", "MainViewModel.cs"));
        Assert.Contains("Decided?.Invoke(this, EventArgs.Empty);", SmallScreenPagesTests.Source("ViewModels", "InvestigationViewModel.Workflow.cs"));
    }

    [Fact]
    public void Only_the_case_own_evtx_copies_are_read()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "ws", Scope());
        var evtx = Path.Combine(ws.RawDir("ws"), "Security.evtx");
        File.WriteAllBytes(evtx, [1, 2, 3]);
        ws.RegisterStored(evtx, @"C:\Windows\System32\winevt\Logs\Security.evtx", "ws", "evtx", TemporalType.Historical, "col", "1");
        var txt = Path.Combine(ws.RawDir("ws"), "note.txt");
        File.WriteAllText(txt, "x");
        ws.RegisterStored(txt, @"C:\note.txt", "ws", "txt", TemporalType.Historical, "col", "1");
        var files = MainViewModel.CaseEvtxFiles(ws);
        Assert.Equal([Path.GetFullPath(evtx)], files.Select(Path.GetFullPath));
    }

    private static TimelineEvent Row(string source, string eventId = "", DateTimeOffset? at = null, string semantics = "recorded") => new()
    {
        Time = at is { } t ? new Timestamp(t, "", "test") : Timestamp.Unknown(), Source = source, EvidenceId = "EV-1", EventId = eventId, Host = "LAB-PC", Summary = "rând", TimeSemantics = semantics,
    };

    [Fact]
    public void A_timeline_row_is_shown_as_it_is_and_only_a_log_record_becomes_an_event_that_no_engine_counts()
    {
        var at = new DateTimeOffset(2026, 11, 11, 8, 43, 0, TimeSpan.Zero);
        var prefetch = AdvancedCaseData.TimelineRow(Row("Prefetch", at: at, semantics: "last run"));
        Assert.Equal((at.UtcDateTime, "Prefetch", "nestabilită", "rând (ora este ultima rulare)"), (prefetch.Timestamp, prefetch.Source, prefetch.Severity, prefetch.Description));
        Assert.Null(AdvancedCaseData.EventRecord(Row("Prefetch", "4688", at)));
        var logon = AdvancedCaseData.EventRecord(Row("EventLog:Security", "4624", at))!;
        Assert.Equal((4624, "LAB-PC", AdvancedCaseData.CaseTimelineMarker), (logon.EventId, logon.MachineName, logon.XmlData));
        Assert.Equal("EID 4624", AdvancedCaseData.TimelineRow(Row("EventLog:Security", "4624", at)).Category);
    }

    [Fact]
    public void The_timeline_summary_claims_no_date_and_no_severity_it_does_not_have()
    {
        var at = new DateTimeOffset(2026, 11, 11, 8, 43, 0, TimeSpan.Zero);
        var s = AdvancedCaseData.PageSummary([AdvancedCaseData.TimelineRow(Row("Prefetch", at: at)), AdvancedCaseData.TimelineRow(Row("BAM"))]);
        Assert.Equal(("11.11.2026 08:43:00 UTC", 2), (s.First, s.Count));
        Assert.StartsWith("nestabilită", s.Peak);
        Assert.Equal("ora necunoscută", AdvancedCaseData.PageSummary([AdvancedCaseData.TimelineRow(Row("BAM"))]).First);
    }

    [Fact]
    public void Without_evtx_events_the_source_line_says_the_timeline_is_shown_and_no_score_is_claimed()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "fără jurnale", Scope());
        var r = new InvestigationResult { Case = ws };
        var line = MainViewModel.CaseSourceLine(r, 0, 0, 70, 12);
        Assert.Contains("din cronologia cazului, 70 de evenimente (din care 12 înregistrări de jurnal Windows)", line);
        Assert.Contains("nu este calculat", line);
        Assert.Contains("nu are niciun eveniment citit", MainViewModel.CaseSourceLine(r, 0, 0));
        Assert.StartsWith("NEDETERMINAT", AdvancedCaseData.NoCaseScore(0).Level);
        Assert.DoesNotContain("importați", AdvancedCaseData.NoCaseScore(26205).Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_source_line_names_the_case_and_its_counts()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "nume caz", Scope());
        var r = new InvestigationResult { Case = ws };
        r.Findings.Add(F("F-0001", Severity.High));
        var line = MainViewModel.CaseSourceLine(r, 67123, 0);
        Assert.Contains(ws.Info.CaseId, line);
        Assert.Contains("„nume caz”", line);
        Assert.Contains("67.123", line.Replace("\u00a0", ".").Replace(",", "."));
        Assert.Contains("singura constatare", line);
        Assert.Contains("2 fișiere EVTX nu au putut", MainViewModel.CaseSourceLine(r, 1, 2));
    }

    [Fact]
    public void Conturi_locale_si_USB_is_a_working_data_page() => Assert.Contains(8, MainViewModel.LegacyDataTabs);
}

/// <summary>The investigation page names a missing source in words, never by the class that reads it.</summary>
public class CaseGapWordsTests
{
    [Fact]
    public void A_gap_of_a_collector_is_said_by_the_name_of_its_source()
    {
        var gap = new LogAnalyzer.Dfir.Model.EvidenceGap("EventLogCollector", LogAnalyzer.Dfir.Model.EvidenceStatus.NotAvailable, "acces refuzat", "", "", "");
        var line = LogAnalyzer.UI.ViewModels.InvestigationCasePage.GapLine(gap);
        Assert.Equal("Jurnalele Windows: indisponibil — acces refuzat", line);
        Assert.DoesNotContain("Collector", LogAnalyzer.UI.ViewModels.InvestigationCasePage.CouldNotReadLine([gap]));
    }

    [Fact]
    public void A_note_about_the_reading_is_said_apart_and_is_not_a_missing_source()
    {
        var gap = new LogAnalyzer.Dfir.Model.EvidenceGap("EventLogCollector", LogAnalyzer.Dfir.Model.EvidenceStatus.NotAvailable, "acces refuzat", "", "", "");
        var note = new LogAnalyzer.Dfir.Model.EvidenceGap("Citirea jurnalului System", LogAnalyzer.Dfir.Model.EvidenceStatus.Success, "restul jurnalului a fost citit cu cititorul Windows", "", "", "");
        Assert.Equal("Nu s-au înregistrat surse lipsă sau incomplete.", LogAnalyzer.UI.ViewModels.InvestigationCasePage.CouldNotReadLine([note]));
        Assert.StartsWith("Ce nu s-a putut citi sau verifica: 1 intrare (", LogAnalyzer.UI.ViewModels.InvestigationCasePage.CouldNotReadLine([note, gap]));

        var text = LogAnalyzer.UI.ViewModels.InvestigationCasePage.GapsText([note, gap]).Split(Environment.NewLine);
        Assert.Equal("Jurnalele Windows: indisponibil — acces refuzat", text[0]);
        Assert.Equal(LogAnalyzer.Dfir.Windows.Investigation.ReadingNotes.Heading + ":", text[^2]);
        Assert.Equal("Citirea jurnalului System: restul jurnalului a fost citit cu cititorul Windows.", text[^1]);
        Assert.StartsWith("Nicio sursă lipsă sau incompletă nu a fost înregistrată în acest caz.", LogAnalyzer.UI.ViewModels.InvestigationCasePage.GapsText([note]));
        Assert.DoesNotContain(LogAnalyzer.Dfir.Windows.Investigation.ReadingNotes.Heading, LogAnalyzer.UI.ViewModels.InvestigationCasePage.GapsText([gap]));
    }
}
