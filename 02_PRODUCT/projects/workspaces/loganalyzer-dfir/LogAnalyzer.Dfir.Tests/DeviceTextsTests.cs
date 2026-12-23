using System.IO;
using LogAnalyzer.Dfir.Devices;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What the device pages write: an error in Romanian, an hour with its clock, the export with its period.</summary>
public sealed class DeviceTextsTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>.NET writes its messages in English on every Windows: none of them reaches a sentence of the monitor, of the inventory or of the watcher as it is.</summary>
    [Fact]
    public void No_sentence_about_devices_holds_a_raw_error_message()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var files = new[] { "LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows" }.SelectMany(p => Directory.GetFiles(Path.Combine(root!, p, "Devices"), "*.cs")).ToList();
        Assert.Contains(files, f => f.EndsWith("DeviceMonitorJournal.cs"));
        Assert.Contains(files, f => f.EndsWith("DeviceWatcher.cs"));
        foreach (var f in files)
        {
            var code = File.ReadAllText(f);
            Assert.DoesNotContain("ex.Message", code);
            Assert.DoesNotContain("mv.Message", code);
            Assert.DoesNotContain("GetBaseException().Message", code);
        }
    }

    [Fact]
    public void A_journal_that_cannot_be_read_says_why_in_romanian()
    {
        var dir = Directory.CreateTempSubdirectory("la-devtext-").FullName;
        try
        {
            var file = Path.Combine(dir, "device_monitor.json");
            File.WriteAllText(file, "{ nu este json");
            DeviceJournalStore.Load(file, out var damaged);
            Assert.StartsWith("Jurnalul monitorului de dispozitive este deteriorat (", damaged);
            Assert.DoesNotContain("invalid start", damaged);
            Assert.DoesNotContain("LineNumber", damaged);
            Assert.DoesNotContain(".)", damaged);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Every_hour_on_the_sheet_of_a_device_names_its_clock()
    {
        var device = new DeviceRecord { Kind = DeviceKind.UsbStorage, InstanceId = @"USBSTOR\X\AA001", Serial = "FAKESN0001", FirstConnectedUtc = T0, LastConnectedUtc = T0, Connections = [T0, T0.AddHours(1)] };
        var rows = DeviceDetails.For(new DeviceAssessment(device, RegisterMatch.NotRegistered, "", "v", "w"));
        var hours = rows.Where(r => r.Value.Contains("2027-03-01") || r.Label.Contains("2027-03-01")).ToList();
        Assert.Equal(3, hours.Count);
        Assert.All(hours, r => Assert.Contains("(România)", r.Label + r.Value));
    }

    [Fact]
    public void The_exported_file_and_its_name_carry_the_period_and_the_first_line_stays_the_header()
    {
        var from = T0.AddDays(-9);
        static string Stamp(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Language.StationClock.Romania).ToString("yyyyMMdd_HHmm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"Dispozitive_{Stamp(from)}-{Stamp(T0)}.csv", DeviceCsv.FileName(from, T0));
        var note = DeviceCsv.Note(from, T0, 21, "Toate dispozitivele", "Lipsește ceva.");
        Assert.StartsWith($"Monitor dispozitive, perioada {DeviceText.LocalTime(from)} – {DeviceText.LocalTime(T0)} ", note);
        Assert.Contains("Lista „Toate dispozitivele”: 21 de rânduri.", note);
        Assert.EndsWith(" Lipsește ceva.", note);
        var lines = DeviceCsv.Build([["a", "b"]], note).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal([DeviceCsv.Line(DeviceCsv.Headers), "a;b", DeviceCsv.Quote(note)], lines);
        Assert.Equal(2, DeviceCsv.Build([["a", "b"]]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }
}
