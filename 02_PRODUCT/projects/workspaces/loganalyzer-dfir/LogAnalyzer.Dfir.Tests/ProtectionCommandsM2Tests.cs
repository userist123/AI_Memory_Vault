using LogAnalyzer.Dfir.Detection;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>One judge of „the protection was switched off”: what each way of writing it gives.</summary>
public sealed class ProtectionCommandsM2Tests
{
    private static string Acts(string text) => string.Join(" ", ProtectionCommands.InText(text).Select(c => $"{c.Act}:{c.Parameter}:{string.Join("|", c.Values)}"));

    [Theory]
    [InlineData("Set-MpPreference -DisableRealtime $true")]
    [InlineData("Set-MpPreference -DisableR 1")]
    [InlineData("Set-MpPreference -DisableRealtimeMonitoring True")]
    [InlineData("Set-MpPreference -DisableRealtimeMonitoring 'true'")]
    [InlineData("Set-MpPreference -DisableRealtimeMonitoring ([bool]1)")]
    [InlineData("powershell -Command \"Set-MpPreference -DisableRealtimeMonitoring:$True\"")]
    public void Switching_off_is_read(string command) => Assert.Equal("SwitchOff:DisableRealtimeMonitoring:", Acts(command));

    [Theory]
    [InlineData("Stop-Service WinDefend", "ServiceStopped::")]
    [InlineData("sc.exe stop WinDefend", "ServiceStopped::")]
    [InlineData("netsh advfirewall set allprofiles state off", "FirewallOff::")]
    [InlineData("Set-NetFirewallProfile -En False", "FirewallOff::")]
    [InlineData("Set-NetFirewallProfile -Profile Domain -Enabled 'False'", "FirewallOff::")]
    [InlineData("Set-NetFirewallProfile -Enabled True", "")]
    [InlineData("Set-MpPreference -DisableRealtimeMonitoring $false", "")]
    [InlineData("Remove-MpPreference -ExclusionPath 'C:\\Build'", "ExclusionRemoved:ExclusionPath:C:\\Build")]
    [InlineData("Add-MpPreference -ExclusionPath @('C:\\a','C:\\b c')", "ExclusionAdded:ExclusionPath:C:\\a|C:\\b c")]
    public void Each_action_is_read(string command, string expected) => Assert.Equal(expected, Acts(command));
}
