using System.Linq;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Review Z1-M4: the session rules see the antivirus and the firewall being switched off, in a script and in a command line.</summary>
    public class DefenderSwitchedOffTests
    {
        private const string Ps = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe";

        [Theory]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring $true", "High")]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring 1", "High")]
        [InlineData("Set-MpPreference -DisableRealtime $true", "High")]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring:$true", "High")]
        [InlineData("Set-MpPreference -DisableIOAVProtection $true", "High")]
        [InlineData("Set-MpPreference -DisableBehaviorMonitoring $True -Force", "High")]
        [InlineData(@"Add-MpPreference -ExclusionPath C:\", "High")]
        [InlineData(@"Add-MpPreference -ExclusionPath 'C:\Temp','D:\'", "High")]
        [InlineData(@"Add-MpPreference -ExclusionExtension exe", "High")]
        [InlineData(@"Add-MpPreference -ExclusionPath D:\SQLData", "Medium")]
        [InlineData("sc stop WinDefend", "High")]
        [InlineData("sc.exe config WinDefend start= disabled", "High")]
        [InlineData("net stop WinDefend", "High")]
        [InlineData("Stop-Service -Name WinDefend -Force", "High")]
        [InlineData("netsh advfirewall set allprofiles state off", "High")]
        [InlineData("netsh firewall set opmode mode=disable", "High")]
        [InlineData("Set-NetFirewallProfile -Profile Domain,Public,Private -Enabled False", "High")]
        public void A_weakened_protection_is_said_in_a_script_and_in_a_command_line(string command, string severity)
        {
            Assert.Equal(severity, EventRules.Judge(Script(command))?.Severity);
            Assert.Equal(severity, EventRules.Judge(Started(Ps, $"powershell.exe -NoProfile -Command {command}"))?.Severity);
            Assert.Equal(severity, EventRules.Judge(SysmonStarted(Ps, $"powershell.exe -c {command}"))?.Severity);
        }

        [Theory]
        [InlineData(@"C:\Windows\System32\sc.exe", "sc stop WinDefend")]
        [InlineData(@"C:\Windows\System32\netsh.exe", "netsh advfirewall set allprofiles state off")]
        [InlineData(@"C:\Windows\System32\cmd.exe", "cmd /c sc stop WinDefend")]
        public void A_program_started_directly_is_judged_too(string image, string line) => Assert.Equal("High", EventRules.Judge(Started(image, line))?.Severity);

        [Theory]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring $false")]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring 0")]
        [InlineData(@"Remove-MpPreference -ExclusionPath C:\")]
        [InlineData("Get-MpPreference")]
        [InlineData("sc query WinDefend")]
        [InlineData("sc stop Spooler")]
        [InlineData("Start-Service WinDefend")]
        [InlineData("netsh advfirewall set allprofiles state on")]
        [InlineData("netsh advfirewall firewall add rule name=x dir=out action=block")]
        [InlineData("Set-NetFirewallProfile -Profile Domain -Enabled True")]
        [InlineData("Write-Host 'Set-MpPreference -DisableRealtimeMonitoring $true'")]
        public void Putting_protection_back_or_reading_it_is_no_alarm(string command) => Assert.Null(EventRules.Judge(Script(command)));

        /// <summary>One opinion in the whole application about Set-MpPreference / Add-MpPreference: the investigation engine and the session rules.</summary>
        [Theory]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring $true")]
        [InlineData("Set-MpPreference -DisableScriptScanning 1")]
        [InlineData("Set-MpPreference -DisableBlockAtFirstSeen $true")]
        [InlineData("Set-MpPreference -DisableIntrusionPreventionSystem $true")]
        [InlineData("Set-MpPreference -DisableArchiveScanning $true")]
        [InlineData(@"Add-MpPreference -ExclusionProcess x.exe")]
        [InlineData("Add-MpPreference -ExclusionIpAddress 203.0.113.9")]
        [InlineData("Set-MpPreference -DisableRealtimeMonitoring $false")]
        [InlineData(@"Remove-MpPreference -ExclusionPath C:\")]
        public void The_investigation_engine_agrees(string command)
        {
            var block = new TimelineEvent
            {
                Time = Timestamp.Unknown(), Source = "EventLog:Microsoft-Windows-PowerShell/Operational", EventId = "4104", EvidenceId = "EV-1", Locator = "EventRecordID=1", Summary = "s", Host = "LAB-PC",
                Fields = new System.Collections.Generic.Dictionary<string, string> { ["ScriptBlockText"] = command },
            };
            Assert.Equal(Correlation.Run([block]).Any(f => f.RuleId == "DEF-TAMPER"), EventRules.Judge(Script(command)) is not null);
        }
    }
}
