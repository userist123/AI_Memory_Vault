using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Domain;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>T2-9 and T2-37: zero events means "nothing read" until a log was read, and no row is cut in silence.</summary>
public sealed class UserInvestigationCoverageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_cov_" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Until = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static EvidenceGap Gap(string dc, EvidenceStatus s) => new($"Security pe {dc}", s, "acces refuzat", "x", "y", "Da");

    [Fact]
    public void No_controller_and_a_refused_controller_say_that_no_log_was_read()
    {
        var none = new UserInvestigationResult { User = "plt.popa" };
        var c = UserInvestigationCoverage.From(none, [], Until.AddDays(-30), Until);
        Assert.StartsWith("Nu s-a citit niciun jurnal: ", c.Status());
        Assert.DoesNotContain("0 evenimente", c.Status());
        Assert.Null(c.EmptyTimelineText());
        Assert.Single(none.Gaps);

        var refused = new UserInvestigationResult { User = "plt.popa" };
        refused.Gaps.Add(Gap("DC1", EvidenceStatus.NotAvailable));
        c = UserInvestigationCoverage.From(refused, ["DC1"], Until.AddDays(-30), Until);
        Assert.Contains("Nu s-a citit niciun jurnal: DC1 (acces refuzat)", c.Status());
        Assert.Null(c.EmptyTimelineText());
    }

    [Fact]
    public void A_read_log_with_nothing_in_it_is_named_and_the_others_are_listed_as_not_read()
    {
        var r = new UserInvestigationResult { User = "plt.popa" };
        r.Gaps.Add(Gap("DC2", EvidenceStatus.NotAvailable));
        var c = UserInvestigationCoverage.From(r, ["DC1", "DC2"], Until.AddDays(-30), Until);
        Assert.Contains("0 evenimente pentru plt.popa în jurnalul Security citit de pe DC1.", c.Status());
        Assert.Contains("Nu s-a citit de pe: DC2", c.Status());
        Assert.StartsWith("Niciun eveniment în ce s-a citit din jurnalul Security de pe DC1 ", c.EmptyTimelineText());
        Assert.Contains("Nu s-a citit de pe: DC2 (acces refuzat).", c.EmptyTimelineText());
        Assert.Contains(c.ReportLines(), l => l == "Persoana investigată: plt.popa");
        Assert.Contains(c.ReportLines(), l => l.StartsWith("Perioada cercetată: de la ") && l.Contains("2026-12-20"));
    }

    private static EvidenceGap Tickets(string dc) => new($"Tichete de serviciu Kerberos pe {dc}", EvidenceStatus.Partial, "numele DNS al domeniului nu este cunoscut", "x", "y", "Da");

    /// <summary>Review r15a, 4: the service tickets that were not looked for are a part of the log that was not read, and an empty table over it is not „nothing found”.</summary>
    [Theory]
    [InlineData("dc01", "dc01")]
    [InlineData("dc01", "DC01.unitate.local")]
    [InlineData("dc01.unitate.local", "DC01")]
    public void Service_tickets_that_were_not_looked_for_make_the_reading_incomplete(string asked, string inGap)
    {
        var r = new UserInvestigationResult { User = "plt.popa" };
        r.Gaps.Add(Tickets(inGap));
        var c = UserInvestigationCoverage.From(r, [asked], Until.AddDays(-30), Until);
        Assert.EndsWith($" Citire incompletă pe: {asked} (tichete de serviciu Kerberos: numele DNS al domeniului nu este cunoscut).", c.Status());
        Assert.DoesNotContain("Nimic găsit", c.EmptyTimelineText());
        Assert.Contains("căutarea nu este completă. Citire incompletă pe: ", c.EmptyTimelineText());
        Assert.EndsWith("Nu se poate spune că utilizatorul plt.popa nu are activitate.", c.EmptyTimelineText());
    }

    [Fact]
    public void Every_gap_of_a_controller_is_said_and_a_refused_one_named_by_its_full_name_was_not_read()
    {
        var r = new UserInvestigationResult { User = "plt.popa" };
        r.Gaps.Add(Tickets("dc01")); r.Gaps.Add(Gap("dc01", EvidenceStatus.Partial)); r.Gaps.Add(Tickets("dc02")); r.Gaps.Add(Gap("dc02.unitate.local", EvidenceStatus.NotAvailable));
        var c = UserInvestigationCoverage.From(r, ["dc01", "dc02"], Until.AddDays(-30), Until);
        Assert.Equal(["dc01"], c.Read);
        Assert.Equal(["dc02 (acces refuzat)"], c.NotRead);
        Assert.Equal(["dc01 (tichete de serviciu Kerberos: numele DNS al domeniului nu este cunoscut)", "dc01 (acces refuzat)"], c.Limited);
        Assert.DoesNotContain("Nimic găsit", c.EmptyTimelineText());
    }

    [Theory]
    [InlineData("dc1", "dc10.unitate.local")]
    [InlineData("dc1.a.local", "dc1.b.local")]
    [InlineData("192.0.2.10", "192")]
    [InlineData("192.0.2.10", "192.0.2.11")]
    public void The_gap_of_another_controller_is_not_of_this_one(string asked, string inGap)
    {
        var r = new UserInvestigationResult { User = "plt.popa" };
        r.Gaps.Add(Gap(inGap, EvidenceStatus.NotAvailable));
        var c = UserInvestigationCoverage.From(r, [asked], Until.AddDays(-30), Until);
        Assert.Equal([asked], c.Read);
        Assert.StartsWith($"Nimic găsit în jurnalul Security de pe {asked} ", c.EmptyTimelineText());
    }

    [Fact]
    public void The_report_has_the_unit_header_the_signature_lines_and_says_how_many_rows_it_leaves_out()
    {
        Directory.CreateDirectory(_dir);
        var printed = new List<string>();
        var rows = Enumerable.Range(0, ChecksReportPdf.MaxRows + 5).Select(i => new[] { i.ToString() }).ToList();
        ChecksReportPdf.TextObserver.Value = printed.Add;
        try
        {
            ChecksReportPdf.Write(Path.Combine(_dir, "a.pdf"), "t", "s", null, null, new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile { Unit = "U.M. 0000" }, [], ["n"],
                new("Mare", ["A"], rows), new("Mesaje", ["A"], [["1"]], Total: 7000), new("Gol necitit", ["A"], []), new("Gol citit", ["A"], [], "Nimic găsit în DC1."));
        }
        finally { ChecksReportPdf.TextObserver.Value = null; }
        Assert.Contains("U.M. 0000", printed);
        Assert.Contains(printed, l => l.StartsWith("Mare: ") && l.Contains("numai primele") && l.Contains("005"));
        Assert.Contains(printed, l => l.StartsWith("Mesaje: ") && l.Contains("numai primele 1 rând"));
        Assert.DoesNotContain(printed, l => l.Contains("Gol necitit"));
        Assert.Contains("Nimic găsit în DC1.", printed);
        Assert.Contains("Cel care a efectuat controlul | Responsabilul stației controlate", printed);
    }
}

