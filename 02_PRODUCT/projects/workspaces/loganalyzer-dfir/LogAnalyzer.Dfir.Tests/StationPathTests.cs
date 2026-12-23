using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Containment;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R18C-2: a standard user writes a path to another computer in a place the elevated program reads (a Startup shortcut, a Run value, a program started from a share). Opening it
/// makes Windows sign in there with the administrator's account. The path is told apart before anything is opened, and what was not opened is said as such.
/// </summary>
public sealed class StationPathTests
{
    private const string NotOpenedOnNetwork = "pe rețea: nu a fost deschis, semnătura nu este verificată";

    private static DriveType Fixed(string root) => DriveType.Fixed;
    private static DriveType NeverAsked(string root) => throw new InvalidOperationException($"asked for the drive „{root}” of a path on another computer");
    private static string? NoLinks(string path) => null;
    private static string? NeverLookedAt(string path) => throw new InvalidOperationException($"looked at „{path}”");

    [Theory]
    [InlineData(@"\\server\share\tool.exe")]
    [InlineData("//server/share/tool.exe")]
    [InlineData(@"/\server\share\tool.exe")]
    [InlineData(@"\\10.0.0.7\c$\tool.exe")]
    [InlineData(@"\\?\UNC\server\share\tool.exe")]
    [InlineData(@"\\?\unc\server\share\tool.exe")]
    [InlineData("//?/UNC/server/share/tool.exe")]
    [InlineData(@"\\.\UNC\server\share\tool.exe")]
    [InlineData(@"\??\UNC\server\share\tool.exe")]
    [InlineData(@"\\server@SSL\DavWWWRoot\tool.exe")]
    [InlineData(@"\\server@SSL@8443\files\tool.exe")]
    public void A_path_that_names_another_computer_is_told_from_its_text_and_nothing_is_touched(string path)
    {
        Assert.Equal(PathPlace.Network, StationPath.PlaceOf(path, NeverAsked));
        Assert.Equal(NotOpenedOnNetwork, StationPath.WhyNotOpened(path, NeverAsked, NeverLookedAt));
        Assert.Equal(NotOpenedOnNetwork, StationPath.WhyNotOpened(path));   // the way the program asks
        Assert.True(StationPath.NamesAnotherComputer(path));
    }

