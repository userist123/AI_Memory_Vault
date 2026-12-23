using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The USB storage devices that Windows Setup copied at a big update (DeviceMigration): told by their serial, with their last date, and never as a sign of cleaning by themselves.</summary>
public sealed class DeviceMigrationTests : IDisposable
{
    private const int Dword = 4, Binary = 3, MultiSz = 7;
    private const string Setup = @"Setup\Upgrade\PnP\CurrentControlSet\Control\DeviceMigration\Devices\", Now = @"ControlSet001\Control\DeviceMigration\Devices\";
    private const string Stick = @"USBSTOR\Disk&Ven_Acme&Prod_Stick_3.0&Rev_1.00\DEMO0001&0";
    private static readonly DateTime Last = new(2026, 9, 1, 14, 30, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset Update = new(2026, 10, 14, 9, 15, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("migr_").FullName;
    private readonly IDisposable _clock = CaseClock.Use(TimeZoneInfo.Utc);
    public void Dispose() { _clock.Dispose(); Directory.Delete(_dir, true); }

    private static void Copy(RegfBuilder.Key root, string path, DateTime? last, int present = 0, string name = "")
    {
        var k = root.Sub(path);
        k.Value("Present", Dword, BitConverter.GetBytes(present));
        if (last is { } t) k.Value("LastPresentDate", Binary, BitConverter.GetBytes(t.ToFileTimeUtc()));
        if (name.Length > 0) k.Value("BusDeviceDesc", RegfBuilder.String, name);
    }

    private (List<TimelineEvent> Usb, ParseResult Result) Parse(Action<RegfBuilder.Key> fill)
    {
        var root = new RegfBuilder.Key("ROOT", Last);
        root.Sub("Select").Value("Current", Dword, BitConverter.GetBytes(1));
        fill(root);
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N"), "SYSTEM");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, RegfBuilder.Build(root, "SYSTEM"));
        var sink = new ListSink();
        var r = new UsbDevicesParser().Parse(new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = "system_hive", StoredPath = f, OriginalPath = @"C:\Windows\System32\config\SYSTEM" }, f, sink, default);
        return (sink.Events.Where(e => e.Source == "USB").ToList(), r);
    }

    private static IEnumerable<EvidenceGap> Gaps(ParseResult r) => r.Gaps.Where(g => g.Artifact == "dispozitivele copiate la actualizarea Windows");

    [Fact]
    public void A_stick_that_Setup_copied_and_that_has_no_key_now_is_known_with_its_last_date()
    {
        var (usb, r) = Parse(k => Copy(k, Setup + Stick, Last, name: "Acme Stick USB Device"));   // no Enum\USBSTOR at all, as after an update with no stick since
        var e = Assert.Single(usb);
        Assert.Equal((new DateTimeOffset(Last), "DEMO0001", "Acme", "Stick 3.0", "DeviceMigration"), (e.Time.Utc!.Value, e.Fields["Serial"], e.Fields["Vendor"], e.Fields["Product"], e.Fields["Interface"]));
        Assert.Equal("USB Acme Stick 3.0 (DEMO0001): cunoscut dinainte de actualizarea Windows, prezent ultima dată la 2026-09-01 14:30 UTC. Actualizarea reface cheile din Enum, deci lipsa cheii lui de acolo nu arată singură o ștergere.", e.Summary);
        Assert.Equal(@"USBSTOR\Disk&Ven_Acme&Prod_Stick_3.0&Rev_1.00\DEMO0001&0", e.Fields["InstanceId"]);
        Assert.Equal("ultima prezență a dispozitivului USB dinaintea actualizării Windows", TimeSources.Ro(e.TimeSemantics));
        Assert.Contains("sau cheia a fost ștearsă; o actualizare Windows reface această cheie, iar registrul păstrează un dispozitiv de dinaintea ei", Assert.Single(r.Gaps, g => g.Artifact == "USBSTOR").Reason);
        Assert.Empty(Gaps(r));
    }

    [Fact]
    public void A_stick_with_a_key_of_its_own_is_told_from_it_only()
    {
        var (usb, _) = Parse(k => { Copy(k, Setup + Stick, Last); Copy(k, Now + Stick, Last); k.Sub(@"ControlSet001\Enum\" + Stick).Value("FriendlyName", RegfBuilder.String, "Acme Stick"); });
        Assert.Equal("USBSTOR", Assert.Single(usb).Fields["Interface"]);
    }

    [Fact]
    public void The_keys_of_one_stick_are_one_row_and_other_devices_are_never_told_as_a_stick()
    {
        var (usb, _) = Parse(k =>
        {
            Copy(k, Setup + Stick, Last.AddDays(-20));
            Copy(k, Now + Stick, Last);
            Copy(k, Setup + @"USB\VID_1234&PID_5678\DEMO0001", Last.AddDays(-20));
            k.Sub(Setup + @"USB\VID_1234&PID_5678\DEMO0001").Value("CompatibleIds", MultiSz, System.Text.Encoding.Unicode.GetBytes("USB\\Class_08&SubClass_06&Prot_50\0USB\\Class_08\0\0"));
            Copy(k, Setup + @"SWD\WPDBUSENUM\_??_USBSTOR#Disk&Ven_Beta&Prod_Card&Rev_2#DEMO0002&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", Last);
            // a mouse, an internal disk, a volume of an internal disk, another software device
            Copy(k, Setup + @"USB\VID_9999&PID_0001\MOUSE1", Last);
            Copy(k, Setup + @"SCSI\Disk&Ven_Intern&Prod_NVMe\5&1234&0&000000", Last);
            Copy(k, Setup + @"STORAGE\Volume\{11111111-2222-3333-4444-555555555555}#00000000" + "00100000", Last);
            Copy(k, Setup + @"SWD\WPDBUSENUM\{11111111-2222-3333-4444-555555555555}#00000000" + "00100000", Last);
            Copy(k, Setup + @"SWD\PRINTENUM\USBSTOR#x#DEMO0009&0", Last);
            // deeper than a device lies
            Copy(k, Setup + @"USBSTOR\Disk&Ven_Acme&Prod_Stick_3.0&Rev_1.00\DEMO0001&0\Ceva\Disk&Ven_Fals\DEMO0008&0", Last);
        });
        Assert.Equal(["DEMO0001", "DEMO0002"], usb.Select(e => e.Fields["Serial"]).Order());
        var stick = usb.Single(e => e.Fields["Serial"] == "DEMO0001");
        Assert.Equal((new DateTimeOffset(Last), "VID_1234&PID_5678"), (stick.Time.Utc!.Value, stick.Fields["VidPid"]));   // the latest of its dates
        Assert.Equal("Beta", usb.Single(e => e.Fields["Serial"] == "DEMO0002").Fields["Vendor"]);
    }

    public static TheoryData<byte[]> BadDates => new() { new byte[7], new byte[9], new byte[8], BitConverter.GetBytes(long.MaxValue), BitConverter.GetBytes(new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()), BitConverter.GetBytes(DateTime.UtcNow.AddYears(3).ToFileTimeUtc()) };

    [Theory, MemberData(nameof(BadDates))]
    public void A_last_date_that_cannot_be_real_is_not_on_the_timeline_and_is_said(byte[] date)
    {
        var (usb, r) = Parse(k => { Copy(k, Setup + Stick, null, present: 2); k.Sub(Setup + Stick).Value("LastPresentDate", Binary, date); });
        var e = Assert.Single(usb);
        Assert.False(e.Time.IsKnown);
        Assert.Contains("fără o dată a ultimei prezențe care să poată fi citită", e.Summary);   // Present = 2 says nothing
        Assert.Contains("nu poate fi folosită", Assert.Single(Gaps(r)).Reason);
    }

    [Fact]
    public void A_stick_connected_during_the_update_has_no_date_and_that_is_no_gap()
    {
        var (usb, r) = Parse(k => Copy(k, Setup + Stick, null, present: 1));
        Assert.Contains("conectat când a început actualizarea (ora nu este notată)", Assert.Single(usb).Summary);
        Assert.Empty(Gaps(r));
    }

    [Fact]
    public void Hostile_names_are_cleaned_and_cut()
    {
        var (usb, _) = Parse(k =>
        {
            Copy(k, Setup + @"USBSTOR\Disk&Ven_&0&Prod_&0&Rev_&0\&0", Last);                         // no serial at all
            Copy(k, Setup + @"USBSTOR\Disk&Ven_" + new string('V', 3_000) + @"&Prod_X&Rev_\SER" + new string('9', 3_000) + "&0", Last, name: "Stick\u202Egpj\u0007");
            Copy(k, Setup + "USBSTOR\\\u0001&0\\DEMO0003&0", Last, name: "Stick\u202Egpj\u0007");
        });
        Assert.Equal(2, usb.Count);
        Assert.All(usb, e =>
        {
            Assert.True(e.Summary.Length < 1_000 && e.Locator.Length < 700 && e.Fields.Values.All(v => v.Length < 800));
            Assert.DoesNotContain(e.Summary + e.Locator + string.Concat(e.Fields.Values), c => char.IsControl(c) || c == '\u202E');
        });
    }

    [Fact]
    public void A_hundred_thousand_instances_are_cut_and_the_cut_is_said()
    {
        var (usb, r) = Parse(k =>
        {
            for (int d = 0; d < 2; d++)
            {
                var device = k.Sub(Setup + $@"USBSTOR\Disk&Ven_Acme&Prod_S{d}&Rev_1");
                for (int i = 0; i < 50_000; i++) device.Children.Add(new RegfBuilder.Key($"S{d}N{i:D6}&0", Last));
            }
        });
        Assert.Equal(DeviceMigration.MaxInstances, usb.Count);
        Assert.Contains("restul nu au fost citite", Assert.Single(Gaps(r)).Reason);
    }

    [Fact]
    public void A_hive_without_these_keys_says_nothing_of_an_update()
    {
        var (usb, r) = Parse(k => k.Sub(@"ControlSet001\Services"));
        Assert.Empty(usb);
        Assert.Empty(Gaps(r));
        Assert.DoesNotContain("actualizare", Assert.Single(r.Gaps, g => g.Artifact == "USBSTOR").Reason);
    }

    // ---- what is made of it ----

    private static TimelineEvent Row(string source, DateTimeOffset at, string meaning, string eventId, params (string K, string V)[] f) => new()
    { Time = Timestamp.FromUtc(at.UtcDateTime, "", "t"), TimeSemantics = meaning, Source = source, EventId = eventId, EvidenceId = "EV-R", Locator = $"row={at.Ticks}{eventId}", Summary = source, Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase) };

    private static TimelineEvent Copied(string serial, DateTimeOffset at) => Row("USB", at, DeviceMigration.Meaning, "", ("Serial", serial), ("FriendlyName", "Acme Stick"), ("Interface", DeviceMigration.Interface));

    private static List<Finding> Rules(WindowsRefresh? windows, params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input { Scope = new CaseScope { Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Classified }, Windows = windows });
    }

    [Fact]
    public void The_last_date_is_told_in_the_history_of_the_stick_and_is_not_a_connection()
    {
        var found = Rules(null, Copied("DEMO0001", new DateTimeOffset(Last)));
        var history = Assert.Single(found, f => f.RuleId == "MEDIA-HISTORY");
        Assert.Contains("are urme fără o oră de conectare dovedită: cunoscut dinainte de actualizarea Windows, prezent ultima dată pe 1 septembrie 2026, la ora 14:30", history.PlainWhat);
        Assert.Contains("dispozitive copiate la actualizarea Windows", history.Description);
        Assert.DoesNotContain(found, f => f.RuleId == "MEDIA-TRACES-DELETED");      // not a sign of cleaning by itself
        var medium = Assert.Single(Wp14Rules.ObservedUsb([Copied("DEMO0001", new DateTimeOffset(Last))]));
        Assert.Empty(Wp14Rules.ConnectionTimes(medium));
        Assert.Empty(Wp14Rules.Connections(medium));
        Assert.Equal([DeviceMigration.Channel], medium.Channels);
    }

    [Fact]
    public void A_copied_device_is_not_a_key_in_Enum_and_only_adds_its_last_date_to_the_finding_about_deleted_traces()
    {
        var logged = Row("EventLog:Microsoft-Windows-Partition/Diagnostic", Update.AddDays(2), "recorded", "1006", ("SerialNumber", "DEMO0001"), ("BusType", "7"), ("Capacity", "32000000000"), ("Model", "Stick"));
        var live = Row("USB", Update.AddDays(3), "", "", ("Serial", "LIVE01"), ("Interface", "USBSTOR"));
        var f = Assert.Single(Rules(new WindowsRefresh(Update, true, "x"), logged, live, Copied("DEMO0001", new DateTimeOffset(Last))), f => f.RuleId == "MEDIA-TRACES-DELETED");
        Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, f.Signals!);           // connected after the update and without a key now
        Assert.Contains("prezent ultima dată înainte de actualizarea Windows la 2026-09-01 14:30 UTC", f.Description);
    }

    /// <summary>
    /// The list that Windows Setup kept holds other sticks and not this one (R27-8): its key may have been missing already when the update began, so the update does not explain that it is missing now.
    /// </summary>
    [Fact]
    public void A_stick_that_is_not_in_the_list_kept_at_the_update_is_not_explained_by_the_update()
    {
        var windows = new WindowsRefresh(Update, true, "x");
        TimelineEvent Logged(string serial) => Row("EventLog:Microsoft-Windows-Partition/Diagnostic", Update.AddDays(-20), "recorded", "1006" , ("SerialNumber", serial), ("BusType", "7"), ("Capacity", "32000000000"), ("Model", "Stick"));
        var live = Row("USB", Update.AddDays(3), "", "", ("Serial", "LIVE01"), ("Interface", "USBSTOR"));
        Finding Of(WindowsRefresh w, params TimelineEvent[] events) => Assert.Single(Rules(w, events), f => f.RuleId == "MEDIA-TRACES-DELETED");
        const string one = "Windows a fost actualizat pe 2026-10-14 09:15 UTC, dar lista de dispozitive păstrată atunci, atât cât a putut fi citită, cuprinde alte dispozitive USB de stocare, niciunul cu seria DEMO0009. " +
                           "Cheia lui putea lipsi încă dinainte de actualizare, de aceea lipsa ei nu este pusă pe seama actualizării. Ce copiază Windows în acea listă nu este documentat.";
        void NotExplained(Finding f)
        {
            Assert.Equal(Severity.Medium, f.Severity);
            Assert.Contains(Wp14Rules.TracesMayBeCleanedSignal, f.Signals!);
            Assert.Contains(one, f.Description);
            Assert.DoesNotContain("nu arată o curățare", f.Description);
            Assert.Empty(AntiOverclaim.Violations(f));
        }
        var other = Copied("DEMO0001", new DateTimeOffset(Last));
        NotExplained(Of(windows, Logged("DEMO0009"), live, other));
        Assert.Contains("niciunul cu seriile DEMO0008, DEMO0009. Cheile lor puteau lipsi încă dinainte de actualizare, de aceea lipsa lor nu este pusă", Of(windows, Logged("DEMO0008"), Logged("DEMO0009"), live, other).Description);
        // the one that the list has beside it stays explained
        var mixed = Of(windows, Logged("DEMO0009"), Logged("DEMO0001"), live, other);
        NotExplained(new Finding { FindingId = "F", RuleId = "R", Title = "t", Description = mixed.Description.Replace("deci lipsa de dinainte nu arată o curățare", ""), Severity = mixed.Severity, Signals = mixed.Signals });
        Assert.Contains("Alte dispozitive fără cheie, conectate doar înainte de această dată: DEMO0001. Windows a fost actualizat", mixed.Description);

        // in the list, or no list at all, or an installation (which keeps nothing of the Windows before it): as without the list
        Assert.Equal(Severity.Info, Of(windows, Logged("DEMO0009"), live, other, Copied("DEMO0009", new DateTimeOffset(Last))).Severity);
        Assert.Equal(Severity.Info, Of(windows, Logged("DEMO0009"), live).Severity);
        Assert.DoesNotContain("lista de dispozitive", Of(windows with { Updated = false }, Logged("DEMO0009"), live, other).Description);
        // seen after the update: that is already said, and the list adds nothing
        Assert.DoesNotContain("lista de dispozitive", Of(windows, Row("EventLog:Microsoft-Windows-Partition/Diagnostic", Update.AddDays(2), "recorded", "1006", ("SerialNumber", "DEMO0009"), ("BusType", "7"), ("Capacity", "32000000000"), ("Model", "Stick")), live, other).Description);

        // the usual case: every stick of the list was connected again since the update, so each has a key of its own and one row
        const string uas = @"USB\VID_1234&PID_5678\DEMO0002";
        foreach (var fill in new Action<RegfBuilder.Key>[]
        {
            k => { Copy(k, Setup + Stick, Last); k.Sub(@"ControlSet001\Enum\" + Stick).Value("FriendlyName", RegfBuilder.String, "Acme Stick"); },
            k => { Copy(k, Setup + uas, Last); k.Sub(Setup + uas).Value("DriverInfName", RegfBuilder.String, "uaspstor.inf"); k.Sub(@"ControlSet001\Enum\" + uas).Value("Service", RegfBuilder.String, "UASPStor"); k.Sub(@"ControlSet001\Enum\" + Stick); },
        })
        {
            var (usb, _) = Parse(fill);
            Assert.DoesNotContain(usb, e => e.Fields["Interface"] == DeviceMigration.Interface);
            NotExplained(Of(windows, [Logged("DEMO0009"), .. usb]));
        }
        var (noList, _) = Parse(k => k.Sub(@"ControlSet001\Enum\" + Stick).Value("FriendlyName", RegfBuilder.String, "Acme Stick"));
        Assert.Equal(Severity.Info, Of(windows, [Logged("DEMO0009"), .. noList]).Severity);
    }
}
