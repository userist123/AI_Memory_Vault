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
}
