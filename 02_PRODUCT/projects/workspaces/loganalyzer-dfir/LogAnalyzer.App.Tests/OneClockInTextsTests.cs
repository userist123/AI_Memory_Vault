using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The texts built in code tell a time on the same clock as the tables, or on Romania's, never on the clock of the computer.</summary>
[Collection("CollectAllState")]   // shares the one table clock with TableClockTests
public sealed class OneClockInTextsTests : IDisposable
{
    private readonly ClockChoice _before = TableClock.Instance.Choice;

    public void Dispose() => TableClock.Instance.Choice = _before;

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void A_text_of_a_page_follows_the_chosen_clock_and_names_it()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        Assert.Equal("2026-01-15 12:00 (România)", StationClock.Shown(Utc(1, 15, 10)));
        Assert.Equal("2026-07-15 13:00 (România)", StationClock.Shown(Utc(7, 15, 10)));
        Assert.Equal("2026-10-25 03:30 (+02:00) (România)", StationClock.Shown(Utc(10, 25, 1, 30)));
        TableClock.Instance.Choice = ClockChoice.Utc;
        Assert.Equal("2026-07-15 10:00 (UTC)", StationClock.Shown(Utc(7, 15, 10)));
    }

    [Fact]
    public void What_the_application_did_is_told_in_romanian_time_whatever_the_choice()
    {
        TableClock.Instance.Choice = ClockChoice.Utc;
        Assert.Equal("15.01.2026 12:00, ora României", ControlPeriodStart.Describe(Utc(1, 15, 10)));
        Assert.Equal("15.07.2026 13:00, ora României", ControlPeriodStart.Describe(Utc(7, 15, 10)));
    }

    [Fact]
    public void A_session_and_a_finding_card_do_not_use_the_clock_of_the_computer()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        var session = new EmployeeSessionActivity { LogonTime = Utc(7, 15, 10).UtcDateTime, LogoffTime = Utc(7, 15, 11).LocalDateTime };
        Assert.Equal("2026-07-15 13:00:00 (România)", session.LogonText);
        Assert.Equal("2026-07-15 14:00:00 (România)", session.LogoffText);
        var card = new DetailSheet { TimeUtc = Utc(1, 15, 10).UtcDateTime };
        Assert.Equal("2026-01-15 10:00:00 UTC  ·  2026-01-15 12:00:00 ora României", card.TimeText);
    }

    /// <summary>Where the clock of the computer may still be used, each with its reason. A file leaves the list when its owner repairs it.</summary>
    private static readonly Dictionary<string, string> Allowed = new()
    {
        ["CaseClock.cs"] = "a case with no zone recorded, and it says UTC in brackets",
        ["CaseWorkspace.cs"] = "a case with no zone recorded",
        ["ProfileSnapshot.cs"] = "a case with no zone recorded", ["ProfileOps.cs"] = "a case with no zone recorded", ["ProfileProvider.cs"] = "the zone of this station's maintenance windows",
        ["UsnJournalParser.cs"] = "the zone of the computer that made the export, written with the row",
        ["LiveCase.cs"] = "records the zone of the station in the case", ["MediaHistoryFlows.cs"] = "records the zone of the station in the export",
        ["SupportPackage.cs"] = "reports the zone of the computer as a fact",
        ["AnomalyDetectionEngine.cs"] = "judges the night on this computer's clock and says so, with UTC",
        ["UserBehaviorAnalyticsEngine.cs"] = "judges working hours on this computer's clock and says so",
        ["SettingsSources.cs"] = "owner of the settings page: the clock of this station",
        ["PolicyViewModel.cs"] = "owner: policies", ["TransferViewModel.cs"] = "owner: transfers", ["TransferReconciliation.cs"] = "owner: transfers, a day of the register",
        ["DeviceRecord.cs"] = "owner: device monitor (DeviceText.LocalTime)",
        ["TransferReportPdf.cs"] = "owner: register PDF files",
        ["ControlReportPdf.cs"] = "only the day of the collection, for overdue measures", ["ControlEvaluator.Classified.cs"] = "the zone of the register entries",
        ["InvestigationPipeline.cs"] = "records the zone of the station", ["NtfsMetadataCollector.cs"] = "converts what the station wrote", ["UsnJournalCollector.cs"] = "converts what the station wrote",
        ["MailInvestigation.cs"] = "a script that must speak the clock of the mail server", ["InvestigationReportText.cs"] = "compares two zones", ["ReportFooter.cs"] = "names the zone of a report that has none",
    };

    [Fact]
    public void No_product_file_formats_a_time_with_the_clock_of_the_computer()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root)!;
        var clock = new Regex(@"ToLocalTime\(|\.LocalDateTime\b|TimeZoneInfo\.Local\b|DateTime(Offset)?\.Now:(HH|dd\.MM\.yyyy HH)");
        var found = new[] { "LogAnalyzer.App", "LogAnalyzer.Core", "LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj") && !Allowed.ContainsKey(Path.GetFileName(f)))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, i)))
            // the log of a running investigation is a technical log
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && clock.IsMatch(x.line) && !x.line.Contains("Log += $\"{DateTime.Now:HH:mm:ss}", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}  {x.line.Trim()}");
        Assert.Equal("", string.Join(Environment.NewLine, found));
    }
}
