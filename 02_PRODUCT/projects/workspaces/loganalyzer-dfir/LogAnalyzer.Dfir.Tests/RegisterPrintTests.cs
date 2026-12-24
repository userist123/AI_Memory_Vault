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
        Assert.Contains("ora României", LogAnalyzer.Dfir.Language.RoText.ZoneName(LogAnalyzer.Dfir.Language.StationClock.Romania, DateTimeOffset.Now));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(40, 3)]
    public void No_single_row_is_left_alone_with_the_signatures(int count, int together) =>
        Assert.Equal(together, RegisterReportPdf.TailRows(Enumerable.Range(0, count).Select(i => new[] { "x" + i }).ToList()));

    /// <summary>Printed with the names of the columns that the page gives them (long ones in narrow columns).</summary>
    private (List<string> Text, List<string> Footers, int Pages) Print(IRegisterData register, string marking)
    {
        var path = Path.Combine(_dir, "r.pdf");
        List<string> text = [], footers = [];
        var header = new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile { Unit = "Unitatea de probă cu un nume lung, scris întreg în antet", Structure = "Structura de securitate" };
        RegisterReportPdf.TextObserver.Value = text.Add;
        LogAnalyzer.Dfir.Windows.Audit.ReportFooter.Observer.Value = (kind, t) => { if (kind == RegisterReportPdf.FooterKind(register)) footers.Add(t); };
        try { RegisterReportPdf.Write(path, register, header, marking, null, c => c switch { "PostCheckDate" => "Verificare după intervenție: data", "PostCheckBy" => "Verificare după intervenție: efectuată de", _ => c }); }
        finally { RegisterReportPdf.TextObserver.Value = null; LogAnalyzer.Dfir.Windows.Audit.ReportFooter.Observer.Value = null; }
        return (text, footers, System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)), @"/Type\s*/Page(?![s\w])").Count);
    }

    private static InterventionRegister Interventions(int rows, int words) => new()
    {
        Rows = [.. Enumerable.Range(1, rows).Select(i => new InterventionRow
        {
            Date = "2026-01-05", Time = "10:00", Station = "LAB-PC-" + i, Kind = "hardware", Components = "modul de memorie " + i, Performer = "Constantinescu-Dumitrescu Alexandru", Witness = "Ion Popescu",
            Description = string.Join(" ", Enumerable.Repeat("componentă defectă, înlocuită", words)) + " nr " + i, Notes = "REZ" + i,
        })],
    };

    /// <summary>Windows run of 23 December: the last three rows, 250 characters each in a narrow column, were kept on one page with the signatures; higher than a page, they stopped the whole printout.</summary>
    [Theory]
    [InlineData(0, 12)]
    [InlineData(1, 12)]
    [InlineData(2, 12)]
    [InlineData(3, 12)]
    [InlineData(4, 6)]
    [InlineData(60, 9)]
    [InlineData(200, 12)]
    [InlineData(1, 300)]
    [InlineData(3, 90)]
    public void A_register_is_printed_whatever_the_length_of_its_rows(int rows, int words)
    {
        var (text, footers, pages) = Print(Interventions(rows, words), "SECRET");
        Assert.True(pages >= 1 + rows * words / 1000, "pages: " + pages);
        Assert.NotEmpty(footers);
        for (int i = 1; i <= rows; i++) Assert.Single(text, l => l.Contains($"| LAB-PC-{i} |", StringComparison.Ordinal) && l.EndsWith("| REZ" + i, StringComparison.Ordinal));
    }

    [Fact]
    public void Names_without_spaces_are_printed_in_a_narrow_column()
    {
        var rows = Enumerable.Range(1, 5).Select(i => new UserRow { Person = "Constantinescu-Dumitrescu Alexandru " + i, Accounts = new string('u', 400), Clearance = "SECRET", NeedToKnow = "da", ZonesAllowed = "Zona administrativă" }).ToArray();
        Assert.True(Print(Register(rows), "").Pages >= 1);
    }

    [Fact]
    public void A_long_marking_is_printed_whole_once_and_shortened_on_every_page()
    {
        var marking = string.Join(" ", Enumerable.Repeat("SECRET DE SERVICIU", 200));
        foreach (var rows in new[] { 0, 5 })
        {
            var (text, footers, _) = Print(Interventions(rows, 6), marking);
            Assert.Single(text, l => l == $"Marcajul întreg: {marking} (marcaj introdus manual, neverificat de aplicație)");
            Assert.All(footers, f => Assert.Matches("^Marcaj: SECRET DE SERVICIU .{1,110}… \\(marcaj introdus manual, neverificat de aplicație\\)", f));
        }
        var (usual, _, _) = Print(Interventions(1, 1), "SECRET DE SERVICIU");
        Assert.DoesNotContain(usual, l => l.StartsWith("Marcajul întreg", StringComparison.Ordinal));
        Assert.All(Print(Interventions(1, 1), "").Footers, f => Assert.StartsWith("Fără marcaj introdus", f));
    }

    [Fact]
    public void Rows_that_are_high_in_a_narrow_column_do_not_all_stay_with_the_signatures()
    {
        var row = new[] { "x", new string('a', 60) + " " + string.Join(" ", Enumerable.Repeat("cuvinte", 25)) };
        Assert.Equal(3, RegisterReportPdf.TailRows([row, row, row, row], [100f, 698f]));
        Assert.Equal(1, RegisterReportPdf.TailRows([row, row, row, row], [738f, 60f]));
    }
}
