using System.Text;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R19B, 4 and 5: findings about a stick began with the hour at which a document had last been changed, two days before the stick was connected, and named for it the source of another record;
/// the history of a stick did not count setupapi.dev.log among its sources.
/// </summary>
public sealed class MediaHourAndSourceTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private const string Serial = "SERIE0001", Document = "Plan.docx";
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 10, 41, 0, TimeSpan.Zero);
    private static int _row;

    private static TimelineEvent E(string source, double minute, string evidence, string path = "", string semantics = "", string method = "test", params (string K, string V)[] fields)
    {
        var e = new TimelineEvent
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(minute).UtcDateTime, "", method), TimeSemantics = semantics, Source = source, EvidenceId = evidence, Locator = $"row={Interlocked.Increment(ref _row)}", Summary = "s", Path = path,
        };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static List<TimelineEvent> Stick() =>
    [
        E("USB", 0, "EV-SYS", semantics: "USB device last arrival (DEVPKEY 0066)", fields: [("Serial", Serial), ("DriveLetter", "E:"), ("FriendlyName", "SanDisk Cruzer")]),
        E("USB", 60, "EV-SYS", semantics: "USB device last removal (DEVPKEY 0067)", fields: [("Serial", Serial), ("DriveLetter", "E:"), ("FriendlyName", "SanDisk Cruzer")]),
    ];

    /// <summary>A shortcut to a document that was last changed two days before; used ten minutes after the connection.</summary>
    private static TimelineEvent Shortcut() => E("LNK", -2 * 24 * 60, "EV-LNK", @"E:\" + Document, "target file last modified, as recorded in the link header",
        fields: [("LnkFileModifiedUtc", T0.AddMinutes(10).ToString("o")), ("DriveType", "REMOVABLE")]);

    private static TimelineEvent Installed(double minute, string zone) => E(SetupApiLogParser.SourceName, minute, "EV-SETUP", semantics: "device first installed (section start)", method: $"ora locală a stației ({zone}) → UTC",
        fields: [("DeviceInstanceId", $@"USBSTOR\Disk&Ven_SanDisk&Prod_Cruzer&Rev_1.00\{Serial}&0")]);

    private static List<Finding> Rules(params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input { Scope = W14.Classified() });
    }

    [Theory]
    [InlineData("MEDIA-AFTER-CONNECT")]
    [InlineData("MEDIA-USAGE")]
    [InlineData("MEDIA-FILE-ACTIVITY")]
    public void A_finding_about_a_stick_has_the_hours_of_the_connection_and_of_the_use(string rule)
    {
        List<TimelineEvent> events = [.. Stick(), Shortcut()];
        var f = Assert.Single(Rules([.. events]), x => x.RuleId == rule);
        Assert.Equal((T0, T0.AddMinutes(10)), (f.FirstSeenUtc!.Value, f.LastSeenUtc!.Value));
        // every record that is cited has an hour of the finding (the verifier calls the finding contradicted otherwise); the shortcut is named with its file
        Assert.NotEmpty(f.SupportingEvidence);
        Assert.All(f.SupportingEvidence, r => Assert.InRange(events.Single(e => (e.EvidenceId, e.Locator) == (r.EvidenceId, r.Locator)).Time.Utc!.Value, T0, T0.AddMinutes(10)));
        Assert.Contains($"Ora folosirii pentru „{Document}” (EV-LNK) este luată din scurtătură", f.Description);
    }

    [Fact]
    public void The_history_counts_the_setup_log_and_names_it_in_words()
    {
        var f = Assert.Single(Rules([.. Stick(), Installed(-8 * 24 * 60, "Europe/Bucharest")]), x => x.RuleId == "MEDIA-HISTORY");
        Assert.Contains("din 2 surse (jurnalul de instalare a dispozitivelor (setupapi.dev.log), registrul SYSTEM (USBSTOR / proprietăți dispozitiv))", f.Description);
        Assert.Equal(T0.AddDays(-8), f.FirstSeenUtc);
        Assert.Contains("instalarea driverului", f.PlainWhat);
        Assert.Contains(f.SupportingEvidence, r => r.EvidenceId == "EV-SETUP");
    }

    /// <summary>The setup log writes the clock of the station: without its zone, the hour cannot stand beside the others.</summary>
    [Fact]
    public void A_setup_log_without_the_zone_of_the_station_gives_no_hour_and_is_not_said_to_be_read()
    {
        var dir = Directory.CreateTempSubdirectory("ladfir_setup_").FullName;
        try
        {
            var p = Path.Combine(dir, "setupapi.dev.log");
            File.WriteAllText(p, $">>>  [Device Install (Hardware initiated) - USBSTOR\\Disk&Ven_SanDisk&Prod_Cruzer&Rev_1.00\\{Serial}&0]\r\n>>>  Section start 2026/11/03 09:00:00.000\r\n<<<  [Exit status: SUCCESS]\r\n", new UTF8Encoding(false));
            foreach (var (zone, sources) in new[] { ("", 1), ("GTB Standard Time", 2) })
            {
                var sink = new ListSink();
                new SetupApiLogParser().Parse(new EvidenceItem { EvidenceId = "EV-SETUP", CaseId = "C", Source = "SetupAPI", SourceType = SetupApiLogParser.SourceTypeName, StoredPath = p, Timezone = zone }, p, sink, default);
                Assert.Equal(sources, Wp14Rules.History([.. Stick(), .. sink.Events], Serial).Select(t => t.Source).Distinct().Count());
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_source_of_the_hour_is_that_of_the_record_which_has_it()
    {
        var f = new Finding
        {
            FindingId = "F-1", RuleId = "MEDIA-USAGE", Title = "t", Severity = Severity.Low, Description = "d", FirstSeenUtc = T0, LastSeenUtc = T0.AddMinutes(10),
            SupportingEvidence = [new("EV-1", "a", "x", TimeSource: "Registry key last write"), new("EV-2", "b", "y", TimeSource: "EVTX TimeCreated"), new("EV-3", "c", "z", TimeSource: "Registry key last write")],
        };
        string When(Func<EvidenceRef, DateTimeOffset, bool?>? has) => InvestigationReportText.MistakeBlockOf(f, TimeZoneInfo.Utc, _ => [], hasHour: has).Lines.Single(l => l.StartsWith("Când: ", StringComparison.Ordinal));
        string first = When(null).Split("sursa orei: ")[1], log = When((e, _) => e.EvidenceId == "EV-2").Split("sursa orei: ")[1];
        Assert.NotEqual(first, log);
        Assert.EndsWith($" · sursa orei de la început: {log}; a celei de la sfârșit: {first}", When((e, at) => at == T0 ? e.EvidenceId == "EV-2" : e.EvidenceId == "EV-3"));
        // no record has the hour: its source is not known, and none is said; an evidence that has no record of its own (a registry value) is believed
        Assert.DoesNotContain("sursa", When((_, _) => false));
        Assert.Equal(first, When((_, _) => null).Split("sursa orei: ")[1]);
    }

    /// <summary>The demonstration: no finding about a stick begins before the stick was seen, and the hour in the text of the report is that of its description.</summary>
    [Fact]
    public void In_the_demonstration_what_followed_a_connection_begins_with_it()
    {
        foreach (var f in demo.Result.Findings.Where(f => f.RuleId is "MEDIA-AFTER-CONNECT" or "MEDIA-USAGE" or "MEDIA-FILE-ACTIVITY"))
        {
            var stick = Assert.Single(Wp14Rules.ObservedUsb(demo.Result.Timeline), m => (f.Title + f.Description).Contains(m.Serial, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(Wp14Rules.Connections(stick), k => (k.ConnectUtc - f.FirstSeenUtc!.Value).Duration() <= AfterConnect.Before || k.ConnectUtc <= f.FirstSeenUtc && f.RuleId == "MEDIA-FILE-ACTIVITY");
        }
    }
}
