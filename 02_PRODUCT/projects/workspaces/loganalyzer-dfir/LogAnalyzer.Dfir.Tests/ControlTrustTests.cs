using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>"Sunt probele de încredere?" says only what was checked, and a NEDETERMINAT says its own cause (customer run of 2026-12-22).</summary>
public sealed class ControlTrustTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);

    private static StationFacts Facts(int logDays = 90, int clears = 0)
    {
        var start = Now.AddDays(-90);
        var oldest = logDays >= 90 ? start.AddDays(-1) : Now.AddDays(-logDays).AddHours(-2);
        var f = new StationFacts
        {
            Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = start, PeriodEndUtc = Now, IsAdministrator = true,
            Coverage = { new ChannelCoverage("Security", oldest, 100, true, ""), new ChannelCoverage("System", oldest, 100, true, "") },
        };
        for (int i = 0; i < clears; i++) f.Logs.Add(new LogFact("Security", 1102, Now.AddDays(-1), 10 + i, "", new Dictionary<string, string>()));
        return f;
    }

    private static ControlReport Report(StationFacts f, int undetermined = 0, UndeterminedCause cause = UndeterminedCause.SursaNecitita)
    {
        var r = new ControlReport { Facts = f };
        r.Checks.Add(new ControlCheck("C01", "Conturi", "Conturi", ControlStatus.Conform, "d", [], ""));
        for (int i = 0; i < undetermined; i++)
            r.Checks.Add(new ControlCheck($"X{i:00}", "Zona", "T", ControlStatus.Nedeterminat, "d", [], "") { Cause = cause });
        return r;
    }

    private static string Trust(ControlReport r) => ControlResultScreen.Build(r, []).Trust;

    [Fact]
    public void With_whole_logs_and_nothing_undetermined_it_names_the_period_and_never_says_complete()
    {
        var t = Trust(Report(Facts()));
        Assert.Equal("Sursele citite acoperă toată perioada controlului (90 de zile).", t);
        Assert.DoesNotContain("complete", t);
    }

    [Fact]
    public void A_channel_that_begins_later_is_named_with_its_start_and_is_not_said_to_cover_the_period()
    {
        var f = Facts();
        var late = f.PeriodStartUtc.AddDays(88);
        f.Coverage.Add(new ChannelCoverage("Microsoft-Windows-PowerShell/Operational", late, 5, true, ""));
        f.Coverage.Add(new ChannelCoverage("Microsoft-Windows-Partition/Diagnostic", null, 0, true, ""));

        var t = Trust(Report(f));

        Assert.DoesNotContain("Sursele citite acoperă toată perioada", t);
        Assert.Contains("Acoperă toată perioada controlului (90 de zile) jurnalele: Securitate, Sistem.", t);
        Assert.Contains($"Încep mai târziu decât perioada: Microsoft-Windows-PowerShell/Operational (de la {ReportClock.Stamp(late)}).", t);
        Assert.Contains("Fără niciun eveniment, deci fără perioadă cunoscută: Microsoft-Windows-Partition/Diagnostic.", t);
    }

    [Fact]
    public void Short_logs_are_said_with_the_days_they_cover()
    {
        var t = Trust(Report(Facts(logDays: 8)));
        Assert.Equal("Probe parțiale: jurnalele Securitate și Sistem acoperă 8 din cele 90 de zile.", t);
    }

    [Fact]
    public void Cleared_logs_are_said()
    {
        Assert.Equal("Probe parțiale: jurnalele au fost șterse de 4 ori.", Trust(Report(Facts(clears: 4))));
        Assert.Equal("Probe parțiale: jurnalele au fost șterse o dată.", Trust(Report(Facts(clears: 1))));
    }

    [Fact]
    public void Undetermined_checks_are_said()
    {
        Assert.Equal("Probe parțiale: 10 verificări nu s-au putut face.", Trust(Report(Facts(), undetermined: 10)));
        Assert.Equal("Probe parțiale: o verificare nu s-a putut face.", Trust(Report(Facts(), undetermined: 1)));
    }

    [Fact]
    public void At_most_three_reasons_most_important_first_and_the_rest_is_counted()
    {
        var f = Facts(logDays: 8, clears: 4);
        f.Gaps.Add(new LogAnalyzer.Dfir.Model.EvidenceGap("x", LogAnalyzer.Dfir.Model.EvidenceStatus.Partial, "r", "i", "a", "p"));
        var t = Trust(Report(f, undetermined: 10));
        Assert.Equal("Probe parțiale: jurnalele Securitate și Sistem acoperă 8 din cele 90 de zile; jurnalele au fost șterse de 4 ori; 10 verificări nu s-au putut face; și încă un motiv (vezi raportul).", t);
    }

    [Fact]
    public void Missing_rights_and_unread_logs_come_first()
    {
        var f = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-90), PeriodEndUtc = Now, Coverage = { new ChannelCoverage("Security", null, 0, false, "acces refuzat") } };
        var t = Trust(Report(f));
        Assert.StartsWith("Probe parțiale: controlul a rulat FĂRĂ drepturi de administrator; surse necitite: Security, System", t);
    }

    [Fact]
    public void Page_one_of_the_report_says_what_the_logs_do_not_cover()
    {
        var box = ControlConclusion.Build(Report(Facts(logDays: 8, clears: 2)));
        Assert.Contains(box.NotChecked, s => s.StartsWith("Jurnalele Securitate și Sistem acoperă 8 din cele 90 de zile"));
        Assert.Contains(box.NotChecked, s => s.StartsWith("Jurnalele au fost șterse de 2 ori"));
        Assert.DoesNotContain("Toate verificările automate au putut fi făcute.", box.NotChecked);
    }

    [Fact]
    public void The_two_causes_of_undetermined_are_told_apart()
    {
        var r = new ControlReport { Facts = Facts() };
        for (int i = 0; i < 8; i++) r.Checks.Add(new ControlCheck($"A{i}", "Z", "T", ControlStatus.Nedeterminat, "d", [], "") { Cause = UndeterminedCause.RegulaInstitutiei });
        for (int i = 0; i < 2; i++) r.Checks.Add(new ControlCheck($"B{i}", "Z", "T", ControlStatus.Nedeterminat, "d", [], "") { Cause = UndeterminedCause.SursaNecitita });
        var s = ControlResultScreen.Build(r, []).Seriousness;
        Assert.Contains("8 pentru că regula instituției nu este completată în Profilul de proceduri, 2 pentru că sursa nu a putut fi citită", s);
    }

    [Fact]
    public void A_cause_that_is_not_known_is_said_as_such()
    {
        var r = Report(Facts(), undetermined: 2, cause: UndeterminedCause.Necunoscuta);
        Assert.Contains("toate din altă cauză, scrisă în dreptul verificării", ControlResultScreen.Build(r, []).Seriousness);
    }

    [Fact]
    public void The_evaluator_marks_the_cause_where_the_check_is_made()
    {
        var f = new StationFacts { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-90), PeriodEndUtc = Now, IsAdministrator = true, Posture = StationPosture.Standalone };
        var checks = ControlEvaluator.Evaluate(f).Checks.Where(c => c.Status == ControlStatus.Nedeterminat).ToDictionary(c => c.Id, c => c.Cause);
        Assert.Equal(UndeterminedCause.RegulaInstitutiei, checks["A15"]);          // no classified folders in the profile
        Assert.Equal(UndeterminedCause.RegistrulInstitutiei, checks["S09"]);       // no backup register
        Assert.Equal(UndeterminedCause.SursaNecitita, checks["P01"]);              // password policy not read
        Assert.Contains(UndeterminedCause.RegulaInstitutiei, checks.Where(c => c.Key == "A18").Select(c => c.Value));
    }

    [Fact]
    public void The_cause_is_kept_in_the_saved_json_and_an_old_record_has_none()
    {
        var opt = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        var c = new ControlCheck("S09", "Software", "T", ControlStatus.Nedeterminat, "d", [], "") { Cause = UndeterminedCause.RegistrulInstitutiei };
        Assert.Equal(UndeterminedCause.RegistrulInstitutiei, System.Text.Json.JsonSerializer.Deserialize<ControlCheck>(System.Text.Json.JsonSerializer.Serialize(c, opt), opt)!.Cause);
        var old = """{"Id":"S09","Area":"Software","Title":"T","Status":"Nedeterminat","Detail":"d","Evidence":[],"Recommendation":""}""";
        Assert.Equal(UndeterminedCause.Necunoscuta, System.Text.Json.JsonSerializer.Deserialize<ControlCheck>(old, opt)!.Cause);
    }
}
