using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R19B-2: the masked report of a case that was opened again hid less than the one made right after the analysis, because the fields of the events are not kept with the case
/// and the masker learned most names from them alone. What the first hides, the second must hide too: every value the masker knows, of every kind, in the report for every reader and in the timeline.
/// </summary>
[Collection("PlainStory.CurrentPersonOf")]
public sealed class ReopenedMaskingTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_masked_again_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_dir);
    }

    private const string Operator = "operator.secret";

    /// <summary>The masked report for every reader and the masked timeline, as one text, and the masker that made them.</summary>
    private (string Text, PiiMasker Masker) Masked(InvestigationResult r)
    {
        var to = Directory.CreateDirectory(Path.Combine(_dir, "iesire-" + Guid.NewGuid().ToString("N"))).FullName;
        var masker = InvestigationMasking.MaskerFor(r, Operator);
        var all = new StringBuilder();
        foreach (var audience in Enum.GetValues<ReportAudience>())
        {
            InvestigationReportPdf.TextObserver.Value = t => all.AppendLine(t);
            InvestigationReportPdf.Write(r, Path.Combine(to, audience + ".pdf"), Operator, audience: audience, masker: masker);
            InvestigationReportPdf.TextObserver.Value = null;
        }
        var csv = Path.Combine(to, "cronologie.csv");
        TimelineCsv.Write(csv, r.Timeline.Select(masker.Mask).ToList());
        all.AppendLine(File.ReadAllText(csv));
        return (all.ToString(), masker);
    }

    /// <summary>The value stands in the text as a word of its own: „ion” is not read in „versiune”.</summary>
    private static bool Shows(string text, string value) =>
        Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(value) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private void HidesAsMuch(InvestigationResult fresh, InvestigationResult reopened)
    {
        var (first, masker) = Masked(fresh);
        var (second, _) = Masked(reopened);
        var hidden = masker.Entries.Where(e => !Shows(first, e.Original)).ToList();
        Assert.NotEmpty(hidden);
        var back = hidden.Where(e => Shows(second, e.Original)).Select(e => $"{e.Category}: „{e.Original}” ({e.Pseudonym})").ToList();
        foreach (var line in back) output.WriteLine(line);
        Assert.True(back.Count == 0, "ascunse în raportul făcut după analiză, citibile în cel al cazului redeschis: " + string.Join("; ", back));
    }

    private static InvestigationResult Reopened(InvestigationResult made)
    {
        var opened = CaseLoader.Open(made.Case.Root, recheck: false);
        Assert.True(opened.Case is not null, opened.RefusedReason);
        return opened.Case!.Result;
    }

    [Fact]
    public void The_reopened_demonstration_hides_everything_its_first_masked_report_hid()
    {
        var made = DemoPackage.Write(_dir);
        HidesAsMuch(made, Reopened(made));
    }

    // ---- a case with an identifier of every kind the masker knows ----

    private const string Station = "PC-REGISTRU7", RowsType = "RANDURI-DE-PROBA";

    /// <summary>What must be read in no masked output, however the case was opened.</summary>
    private static readonly (string Kind, string Secret)[] Planted =
    [
        ("stație", Station), ("număr AnyDesk", "512884301"), ("număr AnyDesk scris pe grupe", "512 884 301"), ("număr AnyDesk din comandă", "1604223917"), ("nume AnyDesk în loc de număr", "contabil@ad"), ("număr TeamViewer", "734561208"),
        ("număr RustDesk din comandă", "387114209"), ("adresă RustDesk", "192.0.2.61"), ("adresă TeamViewer", "203.0.113.9"), ("cont local al sesiunii", "mihalache"),
        ("cont care primește", "popescu.v"), ("cont care cere", "ionescu.d"), ("cont care șterge jurnalul", "tudorache"), ("cont nou", "georgescu"), ("domeniu", "MINISTERUL"), ("stația de unde se intră", "LAPTOP-CASA7"), ("stația unei autentificări eșuate", "STATIE-STRAINA4"), ("cont care nu a intrat", "vasilescu"),
        ("clientul sesiunii la distanță", "TABLETA-ACASA3"), ("serverul cerut", "NAS-SEDIU"), ("adresă", "203.0.113.77"), ("adresă IPv6", "2001:db8:85a3::7334"), ("SID", "1111111111-2222222222"), ("e-mail", "ana.pop@"),
        ("MAC", "aa:bb:cc:dd:ee:01"), ("serie de dispozitiv", "SN77AB1234"), ("serie de volum", "1A2B-3C4D"),
        ("stația unei scurtături", "PC-ARHIVA9"), ("profilul care a montat un volum", "dumitrache"), ("profilul care a tastat o comandă", "stoenescu"), ("discul unui volum", "SN55CD6677"), ("seria unui ecran", "DEMO 0001"), ("un disc scos din registru", "0019E06B4521A2C1"),
    ];

    /// <param name="Said">The sentence of a row of another source than the event logs, as its reader writes it; the channel is then the source.</param>
    private sealed record Row(string Channel, int Id, string Provider, int Minute, Dictionary<string, string> Fields, string Said = "");

    /// <summary>Rows with the shape that the reader of the Windows logs gives: the names are in the fields, the summary holds the first six of them.</summary>
    private sealed class RowsParser : EvidenceParserBase
    {
        public override ParserDescriptor Descriptor { get; } = new()
        {
            ParserId = "RowsOfTheTest", Version = "1.0", Artifact = "rânduri de probă", SourceTypes = [RowsType], Fingerprints = ["json"], SupportedOs = "test", FormatVersions = ["1"], Limitations = [],
            Status = ParserMaturity.Experimental, Validation = "ReopenedMaskingTests",
        };

        protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
        {
            int record = 100;
            foreach (var row in JsonSerializer.Deserialize<List<Row>>(File.ReadAllBytes(fullPath))!)
            {
                var summary = row.Said.Length > 0 ? row.Said : $"{row.Provider} {row.Id}: " + string.Join("; ", row.Fields.Take(6).Select(f => f.Key + "=" + f.Value));
                sink.Add(new TimelineEvent
                {
                    Time = Timestamp.FromUtc(new DateTime(2026, 11, 11, 8, 0, 0, DateTimeKind.Utc).AddMinutes(row.Minute), "", "test"), Source = row.Said.Length > 0 ? row.Channel : "EventLog:" + row.Channel, EvidenceId = item.EvidenceId, EventId = row.Id.ToString(),
                    Provider = row.Provider, Host = Station, User = row.Fields.GetValueOrDefault("TargetUserName") ?? row.Fields.GetValueOrDefault("SubjectUserName") ?? "", Summary = summary.Length > 300 ? summary[..300] : summary,
                    TimeSemantics = "event recorded", TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High, Locator = "EventRecordID=" + record++,
                    Fields = new Dictionary<string, string>(row.Fields, StringComparer.OrdinalIgnoreCase),
                });
                result.Records++;
            }
        }
    }

    private static Dictionary<string, string> F(params (string Key, string Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    private const string Audit = "Microsoft-Windows-Security-Auditing", Sid = "S-1-5-21-1111111111-2222222222-3333333333-";

    private static List<Row> Rows() =>
    [
        new("Security", 4624, Audit, 1, F(("TargetUserName", "popescu.v"), ("TargetDomainName", "MINISTERUL"), ("LogonType", "10"), ("WorkstationName", "LAPTOP-CASA7"), ("IpAddress", "203.0.113.77"), ("TargetUserSid", Sid + "1107"), ("TargetLogonId", "0x3e901"))),
        new("Security", 4625, Audit, 2, F(("TargetUserName", "vasilescu.m"), ("TargetDomainName", "MINISTERUL"), ("LogonType", "3"), ("WorkstationName", "STATIE-STRAINA4"), ("IpAddress", "-"), ("TargetUserSid", "S-1-0-0"))),
        new("Security", 4648, Audit, 2, F(("SubjectUserName", "ionescu.d"), ("SubjectDomainName", "MINISTERUL"), ("TargetUserName", "popescu.v"), ("TargetServerName", "NAS-SEDIU"), ("IpAddress", "2001:db8:85a3::7334"), ("ProcessName", @"C:\Windows\System32\mstsc.exe"))),
        new("Security", 4778, Audit, 3, F(("AccountName", "popescu.v"), ("AccountDomain", "MINISTERUL"), ("LogonID", "0x3e901"), ("SessionName", "RDP-Tcp#3"), ("ClientName", "TABLETA-ACASA3"), ("ClientAddress", "203.0.113.77"))),
        new("Security", 4720, Audit, 4, F(("TargetUserName", "georgescu"), ("TargetDomainName", Station), ("TargetSid", Sid + "1201"), ("SubjectUserName", "ionescu.d"), ("SubjectDomainName", "MINISTERUL"), ("SubjectLogonId", "0x3e901"))),
        new("Security", 4732, Audit, 5, F(("MemberSid", Sid + "1201"), ("TargetUserName", "Administrators"), ("TargetDomainName", "Builtin"), ("TargetSid", "S-1-5-32-544"), ("SubjectUserName", "ionescu.d"), ("SubjectDomainName", "MINISTERUL"))),
        new("Security", 6416, Audit, 6, F(("SubjectUserName", "ionescu.d"), ("DeviceId", @"USBSTOR\Disk&Ven_Marca&Prod_Stick&Rev_1.00\SN77AB1234&0"), ("DeviceDescription", "Stick"), ("VolumeSerial", "1A2B-3C4D"), ("HardwareAddress", "aa:bb:cc:dd:ee:01"), ("Contact", "ana.pop@unitate.example"))),
        new("Security", 4688, Audit, 7, F(("SubjectUserName", "ionescu.d"), ("NewProcessName", @"C:\Program Files (x86)\AnyDesk\AnyDesk.exe"), ("CommandLine", @"""C:\Program Files (x86)\AnyDesk\AnyDesk.exe"" 1604223917 --with-password"))),
        new("Security", 4688, Audit, 8, F(("SubjectUserName", "ionescu.d"), ("NewProcessName", @"C:\Program Files\RustDesk\rustdesk.exe"), ("CommandLine", @"rustdesk.exe --connect 387114209"))),
        new("Security", 4688, Audit, 9, F(("SubjectUserName", "ionescu.d"), ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", "cmd /c echo partener 512 884 301"))),
        new("Security", 1102, "Microsoft-Windows-Eventlog", 60, F(("SubjectUserSid", Sid + "1133"), ("SubjectUserName", "tudorache"), ("SubjectDomainName", "MINISTERUL"), ("SubjectLogonId", "0x3e944"))),
        new("LNK", 0, "", 11, F(("MachineId", "PC-ARHIVA9"), ("VolumeSerial", "1A2B-3C4D")), @"Shortcut către D:\situatii\tabel.xlsx; creat pe PC-ARHIVA9"),
        new("MountPoints2", 0, "", 12, F(("Account", "dumitrache"), ("VolumeGuid", "{0A1B2C3D-0000-4000-8000-000000000002}")), "Profilul „dumitrache” a montat volumul {0A1B2C3D-0000-4000-8000-000000000002} (MountPoints2)"),
        new("RunMRU", 0, "", 13, F(("Account", "stoenescu"), ("Command", "cmd")), "Comandă tastată sau lipită în fereastra Run (Win+R) de profilul „stoenescu” (poziția 1): cmd"),
        new("MountedVolume", 0, "", 14, F(("VolumeGuid", "{0A1B2C3D-0000-4000-8000-000000000003}"), ("Serial", "SN55CD6677")), "Volumul {0A1B2C3D-0000-4000-8000-000000000003} pe disc SN55CD6677 (MountedDevices)"),
        new("Ecrane", 0, "", 16, F(("MonitorId", "DEL41A4"), ("Serial", "DEMO 0001")), "Ecranul „DELL U2419H” (producător DEL, cod de produs 41A4, seria „DEMO 0001”, fabricat în 2019), notat de Windows: ultima conectare 2026-11-20 08:25 UTC."),
        new("USB", 0, "", 15, F(("Vendor", "Marca"), ("Serial", "0019E06B4521A2C1")), "USB Marca Stick (0019E06B4521A2C1): cunoscut doar din MountedDevices; cheia din Enum\\USBSTOR nu mai există"),
    ];

    private InvestigationResult EveryKind()
    {
        var from = Directory.CreateDirectory(Path.Combine(_dir, "probe")).FullName;
        string Text(string name, string text) { var p = Path.Combine(from, name); File.WriteAllText(p, text, new UTF8Encoding(false)); return p; }
        var ws = CaseWorkspace.Create(Path.Combine(_dir, "caz"), new CaseInfo
        {
            CaseId = "CAZ-MASCARE", Name = "Verificare", Host = Station, User = "", Investigator = "", Timezone = "GTB Standard Time", CreatedAtUtc = new DateTimeOffset(2026, 11, 12, 8, 0, 0, TimeSpan.Zero),
            Scope = TestScopes.Valid(),
        });
        void Add(string path, string type) => InvestigationPipelineImport(ws, path, type);
        Add(Text("connection_trace.txt", "Incoming    2026-11-11, 10:05    User    512884301    512884301\r\nIncoming    2026-11-11, 10:25    User    contabil@ad    contabil@ad\r\n"), InvestigationPipeline.ImportType(Path.Combine(from, "connection_trace.txt")));
        Add(Text("Connections_incoming.txt", "734561208\tLAPTOP-CASA7\t11-11-2026 08:10:00\t11-11-2026 08:40:00\tmihalache\tRemoteControl\t{0a1b2c3d-0000-4000-8000-000000000001}\r\n"),
            InvestigationPipeline.ImportType(Path.Combine(from, "Connections_incoming.txt")));
        Add(Text("TeamViewer15_Logfile.log", """
            Start:              2026/11/11 09:10:02.000 (UTC+2:00)
            2026/11/11 09:10:05.000  4100       1200 S0   AppSessionManager::HandleSessionIncoming: Connection incoming, sessionID = -1
            2026/11/11 09:10:06.000  4100       1200 G3   AuthenticationBlocker::Allocate: allocate ok for DyngateID 734561208, attempt number 1
            2026/11/11 09:10:07.000  4100       1200 D3   CPersistentParticipantManager::AddParticipant: [734561208,111222333] type=6 name=LAPTOP-CASA7
            2026/11/11 09:10:08.000  4100       1200 G2   UDPv4: punch received a=203.0.113.9:1: (*)

            """), InvestigationPipeline.ImportType(Path.Combine(from, "TeamViewer15_Logfile.log")));
        Add(Text("rustdesk_rCURRENT.log", "[2026-11-11 08:00:00.000000 +02:00] DEBUG [src\\server\\connection.rs:3001] #901 Connection opened from 192.0.2.61:1000.\n"),
            InvestigationPipeline.ImportType(Path.Combine(from, "rustdesk_rCURRENT.log")));
        Add(Text("randuri.json", JsonSerializer.Serialize(Rows())), RowsType);
        var shipped = (IReadOnlyList<IEvidenceParser>)typeof(ParserRegistry).GetField("_parsers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(WindowsParsers.Registry)!;
        return new InvestigationPipeline(new ParserRegistry([.. shipped, new RowsParser()])).Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(),
            systemZone: "GTB Standard Time");
    }

    private static void InvestigationPipelineImport(CaseWorkspace ws, string path, string type)
    {
        var stored = Path.Combine(ws.RawDir("Import:" + type), Path.GetFileName(path));
        File.Copy(path, stored);
        ws.RegisterStored(stored, "probe/" + Path.GetFileName(path), "Import:" + type, type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported", timezone: "GTB Standard Time");
    }

    [Fact]
    public void An_identifier_of_every_kind_is_hidden_after_the_analysis_and_after_reopening()
    {
        var made = EveryKind();
        // the case is of use only if the planted values are really printed by the report without a mask or by the timeline
        var plain = string.Join("\n", made.Timeline.Select(e => string.Join(" ", e.Summary, e.User, e.Host, e.RemoteIp, e.Path))) + string.Join("\n", made.Findings.SelectMany(f => f.SupportingEvidence.Select(x => x.Quote).Append(f.Description)));
        foreach (var (kind, secret) in Planted) Assert.True(plain.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{kind} „{secret}” nu apare în caz");
        var problems = new List<string>();
        foreach (var (when, r) in new[] { ("după analiză", made), ("redeschis", Reopened(made)) })
        {
            var (text, _) = Masked(r);
            problems.AddRange(Planted.Where(p => text.Contains(p.Secret, StringComparison.OrdinalIgnoreCase)).Select(p => $"{when}: {p.Kind} „{p.Secret}”: …{Around(text, p.Secret)}…"));
        }
        foreach (var line in problems) output.WriteLine(line);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void A_case_with_every_kind_of_identifier_hides_as_much_after_reopening()
    {
        var made = EveryKind();
        HidesAsMuch(made, Reopened(made));
    }

    /// <summary>In a text that names a remote tool, a number that can be the one of a station is hidden without being known from any field; what cannot be one stays.</summary>
    [Theory]
    [InlineData(@"Proces pornit: ""C:\Program Files (x86)\AnyDesk\AnyDesk.exe"" 1604223917 --with-password", "1604223917")]
    [InlineData(@"TeamViewer.exe -i 734561208 -P parola", "734561208")]
    [InlineData(@"rustdesk://connection/new/387114209", "387114209")]
    [InlineData(@"C:\ProgramData\RustDesk\config\peers\387114209.toml", "387114209")]
    [InlineData("AnyDesk: „1 604 223 917” scris de operator", "604 223 917")]
    [InlineData("Decizia: partenerul 512 884 301 este firma de suport.", "512 884 301")]
    [InlineData("AnyDesk.exe contabil@ad --file-transfer", "contabil@ad")]
    [InlineData("TeamViewer: AddParticipant: [734561208,111222333] type=6", "111222333")]
    [InlineData("AnyDesk online 512884301", "512884301")]
    [InlineData("intrare (sesiune), la distanță format necunoscut: Birou contabil-7, metodă parolă", "contabil-7")]
    [InlineData("la distanță format necunoscut: contabil@birou", "contabil@birou")]
    [InlineData("intrare (autentificare eșuată (jurnal TeamViewer)), la distanță 734561208, cont local mihalache; altă sesiune", "734561208")]
    public void The_number_of_a_partner_is_hidden_wherever_it_is_written(string text, string secret)
    {
        var m = new PiiMasker();
        var masked = m.Mask(text);
        Assert.DoesNotContain(secret, masked, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(masked, m.Mask(masked));   // masking a masked text changes nothing
    }

    [Theory]
    [InlineData("AnyDesk.exe copiat pe 20261111, 1234567890 octeți, EventRecordID=1234567890")]
    [InlineData("ANYDESK.EXE-12345678.pf, rulat de 12 ori, ultima dată 2026-11-11 08:05:12 UTC")]
    [InlineData("TeamViewer 15.51.6, jurnal TeamViewer15_Logfile.log:line=12345678, USN 987654321")]
    [InlineData("Fișierul raport 1234567890.txt are 123 456 789 octeți.")]
    [InlineData("Un partener care nu are număr; partener fără ID; partener cu ID de format necunoscut")]
    public void What_is_no_number_of_a_station_stays_readable(string text) => Assert.Equal(text, new PiiMasker().Mask(text));

    /// <summary>The two ways to write one number are one partner.</summary>
    [Fact]
    public void The_number_of_a_partner_has_one_pseudonym_in_both_notations()
    {
        var m = new PiiMasker();
        Assert.Equal("partener Serial-1, apoi Serial-1", m.Mask("partener 512884301, apoi 512 884 301"));
    }

    private static string Around(string text, string secret)
    {
        int at = text.IndexOf(secret, StringComparison.OrdinalIgnoreCase), from = Math.Max(0, at - 60);
        return text[from..Math.Min(text.Length, at + secret.Length + 40)].ReplaceLineEndings(" ");
    }
}
