using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Parsers;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>One invented Windows event.</summary>
internal sealed record DemoEvent(string Channel, int Id, string Provider, long Record, DateTime TimeUtc, int Level, Dictionary<string, string> Fields);

/// <summary>
/// The event logs of the story. A real .evtx needs the Windows API to be written and read, so the demonstration case takes the events from a
/// JSON file that says it is synthetic, through a parser that only the demonstration uses. The rows look like the ones EvtxParser produces.
/// </summary>
internal static class DemoEvents
{
    public const string SourceType = "demo_synthetic_events";
    public const string Auditing = "Microsoft-Windows-Security-Auditing";

    public static IReadOnlyDictionary<string, byte[]> Files() => new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["jurnal-Security-DATE-SINTETICE.json"] = Json(Security()),
        ["jurnal-System-DATE-SINTETICE.json"] = Json(SystemLog()),
    };

    private static byte[] Json(IEnumerable<DemoEvent> events) =>
        new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(events.ToList()));

    private static Dictionary<string, string> F(params (string K, string V)[] f) => f.ToDictionary(x => x.K, x => x.V);

    /// <summary>The number Windows gives to a logon: another one each day, because the station is started again.</summary>
    private static string LogonId(DateTime t) => t < S.Logon2 ? "0x5a1c0" : t < S.Logon3 ? "0x6c4e8" : "0x7b2d0";
    private static (string, string)[] Subject(DateTime t) => [("SubjectUserName", S.User), ("SubjectDomainName", S.Station), ("SubjectUserSid", S.Sid), ("SubjectLogonId", LogonId(t))];

    private static IEnumerable<DemoEvent> Security()
    {
        long record = 1000;
        DemoEvent E(int id, DateTime t, Dictionary<string, string> f) => new("Security", id, Auditing, ++record, t, 0, f);   // 0, as Windows writes its audit records
        DemoEvent Logon(DateTime t) => E(4624, t, F(("TargetUserName", S.User), ("TargetDomainName", S.Station), ("TargetUserSid", S.Sid), ("TargetLogonId", LogonId(t)), ("LogonType", "2"), ("IpAddress", "-"), ("WorkstationName", S.Station)));
        // the number a program got is the number its child names as parent; Explorer gets a new one at the logon of each day
        DemoEvent Start(DateTime t, string path, string id, string parent, string parentId) => E(4688, t, F([.. Subject(t), ("NewProcessName", path), ("ParentProcessName", parent), ("CommandLine", "\"" + path + "\""), ("NewProcessId", id), ("ProcessId", parentId)]));
        const string explorer = @"C:\Windows\explorer.exe", word = @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", explorerDay1 = "0x1164", explorerDay2 = "0x13d8";
        yield return Logon(S.Logon1);
        yield return Start(S.OfficeWork, word, "0x1e2c", explorer, explorerDay1);
        yield return Start(S.Printing, @"C:\Windows\splwow64.exe", "0x2a04", word, "0x1e2c");
        yield return E(4625, S.Logon2.AddMinutes(-1), F(("TargetUserName", S.User), ("TargetDomainName", S.Station), ("LogonType", "2"), ("Status", "0xc000006d"), ("SubStatus", "0xc000006a"), ("IpAddress", "-"), ("WorkstationName", S.Station)));
        yield return Logon(S.Logon2);
        yield return E(6416, S.UnknownArrival, F([.. Subject(S.UnknownArrival), ("DeviceId", $@"USBSTOR\Disk&Ven_Demo&Prod_Stick_Necunoscut&Rev_1.00\{S.UnknownStick}&0"), ("DeviceDescription", "Disk drive"), ("ClassName", "DiskDrive")]));
        yield return Start(S.DocumentOpened, S.Document, "0x1c58", explorer, explorerDay2);
        yield return Start(S.ProgramStarted, S.Program, "0x2110", S.Document, "0x1c58");
        yield return E(4698, S.TaskCreated, F([.. Subject(S.TaskCreated), ("TaskName", "\\" + S.TaskName), ("TaskContent", $"<Task><Actions><Exec><Command>{S.Program}</Command></Exec></Actions></Task>")]));
        yield return Start(S.RemoteSession, S.Profile + @"\Desktop\AnyDesk.exe", "0x26e4", explorer, explorerDay2);
        // day 3: the numbering jumps — records are missing (selective deletion or a damaged log). A "log cleared" event is deliberately not
        // here: a cleared log cannot still hold the older records above, and the verification module rightly calls such a story contradictory.
        record = 1990;
        yield return Logon(S.Logon3);
    }

    private static IEnumerable<DemoEvent> SystemLog()
    {
        long record = 500;
        DemoEvent E(int id, string provider, DateTime t, Dictionary<string, string> f) => new("System", id, provider, ++record, t, 4, f);   // 4 = information
        yield return E(19, "Microsoft-Windows-WindowsUpdateClient", S.Update, F(("updateTitle", "Actualizare de securitate (KB0000001, demonstrație)")));
        yield return E(7045, "Service Control Manager", S.Update.AddMinutes(3), F(("ServiceName", "DemoPrintHelper"), ("ImagePath", @"C:\Program Files\DemoPrint\helper.exe"), ("StartType", "demand start"), ("AccountName", "LocalSystem")));
    }

    /// <summary>What a record of this id says, in the order a reader asks: what happened, to whom or by whom, which program, with what command line.</summary>
    internal static string Sentence(DemoEvent d)
    {
        string V(string name) => d.Fields.GetValueOrDefault(name) ?? "";
        string Account(string prefix) => V(prefix + "DomainName") + "\\" + V(prefix + "UserName");
        return d.Id switch
        {
            4624 => $"Autentificare reușită: contul {Account("Target")}, tip {V("LogonType")}, pe stația {V("WorkstationName")}",
            4625 => $"Autentificare eșuată: contul {Account("Target")}, tip {V("LogonType")}, cod {V("SubStatus")} (parolă greșită)",
            4688 => $"Program pornit de {Account("Subject")}: {V("NewProcessName")}; pornit din: {V("ParentProcessName")}; linia de comandă: {V("CommandLine")}",
            4698 => $"Activitate planificată creată de {Account("Subject")}: {V("TaskName")}",
            6416 => $"Dispozitiv extern recunoscut pentru {Account("Subject")}: {V("DeviceDescription")}, {V("DeviceId")}",
            7045 => $"Serviciu instalat: {V("ServiceName")}; fișier: {V("ImagePath")}; cont: {V("AccountName")}",
            19 => $"Actualizare instalată: {V("updateTitle")}",
            _ => throw new InvalidOperationException("Eveniment demonstrativ fără descriere: " + d.Id),
        };
    }

    /// <summary>The events of one synthetic file, shaped like the rows of the real event log parser.</summary>
    public static IEnumerable<TimelineEvent> Rows(IEnumerable<DemoEvent> events, string evidenceId) => events.Select(d =>
    {
        var path = d.Fields.GetValueOrDefault("NewProcessName") ?? d.Fields.GetValueOrDefault("ImagePath") ?? "";
        var user = d.Fields.GetValueOrDefault("TargetUserName") ?? d.Fields.GetValueOrDefault("SubjectUserName") ?? "";
        return new TimelineEvent
        {
            Time = Timestamp.FromUtc(d.TimeUtc, "", "event record"), Source = "EventLog:" + d.Channel, EvidenceId = evidenceId, EventId = d.Id.ToString(), Provider = d.Provider,
            Host = S.Station, User = user, Path = path, Process = path.Length > 0 ? path[(path.LastIndexOf('\\') + 1)..] : "",
            Summary = $"{d.Provider} {d.Id}: {Sentence(d)} (date sintetice)",
            TimeSemantics = "event recorded", TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High,
            Locator = $"EventRecordID={d.Record}", Fields = new Dictionary<string, string>(d.Fields, StringComparer.OrdinalIgnoreCase) { ["_xLevel"] = d.Level.ToString() },
        };
    });
}

internal sealed class DemoEventParser : EvidenceParserBase
{
    public override ParserDescriptor Descriptor { get; } = new()
    {
        ParserId = "DemoSyntheticEventParser", Version = "1.0", Artifact = "Evenimente inventate pentru demonstrație (date sintetice, nu jurnale Windows)",
        SourceTypes = [DemoEvents.SourceType], Fingerprints = ["json"], SupportedOs = "doar pachetul de demonstrație",
        FormatVersions = ["JSON al demonstrației"], Limitations = ["Date sintetice: nu provin de la nicio stație."],
        Status = ParserMaturity.Experimental, Validation = "DemoTests",
    };

    protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        foreach (var e in DemoEvents.Rows(JsonSerializer.Deserialize<List<DemoEvent>>(File.ReadAllBytes(fullPath)) ?? [], item.EvidenceId))
        {
            sink.Add(e);
            result.Records++;
        }
    }
}
