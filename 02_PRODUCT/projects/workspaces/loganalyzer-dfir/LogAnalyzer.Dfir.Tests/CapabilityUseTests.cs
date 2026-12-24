using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Last use of the camera and of the microphone (ConsentStore), read from synthetic NTUSER and SOFTWARE hives.</summary>
public sealed class CapabilityUseTests : IDisposable
{
    private const int Qword = 11;
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("camera_").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private static void Use(RegfBuilder.Key root, string store, string program, long start, long? stop)
    {
        var k = root.Sub(store + "\\" + program);
        k.Value("LastUsedTimeStart", Qword, BitConverter.GetBytes(start));
        if (stop is { } s) k.Value("LastUsedTimeStop", Qword, BitConverter.GetBytes(s));
    }

    private string Hive(string name, Action<RegfBuilder.Key> fill)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        fill(root);
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, RegfBuilder.Build(root, name));
        return f;
    }

    private static (List<TimelineEvent> Rows, ParseResult Result) Parse(string file)
    {
        bool user = Path.GetFileName(file) == "NTUSER.DAT";
        var item = new EvidenceItem
        {
            EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = user ? "ntuser_hive" : "software_hive", StoredPath = file,
            OriginalPath = user ? @"C:\Users\user\NTUSER.DAT" : @"C:\Windows\System32\config\SOFTWARE",
        };
        var sink = new ListSink();
        EvidenceParserBase p = user ? new UserHiveParser() : new SoftwareHiveParser();
        using (CaseClock.Use(TimeZoneInfo.Utc))
        {
            var r = p.Parse(item, file, sink, default);
            return (sink.Events.Where(e => e.Source == CapabilityUse.EventSource).ToList(), r);
        }
    }

    private static long Ft(DateTime t) => t.ToFileTimeUtc();

    [Fact]
    public void The_last_use_of_each_program_has_its_own_row_with_start_and_stop()
    {
        var (rows, r) = Parse(Hive("NTUSER.DAT", k =>
        {
            Use(k, CapabilityUse.UserKey + @"\webcam\NonPackaged", "C:#Program Files#Apel#apel.exe", Ft(T0), Ft(T0.AddMinutes(25)));
            Use(k, CapabilityUse.UserKey + @"\webcam", "Vendor.CameraApp_8wekyb3d8bbwe", Ft(T0.AddDays(1)), 0);
            Use(k, CapabilityUse.UserKey + @"\microphone\NonPackaged", "D:#portabil#inregistrare.exe", Ft(T0.AddDays(2)), Ft(T0.AddDays(2).AddHours(-1)));
            k.Sub(CapabilityUse.UserKey + @"\webcam\NonPackaged\C:#doar#permisiune.exe").Value("Value", RegfBuilder.String, "Allow");
            Use(k, CapabilityUse.UserKey + @"\location\NonPackaged", "C:#harta.exe", Ft(T0), 0);   // not a camera and not a microphone
        }));
        Assert.Equal(3, rows.Count);
        var call = rows.Single(e => e.Process == "apel.exe");
        Assert.Equal((new DateTimeOffset(T0), @"C:\Program Files\Apel\apel.exe", "user"), (call.Time.Utc!.Value, call.Path, call.Fields["Account"]));
        Assert.Equal("Camera a fost folosită de apel.exe, până la 2026-11-20 08:25 UTC; ultima folosire notată de Windows în profilul „user”. Arată programul, nu ce s-a filmat.", call.Summary);
        Assert.Equal(@"NTUSER\" + CapabilityUse.UserKey + @"\webcam\NonPackaged\C:#Program Files#Apel#apel.exe\LastUsedTimeStart", call.Locator);
        var store = rows.Single(e => e.Fields["Packaged"] == "true");
        Assert.Contains("de aplicația Vendor.CameraApp_8wekyb3d8bbwe, fără oprire notată (la copierea registrului era în folosire", store.Summary);
        var mic = rows.Single(e => e.Fields[CapabilityUse.DeviceField] == CapabilityUse.Microphone);
        Assert.StartsWith("Microfonul a fost folosit de inregistrare.exe, cu o oră de oprire dinaintea pornirii", mic.Summary);
        Assert.EndsWith("nu ce s-a înregistrat.", mic.Summary);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == CapabilityUse.EventSource);
    }

    [Fact]
    public void Written_values_that_cannot_be_real_are_said_and_never_placed_in_time()
    {
        var (rows, r) = Parse(Hive("NTUSER.DAT", k =>
        {
            var store = CapabilityUse.UserKey + @"\webcam\NonPackaged";
            Use(k, store, "C:#a#negativ.exe", -5, 0);
            Use(k, store, "C:#a#sfarsit.exe", long.MaxValue, 0);
            Use(k, store, "C:#a#viitor.exe", Ft(DateTime.UtcNow.AddYears(5)), 0);
            Use(k, store, "C:#a#vechi.exe", Ft(new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc)), 0);
            Use(k, store, "C:#a#x\u0001\u001b[31m.exe", Ft(T0), long.MaxValue);
            k.Sub(store + @"\C:#a#text.exe").Value("LastUsedTimeStart", RegfBuilder.String, "ieri");
        }));
        Assert.Equal(5, rows.Count);
        Assert.Single(rows, e => e.Time.IsKnown);
        Assert.All(rows, e => Assert.DoesNotContain(e.Summary + e.Path + e.Process, char.IsControl));
        Assert.Contains("fără o oră de oprire care să poată fi citită", rows.Single(e => e.Time.IsKnown).Summary);
        Assert.StartsWith("x[31m.exe", rows.Single(e => e.Time.IsKnown).Process);
        Assert.Contains("cu o oră imposibilă în registru", rows.Single(e => e.Process == "sfarsit.exe").Summary);
        Assert.Contains(r.Gaps, g => g.Reason.StartsWith("4 programe au în evidența folosirii camerei o oră care nu poate fi reală"));
        Assert.Contains(r.Gaps, g => g.Reason.StartsWith("1 cheie din evidența folosirii camerei nu a putut fi citită"));
    }

    [Fact]
    public void More_programs_than_the_limit_are_said()
    {
        var (rows, r) = Parse(Hive("NTUSER.DAT", k =>
        {
            for (int i = 0; i < CapabilityUse.MaxPrograms + 3; i++) Use(k, CapabilityUse.UserKey + @"\microphone\NonPackaged", $"C:#p{i}.exe", Ft(T0), Ft(T0));
        }));
        Assert.Equal(CapabilityUse.MaxPrograms, rows.Count);
        Assert.Contains(r.Gaps, g => g.Reason.Contains("peste 2.000 de programe în evidența folosirii microfonului"));
    }

    [Fact]
    public void The_registry_of_the_computer_gives_rows_without_an_account()
    {
        var (rows, _) = Parse(Hive("SOFTWARE", k => Use(k, CapabilityUse.MachineKey + @"\microphone\NonPackaged", "C:#Windows#System32#serviciu.exe", Ft(T0), Ft(T0.AddMinutes(1)))));
        var e = Assert.Single(rows);
        Assert.Contains("pentru tot calculatorul, fără cont", e.Summary);
        Assert.Equal("", e.Fields["Account"]);
        Assert.StartsWith(@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager", e.Locator);
    }

    [Fact]
    public void A_person_s_registry_without_this_evidence_is_said_once_and_a_service_profile_is_not()
    {
        const string ua = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        Assert.Contains("Windows o ține de la Windows 10 1903", Assert.Single(Parse(Hive("NTUSER.DAT", k => k.Sub(ua))).Result.Gaps, g => g.Artifact == CapabilityUse.EventSource).Reason);
        Assert.DoesNotContain(Parse(Hive("NTUSER.DAT", k => k.Sub("Software"))).Result.Gaps, g => g.Artifact == CapabilityUse.EventSource);
    }

    [Fact]
    public void On_an_isolated_station_the_last_use_is_one_informational_sentence_and_changes_no_severity()
    {
        var facts = new AirGapFacts { EvidenceId = "EV-FACTS", CollectedUtc = T0, Hardware = [new() { Name = "Integrated Camera", PnpClass = "Camera", InstanceId = @"USB\VID_1\C", Enabled = true }] };
        Finding Rule(params TimelineEvent[] events) => Assert.Single(Wp14Rules.Run(events.ToList(), () => "F-1", new Wp14Input { Scope = TestScopes.Valid(), Facts = facts }), f => f.RuleId == "AIRGAP-COVERT-HARDWARE");
        TimelineEvent Used(string device, string program, double minute) => new()
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = CapabilityUse.EventSource, Process = program, EvidenceId = "EV-H", Locator = "NTUSER\\" + program, Summary = "t",
            Fields = new(StringComparer.OrdinalIgnoreCase) { [CapabilityUse.DeviceField] = device },
        };
        var without = Rule();
        Assert.DoesNotContain("ultima folosire", without.Description);           // no row: nothing is claimed
        var f = Rule(Used(CapabilityUse.Camera, "vechi.exe", 0), Used(CapabilityUse.Camera, "apel.exe", 30));
        Assert.Contains("ultima folosire notată de Windows: camera a fost folosită de apel.exe (", f.Description);
        Assert.EndsWith("nu ce s-a filmat sau s-a înregistrat.", f.Description);
        Assert.DoesNotContain("vechi.exe", f.Description);
        Assert.DoesNotContain("microfonul a fost folosit", f.Description);
        // L2 (wave 14): the row the sentence speaks of is cited; it changes nothing else
        Assert.Equal((without.Severity, without.SupportingEvidence.Count + 1), (f.Severity, f.SupportingEvidence.Count));
    }

    [Fact]
    public void The_registry_of_an_imported_case_gives_the_rows_in_the_timeline_with_the_clock_of_the_case()
    {
        var f = Hive("NTUSER.DAT", k => Use(k, CapabilityUse.UserKey + @"\webcam\NonPackaged", "C:#apel.exe", Ft(T0), Ft(T0.AddMinutes(25))));
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "camera", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [f]);
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        var e = Assert.Single(r.Timeline, e => e.Source == CapabilityUse.EventSource);
        Assert.Equal(new DateTimeOffset(T0), e.Time.Utc);
        Assert.Contains("până la " + CaseClock.At(new DateTimeOffset(T0.AddMinutes(25)), CaseClock.Of(ws.Info).Zone), e.Summary);
        Assert.DoesNotContain(r.Findings, x => x.SupportingEvidence.Any(s => s.Locator == e.Locator));
    }
}
