using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Review r17b: the days of a control are Romania's, the controller's „NU” is on the result, an answer changed twice loses nothing.</summary>
public sealed class ControlAnswersAndDaysTests
{
    /// <summary>01.11.2026, 00:00 in Romania: still 31 October in UTC.</summary>
    private static readonly DateTimeOffset Midnight = new(2026, 10, 31, 22, 0, 0, TimeSpan.Zero);

    private static StationFacts Facts(DateTimeOffset now, params InterventionRow[] rows) => new()
    {
        Posture = StationPosture.Standalone, IsAdministrator = true, InterventionRegister = [.. rows],
        CollectedUtc = now, PeriodStartUtc = Midnight, PeriodEndUtc = now,
        Coverage = { new ChannelCoverage("Application", Midnight.AddDays(-60), 100, true, "") },
    };

    private static ControlCheck Check(StationFacts f, string id) => Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == id);

    private static InterventionRow Row(string date, string witness = "Maria Ionescu") =>
        new() { Date = date, Time = "10:30", Station = "S1", Kind = "software", Components = "x", Description = "y", Performer = "Ion Popescu", Witness = witness };

    [Fact]
    public void An_intervention_of_the_day_before_the_order_is_not_judged_and_one_of_its_first_day_is()
    {
        var now = Midnight.AddDays(20);
        Assert.Equal(ControlStatus.Conform, Check(Facts(now, Row("2026-10-31", witness: "")), "S08").Status);
        Assert.Equal(ControlStatus.Neconform, Check(Facts(now, Row("2026-11-01", witness: "")), "S08").Status);
    }

    [Fact]
    public void Half_an_hour_after_midnight_the_work_of_today_is_in_the_period()
    {
        var c = Check(Facts(Midnight.AddMinutes(30), Row("2026-11-01", witness: "")), "S08");
        Assert.Equal(ControlStatus.Neconform, c.Status);
        Assert.DoesNotContain("viitor", c.Detail);
    }

    [Fact]
    public void An_update_installed_the_day_before_the_order_is_not_asked_about()
    {
        var f = Facts(Midnight.AddDays(20));
        f.InstalledUpdates = [new("KB5031111", new DateTime(2026, 10, 31), "Update"), new("KB5032222", new DateTime(2026, 11, 1), "Update")];
        f.OfflineUpdateRegister = [new UpdateRow { Date = "2026-09-22", Kind = "windows", Package = "KB1", BroughtBy = "Persoana A" }];
        var c = Check(f, "S04");
        Assert.Contains("KB5032222", c.Detail);
        Assert.DoesNotContain("KB5031111", c.Detail);
    }

    private static ControlReport Report(params ControlStatus[] states)
    {
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = Midnight } };
        for (int i = 0; i < states.Length; i++)
            r.Checks.Add(new ControlCheck($"P0{i + 1}", "Protecție", "t", states[i], "d", [], ""));
        return r;
    }

    [Fact]
    public void A_NU_of_the_controller_is_in_the_headline_in_the_count_and_in_the_next_steps()
    {
        var clean = ControlResultScreen.Build(Report(ControlStatus.Conform), []);
        Assert.Equal("", clean.Level);
        Assert.True(clean.NothingFound);

        var no = ControlResultScreen.Build(Report(ControlStatus.Conform), [], manual: [new ManualCheckResult("M02", ManualAnswer.No, "Procedura este veche")]);
        Assert.StartsWith("ATENȚIE — o abatere constatată de controlor", no.Headline);
        Assert.StartsWith("Da. ", no.Problem);
        Assert.Contains("M02", no.Problem);
        Assert.Contains("o problemă (constatată de controlor)", no.Found);
        Assert.False(no.NothingFound);
        Assert.Equal("Critical", no.Level);
        Assert.Contains(no.NextSteps, s => s.Contains("răspuns NU") && s.Contains("M02"));

        var both = ControlResultScreen.Build(Report(ControlStatus.Neconform, ControlStatus.Conform), [], manual: [new ManualCheckResult("M02", ManualAnswer.No, "x")]);
        Assert.Contains("NECONFORMĂ și o abatere", both.Headline);
        Assert.Contains("2 probleme (1 de la controlor)", both.Found);
        Assert.Equal("High", ControlResultScreen.Build(Report(ControlStatus.DeVerificat), []).Level);
    }

    [Fact]
    public void An_answer_changed_to_Da_and_back_keeps_the_measure_somebody_wrote()
    {
        List<CorrectiveAction> actions = [];
        CorrectiveActions.SyncManual(actions, [new("M02", ManualAnswer.No, "veche")], Midnight);
        var a = Assert.Single(actions);
        a.Measure = "se reface procedura"; a.Responsible = "Ion Popescu";
        CorrectiveActions.SyncManual(actions, [new("M02", ManualAnswer.Yes, "")], Midnight);
        Assert.Same(a, Assert.Single(actions));
        Assert.Equal(CorrectiveState.Inchisa, a.State);
        Assert.Contains("a schimbat răspunsul la întrebarea M02", a.Note);
        CorrectiveActions.SyncManual(actions, [new("M02", ManualAnswer.No, "veche")], Midnight);
        Assert.Same(a, Assert.Single(actions));
        Assert.Equal((CorrectiveState.Deschisa, "se reface procedura", ""), (a.State, a.Measure, a.Note));
        Assert.Null(a.ClosedUtc);
    }

    [Fact]
    public void What_was_read_for_the_first_time_and_waits_for_the_organisation_is_not_said_to_be_worse()
    {
        ControlCheck C(ControlStatus s) => new("P26", "a", "t", s, "d", [], "");
        var cmp = ControlComparison.Compare(new PreviousControl("x", Midnight.AddDays(-30), "LAB-PC", [C(ControlStatus.Nedeterminat)]), [C(ControlStatus.DeVerificat)]);
        Assert.Empty(cmp.Worse);
        Assert.Equal("P26", Assert.Single(cmp.Better).Id);
        Assert.Equal("P26", Assert.Single(ControlComparison.Compare(new PreviousControl("x", Midnight.AddDays(-30), "LAB-PC", [C(ControlStatus.Conform)]), [C(ControlStatus.DeVerificat)]).Worse).Id);
    }

    [Fact]
    public void The_days_of_the_order_before_leave_with_it_also_when_the_new_one_has_ended()
    {
        static CaseScope Scope(int fromMonth, int toMonth, int toDay) => new()
        {
            PeriodFromUtc = new DateTimeOffset(2026, fromMonth, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, toMonth, toDay, 23, 59, 59, TimeSpan.Zero),
        };
        var now = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        var vm = new StationControlViewModel();
        vm.OfferScopePeriod(Scope(11, 12, 31), now);
        Assert.Contains("de la 01.11.2026", vm.PeriodNote);
        vm.OfferScopePeriod(Scope(10, 10, 31), now);
        Assert.Equal(ControlPeriodChoice.SinceLastControl, vm.PeriodChoice);
        Assert.DoesNotContain("01.11.2026", vm.PeriodNote + vm.PlannedPeriod);
        Assert.NotEqual(Midnight, vm.PeriodStart(now));
    }

    [Fact]
    public void A_title_written_by_the_author_of_a_policy_is_followed_by_the_setting_it_changes()
    {
        PolicyControl C(string id, string title, SettingRef setting) => new(id, title, "", "machine", setting, new Expectation("equals", ["1"]), "", "", "high", [], [], [], [], "");
        var p = new PolicyDocument("p", "1", "t", "a", "", "", "", [],
        [
            C("C1", "Pornește firewall-ul", new SettingRef("registry", "HKLM", @"SOFTWARE\Policies\X", "Oprit", "DWORD")),
        ], "", "lapolicy", "");
        var name = PolicyViewModel.SettingName(p, "C1");
        Assert.StartsWith("Pornește firewall-ul (", name);
        Assert.Contains(p.Controls[0].Setting.Display, name);
        Assert.Equal("altceva", PolicyViewModel.SettingName(p, "C9", "altceva"));
    }
}
