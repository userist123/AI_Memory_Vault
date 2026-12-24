using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;
using Xunit;
using Xunit.Abstractions;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>REMOTE-TOOL-LISTED: a program recognised by file name in the public list LOLRMM, when the curated catalogue does not have it. Low and „de verificat”, never beside a finding of the curated tools about the same program.</summary>
public class RemoteAccessNamesTests(ITestOutputHelper output)
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567", Path1 = @"C:\Program Files (x86)\AnyViewer\AnyViewer.exe";

    private static List<Finding> Remote(ProcedureProfile? profile, params TimelineEvent[] rows) => Run(rows, profile).Where(f => f.RuleId.StartsWith("REMOTE-TOOL-", StringComparison.Ordinal)).ToList();
    private static List<Finding> Remote(params TimelineEvent[] rows) => Remote(null, rows);
    private static string List(string tools, string commit = Commit, string date = "2026-12-20", string attacks = "[]", string unsaid = "[]") =>
        "{\"commit\":\"" + commit + "\",\"date\":\"" + date + "\",\"tools\":{" + tools + "},\"knownFromAttacks\":" + attacks + ",\"knownFromAttacksNotInList\":" + unsaid + "}";
    private static string Tool(string name, params string[] files) => $"{JsonSerializer.Serialize(name)}:{JsonSerializer.Serialize(files)}";

    [Fact]
    public void The_shipped_list_has_no_curated_tool_and_no_ordinary_program()
    {
        var list = RemoteAccessNames.Parse(ShippedData.ReadEmbedded(RemoteAccessNames.FileName));
        Assert.True(list.Count > 100, $"{list.Count}");
        Assert.Equal("20 decembrie 2026", list.DateText);
        Assert.Equal("AnyViewer", list.ToolOf(Path1));
        Assert.Equal("AnyViewer", list.ToolOf("ANYVIEWER.EXE"));
        foreach (var t in Wp11Data.Default.Tools.Tools)
            foreach (var file in t.Executables.Concat(t.ConditionalExecutables)) Assert.Null(list.ToolOf(file));
        foreach (var name in new[] { "agent", "client", "service", "setup", "update", "helper", "launcher", "server", "host", "remote", "ssh", "mstsc", "msra", "quickassist", "psexec", "svchost", "explorer", "dwm",
                     "chrome", "msedge", "firefox", "outlook", "winword", "excel", "teams", "ms-teams", "zoom", "webex", "webexmta", "atmgr", "skype", "slack", "acrobat", "acrord32", "putty", "plink", "winscp", "filezilla", "code",
                     "rviewer", "remoteconsole", "accessserver", "intouch", "jumpclient", "romviewer", "breeze-agent", "remotedesktopmanager", "g2mcomm", "g2mlauncher", "xshell", "syncthing", "qqprotect",
                     "yandexdisk", "onedrive", "googledrivefs", "dropbox", "nvda", "ninite", "7zfm", "vlc", "notepad++", "iperius", "netviewer", "rdclient", "remoteview", "connect", "goto", "tailscale", "netbird", "parsecd", "veyon-master" })
            Assert.Null(list.ToolOf(name + ".exe"));
    }

    [Fact]
    public void A_listed_program_is_low_and_to_be_verified_whether_only_present_or_also_run()
    {
        var present = Assert.Single(Remote(Row("Amcache", 0, "anyviewer.exe", Path1)));
        Assert.Equal(("REMOTE-TOOL-LISTED", Severity.Low, SemanticType.Presence), (present.RuleId, present.Severity, present.SemanticType));
        Assert.Equal("Program cu un nume din lista publică LOLRMM a uneltelor de acces de la distanță: anyviewer.exe", present.Title);
        Assert.Contains("De verificat: programul este recunoscut numai după numele fișierului (anyviewer.exe), trecut în lista publică LOLRMM din 20 decembrie 2026 la unealta „AnyViewer”; alt program poate avea același nume.", present.Description);
        Assert.Contains("lista nu spune că programul este dăunător", present.Description);
        Assert.Equal("Pe 1 octombrie 2026, la ora 10:00, există un program cu numele de fișier „anyviewer.exe”, nume aflat în lista publică LOLRMM a uneltelor de acces de la distanță; urmele nu arată că a fost pornit.", PlainStory.Tell(present, null, TimeZoneInfo.Utc));

        var ran = Assert.Single(Remote(Row("Amcache", 0, "anyviewer.exe", Path1), Row("Prefetch", 5, "ANYVIEWER.EXE", Path1), Row("ShimCache", -90_000, "", Path1),
            Sec(4688, 9, ("NewProcessName", Path1), ("CommandLine", "x"), ("SubjectUserName", "user"))));
        Assert.Equal((Severity.Low, SemanticType.Execution), (ran.Severity, ran.SemanticType));
        Assert.Equal("A fost pornit un program cu numele de fișier „anyviewer.exe”, nume aflat în lista publică LOLRMM a uneltelor de acces de la distanță; de verificat ce program este și dacă este aprobat", ran.PlainWhat);
        Assert.Equal((T0, T0.AddMinutes(9)), (ran.FirstSeenUtc!.Value.UtcDateTime, ran.LastSeenUtc!.Value.UtcDateTime));   // the time of a ShimCache entry is that of the file
        Assert.Equal(3, ran.SupportingEvidence.Count);
        output.WriteLine(present.Description);
        output.WriteLine(ran.Description);
    }

    /// <summary>R32-10: only the name of a file is known, so no sentence says that it is the tool, and nothing says that a file was started when another one of the same tool was.</summary>
    [Fact]
    public void No_sentence_takes_the_name_of_a_file_for_the_tool_and_the_file_that_ran_is_the_one_named()
    {
        const string host = @"C:\ProgramData\Kit\beamyourscreen-host.exe", viewer = @"C:\ProgramData\Kit\beamyourscreen.exe";
        var f = Assert.Single(Remote(Row("Amcache", 0, "beamyourscreen-host.exe", host), Row("Prefetch", 5, "BEAMYOURSCREEN.EXE", viewer)));
        Assert.StartsWith("A fost pornit un program cu numele de fișier „beamyourscreen.exe”, nume aflat în lista publică", f.PlainWhat);
        Assert.Equal("beamyourscreen.exe", f.Process);
        Assert.Equal("Program cu un nume din lista publică LOLRMM a uneltelor de acces de la distanță: beamyourscreen.exe", f.Title);
        foreach (var text in new List<string>([f.Title, f.PlainWhat, f.ClassificationReason, .. f.AlternativeExplanations, .. f.SupportingEvidence.Select(e => e.Description)]))
        {
            Assert.DoesNotContain("BeamYourScreen", text);   // the name of the tool stands only where the text says that the list gives it
            Assert.DoesNotContain("acces la distanță", text);
        }
        Assert.Equal(1, f.Description.Split("BeamYourScreen").Length - 1);
        Assert.Contains("trecut în lista publică LOLRMM din 20 decembrie 2026 la unealta „BeamYourScreen”", f.Description);
        Assert.Equal("Pe calculator este un program al cărui nume apare în lista publică a uneltelor de acces de la distanță „beamyourscreen.exe”; asta nu arată că a fost folosit", PlainRuleSentences.Of(f)!.Value.Text);
        Assert.StartsWith("Aflați ce program este", OwnerActions.ForRule("REMOTE-TOOL-LISTED"));
    }

    /// <summary>R28-6: programs whose file name does not contain the name of their tool, so the generator left them out.</summary>
    [Theory]
    [InlineData("rserver3.exe", "RAdmin")]
    [InlineData("DWRCS.EXE", "DameWare")]
    [InlineData("AweSun.exe", "AweRay")]
    [InlineData("nxservice64.exe", "NoMachine")]
    [InlineData("fleetdeck_agent_svc.exe", "FleetDeck.io")]
    [InlineData("ROMServer.exe", "LiteManager")]
    [InlineData("nhostsvc.exe", "Netop Remote Control (Impero Connect)")]
    public void A_program_known_under_another_name_than_its_tool_is_recognised(string file, string tool)
    {
        var f = Assert.Single(Remote(Row("Amcache", 0, file, @"C:\ProgramData\Kit\" + file)));
        Assert.Equal(("REMOTE-TOOL-LISTED", Severity.Low), (f.RuleId, f.Severity));
        Assert.Contains($"la unealta „{tool}”", f.Description);
        Assert.Contains("de obicei legitime (suport tehnic, administrare), dar le folosesc și atacatorii", f.Description);
    }

    /// <summary>The list itself describes a few tools as malware or as known only from an intrusion: such a one is never told as an honest product, and an approval by name does not silence it.</summary>
    [Theory]
    [InlineData("TrustConnectAgent.exe", "TrustConnect")]
    [InlineData("DocConnect.Agent.exe", "TrustConnect")]
    [InlineData("RemoteAgentAgent.exe", "RemoteAgentAgent")]
    [InlineData("RodexAgent.exe", "Rodex RMM")]
    [InlineData("LightRmmAgentService.exe", "LightRmmAgent")]
    public void A_tool_that_the_list_knows_from_attacks_is_never_told_as_an_honest_one(string file, string tool)
    {
        var row = Row("Prefetch", 0, file, @"C:\Program Files\Kit\" + file);
        var f = Assert.Single(Remote(row));
        Assert.Equal((Severity.Medium, $"Program cu numele unei unelte cunoscute din atacuri (lista publică LOLRMM): {file.ToLowerInvariant()}"), (f.Severity, f.Title));
        Assert.Equal($"A fost pornit un program cu numele de fișier „{file.ToLowerInvariant()}”, nume aflat în lista publică LOLRMM a uneltelor de acces de la distanță, la o unealtă cunoscută din atacuri; de verificat ce program este și dacă este aprobat", f.PlainWhat);
        Assert.Contains($"la unealta „{tool}”; alt program poate avea același nume. Descrierea din listă nu arată un produs legitim, ci o unealtă cunoscută din atacuri; numele singur nu arată că este chiar ea.", f.Description);
        foreach (var calm in new[] { "de obicei legitime", "nu spune că programul este dăunător" }) Assert.DoesNotContain(calm, f.Description);
        Assert.DoesNotContain(f.AlternativeExplanations, a => a.Contains("legitim"));
        Assert.StartsWith("Nu ștergeți nimic", OwnerActions.For(f));
        var approved = Assert.Single(Remote(ProfileWithSoftware((tool, "Exemplu SRL", "", "")), row));
        Assert.Equal(Severity.Medium, approved.Severity);
        Assert.EndsWith("(aprobat în profil)", approved.Title);
    }

    /// <summary>Two trojans sold as tools of remote control stand in the list with one line that says nothing of attacks: they are not told as honest products either (review R34-2).</summary>
    [Theory]
    [InlineData("remcos.exe", "Remcos")]
    [InlineData("Sorillus Launcher.exe", "Sorillus")]
    public void A_tool_known_from_attacks_is_never_told_as_an_honest_one_although_the_list_says_nothing(string file, string tool)
    {
        var row = Row("Prefetch", 0, file, @"C:\ProgramData\Kit\" + file);
        var f = Assert.Single(Remote(row));
        Assert.Equal((Severity.Medium, $"Program cu numele unei unelte cunoscute din atacuri (lista publică LOLRMM): {file.ToLowerInvariant()}"), (f.Severity, f.Title));
        Assert.Contains($"la unealta „{tool}”; alt program poate avea același nume. Unealta cu acest nume este cunoscută mai ales din atacuri, deși lista nu o spune; numele singur nu arată că este chiar ea.", f.Description);
        foreach (var other in new[] { "de obicei legitime", "nu spune că programul este dăunător", "Descrierea din listă nu arată un produs legitim" }) Assert.DoesNotContain(other, f.Description);
        Assert.DoesNotContain(f.AlternativeExplanations, a => a.Contains("legitim"));
        Assert.StartsWith("Nu ștergeți nimic", OwnerActions.For(f));
        Assert.Equal(Severity.Medium, Assert.Single(Remote(ProfileWithSoftware((tool, "Exemplu SRL", "", "")), row)).Severity);
    }

    [Fact]
    public void A_service_is_read_with_its_wrapper_and_other_rows_with_the_name_say_nothing()
    {
        Assert.Equal("REMOTE-TOOL-LISTED", Assert.Single(Remote(Sys(7045, 0, "Service Control Manager", ("ServiceName", "x"), ("ImagePath", "\"" + Path1 + "\" -service")))).RuleId);
        Assert.Equal("REMOTE-TOOL-LISTED", Assert.Single(Remote(Sys(7045, 0, "Service Control Manager", ("ServiceName", "x"), ("ImagePath", "cmd.exe /c \"" + Path1 + "\"")))).RuleId);
        Assert.Empty(Remote(Row("Amcache", 0, "viewer.exe", @"C:\Program Files\AnyViewer.exe\viewer.exe"), Row("Amcache", 0, "myanyviewer.exe", @"C:\x\myanyviewer.exe"), Row("FileSystem", 0, "", Path1)));
    }

    [Fact]
    public void A_curated_tool_is_never_said_twice_and_a_listed_one_does_not_raise_it()
    {
        Assert.Equal("REMOTE-TOOL-PRESENT", Assert.Single(Remote(Row("Amcache", 0, "anydesk.exe", @"C:\Program Files (x86)\AnyDesk\AnyDesk.exe"))).RuleId);
        var both = Remote(Row("Amcache", 0, "anydesk.exe", @"C:\Program Files (x86)\AnyDesk\AnyDesk.exe"), Row("Amcache", 5, "anyviewer.exe", Path1));
        Assert.Equal(["REMOTE-TOOL-LISTED", "REMOTE-TOOL-PRESENT"], both.Select(f => f.RuleId).Order());
        Assert.All(both, f => Assert.Equal(Severity.Low, f.Severity));   // two curated tools within 24 h are Medium
        // a program the curated catalogue learns later (a data pack) is left to it
        var learned = new RemoteToolRow { Id = "x", Name = "AnyViewer", Aliases = ["anyviewer"], Executables = ["anyviewer.exe"] };
        var data = new Wp11Data { Agents = Wp11Data.Default.Agents, Lists = Wp11Data.Default.Lists, Tools = new() { Tools = [.. Wp11Data.Default.Tools.Tools, learned] } };
        Assert.Equal("REMOTE-TOOL-PRESENT", Assert.Single(Run([Row("Amcache", 0, "anyviewer.exe", Path1)], data: data)).RuleId);
    }

    [Fact]
    public void A_program_approved_in_the_profile_is_informative_only_where_the_approval_covers_it()
    {
        var approved = Assert.Single(Remote(ProfileWithSoftware(("AnyViewer", "Exemplu SRL", "", "")), Row("Amcache", 0, "anyviewer.exe", Path1)));
        Assert.Equal(Severity.Info, approved.Severity);
        Assert.EndsWith("(aprobat în profil)", approved.Title);
        Assert.Equal(Severity.Low, Assert.Single(Remote(ProfileWithSoftware(("AnyViewer", "Exemplu SRL", "", "")), Row("Amcache", 0, "anyviewer.exe", @"C:\Users\user\Downloads\AnyViewer.exe"))).Severity);
    }

    [Fact]
    public void Hostile_paths_are_shown_harmless_and_a_flood_of_rows_cites_a_few()
    {
        var rows = Enumerable.Range(0, 3_000).Select(i => Row("Amcache", i, "anyviewer.exe", "C:\\" + new string('a', 5_000) + i + "\u202E\n\0\\AnyViewer.exe")).ToArray();
        var f = Assert.Single(Remote(rows));
        Assert.True(f.Description.Length < 4_000, $"{f.Description.Length}");
        foreach (var text in new[] { f.Title, f.PlainWhat, f.Description, f.File }) Assert.DoesNotContain(text, c => char.IsControl(c) || c == '\u202E');
        Assert.True(f.SupportingEvidence.Count <= 14);
    }

    public static TheoryData<string, string> Refused() => new()
    {
        { List(Tool("A\u202Eb", "anyviewer.exe")), "caractere ascunse" },
        { List(Tool(new string('a', 10_000), "anyviewer.exe")), "prea lung" },
        { List(Tool("A", new string('a', 10_000) + ".exe")), "nume simplu de program" },
        { List(Tool("A", @"C:\x\anyviewer.exe")), "nume simplu de program" },
        { List(Tool("A", "anyviewer*.exe")), "nume simplu de program" },
        { List(Tool("A", "anyviewer.dll")), "nume simplu de program" },
        { List(Tool("A", "any\u0007viewer.exe")), "nume simplu de program" },
        { List(Tool("A", "")), "nume simplu de program" },
        { List("\"A\":[1]"), "nume simplu de program" },
        { List(Tool("A", "abc1.exe")), "prea scurt sau prea obișnuit" },
        { List(Tool("A", "Agent.exe")), "prea scurt sau prea obișnuit" },
        { List(Tool("A", "anyviewer.exe") + "," + Tool("B", "ANYVIEWER.EXE")), "de două ori" },
        { List("\"A\":\"anyviewer.exe\""), "nu are fișiere" },
        { List(""), "nicio unealtă" },
        { List(Tool("A", "anyviewer.exe"), attacks: "[\"B\"]"), "nu este între uneltele listei" },
        { List(Tool("A", "anyviewer.exe"), attacks: "[\"A\",\"A\"]"), "nu este între uneltele listei" },
        { List(Tool("A", "anyviewer.exe"), attacks: "[1]"), "nu este între uneltele listei" },
        { List(Tool("A", "anyviewer.exe"), attacks: "{}"), "cunoscute din atacuri lipsesc" },
        { List(Tool("A", "anyviewer.exe"), unsaid: "{}"), "cunoscute din atacuri lipsesc" },
        { List(Tool("A", "anyviewer.exe"), unsaid: "[\"B\"]"), "nu este între uneltele listei" },
        { List(Tool("A", "anyviewer.exe"), attacks: "[\"A\"]", unsaid: "[\"A\"]"), "apare de două ori" },
        { List(Tool("A", "anyviewer.exe"), commit: "main"), "versiunea listei" },
        { List(Tool("A", "anyviewer.exe"), date: "20.12.2026"), "data listei" },
        { "{\"commit\":\"" + Commit + "\",\"date\":\"2026-12-20\"}", "uneltele lipsesc" },
        { "[]", "versiunea listei" },
    };

    [Theory, MemberData(nameof(Refused))]
    public void A_list_the_generator_could_not_have_written_is_refused_whole_and_said(string json, string reason)
    {
        Assert.Contains(reason, Assert.Throws<FormatException>(() => RemoteAccessNames.Parse(json)).Message);
        var gap = RemoteAccessNames.Gap(() => RemoteAccessNames.Parse(json))!;
        Assert.Equal(("Lista uneltelor de acces de la distanță (LOLRMM)", EvidenceStatus.Failed), (gap.Artifact, gap.Status));
        Assert.StartsWith("lista din program nu a putut fi citită: ", gap.Reason);
    }

    [Fact]
    public void A_list_that_can_be_read_leaves_no_gap_and_damaged_JSON_does()
    {
        Assert.Null(RemoteAccessNames.Gap());
        Assert.NotNull(RemoteAccessNames.Gap(() => RemoteAccessNames.Parse("{\"commit\":")));
    }
}
