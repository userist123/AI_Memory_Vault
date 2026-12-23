using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T7: page 1 tells the controller's own „NU”, only a repair is called a repair, the application's reports are not evidence.</summary>
public class ControlReportPage1Wave16Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static ControlCheck C(string id, ControlStatus s, string rec = "") => new(id, "Politici", "Verificarea " + id, s, "Detaliu.", [], rec);
    private static ControlReport Report(params ControlCheck[] checks)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, IsAdministrator = true } };
        r.Checks.AddRange(checks);
        return r;
    }
    private static List<ManualCheckResult> No(string note = "Procedura este veche") => [new("M02", ManualAnswer.No, note)];

    [Fact]
    public void A_NU_of_the_controller_reaches_the_conclusion_with_its_note_and_the_unanswered_are_counted()
    {
        var box = ControlConclusion.Build(Report(C("P01", ControlStatus.Conform)), No());
        Assert.Contains("abatere constatată de controlor: M02", box.Verdict);
        Assert.Contains(box.Controller, l => l.StartsWith("M02 · ") && l.Contains("Observație: Procedura este veche"));
        Assert.Contains(box.Controller, l => l.Contains($"fără răspuns: {ManualChecks.All.Count - 1} din {ManualChecks.All.Count}"));
        Assert.DoesNotContain("Nu s-a găsit nimic neconform", box.Meaning);
    }

    [Fact]
    public void A_NU_asks_for_a_measure_and_page_1_never_says_all_have_one_without_it()
    {
        var checks = new[] { C("P01", ControlStatus.Neconform) };
        var actions = CorrectiveActions.Plan(checks, Now, null);
        var before = ControlReportPdf.MeasuresSummary(actions, DateOnly.FromDateTime(Now.UtcDateTime), checks, No());
        Assert.Contains(before, l => l.Contains("(M02) nu este stabilită nicio măsură"));

        CorrectiveActions.SyncManual(actions, No(), Now);
        Assert.Contains(actions, a => a.CheckId == "M02" && a.NeedsMeasure && a.NeedsResponsible && a.NeedsDeadline);
        var after = ControlReportPdf.MeasuresSummary(actions, DateOnly.FromDateTime(Now.UtcDateTime), checks, No());
        Assert.StartsWith("2 neconformități deschise", after[0]);
        Assert.Contains(after, l => l.Contains("din răspunsurile controlorului: M02"));
        CorrectiveActions.SyncManual(actions, [new("M02", ManualAnswer.Yes, "")], Now);
        Assert.DoesNotContain(actions, a => a.CheckId == "M02");
    }

    [Fact]
    public void A_carried_NU_closes_only_on_Da_and_is_recalled_beside_the_question()
    {
        var old = new CorrectiveAction { CheckId = "M02", Title = "q", OpenedUtc = Now.AddDays(-30), Measure = "m" };
        var prev = new PreviousControl("x", Now.AddDays(-30), "LAB-PC", [C("P01", ControlStatus.Conform)], [old], No());
        var plan = CorrectiveActions.Plan([C("P01", ControlStatus.Conform)], Now, prev);
        Assert.Contains("nu s-a răspuns „Da”", Assert.Single(plan).Note);
        CorrectiveActions.SyncManual(plan, [new("M02", ManualAnswer.Yes, "")], Now);
        Assert.Equal(CorrectiveState.Inchisa, Assert.Single(plan).State);
        var compared = ControlComparison.Compare(prev, [C("P01", ControlStatus.Conform)]);
        Assert.Equal("La controlul din 23.11.2026 răspunsul a fost NU: Procedura este veche", ManualChecks.Recall("23.11.2026", compared.PreviousManual.Single()));
    }

    [Fact]
    public void Only_a_non_conformity_that_became_CONFORM_is_called_remedied()
    {
        var prev = new PreviousControl("x", Now.AddDays(-30), "LAB-PC",
            [C("P23", ControlStatus.Neconform), C("P26", ControlStatus.Neconform), C("A11", ControlStatus.Nedeterminat)]);
        var cmp = ControlComparison.Compare(prev, [C("P23", ControlStatus.Conform), C("P26", ControlStatus.DeVerificat), C("A11", ControlStatus.Conform)]);
        Assert.Contains("1 remediată, 2 alte schimbări fără remediere constatată", cmp.Summary);
        var lines = ControlComparison.SectionLines(cmp).Select(l => l.Text).ToList();
        string Under(string id) => lines.Take(lines.FindIndex(l => l.StartsWith(id))).Last(l => !l.Contains('→'));
        Assert.StartsWith("Remediate", Under("P23"));
        Assert.StartsWith("Neconstatate ca remediate", Under("P26"));
        Assert.StartsWith("Verificate acum, nedeterminate", Under("A11"));
    }

    [Fact]
    public void The_officer_closes_a_DE_VERIFICAT_measure_with_reason_and_name_and_it_is_not_said_as_constated()
    {
        var checks = new[] { C("P26", ControlStatus.DeVerificat), C("P01", ControlStatus.Neconform) };
        CorrectiveAction Open(string id) => new() { CheckId = id, Title = id, OpenedUtc = Now, Measure = "m" };
        Assert.NotNull(CorrectiveActions.CloseByOfficer(Open("P01"), checks, "motiv", "Ion Popescu", Now));
        Assert.NotNull(CorrectiveActions.CloseByOfficer(Open("P26"), checks, " ", "Ion Popescu", Now));
        var a = Open("P26");
        Assert.Null(CorrectiveActions.CloseByOfficer(a, checks, "Textul a fost văzut la pornire", "Ion Popescu", Now));
        var lines = CorrectiveActions.SectionLines([a], DateOnly.FromDateTime(Now.UtcDateTime));
        var line = Assert.Single(lines, l => l.Text.StartsWith("P26 "));
        Assert.Contains("ÎNCHISĂ DE OFIȚER", line.Text);
        Assert.Contains("Închisă de ofițer (Ion Popescu), cu motivul: Textul a fost văzut la pornire. Programul nu a constatat remedierea.", line.Text);
    }

    [Fact]
    public void An_earlier_report_in_the_case_is_not_evidence_and_a_changed_one_is_still_said()
    {
        var root = Path.Combine(Path.GetTempPath(), "w16_" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = CaseWorkspace.Create(root, new CaseInfo { CaseId = "CASE-W16", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });
            var file = Path.Combine(ws.Root, "Reports", "r.pdf");
            File.WriteAllText(file, "raport");
            ws.RegisterStored(file, "live:LAB-PC", "control", "control_report_pdf", LogAnalyzer.Dfir.Model.TemporalType.Derived, "ControlReportPdf", "1");
            var pre = PreReportCheck.ForCase(ws);
            Assert.Equal(0, pre.Total);
            Assert.Equal("", pre.DocumentsNote);
            File.SetAttributes(file, FileAttributes.Normal);
            File.WriteAllText(file, "schimbat");
            pre = PreReportCheck.ForCase(ws);
            Assert.Equal(0, pre.Changed);
            Assert.False(pre.BlocksConfirmed);
            Assert.Contains("(nu sunt probe): 1 modificate", pre.Line);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
        }
    }
}
