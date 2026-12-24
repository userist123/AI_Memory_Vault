using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 9, A3: the investigation report as a document.</summary>
public sealed class Wave9A3Tests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-w9a3-").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_root, true);
    }

    private string Print(InvestigationResult r, LogAnalyzer.Dfir.Privacy.PiiMasker? masker = null)
    {
        string text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { InvestigationReportPdf.Write(r, Path.Combine(_root, "r.pdf"), "Investigator", masker: masker); }
        finally { InvestigationReportPdf.TextObserver.Value = null; }
        return text;
    }

    private InvestigationResult Case(int findings, string id = "W9A3")
    {
        var ws = LogAnalyzer.Dfir.Case.CaseWorkspace.Create(Path.Combine(_root, "case"), new CaseInfo { CaseId = id, Name = "Test", Host = "LAB-PC", Timezone = "UTC", Scope = TestScopes.Valid() });
        var src = Path.Combine(_root, "proba.bin");
        File.WriteAllText(src, "x");
        InvestigationPipeline.Import(ws, [src]);
        var item = ws.LoadEvidence()[0];
        var r = new InvestigationResult { Case = ws };
        for (int i = 1; i <= findings; i++)
        {
            var f = new Finding
            {
                FindingId = $"F-{2000 + i}", RuleId = "TEST-RULE", Title = $"Titlu {i}", Description = "d", Severity = Severity.High, Classification = Classification.Direct,
                Confidence = Confidence.High, ClassificationReason = $"motiv {i}", FirstSeenUtc = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero).AddMinutes(i),
                SupportingEvidence = [new EvidenceRef(item.EvidenceId, $"line={i}", "rând", item.Sha256)],
            };
            f.ContradictingEvidence.Add($"contradicția numărul {i};");
            f.Limitations.Add($"limita proprie {i};");
            r.Findings.Add(f);
        }
        return r;
    }

    [Fact]
    public void Beyond_fifty_groups_every_contradiction_and_limit_is_still_printed()
    {
        var text = Print(Case(70));
        for (int i = 1; i <= 70; i++)
        {
            Assert.Contains($"contradicția numărul {i};", text);
            Assert.Contains($"limita proprie {i};", text);
            Assert.Contains($"Pentru specialiști: F-{2000 + i} ·", text);   // the card the checklist points to
        }
        Assert.DoesNotContain("nu sunt afișate aici în întregime", text);
    }

    [Fact]
    public void Four_hundred_findings_report_is_produced()
    {
        var r = Case(400);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Print(r);
        sw.Stop();
        var pdf = File.ReadAllBytes(Path.Combine(_root, "r.pdf"));
        var pages = System.Text.RegularExpressions.Regex.Matches(System.Text.Encoding.Latin1.GetString(pdf), @"/Type\s*/Page[^s]").Count;
        output.WriteLine($"400 findings: {pages} pages, {sw.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>One locator of every form the parsers and the audits write.</summary>
    internal static readonly (string Locator, string SourceType)[] Locators =
    [
        (@"SYSTEM\MountedDevices, valoarea \??\Volume{D3000000-0000-4000-8000-000000000001}", "system_hive"),
        (@"SYSTEM\MountedDevices, valoarea \DosDevices\E:", "system_hive"),
        (@"SYSTEM\ControlSet001\Enum\USBSTOR\Disk&Ven_Demo&Prod_Stick&Rev_1.00\DEMOSTICK0001&0\Properties\{83da6326-97a6-4088-9453-a1923f573b29}\0064", "system_hive"),
        (@"SYSTEM\ControlSet001\Enum\USBSTOR\Disk&Ven_Demo&Prod_Stick&Rev_1.00\DEMOSTICK0001&0", "system_hive"),
        (@"SYSTEM\ControlSet001\Services\Spooler", "system_hive"),
        (@"SYSTEM\ControlSet001\Services\bam\...\S-1-5-21-1-2-3-1001\\Device\HarddiskVolume2\a b.exe", "system_hive"),
        (@"SYSTEM\ControlSet001\Control\Session Manager\AppCompatCache #3", "system_hive"),
        (@"SYSTEM\ControlSet001\Control\Lsa\RunAsPPL", "system_hive"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\Userinit", "software_hive"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\My Task", "software_hive"),
        (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tasks\{11111111-2222-3333-4444-555555555555}", "software_hive"),
        (@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count\R:\Fvghngvr_yhanen.cqs.rkr", "ntuser_hive"),
        (@"UsrClass\Local Settings\Software\Microsoft\Windows\Shell\MuiCache\C:\Program Files\a's (x), $y\app.exe.FriendlyAppName", "usrclass_hive"),
        (@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\{d3000000-0000-4000-8000-000000000001}", "ntuser_hive"),
        (@"NTUSER\Software\Microsoft\Office\16.0\Word\File MRU\Item 1", "ntuser_hive"),
        (@"Amcache.hve\Root\InventoryApplicationFile\evil.exe|1234", "amcache"),
        ("EventRecordID=7", "evtx"), ("RecordID 7", "evtx"), ("a.pf#run0", "prefetch"), ("Services[a'b\"c]", "live_snapshot"), ("Tasks[\\A B]", "live_snapshot"), ("Processes[pid=4]", "live_snapshot"),
        ("WmiSubscriptions[f'->c]", "live_snapshot"), ("Startup[C:\\Users\\user\\Start Menu\\a.lnk]", "live_snapshot"), ("Autoruns[x]", "live_snapshot"),
        ("auditpol:{0CCE9215-69AE-11D9-BED3-505054503030}", "auditpol_csv"), ("LocalAccounts[Guest]", "local_accounts_json"), ("BitLockerVolume[C:]", "bitlocker_volumes_json"),
        ("LocalAdministrators[LAB-PC\\user]", "local_accounts_json"), ("line=3", "hosts_file"), ("MS-SHLLINK", "lnk"),
    ];

    internal static IReadOnlyList<VerificationStep> StepsOf(string locator, string sourceType) =>
        ManualVerification.For(new EvidenceRef("E-0001", locator, "d", "ab", "q"), new EvidenceItem { EvidenceId = "E-0001", CaseId = "c", Source = "s", StoredPath = "Raw/a b's/SYSTEM", SourceType = sourceType, Sha256 = "AB" });

    [Fact]
    public void The_offline_registry_check_is_one_step_that_loads_queries_and_unloads()
    {
        foreach (var (locator, type) in Locators)
        {
            var steps = StepsOf(locator, type);
            var loads = steps.Where(x => x.IsCommand && x.Action.Contains(@"LA_VERIFY", StringComparison.Ordinal)).ToList();
            Assert.All(loads, x => { Assert.Contains("reg load ", x.Action); Assert.Contains("reg query ", x.Action); Assert.Contains("reg unload ", x.Action); });
            // the step survives the cut the report makes (the first three)
            if (loads.Count > 0) Assert.Contains(loads[0], steps.Take(3));
        }
    }

    [Theory]
    [InlineData(@"SYSTEM\MountedDevices, valoarea \??\Volume{D3000000-0000-4000-8000-000000000001}", @"reg query ""HKLM\SYSTEM\MountedDevices"" /v ""\??\Volume{D3000000-0000-4000-8000-000000000001}""")]
    [InlineData(@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count\R:\a.rkr", @"reg query ""HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"" /v ""R:\a.rkr""")]
    [InlineData(@"SYSTEM\ControlSet001\Enum\USBSTOR\Disk\X&0\Properties\{83da6326-97a6-4088-9453-a1923f573b29}\0064", @"reg query ""HKLM\SYSTEM\ControlSet001\Enum\USBSTOR\Disk\X&0\Properties\{83da6326-97a6-4088-9453-a1923f573b29}\0064""")]
    public void The_key_and_the_value_name_are_told_apart(string locator, string command) => Assert.Equal(command, StepsOf(locator, "system_hive")[0].Action);

    [Fact]
    public void The_masked_demonstration_contains_no_serial_station_or_account()
    {
        var folder = Path.Combine(_root, "demo");
        var r = Demo.DemoPackage.Write(folder);
        var masker = LogAnalyzer.Dfir.Privacy.PiiMasker.FromTimeline(r.Timeline, r.Case.Info.Host, r.Case.Info.User);
        string text = "", footer = "";
        LogAnalyzer.Dfir.Windows.Audit.ReportFooter.Observer.Value = (_, t) => footer = t;
        try { text = Print(r, masker); }
        finally { LogAnalyzer.Dfir.Windows.Audit.ReportFooter.Observer.Value = null; }
        var csv = string.Join("\n", r.Timeline.Select(masker.Mask).Select(e => string.Join(";", e.Host, e.User, e.Path, e.Summary, e.Locator, string.Join(";", e.Fields.Values))));
        foreach (var secret in new[] { "DEMOSTICK", "STATIE-DEMO", "operator.demo", "bcrengbe", "DE409999", "DE400001", "DE400C00" })
        {
            foreach (var (name, whole) in new[] { ("pdf", text), ("footer", footer), ("csv", csv) })
            {
                var left = whole.Split('\n').Where(l => l.Contains(secret, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
                Assert.True(left.Count == 0, $"{name}: {secret}: {string.Join(" | ", left)}");
            }
        }
        Assert.Contains("Raport mascat:", text);
        // one value, one pseudonym, with and without the port suffix
        Assert.Equal(masker.Mask("DEMOSTICK0001") + "&0", masker.Mask("DEMOSTICK0001&0"));
    }

    [Fact]
    public void An_unreadable_procedure_profile_is_said_and_is_not_no_profile()
    {
        var ws = Case(0).Case;
        var profile = Path.Combine(_root, "profile.json");
        File.WriteAllText(profile, "{ not a profile");
        var r = new InvestigationPipeline { ProfilePath = profile }.Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Contains(r.Gaps, g => g.Artifact == "Profil de proceduri" && g.Reason.Contains("nu a putut fi citit"));
        var text = Print(r);
        Assert.DoesNotContain("niciun profil", text);
        Assert.Contains("Profil de proceduri: profilul nu a putut fi citit", text);
        var firstPage = text[text.IndexOf("Ce nu s-a putut verifica", StringComparison.Ordinal)..text.IndexOf("Ce înseamnă pentru dumneavoastră", StringComparison.Ordinal)];
        Assert.Contains("profilul de proceduri nu a putut fi citit", firstPage);
        Assert.Equal("nu se potrivește: profilul nu a putut fi citit, deci nu se poate arăta dacă schimbarea a fost planificată",
            ProfileUnread.Say("nu se potrivește: nu există profil de procedură care să arate dacă schimbarea a fost planificată"));
    }

    private static List<string> Limits(string channel, string locator, params string[] parsers)
    {
        var f = new Finding { FindingId = "F-1", RuleId = "TEST-RULE", Title = "t", Description = "d", SupportingEvidence = [new EvidenceRef("E-1", locator, "d", Channel: channel)] };
        return LogAnalyzer.Dfir.Analysis.FindingContract.Enrich([f], new LogAnalyzer.Dfir.Analysis.FindingContractContext { ParsersOf = _ => parsers }).Single().Limitations;
    }

    [Fact]
    public void Parser_limits_are_those_of_the_artifact_the_evidence_comes_from()
    {
        var setting = string.Join("\n", Limits("Registry", @"SYSTEM\ControlSet001\Control\Lsa\RunAsPPL", "ServicesParser", "SystemHiveExecutionParser", "UsbDevicesParser"));
        Assert.DoesNotContain("serviciul a pornit", setting);
        Assert.DoesNotContain("ShimCache", setting);
        var assist = string.Join("\n", Limits("UserAssist", @"NTUSER\Software\x", "UserHiveParser"));
        Assert.Contains("linia de comandă", assist);
        Assert.DoesNotContain("RecentDocs", assist);
        Assert.DoesNotContain("ShellBag", assist);
        // nothing that applies is lost
        Assert.Contains("serviciul a pornit", string.Join("\n", Limits("Registry", @"SYSTEM\ControlSet001\Services\x", "ServicesParser")));
        Assert.Contains("RecentDocs", string.Join("\n", Limits("RecentDocs", @"NTUSER\x", "UserHiveParser")));
        Assert.Contains("RecentDocs", string.Join("\n", Limits("", @"NTUSER\x", "UserHiveParser")));
    }

    [Fact]
    public void Times_sources_and_counts_are_said_in_the_readers_words()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
        using var clock = LogAnalyzer.Dfir.Language.CaseClock.Use(zone);
        var check = new LogAnalyzer.Dfir.Case.PreReportCheck(3, 0, 0, 0, true, false, new DateTimeOffset(2026, 12, 22, 13, 58, 0, TimeSpan.Zero), "caz X");
        Assert.Contains(LogAnalyzer.Dfir.Language.CaseClock.At(check.AtUtc), check.Line);
        Assert.DoesNotContain("13:58 UTC, ", check.Line);
        Assert.Equal("jurnalul AnyDesk", LogAnalyzer.Verification.ArtifactKinds.FamilyLabel("Artifact:AnyDeskConnectionTrace"));
        Assert.Equal("scurtătura LNK", LogAnalyzer.Verification.ArtifactKinds.FamilyLabel("LNK"));
        Assert.Equal("definiția activității planificate", LogAnalyzer.Verification.ArtifactKinds.FamilyLabel("ScheduledTask"));
        Assert.DoesNotContain("Intern", LogAnalyzer.Verification.ArtifactKinds.FamilyLabel("Artifact:InternNou"));
        Assert.All(InvestigationReportText.IdentityLines(new LogAnalyzer.Dfir.Identity.IdentityReport { Identities = [new() { Key = "k", Sid = "S" }] }, null),
            l => Assert.DoesNotMatch(@"(?<![\d.,])0 ", l.Text));
        Assert.StartsWith("Liste", LogAnalyzer.Dfir.Windows.Audit.ReportFooter.ProvenanceFor(zone)[1]);
        Assert.Contains(" · liste de detecție", LogAnalyzer.Dfir.Windows.Audit.ReportFooter.ShortLine(zone));

        var f = new Finding
        {
            FindingId = "F-1", RuleId = "R", Title = "t", Description = "d", FirstSeenUtc = check.AtUtc,
            SupportingEvidence = [new EvidenceRef("E-1", "a", "d"), new EvidenceRef("E-1", "b", "d", TimeSource: "Registry LastWrite (cheie)")],
        };
        var lines = string.Join("\n", InvestigationReportText.MistakeBlockOf(f, zone, _ => []).Lines);
        Assert.Contains("sursa orei: ultima scriere a cheii de registru", lines);
        Assert.DoesNotContain("Necunoscut", lines);
        var rule = new LogAnalyzer.Dfir.Detection.DetectionRule("r1", "1", LogAnalyzer.Dfir.Detection.DetectionKind.Sigma, "R", "ab", "r.yml", "", "high", "");
        var hit = new LogAnalyzer.Dfir.Detection.DetectionResult("r1", "1", "ab", LogAnalyzer.Dfir.Detection.DetectionKind.Sigma, "R", "E-1", "row=1", "ab", "m", Classification.Direct, Confidence.High, "x", check.AtUtc);
        var block = string.Join("\n", InvestigationReportText.RuleMistakeBlockOf(new(hit, rule, 1, check.AtUtc), zone, null, null, _ => []).Lines);
        Assert.Contains("nivelul regulii: ridicat", block);
    }
}
