using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The drivers of the public list LOLDrivers, recognised by fingerprint: the list itself (what refuses it), the finding, the driver inventory of Amcache. No driver file is used: only the text of its fingerprint.</summary>
public sealed class KnownDriversTests(ITestOutputHelper output) : IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567", Sysmon = "EventLog:Microsoft-Windows-Sysmon/Operational";
    private static readonly string A1 = new('a', 40), A2 = new('b', 64), B1 = new('c', 40), B2 = new('d', 64);
    private static readonly DateTime T0 = new(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_drv_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    private static string List(string vulnerable = "", string malicious = "", string vulnerableUnverified = "", string commit = Commit, string date = "2026-12-18") =>
        "{\"commit\":\"" + commit + "\",\"date\":\"" + date + "\",\"vulnerable\":{" + vulnerable + "},\"vulnerableUnverified\":{" + vulnerableUnverified + "},\"malicious\":{" + malicious + "},\"maliciousUnverified\":{}}";
    private static string Row(string name, params string[] prints) => $"{JsonSerializer.Serialize(name)}:{JsonSerializer.Serialize(prints)}";
    private static readonly Func<KnownDrivers> Small = () => KnownDrivers.Parse(List(Row("hole.sys", $"{A1} {A2}"), Row("bad.sys", $"{B1} {B2}"), Row("odd.sys", new string('e', 40))));

    private static TimelineEvent Loaded(string path, string hashes, int minute = 0, string host = "LAB-PC") => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = Sysmon, EventId = "6", EvidenceId = "EV-1", Locator = "EventRecordID=" + (minute + 1), Summary = "s", Host = host,
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["ImageLoaded"] = path, ["Hashes"] = hashes },
    };

    private static TimelineEvent Kept(string path, string sha1, string host = "", string key = "InventoryDriverBinary") => new()
    {
        Time = Timestamp.FromUtc(T0.AddDays(-30), "", "test"), Source = "Amcache", EvidenceId = "EV-2", Locator = $@"Amcache.hve\Root\{key}\x", Summary = "s", Path = path, Hash = sha1, Host = host,
    };

    private static ConfigAuditResult Evaluate(IEnumerable<TimelineEvent> rows, IEnumerable<EvidenceItem>? files = null, Func<KnownDrivers>? list = null)
    {
        int n = 0;
        return KnownDriverFindings.Evaluate(files ?? [], rows, "LAB-PC", () => $"F-{++n:D4}", list ?? Small);
    }

    // ------------------------------------------------------------------ the list

    [Fact]
    public void The_shipped_list_loads_fast_is_small_and_finds_a_driver_by_either_fingerprint()
    {
        var json = ShippedData.ReadEmbedded(KnownDrivers.FileName);
        KnownDrivers.Parse(json);   // the first call also compiles the code
        var watch = Stopwatch.StartNew();
        var list = KnownDrivers.Parse(json);
        watch.Stop();
        using var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(Encoding.UTF8.GetBytes(json));
        output.WriteLine($"{list.Count} drivers, {watch.ElapsedMilliseconds} ms, {packed.Length} bytes in the assembly");
        Assert.True(list.Count > 2000, $"{list.Count}");
        Assert.True(watch.ElapsedMilliseconds < 200, $"{watch.ElapsedMilliseconds} ms");
        Assert.True(packed.Length < 400 * 1024, $"{packed.Length}");
        Assert.Equal("18 decembrie 2026", list.DateText);
        var driver = list.Find("022f7aa4d0f04d594588ae9fa65c90bcc4bda833")!;
        Assert.Equal(("RTCore64.sys", false, true), (driver.Name, driver.Malicious, driver.Verified));
        Assert.Same(driver, list.Find("D21ABA58222930CB75946A0FB72B4ADC96DE583D3F7D8DC13829B804EB877257"));
        Assert.True(list.Find("a3ed5cbfbc17b58243289f3cf575bf04be49591d")!.Malicious);
        Assert.Null(list.Find(A1));
        Assert.Null(list.Find(""));
        Assert.Contains("\"commit\":\"" + list.Commit, json.Replace(" ", "").Replace("\n", ""));
    }

    public static TheoryData<string, string> Refused() => new()
    {
        { List(Row("a.sys", new string('a', 39))), "o amprentă din listă nu este" },
        { List(Row("a.sys", new string('g', 40))), "o amprentă din listă nu este" },
        { List(Row("a.sys", $"{A2} {A1}")), "o amprentă din listă nu este" },
        { List(Row("a.sys", $"{A1} {A2} {B1}")), "o amprentă din listă nu este" },
        { List(Row("a.sys", new string('a', 100_000))), "o amprentă din listă nu este" },
        { List(Row("a.sys", "")), "o amprentă din listă nu este" },
        { List("\"a.sys\":[1]"), "o amprentă din listă nu este" },
        { List(Row("a.sys", "da39a3ee5e6b4b0d3255bfef95601890afd80709")), "unui fișier gol" },
        { List(Row("a.sys", "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855")), "unui fișier gol" },
        { List(Row("a.sys", new string('0', 40))), "unui fișier gol" },
        { List(Row("a.sys", A1) + "," + Row("b.sys", A1)), "de două ori" },
        { List(Row("a.sys", A1), Row("b.sys", A1.ToUpperInvariant())), "de două ori" },
        { List(Row("a\u202Esys.exe", A1)), "caractere ascunse" },
        { List(Row("a\n.sys", A1)), "caractere ascunse" },
        { List(Row(new string('a', 10_000), A1)), "prea lung" },
        { List("\"a.sys\":\"" + A1 + "\""), "nu are amprente" },
        { List(), "niciun driver" },
        { List(Row("a.sys", A1), commit: "master"), "versiunea listei" },
        { List(Row("a.sys", A1), date: "ieri"), "data listei" },
        { "{}", "versiunea listei" },
        { "[]", "versiunea listei" },
        { "{\"commit\":\"" + Commit + "\",\"date\":\"2026-12-18\"}", "grupa „vulnerable” lipsește" },
    };

    [Theory, MemberData(nameof(Refused))]
    public void A_list_the_generator_could_not_have_written_is_refused_whole_with_the_reason(string json, string reason) =>
        Assert.Contains(reason, Assert.Throws<FormatException>(() => KnownDrivers.Parse(json)).Message);

    [Theory]
    [InlineData("")]
    [InlineData("{\"commit\":")]
    [InlineData("{\"commit\":[[[[[[1]]]]]]}")]
    public void A_damaged_list_is_said_and_never_reads_as_no_vulnerable_driver(string json)
    {
        var r = Evaluate([Loaded(@"C:\Windows\System32\drivers\hole.sys", "SHA1=" + A1)], list: () => KnownDrivers.Parse(json));
        Assert.Empty(r.Findings);
        var gap = Assert.Single(r.Gaps);
        Assert.Equal(("Lista driverelor cunoscute (LOLDrivers)", EvidenceStatus.Failed), (gap.Artifact, gap.Status));
        Assert.StartsWith("lista din program nu a putut fi citită: ", gap.Reason);
        Assert.Equal(KnownDriverFindings.Lost, gap.Impact);
    }

    [Fact]
    public void A_missing_list_is_said_the_same_way()
    {
        var r = Evaluate([], list: () => throw new InvalidOperationException("known_drivers.json"));
        Assert.Empty(r.Findings);
        Assert.StartsWith("lista din program nu a putut fi citită: ", Assert.Single(r.Gaps).Reason);
    }

    // ------------------------------------------------------------------ the finding

    [Fact]
    public void A_vulnerable_driver_seen_only_in_the_inventory_is_medium_and_nothing_says_it_was_loaded()
    {
        var r = Evaluate([Kept(@"c:\windows\system32\drivers\hole.sys", A1.ToUpperInvariant())]);
        Assert.Empty(r.Gaps);
        var f = Assert.Single(r.Findings);
        Assert.Equal(("DRIVER-KNOWN-VULNERABLE", Severity.Medium, SemanticType.Presence, "T1068"), (f.RuleId, f.Severity, f.SemanticType, f.MitreTechniqueId));
        Assert.Equal("Driver cunoscut ca vulnerabil: hole.sys", f.Title);
        Assert.Equal("Driverul „hole.sys” are amprenta unuia cunoscut ca vulnerabil (lista LOLDrivers din 18 decembrie 2026); urmele din caz nu arată că a fost încărcat", f.PlainWhat);
        Assert.Null(f.FirstSeenUtc);
        Assert.Contains("Este în inventarul de drivere al Windows (Amcache)", f.Description);
        Assert.Contains("De verificat", f.Description);
        Assert.Contains("nu că a fost folosit la un atac", f.Description);
        Assert.DoesNotContain("neverificat", f.Description);
        Assert.Equal("EV-2", Assert.Single(f.SupportingEvidence).EvidenceId);
        Assert.StartsWith("Pe calculatorul LAB-PC, driverul „hole.sys” are amprenta unuia cunoscut ca vulnerabil (lista LOLDrivers din 18 decembrie 2026); ", PlainStory.Tell(f, null, TimeZoneInfo.Utc));
        output.WriteLine(f.Description);
    }

    [Fact]
    public void A_loaded_driver_is_named_from_the_event_and_the_inventory_adds_no_second_finding()
    {
        var r = Evaluate([Kept(@"c:\windows\system32\drivers\hole.sys", A1), Loaded(@"C:\Windows\System32\drivers\hole.sys", $"SHA1={A1.ToUpperInvariant()},MD5=00,SHA256={A2}", 5), Loaded(@"C:\Windows\System32\drivers\hole.sys", $"SHA256={A2}", 65)]);
        var f = Assert.Single(r.Findings);
        Assert.Equal((SemanticType.Observation, @"C:\Windows\System32\drivers\hole.sys", "LAB-PC"), (f.SemanticType, f.File, f.Host));
        Assert.Equal((T0.AddMinutes(5), T0.AddMinutes(65)), (f.FirstSeenUtc!.Value.UtcDateTime, f.LastSeenUtc!.Value.UtcDateTime));
        Assert.StartsWith("Windows a încărcat driverul „hole.sys”, care are amprenta unuia cunoscut ca vulnerabil (lista LOLDrivers din ", f.PlainWhat);
        Assert.Contains("Windows l-a încărcat de 2 ori", f.Description);
        Assert.Contains("inventarul de drivere", f.Description);
        Assert.All(f.SupportingEvidence, e => Assert.Equal("EV-1", e.EvidenceId));   // the records of the loads: their times are those of the finding
        output.WriteLine(f.Description);
        output.WriteLine(PlainStory.Tell(f, null, TimeZoneInfo.Utc));
    }

    [Fact]
    public void The_same_driver_on_two_stations_is_two_findings_and_the_two_kinds_of_driver_are_told_apart()
    {
        var r = Evaluate([Loaded(@"C:\a\hole.sys", "SHA1=" + A1, 0, "LAB-PC"), Loaded(@"C:\a\hole.sys", "SHA1=" + A1, 0, "LAB-PC-2"), Loaded(@"C:\a\x.sys", "SHA256=" + B2, 1, "LAB-PC")]);
        Assert.Equal(["DRIVER-KNOWN-MALICIOUS", "DRIVER-KNOWN-VULNERABLE", "DRIVER-KNOWN-VULNERABLE"], r.Findings.Select(f => f.RuleId));
        Assert.Equal(["LAB-PC", "LAB-PC", "LAB-PC-2"], r.Findings.Select(f => f.Host));
        var bad = r.Findings[0];
        Assert.Equal((Severity.High, "", "Driver cunoscut ca rău intenționat: x.sys"), (bad.Severity, bad.MitreTechniqueId, bad.Title));
        Assert.Contains("cu numele „bad.sys”", bad.Description);
        Assert.Contains("nu este un produs cu o greșeală", bad.Description);
        Assert.Contains("produs legitim cu o greșeală", r.Findings[1].Description);
        output.WriteLine(bad.Description);
    }

    [Fact]
    public void A_file_of_the_case_and_a_program_row_count_too_and_an_entry_its_authors_did_not_verify_says_so()
    {
        var file = new EvidenceItem { EvidenceId = "EV-9", CaseId = "C", Source = "import", SourceType = "file", StoredPath = "Raw/x", OriginalName = "hole.bin", Sha256 = A2.ToUpperInvariant() };
        var r = Evaluate([Kept(@"c:\tools\odd.sys", new string('E', 40), key: "InventoryApplicationFile")], [file]);
        Assert.Equal(["hole.bin", "odd.sys"], r.Findings.Select(f => PlainPhrases.Leaf(f.File)));
        Assert.Contains("Fișierul este între probele cazului", r.Findings[0].Description);
        Assert.DoesNotContain("Chiar autorii listei", r.Findings[0].Description);
        Assert.Contains("inventarul de programe al Windows", r.Findings[1].Description);
        Assert.Contains("Chiar autorii listei notează că intrarea nu este verificată.", r.Findings[1].Description);
    }

    [Fact]
    public void A_driver_without_a_fingerprint_or_with_an_unknown_one_says_nothing_and_the_limits_say_so()
    {
        var r = Evaluate([Loaded(@"C:\Windows\System32\drivers\hole.sys", ""), Loaded(@"C:\Windows\System32\drivers\hole.sys", "SHA1=" + new string('f', 40)), Kept(@"c:\windows\hole.sys", ""), Kept(@"c:\windows\hole.sys", "0000" + A1)]);
        Assert.Empty(r.Findings);
        Assert.Empty(r.Gaps);
        foreach (var id in new[] { "DRIVER-KNOWN-VULNERABLE", "DRIVER-KNOWN-MALICIOUS" })
        {
            var rule = RuleContracts.All.Single(c => c.RuleId == id);
            Assert.Contains(rule.Limitations, l => l.Contains("Se compară numai driverele care au o amprentă în caz") && l.Contains("despre un driver fără amprentă nu se spune nimic"));
            Assert.Contains(rule.Limitations, l => l.Contains("numai primii 31 MB"));
        }
    }

    [Fact]
    public void Hostile_paths_are_shown_harmless_and_a_flood_of_drivers_is_cut_with_the_reason()
    {
        var hostile = Assert.Single(Evaluate([Loaded("C:\\x\\" + new string('a', 10_000) + "\u202Esys.exe\n\0", "SHA1=" + A1)]).Findings);
        foreach (var text in new[] { hostile.Title, hostile.PlainWhat, hostile.Description, hostile.File })
        {
            Assert.True(text.Length < 2_500, $"{text.Length}");
            Assert.DoesNotContain(text, c => char.IsControl(c) || c == '\u202E');
        }
        var prints = Enumerable.Range(1, 200).Select(i => i.ToString("x40")).ToList();
        var many = Evaluate(prints.Select(p => Loaded(@"C:\d\x.sys", "SHA1=" + p)), list: () => KnownDrivers.Parse(List(Row("x.sys", [.. prints]))));
        Assert.Equal(60, many.Findings.Count);
        Assert.Contains("200 de drivere", Assert.Single(many.Gaps).Reason);
        var often = Assert.Single(Evaluate(Enumerable.Range(0, 5_000).Select(i => Loaded(@"C:\d\hole.sys", "SHA1=" + A1, i))).Findings);
        Assert.Equal(10, often.SupportingEvidence.Count);
    }

    // ------------------------------------------------------------------ the driver inventory of Amcache, and the whole way to the case

    private static byte[] Hive(params (string Path, string Id)[] drivers)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        foreach (var (path, id) in drivers)
        {
            var k = root.Sub(@"Root\InventoryDriverBinary\" + path.Replace('\\', '/'));
            k.Value("DriverId", RegfBuilder.String, id);
            k.Value("DriverName", RegfBuilder.String, path[(path.LastIndexOf('\\') + 1)..]);
            k.Value("DriverVersion", RegfBuilder.String, "1.2.3");
            k.Value("DriverCompany", RegfBuilder.String, "Exemplu SRL");
            k.Value("Service", RegfBuilder.String, "demo");
        }
        return RegfBuilder.Build(root, "Amcache.hve");
    }

    [Fact]
    public void The_driver_inventory_of_Amcache_is_read_with_the_fingerprint_without_its_four_zeros()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "Amcache.hve");
        File.WriteAllBytes(path, Hive((@"c:\windows\system32\drivers\hole.sys", "0000" + A1), (@"c:\windows\system32\drivers\nohash.sys", "")));
        var sink = new ListSink();
        var r = new AmcacheParser().Parse(new EvidenceItem { EvidenceId = "EV-X", CaseId = "C", Source = "amcache", SourceType = "amcache", StoredPath = path }, path, sink, default);
        Assert.Equal(2, r.Records);
        var e = sink.Events[0];
        Assert.Equal(("Amcache", @"c:\windows\system32\drivers\hole.sys", A1.ToUpperInvariant(), "hole.sys"), (e.Source, e.Path, e.Hash, e.Process));
        Assert.Equal(@"Amcache.hve\Root\InventoryDriverBinary\c:/windows/system32/drivers/hole.sys", e.Locator);
        Assert.Equal(@"Amcache: driverul hole.sys (Exemplu SRL, versiunea 1.2.3) este în inventarul de drivere, la c:\windows\system32\drivers\hole.sys", e.Summary);
        Assert.Equal(T0, e.Time.Utc!.Value.UtcDateTime);
        Assert.Equal("", sink.Events[1].Hash);
        Assert.Equal("DRIVER-KNOWN-VULNERABLE", Assert.Single(Evaluate(sink.Events).Findings).RuleId);
    }

    [Fact]
    public void The_pipeline_says_the_driver_of_an_imported_Amcache_once_and_the_rule_by_name_stays()
    {
        Directory.CreateDirectory(_dir);
        var hive = Path.Combine(_dir, "Amcache.hve");
        File.WriteAllBytes(hive, Hive((@"c:\windows\system32\drivers\rtcore64.sys", "0000022f7aa4d0f04d594588ae9fa65c90bcc4bda833"), (@"c:\windows\system32\drivers\ndis.sys", "0000" + A1)));
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "drv", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [hive]);
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        var f = Assert.Single(r.Findings, x => x.RuleId.StartsWith("DRIVER-", StringComparison.Ordinal));
        Assert.Equal(("DRIVER-KNOWN-VULNERABLE", Severity.Medium), (f.RuleId, f.Severity));
        Assert.Contains("„RTCore64.sys”", f.Description);
        Assert.NotEmpty(f.Limitations);
        Assert.NotEmpty(f.RecommendedNextSteps);
        Assert.Empty(r.StepsNotEnded);
        output.WriteLine(f.Description);
        output.WriteLine(string.Join(" | ", f.Limitations));

        // the same driver seen by the rule by name (Sigma, a list of its own) and by the fingerprint is one finding
        var loaded = Loaded(@"C:\Windows\System32\drivers\RTCore64.sys", "SHA1=022F7AA4D0F04D594588AE9FA65C90BCC4BDA833");
        var byName = DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules")).Run([loaded], [], _ => []);
        Assert.NotEmpty(byName);
        Assert.Single(Evaluate([loaded], list: () => KnownDrivers.Default).Findings);
    }
}
