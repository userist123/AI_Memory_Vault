using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Registers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T6, findings 29 and 30: the printed users register.</summary>
public sealed class RegisterPrintTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("la-regp-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static UsersRegister Register(params UserRow[] rows) => new() { Rows = [.. rows] };

    [Fact]
    public void The_printed_users_register_marks_an_ended_clearance_and_says_the_time_of_romania()
    {
        var reg = Register(new UserRow { Person = "Ion Popescu", Accounts = "ion", Clearance = "SECRET", ClearanceValidTo = "2025-05-14" },
            new UserRow { Person = "Ana Pop", Accounts = "ana", Clearance = "SECRET", ClearanceValidTo = "2099-05-14" });
        var text = new System.Collections.Generic.List<string>();
        RegisterReportPdf.TextObserver.Value = text.Add;
        try { RegisterReportPdf.Write(Path.Combine(_dir, "u.pdf"), reg, new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile(), ""); }
        finally { RegisterReportPdf.TextObserver.Value = null; }
        Assert.Contains(text, l => l.Contains("2025-05-14 (EXPIRATĂ)"));
        Assert.Contains(text, l => l.Contains("2099-05-14") && !l.Contains("EXPIRATĂ"));
        Assert.Equal("2025-05-14", reg.Rows[0].ClearanceValidTo);
        Assert.Contains("ora României", LogAnalyzer.Dfir.Language.RoText.ZoneName(
            RegisterReportPdf.FooterZone(LogAnalyzer.Dfir.Language.StationClock.Find("FLE Standard Time", "Europe/Kyiv", "Europe/Helsinki")), DateTimeOffset.Now));
        Assert.Equal(TimeZoneInfo.Utc, RegisterReportPdf.FooterZone(TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(40, 3)]
    public void No_single_row_is_left_alone_with_the_signatures(int count, int together) =>
        Assert.Equal(together, RegisterReportPdf.TailRows(Enumerable.Range(0, count).Select(i => new[] { "x" + i }).ToList()));
}
