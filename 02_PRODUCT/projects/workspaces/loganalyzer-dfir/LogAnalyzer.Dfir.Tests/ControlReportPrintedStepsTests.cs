using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T10: the printed control report asks only what is still to do, names what the officer closed and points where the lists really are (T10-13).</summary>
public class ControlReportPrintedStepsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string Who = "Ion Popescu (cont: control.demo)";

    private static ControlReport Report(params (string Id, ControlStatus Status)[] checks)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-30), PeriodEndUtc = Now, IsAdministrator = true } };
        foreach (var (id, status) in checks) r.Checks.Add(new ControlCheck(id, "Politici", "Verificarea " + id, status, "Detaliu.", [], ""));
        return r;
    }

    private static CorrectiveAction Complete(string id) => new() { CheckId = id, Title = "q", OpenedUtc = Now, Measure = "m", Responsible = "r", Deadline = "31.12.2099" };

    private static List<string> Printed(ControlReport r, ControlResultScreen? result, IReadOnlyList<ManualCheckResult>? manual, IReadOnlyList<CorrectiveAction>? actions)
    {
        var printed = new List<string>();
        var pdf = Path.Combine(Path.GetTempPath(), "la-steps-" + Guid.NewGuid().ToString("N") + ".pdf");
        ControlReportPdf.TextObserver.Value = printed.Add;
        try { ControlReportPdf.Write(r, pdf, "Ana Ionescu", manual: manual, actions: actions, result: result); }
        finally { ControlReportPdf.TextObserver.Value = null; File.Delete(pdf); }
        return printed;
    }

    [Fact]
    public void The_steps_are_counted_again_when_the_report_is_printed()
    {
        List<ManualCheckResult> no = [new("M02", ManualAnswer.No, ""), new("M04", ManualAnswer.No, "")];
        var r = Report(("P01", ControlStatus.Neconform));
        var asked = ControlResultScreen.Build(r, [], manual: no);
        Assert.Contains(asked.NextSteps, s => s.Contains("fiecare răspuns NU al controlorului (M02, M04)"));
        Assert.Same(asked, asked.WithMeasures([new CorrectiveAction { CheckId = "M02" }, new CorrectiveAction { CheckId = "M04" }]));

        var closed = new CorrectiveAction { CheckId = "M04", State = CorrectiveState.Inchisa, ClosedBy = Who };
        Assert.Contains(asked.WithMeasures([new CorrectiveAction { CheckId = "M02" }, closed]).NextSteps, s => s.EndsWith("controlorului (M02)."));
        // the page puts its own lines first and they stay first; the step comes back when the measure is emptied
        var paged = asked with { NextSteps = ["Reparați profilul.", .. asked.NextSteps] };
        var done = paged.WithMeasures([Complete("M02"), closed]);
        Assert.DoesNotContain(done.NextSteps, s => s.StartsWith("Scrieți măsura"));
        Assert.Equal("Reparați profilul.", done.NextSteps[0]);
        Assert.Equal(paged.NextSteps, done.WithMeasures([new CorrectiveAction { CheckId = "M02" }]).NextSteps);

        var printed = Printed(r, asked, no, [Complete("P01"), Complete("M02"), closed]);
        Assert.Contains(printed, l => l.StartsWith("• Deschideți fiecare verificare NECONFORMĂ"));
        Assert.DoesNotContain(printed, l => l.Contains("Scrieți măsura"));
        Assert.Contains(Printed(r, asked, no, [Complete("P01"), new CorrectiveAction { CheckId = "M02" }, closed]), l => l.EndsWith("controlorului (M02)."));

        // nothing is left to do: no heading without lines
        var clean = Report(("P01", ControlStatus.Conform));
        var only = ControlResultScreen.Build(clean, [], manual: no);
        Assert.Contains("Ce urmează?", Printed(clean, only, no, [new CorrectiveAction { CheckId = "M02" }, closed]));
        Assert.DoesNotContain("Ce urmează?", Printed(clean, only, no, [Complete("M02"), closed]));
    }

    [Fact]
    public void Page_1_names_the_measures_the_officer_closed()
    {
        var closed = new CorrectiveAction { CheckId = "M02", Title = "q", State = CorrectiveState.Inchisa, ClosedBy = Who, Note = "Închisă de ofițer." };
        const string line = "Închisă de ofițer, nu de program: M02, de " + Who + ". Motivul este în secțiunea „" + CorrectiveActions.SectionTitle + "”.";
        Assert.Equal(["Nicio neconformitate deschisă.", line], ControlReportPdf.MeasuresSummary([closed], new DateOnly(2026, 12, 23)));
        Assert.Contains(line, ControlReportPdf.MeasuresSummary([Complete("P01"), closed], new DateOnly(2026, 12, 23)));
        Assert.Contains("• " + line, Printed(Report(("P01", ControlStatus.Neconform)), null, null, [Complete("P01"), closed]));
        // closed by the program, because the check is CONFORM: not the officer's act
        var byProgram = new CorrectiveAction { CheckId = "P02", State = CorrectiveState.Inchisa };
        Assert.Equal(["Nicio neconformitate deschisă."], ControlReportPdf.MeasuresSummary([byProgram], new DateOnly(2026, 12, 23)));
    }

    [Fact]
    public void The_printed_report_points_to_the_list_of_unread_sources_where_it_really_is()
    {
        var r = Report(("P01", ControlStatus.Nedeterminat));
        foreach (var c in new[] { "Security", "System", "Defender" }) r.Facts.Coverage.Add(new ChannelCoverage(c, null, 0, false, "acces refuzat"));
        // the words of the page, where the list is under the checks
        var screen = ControlResultScreen.Build(r, []) with { Trust = "Probe parțiale: surse necitite: 3 surse (numite în lista de sub verificări)." };
        var said = Printed(r, screen, null, null).Single(l => l.StartsWith("Sunt probele de încredere?"));
        Assert.Contains("3 surse necitite (numite mai jos, înaintea verificărilor)", said);
        Assert.DoesNotContain("sub verificări", said);
        Assert.DoesNotContain("vezi raportul", said);
        var source = File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.Dfir.Windows", "Audit", "ControlReportPdf.cs"));   // the list itself, printed before „1. Verificări”
        Assert.InRange(source.IndexOf("Sursă necitită: ", StringComparison.Ordinal), 1, source.IndexOf("(\"1. Verificări\")", StringComparison.Ordinal));
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "LogAnalyzer.slnx"))) d = d.Parent;
        return d.FullName;
    }
}
