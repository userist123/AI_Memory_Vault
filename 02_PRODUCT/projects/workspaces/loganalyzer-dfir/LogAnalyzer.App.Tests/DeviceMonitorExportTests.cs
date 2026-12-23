using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Export CSV” of the monitor: an empty list writes nothing and says so; the file and its name carry the period.</summary>
public class DeviceMonitorExportTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly PnpSnapshotEntry Stick = new(@"USBSTOR\Disk&Ven_Fake&Prod_Stick_3.0&Rev_1.00\FAKESN0001&0", "Fake Stick USB Device", "DiskDrive", "(Unități de disc standard)", @"USBSTOR\DiskFake____Stick_3.0", "disk", 0);

    private readonly List<string> _audited = [];
    private readonly List<PnpSnapshotEntry> _present = [];
    private DateTimeOffset _now = T0;
    private Exception? _listFails;

    private DeviceMonitorViewModel Vm(DeviceJournal? journal = null) => new(() => _listFails is { } e ? throw e : _present.ToList(), _ => new Dictionary<string, MediumInfo>(),
        (ev, _) => { lock (_audited) _audited.Add(ev); return null; }, journal ?? new DeviceJournal(), _ => null, isolated: true, () => _now);

    [Fact]
    public async Task An_empty_list_is_said_and_no_export_is_sealed()
    {
        using var vm = Vm();
        await vm.StartAsync(eventsAvailable: true);
        Assert.Equal("Nu s-a scris niciun fișier: lista afișată este goală.", vm.NothingToExport(vm.Rows.Count));
        Assert.Contains("lista este goală", vm.SealCsvExport(DeviceMonitorViewModel.PrepareCsv(vm.Rows))!.Reason);
        Assert.DoesNotContain(OperationAudit.DeviceExportCsv, _audited);

        // the filter hides everything: the way out is said
        _present.Add(Stick);
        _now = T0.AddMinutes(1);
        await vm.RefreshAsync(initial: false);
        Assert.Equal("", vm.NothingToExport(vm.Rows.Count));
        vm.Filter = DeviceMonitorViewModel.FilterConnected;
        _present.Clear();
        _now = T0.AddMinutes(2);
        await vm.RefreshAsync(initial: false);
        Assert.Contains("„Toate dispozitivele”", vm.NothingToExport(vm.Rows.Count));
    }

    /// <summary>The save dialog cannot be driven here: the empty list is answered before it opens.</summary>
    [Fact]
    public void The_button_asks_for_no_file_when_the_list_is_empty()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var code = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.App", "Views", "MediaCenterView.xaml.cs"));
        var click = code[code.IndexOf("void ExportCsv_Click", StringComparison.Ordinal)..];
        Assert.InRange(click.IndexOf("NothingToExport(", StringComparison.Ordinal), 0, click.IndexOf("SaveFileDialog", StringComparison.Ordinal));
        Assert.Contains("DeviceCsv.FileName(", click);
        Assert.Contains("vm.CsvNote(", click);
    }

    [Fact]
    public async Task The_file_says_the_period_the_list_and_what_is_missing()
    {
        var first = T0.AddDays(-9);
        var journal = new DeviceJournal
        {
            Runs = [new MonitorRun { RunId = "A", StartUtc = first, LastBeatUtc = first.AddHours(8), EndUtc = first.AddHours(8) }],
            Devices = [new DeviceJournalEntry { Identity = "OLD", Class = DeviceClass.UsbStorage, Name = "OLD", FirstSeenUtc = first.AddHours(1), LastConnectedUtc = first.AddHours(1) }],
        };
        using var vm = Vm(journal);
        await vm.StartAsync(eventsAvailable: true);
        _now = T0.AddHours(1);
        await vm.RefreshAsync(initial: false);
        Assert.Equal((first, _now), vm.ListPeriod());
        var export = DeviceMonitorViewModel.PrepareCsv(vm.Rows, vm.CsvNote(vm.Rows.Count));
        var lines = Encoding.UTF8.GetString(export.Bytes, 3, export.Bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("Stare;Nume;Tip;", lines[0]);
        Assert.Equal(1 + export.Rows + 1, lines.Length);
        Assert.Contains($"perioada {DeviceText.LocalTime(first)} – {DeviceText.LocalTime(_now)}", lines[^1]);
        Assert.Contains("„Toate dispozitivele”: 1 rând.", lines[^1]);
        Assert.Contains("Fiecare oră din fișier spune ce ceas folosește.", lines[^1]);
        Assert.Null(vm.SealCsvExport(export));

        // while the list cannot be read the period ends with the last good reading
        _listFails = new FormatException("motiv de test");
        _now = T0.AddHours(5);
        await vm.RefreshAsync(initial: false);
        Assert.Equal((first, T0.AddHours(1)), vm.ListPeriod());
        Assert.Contains("nu putea fi citită", vm.CsvNote(1));
    }
}
