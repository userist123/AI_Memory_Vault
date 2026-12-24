using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The date until which the accreditation is valid, written beside the „Da” to M01: read as typed, judged on the day of the control, sealed with the answer.</summary>
public class AccreditationDateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = AccreditationDate.DayOf(Now);
    private static readonly ManualCheck Question = ManualChecks.All.Single(q => q.Id == "M01");

    private static ControlReport Report(DateTimeOffset at, params (string Id, ControlStatus Status)[] checks)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30), PeriodEndUtc = at, IsAdministrator = true } };
        foreach (var (id, status) in checks) r.Checks.Add(new ControlCheck(id, "Politici", "Verificarea " + id, status, "Detaliu.", [], ""));
        return r;
    }

    private static ManualCheckResult Yes(int days, string note = "") => new("M01", ManualAnswer.Yes, note, ValidUntil: Day.AddDays(days));

    private static List<string> Printed(ControlReport r, IReadOnlyList<ManualCheckResult> manual, IReadOnlyList<CorrectiveAction>? actions = null, ControlComparison? comparison = null)
    {
        var printed = new List<string>();
        var pdf = Path.Combine(Path.GetTempPath(), "la-acr-" + Guid.NewGuid().ToString("N") + ".pdf");
        ControlReportPdf.TextObserver.Value = printed.Add;
        try { ControlReportPdf.Write(r, pdf, "Ana Ionescu", manual: manual, actions: actions, comparison: comparison); }
        finally { ControlReportPdf.TextObserver.Value = null; File.Delete(pdf); }
        return printed;
    }

    // ---- what was typed ----

    [Theory]
    [InlineData("30.06.2027", "2027-06-30")]
    [InlineData("  30.06.2027\t", "2027-06-30")]
    [InlineData("3.6.2027", "2027-06-03")]
    [InlineData("2027-06-30", "2027-06-30")]
    [InlineData("29.02.2028", "2028-02-29")]
    public void A_whole_date_is_read_as_the_one_that_was_typed(string typed, string expected)
    {
        Assert.True(AccreditationDate.TryRead(typed, out var until, out var problem));
        Assert.Equal((DateOnly.ParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture), ""), (until!.Value, problem));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_box_is_no_date_and_no_problem(string? typed)
    {
        Assert.True(AccreditationDate.TryRead(typed, out var until, out var problem));
        Assert.Equal((null, ""), (until, problem));
    }

    [Theory]
    [InlineData("31.02.2027")]
    [InlineData("29.02.2027")]
    [InlineData("99.99.9999")]
    [InlineData("30/06/27")]
    [InlineData("30/06/2027")]
    [InlineData("30.06.27")]
    [InlineData("06.30.2027")]
    [InlineData("30 . 06 . 2027")]
    [InlineData("30. 06.2027")]
    [InlineData("30.06.20271")]
    [InlineData("30.06.2027x")]
    [InlineData("30.06.2027 10:00")]
    [InlineData("2027-30-06")]
    [InlineData("2027.06.30")]
    [InlineData("20270630")]
    [InlineData("-3.06.2027")]
    [InlineData("iunie 2027")]
    [InlineData("３０.０６.２０２７")]
    [InlineData("30\u200f.06.2027")]
    public void Anything_else_is_refused_with_a_sentence_and_gives_no_date(string typed)
    {
        Assert.False(AccreditationDate.TryRead(typed, out var until, out var problem));
        Assert.Equal((null, AccreditationDate.NotADate), (until, problem));
    }

    [Theory]
    [InlineData("01.01.0001")]
    [InlineData("31.12.9999")]
    [InlineData("31.12.1999")]
    [InlineData("01.01.2100")]
    public void A_year_nobody_means_is_refused(string typed)
    {
        Assert.False(AccreditationDate.TryRead(typed, out var until, out var problem));
        Assert.Equal((null, "Anul trebuie să fie între 2000 și 2099."), (until, problem));
    }

    [Fact]
    public void A_text_of_ten_thousand_characters_is_refused_and_not_repeated()
    {
        foreach (var typed in new[] { new string('3', 10_000), "30.06.2027" + new string('0', 10_000), new string('.', 10_000) })
        {
            Assert.False(AccreditationDate.TryRead(typed, out var until, out var problem));
            Assert.Null(until);
            Assert.Equal(AccreditationDate.NotADate, problem);
        }
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("ro-RO")]
    public void The_language_of_Windows_changes_neither_the_date_read_nor_the_date_printed(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Assert.True(AccreditationDate.TryRead("05.06.2027", out var until, out _));
            Assert.Equal(new DateOnly(2027, 6, 5), until);
            Assert.StartsWith("Acreditarea este valabilă până la 05.06.2027 (", AccreditationDate.Sentence(until!.Value, Day));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    // ---- what a person reads ----

    [Theory]
    [InlineData(189, "Acreditarea este valabilă până la 30.06.2027 (mai sunt 189 de zile), după declarația ofițerului")]
    [InlineData(60, "Acreditarea este valabilă până la 21.02.2027 (mai sunt 60 de zile), după declarația ofițerului")]
    [InlineData(59, "Acreditarea este valabilă până la 20.02.2027 (mai sunt 59 de zile), după declarația ofițerului; pregătiți reînnoirea")]
    [InlineData(5, "Acreditarea este valabilă până la 28.12.2026 (mai sunt 5 zile), după declarația ofițerului; pregătiți reînnoirea")]
    [InlineData(1, "Acreditarea este valabilă până la 24.12.2026 (mai este o zi), după declarația ofițerului; pregătiți reînnoirea")]
    [InlineData(0, "Acreditarea este valabilă până la 23.12.2026 (ziua controlului este ultima), după declarația ofițerului; pregătiți reînnoirea")]
    [InlineData(-1, "Acreditarea declarată a expirat la 22.12.2026")]
    public void The_sentence_says_the_days_left_on_the_day_of_the_control_and_whose_statement_it_is(int days, string expected)
    {
        Assert.Equal(expected, AccreditationDate.Sentence(Day.AddDays(days), Day));
        Assert.Equal(days < 0, AccreditationDate.Expired(Yes(days), Day));
        Assert.Equal(days is >= 0 and < 60, AccreditationDate.RenewalDue(Yes(days), Day));
        Assert.EndsWith("— Da. " + expected, ControlReportPdf.AnswerLine(Question, Yes(days), Day));
        Assert.EndsWith("— Da. " + expected + ". Observație: dosar 12", ControlReportPdf.AnswerLine(Question, Yes(days, "dosar 12"), Day));
    }

    [Fact]
    public void Without_a_date_nothing_more_is_said_than_before()
    {
        ManualCheckResult none = new("M01", ManualAnswer.Yes, "");
        var r = Report(Now, ("P01", ControlStatus.Conform));
        Assert.Equal($"M01 · {Question.Question} — Da", ControlReportPdf.AnswerLine(Question, none, Day));
        Assert.Equal("", ManualChecks.Recall("23.12.2026", none));
        Assert.Equal(ManualChecks.Summary([none]), ManualChecks.Summary([none], Day));
        Assert.DoesNotContain(ControlConclusion.Build(r, [none]).Controller, l => l.Contains("M01"));
        Assert.DoesNotContain(Printed(r, [none]), l => l.Contains("creditarea ", StringComparison.Ordinal));
        Assert.DoesNotContain("ValidUntil", JsonSerializer.Serialize(none));
    }

    [Fact]
    public void A_date_beside_another_answer_or_another_question_is_not_said_and_changes_nothing()
    {
        foreach (var answer in new[] { ManualAnswer.No, ManualAnswer.CannotCheck, ManualAnswer.NotAnswered })
        {
            var a = new ManualCheckResult("M01", answer, "", ValidUntil: Day.AddDays(-5));
            Assert.Equal(answer, ManualChecks.Counted(a, Day));
            Assert.DoesNotContain("creditarea", ControlReportPdf.AnswerLine(Question, a, Day), StringComparison.Ordinal);
        }
        var other = new ManualCheckResult("M05", ManualAnswer.Yes, "", ValidUntil: Day.AddDays(-5));
        Assert.Equal(ManualAnswer.Yes, ManualChecks.Counted(other, Day));
        Assert.Null(AccreditationDate.ExpiredIn([other], Day));
    }

    // ---- an accreditation that had passed counts like a „NU” ----

    [Fact]
    public void An_expired_accreditation_enters_the_conclusion_like_a_NU_and_is_told_as_what_it_is()
    {
        int all = ManualChecks.All.Count;
        var (expired, no) = (Yes(-10, "dosar 12"), new ManualCheckResult("M01", ManualAnswer.No, "dosar 12"));
        Assert.Equal(ManualAnswer.No, ManualChecks.Counted(expired, Day));
        Assert.Equal($"Verificări făcute de controlor: 0 cu răspuns NU · 1 cu acreditarea expirată · 0 nu au putut fi verificate · {all - 1} neverificate · 0 în regulă", ManualChecks.Summary([expired], Day));

        var clean = Report(Now, ("P01", ControlStatus.Conform));
        var (a, b) = (ControlConclusion.Build(clean, [expired]), ControlConclusion.Build(clean, [no]));
        Assert.Equal((b.Verdict, b.Meaning), (a.Verdict, a.Meaning));
        Assert.Equal($"M01 · {Question.Question} — răspuns Da, dar acreditarea declarată a expirat la 13.12.2026. Observație: dosar 12", a.Controller[0]);
        Assert.Equal(b.Controller.Skip(1), a.Controller.Skip(1));   // the same number of questions without an answer

        var (screen, asNo) = (ControlResultScreen.Build(clean, [], manual: [expired]), ControlResultScreen.Build(clean, [], manual: [no]));
        Assert.Equal((asNo.Headline, asNo.Problem, asNo.Found, asNo.Level, asNo.NothingFound), (screen.Headline, screen.Problem, screen.Found, screen.Level, screen.NothingFound));
        Assert.Equal("Critical", screen.Level);
        Assert.StartsWith("O acreditare expirată este o regulă nerespectată", screen.Seriousness);
        Assert.Contains("Scrieți măsura, responsabilul și termenul pentru acreditarea expirată (M01).", screen.NextSteps);

        var both = ControlResultScreen.Build(clean, [], manual: [expired, new("M04", ManualAnswer.No, "")]);
        Assert.Contains("Scrieți măsura, responsabilul și termenul pentru fiecare răspuns NU al controlorului (M04) și pentru acreditarea expirată (M01).", both.NextSteps);
        Assert.StartsWith("ATENȚIE — 2 abateri constatate de controlor", both.Headline);
    }

    [Fact]
    public void The_report_prints_the_expired_accreditation_and_never_calls_it_an_answer_NU()
    {
        var r = Report(Now, ("P01", ControlStatus.Conform));
        var actions = new List<CorrectiveAction>();
        CorrectiveActions.SyncManual(actions, [Yes(-10)], Now);
        var printed = Printed(r, [Yes(-10)], actions);
        Assert.Contains($"M01 · {Question.Question} — Da. Acreditarea declarată a expirat la 13.12.2026", printed);
        Assert.Contains("o verificare automată; acreditarea declarată de controlor a expirat.", printed);
        Assert.Contains(printed, l => l.Contains("abatere constatată de controlor: M01"));
        Assert.DoesNotContain(printed, l => l.Contains("răspuns „NU”"));
        Assert.DoesNotContain(printed, l => l.Contains("M01") && l.Contains("NU.", StringComparison.Ordinal));

        var soon = Printed(r, [Yes(20)]);
        Assert.Contains($"M01 · {Question.Question} — Da. Acreditarea este valabilă până la 12.01.2027 (mai sunt 20 de zile), după declarația ofițerului; pregătiți reînnoirea", soon);
        Assert.Contains("• M01 · Acreditarea este valabilă până la 12.01.2027 (mai sunt 20 de zile), după declarația ofițerului; pregătiți reînnoirea.", soon);   // page 1
        Assert.Contains("o verificare automată.", soon);
        Assert.DoesNotContain(Printed(r, [Yes(200)]), l => l.StartsWith("• M01", StringComparison.Ordinal));
    }

    [Fact]
    public void It_asks_for_a_measure_and_a_carried_one_stays_open_and_says_why()
    {
        var actions = new List<CorrectiveAction>();
        CorrectiveActions.SyncManual(actions, [Yes(-10)], Now);
        var row = Assert.Single(actions);
        Assert.Equal(("M01", CorrectiveState.Deschisa, "Acreditarea declarată la întrebarea M01 a expirat la 13.12.2026."), (row.CheckId, row.State, row.Note));
        row.Measure = "se cere reînnoirea";
        CorrectiveActions.SyncManual(actions, [Yes(300)], Now);      // the date was a mistake and is corrected
        Assert.Equal((CorrectiveState.Inchisa, "Închisă: controlorul a răspuns „Da” la întrebarea M01, cu acreditarea valabilă până la 19.10.2027."), (row.State, row.Note));
        CorrectiveActions.SyncManual(actions, [Yes(-10)], Now);
        Assert.Equal((CorrectiveState.Deschisa, "se cere reînnoirea", "Acreditarea declarată la întrebarea M01 a expirat la 13.12.2026."), (row.State, row.Measure, row.Note));

        var prev = new PreviousControl("x", Now.AddDays(-30), "LAB-PC", [], [new CorrectiveAction { CheckId = "M01", Title = "q", OpenedUtc = Now.AddDays(-30), Measure = "m" }], [Yes(-40)]);
        var plan = CorrectiveActions.Plan([], Now, prev);
        CorrectiveActions.SyncManual(plan, [Yes(-10)], Now);
        Assert.Equal((CorrectiveState.Deschisa, "Rămâne deschisă: acreditarea declarată la întrebarea M01 a expirat la 13.12.2026."), (plan[0].State, plan[0].Note));
        CorrectiveActions.SyncManual(plan, [Yes(300)], Now);
        Assert.Equal((CorrectiveState.Inchisa, "Închisă: controlorul a răspuns „Da” la întrebarea M01 la acest control."), (plan[0].State, plan[0].Note));
    }

    // ---- the day of the control, not of the print ----

    [Fact]
    public void A_control_printed_again_years_later_says_the_same_number_of_days()
    {
        var then = new DateTimeOffset(2020, 1, 1, 10, 0, 0, TimeSpan.Zero);
        ManualCheckResult answer = new("M01", ManualAnswer.Yes, "", ValidUntil: new DateOnly(2020, 6, 30));   // passed long ago for whoever prints now
        var printed = Printed(Report(then, ("P01", ControlStatus.Conform)), [answer]);
        Assert.Contains($"M01 · {Question.Question} — Da. Acreditarea este valabilă până la 30.06.2020 (mai sunt 181 de zile), după declarația ofițerului", printed);
        Assert.DoesNotContain(printed, l => l.Contains("a expirat"));
        // the clock of the station set forward or back changes nothing: only the time of the control is asked
        Assert.Equal(new DateOnly(2020, 1, 1), AccreditationDate.DayOf(then));
    }

    [Fact]
    public void The_day_is_the_one_the_report_prints_for_the_control()
    {
        using var _ = CaseClock.Use(StationClock.Romania);
        var midnight = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);   // 00:30 of 1 January in Romania
        Assert.Equal(ReportClock.Day(midnight), AccreditationDate.Text(AccreditationDate.DayOf(midnight)));
        Assert.Equal(new DateOnly(2027, 1, 1), AccreditationDate.DayOf(midnight));
    }

    /// <summary>The measures were judged on the day of Windows and the date on the day of the case: near midnight a valid accreditation was printed as a deviation without a measure (R29, 1.2).</summary>
    [Fact]
    public void The_measures_and_the_date_are_judged_on_the_same_day()
    {
        var at = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        int otherDay = 0;
        foreach (var hours in new[] { -14, -7, 0, 7, 14 })
            foreach (var time in new[] { at, at.AddHours(11.5) })
            {
                using var _ = CaseClock.Use(TimeZoneInfo.CreateCustomTimeZone("test" + hours, TimeSpan.FromHours(hours), "test", "test"));
                var day = AccreditationDate.DayOf(time);
                if (day != DateOnly.FromDateTime(time.ToLocalTime().DateTime)) otherDay++;
                Assert.DoesNotContain(Printed(Report(time, ("P01", ControlStatus.Conform)), [new("M01", ManualAnswer.Yes, "", ValidUntil: day)], []), l => l.Contains("(M01) nu este stabilită nicio măsură"));
                Assert.Contains(Printed(Report(time, ("P01", ControlStatus.Conform)), [new("M01", ManualAnswer.Yes, "", ValidUntil: day.AddDays(-1))], []), l => l.Contains("(M01) nu este stabilită nicio măsură"));
            }
        Assert.True(otherDay > 0, "whatever the zone of this computer, one of the zones above has another day");
    }

    // ---- the saved control ----

    private sealed record ResultOfAnOlderVersion(string Id, ManualAnswer Answer, string Note, string? By = null);

    [Fact]
    public void The_date_is_saved_sealed_and_recalled_and_an_older_file_reads_as_before()
    {
        var root = Path.Combine(Path.GetTempPath(), "la-acr-case-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = CaseWorkspace.Create(root, new CaseInfo { CaseId = "CASE-ACR", Name = "control", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });
            var answer = Yes(189, "dosar 12");
            var (json, _) = ControlReportPdf.SaveToCase(Report(Now, ("P01", ControlStatus.Conform)), ws, "inspector", manual: [answer, new("M05", ManualAnswer.Yes, "")]);
            var saved = File.ReadAllText(json);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(saved, "\"ValidUntil\": \"2027-06-30\""));
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(saved, "ValidUntil"));   // only where there is a date

            var previous = Assert.Single(ControlArchive.List(root, out _)).Manual!;
            Assert.Equal(answer, previous.Single(m => m.Id == "M01"));
            Assert.Equal("La controlul din 23.12.2026 s-a declarat că acreditarea este valabilă până la 30.06.2027.", ManualChecks.Recall("23.12.2026", previous.Single(m => m.Id == "M01")));
            Assert.Equal("", ManualChecks.Recall("23.12.2026", previous.Single(m => m.Id == "M05")));

            // a version before the field: what it does not know is passed over, and the answer stays
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
            using var whole = JsonDocument.Parse(saved);
            Assert.Equal(new("M01", ManualAnswer.Yes, "dosar 12"), whole.RootElement.GetProperty("ManualChecks").Deserialize<List<ResultOfAnOlderVersion>>(options)![0]);

            // changed by hand: the case says so, exactly as for a changed remark
            Assert.Equal(0, PreReportCheck.ForCase(ws).DocumentsChanged);
            File.SetAttributes(json, FileAttributes.Normal);
            File.WriteAllText(json, saved.Replace("dosar 12", "dosar 13"));
            var note = PreReportCheck.ForCase(ws);
            Assert.Equal(1, note.DocumentsChanged);
            File.WriteAllText(json, saved.Replace("2027-06-30", "2029-06-30"));
            var date = PreReportCheck.ForCase(ws);
            Assert.Equal((note.DocumentsChanged, note.DocumentsNote), (date.DocumentsChanged, date.DocumentsNote));
            File.WriteAllText(json, saved);
            Assert.Equal(0, PreReportCheck.ForCase(ws).DocumentsChanged);

            // a file of a version before this field, and one with a date that is none: the first reads as before, the second is told as damaged, never guessed
            File.WriteAllText(json, """{"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-12-01T10:00:00+00:00"},"Checks":[],"ManualChecks":[{"Id":"M01","Answer":"Yes","Note":""}]}""");
            Assert.Equal([new("M01", ManualAnswer.Yes, "")], Assert.Single(ControlArchive.List(root, out _)).Manual!);
            File.WriteAllText(json, """{"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-12-01T10:00:00+00:00"},"Checks":[],"ManualChecks":[{"Id":"M01","Answer":"Yes","Note":"","ValidUntil":"99.99.9999"}]}""");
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
    public void The_next_control_prints_the_date_declared_at_the_one_before()
    {
        var prev = new PreviousControl("x", Now.AddDays(-200), "LAB-PC", [], [], [Yes(-20)]);
        var printed = Printed(Report(Now, ("P01", ControlStatus.Conform)), [], comparison: ControlComparison.Compare(prev, []));
        Assert.Contains("La controlul din 06.06.2026 s-a declarat că acreditarea este valabilă până la 03.12.2026.", printed);
    }
}
