using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.HashSets;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class TrustedFoldersAndOutputsTests : IDisposable
{
    private const string Admins = "S-1-5-32-544", Users = "S-1-5-32-545", SomeUser = "S-1-5-21-1-2-3-1001";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_trust_" + Guid.NewGuid().ToString("N"));
    private readonly string _data, _sets;

    public TrustedFoldersAndOutputsTests()
    {
        _data = Path.Combine(_dir, "data"); _sets = Path.Combine(_data, "hashsets");
        Directory.CreateDirectory(_sets);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly Func<string, StoreAclResult> CleanContents = _ => StoreAclResult.Ok;
    private static Func<string, FolderAclFacts> Parent(string owner, params (string, int)[] aces) => _ => new FolderAclFacts(owner, aces);

    [Fact]
    public void A_folder_of_administrators_is_trusted_and_users_creating_files_beside_it_do_not_change_that()
    {
        Assert.Equal("", TrustedDataFolder.Problem(_sets, CleanContents, Parent(Admins, (Users, 0x2 | 0x4), (Admins, 0x1F01FF))));
    }

    [Fact]
    public void A_standard_user_who_owns_or_can_replace_the_data_folder_or_write_the_folder_is_detected()
    {
        Assert.NotEqual("", TrustedDataFolder.Problem(_sets, CleanContents, Parent(SomeUser)));                  // created before the first run
        Assert.NotEqual("", TrustedDataFolder.Problem(_sets, CleanContents, Parent(Admins, (Users, 0x40))));     // may delete and re-create it
        Assert.NotEqual("", TrustedDataFolder.Problem(_sets, _ => new StoreAclResult(false, ["x: poate scrie"]), Parent(Admins)));
        Assert.NotEqual("", TrustedDataFolder.Problem(_sets, _ => throw new UnauthorizedAccessException(), Parent(Admins)));
    }

    [Fact]
    public void A_link_in_place_of_the_folder_or_inside_it_is_detected_before_the_rights_are_followed()
    {
        var elsewhere = Path.Combine(_dir, "elsewhere"); Directory.CreateDirectory(elsewhere);
        var link = Path.Combine(_data, "threat_intel");
        Directory.CreateSymbolicLink(link, elsewhere);
        Assert.NotEqual("", TrustedDataFolder.Problem(link, CleanContents, Parent(Admins)));
        File.CreateSymbolicLink(Path.Combine(_sets, "a.json"), Path.Combine(_dir, "nothing"));
        Assert.NotEqual("", TrustedDataFolder.Problem(_sets, CleanContents, Parent(Admins)));
    }

    [Fact]
    public void An_untrusted_hash_set_folder_gives_no_set_says_so_and_takes_no_write()
    {
        var planted = new HashSetLibrary(_sets, verifyFolderTrust: true, folderContents: CleanContents, folderParent: Parent(SomeUser));
        File.WriteAllText(Path.Combine(_sets, "bun.json"), "{}");
        Assert.Empty(planted.Load(out var problems));
        Assert.Contains("niciun set nu este folosit", Assert.Single(problems));
        Assert.Contains("nu este de încredere", planted.Remove("bun"));
        Assert.True(File.Exists(Path.Combine(_sets, "bun.json")));
    }

    [Fact]
    public void An_untrusted_threat_intel_store_is_refused_with_the_reason()
    {
        var store = new ThreatIntelStore(_sets, folderProblem: _ => "proprietar necunoscut");
        Assert.Contains("nu este de încredere", store.Refusal);
    }

    [Fact]
    public void The_self_test_report_creates_a_file_or_replaces_only_an_earlier_report()
    {
        var path = Path.Combine(_dir, "report.txt");
        var text = "OK   a b" + Environment.NewLine + "SELF-TEST PASSED" + Environment.NewLine;
        Assert.Null(SelfTest.WriteReport(path, text));
        Assert.Null(SelfTest.WriteReport(path, text.Replace("a b", "c")));
        Assert.DoesNotContain("a b", File.ReadAllText(path));
        Assert.StartsWith(SelfTest.ReportMarker, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("date importante")]
    [InlineData("SELF-TEST PASSED")]
    [InlineData("LogAnalyzer self-test report\nceva")]
    public void The_self_test_report_never_destroys_another_file(string content)
    {
        var path = Path.Combine(_dir, "victim.txt");
        File.WriteAllText(path, content);
        Assert.NotNull(SelfTest.WriteReport(path, "SELF-TEST PASSED"));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void The_self_test_report_refuses_a_link()
    {
        var target = Path.Combine(_dir, "old.txt"); var link = Path.Combine(_dir, "link.txt");
        Assert.Null(SelfTest.WriteReport(target, "SELF-TEST PASSED"));
        File.CreateSymbolicLink(link, target);
        Assert.NotNull(SelfTest.WriteReport(link, "SELF-TEST FAILED"));
        Assert.Contains("PASSED", File.ReadAllText(target));
    }

    [Fact]
    public void A_refused_start_never_ends_the_report_with_passed()
    {
        var path = Path.Combine(_dir, "refused.txt");
        string[] lines = ["CHECK release-signature: REFUSED (exit 5) semnătura nu este validă"];
        var exit = SelfTest.Execute(["--self-test", "--self-test-out=" + path], _dir, lines, startupExit: 5);
        var report = File.ReadAllText(path).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal(5, exit);
        Assert.Equal(SelfTest.ReportMarker, report[0]);
        Assert.Equal("SELF-TEST FAILED", report[^1]);
        Assert.Equal("REASON the start-up was refused (exit 5): " + lines[0], report[^2]);
        Assert.DoesNotContain("SELF-TEST PASSED", report);
        Assert.Null(SelfTest.WriteReport(path, "SELF-TEST PASSED"));   // still recognised as a report of the application
        // The folder of the program holds only the package: a file left there by the self-test stopped every later update of the installation.
        Assert.Equal([path], Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public void The_verdict_follows_the_steps_and_names_the_failed_ones()
    {
        SelfTest.Step[] ok = [new("pdf", true, "1 bytes")];
        Assert.EndsWith("SELF-TEST PASSED" + Environment.NewLine, SelfTest.Format(ok));
        Assert.StartsWith("OK   pdf 1 bytes (0 ms)", SelfTest.Format(ok));
        Assert.DoesNotContain("REASON", SelfTest.Format(ok));
        var failed = SelfTest.Format([.. ok, new SelfTest.Step("sqlcipher", false, "x")]);
        Assert.Contains("REASON failed steps: sqlcipher" + Environment.NewLine + "SELF-TEST FAILED", failed);
    }

    [Fact]
    public void The_cross_station_table_neutralises_formulas_and_keeps_the_separator_inside_the_cell()
    {
        var r = new CrossStationResult();
        r.Findings.Add(new CrossStationFinding(default, "=cmd|' /C calc'!A0", "a;b", "m", "t", "\"x\""));
        var csv = CrossStationReportPdf.Csv(r);
        Assert.Contains("\"'=cmd", csv);
        Assert.Contains(";\"a;b\";\"m\";", csv);
        Assert.Contains("\"\"\"x\"\"\"", csv);
    }

    [Fact]
    public void The_case_of_a_self_test_is_removed_although_its_files_are_read_only()
    {
        var root = Path.Combine(_dir, "caz");
        Directory.CreateDirectory(Path.Combine(root, "evidence"));
        var file = Path.Combine(root, "evidence", "a.evtx");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        SelfTest.RemoveTestCase(root);
        Assert.False(Directory.Exists(root));
        SelfTest.RemoveTestCase(root);                          // nothing is there any more: no error
    }
}
