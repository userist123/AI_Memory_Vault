using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The running monitor when a reading of the devices fails for any reason: the page says it at once, the audit gets two records, and the readings go on.</summary>
[Collection("CollectAllState")]   // the hour in the sentence follows the one shared clock, which other tests of this collection change
public class DeviceMonitorReadingsTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly PnpSnapshotEntry Stick = new(@"USBSTOR\Disk&Ven_Fake&Prod_Stick_3.0&Rev_1.00\FAKESN0001&0", "Fake Stick USB Device", "DiskDrive", "(Unități de disc standard)", @"USBSTOR\DiskFake____Stick_3.0", "disk", 0);

    private readonly List<(string Ev, string Detail)> _audited = [];
    private readonly List<PnpSnapshotEntry> _present = [];
    private DateTimeOffset _now = T0;
    private Exception? _listFails, _mediaFails;
    private readonly System.Threading.ManualResetEventSlim _answers = new(true);

    private DeviceMonitorViewModel Vm() => new(
        () => { _answers.Wait(); return _listFails is { } e ? throw e : _present.ToList(); },
        _ => _mediaFails is { } e ? throw e : new Dictionary<string, MediumInfo>(),
        (ev, detail) => { lock (_audited) _audited.Add((ev, detail)); return null; }, new DeviceJournal(), _ => null, isolated: true, () => _now);

    private List<string> Gaps() { lock (_audited) return _audited.Where(a => a.Ev == OperationAudit.DeviceMonitorGap).Select(a => a.Detail).ToList(); }
    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>An error of a kind nobody listed: on the base it left the readings failing in silence, with „se citește la 2 secunde” on the page and a „station asleep” record every 2 seconds.</summary>
    [Fact]
    public async Task An_unexpected_error_is_said_at_once_sealed_once_and_the_readings_come_back_by_themselves()
    {
        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: false);
        Assert.False(vm.ReadingsFail);
        Assert.Contains("se citește la 2 secunde", vm.Mode);
        Assert.Contains("Conectate acum (stocare și externe): 0", vm.Summary);

        _listFails = new FormatException("motiv de test");
        for (_now = T0.AddSeconds(2); _now < T0.AddMinutes(10); _now = _now.AddSeconds(20)) await vm.RefreshAsync(initial: false);
        Assert.True(vm.ReadingsFail);
        Assert.StartsWith("Lista dispozitivelor nu a mai fost citită de la ", vm.ReadingBanner);
        Assert.Contains("10:00:00, ora României: ", vm.ReadingBanner);
        Assert.Contains("motiv de test", vm.ReadingBanner);
        Assert.Equal("", vm.Mode);
        Assert.DoesNotContain("Conectate acum", vm.Summary);
        var stopped = Assert.Single(Gaps());
        Assert.Contains(DeviceReadings.StoppedReason, stopped);

        _listFails = null;
        _present.Add(Stick);
        await vm.RefreshAsync(initial: false);
        Assert.False(vm.ReadingsFail);
        Assert.Contains("se citește la 2 secunde", vm.Mode);
        Assert.Contains("Conectate acum (stocare și externe): 1", vm.Summary);
        Assert.Equal(2, Gaps().Count);
        Assert.Contains($"from={Iso(T0)}", Gaps()[1]);
        Assert.Contains(DeviceReadings.IntervalReason, Gaps()[1]);
        Assert.All(Gaps(), g => Assert.DoesNotContain("stația în repaus", g));
        // the stick was connected at some time since the last good reading, not at the reading that found it
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceObservedOnResume && a.Detail.Contains(Iso(T0)));

        _now = _now.AddSeconds(2);
        await vm.RefreshAsync(initial: false);
        Assert.Equal(2, Gaps().Count);
    }

    /// <summary>The first reading of the run fails: the monitor still starts, reads again, and what it then finds is what was there, not something connected now.</summary>
    [Fact]
    public async Task A_monitor_whose_first_reading_fails_starts_anyway()
    {
        _listFails = new NotSupportedException("motiv de test");
        _present.Add(Stick);
        using var vm = Vm();
        var alerts = new List<DeviceAlertRecord>();
        vm.Alert += alerts.Add;
        await vm.StartAsync(eventsAvailable: false);
        Assert.StartsWith("Lista dispozitivelor nu a putut fi citită niciodată de la pornirea monitorului", vm.ReadingBanner);
        Assert.Equal("", vm.Mode);
        _listFails = null;
        _now = T0.AddSeconds(2);
        await vm.RefreshAsync(initial: false);
        Assert.False(vm.ReadingsFail);
        Assert.Empty(alerts);
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DevicePresent);
        Assert.Contains(_audited, a => a.Ev == OperationAudit.DeviceObservedOnResume);
    }

    /// <summary>What the tester met: the list is read, the capacity and the letter are not. The stick is recorded, and the page says what is missing.</summary>
    [Fact]
    public async Task A_medium_that_cannot_be_asked_does_not_hide_the_device()
    {
        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: false);
        _mediaFails = new FormatException("motiv de test");
        _present.Add(Stick);
        for (_now = T0.AddSeconds(2); _now < T0.AddMinutes(8); _now = _now.AddSeconds(30)) await vm.RefreshAsync(initial: false);
        Assert.False(vm.ReadingsFail);
        Assert.Empty(Gaps());
        Assert.Single(vm.Rows, r => r.Present);
        Assert.Single(_audited, a => a.Ev == OperationAudit.DeviceFirstSeen);
        Assert.Single(vm.Problem.Split("Capacitatea, litera și eticheta").Skip(1));
        _mediaFails = null;
        _now = _now.AddSeconds(2);
        await vm.RefreshAsync(initial: false);
        Assert.DoesNotContain("Capacitatea, litera și eticheta", vm.Problem);
    }

    /// <summary>A driver or a Windows service that never answers: nothing is thrown, and nothing is read either.</summary>
    [Fact]
    public async Task A_reading_that_does_not_end_is_a_reading_that_failed()
    {
        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: true);
        _answers.Reset();
        _now = T0.AddSeconds(30);
        var stuck = vm.RefreshAsync(initial: false);
        _now = T0.AddMinutes(1);
        await vm.RefreshAsync(initial: false);
        Assert.False(vm.ReadingsFail);                                                  // slow is not stuck
        _now = T0.AddMinutes(10);
        await vm.RefreshAsync(initial: false);
        await vm.RefreshAsync(initial: false);
        Assert.StartsWith("Lista dispozitivelor nu a mai fost citită de la 10:00:00, ora României: ", vm.ReadingBanner);
        Assert.Contains(DeviceReadings.StoppedReason, Assert.Single(Gaps()));
        _answers.Set();
        await stuck;
        Assert.False(vm.ReadingsFail);
        _now = _now.AddSeconds(30);
        await vm.RefreshAsync(initial: false);
        Assert.Equal(2, Gaps().Count);
        Assert.Contains($"to={Iso(T0.AddMinutes(10))}", Gaps()[1]);
        Assert.All(Gaps(), g => Assert.DoesNotContain("stația în repaus", g));
    }

    /// <summary>The first reading of the run does not end: on the base the start waited for it, so nothing was read again and nothing was said.</summary>
    [Fact]
    public async Task A_first_reading_that_does_not_end_is_said_too()
    {
        _answers.Reset();
        _present.Add(Stick);
        using var vm = Vm();
        var start = vm.StartAsync(eventsAvailable: true);
        _now = T0.AddMinutes(2);
        await vm.RefreshAsync(initial: false);
        Assert.StartsWith("Lista dispozitivelor nu a putut fi citită niciodată de la pornirea monitorului (10:00:00, ora României)", vm.ReadingBanner);
        Assert.Single(Gaps());
        _answers.Set();
        await start;
        Assert.False(vm.ReadingsFail);
        Assert.StartsWith("Monitorul este pornit", vm.Mode);
        Assert.Equal(2, Gaps().Count);
    }

    /// <summary>The heartbeat runs on the window's thread: on the base an error of a kind nobody listed got out of it and closed the application.</summary>
    [Fact]
    public async Task A_heartbeat_that_fails_unexpectedly_is_said_and_the_readings_go_on()
    {
        Exception? fails = null;
        using var vm = new DeviceMonitorViewModel(() => _present.ToList(), _ => new Dictionary<string, MediumInfo>(),
            (_, _) => fails is { } e ? throw e : null, new DeviceJournal(), _ => null, isolated: true, () => _now);
        await vm.StartAsync(eventsAvailable: true);
        fails = new FormatException("motiv de test");
        vm.Beat();
        Assert.StartsWith("Pulsul monitorului nu a putut fi înregistrat (se reîncearcă): ", vm.Problem);
        Assert.Contains("motiv de test", vm.Problem);
        fails = null;
        _present.Add(Stick);
        _now = T0.AddSeconds(30);
        await vm.RefreshAsync(initial: false);
        Assert.Single(vm.Rows, r => r.Present);
        Assert.False(vm.ReadingsFail);
    }

    [Fact]
    public async Task The_program_closed_while_the_readings_fail_closes_the_interval()
    {
        var vm = Vm();
        await vm.StartAsync(eventsAvailable: false);
        _listFails = new TimeoutException();
        _now = T0.AddMinutes(1);
        await vm.RefreshAsync(initial: false);
        _now = T0.AddHours(8);
        vm.Dispose();
        Assert.Equal(2, Gaps().Count);
        Assert.Contains("până la oprirea monitorului", Gaps()[1]);
        Assert.Contains($"from={Iso(T0)}", Gaps()[1]);
        Assert.Contains($"to={Iso(_now)}", Gaps()[1]);
        Assert.Equal(OperationAudit.DeviceMonitorStopped, _audited[^1].Ev);
    }

    /// <summary>The neighbour: the station slept for a night with nothing wrong. One record, with its own reason.</summary>
    [Fact]
    public async Task A_night_of_sleep_is_one_pause_and_a_quiet_hour_is_nothing()
    {
        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: true);
        for (_now = T0.AddSeconds(30); _now < T0.AddHours(1); _now = _now.AddSeconds(30)) await vm.RefreshAsync(initial: false);
        Assert.Empty(Gaps());
        _now = _now.AddHours(9);
        await vm.RefreshAsync(initial: false);
        Assert.Contains("pauza monitorului", Assert.Single(Gaps()));
        Assert.False(vm.ReadingsFail);
    }
}
