using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review Z1-H2, Z1-M3 and the script-host item: tables of command lines with the level each must get from the shipped rules. Every event is synthetic.
/// </summary>
public sealed class WebShellRuleTableTests
{
    private static readonly Lazy<DetectionEngine> Engine = new(() => DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules")));

    private const string Sql = "sqlservr.exe";
    private static readonly string[] WebParents = ["w3wp.exe", "httpd.exe", "nginx.exe", "tomcat9.exe", "php-cgi.exe"];

    private static TimelineEvent Event(string channel, int id, params (string Name, string Value)[] fields) => new()
    {
        Time = Timestamp.Unknown(), Source = "EventLog:" + channel, EventId = id.ToString(), EvidenceId = "EV-1", Locator = "EventRecordID=1", Summary = "s", Host = "LAB-PC",
        Fields = fields.ToDictionary(x => x.Name, x => x.Value, StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>The same start as Security 4688 and as Sysmon 1; a null command line is a station without command-line auditing.</summary>
    private static TimelineEvent[] Starts(string image, string? line, string parent)
    {
        var path = @"C:\Windows\System32\" + image;
        var security = new List<(string, string)> { ("NewProcessName", path), ("ParentProcessName", @"C:\apps\" + parent) };
        var sysmon = new List<(string, string)> { ("Image", path), ("ParentImage", @"C:\apps\" + parent), ("OriginalFileName", image) };
        if (line is not null) { security.Add(("CommandLine", line)); sysmon.Add(("CommandLine", line)); }
        return [Event("Security", 4688, [.. security]), Event("Microsoft-Windows-Sysmon/Operational", 1, [.. sysmon])];
    }

    private static string[] Files(TimelineEvent e) =>
        Engine.Value.Run([e], [], _ => []).Select(r => Path.GetFileName(Engine.Value.Rules.First(x => x.RuleId == r.RuleId).Source)!).Order().ToArray();

    // the program, its command line, the level under a web server, the level under SQL Server: H = the reconnaissance rule, M = the shell rule, - = neither
    public static TheoryData<string, string?, char, char> Table => new()
    {
        { "cmd.exe", "cmd /c whoami", 'H', 'H' },
        { "cmd.exe", "cmd /c ipconfig/all", 'H', 'H' },
        { "cmd.exe", "cmd /c whoami/priv", 'H', 'H' },
        { "cmd.exe", "cmd /c tasklist/svc", 'H', 'H' },
        { "cmd.exe", "cmd /c @whoami", 'H', 'H' },
        { "cmd.exe", "cmd /c ipconfig,/all", 'H', 'H' },
        { "cmd.exe", "cmd /c systeminfo;echo", 'H', 'H' },
        { "cmd.exe", "cmd /c netstat=-ano", 'H', 'H' },
        { "cmd.exe", "cmd /c \"whoami\"", 'H', 'H' },
        { "cmd.exe", "cmd /c whoami^ /all", 'H', 'H' },
        { "cmd.exe", "cmd /c dir&whoami", 'H', 'H' },
        { "cmd.exe", "cmd /c whoami|findstr x", 'H', 'H' },
        { "cmd.exe", "cmd /c (quser)", 'H', 'H' },
        { "cmd.exe", "cmd /c\tnltest\t/dclist:x", 'H', 'H' },
        { "cmd.exe", "cmd /c net users", 'H', 'H' },
        { "cmd.exe", "cmd /c whoami.", 'H', 'H' },
        { "cmd.exe", "cmd /c net user/add x y", 'H', 'H' },
        { "cmd.exe", @"cmd /c net use \\203.0.113.4\c$", 'H', 'H' },
        { "whoami.exe", "whoami /all", 'H', 'H' },
        { "ipconfig.exe", null, 'H', 'H' },
        { "tasklist.exe", "tasklist /svc", 'H', 'H' },
        { "arp.exe", "arp -a", 'H', 'H' },
        { "net.exe", "net user", 'H', 'H' },
        { "net1.exe", "net1 localgroup administrators", 'H', 'H' },
        { "net.exe", @"net use \\203.0.113.4\c$", 'H', 'H' },
        { "net.exe", @"""C:\Windows\System32\net.exe"" use \\srv\ADMIN$ /user:x y", 'H', 'H' },
        { "net.exe", null, 'M', 'M' },
        { "net.exe", @"net use \\203.0.113.4\share", 'M', 'M' },
        { "net.exe", @"net use Z: \\srv\share /user:x y", 'M', 'M' },
        { "net.exe", "net start", 'M', 'M' },
        { "net.exe", @"net use Z: \\server\share", '-', '-' },
        { "net.exe", @"net use \\server\share", '-', '-' },
        { "net.exe", @"net use * \\server\share\sub /persistent:no", '-', '-' },
        { "cmd.exe", null, 'M', 'M' },
        { "cmd.exe", "cmd /c convert a.png b.jpg", 'M', 'M' },
        { "cmd.exe", @"cmd /c del C:\data\whoami\a.txt", 'M', 'M' },
        { "cmd.exe", @"cmd /c type C:/logs/netstat/a.log", 'M', 'M' },
        { "cmd.exe", @"cmd /c net use Z: \\server\share", 'M', 'M' },
        { "cmd.exe", @"cmd /c net use \\internet\share", 'M', 'M' },
        { "cmd.exe", "cmd /c copy quser-report.txt d:\\", 'M', 'M' },
        { "cmd.exe", "cmd /c ping internet.example.invalid", 'M', 'M' },
        { "cmd.exe", @"cmd /c \\internet-fs\netstatistics\copy.cmd", 'M', 'M' },
        { "powershell.exe", "powershell -c x", 'H', 'M' },
        { "pwsh.exe", "pwsh -enc AAAA", 'H', 'M' },
        { "cmd.exe", "cmd /c powershell -c Get-Date", 'H', 'M' },
        { "cmd.exe", "cmd /c powershell/c x", 'H', 'M' },
        { "csc.exe", "csc.exe /noconfig", '-', '-' },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void A_server_process_gets_the_level_of_the_table(string image, string? line, char web, char sql)
    {
        foreach (var (parent, level, pair) in WebParents.Select(p => (p, web, "webserver")).Append((Sql, sql, "sqlserver")))
        {
            string[] expected = level switch { 'H' => [$"win_{pair}_starts_recon.yml"], 'M' => [$"win_{pair}_starts_shell.yml"], _ => [] };
            foreach (var e in Starts(image, line, parent))
                Assert.Equal(expected, Files(e).Where(f => f.Contains("server_starts")));
        }
    }

    [Theory]
    [InlineData("wmic process call create calc", false)]
    [InlineData("wmic /node:10.0.0.5 process call create \"wmic /node:. process list\"", true)]
    [InlineData("wmic /node:.,10.0.0.5 process call create calc", true)]
    [InlineData("wmic /node:\"10.0.0.5\",\"localhost\" process call create calc", true)]
    [InlineData("wmic /node:localhost , 10.0.0.5 process call create calc", true)]
    [InlineData("wmic /node:localhost /node:10.0.0.5 process call create calc", true)]
    [InlineData("wmic /node:@list.txt process call create calc", true)]
    [InlineData("wmic \"/node:10.0.0.5\" process call create calc", true)]
    [InlineData("wmic /node:\"localhost\" process call create calc", false)]
    [InlineData("wmic /node: . process call create calc", false)]
    [InlineData("wmic /node:localhost,127.0.0.1 process call create calc", false)]
    [InlineData("wmic \"/node:localhost\" process call create calc", false)]
    [InlineData("wmic process call create \"wmic /node:10.0.0.5 process list\"", false)]
    public void Only_the_nodes_before_process_call_create_say_where(string line, bool remote)
    {
        foreach (var e in Starts("wmic.exe", line, "explorer.exe"))
            Assert.Equal(remote ? "win_wmi_remote_process_create.yml" : "win_wmi_process_create.yml",
                Assert.Single(Files(e), f => f.StartsWith("win_wmi_", StringComparison.Ordinal) && f.EndsWith("process_create.yml", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(@"cscript //nologo C:\Users\John Doe\AppData\Local\Temp\a.vbs", true)]
    [InlineData(@"wscript C:\Users\user\Downloads\nota de plata.js", true)]
    [InlineData(@"wscript C:\Users\user\Downloads\new folder\x.js", true)]
    [InlineData(@"wscript %TEMP%\my file.vbs", true)]
    [InlineData(@"wscript C:\Users\user\Downloads\x.vbs//b", true)]
    [InlineData(@"wscript C:\Users\user\Downloads\x.vbs//nologo", true)]
    [InlineData(@"wscript C:\Users\user\Downloads\x.vbs,arg", true)]
    [InlineData(@"wscript /e:jscript C:\Users\user\Downloads\x.js:ads", true)]
    [InlineData(@"cscript C:\Scripts\logon.vbs /log:C:\Windows\Temp\logon.log", false)]
    [InlineData(@"cscript C:\Scripts\logon.vbs C:\Windows\Temp\logon.log", false)]
    [InlineData(@"cscript C:\Windows\Temp\in.txt C:\Scripts\a.js", false)]
    [InlineData(@"cscript C:\Windows\Temp\in data //nologo a.js", false)]
    [InlineData("wscript \"C:\\Temp\\in\" \"C:\\Scripts\\a.js\"", false)]
    public void A_script_from_Downloads_or_Temp_is_found_with_spaces_and_switches(string line, bool fires)
    {
        foreach (var e in Starts("wscript.exe", line, "explorer.exe"))
            Assert.Equal(fires, Files(e).Contains("win_script_host_download_temp.yml"));
    }
}
