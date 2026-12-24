using System.Diagnostics;
using System.Text;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The command line and the script are written by whoever runs them, also by somebody who wants the judge to hang, to stop or to look away. The commands are texts: nothing runs them.
/// In the texts „¦” is taken out (see <see cref="ProtectionCommandsTableTests"/>).
/// </summary>
public sealed class ProtectionCommandsHostileTests(ITestOutputHelper output)
{
    private static string Text(string line) => line.Replace("¦", "");
    private static string Rep(string unit, int length) => string.Concat(Enumerable.Repeat(unit, Math.Max(length, 0) / unit.Length + 1))[..Math.Max(length, 0)];
    private static string Base64(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
    private static string Acts(IEnumerable<ProtectionChange> changes) => string.Join(' ', changes.Select(c => c.Act.ToString()).Distinct().Order(StringComparer.Ordinal));

    /// <summary>Runs on a thread with half the stack of the window of the application: a text that leads the judge ever deeper ends the whole program, not only the test.</summary>
    private static void OnSmallStack(Action run)
    {
        Exception? failed = null;
        var thread = new Thread(() => { try { run(); } catch (Exception ex) { failed = ex; } }, 512 * 1024);
        thread.Start();
        thread.Join();
        if (failed is not null) throw new InvalidOperationException(failed.ToString(), failed);
    }

    // ---------------------------------------------------------------- neither time nor memory

    private static readonly Dictionary<string, Func<int, string>> Shapes = new()
    {
        ["brackets of cmd behind each other"] = n => "cmd /c " + new string('(', n / 6) + "echo a" + Rep(")|cmd", n / 6 * 5),
        ["the same, a few brackets, many times"] = n => "cmd /c " + Rep(new string('(', 24) + "echo a" + Rep(")|cmd", 120) + "&", n),
        ["brackets that write more at each step"] = n => "cmd /c " + new string('(', n / 14) + "echo a" + Rep(")|cmd&echo b", n / 14 * 12),
        ["brackets written to a script"] = n => "cmd /c " + Rep("(echo a&echo b)>a.bat&a.bat&", n),
        ["powershell in powershell"] = n => Rep("powershell -Command ", n),
        ["powershell in quotation marks"] = n => Rep("powershell -Command \"", n),
        ["cmd in cmd"] = n => Rep("cmd /c ", n),
        ["for in for"] = n => "cmd /c " + Rep("for %a in (x) do ", n),
        ["for in brackets"] = n => "cmd /c " + Rep("for %a in (1 2 3) do (", n),
        ["for beside for"] = n => "cmd /c " + Rep("for %a in (x y) do z %a&", n),
        ["for without in"] = n => "cmd /c " + Rep("for a&", n),
        ["for with many values and commands"] = n => $"cmd /c for %a in ({string.Join(' ', Enumerable.Range(0, n / 14).Select(i => "s" + i))}) do ({Rep("sc stop %a&", n / 2)})",
        ["for /f in for /f"] = n => "cmd /c " + Rep("for /f %a in ('", n),
        ["if"] = n => "cmd /c " + Rep("if exist x ", n),
        ["if in brackets"] = n => "cmd /c " + Rep("if x==x (", n),
        ["if and else"] = n => "cmd /c " + Rep("if a (sc stop b) else ", n),
        ["&&"] = n => "cmd /c " + Rep("a&&", n),
        ["shells behind a pipe"] = n => "cmd /c echo a" + Rep("|cmd", n),
        ["iex behind a pipe"] = n => "'a'" + Rep("|iex", n),
        ["quotation marks"] = n => Rep("\"", n),
        ["both quotation marks"] = n => Rep("'\"", n),
        ["backticks"] = n => Rep("`", n),
        ["texts that hold each other"] = n => Rep("$a='$a $b';$b='$a';iex $a;", n),
        ["a variable with many values, stopped"] = n => Rep("$k='a';", n / 2) + Rep("spsv $k;", n / 2),
        ["a variable with many values, in cmd"] = n => Rep("$k='a';", n / 2) + Rep("cmd /c $k;", n / 2),
        ["a variable with many values, started"] = n => Rep("$k='a';", n / 2) + Rep("start $k;", n / 2),
        ["a variable with many values, given to Defender"] = n => Rep("$k='a';", n / 2) + Rep(Text("Set-Mp¦Preference $k;"), n / 2),
        ["a table with many values, given to Defender"] = n => Rep("$k='a';", n / 2) + Text("Set-Mp¦Preference ") + Rep("@k ", n / 2),
        ["a variable with many services"] = n => Rep("$k=gsv x;", n / 2) + Rep("$k.Stop();", n / 2),
        ["a variable with many values, run"] = n => Rep("$k='a';", n / 2) + Rep("iex \"$k$k$k\";", n / 2),
        ["a variable with many values, written to a script"] = n => Rep("$k='a';", n / 2) + Rep("Set-Content a.ps1 $k;.\\a.ps1;", n / 2),
        ["foreach with the same variable"] = n => Rep("foreach($s in 'a','b'){Stop-Service $s};", n),
        ["variables that lead to each other"] = n => "$a0=1;" + string.Concat(Enumerable.Range(1, n / 16).Select(i => $"$a{i}=$a{i - 1};")) + $"iex $a{n / 16}",
        ["iex in iex"] = n => Rep("iex (", n),
        ["Base64 in Base64"] = n => { var t = "sc stop x"; for (var next = t; next.Length <= n; next = "powershell -enc " + Base64(t)) t = next; return t; },
        ["Base64 many times"] = n => Rep("powershell -enc " + Base64("sc stop x") + ";", n),
        ["the name of a command"] = n => Rep("sc ", n),
        ["a command without its service"] = n => "cmd /c " + Rep("sc stop ", n),
        ["the old firewall command"] = n => "netsh " + Rep("firewall set opmode x ", n),
        ["$("] = n => Rep("$(", n),
        ["a table in a table"] = n => Rep("@{a=", n),
        ["a long list behind a pipe"] = n => Rep("'a',", n / 2) + "'b'|%{" + Rep("spsv $_;", n / 2) + "}",
        ["registry values through .NET"] = n => $"[R]::SetValue('HKLM\\services\\{new string('a', n / 2)}',{Rep("'Start',4,", n / 2)}1)",
        ["registry values by name"] = n => $"sp -Path x -Name {Rep("a,", n / 2)}a -Value {new string('1', n / 2)}",
        ["services stopped by a method"] = n => Rep("(gsv x).Stop() ", n),
        ["patterns of names"] = n => "Stop-Service " + Rep("*abc* ", n),
        ["one long pattern"] = n => "Stop-Service " + Rep("*a*b*c", n),
        ["a word that is all ="] = n => Rep("a=", n),
        ["the end of a comment"] = n => Rep("#>", n),
        ["the start of a comment"] = n => Rep("<#", n),
        ["quotation marks of wmic"] = n => $"wmic service where {Rep("'a b' ", n)} call stopservice",
    };

    public static TheoryData<string> ShapeNames => new(Shapes.Keys);

    /// <summary>
    /// R16A-H1 and L2. The brackets doubled the work with each one more: 157 characters took 18 seconds and 33 GB. The time is that of the best of three runs and its limit is wide, for the
    /// machine that builds is shared; what is allocated does not depend on it, and grows with the work.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShapeNames))]
    public void No_text_holds_the_judge(string shape)
    {
        OnSmallStack(() =>
        {
            ProtectionCommands.InText("sc stop x");   // the data of the rules is loaded once
            foreach (var (length, limit, megabytes) in new[] { (150, 400, 20), (32_000, 1_500, 120), (200_000, 5_000, 400) })
            {
                var text = Shapes[shape](length);
                var ways = new (string Name, Action Read)[]
                {
                    ("text", () => ProtectionCommands.InText(text)), ("line", () => ProtectionCommands.InCommandLine(text)), ("script", () => ProtectionCommands.InScript(text)),
                    ("later part", () => ProtectionCommands.InScript(text, true)),
                };
                foreach (var (name, read) in ways)
                {
                    long best = long.MaxValue, before = GC.GetAllocatedBytesForCurrentThread();
                    read();
                    long allocated = (GC.GetAllocatedBytesForCurrentThread() - before) >> 20;
                    for (int i = 0; i < 3 && best > limit; i++)
                    {
                        var watch = Stopwatch.StartNew();
                        read();
                        best = Math.Min(best, watch.ElapsedMilliseconds);
                    }
                    output.WriteLine($"{length} {name}: {best} ms, {allocated} MB");
                    Assert.True(best <= limit, $"{length} {name}: {best} ms");
                    Assert.True(allocated <= megabytes, $"{length} {name}: {allocated} MB");
                }
            }
        });
    }

    /// <summary>No text ends the analysis with an error: „$x=;&amp; $x …” did.</summary>
    [Fact]
    public void No_text_ends_the_judge_with_an_error()
    {
        string[] signs =
        [
            "$x", "$x=", "=", "+=", ";", "&", "&&", "|", "||", "(", ")", "{", "}", "@{", "@(", "$(", "\"", "'", "`", "^", "\n", "\r\n", " ", " ", " ", "<#", "#>", "#", ">", "<", ">>", "2>&1", "a", "@x", "@'\n", "\n'@",
            "sc ", "stop ", "WinDefend", "%a", "for ", "in ", "do ", "/f ", "if ", "else ", "exist ", "==", "echo ", "cmd /c ", "powershell -c ", "-enc ", "iex ", "start ", ".Stop()", ".SetValue(", "::Create(", "reg add ", "/v Start ",
            "/d 4 ", "sp ", "-Name ", ",", "*", "x.ps1", "Set-Content ", "wevtutil ", "cl ", "wmic service ", "''", "\"\"", "foreach", "%{", "$_", "-", "/", "\\", "\0", "ș",
        ];
        OnSmallStack(() =>
        {
            var random = new Random(17);
            for (int n = 0; n < 6_000; n++)
            {
                var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => signs[random.Next(signs.Length)]));
                ProtectionCommands.Failed = null;
                ProtectionCommands.InText(text);
                ProtectionCommands.InCommandLine("cmd /c " + text);
                ProtectionCommands.InCommandLine(text, @"C:\Windows\System32\cmd.exe", "sc.exe");
                ProtectionCommands.InScript(text);
                ProtectionCommands.InScript(text, true);
                Assert.True(ProtectionCommands.Failed is null, $"„{text}”: {ProtectionCommands.Failed}");
            }
        });
        Assert.Equal("ServiceStopped", Acts(ProtectionCommands.InScript(Text("$x=;& $x;Stop-Service Win¦Defend"))));
        Assert.Equal("ServiceStopped", Acts(ProtectionCommands.InScript(Text("@{+=1};>$x=1;Stop-Service Win¦Defend"))));
    }

    // ---------------------------------------------------------------- never „nothing found” in silence

    private static ParsedEvent Session(int id, string provider, params (string Name, string Value)[] fields) => new()
    {
        EventId = id, TimeCreated = new DateTime(2027, 1, 11, 9, 0, 0, DateTimeKind.Utc), ProviderName = provider, MachineName = "LAB-PC", Level = "Information", Message = "",
        XmlData = "<EventData>" + string.Concat(fields.Select(f => $"<Data Name='{f.Name}'>{System.Net.WebUtility.HtmlEncode(f.Value)}</Data>")) + "</EventData>",
    };

    private static TimelineEvent Investigation(string channel, int id, params (string Name, string Value)[] fields) => new()
    {
        Time = Timestamp.FromUtc(new DateTime(2027, 1, 11, 9, 0, 0, DateTimeKind.Utc), "", "t"), Source = "EventLog:" + channel, EventId = id.ToString(), EvidenceId = "E",
        Locator = "EventRecordID=" + fields.Length, Summary = "s", Host = "LAB-PC", Fields = fields.ToDictionary(f => f.Name, f => f.Value),
    };

    [Theory]
    [InlineData("whoami", "")]                                 // nothing is found, and it is said that the text was not followed to its end
    [InlineData("sc.exe stop Win¦Defend", "ServiceStopped")]   // the words are found, with their doubt
    public void A_command_too_tangled_to_be_followed_is_said_to_be_so(string inside, string found)
    {
        // each variable holds the one before it, and the last one is run
        var line = $"powershell -c \"$a0='{Text(inside)}';{string.Concat(Enumerable.Range(1, 60).Select(i => $"$a{i}=$a{i - 1};"))}iex $a60\"";
        bool unread = false;
        var changes = ProtectionCommands.InCommandLine(line, unread: () => unread = true);
        Assert.True(unread);
        Assert.Equal(found, Acts(changes));
        Assert.All(changes, c => Assert.StartsWith(ProtectionCommands.Tangled + ": sc.exe stop WinDefend", c.Statement));

        var told = EventRules.Judge(Session(4688, "Microsoft-Windows-Security-Auditing", ("SubjectUserName", "ana"), ("NewProcessName", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), ("CommandLine", line)))!;
        Assert.Contains("Comandă prea lungă sau prea încâlcită pentru a fi citită până la capăt", told.Title + told.Seen);
        if (found.Length > 0) Assert.Contains("a recunoscut în el doar cuvintele comenzii", told.Caution);
        Assert.Contains(found.Length > 0 ? "(nu este sigur: aplicația a recunoscut doar cuvintele comenzii" : "o comandă prea lungă sau prea încâlcită", told.Plain);

        var counted = new List<TimelineEvent>();
        var event4688 = Investigation("Security", 4688, ("SubjectUserName", "ana"), ("NewProcessName", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), ("CommandLine", line));
        var findings = Correlation.Run([event4688], unread: counted);
        Assert.Same(event4688, Assert.Single(counted));
        Assert.Equal(found.Length > 0 ? 1 : 0, findings.Count(f => f.RuleId == "DEF-TAMPER"));
        if (found.Length > 0) Assert.Contains("(cere: comandă prea încâlcită sau prea lungă pentru a fi urmărită până la capăt, în care apar cuvintele: sc.exe stop WinDefend", findings.Single(f => f.RuleId == "DEF-TAMPER").Description);
    }

    /// <summary>The shape of R16A-H1 with sixty brackets: followed to its end, and what it hides is found without a doubt.</summary>
    [Fact]
    public void Brackets_inside_each_other_are_followed_to_the_command()
    {
        var line = "cmd /c " + new string('(', 60) + Text("echo sc stop Win¦Defend") + Rep(")|cmd", 300);
        var told = Assert.Single(ProtectionCommands.InCommandLine(line, unread: () => Assert.Fail("not followed")));
        Assert.Equal((ProtectionAct.ServiceStopped, "", Text("sc stop Win¦Defend")), (told.Act, told.Doubt, told.Statement));
    }

    [Fact]
    public void What_stands_after_the_text_that_is_read_is_still_looked_at()
    {
        bool unread = false;
        var changes = ProtectionCommands.InText(new string(' ', ProtectionCommands.MaxRead) + Text("\nStop-Service Win¦Defend"), () => unread = true);
        Assert.True(unread);
        Assert.Equal((ProtectionAct.ServiceStopped, ProtectionCommands.Tangled), (Assert.Single(changes).Act, changes[0].Doubt));
        // a text that was followed to there is not looked at a second time: its comments are still comments
        Assert.Empty(ProtectionCommands.InScript(Text("# Stop-Service Win¦Defend\n") + new string(' ', ProtectionCommands.MaxRead)));
        // an ordinary long text is followed to its end
        ProtectionCommands.InScript(Rep("Get-Service Spooler | Where-Object { $_.Status -eq 'Running' }\n", 190_000), unread: () => Assert.Fail("not followed"));
    }

    // ---------------------------------------------------------------- the later parts of a long script

    private static readonly string Hidden = Text("Set-Mp¦Preference -Disable¦RealtimeMonitoring $true\n# #>");

    /// <summary>R16A-M2: „#&gt;” in a later part hid everything before it, although no comment was open.</summary>
    [Fact]
    public void The_end_of_a_comment_hides_nothing_when_the_part_before_is_not_known()
    {
        var told = Assert.Single(ProtectionCommands.InScript(Hidden, continued: true));
        Assert.Equal((ProtectionAct.SwitchOff, ProtectionCommands.PerhapsComment), (told.Act, told.Doubt));
        Assert.Equal(Text("Set-Mp¦Preference -Disable¦RealtimeMonitoring $true"), told.Written);
        // what stands after the sign is run in both readings: no doubt
        Assert.Equal("", Assert.Single(ProtectionCommands.InScript(Text("text\n#>\nStop-Service Win¦Defend"), continued: true)).Doubt);
        // the quotation mark of an explanation does not swallow what stands after it, nor does a „#>” in a text
        Assert.Equal("", Assert.Single(ProtectionCommands.InScript(Text("don't\n#>\nStop-Service Win¦Defend"), continued: true)).Doubt);
        Assert.Single(ProtectionCommands.InScript(Text("Write-Host '#>'; Stop-Service Win¦Defend"), continued: true));
        // known: no comment was open, or one was
        Assert.Equal("", Assert.Single(ProtectionCommands.InScript(Hidden, continued: true, inComment: false)).Doubt);
        Assert.Empty(ProtectionCommands.InScript(Hidden, continued: true, inComment: true));
        Assert.Empty(ProtectionCommands.InScript(Text("Stop-Service Win¦Defend"), continued: true, inComment: true));

        var session = EventRules.Judge(Session(4104, "Microsoft-Windows-PowerShell", ("MessageNumber", "2"), ("MessageTotal", "2"), ("ScriptBlockText", Hidden)))!;
        Assert.Contains("Comandă de oprire a unei protecții Microsoft Defender", session.Title);
        Assert.Contains("partea dinaintea lui nu este cunoscută", session.Caution);
        Assert.DoesNotContain("nu este cunoscută", session.Item);
        Assert.EndsWith("(nu este sigur: textul poate fi doar o explicație din script)", session.Plain);
    }

    [Fact]
    public void The_parts_before_say_whether_a_part_begins_inside_a_comment()
    {
        static TimelineEvent Part(string script, int number, string text) => Investigation("Microsoft-Windows-PowerShell/Operational", 4104, ("ScriptBlockId", script), ("MessageNumber", number.ToString()), ("ScriptBlockText", text));
        bool? Second(params string[] before)
        {
            var parts = before.Select((t, i) => Part("a", i + 1, t)).Append(Part("a", before.Length + 1, "x")).ToList();
            return new ScriptParts(parts.AsEnumerable().Reverse()).InComment(parts[^1]);
        }
        Assert.True(Second("Get-Date\n<# explicație"));
        Assert.True(Second("Get-Date\n<# explicație", "tot explicație: it's"));
        Assert.False(Second("Get-Date\n<# explicație", "gata #>\nGet-Date"));
        Assert.False(Second("Get-Date"));
        Assert.False(Second("Write-Host '<#'"));
        Assert.False(Second("# <# rând explicat\nGet-Date"));
        Assert.False(Second("$t = @'\nit's <#\n'@\nGet-Date"));
        Assert.False(Second("$t = \"a`\" <#\""));
        Assert.Null(Second("<# explicație #"));   // the cut goes through the sign
        Assert.Null(Second("Get-Date <"));

        var alone = Part("b", 2, "x");
        Assert.Null(new ScriptParts([Part("a", 1, "<# a"), alone]).InComment(alone));
        Assert.Null(new ScriptParts([Part("b", 1, "<# a"), Part("b", 1, "altceva"), alone]).InComment(alone));
        Assert.True(new ScriptParts([Part("b", 1, "<# a"), Part("b", 1, "<# a"), alone]).InComment(alone));
    }

    // ---------------------------------------------------------------- what must be seen and what must not

    /// <summary>L: a command line, S: a script.</summary>
    [Theory]
    [InlineData("LogCleared", "L", "cmd /c for /f %a in ('wevt¦util el') do wevt¦util cl \"%a\"")]
    [InlineData("LogCleared", "L", "cmd.exe /c for /F \"tokens=*\" %1 in ('wevt¦util.exe el') DO wevt¦util.exe cl \"%1\"")]
    [InlineData("LogCleared", "L", "cmd /c for /f \"usebackq delims=\" %G in (`wevt¦util el`) do (wevt¦util cl \"%G\")")]
    [InlineData("LogCleared", "L", "cmd /c echo for /f %%x in ('wevt¦util el') do wevt¦util cl \"%%x\" > c.bat & c.bat")]
    [InlineData("LogCleared", "L", "cmd /c for %l in (Security System Application) do wevt¦util cl %l")]
    [InlineData("LogCleared", "L", "powershell -c \"wevt¦util el | Foreach-Object {wevt¦util cl $_}\"")]
    [InlineData("FirewallOff ServiceStopped", "L", "cmd /c for %s in (Win¦Defend mpssvc) do @net stop %s /y")]
    [InlineData("ServiceStopped", "L", "cmd /c for %s in (\"Win¦Defend\",\"Sense\") do (sc stop %s & sc config %s start= disabled)")]
    [InlineData("ServiceStopped", "L", "cmd /c for %s in (Win¦Defend Sense) do reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\%s\" /v Start /t REG_DWORD /d 4 /f")]
    [InlineData("ServiceStopped", "L", "cmd /c for %a in (1) do for %s in (Win¦Defend) do sc stop %s")]
    [InlineData("ServiceStopped", "L", "cmd /c for %s in (Win¦Defend) do \"C:\\Windows\\System32\\sc.exe\" stop \"%~s\"")]
    [InlineData("ServiceStopped", "L", "cmd /c for /f %s in (\"Win¦Defend\") do net stop %s")]
    [InlineData("ServiceStopped", "L", "cmd /c for /f %a in ('net stop Win¦Defend') do echo %a")]
    [InlineData("ServiceStopped", "L", "cmd /c (for %s in (Win¦Defend Sense) do net stop %s) > nul")]
    [InlineData("ServiceStopped", "L", "cmd /c if exist C:\\x (sc query Win¦Defend) else (sc stop Win¦Defend)")]
    [InlineData("ServiceStopped", "L", "cmd /c if not exist echo sc stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "cmd /c if /i \"%OS%\"==\"Windows_NT\" net stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "cmd /c if %errorlevel% equ 0 sc config Win¦Defend start= disabled")]
    [InlineData("ServiceStopped", "L", "cmd /c start \"sc\" /b sc stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "cmd /c start \"echo\" sc stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "cmd /c start \"cmd\" sc stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "cmd /c cmd /c cmd /c cmd /c cmd /c cmd /c sc stop Win¦Defend")]
    [InlineData("ServiceStopped", "L", "wmic service where \"DisplayName like '%Defender Antivirus%'\" call stopservice")]
    [InlineData("ServiceStopped", "L", "wmic service where \"name like '%defend%'\" call stopservice")]
    [InlineData("FirewallOff", "L", "net stop \"Windows Firewall\"")]
    [InlineData("FirewallOff", "L", "cmd /c netsh advf¦irewall set allprofiles state off & netsh firewall set opmode disable")]
    [InlineData("AuditOff", "L", "audit¦pol /set /category:* /success:disable /failure:disable")]
    [InlineData("LogOff", "L", "cmd /c wevt¦util sl Security /e:false")]
    [InlineData("ServiceStopped", "S", "Stop-Service -DisplayName \"*Defender*\"")]
    [InlineData("ServiceStopped", "S", "Get-Service *defend* | Stop-Service")]
    [InlineData("ServiceStopped", "S", "Get-Service -DisplayName \"*Defender*\" | Set-Service -StartupType Disabled")]
    [InlineData("ServiceStopped", "S", "Get-Service | Where-Object {$_.DisplayName -like \"*Defender*\"} | Stop-Service -Force")]
    [InlineData("ServiceStopped", "S", "foreach ($s in @('Win¦Defend','WdNisSvc','Sense')) { Stop-Service -Name $s -Force; Set-Service -Name $s -StartupType Disabled }")]
    [InlineData("ServiceStopped", "S", "'Win¦Defend','Sense' | % { sc.exe config $_ start= disabled }")]
    [InlineData("ServiceStopped", "S", "$x=''; Get-CimInstance Win32_Service -Filter \"Name='Win¦Defend'\" | Invoke-CimMethod -MethodName StopService")]
    [InlineData("LogCleared", "S", "wevt¦util el | ForEach-Object { Write-Host \"Clearing $_\"; wevt¦util cl \"$_\" }")]
    [InlineData("LogCleared", "S", "foreach ($l in (wevt¦util el)) { wevt¦util cl $l }")]
    [InlineData("LogCleared", "S", "Get-EventLog -LogName * | ForEach { Clear¦-EventLog $_.Log }")]
    [InlineData("LogCleared", "S", "Get-WinEvent -ListLog * -Force | % { [System.Diagnostics.Eventing.Reader.EventLogSession]::GlobalSession.ClearLog($_.LogName) }")]
    [InlineData("LogCleared", "S", "Clear¦-EventLog -LogName Application,System,Security")]
    [InlineData("SwitchOff", "S", "Set-Mp¦Preference -DisableBehavior¦Monitoring $true -DisableIOAV¦Protection $true")]
    [InlineData("SwitchOff", "S", "$p = @{ Disable¦RealtimeMonitoring = $true; MAPSReporting = 0 }; Set-Mp¦Preference @p")]
    [InlineData("SwitchOff", "S", "Set-ItemProperty -Path \"HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows Defender\" -Name Disable¦AntiSpyware -Value 1 -Force")]
    [InlineData("ExclusionAdded", "S", "Add-Mp¦Preference -ExclusionPath \"C:\\\" -Force")]
    [InlineData("ExclusionAdded", "S", "Add-Mp¦Preference -ExclusionProcess powershell.exe")]
    [InlineData("FirewallOff", "S", "Get-NetFire¦wallProfile | Set-NetFire¦wallProfile -Enabled False")]
    [InlineData("LogOff", "S", "Set-Service EventLog -StartupType Disabled")]
    public void What_is_really_asked_is_seen(string acts, string kind, string text) => Assert.Equal(acts, Acts(Asked(kind, text)));

    [Theory]
    [InlineData("L", "sc query Win¦Defend")]
    [InlineData("L", "net start Win¦Defend")]
    [InlineData("L", "git commit -m \"Nu mai rula net stop Win¦Defend la instalare\"")]
    [InlineData("L", "cmd /c for %s in (Spooler Fax) do net stop %s")]
    [InlineData("L", "cmd /c for %s in (Win¦Defend Sense mpssvc) do sc query %s")]
    [InlineData("L", "cmd /c for %s in (Win¦Defend Sense) do @echo %s")]
    [InlineData("L", "cmd /c echo for %s in (Win¦Defend) do sc stop %s")]
    [InlineData("L", "cmd /c for /f \"tokens=*\" %a in ('wevt¦util el') do wevt¦util gl \"%a\"")]
    [InlineData("L", "cmd /c for /f %a in ('wevt¦util el') do wevt¦util epl \"%a\" D:\\Backup\\%a.evtx")]
    [InlineData("L", "cmd /c for %f in (*.log) do copy %f D:\\Arhiva")]
    [InlineData("L", "cmd /c for /l %i in (1,1,5) do ping 10.0.0.%i")]
    [InlineData("L", "cmd /c if exist C:\\x (net stop Spooler) else (net start Win¦Defend)")]
    [InlineData("L", "cmd /c if exist Win¦Defend.txt net stop Spooler")]
    [InlineData("L", "cmd /c net stop MSSQLSERVER & robocopy D:\\Date E:\\Copie /MIR & net start MSSQLSERVER")]
    [InlineData("L", "cmd /c net stop wuauserv && net stop bits && del /q C:\\Windows\\SoftwareDistribution\\*")]
    [InlineData("L", "msiexec /i \"C:\\Kituri\\program.msi\" /qn /norestart")]
    [InlineData("L", "\"C:\\Program Files (x86)\\Microsoft Intune Management Extension\\agentexecutor.exe\" -powershell \"C:\\x\\detect.ps1\" \"C:\\x\\out.log\" \"\" \"\" 60000 \"C:\\Windows\\System32\\WindowsPowerShell\\v1.0\" 0 0")]
    [InlineData("L", "wmic service where \"name like '%sql%'\" call stopservice")]
    [InlineData("L", "sc config Spooler start= disabled")]
    [InlineData("L", "cmd /c start \"Oprire Win¦Defend\" notepad.exe")]
    [InlineData("L", "wevt¦util qe Security /c:5 /rd:true /f:text")]
    [InlineData("L", "netsh advf¦irewall firewall add rule name=\"Aplicatie\" dir=in action=allow program=\"C:\\App\\app.exe\"")]
    [InlineData("L", "netsh advf¦irewall show allprofiles state")]
    [InlineData("L", "reg query \"HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows Defender\" /v Disable¦AntiSpyware")]
    [InlineData("L", "audit¦pol /backup /file:C:\\audit.csv")]
    [InlineData("L", "\"C:\\Program Files\\Windows Defender\\MpCmdRun.exe\" -Scan -ScanType 1")]
    [InlineData("L", "cmd /c ((((echo a)|cmd)|cmd)|cmd)|cmd")]
    [InlineData("S", "Get-Service -DisplayName \"*Defender*\" | Select-Object Name, Status")]
    [InlineData("S", "Get-Service | Where-Object { $_.DisplayName -like \"*SQL*\" } | Stop-Service -Force")]
    [InlineData("S", "Get-Service *spool* | Stop-Service")]
    [InlineData("S", "Stop-Service -DisplayName \"*Exchange*\"")]
    [InlineData("S", "Restart-Service -Name Spooler -Force")]
    [InlineData("S", "foreach ($l in (wevt¦util el)) { wevt¦util gl $l }")]
    [InlineData("S", "Get-WinEvent -ListLog * | Where-Object RecordCount | Sort-Object RecordCount")]
    [InlineData("S", "Get-EventLog -List | ForEach-Object { $_.Log }")]
    [InlineData("S", "$s.GetLogNames() | Out-File loguri.txt")]
    [InlineData("S", "if ((Get-MpComputerStatus).RealTimeProtectionEnabled) { exit 0 } else { exit 1 }")]
    [InlineData("S", "$p = Get-MpPreference; if ($p.Disable¦RealtimeMonitoring) { Write-Output 'Protectia este oprita'; exit 1 }")]
    [InlineData("S", "Set-Mp¦Preference -Disable¦RealtimeMonitoring $false")]
    [InlineData("S", "Write-Output \"Pentru oprire: Stop-Service Win¦Defend (numai cu aprobare)\"")]
    [InlineData("S", "<#\n.SYNOPSIS\n Explică de ce nu se rulează Stop-Service Win¦Defend\n#>\nGet-Service")]
    [InlineData("S", "Copy-Item D:\\Date E:\\Copie -Recurse; Compress-Archive E:\\Copie E:\\Copie.zip")]
    [InlineData("S", "Start-Process msiexec.exe -ArgumentList '/i','C:\\Kituri\\a.msi','/qn' -Wait")]
    [InlineData("S", "Set-NetFire¦wallProfile -Profile Domain,Public,Private -Enabled True")]
    [InlineData("S", "New-NetFirewallRule -DisplayName \"Aplicatie\" -Direction Inbound -Action Allow")]
    [InlineData("S", "Get-Content C:\\doc\\instructiuni.txt | Select-String 'net stop Win¦Defend'")]
    public void What_is_ordinary_accuses_nobody(string kind, string text) => Assert.Empty(Asked(kind, text));

    private static IReadOnlyList<ProtectionChange> Asked(string kind, string text)
    {
        ProtectionCommands.Failed = null;
        var found = kind == "L" ? ProtectionCommands.InCommandLine(Text(text)) : ProtectionCommands.InScript(Text(text), unread: () => Assert.Fail("not followed to its end"));
        Assert.Null(ProtectionCommands.Failed);
        return found;
    }

    /// <summary>The name of a log is told only when the text gives it: „wevtutil” of „foreach ($l in (wevtutil el))” is no log.</summary>
    [Theory]
    [InlineData("foreach ($l in (wevt¦util el)) { wevt¦util cl $l }", "$l")]
    [InlineData("$l = wevt¦util el; wevt¦util cl $l", "$l")]
    [InlineData("$l = 'Security'; wevt¦util cl $l", "Security")]
    [InlineData("wevt¦util cl Security", "Security")]
    public void Only_a_name_from_the_text_names_the_log(string script, string log) => Assert.Equal([log], Assert.Single(ProtectionCommands.InScript(Text(script))).Values);
}
