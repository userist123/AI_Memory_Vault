using System;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T7-8: the period of the control is the period of the order, from the first moment of its first day (Romania's calendar).</summary>
public class StationControlPeriodTests
{
    private static CaseScope Scope(int fy, int fm, int fd, int ty, int tm, int td) => new()
    {
        PeriodFromUtc = new DateTimeOffset(fy, fm, fd, 0, 0, 0, TimeSpan.Zero),
        PeriodToUtc = new DateTimeOffset(ty, tm, td, 23, 59, 59, TimeSpan.Zero),
    };

    [Fact]
    public void The_control_starts_at_midnight_of_the_first_day_of_the_order_not_the_evening_before()
    {
        var vm = new StationControlViewModel();
        var now = new DateTimeOffset(2026, 12, 23, 2, 25, 0, TimeSpan.Zero);
        vm.OfferScopePeriod(Scope(2026, 11, 1, 2026, 12, 23), now);
        Assert.Equal(ControlPeriodChoice.Custom, vm.PeriodChoice);
        // 01.11.2026 00:00 in Romania (UTC+2 in November)
        Assert.Equal(new DateTimeOffset(2026, 10, 31, 22, 0, 0, TimeSpan.Zero), vm.PeriodStart(now));
        Assert.Contains("de la 01.11.2026", vm.PlannedPeriod);
    }

    [Fact]
    public void A_period_chosen_by_hand_afterwards_is_counted_back_from_now_as_before()
    {
        var vm = new StationControlViewModel();
        var now = new DateTimeOffset(2026, 12, 23, 2, 25, 0, TimeSpan.Zero);
        vm.OfferScopePeriod(Scope(2026, 11, 1, 2026, 12, 23), now);
        vm.CustomDays = 10; vm.PeriodDays = 10;
        Assert.Equal(now.AddDays(-10), vm.PeriodStart(now));
        vm.OfferScopePeriod(Scope(2026, 11, 1, 2026, 12, 23), now);
        vm.PeriodDays = 30;   // typed on the expert row
        Assert.Equal(now.AddDays(-30), vm.PeriodStart(now));
    }

    [Fact]
    public void An_unreadable_application_audit_is_a_failed_gap_under_the_name_the_checks_look_for()
    {
        var gap = StationControlViewModel.OwnAuditGap(new System.IO.IOException("fișier blocat"));
        Assert.Equal("Jurnalul de audit al aplicației (ancoră, ceas, activitatea proprie)", gap.Artifact);
        Assert.Equal(EvidenceStatus.Failed, gap.Status);
        Assert.NotEqual("", gap.Reason);
    }

    [Theory]
    [InlineData("Cardul nu poate fi citit: x", true)]
    [InlineData("Nu am găsit niciun card. Introduceți cardul în cititor și apăsați din nou.", true)]
    [InlineData("Rulați întâi controlul.", true)]
    [InlineData("Raportul a fost semnat cu certificatul calificat de pe card.", false)]
    public void An_answer_beside_a_button_is_an_alert_when_it_refuses(string said, bool alert) => Assert.Equal(alert, StationControlViewModel.IsAlert(said));

    [Fact]
    public void The_comparison_button_answers_beside_itself()
    {
        var vm = new StationControlViewModel();
        vm.CompareWithPreviousCommand.Execute(null);
        Assert.Equal("Rulați întâi controlul.", vm.ReportAnswer);
        Assert.True(vm.ReportAnswerIsAlert);
        Assert.Equal("", vm.OfficerAnswer);
    }

    [Fact]
    public void Without_a_card_the_officers_the_station_knows_are_listed_and_the_cause_is_said()
    {
        var text = StationControlViewModel.OfficersKnown(new LogAnalyzer.Dfir.Reporting.OfficerStoreData(), "magazin indisponibil");
        Assert.Contains("magazin indisponibil", text);
        Assert.Contains("nu cunoaște încă niciun ofițer", text);
    }

    [Fact]
    public void The_stations_missing_code_is_not_explained_by_a_missing_control_when_there_is_one()
    {
        Assert.Contains("niciun control anterior", StationControlViewModel.NoStationCode(0));
        Assert.DoesNotContain("niciun control", StationControlViewModel.NoStationCode(1));
        var vm = new StationControlViewModel { StationAnchorHint = "S-a completat codul propus de stație" };
        vm.PreviousAnchorCode = "AAAAA-BBBBB-CCCCC-DDDDD";
        Assert.Equal("", vm.StationAnchorHint);
    }

    [Fact]
    public void Without_a_key_file_the_official_signature_is_named_and_nothing_is_said_to_be_missing()
    {
        var text = StationControlViewModel.SignatureSentence("Raportul NU este semnat digital: …", new LogAnalyzer.Dfir.Reporting.ReportSigningSettings(), "x.pdf");
        Assert.DoesNotContain("NU este semnat", text);
        Assert.Contains("cu cardul", text);
    }

    [Fact]
    public void An_empty_list_never_reads_as_nothing_happened_when_a_log_was_not_read()
    {
        var unread = new LogAnalyzer.Dfir.Windows.Audit.ChannelCoverage("Security", null, 0, false, "refuzat");
        Assert.Contains("nu au putut fi citite: Security", StationControlViewModel.EmptyListText([unread], "Nicio acțiune de afișat"));
        Assert.Contains("nu s-a găsit nimic", StationControlViewModel.EmptyListText([unread with { Readable = true }], "Nicio acțiune de afișat"));
        Assert.Contains("nu se știe", StationControlViewModel.EmptyListText([], "Nicio acțiune de afișat"));
    }
}
