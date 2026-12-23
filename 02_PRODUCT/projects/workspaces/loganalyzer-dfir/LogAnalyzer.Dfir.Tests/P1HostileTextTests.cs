using System.Diagnostics;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Testing;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The command line, the script text and the service path are written by whoever runs them: none of them stops or slows the rules.</summary>
public sealed class P1HostileTextTests(ITestOutputHelper output)
{
    private static string Acts(string text) => string.Join(" ", ProtectionCommands.InText(text).Select(c => c.Act.ToString()));

    private static string Repeat(string unit, int length) => string.Concat(Enumerable.Repeat(unit, length / unit.Length + 1))[..length];

    [Theory]
    [InlineData("sc stop ")]
    [InlineData("net stop ")]
    [InlineData("Set-MpPreference ")]
    [InlineData("netsh set ")]
    [InlineData("powershell \"cmd 'sc stop x' ")]
    [InlineData("set-mppreference -exclusionpath )")]
    [InlineData(")")]
    [InlineData("<# ")]
    public void A_long_command_is_read_in_one_pass(string unit)
    {
        var text = Repeat(unit, 32_000);
        ProtectionCommands.InText("sc stop x");   // the data of the rules is loaded once
        var watch = WorkClock.StartNew();
        ProtectionCommands.InText(text);
        ProtectionCommands.InScript(text);
        ProtectionCommands.InCommandLine(text);
        ProtectionCommands.InCommandLine("cmd /c " + text);
        output.WriteLine($"{unit}: {watch.ElapsedMilliseconds} ms");
        Assert.True(watch.ElapsedMilliseconds < 500, watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("# net stop WinDefend nu este permis")]
    [InlineData("# x: Set-NetFirewallProfile -Profile Domain -Enabled False")]
    [InlineData("<# .EXAMPLE\n Set-MpPreference -DisableRealtimeMonitoring $true\n #>")]
    [InlineData("cmd /c findstr \"sc stop WinDefend\" a.bat")]
    [InlineData("rem net stop WinDefend")]
    [InlineData(":: sc stop WinDefend")]
    [InlineData("echo net stop WinDefend")]
    [InlineData("Write-Host Set-MpPreference -DisableRealtimeMonitoring $true")]
    [InlineData("Select-String -Pattern Stop-Service WinDefend")]
    [InlineData("Get-Help Set-MpPreference -DisableRealtimeMonitoring $true")]
    public void A_comment_or_a_mention_is_no_command(string text)
    {
        Assert.Equal("", Acts(text));
        Assert.DoesNotContain(Correlation.Run([Script(text)]), f => f.RuleId is "DEF-TAMPER" or "FIREWALL-OFF-COMMAND");
    }

    [Theory]
    [InlineData("# net stop WinDefend nu este permis")]
    [InlineData("cmd /c findstr \"sc stop WinDefend\" a.bat")]
    [InlineData("rem net stop WinDefend")]
    [InlineData("<# Set-NetFirewallProfile -Enabled False #>")]
    public void The_session_rules_say_the_same(string line)
    {
        Assert.DoesNotContain("T1562", EventRules.JudgeScript(line)?.Technique ?? "");
        Assert.DoesNotContain("T1562", EventRules.JudgeCommand(new LogAnalyzer.Core.Services.CommandFact(line))?.Technique ?? "");
    }

    [Theory]
    [InlineData("echo ok; net stop WinDefend")]
    [InlineData("cmd /c echo x & sc stop WinDefend")]
    [InlineData("cmd /c echo # & sc stop WinDefend")]
    [InlineData("<# note #> Stop-Service WinDefend")]
    [InlineData("# first\nStop-Service WinDefend")]
    [InlineData("rem x\r\nnet stop WinDefend")]
    [InlineData("Write-Host (Stop-Service WinDefend)")]
    [InlineData("<# never closed\nStop-Service WinDefend")]
    public void A_command_beside_them_is_still_read(string text) => Assert.Equal("ServiceStopped", Acts(text));

    [Fact]
    public void What_is_longer_than_what_is_read_is_counted_and_said()
    {
        var unread = new List<TimelineEvent>();
        Correlation.Run([Script(new string('a', ProtectionCommands.MaxRead + 1))], unread: unread);
        var gap = UnreadTexts.Gap(unread);
        Assert.StartsWith("1 eveniment are texte pe care regulile nu le-au putut citi", gap!.Reason);
        Assert.Contains("EventRecordID=1", gap.Reason);
        var many = Enumerable.Range(1, 12).Select(i => Event("PowerShell", "4104", i, "ScriptBlockText", "x"));
        Assert.Contains("și încă 2", UnreadTexts.Gap(many)!.Reason);
        Assert.Null(UnreadTexts.Gap([]));
    }

    /// <summary>The program of a service path is found with a plain search: a pattern with a time limit ended the analysis on a busy station.</summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("\"C:\\A B\\s.exe\" -k x", "C:\\A B\\s.exe")]
    [InlineData("  C:\\A B\\s.exe -f C:\\x.log", "C:\\A B\\s.exe")]
    [InlineData("C:\\A\\x.executor\\s.EXE", "C:\\A\\x.executor\\s.EXE")]
    [InlineData("system32\\drivers\\x.sys", "system32\\drivers\\x.sys")]
    [InlineData("svchost -k netsvcs", "svchost")]
    [InlineData("\"C:\\A B\\s.exe -k", "\"C:\\A B\\s.exe")]
    [InlineData("cmd /c x\ny.exe", "cmd")]
    [InlineData(".exe", ".exe")]
    public void The_program_of_a_service_path_is_found(string path, string program) => Assert.Equal(program, Correlation.CommandExecutable(path));

    private static readonly string[] Units =
    [
        "set-mppreference ", "add-mppreference -e ", "sc stop ", "net stop ", "netsh set ", "stop-service ", " ", "\t", "\"", "'", "\\", "a", "a ", ".exe ", "x.exe",
        "-enc ", "http://", "Exclusions\\Paths\\ ", "Exclusions\\Processes\\", "=", "(", ")", ";", "|", "#", "<#", "FromBase64String(", "-exclusionpath ", "cmd /c ", "C:\\",
    ];

    private static TimelineEvent Event(string channel, string id, int record, params string[] fields)
    {
        var f = new Dictionary<string, string>();
        for (int i = 0; i + 1 < fields.Length; i += 2) f[fields[i]] = fields[i + 1];
        var source = channel == "PowerShell" ? "EventLog:Microsoft-Windows-PowerShell/Operational" : channel == "Defender" ? "EventLog:Microsoft-Windows-Windows Defender/Operational" : "EventLog:" + channel;
        return new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(record), "", "t"), Source = source, EventId = id, EvidenceId = "E", Locator = "EventRecordID=" + record, Summary = "s", Host = "LAB-PC", Fields = f };
    }

    private static TimelineEvent Script(string text) => Event("PowerShell", "4104", 1, "ScriptBlockText", text);

    [Fact]
    public void No_text_ends_or_stalls_the_rules()
    {
        var sigma = SigmaLite.LoadDirectory(Path.Combine(AppContext.BaseDirectory, "Rules", "sigma"));
        Assert.NotEmpty(sigma.Rules);
        var total = Stopwatch.StartNew();
        var slow = new List<string>();
        foreach (var unit in Units)
            foreach (var prefix in new[] { "", "x " })
            {
                var text = prefix + Repeat(unit, 30_000);
                TimelineEvent[] events =
                [
                    Event("Security", "4688", 1, "NewProcessName", @"C:\Windows\System32\cmd.exe", "CommandLine", text),
                    Event("PowerShell", "4104", 2, "ScriptBlockText", text),
                    Event("System", "7045", 3, "ServiceName", "s", "ImagePath", text),
                    Event("Defender", "5007", 4, "New Value", text),
                ];
                foreach (var e in events)
                {
                    var watch = Stopwatch.StartNew();
                    Correlation.Run([e]);
                    _ = sigma.Match([e], new List<RuleTimeout>()).Count();
                    if (watch.ElapsedMilliseconds > 700) slow.Add($"Run '{unit}' {e.EventId}: {watch.ElapsedMilliseconds}");
                    watch.Restart();
                    Wp14Rules.Run([e], () => "F", new Wp14Input());
                    if (watch.ElapsedMilliseconds > 700) slow.Add($"Wp14 '{unit}' {e.EventId}: {watch.ElapsedMilliseconds}");
                }
                var w = Stopwatch.StartNew();
                EventRules.JudgeCommand(new LogAnalyzer.Core.Services.CommandFact(text));
                EventRules.JudgeScript(text);
                if (w.ElapsedMilliseconds > 700) slow.Add($"EventRules '{unit}': {w.ElapsedMilliseconds}");
            }
        output.WriteLine($"total {total.Elapsed}; {string.Join("\n", slow)}");
        Assert.True(total.Elapsed < TimeSpan.FromSeconds(90), total.Elapsed + " " + string.Join("; ", slow));
    }
}
