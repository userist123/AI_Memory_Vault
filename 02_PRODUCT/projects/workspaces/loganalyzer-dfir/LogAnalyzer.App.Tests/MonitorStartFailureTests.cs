using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

public sealed class MonitorStartFailureTests
{
    [Fact]
    public async Task A_monitor_that_cannot_be_created_says_so_counts_nothing_and_seals_a_gap()
    {
        var sealedEvents = new List<(string Event, string Detail)>();
        using var vm = DeviceMonitorViewModel.CreateOrNotStarted(() => throw new InvalidOperationException("motiv de test."), (e, d) => { sealedEvents.Add((e, d)); return null; });
        await vm.StartAsync(eventsAvailable: true);

        Assert.StartsWith("Monitor nepornit: motiv de test.", vm.Mode);
        Assert.StartsWith("Monitor nepornit", vm.Problem);
        Assert.Equal(DeviceMonitorViewModel.NotWatchedSummary, vm.Summary);
        var gap = Assert.Single(sealedEvents);
        Assert.Equal(OperationAudit.DeviceMonitorGap, gap.Event);
        Assert.Contains("motiv de test", gap.Detail);
        Assert.NotNull(vm.SealCsvExport(DeviceMonitorViewModel.PrepareCsv([])));
    }
}
