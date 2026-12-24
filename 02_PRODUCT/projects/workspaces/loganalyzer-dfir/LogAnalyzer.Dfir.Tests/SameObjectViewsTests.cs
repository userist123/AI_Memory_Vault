using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Analysis;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review Z1-H1: two views are one object only when every fact the reader is told is the same; what a joined view told stays readable.
/// Every scenario goes through <see cref="Correlation.Run(IEnumerable{TimelineEvent})"/>, as the pipeline does.
/// </summary>
public class SameObjectViewsTests
{
    private const string Exe = @"C:\ProgramData\App\upd.exe";
    private const string Good = @"C:\Windows\System32\cmd.exe /c C:\ProgramData\App\backup.bat", Evil = @"C:\Windows\System32\cmd.exe /c C:\Users\Public\evil.bat";

    private static string TaskXml(params (string Command, string Arguments)[] actions) =>
        "<Task><Actions>" + string.Concat(actions.Select(a => $"<Exec><Command>{a.Command}</Command><Arguments>{a.Arguments}</Arguments></Exec>")) + "</Actions></Task>";

    private static TimelineEvent Created(params (string, string)[] actions) =>
        Sec(4698, 0, ("TaskName", @"\Backup"), ("SubjectUserName", "ana"), ("TaskContent", TaskXml(actions)));

    private static TimelineEvent Stored(string command, string arguments, int index = 1) => new()
    {
        Time = Timestamp.FromUtc(T0, "", "test"), Source = "ScheduledTask", EvidenceId = "EV-XML", Locator = $"Actions/Exec[{index}]", Summary = "t",
        Task = @"\Backup", Path = command.Trim('"'), Fields = new Dictionary<string, string> { ["Command"] = command, ["Arguments"] = arguments, ["ActionType"] = "Exec" },
    };

    private static TimelineEvent Hive(string image, string dll = "", string start = "Auto", string evidence = "EV-SYS", string account = "LocalSystem") => new()
    {
        Time = Timestamp.FromUtc(T0, "", "test"), Source = "Service", EvidenceId = evidence, Locator = @"SYSTEM\Upd", Summary = "t", Service = "Upd", Path = CommandLine.Executable(image), User = account,
        Fields = new Dictionary<string, string> { ["ImagePath"] = image, ["ServiceDll"] = dll, ["StartMode"] = start },
    };

    private static TimelineEvent Installed(double minute, string image, string start = "auto start") =>
        Sys(7045, minute, "Service Control Manager", ("ServiceName", "Upd"), ("ImagePath", image), ("StartType", start), ("AccountName", "LocalSystem"));

    private static TimelineEvent Audited(double minute, string image, string who) =>
        Sec(4697, minute, ("ServiceName", "Upd"), ("ServiceFileName", image), ("ServiceStartType", "2"), ("ServiceAccount", "LocalSystem"), ("SubjectUserName", who));

    private static List<Finding> Of(params TimelineEvent[] e) => Correlation.Run(e).Where(f => f.RuleId.StartsWith("PERSIST-", StringComparison.Ordinal)).ToList();

    private static string Text(Finding f) => string.Join("\n", new[] { f.Title, f.PlainWhat, f.Description, f.User }.Concat(f.Limitations));

    private static void AllSayTheyDiffer(List<Finding> found, int count)
    {
        Assert.Equal(count, found.Count);
        Assert.All(found, f => Assert.Single(f.Limitations, l => l.StartsWith("Vederile diferă", StringComparison.Ordinal)));
    }

    [Fact]
    public void Other_arguments_to_cmd_in_the_stored_task_are_a_second_finding()
    {
        var found = Of(Created((@"C:\Windows\System32\cmd.exe", @"/c C:\ProgramData\App\backup.bat")), Stored(@"C:\Windows\System32\cmd.exe", @"/c C:\Users\Public\evil.bat"));
        AllSayTheyDiffer(found, 2);
        Assert.All(found, f => Assert.Contains("evil.bat", Text(f)));
    }

    [Fact]
    public void Every_action_of_a_task_is_compared_not_only_the_first()
    {
        // the event has both actions, the stored definition only the first: not the same task definition
        var found = Of(Created((@"C:\Windows\System32\cmd.exe", @"/c C:\ProgramData\App\backup.bat"), (@"C:\Users\Public\evil.bat", "")),
            Stored(@"C:\Windows\System32\cmd.exe", @"/c C:\ProgramData\App\backup.bat"));
        AllSayTheyDiffer(found, 2);
        Assert.All(found, f => Assert.Contains("evil.bat", Text(f)));
    }

    [Fact]
    public void A_task_with_two_actions_seen_twice_is_one_finding_that_tells_both()
    {
        var found = Of(Created((@"C:\Windows\System32\cmd.exe", @"/c C:\ProgramData\App\backup.bat"), (@"C:\Users\Public\evil.bat", "")),
            Stored(@"C:\Windows\System32\cmd.exe", @"/c C:\ProgramData\App\backup.bat"), Stored(@"C:\Users\Public\evil.bat", "", 2));
        var f = Assert.Single(found);
        Assert.Contains("backup.bat", Text(f));
        Assert.Contains("evil.bat", Text(f));
    }

