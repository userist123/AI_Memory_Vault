using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The date of the accreditation beside the „Da” to M01, on the page of the control: what is said under the box, and that the page counts again with it.</summary>
[Collection("LicenseGate")]
public sealed class AccreditationDatePageTests
{
    private static ManualCheckItem Q(ControlBench b, string id = "M01") => b.Vm.ManualItems.Single(x => x.Check.Id == id);
    private static string Text(DateOnly d) => AccreditationDate.Text(d);
    private static DateOnly Day(ControlBench b) => AccreditationDate.DayOf(((ControlReport)b.Field("_report")!).Facts.CollectedUtc);

    [Fact]
    public void The_box_is_only_beside_the_Da_of_the_accreditation_and_may_stay_empty()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var m = Q(b);
        Assert.False(m.AsksDate);
        m.IsYes = true;
        Assert.True(m.AsksDate);
        Assert.Equal(("", false, new ManualCheckResult("M01", ManualAnswer.Yes, "")), (m.ValidUntilNote, m.ValidUntilNeedsCare, m.ToResult()));
        Q(b, "M05").IsYes = true;
        Assert.False(Q(b, "M05").AsksDate);

        var until = Day(b).AddDays(400);
        m.ValidUntil = Text(until);
        Assert.Equal(new ManualCheckResult("M01", ManualAnswer.Yes, "", ValidUntil: until), m.ToResult());
        Assert.Equal($"Acreditarea este valabilă până la {Text(until)} (mai sunt 400 de zile), după declarația ofițerului.", m.ValidUntilNote);
        Assert.False(m.ValidUntilNeedsCare);
        m.IsNo = true;   // the date belongs to the „Da”
        Assert.Equal((false, "", new ManualCheckResult("M01", ManualAnswer.No, "")), (m.AsksDate, m.ValidUntilNote, m.ToResult()));
        m.IsYes = true;
        Assert.Equal(until, m.ToResult().ValidUntil);

