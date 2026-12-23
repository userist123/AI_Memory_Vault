using System.Text;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using Xunit.Abstractions;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>The finished demonstration case is built once for the class (the whole pipeline runs).</summary>
public sealed class DemoFixture : IDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "ladfir_demo_case_" + Guid.NewGuid().ToString("N"));
    public InvestigationResult Result { get; }
    public string PdfText { get; }

    public DemoFixture()
    {
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { Result = DemoPackage.Write(Folder); }
        finally { InvestigationReportPdf.TextObserver.Value = null; }
        PdfText = text;
    }

    public void Dispose() => Delete(Folder);

    public static void Delete(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }
}

public sealed class DemoTests(DemoFixture demo, ITestOutputHelper output) : IClassFixture<DemoFixture>
{
    private static readonly IReadOnlyDictionary<string, string> Manifest = new Dictionary<string, string>
    {
         ["Users/operator.demo/NTUSER.DAT"] = "01157177899E19843CE0CB9B3ED9E0F63BF9508AECB2BCDEF5E07B5D1D34CBA8",
         ["documente-recente/5f7b5f1e01b83767.automaticDestinations-ms"] = "72C93F7770ED48BA9E8FB9FE5D0653459DC6F6DE089E25F5778B92654AB4D0AA",
         ["documente-recente/Raport-activitate.lnk"] = "FFF3690184BC6741F8DBBC7A9E103B3EDDC2C1A853E35683C7A54256D71A90CD",
         ["documente-recente/Situatie_lunara.pdf.lnk"] = "CAD2FC78D3CF1B6C4877031BAE386B1472E9330721613622EF89874E06C5DFB8",
         ["jurnal-Security-DATE-SINTETICE.json"] = "A1E11413DA959B9C636457FDE142A42DBCE3C165D6035D79CB3830E727943526",
         ["jurnal-System-DATE-SINTETICE.json"] = "754A3EA727425DB2CD089E55603F9247B95FAACF2BFB908FE2EDD10DAAB8A003",
         ["jurnale-text/ConsoleHost_history.txt"] = "D37160E1677FCCD2742F707C006923E901D88E81B204B4F175EE604075F60BAC",
         ["jurnale-text/PowerShell_transcript.STATIE-DEMO.demo0001.20261111112000.txt"] = "848E90A797411FB5921E82071379789F816A6C4DD69A2E28AB013A76C6A9944C",
         ["jurnale-text/connection_trace.txt"] = "EE885B5C9D56C093C13CE9F8155DA1FC8359E929C2F0006727AC03E3E4C57C6E",
         ["jurnale-text/hosts"] = "FD0000EF35A3B68CBF5A80249202AD943678517DFEF6D0CF15CBE743FCCED037",
         ["jurnale-text/jurnal-usn-volum-C.csv"] = "93F81AEE2B6B9EF2A392C2B447BFF635FEE9ACCC93C6E73FC7BDC3397FDD2444",
         ["jurnale-text/pfirewall.log"] = "EC49DBCEDEB00518F7BBB278596A4D95616A77C6B0B1FC5FC9B85EDFEA5278F7",
         ["jurnale-text/setupapi.dev.log"] = "6CFF111331B77D919DE9352123276C4D60952AF8C421FB1FC7089032F4928CDF",
         ["navigare/History"] = "AFEAA1A7C8A70C55B5757A3B28FF7BB2AFF2882DC52D6C53A2CDAF0A3F1E4AB5",
         ["prefetch/ANYDESK.EXE-1A2B0006.pf"] = "7E69390C7E1CC8E4FD555A05450B5CDC0BBB209E30AE02F1C5B38D8DE31C285F",
         ["prefetch/SINCRONIZARE-DEMO.EXE-1A2B0005.pf"] = "60539AC3E910B2159D4B0370607C8C05970C505CBB0ADCF281B2E818BAC4FC97",
         ["prefetch/SITUATIE_LUNARA.PDF.EXE-1A2B0004.pf"] = "8561183E715EB2D093E9FE08FC4D68850E5385C5F26E6BAD41DF260FE934F8E9",
         ["prefetch/SPLWOW64.EXE-1A2B0002.pf"] = "AB36F135F5D3BE36F866BA111F59C10CD4EF71E29422506E01735579F39F0C53",
         ["prefetch/TIWORKER.EXE-1A2B0003.pf"] = "0F4E870D754A97DEFB3418FD377E960D6FC45C920BE165AB89AB162C727338C7",
         ["prefetch/WINWORD.EXE-1A2B0001.pf"] = "71A6CEAA993C3BDEE673446ABD5C34B4CAFD018C003AF9F8AA7609504580B5BC",
         ["registru-windows/SOFTWARE"] = "E19D1A6ACFE6358B310A54C1EAFBF3DE94791B5335B508C47C27806EF7CA98AB",
         ["registru-windows/SYSTEM"] = "2EBF14B1A1FF8FED8764FCE54A7FB68306D38E35A9BDB99E4B2940A5D18BD4D4",
         ["sarcini-programate/SincronizareDemo"] = "38315114DA0807C3D35F9464EF9DDA90A44CD3297D59AC15773CF6D0C34263A5",
    };

