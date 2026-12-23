using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Engines;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The analysis reads the newest 50.000 events: with more loaded, an older attack on the domain or an older USB stick was not on its page and not in any report, and nothing said so. The two engines
/// that look for such rare events now look in all of them, from the events that matter.
/// </summary>
[Collection("LicenseGate")]     // the exports ask it
public sealed class WholeSessionSignsTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Security = "Microsoft-Windows-Security-Auditing", Replicate = "{1131f6aa-9c07-11d1-f79f-00c04fc2dcd2}", ReplicatePasswords = "{1131f6ad-9c07-11d1-f79f-00c04fc2dcd2}";
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-whole-" + Guid.NewGuid().ToString("N"));
    private readonly BlockingCollection<Action> _window = [];
    private readonly SynchronizationContext? _before = SynchronizationContext.Current;

    public WholeSessionSignsTests() => SynchronizationContext.SetSynchronizationContext(new Window(_window));

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_before);
        for (int left = 50; left > 0; left--)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    private sealed class Window(BlockingCollection<Action> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.Add(() => d(state));
    }

    // ───────────── the events ─────────────

    private static ParsedEvent Event(DateTime at, int id, string station, params (string Name, string? Value)[] data) => new()
    {
        EventId = id, ProviderName = Security, MachineName = station, TimeCreated = at, Message = "", Level = "Information",
        XmlData = $"<Event><EventData>{string.Concat(data.Select(d => $"<Data Name='{d.Name}'>{SecurityElement.Escape(d.Value)}</Data>"))}</EventData></Event>",
    };

    private static ParsedEvent Ticket(DateTime at, string controller, string account, string service, string encryption = "0x12", string status = "0x0") => Event(at, 4769, controller,
        ("TargetUserName", account + "@LAB.LOCAL"), ("ServiceName", service), ("TicketEncryptionType", encryption), ("Status", status), ("IpAddress", "::ffff:192.0.2.31"));

    private static ParsedEvent LogonTicket(DateTime at, string controller, string account, string preAuthentication = "2", string encryption = "0x12") => Event(at, 4768, controller,
        ("TargetUserName", account), ("ServiceName", "krbtgt"), ("Status", "0x0"), ("TicketEncryptionType", encryption), ("PreAuthType", preAuthentication), ("IpAddress", "192.0.2.32"));

    private static ParsedEvent Replication(DateTime at, string controller, string by, string right = ReplicatePasswords, string server = "DS") => Event(at, 4662, controller,
        ("SubjectUserName", by), ("SubjectDomainName", "LAB"), ("SubjectUserSid", "S-1-5-21-1-2-3-1104"), ("ObjectServer", server), ("Properties", $"%%7688 {right} {{19195a5b-6da0-11d0-afd3-00c04fd930c9}}"));

    private static ParsedEvent DirectoryChange(DateTime at, int id, string controller, string dn, string objectClass) => Event(at, id, controller,
        ("SubjectUserName", "admin.lab"), ("SubjectDomainName", "LAB"), ("ObjectDN", dn), ("ObjectClass", objectClass));

    private static ParsedEvent Member(DateTime at, int id, string station, string? name, string sid, string group, string groupSid) => Event(at, id, station,
        ("MemberName", name ?? "-"), ("MemberSid", sid), ("TargetUserName", group), ("TargetSid", groupSid), ("SubjectUserName", "admin.lab"), ("SubjectDomainName", "LAB"));

    private static ParsedEvent Stick(DateTime at, string station, string id, string className = "DiskDrive") => Event(at, 6416, station,
        ("SubjectUserName", station + "$"), ("DeviceId", id), ("DeviceDescription", "Mediu USB"), ("ClassName", className), ("ClassId", ""), ("CompatibleIds", ""));

    private static ParsedEvent Rights(DateTime at, string station, string account, string sid, string rights) => Event(at, 4672, station,
        ("SubjectUserSid", sid), ("SubjectUserName", account), ("SubjectDomainName", "LAB"), ("PrivilegeList", rights));

    private const string DomainAdmins = "S-1-5-21-1-2-3-512", LocalAdmins = "S-1-5-32-544";

    /// <summary>The log of a domain and of its stations: ordinary use, attacks and events nobody asks for, many of them in the same second, some without a time.</summary>
    private static List<ParsedEvent> Mixed(int seed, int count)
    {
        var random = new Random(seed);
        T Any<T>(params T[] of) => of[random.Next(of.Length)];
        string Controller() => Any("DC1.lab.local", "DC1.lab.local", "DC2.lab.local", "SRV-01", "necunoscută", "");
        string Station() => Any("LAB-PC", "SRV-01", "DC1.lab.local", "necunoscută");
        string Account() => Any("ana", "Ana", "ion", "maria", "backup", "LAB-PC$");
        string Service() => Any("svc_sql", "svc_web", "svc_copie", "svc_foi", "SVC_WEB", "svc_print", "krbtgt", "DC1$");
        string Sid() => "S-1-5-21-1-2-3-" + random.Next(1101, 1112);
        var at = T0;
        var events = new List<ParsedEvent>();
        while (events.Count < count)
        {
            at = at.AddMilliseconds(Any(0, 0, 500, 5_000, 60_000, random.Next(900_000)));
            switch (random.Next(24))
            {
                case 0 or 1 or 2: events.Add(Ticket(at, Controller(), Account(), Service())); break;
                case 3: events.Add(Ticket(at, Controller(), Account(), Service(), "0x17", Any("0x0", "0x0", "0x20"))); break;
                case 4:   // one account asks for many services in a short time
                    var (asks, controller) = (Account(), Controller());
                    for (int i = random.Next(2, 8); i > 0; i--) events.Add(Ticket(at = at.AddSeconds(random.Next(90)), controller, asks, "svc_" + i, "0x17"));
                    break;
                case 5 or 6: events.Add(LogonTicket(at, Controller(), Account(), Any("2", "2", "15", "0", "0"), Any("0x12", "0x17"))); break;
                case 7 or 8: events.Add(Replication(at, Controller(), Any("DC1$", "DC2$", "DC3$", "ana", "backup", "MSOL_0123456789ab"), Any(Replicate, ReplicatePasswords, "{19195a5b-6da0-11d0-afd3-00c04fd930c9}"), Any("DS", "DS", "Security Account Manager"))); break;
                case 9:
                    var computer = Any("WS07$", "DC1$", "DC2$");
                    events.Add(Event(at, 4742, Controller(), ("TargetUserName", computer), ("SubjectUserName", Any("admin.lab", computer)), ("SubjectDomainName", "LAB"), ("ServicePrincipalNames", Any("HOST/x HOST/x.lab", "HOST/x GC/x.lab.local/lab.local"))));
                    break;
                case 10:   // the settings of a new controller, taken out now and then
                    var dn = $"CN=NTDS Settings,CN={Any("WS07", "WS08", "DC1")},CN=Servers,CN=Lab,CN=Sites,CN=Configuration,DC=lab,DC=local";
                    var where = Controller();
                    events.Add(DirectoryChange(at, 5137, where, dn, "nTDSDSA"));
                    if (random.Next(2) == 0) events.Add(DirectoryChange(at.AddMinutes(random.Next(20)), 5141, where, dn, "nTDSDSA"));
                    break;
                case 11 or 12: events.Add(DirectoryChange(at, Any(5136, 5137, 5141), Controller(), "CN={0},CN=Policies,DC=lab,DC=local", Any("groupPolicyContainer", "user", "computer"))); break;
                case 13 or 14:
                    events.Add(Member(at, Any(4728, 4732, 4733, 4756), Station(), Any(null, null, "CN=ana,CN=Users,DC=lab"), Sid(), Any("Domain Admins", "Administrators", "Backup Operators"), Any(DomainAdmins, LocalAdmins, LocalAdmins, "S-1-5-32-551")));
                    break;
                case 15:
                    var station = Station();
                    events.Add(Event(at, Any(4720, 4720, 4726, 4722, 4738), station, ("TargetUserName", "cont" + random.Next(6)), ("TargetDomainName", Any(station, "LAB")), ("TargetSid", Sid()), ("SubjectUserName", "admin.lab"), ("SubjectDomainName", "LAB")));
                    break;
                case 16: events.Add(Event(at, Any(4724, 4739, 4740), Station(), ("TargetUserName", Account()), ("SubjectUserName", "admin.lab"))); break;
                case 17: events.Add(Event(at, 4719, Station(), ("SubjectUserSid", Any("S-1-5-18", "S-1-5-21-1-2-3-1104")), ("SubjectUserName", Any("LAB-PC$", "admin.lab")), ("SubjectDomainName", "LAB"), ("SubcategoryGuid", "{0cce922b-69ae-11d9-bed3-505054503030}"), ("AuditPolicyChanges", Any("%%8448", "%%8449")))); break;
                case 18: events.Add(new() { EventId = 1102, ProviderName = "Microsoft-Windows-Eventlog", MachineName = Station(), TimeCreated = at, XmlData = "<Event><UserData><LogFileCleared><SubjectUserName>admin.lab</SubjectUserName></LogFileCleared></UserData></Event>" }); break;
                case 19 or 20:
                    var id = Any(@"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1.0\AA000001&0", @"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1.0\6&1a2b3c&0", @"USB\VID_0951&PID_1666\AA000001", @"SCSI\Disk&Ven_Lab\1", @"HID\VID_1");
                    var recognised = Stick(at, Station(), id, id.StartsWith("HID", StringComparison.Ordinal) ? "Keyboard" : "DiskDrive");
                    if (random.Next(3) == 0) (recognised.EventId, recognised.ProviderName) = (400, Any("PowerShell", "Microsoft-Windows-Kernel-PnP"));
                    events.Add(recognised);
                    break;
                case 21: events.Add(Rights(at, Station(), Any("admin.lab", "SYSTEM", "LAB-PC$", "cont" + random.Next(6)), Any("S-1-5-18", Sid()), Any("SeDebugPrivilege SeBackupPrivilege", "SeTcbPrivilege", "SeChangeNotifyPrivilege"))); break;
                case 22: events.Add(Event(at, 4624, Station(), ("TargetUserSid", Sid()), ("TargetUserName", "cont" + random.Next(6)), ("LogonType", "3"))); break;
                default: events.Add(Event(at, 4688, Station(), ("SubjectUserSid", Sid()), ("SubjectUserName", Account()), ("NewProcessName", "C:\\Windows\\System32\\notepad.exe"))); break;
            }
            if (random.Next(25) == 0) events[^1].TimeCreated = default;
            if (random.Next(25) == 0) events[^1].ProviderName = Any("-", "Alt program", "");
        }
        return events.OrderBy(e => e.TimeCreated).ToList();   // stable, like the database
    }

    private static List<string> Told<T>(IEnumerable<T> rows) => rows.Select(r => string.Join(" | ", typeof(T).GetProperties().Where(p => p.GetIndexParameters().Length == 0).Select(p => p.Name + "=" + p.GetValue(r)))).ToList();

    // ───────────── the same rows and counters from the events that matter ─────────────

    [Fact]
    public void The_events_that_matter_give_the_rows_and_the_counters_of_the_whole_log()
    {
        var titles = new HashSet<string>();
        int all = 0, held = 0;
        for (int seed = 1; seed <= 150; seed++)
        {
            var log = Mixed(seed, 20 + seed * 4);
            var (domain, station) = (new KerberosAdAttackEngine(), new StandaloneSamAuditEngine());
            var ofDomain = KerberosAdAttackEngine.Relevant(log);
            Assert.Equal(Told(domain.Analyze(log)), Told(domain.Analyze(ofDomain)));
            var (whole, reduced) = (domain.GetSummary(log), domain.GetSummary(ofDomain));
            Assert.Equal((log.Count, ofDomain.Count), (whole.TotalAdEventsAnalyzed, reduced.TotalAdEventsAnalyzed));
            reduced.TotalAdEventsAnalyzed = whole.TotalAdEventsAnalyzed;
            Assert.Equal(Told([whole]), Told([reduced]));
            var ofStation = StandaloneSamAuditEngine.Relevant(log);
            Assert.Equal(Told(station.Analyze(log)), Told(station.Analyze(ofStation)));
            Assert.Equal(Told([station.GetSummary(log)]), Told([station.GetSummary(ofStation)]));
            // whether a figure may be printed is decided the same
            Assert.Equal(log.Any(AdReportScope.IsDeviceEvent), ofStation.Any(AdReportScope.IsDeviceEvent));
            // the same as the pages read them: the newest first, and only the kinds that are asked from the database
            var newest = Enumerable.Reverse(log).ToList();
            Assert.Equal(Told(domain.Analyze(newest)), Told(domain.Analyze(KerberosAdAttackEngine.Relevant(log.Where(e => KerberosAdAttackEngine.EventIds.Contains(e.EventId))).NewestFirst())));
            Assert.Equal(Told(station.Analyze(newest)).Select(r => r.ToUpperInvariant()), Told(station.Analyze(StandaloneSamAuditEngine.Relevant(log.Where(e => StandaloneSamAuditEngine.EventIds.Contains(e.EventId)),
                log.Where(e => StandaloneSamAuditEngine.NamingEventIds.Contains(e.EventId))).NewestFirst())).Select(r => r.ToUpperInvariant()));
            Assert.Equal(("", ""), (ofDomain.Cut, ofStation.Cut));
            foreach (var row in domain.Analyze(log)) titles.Add(row.AttackType);
            foreach (var row in station.Analyze(log)) titles.Add(row.FindingType);
            (all, held) = (all + 2 * log.Count, held + ofDomain.Count + ofStation.Count);
        }
        Assert.Equal(17, titles.Count);      // seven kinds of signs against the domain and ten of the station: each was among the random logs
        Assert.True(held < all * 6 / 10, $"{held} din {all}");
    }

    [Fact]
    public void A_controller_known_only_by_an_ordinary_ticket_replicates_and_a_person_is_an_alert()
    {
        ParsedEvent[] log = [.. Enumerable.Range(0, 300).Select(i => Ticket(T0.AddSeconds(i), i % 2 == 0 ? "DC1.lab.local" : "DC2.lab.local", "cont" + i, "HOST-" + i)),
            Replication(T0.AddMinutes(10), "DC1.lab.local", "DC2$"), Replication(T0.AddMinutes(11), "DC1.lab.local", "DC2$"), Replication(T0.AddMinutes(12), "DC1.lab.local", "ana")];
        var matter = KerberosAdAttackEngine.Relevant(log);
        Assert.Equal(3, matter.Count);       // one ticket for each controller and what the person did
        var row = Assert.Single(new KerberosAdAttackEngine().Analyze(matter));
        Assert.Equal(("High", @"LAB\ana"), (row.Severity, row.TargetAccount));
        Assert.Equal(1, new KerberosAdAttackEngine().GetSummary(matter).KerberosAttacksDetected);
    }

    /// <summary>A flood of one kind does not push out the few events of another, and what was left out is said.</summary>
    [Fact]
    public void Over_the_limit_the_oldest_of_the_most_numerous_kind_are_left_out()
    {
        IEnumerable<ParsedEvent> Log(int tickets)
        {
            yield return Replication(T0, "DC1.lab.local", "ana");
            for (int i = 0; i < tickets; i++) yield return Ticket(T0.AddSeconds(1 + i), "DC1.lab.local", "cont" + i, "svc_" + i, "0x17");
        }
        var few = KerberosAdAttackEngine.Relevant(Log(100), limit: 50);
        Assert.Equal(50, few.Count);      // the name of the controller, what the person did and 48 tickets
        Assert.Equal("svc_52|svc_99", string.Join("|", new[] { few[2], few[^1] }.Select(e => EventFacts.Ticket(e)!.Service)));
        Assert.Equal("Evenimentele 4769 care contează sunt prea multe pentru memorie: s-au folosit numai cele mai noi 48 din 100.", few.Cut);
        Assert.Equal(few.Cut, few.NewestFirst().Cut);
        Assert.Contains(new KerberosAdAttackEngine().Analyze(few), f => f.MitreTechniqueId == "T1003.006" && f.TargetAccount == @"LAB\ana");
        Assert.Equal("", KerberosAdAttackEngine.Relevant(Log(48), limit: 50).Cut);

        // a ticket is held without its message, which repeats the fields; the caller's event is left as it is
        var said = Ticket(T0, "DC1.lab.local", "ana", "svc_1", "0x17");
        said.Message = "A Kerberos service ticket was requested.";
        Assert.Null(KerberosAdAttackEngine.Relevant([Ticket(T0, "DC1.lab.local", "x", "y$"), said])[1].Message);
        Assert.Equal("A Kerberos service ticket was requested.", said.Message);

        // the replication of computers, which is ordinary, does not push out that of a person
        IEnumerable<ParsedEvent> replicated = [Replication(T0, "DC1.lab.local", "ana"), .. Enumerable.Range(1, 60).Select(i => Replication(T0.AddSeconds(i), "DC1.lab.local", "DC9$"))];
        var some = KerberosAdAttackEngine.Relevant(replicated, limit: 20);
        Assert.Equal("Evenimentele 4662 care contează sunt prea multe pentru memorie: s-au folosit numai cele mai noi 19 din 61.", some.Cut);
        Assert.Contains(new KerberosAdAttackEngine().Analyze(some), f => f.TargetAccount == @"LAB\ana");

        // nor do the names of computers: the first event of a controller names it, and here it is the attack itself (R22A)
        IEnumerable<ParsedEvent> names = [Replication(T0, "DC1.lab.local", "ana"), .. Enumerable.Range(1, 60).Select(i => Ticket(T0.AddSeconds(i), $"PC-{i}.lab.local", "cont", "HOST$"))];
        var named = KerberosAdAttackEngine.Relevant(names, limit: 20);
        Assert.Equal("Evenimentele vin de la prea multe calculatoare: ca posibile controlere de domeniu s-au folosit numai cele mai noi 19 din 61.", named.Cut);
        Assert.Equal(@"LAB\ana", Assert.Single(new KerberosAdAttackEngine().Analyze(named)).TargetAccount);

        // the same for the station: the logons of an administrator and one old USB stick
        IEnumerable<ParsedEvent> station = [Stick(T0, "LAB-PC", @"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1.0\AA000001&0"), .. Enumerable.Range(1, 60).Select(i => Rights(T0.AddSeconds(i), "LAB-PC", "admin.lab", "S-1-5-21-1-2-3-1104", "SeDebugPrivilege"))];
        var held = StandaloneSamAuditEngine.Relevant(station, limit: 20);
        Assert.Equal((1, 19), (new StandaloneSamAuditEngine().GetSummary(held).UsbStorageEventsCount, new StandaloneSamAuditEngine().GetSummary(held).HighPrivilegeAssignmentsCount));
        Assert.StartsWith("Evenimentele 4672 ", held.Cut);
    }

    // ───────────── the application, without its window ─────────────

    private static void Set(MainViewModel vm, string field, object? value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(vm, value);
    private static object? Call(MainViewModel vm, string method, params object?[] arguments) => (typeof(MainViewModel).GetMethod(method, Hidden) ?? throw new MissingMethodException(method)).Invoke(vm, arguments);

    private MainViewModel Start(IDatabaseService db)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        foreach (var field in typeof(MainViewModel).GetFields(Hidden))
        {
            var type = field.FieldType;
            if (type == typeof(string)) field.SetValue(vm, "");
            else if (type.IsClass && type.GetConstructor(Type.EmptyTypes) is not null && field.GetValue(vm) is null
                && (type.Name.StartsWith("ObservableCollection`", StringComparison.Ordinal) || type.Name.StartsWith("RangeObservableCollection`", StringComparison.Ordinal) || type.Name.EndsWith("Engine", StringComparison.Ordinal)))
                field.SetValue(vm, Activator.CreateInstance(type));
        }
        Directory.CreateDirectory(_dir);
        Set(vm, "<Investigation>k__BackingField", new InvestigationViewModel());
        Set(vm, "_databaseService", db);
        Set(vm, "_analysisEngine", new AnalysisEngine());
        Set(vm, "_provenanceLedger", new ProvenanceLedgerService(Path.Combine(_dir, "registru.ndjson")));
        Set(vm, "_workspaceGate", new SemaphoreSlim(1, 1));
        Set(vm, "_toWindow", (Action<Action>)_window.Add);
        Set(vm, "_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        return vm;
    }

    private DatabaseService Database(params IEnumerable<ParsedEvent>[] events)
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        foreach (var part in events) db.SaveEvents(part);
        return db;
    }

    private void Analyse(MainViewModel vm)
    {
        var run = (Task)Call(vm, "RunAnalysisAsync", true, false)!;
        var clock = Stopwatch.StartNew();
        while (!run.IsCompleted)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(300), "the analysis never ended");
            if (_window.TryTake(out var action, 100)) action();
        }
        run.GetAwaiter().GetResult();
    }

    private string[] SessionLines(MainViewModel vm)
    {
        ((IDisposable)Call(vm, "HoldDataForExport")!).Dispose();
        return [.. (IReadOnlyList<string>)Call(vm, "SessionScope")!];
    }

    private AdReportScope? Scope(MainViewModel vm)
    {
        var asked = (Task<AdReportScope?>)Call(vm, "AdScope")!;
        var clock = Stopwatch.StartNew();
        while (!asked.IsCompleted)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(300), "the scope never came");
            if (_window.TryTake(out var action, 100)) action();
        }
        return asked.Result;
    }

    /// <summary>What happened on the domain and on a station, before any of the ordinary events.</summary>
    private static readonly ParsedEvent[] Old =
    [
        Ticket(T0, "DC1.lab.local", "ion", "FILE-01$"),
        .. Enumerable.Range(1, 5).Select(i => Ticket(T0.AddSeconds(i), "DC1.lab.local", "ana", "svc_" + i, "0x17")),
        Replication(T0.AddMinutes(1), "DC1.lab.local", "DC1$"), Replication(T0.AddMinutes(2), "DC1.lab.local", "ion"),
        Member(T0.AddMinutes(3), 4728, "DC1.lab.local", "CN=ion,CN=Users,DC=lab", "S-1-5-21-1-2-3-1105", "Domain Admins", DomainAdmins),
        Member(T0.AddMinutes(4), 4732, "LAB-PC", null, "S-1-5-21-1-2-3-1106", "Administrators", LocalAdmins),
        Event(T0.AddMinutes(5), 4624, "LAB-PC", ("TargetUserSid", "S-1-5-21-1-2-3-1106"), ("TargetUserName", "maria"), ("LogonType", "2")),
        Stick(T0.AddMinutes(6), "LAB-PC", @"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1.0\AA000001&0"),
    ];

    /// <summary>What no rule asks for; without XML, so that a test of 50.000 rows is short.</summary>
    private static IEnumerable<ParsedEvent> Ordinary(int count) => Enumerable.Range(0, count)
        .Select(i => new ParsedEvent { EventId = 7036, ProviderName = "Service Control Manager", MachineName = "LAB-PC", TimeCreated = T0.AddDays(1).AddSeconds(i), Message = "x", Level = "Information" });

    [Fact]
    public void An_attack_older_than_the_newest_50_000_events_is_on_its_page_and_in_the_files_and_the_words_say_what_was_read()
    {
        var db = Database(Old, Ordinary(50_000));
        var vm = Start(db);
        Set(vm, "_securityLogRead", false);
        Analyse(vm);

        Assert.Equal(["Kerberoasting", "DCSync"], vm.KerberosFindings.Where(f => f.Severity == "High").Select(f => f.MitreTechniqueId == "T1558.003" ? "Kerberoasting" : f.MitreTechniqueId == "T1003.006" ? "DCSync" : f.AttackType));
        Assert.Equal((2, 1, 1, 1), (vm.AdKerberosAttacksCount, vm.AdPrivilegedGroupChangesCount, vm.SamAdminGroupModificationsCount, vm.SamUsbStorageEventsCount));
        Assert.Equal("maria", Assert.Single(vm.LocalAccountFindings).TargetAccountOrResource);       // the event of the group has only the SID
        Assert.Single(vm.StorageMediaFindings);
        Assert.Equal(("50.000", "1", "2", "—"), (vm.SamEventsTile, vm.SamUsbTile, vm.AdKerberosTile, vm.AdLogonsTile));      // the logons are of the newest events, and none of those is of the security log

        Assert.Equal("Cele mai noi din 50.012", vm.AnalysedEventsNote);
        Assert.Equal("Indiciile Kerberos / AD, conturile, grupurile de administratori și politicile sunt căutate în toate cele 50.012 evenimente încărcate. "
            + "Conectările, atributele, fișierele, modificările DNS și potrivirile YARA, numai în cele mai noi 50.000 din 50.012 evenimente.", vm.AdAnalysisScopeText);
        Assert.Equal("Conturile, administratorii, politica de audit, drepturile și mediile de stocare sunt căutate în toate cele 50.012 evenimente încărcate. "
            + "Sesiunile, programele din Windows folosite suspect și potrivirile YARA, numai în cele mai noi 50.000 din 50.012 evenimente.", vm.StationAnalysisScopeText);
        Assert.Equal(("cele mai noi 50.000 din 50.012 evenimente", "toate cele 50.012 evenimente încărcate"), (vm.NewestEventsPlace, vm.AdSignsPlace));
        Assert.Contains(vm.ComplianceResults, r => r.EvidenceSummary.Contains("Indicii de atac asupra Kerberos sau Active Directory: 2."));
        Assert.DoesNotContain(vm.ComplianceResults, r => r.EvidenceSummary.Contains("neevaluat"));

        Assert.Contains(SessionLines(vm), l => l.StartsWith("2 semne de atac asupra parolelor de domeniu (Kerberos), cu severitate ridicată."));
        var scope = Scope(vm)!;
        Assert.Equal((true, true, true), (scope.SecurityLoaded, scope.KerberosLoaded, scope.DevicesLoaded));
        Assert.Equal("Evenimente citite pentru acest raport: 50.000 din 50.012 din baza de lucru. A fost atinsă limita de 50.000 (cele mai noi); conturile, grupurile, politicile, drepturile, indiciile Kerberos/AD "
            + "și mediile de stocare au fost căutate în toate cele 50.012.", scope.Lines()[0]);
        Assert.Equal("Conectările de verificat și accesul la fișiere au fost căutate numai în cele mai noi 50.000: ce este mai vechi nu apare aici. Parolele greșite urmate de o intrare reușită se caută în toate "
            + "evenimentele; alertele despre ele sunt pe pagina „Amenințări și detecții”.", scope.Lines()[1]);
        var summary = new AdAuditSummary { TotalAdEventsAnalyzed = vm.AdEventsAnalyzedCount, KerberosAttacksDetected = vm.AdKerberosAttacksCount };
        var csv = new AdAuditReportService().GenerateCsvReport(summary, vm.KerberosFindings, [], new StandaloneSamSummary { UsbStorageEventsCount = vm.SamUsbStorageEventsCount }, [], scope);
        Assert.Contains("Conturi Create,0", csv);                    // the security log was looked at, though none of its events is among the newest
        Assert.DoesNotContain(AdReportScope.NoKerberos, csv);
        Assert.Contains("Neevaluat: conectările se caută numai în cele mai noi 50.000 de evenimente, iar acestea nu sunt din jurnalul de securitate.", csv);

        // events that came after the analysis: the findings are not theirs
        db.SaveEvents(Ordinary(1));
        Assert.Null(Scope(vm));
        Assert.Equal("Datele din baza de lucru nu mai sunt cele analizate. Rulați din nou analiza, apoi exportați; nu s-a creat niciun fișier.", vm.StatusMessage);
    }

    [Fact]
    public void With_50_000_events_nothing_changes()
    {
        var vm = Start(Database(Old, Ordinary(50_000 - Old.Length)));
        Analyse(vm);
        Assert.Equal((2, 1, 1, 1), (vm.AdKerberosAttacksCount, vm.AdPrivilegedGroupChangesCount, vm.SamAdminGroupModificationsCount, vm.SamUsbStorageEventsCount));
        Assert.Equal(("Analizate 50.000 de evenimente.", "Analizate 50.000 de evenimente."), (vm.AdAnalysisScopeText, vm.StationAnalysisScopeText));
        Assert.Equal((MainViewModel.AllLoaded, MainViewModel.LoadedLogs, MainViewModel.LoadedLogs), (vm.AnalysedEventsNote, vm.NewestEventsPlace, vm.AdSignsPlace));
        Assert.Equal("maria", Assert.Single(vm.LocalAccountFindings).TargetAccountOrResource);
        var scope = Scope(vm)!;
        Assert.Null(scope.Signs);
        Assert.Equal("Evenimente citite pentru acest raport: 50.000 din 50.000 din baza de lucru (limita: 50.000).", scope.Lines()[0]);
    }

    /// <summary>A case without .evtx files is shown by the rows of its timeline: they are not whole events, however many there are.</summary>
    [Fact]
    public void The_rows_of_a_case_timeline_are_not_looked_at_when_there_are_more_than_50_000()
    {
        ParsedEvent Row(ParsedEvent e) { e.XmlData = AdvancedCaseData.CaseTimelineMarker; return e; }
        var vm = Start(Database(Enumerable.Range(0, 7).Select(i => Row(Event(T0.AddSeconds(i), 4739, "DC1.lab.local"))), Ordinary(50_000).Select(Row)));
        Set(vm, "_workspaceCaseId", "CAZ-1");
        Analyse(vm);
        Assert.Equal((0, 0, false), (vm.AdGpoPolicyChangesCount, vm.AdEventsAnalyzedCount, vm.SecurityLogRead));
        Assert.StartsWith("Cazul deschis nu are evenimente citite din fișiere de jurnal Windows (.evtx)", vm.AdAnalysisScopeText);
        Assert.Null(Scope(vm));
        Assert.Equal(MainViewModel.NoEvtxForAdReport, vm.StatusMessage);
    }

    /// <summary>The rows are replaced while the whole session is read (an import, a case, „Golește”): nothing of the old ones is shown as that of the new ones, and no file is made of them.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rows_replaced_while_they_are_read_give_no_half_result(bool byThisApplication)
    {
        var db = Database(Old, Ordinary(50_000));
        var vm = Start(db);
        Analyse(vm);
        Assert.Equal(2, vm.AdKerberosAttacksCount);
        var failing = DispatchProxy.Create<IDatabaseService, FailsWhileReading>();
        ((FailsWhileReading)(object)failing).Of(db, () => { if (byThisApplication) Set(vm, "_dataSet", 1); });
        Set(vm, "_databaseService", failing);
        Analyse(vm);
        if (byThisApplication)      // the import that replaced them has its own analysis at its end
        {
            Assert.Equal((MainViewModel.NotYetAnalysed, MainViewModel.NotYetAnalysed), (vm.AdAnalysisScopeText, vm.StationAnalysisScopeText));
            Assert.DoesNotContain("Analiza nu a putut", vm.StatusMessage);
            return;
        }
        Assert.StartsWith("Analiza nu a putut fi făcută: ", vm.StatusMessage);
        Assert.StartsWith("Analiza nu a putut fi făcută: ", vm.AdAnalysisScopeText);
        Assert.EndsWith("Cifrele și tabelele de mai jos sunt cele de dinainte.", vm.StationAnalysisScopeText);
        Set(vm, "_databaseService", db);
        Assert.Contains(MainViewModel.NoKerberosAnalysis, SessionLines(vm));
        Assert.Null(Scope(vm));
    }

    /// <summary>R22A: the error was thrown away, so the files of the new data were made with the findings of the data before.</summary>
    [Fact]
    public void An_analysis_for_which_the_memory_was_not_enough_is_said_and_leaves_no_findings_of_before_for_the_files()
    {
        var db = Database(Old, Ordinary(50_000));
        var vm = Start(db);
        Analyse(vm);
        Assert.Contains(SessionLines(vm), l => l.Contains("semne de atac asupra parolelor de domeniu"));
        var failing = DispatchProxy.Create<IDatabaseService, FailsWhileReading>();
        ((FailsWhileReading)(object)failing).Of(db, () => throw new OutOfMemoryException());
        Set(vm, "_databaseService", failing);
        Analyse(vm);
        Assert.Equal("Analiza nu a putut fi făcută: " + LogAnalyzer.Dfir.Language.ErrorText.Of(new OutOfMemoryException()), vm.StatusMessage);
        Set(vm, "_databaseService", db);
        Assert.Contains(MainViewModel.NoKerberosAnalysis, SessionLines(vm));
        Assert.Null(Scope(vm));
    }

    /// <summary>T19: the PDF of the domain said „0” of the logons, in green, though they had been looked for only among the newest events. R22A: a session with only events of files is of the security log.</summary>
    [Fact]
    public void A_figure_of_the_newest_events_says_so_in_the_reports()
    {
        ParsedEvent[] files = [.. Enumerable.Range(0, 3).Select(i => new ParsedEvent { EventId = 4663, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = T0.AddSeconds(i) })];
        var part = AdReportScope.From(files, 1_300) with { Signs = new(Security: false, Kerberos: false, Devices: false, Cut: "") };
        Assert.True(part.SecurityLoaded);
        Assert.Equal(("numai în cele mai noi 3", "Nicio conectare de semnalat în cele mai noi 3 din 1.300 de evenimente. Aceasta nu dovedește că nu a existat un atac."), (part.OnlyNewest, part.NoLogons));
        string Html(AdReportScope scope) => new AdAuditHtmlReportService().GenerateHtmlReport(new AdAuditSummary(), new StandaloneSamSummary(), [], [], [], [], isAirGapped: false, scope: scope);
        Assert.Contains("Conectări de verificat (numai în cele mai noi 3)</div>", Html(part));
        Assert.Contains(HtmlText.Encode(part.NoLogons), Html(part));
        Assert.Contains(part.NoLogons, new AdAuditReportService().GenerateCsvReport(new AdAuditSummary(), [], [], new StandaloneSamSummary(), [], part));

        var all = AdReportScope.From(files, files.Length);
        Assert.Equal(("", "Nicio conectare de semnalat în evenimentele analizate. Aceasta nu dovedește că nu a existat un atac."), (all.OnlyNewest, all.NoLogons));
        Assert.Contains("Conectări de verificat</div>", Html(all));
        Assert.DoesNotContain(all.Lines(), l => l.Contains("Conectările de verificat"));
    }

    /// <summary>R21: a file made while the analysis runs said that no security log was analysed, though one was loaded.</summary>
    [Theory]
    [InlineData("ExportPdfReport")]
    [InlineData("ExportStixJson")]
    [InlineData("ExportMispJson")]
    public void No_file_of_the_session_is_made_while_the_analysis_runs(string export)
    {
        var vm = Start(Database(Old));
        Set(vm, "_aiRunning", true);
        ((Task)Call(vm, export)!).GetAwaiter().GetResult();       // comes back before it asks where to save
        Assert.Equal("Analiza evenimentelor este în curs. Exportați după terminarea ei; nu s-a creat niciun fișier.", vm.StatusMessage);
        Assert.Null(Call(vm, "LoadingRefusal"));                  // and the data is let go
        Assert.Null(Scope(vm));                                   // the reports of the domain and of the station say the same
        Assert.StartsWith("Analiza evenimentelor este în curs.", vm.StatusMessage);
    }

    /// <summary>The alerts are those of the loaded files or, with a case on the pages, its findings: the sentence of the page is true for both.</summary>
    [Fact]
    public void The_risk_page_says_where_its_alerts_come_from_also_for_a_case()
    {
        var page = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "RiskAnalysisView.xaml"));
        Assert.Contains("Alertele sunt din toate evenimentele încărcate sau, când paginile arată un caz, sunt constatările lui; celelalte semne, din cel mult cele mai noi 50.000 de evenimente.", page);
    }

    public class FailsWhileReading : DispatchProxy
    {
        private IDatabaseService _db = null!;
        private Action _replaced = null!;
        public void Of(IDatabaseService db, Action replaced) => (_db, _replaced) = (db, replaced);

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            if (method!.Name == nameof(IDatabaseService.GetAllEvents)) return Cut((IEnumerable<ParsedEvent>)method.Invoke(_db, arguments)!);
            return method.Invoke(_db, arguments);
        }

        private IEnumerable<ParsedEvent> Cut(IEnumerable<ParsedEvent> events)
        {
            foreach (var e in events.Take(1)) yield return e;
            _replaced();
            throw new IOException("datele din baza de lucru au fost înlocuite în timp ce erau citite");
        }
    }
}
