using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Live monitoring showed the English message of Windows first („A new process has been created.”): a plain line comes first now.</summary>
public sealed class LiveEventLineTests
{
    private static ParsedEvent Event(int id, string provider, params (string Name, string Value)[] data) => new()
    {
        EventId = id, ProviderName = provider, MachineName = "LAB-PC", Message = "A new process has been created.",
        XmlData = "<Event><EventData>" + string.Concat(data.Select(d => $"<Data Name=\"{d.Name}\">{d.Value}</Data>")) + "</EventData></Event>",
    };

    [Fact]
    public void A_started_program_says_who_which_program_and_the_command_line()
    {
        var line = LiveEventLine.Plain(Event(4688, "Microsoft-Windows-Security-Auditing",
            ("SubjectUserName", "user"), ("NewProcessName", "C:\\Windows\\System32\\cmd.exe"), ("CommandLine", "cmd.exe /c whoami")));
        Assert.StartsWith("Cineva, folosind contul „user”, a pornit programul „C:\\Windows\\System32\\cmd.exe”.", line);
        Assert.Contains("Linia de comandă: cmd.exe /c whoami", line);
        Assert.DoesNotContain("new process", line);
    }

    [Fact]
    public void What_the_event_does_not_carry_is_said_to_be_missing()
    {
        var line = LiveEventLine.Plain(Event(4688, "Microsoft-Windows-Security-Auditing", ("NewProcessName", "C:\\a.exe")));
        Assert.Contains("evenimentul nu arată contul", line);
        Assert.Contains("Linia de comandă nu este în eveniment.", line);
    }

    [Fact]
    public void An_identifier_is_told_when_the_event_has_no_account_name()
    {
        var process = LiveEventLine.Plain(Event(4688, "Microsoft-Windows-Security-Auditing", ("SubjectUserSid", "S-1-5-21-0-0-0-1001"), ("NewProcessName", "C:\\a.exe")));
        Assert.StartsWith("Contul cu identificatorul S-1-5-21-0-0-0-1001 a pornit", process);

        var script = Event(4104, "Microsoft-Windows-PowerShell", ("ScriptBlockText", "Get-Date"));
        script.XmlData = "<Event><System><Security UserID='S-1-5-21-0-0-0-1001'/></System><EventData><Data Name='ScriptBlockText'>Get-Date</Data></EventData></Event>";
        Assert.StartsWith("Scriptul a rulat sub: contul cu identificatorul S-1-5-21-0-0-0-1001.", LiveEventLine.Plain(script));
    }

    [Fact]
    public void An_unknown_or_damaged_event_is_still_said_in_Romanian()
    {
        Assert.Contains("nu are o explicație", LiveEventLine.Plain(Event(59999, "Vendor")));
        var broken = new ParsedEvent { EventId = 59999, ProviderName = "Vendor", XmlData = "<Event><broken" };
        Assert.Contains("59999", LiveEventLine.Plain(broken));
        Assert.Contains("LiveEventLineConverter", System.IO.File.ReadAllText(Path.Combine(AppDir(), "Views", "LiveSocView.xaml")));
    }

    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }
}
