using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Oprește supravegherea”: the top of the page, the monitor's own line and the side bar say the same thing, and one sentence says whether a connection made now is recorded.</summary>
public class DeviceMonitorLiveTextTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly PnpSnapshotEntry Stick = new(@"USBSTOR\Disk&Ven_Fake&Prod_Stick_3.0&Rev_1.00\FAKESN0001&0", "Fake Stick USB Device", "DiskDrive", "(Unități de disc standard)", @"USBSTOR\DiskFake____Stick_3.0", "disk", 0);

    private readonly List<string> _audited = [];
    private readonly List<PnpSnapshotEntry> _present = [];
    private DateTimeOffset _now = T0;
    private Exception? _listFails;

    private DeviceMonitorViewModel Vm(bool owner = true) => new(() => _listFails is { } e ? throw e : _present.ToList(), _ => new Dictionary<string, MediumInfo>(),
        (ev, _) => { lock (_audited) _audited.Add(ev); return null; }, new DeviceJournal(), _ => null, isolated: true, () => _now, owner: owner);

    [Fact]
    public async Task After_the_button_the_page_says_that_the_monitor_goes_on_and_it_does()
    {
        using var vm = Vm();
        var changed = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DeviceMonitorViewModel.RecordingText)) changed++; };
        await vm.StartAsync(eventsAvailable: true);
        Assert.StartsWith("Supravegherea pe loc este pornită", MediaCenterViewModel.LiveLine(true, "", vm.RecordingText));
        Assert.DoesNotContain("„Acum”", MediaCenterViewModel.LiveLine(true, "", vm.RecordingText));   // the level „Simplu” hides that tab
        Assert.Contains("O conectare făcută acum se înregistrează", vm.RecordingText);

        var before = changed;
        vm.SetEventsAvailable(false, turnedOff: true);
        Assert.True(changed > before);                                                  // the line at the top of the page follows
        var line = MediaCenterViewModel.LiveLine(false, "", vm.RecordingText);
        Assert.StartsWith("Supravegherea pe loc este oprită", line);
        Assert.EndsWith("O conectare făcută acum se înregistrează: monitorul merge și citește lista dispozitivelor la 2 secunde.", line);
        Assert.StartsWith("Monitorul este pornit și fără supravegherea pe loc", vm.Mode);
        Assert.DoesNotContain("nu sunt disponibile", vm.Mode);                          // the events were turned off, they are not missing

        _present.Add(Stick);
        _now = T0.AddSeconds(2);
        await vm.RefreshAsync(initial: false);
        Assert.Contains(OperationAudit.DeviceFirstSeen, _audited);
        Assert.Single(vm.Rows, r => r.Present);

        // events lost by themselves are another matter
        vm.SetEventsAvailable(true);
        vm.SetEventsAvailable(false);
        Assert.Contains("nu sunt disponibile", vm.Mode);
    }

    [Fact]
    public async Task A_monitor_that_cannot_record_is_never_said_to_record()
    {
        using var other = Vm(owner: false);
        await other.StartAsync(eventsAvailable: true);
        Assert.Contains("nu se înregistrează de această fereastră", MediaCenterViewModel.LiveLine(true, "", other.RecordingText));

        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: true);
        _listFails = new FormatException("motiv de test");
        _now = T0.AddSeconds(30);
        await vm.RefreshAsync(initial: false);
        Assert.EndsWith("O conectare făcută acum nu se înregistrează: lista dispozitivelor nu poate fi citită.", MediaCenterViewModel.LiveLine(true, "", vm.RecordingText));
        vm.Stop();
        Assert.Contains("monitorul este oprit", vm.RecordingText);

        Assert.StartsWith("Abonamentul a căzut. O conectare", MediaCenterViewModel.LiveLine(true, "Abonamentul a căzut.", "O conectare făcută acum se înregistrează."));
    }

    /// <summary>The box in the side bar is about page 11 (the Windows logs): with the words of this page it contradicted it.</summary>
    [Fact]
    public void The_side_bar_names_what_it_watches()
    {
        foreach (var badge in new[] { MainViewModel.LiveBadge(false, false), MainViewModel.LiveBadge(true, true), MainViewModel.LiveBadge(true, false) })
        {
            Assert.StartsWith("Urmărirea jurnalelor Windows: ", badge);
            Assert.DoesNotContain("timp real", badge);
        }
    }

    [Fact]
    public void A_stick_taken_out_and_put_back_is_checked_again()
    {
        var inspected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"USB\VID_1&PID_2\A|E:", @"USB\VID_1&PID_2\B|F:" };
        MediaCenterViewModel.ForgetRemoved(inspected, [@"usb\vid_1&pid_2\a"]);
        Assert.Equal([@"USB\VID_1&PID_2\A|E:"], inspected);
    }
}
