using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Tester T10: the controller's answer „Nu se aplică”, with its reason, in the report, in the measures and in the saved control (T10-10).</summary>
public class ControlReportNotApplicableTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string Reason = "Stația nu primește date din afară", Who = "Ion Popescu (cont: control.demo)";

    private static ControlReport Report(params (string Id, ControlStatus Status)[] checks)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-30), PeriodEndUtc = Now, IsAdministrator = true } };
        foreach (var (id, status) in checks) r.Checks.Add(new ControlCheck(id, "Politici", "Verificarea " + id, status, "Detaliu.", [], ""));
        return r;
    }

    private static List<ManualCheckResult> Apart(string reason = Reason) => [new("M04", ManualAnswer.NotApplicable, reason, Who)];
    private static CorrectiveAction Complete(string id) => new() { CheckId = id, Title = "q", OpenedUtc = Now, Measure = "m", Responsible = "r", Deadline = "31.12.2099" };

    private static List<string> Printed(ControlReport r, ControlResultScreen? result, IReadOnlyList<ManualCheckResult>? manual, IReadOnlyList<CorrectiveAction>? actions)
    {
        var printed = new List<string>();
        var pdf = Path.Combine(Path.GetTempPath(), "la-na-" + Guid.NewGuid().ToString("N") + ".pdf");
        ControlReportPdf.TextObserver.Value = printed.Add;
        try { ControlReportPdf.Write(r, pdf, "Ana Ionescu", manual: manual, actions: actions, result: result); }
        finally { ControlReportPdf.TextObserver.Value = null; File.Delete(pdf); }
        return printed;
    }

    [Fact]
    public void Not_applicable_is_neither_in_order_nor_a_deviation_and_counts_only_with_its_reason()
    {
        int all = ManualChecks.All.Count;
        Assert.Equal($"Verificări făcute de controlor: 0 cu răspuns NU · 0 nu au putut fi verificate · {all - 1} neverificate · 0 în regulă · 1 nu se aplică", ManualChecks.Summary(Apart()));
        Assert.Equal($"Verificări făcute de controlor: 0 cu răspuns NU · 0 nu au putut fi verificate · {all} neverificate · 0 în regulă", ManualChecks.Summary(Apart("  ")));
        Assert.Equal(ManualAnswer.NotAnswered, ManualChecks.Counted(Apart(" ")[0]));
        Assert.Equal(ManualAnswer.NotAnswered, ManualChecks.Counted(new("M04", (ManualAnswer)99, "x")));   // an answer this version does not know
        Assert.Empty(ManualChecks.Deviations(Apart()));

        var without = ControlConclusion.Build(Report(("P01", ControlStatus.Conform)), []);
        var with = ControlConclusion.Build(Report(("P01", ControlStatus.Conform)), Apart());
        Assert.Equal((without.Verdict, without.Meaning), (with.Verdict, with.Meaning));
        Assert.Contains($"Întrebări care nu se aplică în această unitate, după răspunsul controlorului: 1 din {all} (M04). Motivele sunt în secțiunea 1b.", with.Controller);
        Assert.Contains(with.Controller, l => l.Contains($"fără răspuns: {all - 1} din {all}"));
        Assert.DoesNotContain(ControlConclusion.Build(Report(("P01", ControlStatus.Conform)), Apart("")).Controller, l => l.Contains("nu se aplică"));

        var (a, b) = (ControlResultScreen.Build(Report(("P01", ControlStatus.Conform)), []), ControlResultScreen.Build(Report(("P01", ControlStatus.Conform)), [], manual: Apart()));
        Assert.Equal((a.Headline, a.Level, a.Problem, a.Found), (b.Headline, b.Level, b.Problem, b.Found));
        Assert.Equal(a.NextSteps, b.NextSteps);
    }

    [Fact]
    public void Section_1b_prints_the_answer_with_its_reason_and_the_person_who_gave_it()
    {
        var q = ManualChecks.All.Single(x => x.Id == "M04");
        var line = $"M04 · {q.Question} — NU SE APLICĂ. Motivul: {Reason}. A răspuns: {Who}.";
        var printed = Printed(Report(("P01", ControlStatus.Conform)), null, Apart(), null);
        Assert.Contains(line, printed);
        Assert.Contains(ControlReportPdf.NotApplicableNote, printed);
        Assert.Contains(printed, l => l.Contains("nu se aplică în această unitate") && l.Contains("(M04)"));   // page 1

        var plain = Printed(Report(("P01", ControlStatus.Conform)), null, [new("M04", ManualAnswer.No, "lipsă")], null);
        Assert.Contains($"M04 · {q.Question} — NU. Observație: lipsă", plain);
        Assert.DoesNotContain(ControlReportPdf.NotApplicableNote, plain);
        Assert.EndsWith("— Neverificat", ControlReportPdf.AnswerLine(q, Apart("")[0]));
    }

    [Fact]
    public void The_saved_control_keeps_the_answer_and_an_older_or_a_changed_file_never_gives_a_better_one()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-na-case-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = CaseWorkspace.Create(root, new CaseInfo { CaseId = "CASE-CTRL", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });
            var (json, _) = ControlReportPdf.SaveToCase(Report(("P01", ControlStatus.Conform)), ws, "inspector", manual: [.. Apart(), new("M05", ManualAnswer.Yes, "")]);
            var saved = File.ReadAllText(json);
            Assert.DoesNotContain("\"By\": null", saved);

            var previous = Assert.Single(ControlArchive.List(root, out _));
            Assert.Equal(Apart()[0], previous.Manual!.Single(m => m.Id == "M04"));
            var compared = ControlComparison.Compare(previous, []);
            Assert.Equal($"La controlul din 23.12.2026 răspunsul a fost „Nu se aplică”: {Reason}", ManualChecks.Recall("23.12.2026", compared.PreviousManual.Single(m => m.Id == "M04")));
            Assert.Equal("", ManualChecks.Recall("23.12.2026", compared.PreviousManual.Single(m => m.Id == "M05")));

            // a file of a version before this answer: the three old answers and no name (the saved file is read-only; who changes it takes that off first)
            File.SetAttributes(json, FileAttributes.Normal);
            File.WriteAllText(json, """{"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-12-01T10:00:00+00:00"},"Checks":[],"ManualChecks":[{"Id":"M01","Answer":"Yes","Note":""},{"Id":"M02","Answer":"No","Note":"veche"},{"Id":"M03","Answer":"CannotCheck","Note":""}]}""");
            Assert.Equal([new("M01", ManualAnswer.Yes, ""), new("M02", ManualAnswer.No, "veche"), new("M03", ManualAnswer.CannotCheck, "")], Assert.Single(ControlArchive.List(root, out _)).Manual!);

            File.WriteAllText(json, """{"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-12-01T10:00:00+00:00"},"Checks":[],"ManualChecks":[{"Id":"M01","Answer":77,"Note":"x"}]}""");
            Assert.Equal(ManualAnswer.NotAnswered, ManualChecks.Counted(Assert.Single(ControlArchive.List(root, out _)).Manual!.Single()));
            File.WriteAllText(json, """{"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-12-01T10:00:00+00:00"},"Checks":[],"ManualChecks":[{"Id":"M01","Answer":"Perfect","Note":"x"}]}""");
            Assert.Empty(ControlArchive.List(root, out var problems));
            Assert.Single(problems);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void It_asks_for_no_measure_and_a_measure_of_an_earlier_control_stays_open_and_says_why()
    {
        var actions = new List<CorrectiveAction>();
        CorrectiveActions.SyncManual(actions, Apart(), Now);
        Assert.Empty(actions);

        var prev = new PreviousControl("x", Now.AddDays(-30), "LAB-PC", [], [Complete("M04")], [new("M04", ManualAnswer.No, "")]);
        var plan = CorrectiveActions.Plan([], Now, prev);
        CorrectiveActions.SyncManual(plan, Apart(), Now);
        var row = Assert.Single(plan);
        Assert.Equal(CorrectiveState.Deschisa, row.State);
        Assert.StartsWith("Rămâne deschisă: la acest control s-a răspuns că întrebarea M04 nu se aplică, nu „Da”.", row.Note);
        // the glossary explains „NU SE APLICĂ” of the automatic checks (the edition): not the controller's answer, so it is not listed for it
        Assert.DoesNotContain(TermCatalog.AppendixLines(ControlReportPdf.Corpus(Report(("P01", ControlStatus.Conform)), manual: Apart(), actions: plan)), l => l.StartsWith("NU SE APLICĂ"));
        CorrectiveActions.SyncManual(plan, Apart(""), Now);   // without the reason it is no answer
        Assert.Contains("nu s-a răspuns „Da”", row.Note);
    }
}
