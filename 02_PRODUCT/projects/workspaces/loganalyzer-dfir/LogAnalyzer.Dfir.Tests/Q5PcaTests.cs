using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Graph;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 14, Q5: the PCA list of starts counts like the other traces of a start, and a deleted list is said as what it is.</summary>
public sealed class Q5PcaTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    private static TimelineEvent Row(string source, string path, int n, string id = "Launch", string host = "") => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(n).UtcDateTime, "", "test"), Source = source, EventId = source == "PCA" ? id : "",
        EvidenceId = "EV-1", Locator = $"line={n}", Host = host, Path = path, Process = WinPath.GetFileName(path), Summary = "s",
    };

    private static readonly string[] Programs = [@"E:\AnyDesk.exe", @"E:\rufus-4.5.exe", @"C:\Users\user\Downloads\mimikatz.exe"];

    private static List<string> Found(string source, params string[] paths) =>
        Correlation.Run(paths.Select((p, i) => Row(source, p, i)).ToList()).Select(f => $"{f.RuleId}|{f.Severity}").Order().ToList();

    [Fact]
    public void The_list_of_starts_gives_what_the_same_rows_give_as_UserAssist()
    {
        var expected = Found("UserAssist", Programs);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, Found("PCA", Programs));
    }

    [Fact]
    public void A_note_is_not_a_start() => Assert.False(PcaLaunchParser.IsStart(Row("PCA", @"E:\AnyDesk.exe", 1, "Note")));

    /// <summary>Review r15b, 5: any file with the name of this application was left out of the starts, so it was enough to give a program that name.</summary>
    [Theory]
    [InlineData(@"E:\unelte\LogAnalyzer.Internet.exe", @"E:\unelte\", false)]
    [InlineData(@"e:\UNELTE\loganalyzer.internet.EXE", @"E:\unelte", false)]
    [InlineData(@"E:\LogAnalyzer.Standalone.exe", @"E:\", false)]                              // from the root of a stick
    [InlineData(@"E:\unelte\LogAnalyzer.Internet.exe", @"C:\Program Files\LogAnalyzer\", true)]
    [InlineData(@"E:\unelte\x\LogAnalyzer.Internet.exe", @"E:\unelte\", true)]
    [InlineData(@"E:\alteunelte\LogAnalyzer.Internet.exe", @"E:\unelte\", true)]
    [InlineData(@"E:\unelte\alt.exe", @"E:\unelte\", true)]                                  // beside the application, and not one of its programs
    [InlineData("LogAnalyzer.Internet.exe", @"E:\unelte\", true)]
    public void Only_the_program_in_the_folder_of_this_application_is_not_a_start(string path, string ownFolder, bool start) =>
        Assert.Equal(start, PcaLaunchParser.IsStart(Row("PCA", path, 1), ownFolder));

    [Fact]
    public void A_file_with_the_name_of_this_application_gives_what_the_same_row_gives_as_UserAssist()
    {
        string[] others = [@"E:\LogAnalyzer.Standalone.exe", @"C:\Users\user\Downloads\LogAnalyzer.Retea.exe"];
        Assert.Equal(Found("UserAssist", others), Found("PCA", others));
        Assert.All(others, p => Assert.True(PcaLaunchParser.IsStart(Row("PCA", p, 1))));
    }

    [Fact]
    public void A_start_from_the_list_is_in_the_graph_as_an_execution()
    {
        var g = EvidenceGraph.Build([Row("PCA", @"E:\x.exe", 1)], [], "LAB-PC");
        Assert.Contains(g.Relationships, r => r.Type == RelationType.Executed);
        Assert.Equal(SemanticType.Execution, AntiOverclaim.SemanticForArtifact("PCA"));
    }

    // ---- coverage ----

    private const string Deleted = "PcaAppLaunchDic.txt (programele pornite din interfața Windows) nu există pe stație, " + ExecutionArtifactsCollector.PcaDeletedMark +
                                   " de la versiunea 22H2 (cauze posibile: serviciul de compatibilitate (PcaSvc) oprit sau fișierul șters)";

    private static CoverageMatrix Cover(string errors, bool logs = false)
    {
        EvidenceItem Item(string id, string type) => new() { EvidenceId = id, CaseId = "C", Source = "x", SourceType = type, StoredPath = id, OriginalName = id };
        var items = new[] { Item("EV-1", "amcache"), Item("EV-2", "system_hive") };
        var parsed = new[] { ("EV-1", "AmcacheParser"), ("EV-2", "SystemHiveExecutionParser") }
            .Select(x => new ParseResult { EvidenceId = x.Item1, Parser = x.Item2, ParserVersion = "1", Status = EvidenceStatus.Success }).ToList();
        var run = new CollectorRun("ExecutionArtifactsCollector", errors.Length > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success, 2, errors);
        return CoverageMatrix.Build(new CoverageInputs(items, parsed, [run], [], WindowsParsers.Registry.Descriptors) { LogRowsInTimeline = logs });
    }

    [Fact]
    public void A_deleted_list_is_its_own_family_and_leaves_the_others_collected()
    {
        var m = Cover(Deleted);
        Assert.Equal(CoverageState.Unavailable, m.Rows.Single(r => r.FamilyId == "pca").State);
        Assert.All(m.Rows.Where(r => r.FamilyId is "amcache" or "shimcache" or "bam"), r => Assert.Equal(CoverageState.Collected, r.State));
        var other = Cover("Amcache: esentutl exit 1");
        Assert.Equal(CoverageState.Partial, other.Rows.Single(r => r.FamilyId == "amcache").State);
        Assert.DoesNotContain(other.Rows, r => r.FamilyId == "pca");
        Assert.DoesNotContain(Cover("").Rows, r => r.FamilyId == "pca");   // Windows 10, Server: nothing is asked
    }

    [Fact]
    public void Log_rows_without_event_log_files_are_said()
    {
        const string said = "Rândurile de jurnal din cronologie nu provin din fișiere .evtx.";
        Assert.Equal(said, Cover("", logs: true).Rows.Single(r => r.FamilyId == "evtx").Reason);
        Assert.Contains(said, CoverageStory.Lines(Cover("", logs: true)));
        Assert.DoesNotContain(said, CoverageStory.Lines(Cover("")));
    }

    // ---- L3, L2 ----

    [Fact]
    public void A_cut_file_is_partial()
    {
        var dir = Directory.CreateTempSubdirectory("q5_").FullName;
        try
        {
            var f = Path.Combine(dir, PcaLaunchParser.LaunchFileName);
            File.WriteAllText(f, string.Concat(Enumerable.Repeat("C:\\" + new string('a', 990) + ".exe|2026-11-20 08:15:30.125\n", 9_000)));
            var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "PCA", SourceType = PcaLaunchParser.LaunchSourceType, StoredPath = f };
            var r = new PcaLaunchParser().Parse(item, f, new ListSink(), default);
            Assert.Equal(EvidenceStatus.Partial, r.Status);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_camera_sentence_cites_the_row_and_the_station()
    {
        var facts = new AirGapFacts { EvidenceId = "EV-FACTS", CollectedUtc = T0, Hardware = [new() { Name = "Integrated Camera", PnpClass = "Camera", InstanceId = @"USB\VID_1\C", Enabled = true }] };
        var use = Row(LogAnalyzer.Dfir.Devices.CapabilityUse.EventSource, @"C:\x\app.exe", 1, host: "LAB-PC");
        use.Fields[LogAnalyzer.Dfir.Devices.CapabilityUse.DeviceField] = LogAnalyzer.Dfir.Devices.CapabilityUse.Camera;
        var f = Assert.Single(Wp14Rules.Run([use], () => "F-1", new Wp14Input { Scope = TestScopes.Valid(), Facts = facts }), x => x.RuleId == "AIRGAP-COVERT-HARDWARE");
        Assert.Contains("registrul stației LAB-PC, proba EV-1", f.Description);
        Assert.Contains(f.SupportingEvidence, e => e.EvidenceId == "EV-1" && e.Locator == "line=1");
    }

    // ---- „lipsește” ----

    [Fact]
    public void A_missing_part_that_is_in_the_case_is_not_asked_again()
    {
        var run = Row("Prefetch", @"C:\x\evil.exe", 1);
        Finding Said(string text, string file)
        {
            var f = new Finding { FindingId = "F-1", RuleId = "X", Title = "t", Description = "d", Severity = Severity.High, File = file };
            f.MissingEvidence.Add(text);
            MissingEvidenceCheck.Correct([f], [run]);
            return f;
        }
        const string winlogon = "Dovada că programul a pornit la autentificare (Prefetch).";
        Assert.Contains("la intrarea în cont (că a rulat se vede în probe)", Said(winlogon, @"C:\x\evil.exe").MissingEvidence.Single());
        Assert.Equal(winlogon, Said(winlogon, @"C:\Windows\System32\userinit.exe").MissingEvidence.Single());
    }
}
