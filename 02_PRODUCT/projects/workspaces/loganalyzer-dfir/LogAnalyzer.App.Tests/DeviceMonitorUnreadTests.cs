using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The running monitor with a journal it cannot read yet, or with monitor.lock held: nothing is written over, nothing is lost, the gap is sealed.</summary>
public class DeviceMonitorUnreadTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly PnpSnapshotEntry Stick = new(@"USBSTOR\Disk&Ven_Fake&Prod_Stick_3.0&Rev_1.00\FAKESN0001&0", "Fake Stick USB Device", "DiskDrive", "(Unități de disc standard)", @"USBSTOR\DiskFake____Stick_3.0", "disk", 0);

    private readonly List<(string Ev, string Detail)> _audited = [];
    private DeviceJournal? _saved;
    private DateTimeOffset _now = T0;

    private DeviceMonitorViewModel Vm(DeviceJournal journal, List<PnpSnapshotEntry> present, Func<(DeviceJournal?, string)>? readAgain = null,
        bool owner = true, Func<(DeviceJournal?, string)>? takeOwnership = null) =>
        new(() => present.ToList(), _ => new Dictionary<string, MediumInfo>(),
            (ev, detail) => { lock (_audited) _audited.Add((ev, detail)); return null; }, journal, j => { _saved = j.Copy(); return null; }, isolated: false,
            () => _now, owner: owner, readAgain: readAgain, takeOwnership: takeOwnership);

    private static DeviceJournal OnDisk() => new()
    {
        Devices = [new DeviceJournalEntry { Identity = "OLD", Class = DeviceClass.UsbStorage, Name = "OLD", FirstSeenUtc = T0.AddDays(-9), RegistrationNumber = "R-1" }],
    };

    [Fact]
    public async Task What_arrives_while_the_journal_is_unread_is_kept_merged_and_the_gap_is_sealed()
    {
        DeviceJournal? disk = null;
        var present = new List<PnpSnapshotEntry>();
        using var vm = Vm(new DeviceJournal { UnreadReason = "Jurnalul nu poate fi citit." }, present, () => (disk, ""));
        await vm.StartAsync(eventsAvailable: true);
        present.Add(Stick);
        _now = T0.AddMinutes(1);
        await vm.RefreshAsync(initial: false);
        Assert.Null(_saved);
        Assert.Contains("nu poate fi citit", vm.Problem);
        Assert.Contains(_audited, a => a.Detail.Contains(DeviceJournalStore.UnreadSince));

        disk = OnDisk();
        _now = T0.AddMinutes(2);
        await vm.RefreshAsync(initial: false);
        Assert.NotNull(_saved);
        Assert.Contains(_saved!.Devices, d => d.Identity == "OLD" && d.RegistrationNumber == "R-1");
        Assert.Contains(_saved.Devices, d => d.Present);
        Assert.NotEmpty(_saved.Alerts);
        Assert.DoesNotContain("nu poate fi citit", vm.Problem);
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceMonitorGap && a.Detail.Contains(DeviceJournalStore.UnreadRead));
    }

    [Fact]
    public async Task A_held_monitor_lock_is_tried_again_and_the_unwatched_time_is_sealed()
    {
        DeviceJournal? free = null;
        using var vm = Vm(new DeviceJournal(), [Stick], owner: false, takeOwnership: () => (free, ""));
        await vm.StartAsync(eventsAvailable: true);
        await vm.TryTakeOverAsync();
        Assert.Empty(_audited);

        free = OnDisk();
        _now = T0.AddMinutes(10);
        await vm.TryTakeOverAsync();
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceMonitorStarted);
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceMonitorGap && a.Detail.Contains(DeviceMonitorViewModel.LockHeldGap));
        Assert.Contains(_saved!.Devices, d => d.Identity == "OLD");
        Assert.Contains(_saved.Devices, d => d.Present);
    }

    [Fact]
    public async Task A_copy_that_never_got_the_lock_seals_a_gap_only_when_nothing_shows_another_one_watching()
    {
        using var alone = Vm(new DeviceJournal(), [], owner: false, takeOwnership: () => (null, ""));
        await alone.StartAsync(eventsAvailable: true);
        _now = T0.AddMinutes(5);
        alone.Stop();
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceMonitorGap && a.Detail.Contains(DeviceMonitorViewModel.LockHeldGap));
    }
}
