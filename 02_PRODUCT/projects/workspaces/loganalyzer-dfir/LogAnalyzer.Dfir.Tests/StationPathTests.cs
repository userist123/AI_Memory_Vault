using System.Runtime.CompilerServices;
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

    private static string SourceRoot([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    private static void SaysNeitherUnsignedNorMissing(string words)
    {
        Assert.DoesNotContain("NESEMNAT", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fără semnătură", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("nu există", words, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("lipsă", words, StringComparison.OrdinalIgnoreCase);
    }
}
