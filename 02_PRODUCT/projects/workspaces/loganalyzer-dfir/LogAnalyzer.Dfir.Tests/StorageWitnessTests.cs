using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Storage-ClassPnP 507 and StorageSpaces-Driver 207 write the serial of a disk without its bus: they add traces to a known medium, never a medium, never a connection.</summary>
public class StorageWitnessTests
{
    private const string Serial = "DEMO0001";
    private static TimelineEvent ClassPnp(string serial, double minute, string vendor = "Kingston ", string model = "DataTraveler 3.0") =>
        W11.Ev("Microsoft-Windows-Storage-ClassPnP/Operational", 507, minute, "Microsoft-Windows-StorDiag", ("DeviceNumber", "1"), ("Vendor", vendor), ("Model", model), ("SerialNumber", serial));
    private static TimelineEvent Spaces(string serial, double minute) =>
        W11.Ev("Microsoft-Windows-StorageSpaces-Driver/Operational", 207, minute, "Microsoft-Windows-StorageSpaces-Driver", ("DriveManufacturer", "Kingston"), ("DriveModel", "DataTraveler 3.0"), ("DriveSerial", serial));
    private static Finding History(params TimelineEvent[] events) => Assert.Single(NtfsLab.Rules(events), f => f.RuleId == "MEDIA-HISTORY");

    [Fact]
    public void A_known_stick_gets_them_as_traces_and_not_as_connections()
    {
        var f = History(W14.Usb(Serial), ClassPnp(" DEMO0001 ", 5), Spaces("DEMO0001", 7));
        Assert.Contains("o cerere a Windows către discul cu această serie („Kingston DataTraveler 3.0”) nu a reușit: discul era conectat sau tocmai fusese scos", f.Description);
        Assert.Contains("Windows a notat discul cu această serie („Kingston DataTraveler 3.0”)", f.Description);
        Assert.Equal(History(W14.Usb(Serial)).PlainWhat, f.PlainWhat);
        Assert.Empty(AntiOverclaim.Violations(f));
    }

    [Theory]
    [InlineData("DEMOINTERN01")]
    [InlineData("NULL")]
    [InlineData("")]
    [InlineData("0000" + "0000" + "0000" + "0000")]
    [InlineData("DEMO\u202E0001")]
    public void Alone_or_with_another_serial_they_say_nothing_about_a_medium(string serial)
    {
        Assert.DoesNotContain(NtfsLab.Rules(ClassPnp(serial, 0), Spaces(serial, 1)), f => f.RuleId.StartsWith("MEDIA-", StringComparison.Ordinal));
        Assert.DoesNotContain("această serie", History(W14.Usb(Serial), ClassPnp(serial, 5), Spaces(serial, 7)).Description);
    }

    [Fact]
    public void Ten_thousand_of_them_are_two_lines()
    {
        var f = History([W14.Usb(Serial), .. Enumerable.Range(0, 10_000).Select(i => ClassPnp(Serial, i, model: "x\u202Ey\n" + new string('m', 1000)))]);
        Assert.Contains("primul din 10.000 de evenimente de acest fel", f.Description);
        Assert.Contains("ultimul din 10.000 de evenimente de acest fel", f.Description);
        Assert.Equal(2, f.Description.Split("o cerere a Windows").Length - 1);
        Assert.DoesNotContain(f.Description, c => char.IsControl(c) || c == '\u202E');
        Assert.True(f.Description.Length < 4000);
    }

    [Fact]
    public void Their_meaning_does_not_call_the_disk_a_stick()
    {
        foreach (var (id, provider) in new[] { (507, "Microsoft-Windows-StorDiag"), (207, "Microsoft-Windows-StorageSpaces-Driver") })
        {
            var text = new List<string>();
            EventMeaning.Explain(id, provider, new Dictionary<string, string>(), text);
            Assert.DoesNotContain("stick", Assert.Single(text));
        }
    }
}