    [Fact]
    public void Quotes_case_and_SystemRoot_are_not_a_difference()
    {
        var f = Assert.Single(Of(Created((@"%SystemRoot%\System32\cmd.exe", @"/c ""C:\ProgramData\App\Backup.bat""")),
            Stored(@"""c:\windows\system32\CMD.exe""", @"/C   c:\programdata\app\backup.bat")));
        Assert.Contains("ana", Text(f));
        Assert.Contains(f.Limitations, l => l.StartsWith("Același obiect", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_installations_are_two_findings_with_both_accounts_and_arguments()
    {
        var found = Of(Audited(0, Exe, "ana"), Audited(9 * 24 * 60, Exe + " -connect 203.0.113.9:443", "mihai"));
        AllSayTheyDiffer(found, 2);
        Assert.Contains(found, f => f.PlainWhat.Contains("mihai"));
        Assert.All(found, f => Assert.Contains("203.0.113.9", Text(f)));
    }

    [Fact]
    public void The_same_command_installed_twice_is_two_events()
    {
        var found = Of(Installed(0, Exe), Installed(9 * 24 * 60, Exe));
        Assert.Equal(2, found.Count);
        // only the time differs: nothing to tell as a difference
        Assert.All(found, f => Assert.DoesNotContain(f.Limitations, l => l.StartsWith("Vederile diferă", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_7045_and_its_4697_are_one_finding_that_keeps_the_account()
    {
        var f = Assert.Single(Of(Installed(0, Exe), Audited(0.05, Exe, "ana")));
        Assert.Contains("„ana”", f.PlainWhat);
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.Equal(new DateTimeOffset(T0.AddSeconds(3), TimeSpan.Zero), f.FirstSeenUtc);
    }

    [Fact]
    public void Another_ServiceDll_in_a_second_hive_is_told()
    {
        const string Svchost = @"C:\Windows\System32\svchost.exe -k netsvcs";
        var found = Of(Hive(Svchost, @"C:\ProgramData\good.dll"), Hive(Svchost, @"C:\ProgramData\evil.dll", evidence: "EV-SYS2"));
        AllSayTheyDiffer(found, 2);
        Assert.All(found, f => Assert.Contains("evil.dll", Text(f)));
    }

    [Fact]
    public void A_changed_start_type_is_a_difference()
    {
        var found = Of(Installed(0, Exe), Hive(Exe, start: "Disabled"));
        AllSayTheyDiffer(found, 2);
    }

    [Fact]
    public void Other_arguments_to_any_program_are_a_difference()
    {
        var found = Of(Installed(0, @"C:\ProgramData\App\python.exe C:\ProgramData\App\a.py"), Hive(@"C:\ProgramData\App\python.exe C:\ProgramData\App\b.py"));
        AllSayTheyDiffer(found, 2);
    }

    [Fact]
    public void One_install_seen_in_the_event_and_the_registry_is_still_one_finding_with_what_both_told()
    {
        var f = Assert.Single(Of(Installed(0, Exe), Hive(Exe)));
        // the second view is a proof, told among the details and never among the limits (tester P3-15)
        Assert.Matches(@" Registrul \(SYSTEM\) \(EV-SYS\) confirmă, cu ora [^:]+:[^:]+: .*Upd \(", f.Description);
        Assert.DoesNotContain(f.Limitations, l => l.Contains("Upd (", StringComparison.Ordinal));
    }

    private static Finding LiveService(string path, string start = "Auto") => new()
    {
        FindingId = "F-0900", RuleId = "LIVE-SERVICE-USERPATH", Title = "Serviciu configurat dintr-o locație în care utilizatorii pot scrie: Upd", Severity = Severity.High,
        File = path, User = "LocalSystem", Description = $"Upd: {path} ({start}, Running, cont LocalSystem).", SupportingEvidence = [new EvidenceRef("EV-LIVE", "Services[Upd]", "s")],
    };

    /// <summary>The pipeline runs the step a second time with the snapshot.</summary>
    private static List<Finding> WithSnapshot(Finding live, params TimelineEvent[] events) =>
        SameObjectMerge.Merge([.. Correlation.Run(events).Where(f => f.RuleId.StartsWith("PERSIST-", StringComparison.Ordinal)), live], events).Findings;

    [Fact]
    public void One_install_seen_in_event_registry_and_snapshot_is_one_finding()
    {
        var f = Assert.Single(WithSnapshot(LiveService(Exe), Installed(0, Exe), Audited(0.05, Exe, "ana"), Hive(Exe)));
        Assert.Contains("„ana”", f.PlainWhat);
        Assert.DoesNotContain(f.Limitations, l => l.StartsWith("Vederile diferă", StringComparison.Ordinal));
    }

    [Fact]
    public void A_snapshot_with_other_arguments_or_another_start_type_stays_apart()
    {
        AllSayTheyDiffer(WithSnapshot(LiveService(Exe + " -x"), Installed(0, Exe), Hive(Exe)), 2);
        AllSayTheyDiffer(WithSnapshot(LiveService(Exe, "Disabled"), Installed(0, Exe), Hive(Exe)), 2);
    }
}