    [Fact]
    public void A_letter_mapped_to_a_share_is_the_network_and_only_the_type_of_its_drive_is_read()
    {
        var asked = new List<string>();
        DriveType Drive(string root) { asked.Add(root); return DriveType.Network; }
        Assert.Equal(NotOpenedOnNetwork, StationPath.WhyNotOpened(@"Z:\tools\tool.exe", Drive, NeverLookedAt));
        Assert.Equal(NotOpenedOnNetwork, StationPath.WhyNotOpened("z:/tools/tool.exe", Drive, NeverLookedAt));
        Assert.Equal(NotOpenedOnNetwork, StationPath.WhyNotOpened(@"\\?\Z:\tools\tool.exe", Drive, NeverLookedAt));
        Assert.All(asked, root => Assert.Equal(@"Z:\", root, ignoreCase: true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tool.exe")]
    [InlineData(@"..\tool.exe")]
    [InlineData(@"C:tool.exe")]
    [InlineData(@"\Users\Public\tool.exe")]
    [InlineData(@" \\server\share\tool.exe")]
    [InlineData(@"%SHARE%\tool.exe")]
    [InlineData("file://server/share/tool.exe")]
    [InlineData(@"\\.\C:\tool.exe")]
    [InlineData(@"\\.\C:\..\UNC\server\share\tool.exe")]
    [InlineData("//?/C:/../UNC/server/share/tool.exe")]
    [InlineData(@"\\?\C:\..\UNC\server\share\tool.exe")]
    [InlineData(@"\\?\GLOBALROOT\Device\Mup\server\share\tool.exe")]
    [InlineData(@"\\.\pipe\tool")]
    [InlineData(@"\\?\Volume{11111111-2222-3333-4444-555555555555}\tool.exe")]
    [InlineData(@"C:\Users\Public\link \tool.exe")]
    [InlineData(@"C:\Users\Public\link.\tool.exe")]
    [InlineData(@"C:\Users\Public\notes.txt:tool.exe")]
    public void A_path_that_cannot_be_placed_on_a_drive_of_this_station_is_not_opened(string? path)
    {
        Assert.NotEqual(PathPlace.ThisStation, StationPath.PlaceOf(path, Fixed));
        var why = StationPath.WhyNotOpened(path, Fixed, NeverLookedAt);
        Assert.EndsWith(StationPath.NotOpened, why);
        SaysNeitherUnsignedNorMissing(why);
    }

    [Theory]
    [InlineData(DriveType.NoRootDirectory)]
    [InlineData(DriveType.Unknown)]
    public void A_letter_the_elevated_program_does_not_see_is_not_opened_and_the_reason_names_both_causes(DriveType type)
    {
        var why = StationPath.WhyNotOpened(@"Z:\tool.exe", _ => type, NeverLookedAt);
        Assert.Contains("unitate de rețea a utilizatorului sau un suport scos", why);
        SaysNeitherUnsignedNorMissing(why);
    }

    [Theory]
    [InlineData(@"C:\Windows\notepad.exe", DriveType.Fixed)]
    [InlineData("c:/Program Files/Vendor/app.exe", DriveType.Fixed)]
    [InlineData(@"\\?\C:\Windows\notepad.exe", DriveType.Fixed)]
    [InlineData(@"\??\C:\Windows\system32\csrss.exe", DriveType.Fixed)]
    [InlineData(@"C:\Users\Public\..\user\app.exe", DriveType.Fixed)]
    [InlineData(@"E:\tool.exe", DriveType.Removable)]
    [InlineData(@"D:\setup.exe", DriveType.CDRom)]
    public void An_ordinary_file_of_the_station_is_opened_as_before(string path, DriveType type) =>
        Assert.Equal("", StationPath.WhyNotOpened(path, _ => type, NoLinks));

    // ---- links ----

    /// <summary>The links of an imaginary station; every part that is looked at is written down.</summary>
    private sealed class Links(params (string At, string Target)[] links)
    {
        public List<string> LookedAt { get; } = [];
        public string? Of(string path)
        {
            LookedAt.Add(path);
            return links.Where(l => l.At.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(l => l.Target).FirstOrDefault();
        }
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\??\UNC\server\share")]
    [InlineData(@"UNC\server\share")]
    public void A_junction_to_a_stick_that_carries_a_link_to_a_share_is_not_followed(string target)
    {
        var links = new Links((@"C:\Users\user\Downloads\pack", @"E:\pack"), (@"E:\pack\run", target));
        var why = StationPath.WhyNotOpened(@"C:\Users\user\Downloads\pack\run\deep\tool.exe", Fixed, links.Of);
        Assert.Equal("o legătură din cale duce pe alt calculator: nu a fost deschis, semnătura nu este verificată", why);
        // nothing is asked behind the link that leaves the station, under either of its names
        Assert.DoesNotContain(links.LookedAt, p => p.Contains("deep", StringComparison.OrdinalIgnoreCase) || p.StartsWith(@"\\", StringComparison.Ordinal));
    }

    [Fact]
    public void A_link_is_followed_from_the_folder_it_really_lies_in()
    {
        // C:\a\in is D:\far\in, so the relative target of its „out” starts from D:\far\in and reaches the link to the share
        var links = new Links((@"C:\a\in", @"D:\far\in"), (@"D:\far\in\out", @"..\next"), (@"D:\far\next", @"\\server\share"));
        Assert.StartsWith("o legătură din cale duce pe alt calculator", StationPath.WhyNotOpened(@"C:\a\in\out\tool.exe", Fixed, links.Of));
    }

    [Fact]
    public void Two_dots_are_worked_out_before_any_link_as_Windows_does()
    {
        var links = new Links((@"C:\a\link", @"D:\x"), (@"C:\a\b", @"\\server\share"));
        Assert.StartsWith("o legătură din cale duce pe alt calculator", StationPath.WhyNotOpened(@"C:\a\link\..\b\tool.exe", Fixed, links.Of));
    }

    [Theory]
    [InlineData(@"Z:\share", "duce pe alt calculator")]                                             // a mapped letter
    [InlineData(@"Y:\share", "nu duce la un disc cu literă")]                                       // a letter that is not seen
    [InlineData(@"Volume{11111111-2222-3333-4444-555555555555}\", "nu duce la un disc cu literă")]     // a volume mounted in a folder, in both spellings
    [InlineData(@"\\?\Volume{11111111-2222-3333-4444-555555555555}\", "nu duce la un disc cu literă")]
    [InlineData("", "nu a putut fi citită")]
    [InlineData(@"C:\a", "prea multe legături")]                                                     // a circle
    public void A_link_that_cannot_be_followed_on_the_station_closes_the_path(string target, string words)
    {
        static DriveType Drives(string root) => root[0] switch { 'Z' => DriveType.Network, 'Y' => DriveType.NoRootDirectory, _ => DriveType.Fixed };
        var why = StationPath.WhyNotOpened(@"C:\a\tool.exe", Drives, new Links((@"C:\a", target)).Of);
        Assert.Contains(words, why);
        Assert.EndsWith(StationPath.NotOpened, why);
        SaysNeitherUnsignedNorMissing(why);
    }

    [Theory]
    [InlineData(@"C:\Documents and Settings\user\app.exe", @"C:\Documents and Settings", @"C:\Users")]
    [InlineData(@"C:\Users\user\Data\app.exe", @"C:\Users\user\Data", @"D:\")]
    [InlineData(@"C:\Apps\current\app.exe", @"C:\Apps\current", @"v2")]
    [InlineData(@"C:\Apps\current\app.exe", @"C:\Apps\current", @"\Apps\v2")]
    [InlineData(@"C:\Apps\app.exe", @"C:\Apps\app.exe", @"\??\C:\Apps\v2\app.exe")]
    public void A_link_that_stays_on_the_station_is_opened_as_before(string path, string at, string target) =>
        Assert.Equal("", StationPath.WhyNotOpened(path, Fixed, new Links((at, target)).Of));

    /// <summary>
    /// R19A-3: .NET cuts the \??\ in front of an absolute target, so these read like a folder beside the link (or at the root of its drive), were not found there, and the answer was „may be opened”,
    /// while Windows opens another computer or a device.
    /// </summary>
    [Theory]
    [InlineData(@"GLOBALROOT\Device\Mup\server\share")]
    [InlineData(@"Global\UNC\server\share")]
    [InlineData(@"GLOBALROOT\Device\HarddiskVolume7")]
    [InlineData(@"\RPC Control\x")]
    [InlineData(@"\Device\Mup\server\share")]
    [InlineData("globalroot/Device/Mup/server/share")]
    public void A_link_whose_absolute_target_is_no_drive_share_or_volume_is_not_followed(string target)
    {
        var links = new Links((@"C:\Users\user\pack", target));
        Assert.Equal("o legătură din cale nu duce la un disc cu literă al acestei stații: nu a fost deschis, semnătura nu este verificată",
            StationPath.WhyNotOpened(@"C:\Users\user\pack\deep\tool.exe", Fixed, links.Of));
        Assert.Equal([@"C:\Users", @"C:\Users\user", @"C:\Users\user\pack"], links.LookedAt);   // nothing is asked behind it
    }

    /// <summary>A name that is not in the list of the system's names is told apart by what .NET gives for the whole path: an absolute target comes back as it is written, a relative one joined to the folder.</summary>
    [Fact]
    public void A_relative_target_is_followed_whatever_its_name_and_an_absolute_one_without_a_drive_never()
    {
        string Why(string written, string? whole, out List<string> lookedAt)
        {
            var links = new Links((@"C:\Apps\now", StationPath.RelativeOrRefused(@"C:\Apps\now", written, whole)));
            lookedAt = links.LookedAt;
            return StationPath.WhyNotOpened(@"C:\Apps\now\tool.exe", Fixed, links.Of);
        }
        foreach (var (written, whole, leadsTo) in new[]
        {
            ("v2", @"C:\Apps\v2", @"C:\Apps\v2\tool.exe"), (@"..\next", @"C:\Apps\..\next", @"C:\next\tool.exe"), (@"\Other\v2", @"C:\Apps\\Other\v2", @"C:\Other\v2\tool.exe"),
            (@"Global\v2", @"C:\Apps\Global\v2", @"C:\Apps\Global\v2\tool.exe"), (@"\Device\v2", @"C:\Apps\\Device\v2", @"C:\Device\v2\tool.exe"),
        })
        {
            Assert.Equal("", Why(written, whole, out var lookedAt));
            Assert.Equal(leadsTo, lookedAt[^1]);
        }
        foreach (var absolute in new[] { @"pipe\x", @"HarddiskVolume7\x", @"\Another Directory\x", @"GLOBALROOT\Device\Mup\server\share" })
            Assert.StartsWith("o legătură din cale nu duce la un disc cu literă", Why(absolute, absolute, out _));
        Assert.StartsWith("o legătură din cale nu a putut fi citită", Why("v2", null, out _));   // no answer: not opened
    }

    [Fact]
    public void On_Windows_a_real_relative_link_is_followed_and_a_real_link_to_a_name_of_the_system_is_not()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("station-path-").FullName;
        string relative = Path.Combine(dir, "now"), system = Path.Combine(dir, "run");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "v2"));
            try { Directory.CreateSymbolicLink(relative, "v2"); Directory.CreateSymbolicLink(system, @"\\?\GLOBALROOT\Device\HarddiskVolume999"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }   // the account may not create symbolic links
            // a folder with a ~ in its name (a short name of the account in TEMP) leaves a relative link unread, on purpose
            Assert.Equal(dir.Contains('~') ? "o legătură din cale nu a putut fi citită" : "", StationPath.OffStation(Path.Combine(relative, "tool.exe")));
            Assert.NotEqual("", StationPath.OffStation(Path.Combine(system, "tool.exe")));
        }
        finally
        {
            foreach (var link in new[] { relative, system }) try { Directory.Delete(link, false); } catch (DirectoryNotFoundException) { }
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void On_Windows_a_real_symbolic_link_to_a_share_is_recognised_without_following_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("station-path-").FullName;
        try
        {
            var link = Path.Combine(dir, "run");
            try { Directory.CreateSymbolicLink(link, @"\\server.invalid\share"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }   // the account may not create symbolic links
            Assert.StartsWith("o legătură din cale duce pe alt calculator", StationPath.WhyNotOpened(Path.Combine(link, "tool.exe")));
            Assert.Equal("", StationPath.WhyNotOpened(Path.Combine(dir, "tool.exe")));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- what the collectors and the rules make of it ----

    private static StartupRow Shortcut(string target, string arguments = "")
    {
        var dir = Directory.CreateTempSubdirectory("station-path-").FullName;
        try
        {
            var file = Path.Combine(dir, "Actualizare.lnk");
            File.WriteAllBytes(file, LnkParserTests.BuildLnk(target, arguments, "", "LAB-PC"));
            return LiveStatePersistence.RowFor("utilizatorul user", file);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(@"\\server\share\tool.exe")]
    [InlineData(@"\\server@SSL\DavWWWRoot\tool.exe")]
    [InlineData(@"\\server\share\tool.vbs")]
    public void A_startup_shortcut_to_a_program_on_a_share_is_a_finding_with_its_own_words(string target)
    {
        var row = Shortcut(target);
        Assert.Equal(target, row.Target);
        Assert.Equal(NotOpenedOnNetwork, row.Signature);
        var (severity, reason) = Assert.NotNull(StartupRules.Classify(row));
        Assert.Equal(Severity.Medium, severity);
        Assert.Contains("din afara discurilor acestei stații", reason);
        Assert.Contains(NotOpenedOnNetwork, reason);
        SaysNeitherUnsignedNorMissing(reason);
        // a snapshot saved by an earlier version has no words in place of the signature: the text of the target is enough
        Assert.Contains(NotOpenedOnNetwork, Assert.NotNull(StartupRules.Classify(row with { Signature = "" })).Reason);
    }

    [Fact]
    public void A_startup_shortcut_through_a_mapped_letter_is_told_by_the_words_of_the_collection()
    {
        var row = Shortcut(@"\\server\share\tool.exe") with { Target = @"Z:\tool.exe" };
        Assert.Contains(NotOpenedOnNetwork, Assert.NotNull(StartupRules.Classify(row)).Reason);
        Assert.Null(StartupRules.Classify(row with { Signature = "semnat (embedded) CN=Vendor" }));
    }

    [Fact]
    public void A_startup_shortcut_whose_share_hides_in_a_variable_of_the_user_is_not_opened_either()
    {
        const string name = "LA_TEST_X17_TARGET";
        Environment.SetEnvironmentVariable(name, @"\\server\share\tool.exe");
        try
        {
            var row = Shortcut("%" + name + "%");
            Assert.Equal(NotOpenedOnNetwork, row.Signature);
            Assert.Contains(NotOpenedOnNetwork, Assert.NotNull(StartupRules.Classify(row)).Reason);
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Theory]
    [InlineData(@"\\server\departament")]
    [InlineData(@"\\server\departament\plan.xlsx")]
    public void A_startup_shortcut_that_opens_a_folder_or_a_document_on_a_share_is_no_finding(string target)
    {
        var row = Shortcut(target);
        Assert.Equal("", row.Signature);
        Assert.Null(StartupRules.Classify(row));
    }

    /// <summary>The same words as in the Windows test below, on every system: the reason named the network in brackets, and what was not done stood outside them.</summary>
    [Theory]
    [InlineData(@"\\server\share\tool.exe", NotOpenedOnNetwork)]
    [InlineData(@"\\?\GLOBALROOT\Device\Mup\server\share\tool.exe", "calea nu este una obișnuită, de pe un disc al acestei stații: nu a fost deschis, semnătura nu este verificată")]
    public void The_reason_about_a_program_that_was_not_opened_holds_the_whole_answer(string path, string answer)
    {
        var reason = ProcessScanner.NotOpenedReason(StationPath.OffStation(path, Fixed, NeverLookedAt));
        Assert.Equal($"Programul nu se vede ca un fișier obișnuit de pe această stație: {answer}.", reason);
        SaysNeitherUnsignedNorMissing(reason);
    }

    [Fact]
    public void On_Windows_a_program_on_a_share_is_examined_without_being_opened_and_that_is_said()
    {
        if (!OperatingSystem.IsWindows()) return;   // the examination reads the registry and WMI
        var report = new ProcessScanner().Scan(@"\\server.invalid\share\tool.exe");
        Assert.Null(report.File);
        Assert.Null(report.Pe);
        Assert.Null(report.Defender);
        var said = Assert.Single(report.Gaps, g => g.Artifact == "Fișierul programului").Reason;
        Assert.Contains(NotOpenedOnNetwork, said);
        SaysNeitherUnsignedNorMissing(said);
        Assert.Contains(report.SuspicionReasons, r => r.Contains(NotOpenedOnNetwork, StringComparison.Ordinal));
        Assert.DoesNotContain(report.SuspicionReasons, r => r.Contains("nu are semnătură", StringComparison.Ordinal));
    }

    /// <summary>
    /// The places that open a path written by any user of the station. The list of files that check a signature is whole: a new one must stand behind <see cref="StationPath"/> too.
    /// </summary>
    [Fact]
    public void Every_place_that_opens_a_path_from_the_station_asks_first_where_it_is()
    {
        var root = SourceRoot();
        string Text(string rel) => File.ReadAllText(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        void Before(string rel, string guard, string opens)
        {
            var text = Text(rel);
            int g = text.IndexOf(guard, StringComparison.Ordinal), o = text.IndexOf(opens, StringComparison.Ordinal);
            Assert.True(g >= 0 && o > g, $"{rel}: „{opens}” must come after „{guard}”");
        }
        Before("LogAnalyzer.Dfir.Windows/Acquisition/Collectors.cs", "StationPath.WhyNotOpened(path) is { Length: > 0 }", "Authenticode.Verify(path)");
        Before("LogAnalyzer.Dfir.Windows/Acquisition/AirGapFactsCollector.cs", "StationPath.WhyNotOpened(signTarget)", "File.Exists(signTarget)");
        Before("LogAnalyzer.Dfir.Windows/Acquisition/LiveStatePersistence.cs", "StationPath.WhyNotOpened(file) is { Length: > 0 }", "new FileStream(file");
        Before("LogAnalyzer.Dfir.Windows/Acquisition/LiveStatePersistence.cs", "StationPath.WhyNotOpened(exe)", "File.Exists(exe)");
        Before("LogAnalyzer.Dfir.Windows/Containment/Detection.cs", "if (StationPath.OffStation(path).Length > 0) return null;", "FileVersionInfo.GetVersionInfo(path)");
        Before("LogAnalyzer.Dfir.Windows/Containment/Detection.cs", "StationPath.WhyNotOpened(path) is { Length: > 0 }", "Authenticode.Verify(path)");
        Before("LogAnalyzer.Dfir.Windows/Containment/ProcessScanner.cs", "var offStation = StationPath.OffStation(path);", "File.Exists(path)");
        Before("LogAnalyzer.Dfir.Windows/Containment/ProcessScanner.cs", "else if (File.Exists(path))", "DescribeFile(path, report.Gaps)");
        Assert.Contains("RunDefenderScan && offStation.Length == 0 && File.Exists(path)", Text("LogAnalyzer.Dfir.Windows/Containment/ProcessScanner.cs"));

        var known = new[]
        {
            "LogAnalyzer.Dfir.Windows/Acquisition/AirGapFactsCollector.cs", "LogAnalyzer.Dfir.Windows/Acquisition/Collectors.cs",
            "LogAnalyzer.Dfir.Windows/Acquisition/LiveStatePersistence.cs", "LogAnalyzer.Dfir.Windows/Containment/Detection.cs",
            "LogAnalyzer.Dfir.Windows/Containment/ProcessScanner.cs",
            "LogAnalyzer.Dfir.Windows/Investigation/InvestigationPipeline.cs",   // the copy kept in the case folder, which the officer chose
        };
        var callers = Directory.EnumerateDirectories(root, "LogAnalyzer.*").Where(d => !d.EndsWith("Tests", StringComparison.Ordinal))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && File.ReadAllText(f).Contains("Authenticode.Verify(", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(known.Order(StringComparer.Ordinal), callers);
    }

    // ---- the folders of a user: a link on the way is asked about before the first look (R19A-4) ----

    private const string Profiles = "LogAnalyzer.Dfir.Windows/Acquisition/UserArtifactsCollector.cs", History = "LogAnalyzer.Dfir.Windows/Acquisition/UserHistoryCollector.cs",
        Package = "LogAnalyzer.Dfir.Windows/Acquisition/RemoteCollection.cs";

    /// <summary>To look at a folder behind a link is enough to make Windows sign in at the other computer; the check that came after the look stopped only the copy.</summary>
    [Theory]
    [InlineData(Profiles, "private void CopyNotepadTabs(", "ReparseOnPath(folder, out var unreadable)", "Probe(folder)")]
    [InlineData(Profiles, "TranscriptFoldersOfProfile(string scope", "if (ReparseOnPath(docs).Length > 0) yield break;", "Directory.Exists(docs)")]
    [InlineData(Profiles, "var (d, rel, depth) = queue.Dequeue();", "if (ReparseOnPath(d).Length > 0) continue;", "Directory.EnumerateDirectories(d)")]
    [InlineData(Profiles, "foreach (var w in work)", "ReparseOnPath(w.Folder, out var unreadable)", "Probe(w.Folder)")]
    [InlineData(History, "private void CollectPsReadLine(", "if (!DirectoryUsable(", "Directory.EnumerateFiles(folder)")]
    [InlineData(History, "private static bool DirectoryUsable(", "ReparseOnPath(dir, out var unreadable)", "ProbePath(dir, ")]
    [InlineData(History, "private static bool Present(", "ReparseOnPath(path, out var unreadable)", "ProbePath(path, ")]
    [InlineData(Package, "if ($d -notmatch '^[A-Za-z]:\\\\' -or $d.Contains('%'))", "if ($lk.Length -gt 0) { $linkDirs.Add($norm); continue }", "Test-Path -LiteralPath $norm")]
    [InlineData(Package, "} elseif ($a -eq 'tasks') {", "[IO.FileAttributes]::ReparsePoint) { throw", "Get-ChildItem -LiteralPath $dirs[$di]")]
    public void Links_are_asked_about_before_the_first_look_at_a_folder_that_a_user_can_change(string file, string from, string question, string firstLook)
    {
        var text = File.ReadAllText(Path.Combine(SourceRoot(), file.Replace('/', Path.DirectorySeparatorChar)));
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{file}: „{from}” is not there");
        int asked = text.IndexOf(question, start, StringComparison.Ordinal), look = text.IndexOf(firstLook, start, StringComparison.Ordinal);
        Assert.True(asked >= 0 && look > asked, $"{file}: „{firstLook}” must come after „{question}”");
        Assert.DoesNotMatch(@"\b(Probe|ProbePath|File\.Exists|Directory\.\w+|Test-Path|Get-ChildItem|Copy-Item)\b", text[(start + from.Length)..asked]);   // and nothing else looks before the question
    }

    [Fact]
    public void The_package_copies_the_scheduled_tasks_folder_by_folder_and_leaves_out_the_links()
    {
        var script = RemoteCollection.PackageScript(new RemoteCollectionRequest(Guid.NewGuid().ToString(), "CASE-1", "LAB-PC", "Ion Popescu", "test", ["tasks"], DateTimeOffset.UtcNow), new string('A', 64));
        int start = script.IndexOf("} elseif ($a -eq 'tasks') {", StringComparison.Ordinal);
        var step = script[start..script.IndexOf("} elseif (", start + 5, StringComparison.Ordinal)];
        var code = string.Join('\n', step.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("-Recurse", code);          // Copy-Item -Recurse walks into a link
        int link = code.IndexOf("if ($it.Attributes -band [IO.FileAttributes]::ReparsePoint) { $links++; continue }", StringComparison.Ordinal);
        Assert.True(link > 0 && link < code.IndexOf("$dirs.Add($it.FullName)", StringComparison.Ordinal) && link < code.IndexOf("Copy-Item -LiteralPath $it.FullName", StringComparison.Ordinal));
        Assert.Contains("legături neurmate: $links", code);
        Assert.DoesNotContain("Get-SafeItem", code);      // the helpers of the other steps are not in a package that asks for the tasks alone
    }

    /// <summary>A link to a folder: a symbolic link here, a junction on Windows, which needs no right.</summary>
    private static bool LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return true; }
        using var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false });
        mk!.WaitForExit(30_000);
        return mk.HasExited && mk.ExitCode == 0;
    }

    [Fact]
    public void A_linked_Documents_folder_is_named_but_not_listed_and_an_ordinary_one_is_read_as_before()
    {
        var dir = Directory.CreateTempSubdirectory("station-path-").FullName;
        string elsewhere = Path.Combine(dir, "elsewhere"), link = Path.Combine(dir, "linked", "Documents"), plain = Path.Combine(dir, "plain", "Documents");
        static List<string> Folders(string documents) => [.. UserArtifactsCollector.TranscriptFoldersOfProfile("user", Path.GetDirectoryName(documents)!).Select(f => f.Folder)];
        try
        {
            Directory.CreateDirectory(Path.Combine(elsewhere, "20261223"));
            Directory.CreateDirectory(Path.Combine(plain, "20261223"));
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            Assert.True(LinkFolder(link, elsewhere), "the link could not be made; this test needs one");
            Assert.Equal([link], Folders(link));                                        // it held a folder with a date for its name
            Assert.Equal([plain, Path.Combine(plain, "20261223")], Folders(plain));

            // the link is seen in the middle of a path too, whichever separator the path is written with, and is told apart from a part that cannot be read
            foreach (var deep in new[] { Path.Combine(link, "20261223", "a.txt"), Path.Combine(link, "20261223", "a.txt").Replace('\\', '/') })
            {
                Assert.Equal(Path.GetFullPath(link), Path.GetFullPath(UserArtifactsCollector.ReparseOnPath(deep, out var unreadable)));
                Assert.Equal("", unreadable);
                Assert.Equal(Path.GetFullPath(link), Path.GetFullPath(UserArtifactsCollector.ReparseOnPath(deep)));
            }
            Assert.Equal("", UserArtifactsCollector.ReparseOnPath(Path.Combine(plain, "20261223", "missing.txt")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link, false);
            Directory.Delete(dir, true);
        }
    }

    // ---- the scripts that PowerShell runs ----

    /// <summary>
    /// The lines of a script that open the file at a path of the station without asking first where it is. The members that PowerShell adds to a process never pass: Company is
    /// $this.MainModule.FileVersionInfo.CompanyName, so it asks the program again for its path and opens what the program answers, whatever was checked before.
    /// </summary>
    private static List<string> OpenedWithoutAsking(string script, params string[] ownFiles)
    {
        var found = new List<string>();
        var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Regex.Replace(script, "<#.*?#>", "", RegexOptions.Singleline).Split('\n').Select(l => Regex.Replace(l.Trim(), @"(^|\s)#.*$", "")).Where(l => l.Length > 0))
        {
            if (line.StartsWith("function ", StringComparison.OrdinalIgnoreCase)) asked.Clear();
            bool bad = Regex.IsMatch(line, @"(?<!Diagnostics)\.(Company|Description|FileVersion|FileVersionInfo|MainModule|Modules|Product|ProductVersion|VersionInfo)\b", RegexOptions.IgnoreCase)
                || Regex.IsMatch(line, @"Get-Process\b.*\|\s*(Select-Object|Export-|ConvertTo-|Format-)", RegexOptions.IgnoreCase) || line.Contains("Get-FileHash", StringComparison.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(line, @"Test-LocalPath\s+(?<asked>\$[\w.]+)|(?:GetVersionInfo\(|OpenRead\(|Get-Sha256Hex\s+|Get-AuthenticodeSignature\s+-\w+\s+|Get-Content\s+-\w+\s+)(?<opened>\$[\w.]+)", RegexOptions.IgnoreCase))
            {
                if (m.Groups["asked"].Success) asked.Add(m.Groups["asked"].Value);
                else if (!asked.Contains(m.Groups["opened"].Value)) bad = true;
            }
            if (bad && !ownFiles.Contains(line)) found.Add(line);
        }
        return found;
    }

    [Fact]
    public void The_collection_script_opens_no_program_driver_or_history_file_before_asking_where_it_is()
    {
        var script = File.ReadAllText(Path.Combine(SourceRoot(), "LogAnalyzer.Response", "Scripts", "AuditCollector.ps1"));
        Assert.Empty(OpenedWithoutAsking(script,
            "$fs = [System.IO.File]::OpenRead($Path)",   // the body of Get-Sha256Hex: who calls it has asked
            "if ($File -and (Test-Path -LiteralPath $File)) { try { $sha = Get-Sha256Hex $File } catch { $sha = 'N/A' } }"));   // what the collection has just written
        // the check itself: the type of the drive, then every part of the path for a link, before anything is opened
        Assert.Contains("DriveType -notin 'Fixed', 'Removable', 'CDRom', 'Ram') { return $false }", script);
        Assert.Contains("-band [System.IO.FileAttributes]::ReparsePoint) -and (Get-Item -LiteralPath $cur -Force).LinkType) { return $false }", script);

        // how it was (R19A-1), and the other ways to the same file: each is found
        foreach (var unasked in new[]
        {
            "[pscustomobject]@{ PID = $_.Id; Name = $_.Name; Path = $_.Path; Company = $_.Company; SHA256 = $h }",
            "if (Test-LocalPath $_.Path) { $v = $_.MainModule.FileVersionInfo.ProductVersion }",
            "Get-Process | Select-Object Name, Path, Company",
            "$v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileDescription",
            "if (Test-LocalPath $other) { $sig = Get-AuthenticodeSignature -FilePath $path }",
            "$h = Get-Sha256Hex $_.Path",
            "$v = (Get-Item -LiteralPath $path).VersionInfo",
        }) Assert.Single(OpenedWithoutAsking("function Get-Rows {\n" + unasked + "\n}"));
        Assert.Empty(OpenedWithoutAsking("function Get-Rows {\nif (Test-LocalPath $path) { $v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($path).CompanyName }\n}"));
    }

    [Fact]
    public void The_package_for_another_station_never_asks_a_process_or_a_file_for_its_version_or_signature()
    {
        var request = new RemoteCollectionRequest(Guid.NewGuid().ToString(), "CASE-1", "LAB-PC", "Ion Popescu", "test", [.. RemoteCollection.KnownArtifacts, .. RemoteCollection.OptionalArtifacts], DateTimeOffset.UtcNow);
        var script = RemoteCollection.PackageScript(request, new string('A', 64));
        foreach (var opens in new[] { "Get-Process ", "Win32_Process", ".VersionInfo", "FileVersionInfo", "MainModule", ".Company", "Get-AuthenticodeSignature", "Get-FileHash" })
            Assert.DoesNotContain(opens, script, StringComparison.OrdinalIgnoreCase);
    }

    private static string SourceRoot([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    private static void SaysNeitherUnsignedNorMissing(string words)
    {
        Assert.DoesNotContain("NESEMNAT", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fără semnătură", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nu există", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lipsă", words, StringComparison.OrdinalIgnoreCase);
    }
}