        m.Clear();
        Assert.Equal(("", ManualAnswer.NotAnswered), (m.ValidUntil, m.Answer));
        m.IsYes = true;
        Assert.Null(m.ToResult().ValidUntil);
    }

    [Theory]
    [InlineData("31.02.2027")]
    [InlineData("30/06/27")]
    [InlineData("99.99.9999")]
    [InlineData("01.01.0001")]
    public void A_date_that_is_not_understood_is_told_and_the_answer_does_not_count_until_it_is_put_right(string typed)
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var m = Q(b);
        m.IsYes = true;
        Assert.EndsWith("· 1 în regulă", b.Vm.ManualSummary);
        m.ValidUntil = typed;
        Assert.Contains("Cât timp data nu este înțeleasă, răspunsul nu se socotește, iar întrebarea rămâne neverificată în raport.", m.ValidUntilNote);
        Assert.True(m.ValidUntilNeedsCare);
        Assert.Equal(new ManualCheckResult("M01", ManualAnswer.NotAnswered, ""), m.ToResult());
        Assert.EndsWith("· 0 în regulă", b.Vm.ManualSummary);
        m.ValidUntil = "";
        Assert.Equal(("", ManualAnswer.Yes), (m.ValidUntilNote, m.ToResult().Answer));
        Assert.EndsWith("· 1 în regulă", b.Vm.ManualSummary);
    }

    [Fact]
    public void An_expired_accreditation_asks_for_its_measure_and_is_counted_apart_from_the_answers_NU()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var m = Q(b);
        m.IsYes = true;
        var past = Day(b).AddDays(-1);
        m.ValidUntil = Text(past);
        Assert.Equal($"Acreditarea declarată a expirat la {Text(past)}. Se socotește ca o abatere, la fel ca un răspuns „NU”, și cere o măsură.", m.ValidUntilNote);
        Assert.True(m.ValidUntilNeedsCare);
        Assert.Contains("· 1 cu acreditarea expirată ·", b.Vm.ManualSummary);
        var row = b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M01");
        Assert.Equal((CorrectiveState.Deschisa, $"Acreditarea declarată la întrebarea M01 a expirat la {Text(past)}."), (row.State, row.Note));
        Assert.Contains("o abatere constatată de controlor", b.Vm.Result!.Headline);
        Assert.EndsWith("; acreditarea declarată de dumneavoastră a expirat", b.Vm.Summary);
        Assert.Equal(1, b.Vm.ResultCounts.Single(c => c.Label == "Acreditare expirată, după declarația dumneavoastră").Count);
        Assert.DoesNotContain("„NU”", b.Vm.Summary);

        m.ValidUntil = Text(past.AddDays(1));   // the day of the control is still a valid one
        Assert.EndsWith("pregătiți reînnoirea.", m.ValidUntilNote);
        Assert.DoesNotContain(b.Vm.CorrectiveActionItems, a => a.CheckId == "M01");
        Assert.DoesNotContain("abatere", b.Vm.Result!.Headline);
        Assert.DoesNotContain("expirat", b.Vm.Summary);
        Assert.DoesNotContain(b.Vm.ResultCounts, c => c.Label.Contains("expirată"));
    }

    [Fact]
    public void The_date_is_judged_on_the_day_of_the_control_and_not_on_the_day_of_the_look()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        var then = new DateTimeOffset(2024, 1, 10, 10, 0, 0, TimeSpan.Zero);
        b.Set("_report", new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = then, PeriodStartUtc = then.AddDays(-30) } });
        typeof(StationControlViewModel).GetMethod("RebuildCorrectiveActions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(b.Vm, null);
        var m = Q(b);
        m.IsYes = true;
        m.ValidUntil = "10.01.2025";
        Assert.Equal("Acreditarea este valabilă până la 10.01.2025 (mai sunt 366 de zile), după declarația ofițerului.", m.ValidUntilNote);
        Assert.DoesNotContain(b.Vm.CorrectiveActionItems, a => a.CheckId == "M01");
    }

    [Fact]
    public void An_expired_accreditation_written_after_the_officer_closed_the_measure_opens_it_again_and_is_told()
    {
        using var b = new ControlBench(audit: true);
        using var nobodyRequired = LogAnalyzer.Dfir.Auth.OperatorIdentity.Scope(null, false);
        b.Finish("P01");
        var m = Q(b);
        m.IsNo = true;
        b.Vm.AskCloseReason = (_, _) => "Actul nou a fost adus";
        var row = b.Vm.CorrectiveActionItems.Single(a => a.CheckId == "M01");
        b.Vm.CloseByOfficerCommand.Execute(new[] { row }.ToList());
        var closedBy = row.ClosedBy;
        m.IsYes = true;
        Assert.Equal(CorrectiveState.Inchisa, row.State);

        m.ValidUntil = "01.02.2020";
        Assert.Equal((CorrectiveState.Deschisa, $"Redeschisă: la întrebarea M01 s-a scris o acreditare expirată după ce ofițerul ({closedBy}) închisese măsura."), (row.State, row.Note));
        Assert.Equal($"Măsura M01, închisă de {closedBy}, este din nou deschisă, pentru că acreditarea scrisă la întrebarea ei a expirat; redeschiderea este trecută în jurnalul de audit și apare în raport.", b.Vm.MeasuresStatus);
        Assert.EndsWith("answer=Da, acreditare expirată", Assert.Single(ControlBench.Audited(StationControlViewModel.MeasureReopenedEvent)));
    }

    [Fact]
    public void A_date_typed_after_the_report_was_saved_makes_that_report_an_old_one()
    {
        using var b = new ControlBench();
        b.Finish("P01");
        Q(b).IsYes = true;
        b.Set("_lastReportPdf", "raport.pdf");
        b.Set("_typedUnsaved", false);
        Q(b).ValidUntil = "30.06.2090";
        Assert.Null(b.Field("_lastReportPdf"));
        Assert.Equal(true, b.Field("_typedUnsaved"));
    }

    [Fact]
    public void The_page_has_the_box_with_its_label_and_shows_what_the_date_means()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "LogAnalyzer.slnx"))) d = d.Parent;
        var page = XDocument.Load(Path.Combine(d.FullName, "LogAnalyzer.App", "Views", "StationControlView.xaml"));
        var box = page.Descendants().Single(e => e.Name.LocalName == "TextBox" && ((string?)e.Attribute("Text"))?.StartsWith("{Binding ValidUntil,") == true);
        Assert.Contains("UpdateSourceTrigger=PropertyChanged", (string?)box.Attribute("Text"));   // a date typed right before „Salvează” is not lost
        Assert.Null(box.Attribute("MaxLength"));                                                  // a text cut by the box could become another date
        Assert.Contains("(zz.ll.aaaa; puteți lăsa gol)", (string?)((XElement)box.PreviousNode!).Attribute("Text"));
        Assert.Contains("{Binding AsksDate,", (string?)box.Parent!.Attribute("Visibility"));
        Assert.Contains(page.Descendants(), e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("Text") == "{Binding ValidUntilNote}");
        Assert.All(new[] { "AsksDate", "ValidUntil", "ValidUntilNote", "ValidUntilNeedsCare" }, p => Assert.NotNull(typeof(ManualCheckItem).GetProperty(p)));
    }

    /// <summary>
    /// After „Control nou” the date typed again was judged on the day of the old control, until the new one ended (R29, 1.2): a date that has passed since then was told as valid.
    /// </summary>
    [Fact]
    public void After_a_new_control_the_date_is_judged_on_today_and_not_on_the_day_of_the_old_one()
    {
        using var b = new ControlBench();
        var old = DateTimeOffset.UtcNow.AddDays(-30);
        b.Set("_report", new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = old, PeriodStartUtc = old.AddDays(-30) } });
        typeof(StationControlViewModel).GetMethod("RebuildCorrectiveActions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(b.Vm, null);
        Assert.Equal(AccreditationDate.DayOf(old), Q(b).ControlDay);

        b.Vm.FlowRestartCommand.Execute(null);
        Assert.False(b.HasControl);
        Assert.All(b.Vm.ManualItems, m => Assert.Null(m.ControlDay));
        Q(b).IsYes = true;
        Q(b).ValidUntil = Text(AccreditationDate.DayOf(old).AddDays(1));   // valid on the day of the old control, not today
        Assert.True(Q(b).ValidUntilNeedsCare);
    }
}