    [Fact]
    public void Every_evidence_file_is_byte_for_byte_the_pinned_one()
    {
        var all = DemoEvidence.Files().Concat(DemoEvents.Files()).ToDictionary(f => f.Key, f => SyntheticCorpus.Sha256(f.Value));
        foreach (var (name, hash) in all.OrderBy(a => a.Key, StringComparer.Ordinal)) output.WriteLine($"        [\"{name}\"] = \"{hash}\",");
        Assert.Equal(Manifest.OrderBy(m => m.Key, StringComparer.Ordinal), all.OrderBy(a => a.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void The_story_is_found_by_the_real_rules()
    {
        foreach (var f in demo.Result.Findings) output.WriteLine($"{f.FindingId} {f.RuleId} {f.Severity} {f.Verification.State} | {f.Title}");
        var high = demo.Result.Findings.Where(f => f.Severity >= Severity.High).Select(f => f.RuleId).Order().ToArray();
        Assert.Equal(["EXEC-DISGUISED-NAME", "EXEC-USERPATH-CORRELATED", "INCIDENT-CHAIN", "PERSIST-TASK", "REMOTE-TOOL-EXECUTED"], high);
        // the rules about removable media are one level lower on a station that is not declared classified, which the demonstration is not
        Assert.All(new[] { "EXEC-FROM-REMOVABLE", "MEDIA-COPY-COMMAND" }, rule => Assert.Equal(Severity.Medium, Assert.Single(demo.Result.Findings, f => f.RuleId == rule).Severity));
        // the task is one finding with both of its views: the creation (Security 4698) and the configuration in the registry
        var task = Assert.Single(demo.Result.Findings, f => f.RuleId.StartsWith("PERSIST-TASK", StringComparison.Ordinal));
        Assert.True(task.SupportingEvidence.Select(e => e.EvidenceId).Distinct().Count() > 1, string.Join(", ", task.SupportingEvidence.Select(e => $"{e.EvidenceId} {e.Locator}")));
        foreach (var rule in new[] { "MEDIA-UNKNOWN", "PERSIST-RUNKEY-USERPATH", "LOG-GAP", "HOSTS-REDIRECT", "MEDIA-AFTER-CONNECT", "MEDIA-FILE-ACTIVITY" })
            Assert.Contains(demo.Result.Findings, f => f.RuleId == rule);
        Assert.Empty(demo.Result.RejectedFindings);
    }

    /// <summary>Tester T5, points 7, 8, 9 and 12: what the demonstration says about one fact.</summary>
    [Fact]
    public void A_fact_is_told_once_and_nothing_in_the_case_is_asked_for()
    {
        var all = demo.Result.Findings;
        var disguised = Assert.Single(all, f => f.RuleId == "EXEC-DISGUISED-NAME");
        Assert.Contains("Numele se termină în „.pdf.exe”", disguised.PlainWhat);
        var media = all.Where(f => f.RuleId.StartsWith("MEDIA-", StringComparison.Ordinal) && f.RuleId is not "MEDIA-USAGE").ToList();
        Assert.DoesNotContain(media, f => f.PlainWhat.StartsWith("a conectat stick-ul", StringComparison.Ordinal));
        Assert.Contains(media, f => f.PlainWhat.Contains("o conectare dovedită, de 37 de minute, pe 10 noiembrie 2026, la ora ", StringComparison.Ordinal));
        var tool = Assert.Single(all, f => f.RuleId == "REMOTE-TOOL-EXECUTED");
        Assert.DoesNotContain(tool.AlternativeExplanations, a => a.Contains("nefolosită", StringComparison.Ordinal) || a.Contains("preinstalat", StringComparison.Ordinal));
        Assert.DoesNotContain(tool.RecommendedNextSteps, x => x.StartsWith("Obțineți jurnalele uneltei", StringComparison.Ordinal));
    }

    [Fact]
    public void Ordinary_activity_is_not_accused()
    {
        var high = demo.Result.Findings.Where(f => f.Severity >= Severity.High).ToList();
        foreach (var ordinary in new[] { "WINWORD", "splwow64", "TiWorker", S.OfficeStick, "DemoPrintHelper", "Raport-activitate", "SecurityHealth", "spoolsv" })
            Assert.DoesNotContain(high, f => (f.Title + " " + f.File + " " + f.Process).Contains(ordinary, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A contradicted finding means the story, or a rule that tells it, is inconsistent: the seller's guide promises there is none.</summary>
    [Fact]
    public void The_story_does_not_contradict_itself()
    {
        var contradicted = demo.Result.Findings.Where(f => f.Verification.State == StandardState.Contradicted).Select(f => $"{f.FindingId} {f.RuleId}: {f.Verification.Reason}").ToList();
        Assert.True(contradicted.Count == 0, string.Join("\n", contradicted));
    }

    /// <summary>A finding names the evidence (code and original name), never a folder on the investigator's computer. (The „Cum verificați” steps name the copy inside the case, relative to it.)</summary>
    [Fact]
    public void No_folder_of_the_investigators_computer_reaches_the_reader()
    {
        var root = demo.Result.Case.Root;
        var forbidden = new[] { root, demo.Folder, Path.GetTempPath().TrimEnd('/', '\\') };
        var texts = demo.Result.Findings.SelectMany(f => new[] { f.Title, f.Description, f.PlainWhat, f.File, f.ClassificationReason, f.Verification.Reason }
                .Concat(f.Limitations).Concat(f.MissingEvidence).Concat(f.RecommendedNextSteps).Concat(f.SupportingEvidence.SelectMany(e => new[] { e.Description, e.Quote }))
                .Select(t => (Where: f.RuleId, Text: t ?? "")))
            .Concat(demo.PdfText.Split('\n').Select(t => (Where: "PDF", Text: t)))
            .Concat(File.ReadLines(Path.Combine(root, "Analysis", "timeline.csv")).Select(t => (Where: "timeline.csv", Text: t)));
        var hits = texts.SelectMany(t => forbidden.Where(x => t.Text.Contains(x, StringComparison.OrdinalIgnoreCase)).Select(_ => $"{t.Where}: {t.Text}")).Distinct().Take(10).ToList();
        Assert.True(hits.Count == 0, string.Join("\n", hits));
    }

    /// <summary>The buyer sees every file of the package: none may name a folder or the computer of whoever made it.</summary>
    [Fact]
    public void No_file_of_the_package_names_the_machine_that_made_it()
    {
        var forbidden = new[] { demo.Folder, Path.GetTempPath().TrimEnd('/', '\\'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar, Environment.MachineName }  // the separator: „/root" alone is also the PDF word „/Root"
            .Where(x => x.Length > 3).ToList();
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(demo.Folder, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            var name = Path.GetRelativePath(demo.Folder, file);
            foreach (var text in new[] { Encoding.UTF8.GetString(bytes), Encoding.Unicode.GetString(bytes) })
                foreach (var x in forbidden)
                    if (text.Replace(@"\\", @"\").IndexOf(x, StringComparison.OrdinalIgnoreCase) is var at and >= 0)
                        hits.Add($"{name} [{x}]: {text.Substring(Math.Max(0, at - 80), Math.Min(160, text.Length - Math.Max(0, at - 80)))}");
        }
        foreach (var x in forbidden) Assert.DoesNotContain(x, demo.PdfText, StringComparison.OrdinalIgnoreCase);
        Assert.True(hits.Count == 0, string.Join("\n", hits.Distinct().Take(15)));
    }

    /// <summary>The page „Jurnale Windows” shows the summary: who, which program and with what command line, as a real record would say.</summary>
    [Fact]
    public void A_log_row_says_who_did_what()
    {
        var rows = demo.Result.Timeline.Where(e => e.Source.StartsWith("EventLog:", StringComparison.Ordinal)).ToList();
        Assert.Equal(DemoEvents.Files().Sum(f => System.Text.Json.JsonSerializer.Deserialize<List<DemoEvent>>(f.Value)!.Count), rows.Count);
        foreach (var e in rows) output.WriteLine(e.Summary);
        var program = Assert.Single(rows, e => e.EventId == "4688" && e.Path == S.Program);
        Assert.Contains($@"{S.Station}\{S.User}", program.Summary);
        Assert.Contains("linia de comandă: \"" + S.Program + "\"", program.Summary);
        Assert.All(rows, e => Assert.Contains("date sintetice", e.Summary));
    }

    /// <summary>The typed history never writes an hour: beside the transcript, which does, the copy to the stick is not „nesigur”, and neither is the chain that holds it (review 2026-12-23).</summary>
    [Fact]
    public void The_copy_to_the_stick_is_as_sure_as_its_dated_proof()
    {
        var copy = Assert.Single(demo.Result.Findings, f => f.RuleId == "MEDIA-COPY-COMMAND");
        Assert.Contains(copy.SupportingEvidence, e => demo.Result.Timeline.Any(t => t.Source == "PsReadLineHistory" && t.EvidenceId == e.EvidenceId && t.Locator == e.Locator));
        Assert.Equal((StandardState.Supported, Confidence.High), (copy.Verification.State, copy.Confidence));
        Assert.Equal(StandardState.Supported, Assert.Single(demo.Result.Findings, f => f.RuleId == "INCIDENT-CHAIN").Verification.State);
        // the sentence of the finding, not its title (P3-11)
        Assert.Matches(@"(?m)^• Posibil: pe 11 noiembrie 2026, la ora 11:20, [^\n]+Proiect-Demo[^\n]+copie-demo\.zip”[^\n]* \(F-0020\)\.$", demo.PdfText);
        Assert.DoesNotContain("Posibil: comandă de arhivare", demo.PdfText);
        Assert.DoesNotContain("Posibil, dar nesigur", demo.PdfText);
    }

    /// <summary>The user's registry holds the mount of both sticks: the report names the profile and never says that no profile mounted them (tester T5, point 3).</summary>
    [Fact]
    public void The_profile_that_mounted_the_sticks_is_named_from_the_registry()
    {
        Assert.Contains(demo.Result.Timeline, e => e.Source == "MountPoints2" && e.Fields.GetValueOrDefault("Account") == S.User);
        var usage = demo.Result.Findings.Where(f => f.RuleId == "MEDIA-USAGE").ToList();
        Assert.Equal(2, usage.Count);
        Assert.All(usage, f => Assert.Contains($"numai „{S.User}” a montat acest volum", f.Description));
        Assert.DoesNotContain("Nu există niciun profil", demo.PdfText);
        Assert.DoesNotContain("profil necunoscut", demo.PdfText);
    }

    /// <summary>What the seller reads out must be what the buyer sees.</summary>
    private static string Guide()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "vanzare", "GHID_DEMONSTRATIE.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "docs", "vanzare", "GHID_DEMONSTRATIE.md"));
    }

    [Fact]
    public void The_numbers_in_the_sellers_guide_are_those_of_the_package()
    {
        var guide = Guide();
        var found = demo.Result.Findings;
        int In(StandardState s) => found.Count(f => f.Verification.State == s);
        var verdict = string.Join(", ", RoText.Count(In(StandardState.Verified), "coroborată", "coroborate"), RoText.Count(In(StandardState.Supported), "susținută", "susținute"),
            RoText.Count(In(StandardState.Unproven), "nedemonstrată", "nedemonstrate"));
        Assert.Equal(0, In(StandardState.Unknown));   // the report leaves out a state that no finding has, and the guide says that there is none
        Assert.Contains(verdict, demo.PdfText);
        Assert.Contains(verdict, guide);
        Assert.Contains($"{RoText.CountFem(found.Count, "constatare", "constatări")}, dintre care {found.Count(f => f.Severity >= Severity.High)} de severitate ridicată", guide);
        Assert.Contains($"se vor importa {DemoEvidence.Files().Count} de fișiere", guide);
        Assert.Contains($"are {demo.Result.Timeline.Count(e => e.Source.StartsWith("EventLog:", StringComparison.Ordinal))} rânduri", guide);
        var mistakes = System.Text.RegularExpressions.Regex.Match(demo.PdfText, @"De explicat sau de îndreptat: (\d+)").Groups[1].Value;
        Assert.Contains($"„{InvestigationReportText.MistakesHeading}” ({mistakes})", guide);
    }

    [Fact]
    public void Custody_names_the_demonstration_operator()
    {
        Assert.Contains(DemoCase.Operator, File.ReadAllText(demo.Result.Case.CustodyJsonlPath));
        Assert.DoesNotContain("(neautentificat)", demo.PdfText);
        Assert.DoesNotContain("(neautentificat)", File.ReadAllText(demo.Result.Case.CustodyJsonlPath));
        Assert.False(Directory.Exists(Path.Combine(demo.Folder, "autentificare-demonstrativa")));
    }

    [Fact]
    public void Every_file_is_read_by_a_parser_and_none_fails()
    {
        foreach (var p in demo.Result.Parsing) output.WriteLine($"{p.EvidenceId} {p.Parser} {p.Status} {p.Records}");
        Assert.DoesNotContain(demo.Result.Parsing, p => p.Status is EvidenceStatus.Failed or EvidenceStatus.Partial or EvidenceStatus.SkippedByDesign);
        Assert.DoesNotContain(demo.Result.Gaps, g => g.Status == EvidenceStatus.Failed || g.Reason.Contains("nk record", StringComparison.Ordinal));
    }

    [Fact]
    public void The_marking_is_in_every_output()
    {
        var info = demo.Result.Case.Info;
        foreach (var text in new[] { info.Name, info.Investigator, info.Os, info.Scope.Purpose, info.Scope.Approver, string.Join(" ", info.Scope.SystemsInScope) })
            Assert.Contains("date sintetice", text);
        Assert.StartsWith("Raport de investigație — " + S.Marking, demo.PdfText[demo.PdfText.IndexOf("Raport de investigație", StringComparison.Ordinal)..]);
        Assert.Contains("DATE SINTETICE", DemoPackage.Note);
        Assert.Contains("DATE-SINTETICE", string.Join(" ", DemoEvents.Files().Keys));
        Assert.True(new FileInfo(Path.Combine(demo.Folder, DemoPackage.ReportName)).Length > 10_000);
    }

    [Fact]
    public void No_address_name_or_attack_command_belongs_to_the_real_world()
    {
        foreach (var (name, bytes) in DemoEvidence.Files().Concat(DemoEvents.Files()))
        {
            var text = Encoding.Latin1.GetString(bytes) + "\n" + Encoding.Unicode.GetString(bytes);
            foreach (var forbidden in new[] { "-enc", "-EncodedCommand", "IEX(", "Invoke-Expression", "DownloadString", "vssadmin", "wevtutil", "mimikatz", "EICAR", "-ExecutionPolicy Bypass" })
                Assert.False(text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"{name}: {forbidden}");
            foreach (System.Text.RegularExpressions.Match url in System.Text.RegularExpressions.Regex.Matches(text, @"https?://([A-Za-z0-9.\-]+)"))
                Assert.True(url.Groups[1].Value.EndsWith(".example", StringComparison.Ordinal) || url.Groups[1].Value == "schemas.microsoft.com", $"{name}: {url.Value}");
            Assert.False(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase), name);
            Assert.False(bytes.Length > 1 && bytes[0] == 'M' && bytes[1] == 'Z', name);
        }
    }

    /// <summary>The seller's own path: the folder is scanned and imported by the application's code, then analysed by the shipped parsers only.</summary>
    [Fact]
    public void The_real_import_path_accepts_and_reads_every_evidence_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ladfir_demo_import_" + Guid.NewGuid().ToString("N"));
        try
        {
            var probe = Path.Combine(dir, "probe");
            DemoEvidence.Write(probe);
            var scan = IncomingEvidence.Scan(probe);
            Assert.Empty(scan.Problems);
            Assert.Equal(DemoEvidence.Files().Count, scan.Importable.Count);
            using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
            var ws = InvestigationPipeline.NewCase(Path.Combine(dir, "cases"), S.Marking, DemoCase.Scope);
            var items = InvestigationPipeline.Import(ws, scan.Importable, scan.Importable.ToDictionary(f => f, _ => DemoCase.Zone));
            var r = new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: DemoCase.Zone);
            output.WriteLine(scan.Summary);
            foreach (var f in scan.Families) output.WriteLine(f.Text);
            foreach (var i in items) output.WriteLine($"{Path.GetFileName(i.StoredPath)} = {i.SourceType}");
            foreach (var f in r.Findings) output.WriteLine($"{f.FindingId} {f.RuleId} {f.Severity} {f.Verification.State} | {f.Title}");
            Assert.DoesNotContain(r.Parsing, p => p.Status is EvidenceStatus.Failed or EvidenceStatus.Partial or EvidenceStatus.SkippedByDesign);
            Assert.Equal(items.Select(i => i.EvidenceId).Order(), r.Parsing.Select(p => p.EvidenceId).Distinct().Order());
            foreach (var rule in new[] { "EXEC-FROM-REMOVABLE", "MEDIA-UNKNOWN", "PERSIST-RUNKEY-USERPATH", "PERSIST-TASK-CONFIG", "REMOTE-TOOL-EXECUTED", "HOSTS-REDIRECT" })
                Assert.Contains(r.Findings, f => f.RuleId == rule);
            Assert.DoesNotContain(r.Findings, f => f.Severity >= Severity.High && f.Title.Contains(S.OfficeStick, StringComparison.Ordinal));
            Assert.Contains($"{RoText.CountFem(r.Findings.Count, "constatare", "constatări")}, față de {demo.Result.Findings.Count}", Guide());
        }
        finally { DemoFixture.Delete(dir); }
    }

    [Fact]
    public void The_finished_case_opens_from_another_folder_without_read_only_reasons()
    {
        var copy = Path.Combine(Path.GetTempPath(), "ladfir_demo_copy_" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = demo.Result.Case.Root;
            foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(copy, Path.GetRelativePath(source, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
            var loaded = CaseLoader.Open(copy);
            Assert.True(loaded.Opened, loaded.RefusedReason);
            var c = loaded.Case!;
            foreach (var n in c.Notes) output.WriteLine("NOTE " + n);
            output.WriteLine("RECHECK " + c.Recheck!.Summary);
            Assert.False(c.ReadOnly, string.Join("; ", c.ReadOnlyReasons));
            Assert.Equal(LogAnalyzer.Dfir.Case.RecheckVerdict.Valid, c.Recheck.Verdict);
            Assert.Equal(demo.Result.Findings.Count, c.Result.Findings.Count);
            Assert.Equal(demo.Result.Timeline.Count, c.Result.Timeline.Count);
        }
        finally { DemoFixture.Delete(copy); }
    }

    /// <summary>CI makes the seller's package with this: set LA_DEMO_OUT to an empty folder. Without it the test does nothing.
    /// On Windows, from the workspace folder: Set-TimeZone -Id 'GTB Standard Time'; $env:LA_DEMO_OUT = 'C:\Demo';
    /// dotnet test LogAnalyzer.Dfir.Tests/LogAnalyzer.Dfir.Tests.csproj -c Release --filter "FullyQualifiedName~Demo.DemoTests.Writes_the_package"
    /// The package is for the seller and never goes into a customer package.</summary>
    [Fact]
    public void Writes_the_package_when_LA_DEMO_OUT_is_set()
    {
        if (Environment.GetEnvironmentVariable("LA_DEMO_OUT") is not { Length: > 0 } target) return;
        DemoPackage.Write(Path.GetFullPath(target));
        Assert.True(File.Exists(Path.Combine(target, DemoPackage.NoteName)));
    }
}
