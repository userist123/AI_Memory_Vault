using System;
using System.Globalization;
using System.IO;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>R15B F3: the transfers use Romania's clock and calendar. The results do not depend on TZ; run with TZ=America/Los_Angeles and Asia/Tokyo.</summary>
public sealed class TransferClockTests
{
    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static string? Check(string day, string time, DateTimeOffset now, out string written) =>
        TransferViewModel.When(day.Length == 0 ? null : DateTime.Parse(day, CultureInfo.InvariantCulture), time, TransferViewModel.RomaniaTime(now), out written, now);

    [Fact]
    public void Now_and_the_day_are_those_of_romania_also_near_midnight()
    {
        Assert.Null(Check("", "", Utc(12, 22, 22, 30), out var written));
        Assert.Equal("2026-12-23 00:30", written);
        Assert.Null(Check("2026-12-23", "00:05", Utc(12, 22, 22, 30), out _));
        Assert.Contains("viitor", Check("2026-12-23", "00:45", Utc(12, 22, 22, 30), out _));
    }

    [Fact]
    public void The_two_changes_of_the_hour()
    {
        // 29 March 2026: 03:00 becomes 04:00
        Assert.Contains("nu există", Check("2026-03-29", "03:30", Utc(3, 29, 10), out _));
        // 25 October 2026: 04:00 becomes 03:00. Now is the second 03:10, so the first 03:50 has passed.
        Assert.Null(Check("2026-10-25", "03:50", Utc(10, 25, 1, 10), out _));
        // now is the first 03:10
        Assert.Contains("viitor", Check("2026-10-25", "03:50", Utc(10, 25, 0, 10), out _));
    }

    [Theory]
    [InlineData(StationPosture.Standalone, "stație izolată")]
    [InlineData(StationPosture.IsolatedNetwork, "rețea izolată")]
    [InlineData(StationPosture.Internet, "stație conectată")]
    public void The_head_of_the_report_names_the_station_by_its_edition(StationPosture posture, string said) =>
        Assert.Contains(said, TransferReportPdf.StationKind(posture));

    [Fact]
    public void The_line_before_a_transfer_report_speaks_of_transferred_files_not_of_evidence()
    {
        var dir = Directory.CreateTempSubdirectory("la-trl-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.txt"), "one");
            var row = new TransferRow
            {
                RegistrationNumber = "T-1", DateTime = "2026-09-01 08:00", Content = "a.txt",
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, "a.txt")))),
            };
            var verification = TransferVerifier.Verify([row], [row], dir);
            var line = TransferReportLine.Of(LogAnalyzer.Dfir.Case.PreReportCheck.ForTransfer(verification, [row]), verification);
            Assert.Contains("identice 1; cu conținut diferit 0; negăsite 0.", line);
            Assert.Contains("ora României", line);
            var none = TransferReportLine.Of(LogAnalyzer.Dfir.Case.PreReportCheck.ForTransfer(null, [row]), null);
            Assert.Contains("nu s-a făcut", none);
            foreach (var text in new[] { line, none, verification.SummaryText })
                foreach (var word in new[] { "probe", "confirmat", "ACELAȘI", " OK" })
                    Assert.DoesNotContain(word, text);
        }
        finally { Directory.Delete(dir, true); }
    }
}
