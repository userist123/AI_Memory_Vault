using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Conturi locale și USB”: each table shows the rows its title names, and no label accuses where the events only inform.</summary>
public sealed class StandalonePageTests
{
    private static XDocument Page()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Path.Combine(dir.FullName, "LogAnalyzer.App", "Views", "KerberosAndLateralMovementView.xaml") is var file && File.Exists(file)) return XDocument.Load(file);
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    private static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    private static XElement Tab(string header) => Page().Descendants().Single(e => e.Name.LocalName == "TabItem" && Attr(e, "Header") == header);

    [Theory]
    [InlineData("Medii USB și echipamente removabile", "StorageMediaFindings")]
    [InlineData("Conturi SAM și administratori locali", "LocalAccountFindings")]
    public void Each_table_its_count_and_its_empty_text_are_bound_to_the_rows_the_tab_names(string tab, string list)
    {
        var page = Tab(tab);
        Assert.Equal($"{{Binding {list}}}", Attr(page.Descendants().Single(e => e.Name.LocalName == "DataGrid"), "ItemsSource"));
        Assert.Contains(page.Descendants(), e => Attr(e, "Tag") == $"{{Binding {list}.Count}}");
        Assert.Contains(page.Descendants(), e => Attr(e, "Text") == $"{{Binding {list}Text}}");
        Assert.NotNull(typeof(MainViewModel).GetProperty(list));
        Assert.Equal(typeof(string), typeof(MainViewModel).GetProperty(list + "Text")?.PropertyType);
        // the columns are properties of the row
        foreach (var column in page.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn"))
            Assert.NotNull(typeof(StandaloneSamFinding).GetProperty(Attr(column, "Binding").Replace("{Binding ", "").Replace("{conv:TableTime ", "").Split(',', '}')[0]));
    }

    [Fact]
    public void Only_storage_devices_go_to_the_table_of_media()
    {
        const string disk = "{4d36e967-e325-11ce-bfc1-08002be10318}";
        static string Data(params (string Name, string Value)[] f) => "<Event><EventData>" + string.Concat(f.Select(x => $"<Data Name='{x.Name}'>{x.Value}</Data>")) + "</EventData></Event>";
        var rows = new StandaloneSamAuditEngine().Analyze(
        [
            new ParsedEvent { EventId = 6416, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc), XmlData = Data(("DeviceId", @"USBSTOR\Disk&amp;Ven_Contoso&amp;Prod_Stick&amp;Rev_1.00\TESTSERIAL01&amp;0"), ("ClassId", disk), ("ClassName", "DiskDrive")) },
            new ParsedEvent { EventId = 4672, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc), XmlData = Data(("SubjectUserName", "admin.lab"), ("SubjectDomainName", "LAB"), ("PrivilegeList", "SeDebugPrivilege")) },
        ]);

        Assert.Equal(2, rows.Count);
        Assert.Contains("USB", Assert.Single(rows, MainViewModel.IsStorageRow).FindingType);
    }

    /// <summary>T11-18: the USB history of the registry, loaded from a table without the station, and event 6416 of a named station: one stick, by its serial.</summary>
    [Fact]
    public void A_stick_in_the_USB_history_and_in_event_6416_is_one_device()
    {
        static ParsedEvent Connected(string station, string serial) => new()
        {
            EventId = 6416, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = station, TimeCreated = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc),
            XmlData = $@"<Event><EventData><Data Name='DeviceId'>USBSTOR\Disk&amp;Ven_Contoso&amp;Prod_Stick&amp;Rev_1.00\{serial}&amp;0</Data><Data Name='ClassId'>{{4d36e967-e325-11ce-bfc1-08002be10318}}</Data><Data Name='ClassName'>DiskDrive</Data></EventData></Event>",
        };
        static ParsedEvent History(string station, string serial) => new()
        {
            EventId = 20110, ProviderName = "Triage-UsbHistory", MachineName = station, TimeCreated = new DateTime(2026, 11, 21, 9, 0, 0, DateTimeKind.Utc),
            XmlData = $"<UsbDevice><Device>Disk&amp;Ven_Contoso&amp;Prod_Stick&amp;Rev_1.00</Device><Serial>{serial}&amp;0</Serial><FriendlyName>Contoso Stick USB Device</FriendlyName></UsbDevice>",
        };
        static (int Sticks, List<StandaloneSamFinding> Rows) Seen(params ParsedEvent[] events) =>
            (new StandaloneSamAuditEngine().GetSummary(events).UsbStorageEventsCount, new StandaloneSamAuditEngine().Analyze(events).Where(MainViewModel.IsStorageRow).ToList());

        const string unnamed = LogAnalyzer.Infrastructure.Parsers.TriageCsvParser.UnknownStation;
        // as at the tester: two sticks in the history, one of them also in an event of the station; in either order
        foreach (var events in new ParsedEvent[][] { [History(unnamed, "TESTSERIAL01"), History(unnamed, "TESTSERIAL02"), Connected("LAB-PC", "TESTSERIAL02")], [Connected("LAB-PC", "TESTSERIAL02"), History("", "TESTSERIAL02"), History("", "TESTSERIAL01")] })
        {
            var (sticks, rows) = Seen(events);
            Assert.Equal(2, sticks);
            Assert.Equal(2, rows.Count);
            var both = Assert.Single(rows, r => r.TargetAccountOrResource.Contains("TESTSERIAL02"));
            Assert.Contains("LAB-PC", both.Description);
            Assert.Contains("Security 6416", both.SourceProcessOrDevice);
            Assert.Contains("istoricul USB", both.SourceProcessOrDevice);
            Assert.Contains("nu numește stația", both.Description);
            Assert.Equal(new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc), both.Timestamp);   // the hour of the event, not of the collection
        }
        // the same stick on two named stations is a fact about each of them
        Assert.Equal(2, Seen(Connected("LAB-PC", "TESTSERIAL01"), Connected("LAB-PC2", "TESTSERIAL01")).Sticks);
        // no other serial is joined
        Assert.Equal(2, Seen(Connected("LAB-PC", "TESTSERIAL01"), History(unnamed, "TESTSERIAL02")).Sticks);
    }

    [Fact]
    public void The_labels_say_what_the_numbers_count()
    {
        var texts = Page().Descendants().SelectMany(e => new[] { Attr(e, "Text"), Attr(e, "Header") }).Where(t => t.Length > 0).ToList();

        foreach (var accusation in new[] { "Abuz", "abuziv", "Detecții", "Alterare", "auditpol", "SeDebugPrivilege", "BUILTIN", "Ora conectării" })
            Assert.DoesNotContain(texts, t => t.Contains(accusation, StringComparison.Ordinal));
        Assert.Contains("{Binding StationAnalysisScopeText}", texts);   // how many events the numbers cover
        Assert.NotNull(typeof(MainViewModel).GetProperty("StationAnalysisScopeText"));
    }
}
