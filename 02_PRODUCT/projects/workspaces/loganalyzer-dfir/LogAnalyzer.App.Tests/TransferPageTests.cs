using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class TransferPageTests
{
    private static TransferRow Row(string number, string level) => new()
    {
        RegistrationNumber = number, DateTime = "2026-12-20 10:00", Classification = level, Direction = "ieșire", Source = "A", Destination = "B", Person = "op", MediumSerial = "S1",
        Content = "a.txt; b.txt", Sha256 = new string('a', 64) + " " + new string('b', 64), Witness = "martor", Copies = "3", Notes = "observație de control",
    };

    [Fact]
    public void A_future_date_is_refused_and_a_past_day_needs_its_hour()
    {
        var now = new DateTime(2026, 12, 23, 12, 0, 0);
        Assert.Contains("viitor", TransferViewModel.When(now.AddDays(1), "", now, out _));
        Assert.Contains("viitor", TransferViewModel.When(null, "13:00", now, out _));
        Assert.Contains("ora", TransferViewModel.When(now.AddDays(-1), "", now, out _));
        Assert.Null(TransferViewModel.When(now.AddDays(-1), "8:30", now, out var past));
        Assert.Equal("2026-12-22 08:30", past);
        Assert.Null(TransferViewModel.When(null, "", now, out var today));
        Assert.Equal("2026-12-23 12:00", today);
    }

    [Fact]
    public void A_marking_below_a_row_or_missing_is_said()
    {
        TransferRow[] rows = [Row("T-1", "SECRET")];
        Assert.Contains("T-1", TransferViewModel.MarkingProblem("", rows));
        Assert.Contains("sub nivelul", TransferViewModel.MarkingProblem("SECRET DE SERVICIU", rows));
        Assert.Equal("", TransferViewModel.MarkingProblem("STRICT SECRET", rows));
    }

    [Fact]
    public void The_pdf_prints_state_notes_copies_and_each_file_with_its_own_hash_also_for_many_rows_and_files()
    {
        var many = Row("T-3", "");
        many.Content = string.Join("; ", System.Linq.Enumerable.Range(0, 120).Select(i => $"f{i}.txt"));
        many.Sha256 = string.Join(" ", System.Linq.Enumerable.Repeat(new string('c', 64), 120));
        var reg = new TransferRegister { Rows = [Row("T-1", "SECRET")] };
        reg.Rows.Add(TransferRegister.CancellationOf(reg.Rows[0], "T-2", new DateTime(2026, 12, 21, 9, 0, 0), "op", "martor", "greșit"));
        var path = Path.Combine(Path.GetTempPath(), "la-trp-" + Guid.NewGuid().ToString("N") + ".pdf");
        var text = new List<string>();
        TransferReportPdf.TextObserver.Value = text.Add;
        try
        {
            TransferReportPdf.Write(path, reg, [], new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile(), "SECRET", true,
                integrity: new TransferIntegrity(false, "", "ATENȚIE: registrul NU este confirmat"));
            Assert.Contains(text, l => l.Contains("NU este confirmat"));
            Assert.Contains("T-1 ANULAT prin T-2 | 3 | observație de control", text);
            Assert.Contains("b.txt · SHA-256: " + new string('b', 64), text);
            reg.Rows.Add(many);
            TransferReportPdf.Write(path, reg, [], new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile(), "", true);
            TransferReportPdf.Write(path, new TransferRegister { Rows = [many] }, [], new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile(), "", true);
            Assert.True(new FileInfo(path).Length > 0);
        }
        finally
        {
            TransferReportPdf.TextObserver.Value = null;
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
