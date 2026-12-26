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
        "{\"commit\":\"" + commit + "\",\"date\":\"" + date + "\",\"vulnerable\":{" + vulnerable + "},\"vulnerableUnverified\":{" + vulnerableUnverified + "},\"malicious\":{" + malicious + "},\"maliciousUnverified\":{}," +
        "\"vulnerableDescribedMalicious\":{},\"vulnerableDescribedLegitimate\":{},\"maliciousDescribedVulnerable\":{},\"maliciousDescribedLegitimate\":{}}";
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
        Assert.Equal(("RTCore64.sys", KnownDriverKind.Vulnerable, KnownDriverKind.Vulnerable, true), (driver.Name, driver.Kind, driver.ListedAs, driver.Verified));
        Assert.Same(driver, list.Find("D21ABA58222930CB75946A0FB72B4ADC96DE583D3F7D8DC13829B804EB877257"));
        Assert.Equal(KnownDriverKind.Malicious, list.Find("a3ed5cbfbc17b58243289f3cf575bf04be49591d")!.Kind);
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
        Assert.Contains("nu un produs cu o greșeală", bad.Description);
        Assert.Contains("produs legitim cu o greșeală", r.Findings[1].Description);
        output.WriteLine(bad.Description);
    }

    // ------------------------------------------------------------------ the kind of a driver (review R28)

    /// <summary>The shipped list, one file of each corrected entry: the project files them under one category, its own description says something else.</summary>
    [Theory]
    [InlineData("8da085332782708d8767bcace5327a6ec7283c17cfb85e40b03cd2323a90ddc2", "WinDivert.sys", "captează și filtrează traficul de rețea")]   // WinDivert 2.2, 64-bit, two builds, and 32-bit
    [InlineData("2f43f4251be4d72dd56c91bf6cce475d379eb9ba6c4dda2be3022ea633d5e807", "WinDivert.sys", "captează și filtrează traficul de rețea")]
    [InlineData("8248306bcc5fae20fd4f3d5c44f962c85cddbe020b34a1799350ce2034154b7d", "WinDivert.sys", "captează și filtrează traficul de rețea")]
    [InlineData("18c909a2b8c5e16821d6ef908f56881aa0ecceeaccb5fa1e54995935fcfd12f7", "gmer64.sys", "caută programe ascunse (rootkit)")]
    [InlineData("0052aa88e42055a2eed5ddd17c3499c692360155e5e031a211edfcef577acce3", "gmer64.sys", "caută programe ascunse (rootkit)")]
    [InlineData("e9fda504c9bdbe785c55a279ebb27e31783155570ab0c242e1de5bf79fbca6ed", "tm_filter.sys", "înregistrează tastele apăsate și ecranul, pentru supravegherea calculatorului")]
    [InlineData("2cea1a8d5d23a5ed2c2ac2a0c7c0d95da516aa355224cc707f86de8ade5880ef", "tmfsdrv2.sys", "înregistrează tastele apăsate și ecranul, pentru supravegherea calculatorului")]
    public void The_driver_of_an_honest_program_is_never_told_as_that_of_an_attacker(string sha256, string name, string does)
    {
        var f = Assert.Single(Evaluate([Loaded(@"C:\ProgramData\Kit\" + name, "SHA256=" + sha256)], list: () => KnownDrivers.Parse(ShippedData.ReadEmbedded(KnownDrivers.FileName))).Findings);
        output.WriteLine(f.PlainWhat);
        output.WriteLine(f.Description);
        Assert.Equal(("DRIVER-KNOWN-DUAL-USE", Severity.Medium, "", "Driver legitim, folosit și de atacatori: " + name), (f.RuleId, f.Severity, f.MitreTechniqueId, f.Title));
        Assert.Equal($"Windows a încărcat driverul „{name}”, care are amprenta unuia legitim, folosit și de atacatori ({does}; lista LOLDrivers din 18 decembrie 2026)", f.PlainWhat);
        Assert.Contains("Descrierea din listă arată însă un driver legitim, al unui program care " + does, f.Description);
        Assert.Contains("Contează cine l-a pus pe stație și cu ce program.", f.Description);
        // what records the keys and the screen is never told as nothing (review R37-2)
        bool watches = does.StartsWith("înregistrează tastele", StringComparison.Ordinal);
        Assert.Equal(!watches, f.Description.Contains("nu arată singur nimic rău"));
        Assert.Equal(watches, f.Description.Contains("care poate înregistra parole și texte din documente") && f.Description.Contains("Dacă nu a fost aprobat în scris, anunțați imediat structura de securitate."));
        foreach (var text in new List<string>([f.Title, f.PlainWhat, f.Description, .. f.AlternativeExplanations]))
        {
            Assert.DoesNotContain("cu o greșeală", text);
            Assert.DoesNotContain("cunoscut ca rău intenționat", text);
        }
    }

    [Theory]
    [InlineData("1e42c8cb410a7ed653cfe62bbd8cf191f31a47337fe1ffcc35232d03f2da05ef")]   // ABYSSWORKER (Medusa ransomware), six files
    [InlineData("6a2a0f9c56ee9bf7b62e1d4e1929d13046cd78a93d8c607fe4728cc5b1e8d050")]
    [InlineData("c619a7fbb27940428b80129e0fa2d976fce52f93ab37667d2ca01330c6c561a5")]
    [InlineData("d51d00127ddd4551fb1eafe14255715014944ad4c60eabb9e568c3ff98ff4a2e")]
    [InlineData("b2ff9ef50ae037bb003d7157ea8da008a48f715a78c644b5f027b070bf5eb049")]
    [InlineData("c5400ae731464079590aad494bcf2e0799bb4281ea49baa9580ab2f1ee207861")]
    [InlineData("05f8f514d1367aca856564af5443a75f47d22a30ce63f0b024a41e6b9553a527")]   // the EDR killers described by Sophos
    [InlineData("efb642ad3fab4a2e6cb4de829b60e04dd0d9ae7c2b4cf544de28c38f978b4136")]
    [InlineData("927e3aef03a8355d236230cace376b3023480a40c5ac08453c07dab343dd1f11")]
    [InlineData("274340f7185a0cc047d82ecfb2cce5bd18764ee558b5227894565c2f9fe9f6ab")]
    [InlineData("0ae8d1dd56a8a000ced74a627052933d2e9bff31d251de185b3c0c5fc94a44db")]   // Chaos-Rootkit
    [InlineData("bdc73f752c1353d41e877d8bf42a1c53f0bba7d6f52348aaef60e06f4d3087d0")]
    [InlineData("b2247e68386c1bdfd48687105c3728ebbad672daffa91b57845b4e49693ffd71")]   // DcProtect, „a set of rootkits”
    [InlineData("70c9f9e8dcbba700e0fc20e6ae9b4c5df98326cf212ac8794fc8ee9a46e948c4")]   // dropped by the tools of Black Basta
    public void A_driver_whose_own_description_says_malware_is_never_told_as_a_product_with_a_fault(string sha256)
    {
        var f = Assert.Single(Evaluate([Loaded(@"C:\ProgramData\Kit\a.sys", "SHA256=" + sha256)], list: () => KnownDrivers.Parse(ShippedData.ReadEmbedded(KnownDrivers.FileName))).Findings);
        output.WriteLine(f.Description);
        Assert.Equal(("DRIVER-KNOWN-MALICIOUS", Severity.High), (f.RuleId, f.Severity));
        Assert.Contains(", la driverele vulnerabile, ", f.Description);   // where the list keeps it: who opens the list finds it there
        Assert.Contains("Descrierea din listă arată însă un fișier rău intenționat sau adus de uneltele unor atacatori; aici este socotit după descriere.", f.Description);
        Assert.Contains("Numele lui poate fi al unui produs cunoscut, copiat de atacatori: contează amprenta, nu numele.", f.Description);
        Assert.DoesNotContain("de obicei un produs legitim", f.Description);
    }

    [Fact]
    public void A_driver_of_a_game_with_a_hole_is_vulnerable_and_the_text_says_where_the_list_keeps_it()
    {
        var f = Assert.Single(Evaluate([Loaded(@"C:\ProgramData\Kit\wfshbr64.sys", "SHA256=b8807e365be2813b7eccd2e4c49afb0d1e131086715638b7a6307cd7d7e9556c")], list: () => KnownDrivers.Parse(ShippedData.ReadEmbedded(KnownDrivers.FileName))).Findings);
        Assert.Equal(("DRIVER-KNOWN-VULNERABLE", Severity.Medium), (f.RuleId, f.Severity));
        Assert.Contains(", la driverele rău intenționate, ", f.Description);
        Assert.Contains("Descrierea din listă arată însă o greșeală a driverului, nu o folosire de către atacatori; aici este socotit după descriere.", f.Description);
    }

    [Fact]
    public void The_text_of_a_vulnerable_driver_says_who_can_use_the_fault_and_how_a_file_of_Windows_is_repaired()
    {
        // afd.sys of Windows 11 22H2, as Windows installs it: nobody can uninstall it
        var f = Assert.Single(Evaluate([Loaded(@"C:\Windows\System32\drivers\afd.sys", "SHA256=ebf6be42d39fd5d9361afa43479f883ff8eba97d72f313ece289f78cb51c22f2")], list: () => KnownDrivers.Parse(ShippedData.ReadEmbedded(KnownDrivers.FileName))).Findings);
        Assert.Contains("se poate folosi cine are deja drepturi de administrator, iar la unele drivere și un cont obișnuit", f.Description);
        Assert.Contains("Dacă fișierul este o componentă Windows, greșeala se repară prin instalarea actualizărilor Windows, nu prin dezinstalare; pe o stație izolată, administratorul le instalează de pe un suport aprobat.", f.Description);
        var rule = RuleContracts.All.Single(c => c.RuleId == "DRIVER-KNOWN-VULNERABLE");
        Assert.Contains("iar la unele drivere și un cont obișnuit", rule.Meaning);
        // the first step is the one on the first page of the report, the table is for a finding without steps
        foreach (var action in new[] { rule.NextSteps[0], OwnerActions.ForRule("DRIVER-KNOWN-VULNERABLE")! })
        {
            Assert.Contains("componentă Windows", action);
            Assert.Contains("actualizăril", action);
            Assert.Contains("suport aprobat", action);
            Assert.Contains("administrator", action);
        }
    }

    [Fact]
    public void For_a_malicious_driver_the_evidence_is_kept_before_anything_is_changed()
    {
        var rule = RuleContracts.All.Single(c => c.RuleId == "DRIVER-KNOWN-MALICIOUS");
        foreach (var action in new[] { rule.NextSteps[0], OwnerActions.ForRule("DRIVER-KNOWN-MALICIOUS")! })
        {
            Assert.StartsWith("Nu ștergeți și nu dezinstalați nimic până când un specialist nu a păstrat o copie a fișierului și a cazului", action);
            Assert.DoesNotMatch("(?<!nu )(?<!Nu )dezinstalați", action);
        }
        var bad = Assert.Single(Evaluate([Loaded(@"C:\a\x.sys", "SHA256=" + B2)]).Findings);
        Assert.Contains("Un test de securitate aprobat", string.Join(" ", bad.AlternativeExplanations));   // almost half of the malicious files are builds of one tool of such tests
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
        foreach (var id in new[] { "DRIVER-KNOWN-VULNERABLE", "DRIVER-KNOWN-MALICIOUS", "DRIVER-KNOWN-DUAL-USE" })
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
