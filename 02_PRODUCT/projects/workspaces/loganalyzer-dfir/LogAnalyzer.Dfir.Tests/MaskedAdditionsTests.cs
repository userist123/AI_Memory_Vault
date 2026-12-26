using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.RemoteTools;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R31-1, R31-4: what the sources added in 1.1 hold and a person typed (the label of a volume, the name of a saved session, a share, a search) or what names one device (the serial of a screen or of a
/// stick, whatever its form) is hidden in the masked report for every reader and in the masked timeline, right after the analysis and when the case is opened again.
/// </summary>
[Collection("PlainStory.CurrentPersonOf")]
public sealed class MaskedAdditionsTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_masked_adds_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        InvestigationReportPdf.TextObserver.Value = null;
        DemoFixture.Delete(_dir);
    }

    private const string Station = "PC-REGISTRU7", RowsType = "RANDURI-DE-PROBA", Operator = "operator.secret", Stick = "SN90ZX4411", Letters = "QWERTASDFG";
    private const string Disk = "#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}";
    private static readonly DateTime T0 = new(2026, 11, 10, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>Rows of the Windows logs and of the files, with the sentence that their readers write.</summary>
    private sealed record Row(string Source, string Id, double Minute, string Path, string Said, Dictionary<string, string> Fields);

    private sealed class RowsParser : EvidenceParserBase
    {
        public override ParserDescriptor Descriptor { get; } = new()
        {
            ParserId = "RowsOfTheAdditions", Version = "1.0", Artifact = "rânduri de probă", SourceTypes = [RowsType], Fingerprints = ["json"], SupportedOs = "test", FormatVersions = ["1"], Limitations = [],
            Status = ParserMaturity.Experimental, Validation = "MaskedAdditionsTests",
        };

        protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult result, CancellationToken ct)
        {
            int record = 100;
            foreach (var row in JsonSerializer.Deserialize<List<Row>>(File.ReadAllBytes(fullPath))!)
            {
                var fields = new Dictionary<string, string>(row.Fields, StringComparer.OrdinalIgnoreCase);
                sink.Add(new TimelineEvent
                {
                    Time = Timestamp.FromUtc(T0.AddDays(1).AddMinutes(row.Minute), "", "test"), Source = row.Source, EvidenceId = item.EvidenceId, EventId = row.Id, Host = Station, Path = row.Path,
                    Summary = row.Said.Length > 0 ? row.Said : NtfsVolumeLog.Summary(int.Parse(row.Id), fields.GetValueOrDefault)!,
                    TimeSemantics = "event recorded", TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.High, Locator = "EventRecordID=" + record++, Fields = fields,
                });
                result.Records++;
            }
        }
    }

    private static Dictionary<string, string> F(params (string Key, string Value)[] fields) => fields.ToDictionary(f => f.Key, f => f.Value);

    private static List<Row> Rows(string label, string second)
    {
        const string Ntfs = "EventLog:" + NtfsVolumeLog.Channel;
        (string, string)[] Volume(int stay, string letter, string name, string model, string serial) =>
        [
            ("VolumeCorrelationId", "{" + NtfsLab.Stay(stay) + "}"), ("VolumeId", letter), ("VolumeLabel", name), ("DeviceName", @"\Device\HarddiskVolume9"), ("VendorId", model.Length > 0 ? "Acme" : ""), ("ProductId", model),
            ("DeviceSerialNumber", serial), ("BusType", "7"), ("IsBootVolume", "False"),
        ];
        return
        [
            new("EventLog:Microsoft-Windows-Partition/Diagnostic", "1006", 9, "", "Disc conectat: Acme Stick, legătura USB", F(("SerialNumber", Stick), ("BusType", "7"), ("Capacity", "32000000000"), ("Manufacturer", "Acme"), ("Model", "Stick"),
                ("Vbr0", Convert.ToHexString(VolumeSerialLinkTests.ExFat(123456))))),
            new("USB", "", 9, "", $"USB Acme Stick ({Stick}), văzut în registru", F(("Serial", Stick), ("VidPid", "VID_1234&PID_5678"), ("FriendlyName", "Acme Stick"), ("DriveLetter", "E"))),
            new("JumpList", "", 12, @"E:\docs\plan.xlsx", @"Document deschis: E:\docs\plan.xlsx", F(("VolumeSerial", "0001E240"), ("DriveType", "REMOVABLE"), ("VolumeLabel", label))),
            new(Ntfs, "4", 10, "", "", F(Volume(1, "E:", label, "Stick", Stick))),
            new(Ntfs, "142", 11, "", "", F(("VolumeCorrelationId", "{" + NtfsLab.Stay(1) + "}"), ("VolumeName", "E:"), ("AvailabeSpaceMinStr", "100 MB"), ("AvailabeSpaceMaxStr", "200 MB"))),
            new(Ntfs, "303", 20, "", "", F([.. Volume(1, "E:", label, "Stick", Stick), ("ProcessName", "System"), ("DismountReason", "Surprise removal")])),
            new(Ntfs, "4", 30, "", "", F(Volume(2, "", second, "", Letters))),
            new("USB", "", 31, "", $"USB Acme Mini ({Letters}): cunoscut dinainte de actualizarea Windows, fără o dată a ultimei prezențe care să poată fi citită. Actualizarea reface cheile din Enum, deci lipsa cheii lui de acolo nu arată singură o ștergere.",
                F(("Serial", Letters), ("FriendlyName", "Acme Mini"))),
        ];
    }

    private static byte[] Edid(string name, string serial)
    {
        var b = new byte[ScreenIdentity.BlockBytes];
        new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 }.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), ('D' - '@') << 10 | ('E' - '@') << 5 | ('L' - '@'));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), 0x41A4);
        b[16] = 10; b[17] = 29; b[18] = 1; b[19] = 4; b[54] = 2; b[55] = 0x3A;
        foreach (var (at, tag, text) in new[] { (72, (byte)0xFC, name), (90, (byte)0xFF, serial) })
        {
            b[at + 3] = tag;
            b.AsSpan(at + 5, 13).Fill(0x20);
            Encoding.Latin1.GetBytes(text + "\n").CopyTo(b, at + 5);
        }
        b[127] = (byte)(256 - b.Take(127).Sum(x => x) % 256);
        return b;
    }

    private static RegfBuilder.Key At(RegfBuilder.Key root, string parent, string name, double day)
    {
        var k = new RegfBuilder.Key(name, T0.AddDays(day));
        root.Sub(parent).Children.Add(k);
        return k;
    }

    private static void Software(RegfBuilder.Key k, string label, string second)
    {
        foreach (var name in new[] { $"_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#{Stick}&0{Disk}{label}_123456", $"_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#{Stick}&0{Disk}{second}_77", $"WE_Q__{label}_3565214542" })
            At(k, VolumeLabels.EmdKey, name, 0.5);
        var e = At(k, VolumeLabels.CacheKey, "E:", 0.6);
        e.Value("VolumeLabel", RegfBuilder.String, label); e.Value("DriveType", RegfBuilder.Dword, 2);
        var f = At(k, VolumeLabels.CacheKey, "F:", 0.6);
        f.Value("VolumeLabel", RegfBuilder.String, second); f.Value("DriveType", RegfBuilder.Dword, 2);
    }

    private static void System(RegfBuilder.Key k)
    {
        k.Sub("Select").Value("Current", RegfBuilder.Dword, 1);
        int n = 0;
        foreach (var (id, serial) in new[] { ("DEL41A4", "BIROULELENEI"), ("DEL41A5", "7Q1"), ("DEL41A6", "DEMO 0001") })
            k.Sub($@"ControlSet001\Enum\DISPLAY\{id}\5&1a2b3c4d&0&UID{++n}\Device Parameters").Value("EDID", RegfBuilder.Binary, Edid("DELL U2419H", serial));
    }

    private static void Person(RegfBuilder.Key k)
    {
        const string Rdp = ConnectionsFromHere.RemoteDesktopKey, Putty = ConnectionsFromHere.PuttyKey;
        At(k, Rdp, "Default", 0.4).Value("MRU0", RegfBuilder.String, "SRV-ARHIVA9");
        At(k, Rdp + @"\Servers", "Elena Barbulescu", 0.4).Value("UsernameHint", RegfBuilder.String, @"UNITATE\dumitrescu.p");
        At(k, "Network", "Z", 0.4).Value("RemotePath", RegfBuilder.String, @"\\NAS-SEDIU7\dosar Ionescu");
        At(k, "Network", "Concediu Vasile", 0.4).Value("RemotePath", RegfBuilder.String, @"\\NAS-SEDIU7\acte Marinela");
        At(k, Putty, "SshHostKeys", 0.4).Value("ssh-ed25519@22:poarta lui Costel", RegfBuilder.String, "0x1,0x2");
        var s = At(k, Putty + @"\Sessions", "laptop%20Georgiana", 0.4);
        s.Value("HostName", RegfBuilder.String, "srv-gazda8"); s.Value("PortNumber", RegfBuilder.Dword, 22);
        At(k, ConnectionsFromHere.WinScpKey + @"\Sessions", "copii%20Mircea", 0.4).Value("HostName", RegfBuilder.String, "srv-gazda9");
    }

    private InvestigationResult Case(string label, string second, string name = "etichete")
    {
        var from = Directory.CreateDirectory(Path.Combine(_dir, "probe-" + name)).FullName;
        var ws = CaseWorkspace.Create(Path.Combine(_dir, name, "caz"), new CaseInfo   // the report names the folder of the case
        {
            CaseId = "CAZ-ADAUGIRI", Name = "Verificare", Host = Station, User = "", Investigator = "", Timezone = "GTB Standard Time", CreatedAtUtc = new DateTimeOffset(2026, 11, 12, 8, 0, 0, TimeSpan.Zero), Scope = TestScopes.Valid(),
        });
        void Add(string file, byte[] bytes, string original, string type)
        {
            File.WriteAllBytes(Path.Combine(from, file), bytes);
            var stored = Path.Combine(ws.RawDir("Import:" + type), file);
            File.Copy(Path.Combine(from, file), stored);
            ws.RegisterStored(stored, original, "Import:" + type, type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported", timezone: "GTB Standard Time");
        }
        byte[] Hive(string hive, Action<RegfBuilder.Key> fill) { var root = new RegfBuilder.Key("ROOT", T0); fill(root); return RegfBuilder.Build(root, hive); }
        Add("SOFTWARE", Hive("SOFTWARE", k => Software(k, label, second)), @"C:\Windows\System32\config\SOFTWARE", "software_hive");
        Add("SYSTEM", Hive("SYSTEM", System), @"C:\Windows\System32\config\SYSTEM", "system_hive");
        Add("NTUSER.DAT", Hive("NTUSER.DAT", Person), @"C:\Users\user\NTUSER.DAT", "ntuser_hive");
        Add("randuri.json", JsonSerializer.SerializeToUtf8Bytes(Rows(label, second)), "probe/randuri.json", RowsType);
        var shipped = (IReadOnlyList<IEvidenceParser>)typeof(ParserRegistry).GetField("_parsers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(WindowsParsers.Registry)!;
        return new InvestigationPipeline(new ParserRegistry([.. shipped, new RowsParser()])).Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(),
            systemZone: "GTB Standard Time");
    }

    private static InvestigationResult Reopened(InvestigationResult made)
    {
        var opened = CaseLoader.Open(made.Case.Root, recheck: false);
        Assert.True(opened.Case is not null, opened.RefusedReason);
        return opened.Case!.Result;
    }

    /// <summary>The report for every reader and the timeline, as one text; without a masker when <paramref name="masked"/> is false.</summary>
    private string Printed(InvestigationResult r, bool masked)
    {
        var to = Directory.CreateDirectory(Path.Combine(_dir, "iesire-" + Guid.NewGuid().ToString("N"))).FullName;
        var masker = masked ? InvestigationMasking.MaskerFor(r, Operator) : null;
        var all = new StringBuilder();
        foreach (var audience in Enum.GetValues<ReportAudience>())
        {
            InvestigationReportPdf.TextObserver.Value = t => all.AppendLine(t);
            InvestigationReportPdf.Write(r, Path.Combine(to, audience + ".pdf"), Operator, audience: audience, masker: masker);
            InvestigationReportPdf.TextObserver.Value = null;
        }
        var csv = Path.Combine(to, "cronologie.csv");
        TimelineCsv.Write(csv, masker is null ? r.Timeline : r.Timeline.Select(masker.Mask).ToList());
        return all.AppendLine(File.ReadAllText(csv)).ToString();
    }

    private static string Around(string text, string secret)
    {
        int at = text.IndexOf(secret, StringComparison.OrdinalIgnoreCase), from = Math.Max(0, at - 90);
        return text[from..Math.Min(text.Length, at + secret.Length + 50)].ReplaceLineEndings(" ");
    }

    private static IEnumerable<(string Kind, string Secret)> Planted(string label, string second) =>
    [
        ("eticheta volumului", label), ("a doua etichetă", second), ("seria stickului", Stick), ("seria numai din litere", Letters), ("seria de ecran fără cifre", "BIROULELENEI"), ("seria de ecran scurtă", "„7Q1”"), ("seria de ecran", "DEMO 0001"),
        ("serverul", "SRV-ARHIVA9"), ("textul tastat în loc de adresă", "Barbulescu"), ("numele folosit acolo", "dumitrescu.p"), ("serverul unității", "NAS-SEDIU7"), ("numele partajării", "dosar Ionescu"),
        ("numele cheii Network", "Concediu Vasile"), ("partajarea ei", "acte Marinela"), ("textul din SshHostKeys", "poarta lui Costel"), ("sesiunea PuTTY", "Georgiana"), ("gazda PuTTY", "srv-gazda8"), ("sesiunea WinSCP", "Mircea"),
        ("gazda WinSCP", "srv-gazda9"), ("seria volumului", "0001E240"), ("seria volumului, zecimal", "3565214542"),
    ];

    [Theory]
    [InlineData("CHIRIAC ELENA", "ARHIVA_2026 POPESCU")]
    [InlineData("POZE ”Ion” (2026); de la Radu", "K")]
    public void What_a_person_typed_and_every_serial_are_hidden_fresh_and_reopened(string label, string second)
    {
        var made = Case(label, second);
        var plain = Printed(made, masked: false);
        var planted = Planted(label, second).Where(p => p.Secret.Length > 1).ToList();
        foreach (var (kind, secret) in planted) Assert.True(plain.Contains(secret, StringComparison.OrdinalIgnoreCase) || plain.Contains(ConnectionsFromHere.Shown(secret, 200), StringComparison.OrdinalIgnoreCase), $"{kind} „{secret}” nu apare în caz");
        Assert.Contains("după serie: „", plain);
        Assert.Contains("VolumeLabel=", plain);
        var problems = new List<string>();
        foreach (var (when, r) in new[] { ("după analiză", made), ("redeschis", Reopened(made)) })
        {
            var text = Printed(r, masked: true);
            foreach (var (kind, secret) in planted)
                foreach (var form in new[] { secret, ConnectionsFromHere.Shown(secret, 200), secret.Replace(" ", "%20") }.Distinct())
                    if (text.Contains(form, StringComparison.OrdinalIgnoreCase)) problems.Add($"{when}: {kind} „{form}”: …{Around(text, form)}…");
        }
        foreach (var line in problems) output.WriteLine(line);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>A label that is an ordinary word is hidden where it is the label; every other word of the report is the one of a case whose labels are no words.</summary>
    [Theory]
    [InlineData("DATE", "BACKUP", "ZQXW", "AQXWVK")]
    [InlineData("USB", "DATE", "ZQX", "AQXW")]
    public void A_label_that_is_an_ordinary_word_changes_nothing_else_in_the_report(string label, string second, string noWord, string noWord2)
    {
        // sizes, hashes and the hour of the analysis are not the same in two cases
        static string[] Lines(string text) => Regex.Replace(Regex.Replace(text, "[0-9A-Fa-f]{12,64}", "#"), @"\d+", "0").Split('\n');
        var made = Case(label, second, "cuvinte");
        var other = Case(noWord, noWord2, "litere");
        foreach (var (words, letters) in new[] { (made, other), (Reopened(made), Reopened(other)) })
        {
            string[] a = Lines(Printed(words, masked: true)), b = Lines(Printed(letters, masked: true));
            Assert.Contains(a, l => l.Contains(PiiMasker.TypedHidden));
            foreach (var (x, y) in a.Zip(b)) Assert.Equal(y, x);
            Assert.Equal(b.Length, a.Length);
        }
    }

    private const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\EMDMgmt\", UsbKey = Key + "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#Serial-1&0" + Disk;

    /// <summary>Each sentence that holds a label, a chosen name or a serial, also when a quote was cut in the middle: only that is hidden, and masking again changes nothing.</summary>
    [Theory]
    [InlineData("volumul lui NTFS a fost montat ca E:, eticheta „CHIRIAC ELENA”, pe 11 noiembrie 2026, la ora 10:10", "volumul lui NTFS a fost montat ca E:, eticheta „[ascuns]”, pe 11 noiembrie 2026, la ora 10:10")]
    [InlineData("Volum NTFS montat: volumul fără literă cu eticheta „CHIRIAC EL…", "Volum NTFS montat: volumul fără literă cu eticheta „[ascuns]")]
    [InlineData(" Eticheta volumului, din registru (EMDMgmt), după serie: „DATE” (seria volumului 0001E240, EV-1).", " Eticheta volumului, din registru (EMDMgmt), după serie: „[ascuns]” (seria volumului Serial-1, EV-1).")]
    [InlineData(" Etichetele volumelor, din registru (EMDMgmt), după serie: „CHIRIAC” (seria volumului 0001E240, EV-1), „ELENA” (seria volumului 0000004D, EV-1) și încă 2.",
        " Etichetele volumelor, din registru (EMDMgmt), după serie: „[ascuns]” (seria volumului Serial-1, EV-1), „[ascuns]” (seria volumului Serial-2, EV-1) și încă 2.")]
    [InlineData("eticheta nu se poate despărți sigur de numele discului: „WE_Q__CHIRIAC”; registrul nu spune", "eticheta nu se poate despărți sigur de numele discului: „[ascuns]”; registrul nu spune")]
    [InlineData("Jurnalul USN: volumul NTFS „POZE ”Elena””, seria 1A2B-3C4D", "Jurnalul USN: volumul NTFS „[ascuns]”, seria Serial-1")]
    [InlineData("VolumeId=E:; VolumeLabel=CHIRIAC; ELENA=DATE", "VolumeId=E:; VolumeLabel=[ascuns]")]
    [InlineData(Key + "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#SN90ZX4411&0" + Disk + "ARHIVA_2026 POPESCU_123456", UsbKey + "[ascuns]")]
    [InlineData(Key + "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#SN90ZX4411&0" + Disk + "ELENA_123456#deleted", UsbKey + "[ascuns]#deleted")]
    [InlineData(Key + "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#SN90ZX4411&0" + Disk + "ELENA_123456 (EV-1), apoi altceva", UsbKey + "[ascuns] (EV-1), apoi altceva")]
    [InlineData(Key + "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#SN90ZX4411&0" + Disk + "CHIRIAC EL", UsbKey + "[ascuns]")]
    [InlineData(Key + "WE_Q__CHIRIAC ELENA_3565214542", Key + "[ascuns]")]
    [InlineData(@"NTUSER\Network\Concediu Elena\RemotePath", @"NTUSER\Network\[ascuns]\RemotePath")]
    [InlineData(@"NTUSER\Network\Z\RemotePath", @"NTUSER\Network\Z\RemotePath")]
    [InlineData(@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\##NAS-SEDIU7#acte Elena#deleted", @"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\##[ascuns]#deleted")]
    [InlineData(@"NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:parola Elenei", @"NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:[ascuns]")]
    [InlineData(@"NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:srv01", @"NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:srv01")]
    [InlineData("Ecranul „DELL” (producător DEL, cod de produs 41A4, seria „7Q1”, fabricat în 2019), notat de Windows", "Ecranul „DELL” (producător DEL, cod de produs 41A4, seria „Serial-1”, fabricat în 2019), notat de Windows")]
    [InlineData("Ecranul „DELL” (producător DEL, cod de produs 41A4, seria „N/A”, fabricat în 2019), notat de Windows", "Ecranul „DELL” (producător DEL, cod de produs 41A4, seria „N/A”, fabricat în 2019), notat de Windows")]
    [InlineData("USB Acme (T5) USB Device (QWERTASDFG): prima instalare; comparați seria QWERTASDFG, nu seria volumului", "USB Acme (T5) USB Device (Serial-1): prima instalare; comparați seria Serial-1, nu seria volumului")]
    [InlineData("Volum NTFS montat: volumul E:, pe discul „Acme Stick”, seria QWERTASDFG, legătura USB", "Volum NTFS montat: volumul E:, pe discul „Acme Stick”, seria Serial-1, legătura USB")]
    // the commands of the manual checks, and the lines of evidence with a quote after the place
    [InlineData(@"reg query ""HKCU\Network\Concediu Elena"" /v RemotePath", @"reg query ""HKCU\Network\[ascuns]"" /v RemotePath")]
    [InlineData(@"reg query ""HKCU\Network\Z"" /v RemotePath", @"reg query ""HKCU\Network\Z"" /v RemotePath")]
    [InlineData(@"if ($?) { reg query ""HKLM\LA_VERIFY\Software\SimonTatham\PuTTY\SshHostKeys"" /v ""rsa2@22:parola Elenei""; reg unload HKLM\LA_VERIFY }",
        @"if ($?) { reg query ""HKLM\LA_VERIFY\Software\SimonTatham\PuTTY\SshHostKeys"" /v ""rsa2@22:[ascuns]""; reg unload HKLM\LA_VERIFY }")]
    [InlineData(@"reg query ""HKCU\Software\SimonTatham\PuTTY\SshHostKeys"" /v ""rsa2@22:srv01""", @"reg query ""HKCU\Software\SimonTatham\PuTTY\SshHostKeys"" /v ""rsa2@22:srv01""")]
    [InlineData(@"reg query ""HKCU\Software\SimonTatham\PuTTY\Sessions\laptop%20Elena"" /v HostName", @"reg query ""HKCU\Software\SimonTatham\PuTTY\Sessions\[ascuns]"" /v HostName")]
    [InlineData(@"reg query ""HKCU\Software\Microsoft\Terminal Server Client\Servers\Elena Barbulescu"" /v UsernameHint", @"reg query ""HKCU\Software\Microsoft\Terminal Server Client\Servers\[ascuns]"" /v UsernameHint")]
    [InlineData(@"reg query ""HKCU\Software\Microsoft\Terminal Server Client\Servers\srv01"" /v UsernameHint", @"reg query ""HKCU\Software\Microsoft\Terminal Server Client\Servers\srv01"" /v UsernameHint")]
    [InlineData(@"reg query ""HKLM\" + Key + @"WE_Q__CHIRIAC ELENA_3565214542"" /v LastTestedTime", @"reg query ""HKLM\" + Key + @"[ascuns]"" /v LastTestedTime")]
    [InlineData(@"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:srv01 · Citat: „Tool=PuTTY”", @"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:srv01 · Citat: „Tool=PuTTY”")]
    [InlineData(@"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:parola Elenei · Citat: „Tool=PuTTY”", @"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\SshHostKeys\rsa2@22:[ascuns] · Citat: „Tool=PuTTY”")]
    [InlineData(@"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\Sessions\laptop%20Elena · Citat: „Tool=PuTTY”", @"  EV-000001 · NTUSER\Software\SimonTatham\PuTTY\Sessions\[ascuns] · Citat: „Tool=PuTTY”")]
    [InlineData("  EV-000001 · " + Key + "WE_Q__CHIRIAC ELENA_3565214542 · Citat: „DriveLetter=E_77”", "  EV-000001 · " + Key + "[ascuns] · Citat: „DriveLetter=E_77”")]
    [InlineData("  EV-000001 · " + Key + "CHIRIAC ELENA · Valoare potrivită: „x#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}y”", "  EV-000001 · " + Key + "[ascuns] · Valoare potrivită: „x#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}y”")]
    public void Only_the_typed_text_and_the_serial_are_hidden_in_a_sentence(string text, string expected)
    {
        var masker = new PiiMasker();
        masker.LearnFrom(text);
        Assert.Equal(expected, masker.Mask(text));
        Assert.Equal(expected, masker.Mask(expected));
    }

    /// <summary>One serial has one pseudonym in the sentence and in the quote of the evidence, also when the quote ends with it, and what follows the quote stays (review R35-1).</summary>
    [Theory]
    [InlineData("Seria volumului 0001E240 este pe un suport. · Citat: „DriveType=REMOVABLE; VolumeSerial=0001E240”", "Seria volumului Serial-1 este pe un suport. · Citat: „DriveType=REMOVABLE; VolumeSerial=Serial-1”")]
    [InlineData("„VolumeSerial=0001E240; DriveType=REMOVABLE”, apoi seria volumului 0001E240", "„VolumeSerial=Serial-1; DriveType=REMOVABLE”, apoi seria volumului Serial-1")]
    [InlineData("„Serial=SN90ZX4411” · lipsește: Evidența suporturilor ținută de unitate, în care să căutați seria SN90ZX4411", "„Serial=Serial-1” · lipsește: Evidența suporturilor ținută de unitate, în care să căutați seria Serial-1")]
    [InlineData("„Vendor=Acme; SerialNumber=SN90ZX4411” (EV-1), seria SN90ZX4411", "„Vendor=Acme; SerialNumber=Serial-1” (EV-1), seria Serial-1")]
    [InlineData("VolumeSerial=0001E240", "VolumeSerial=Serial-1")]
    public void A_serial_at_the_end_of_a_quote_has_the_same_pseudonym_as_everywhere(string text, string expected)
    {
        var masker = new PiiMasker();
        masker.LearnFrom(text);
        Assert.Equal(expected, masker.Mask(text));
        Assert.Equal(expected, masker.Mask(expected));
    }

    /// <summary>A label cannot close the quote of the sentence and write another one.</summary>
    [Fact]
    public void A_label_with_quotes_does_not_end_the_quote_of_the_sentence()
    {
        var said = NtfsVolumeLog.Summary(4, F(("VolumeId", "E:"), ("VolumeLabel", "x”, pe discul „Fals”"), ("ProductId", "Stick"), ("BusType", "7")).GetValueOrDefault)!;
        Assert.Equal("Volum NTFS montat: volumul E: (eticheta „x\", pe discul \"Fals\"”), pe discul „Stick”, legătura USB", said);
        Assert.Equal("Volum NTFS montat: volumul E: (eticheta „[ascuns]”), pe discul „Stick”, legătura USB", new PiiMasker().Mask(said));
    }

    /// <summary>What stays readable on purpose, and what is hidden without a pseudonym, is said beside the masked report.</summary>
    [Fact]
    public void The_notice_names_what_stays_readable()
    {
        foreach (var words in new[] { "numele programelor și ale aplicațiilor", "modelul unui dispozitiv sau al unui ecran", "unui telefon sau unui dispozitiv Bluetooth" }) Assert.Contains(words, RedactionPolicy.NotSeen);
        foreach (var words in new[] { "etichetele volumelor", "numele partajărilor din lista unităților de rețea ale unui cont", "sesiunilor salvate", PiiMasker.TypedHidden }) Assert.Contains(words, RedactionPolicy.NotSeen);
        // the name of a share in the path of a document or in an event of access is not hidden: it must not seem so (review R35-2)
        Assert.Contains("numele partajărilor din căile documentelor și din evenimentele de acces", RedactionPolicy.NotSeen[..RedactionPolicy.NotSeen.IndexOf("Apar ca „", StringComparison.Ordinal)]);
    }
}
