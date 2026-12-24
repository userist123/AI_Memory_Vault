using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R18C-3: the program runs as administrator and a case folder can be prepared by somebody else. A link in it (junction, symbolic link) made the opening alone append audit lines to a file
/// outside the case. Such a case is refused before the first write, with the path in the sentence, and a link made after the opening is refused where the path is used.
/// </summary>
public sealed class CaseLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_links_" + Guid.NewGuid().ToString("N"));
    private string Outside => Path.Combine(_dir, "in-afara");

    public CaseLinkTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        var links = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        // the links first, each on its own: a recursive delete stops at a junction on Windows
        Unlink(_dir);
        foreach (var f in Directory.EnumerateFiles(_dir, "*", links)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);

        static void Unlink(string folder)
        {
            foreach (var d in Directory.GetDirectories(folder))
                if (File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d, false);
                else Unlink(d);
        }
    }

    private CaseWorkspace NewCase()
    {
        var input = Path.Combine(_dir, "proba.txt");
        File.WriteAllText(input, "evidence");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cazuri"), "legat", TestScopes.Valid());
        Assert.Single(InvestigationPipeline.Import(ws, [input]));
        return ws;
    }

    /// <summary>The link anybody can make: a junction on Windows (it needs no right), a symbolic link where the tests run on another system.</summary>
    private static void LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd(); p.WaitForExit();
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), "the test could not create a junction");
    }

    /// <summary>Moves a folder of the case outside it and leaves a link in its place, as whoever prepares the case would.</summary>
    private string Divert(CaseWorkspace ws, string folder)
    {
        var target = Path.Combine(Outside, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(Path.Combine(ws.Root, folder), target);
        LinkFolder(Path.Combine(ws.Root, folder), target);
        return target;
    }

    private static string Content(string folder) =>
        string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => f + " " + Hashing.Sha256File(f)));

    [Theory]
    [InlineData("Logs")]
    [InlineData("Raw")]
    [InlineData("Evidence")]
    public void A_case_with_a_linked_folder_is_refused_before_anything_is_written_outside_it(string folder)
    {
        var ws = NewCase();
        var target = Divert(ws, folder);
        string link = Path.Combine(ws.Root, folder), outside = Content(target), inside = File.ReadAllText(Path.Combine(ws.Root, "case.json"));

        var refused = Assert.Throws<IOException>(() => CaseWorkspace.Open(ws.Root));
        Assert.Contains($"„{link}” este o legătură spre alt loc", refused.Message);

        var loaded = CaseLoader.Open(ws.Root);
        Assert.False(loaded.Opened);
        Assert.StartsWith($"cazul nu poate fi deschis: „{link}”", loaded.RefusedReason);

        Assert.Equal(outside, Content(target));
        Assert.Equal(inside, File.ReadAllText(Path.Combine(ws.Root, "case.json")));
        if (folder != "Logs") Assert.DoesNotContain("case.opened", File.ReadAllText(ws.AppAuditLogPath));
    }

    [Fact]
    public void The_audit_log_as_a_link_to_a_sealed_log_leaves_that_log_as_it_was()
    {
        var ws = NewCase();
        Directory.CreateDirectory(Outside);
        var sealedLog = Path.Combine(Outside, "audit_chain.jsonl");
        File.Move(ws.AuditChainPath, sealedLog);
        File.CreateSymbolicLink(ws.AuditChainPath, sealedLog);
        var before = File.ReadAllBytes(sealedLog);

        Assert.Contains(ws.AuditChainPath, Assert.Throws<IOException>(() => CaseWorkspace.Open(ws.Root, recheck: false)).Message);
        Assert.Equal(before, File.ReadAllBytes(sealedLog));
        Assert.Equal(ChainStatus.Valid, new HashChain(sealedLog).Verify().Status);
    }

    [Fact]
    public void A_link_deep_in_the_case_is_found_and_one_that_leads_back_into_the_case_does_not_hold_the_check()
    {
        var ws = NewCase();
        var deep = Directory.CreateDirectory(Path.Combine(ws.Root, "Raw", "a", "b", "c")).FullName;
        var link = Path.Combine(deep, "inapoi");
        LinkFolder(link, ws.Root);
        Assert.Contains($"„{link}”", Assert.Throws<IOException>(() => CaseWorkspace.Open(ws.Root)).Message);

        Directory.Delete(link);   // the link only
        Assert.Equal(RecheckVerdict.Valid, CaseWorkspace.Open(ws.Root).LastRecheck!.Verdict);
    }

    [Fact]
    public void The_case_folder_itself_may_not_be_a_link_but_the_folder_of_the_cases_may()
    {
        var ws = NewCase();
        Directory.CreateDirectory(Outside);
        var alias = Path.Combine(Outside, "alt-nume");
        LinkFolder(alias, ws.Root);
        Assert.Contains($"„{alias}”", Assert.Throws<IOException>(() => CaseWorkspace.Open(alias)).Message);
        Assert.Contains($"„{alias}”", Assert.Throws<IOException>(() => CaseWorkspace.Open(alias + Path.DirectorySeparatorChar)).Message);

        // cases kept on another disk through a link: the choice of whoever uses the station
        var cases = Path.Combine(Outside, "cazuri-mutate");
        LinkFolder(cases, Path.GetDirectoryName(ws.Root)!);
        var opened = CaseWorkspace.Open(Path.Combine(cases, Path.GetFileName(ws.Root)));
        Assert.Equal(RecheckVerdict.Valid, opened.LastRecheck!.Verdict);
        Assert.True(File.Exists(opened.FullPath(opened.LoadEvidence()[0].StoredPath)));
    }

    [Fact]
    public void A_case_is_not_made_in_a_linked_folder_because_it_could_not_be_opened_again()
    {
        var target = Directory.CreateDirectory(Path.Combine(Outside, "gol")).FullName;
        var link = Path.Combine(_dir, "caz-nou");
        LinkFolder(link, target);
        var info = NewCase().Info;
        Assert.Contains($"„{link}”", Assert.Throws<IOException>(() => CaseWorkspace.Create(link, info)).Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public void A_link_made_after_the_opening_is_refused_where_the_path_is_used()
    {
        var ws = NewCase();
        var stored = ws.LoadEvidence()[0].StoredPath;
        var full = ws.FullPath(stored);
        var target = Divert(ws, "Raw");

        Assert.False(ws.TryFullPath(stored, out var none));
        Assert.Equal("", none);
        Assert.Contains($"„{Path.Combine(ws.Root, "Raw")}”", Assert.Throws<IOException>(() => ws.FullPath(stored)).Message);
        Assert.Contains($"„{Path.Combine(ws.Root, "Raw")}”", Assert.Throws<IOException>(() => ws.RawDir("Import")).Message);
        Assert.Throws<IOException>(() => ws.RegisterStored(full, full, "x", "generic", TemporalType.Historical, "t", "1"));
        Assert.Throws<ArgumentException>(() => ws.FullPath("../in-afara.txt"));   // outside the case is still said as before

        var check = Assert.Single(ws.Recheck().Evidence);
        Assert.Equal(EvidenceCheckStatus.Missing, check.Status);
        Assert.Contains($"iese din folderul cazului prin legătura „{Path.Combine(ws.Root, "Raw")}”", check.Detail);
        Assert.Single(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Nothing_is_added_to_the_logs_of_a_case_through_a_link_made_after_the_opening()
    {
        var ws = NewCase();
        var target = Divert(ws, "Logs");
        var before = Content(target);

        Assert.Throws<IOException>(() => ws.Audit("proba", "x"));
        Assert.Throws<IOException>(() => ws.Custody(new CustodyEntry(DateTimeOffset.UtcNow, "x", "proba", "", "", "", "", "", "", "", "")));
        Assert.Throws<IOException>(() => ws.SetLegalHold(true, "proba"));
        Assert.Equal(before, Content(target));
    }

    /// <summary>A OneDrive file that is still in the cloud and a deduplicated file are reparse points too, without a target: such a case must open. They cannot be made in a test.</summary>
    [Fact]
    public void Only_a_reparse_point_that_leads_elsewhere_or_whose_target_cannot_be_read_counts_as_a_link()
    {
        const FileAttributes placeholder = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Archive;
        Assert.False(CaseWorkspace.LeadsElsewhere(placeholder, () => false));
        Assert.True(CaseWorkspace.LeadsElsewhere(placeholder, () => true));
        Assert.True(CaseWorkspace.LeadsElsewhere(FileAttributes.ReparsePoint | FileAttributes.Directory, () => throw new UnauthorizedAccessException()));
        Assert.True(CaseWorkspace.LeadsElsewhere(FileAttributes.ReparsePoint | FileAttributes.Directory, () => throw new IOException()));
        Assert.False(CaseWorkspace.LeadsElsewhere(FileAttributes.Normal, () => throw new InvalidOperationException("a plain file is not asked for a target")));
        Assert.False(CaseWorkspace.LeadsElsewhere((FileAttributes)(-1), () => throw new InvalidOperationException("nothing exists at this path")));
    }
}