/// <summary>An export file that is not in the folder was not read: no "Conform" over zero rows.</summary>
public sealed class MailSourceNotReadTests
{
    [Fact]
    public void A_missing_export_file_is_said_and_never_Conform()
    {
        var dir = Directory.CreateTempSubdirectory("ladfir_mail_").FullName;
        try
        {
            var r = MailInvestigation.ImportAndAnalyze(dir, "a@example.ro", ["example.ro"]);
            Assert.NotEmpty(r.Checks);
            Assert.All(r.Checks, c => Assert.Equal(ControlStatus.DeVerificat, c.Status));
            Assert.All(r.Checks, c => Assert.StartsWith("Nu s-a citit nimic: fișierul ", c.Detail));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Event 4769 writes the user as „nume@DOMENIU”: with the account name alone no service ticket was ever found.</summary>
    [Fact]
    public void A_service_ticket_is_looked_for_under_the_name_it_carries_in_the_log()
    {
        Assert.Equal(["ion.popa", "ion.popa@UNITATE.LOCAL"], UserInvestigation.NamesInLogs("ion.popa", null, "dc01.unitate.local"));
        Assert.Equal(["ion.popa", "ion.popa@UNITATE.LOCAL"], UserInvestigation.NamesInLogs("ion.popa", new DomainSnapshot { DomainName = "DC=unitate,DC=local" }, "dc01"));
        Assert.Equal(["ion.popa"], UserInvestigation.NamesInLogs("ion.popa", null, "dc01"));            // not known: the page says that service tickets are not looked for
        Assert.Equal(["ion.popa"], UserInvestigation.NamesInLogs("ion.popa", null, "192.0.2.10"));

        var question = UserInvestigation.Query(["o'neil", "o'neil@UNITATE.LOCAL"], new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        Assert.Contains("EventID=4769", question);
        Assert.Contains("Data[@Name='TargetUserName']='o&apos;neil' or Data[@Name='TargetUserName']='o&apos;neil@UNITATE.LOCAL'", question);
        Assert.Contains("@SystemTime>='2026-12-20T10:00:00.000Z'", question);
    }
}
