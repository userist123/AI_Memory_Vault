using Xunit;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A value under a policy key wins over the local setting, in the verdict and in the evidence that says which one was read.</summary>
public sealed class ControlPolicyOverrideTests
{
    private static ControlCheck Run(string id, params (string Key, string Value)[] settings)
    {
        var f = new StationFacts { CollectedUtc = DateTimeOffset.UtcNow, Posture = StationPosture.Standalone };
        foreach (var (k, v) in settings) f.Settings[k] = v;
        return ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == id);
    }

    [Theory]
    [InlineData("1", "0", ControlStatus.Neconform)]      // local off, policy turns it on
    [InlineData("0", "1", ControlStatus.Conform)]        // local on, policy turns it off
    [InlineData("1", "", ControlStatus.Nedeterminat)]    // policy not readable: the local value proves nothing
    [InlineData("0", null, ControlStatus.Neconform)]     // no policy: the local value
    [InlineData("1", "lipsă", ControlStatus.Conform)]
    public void P06_remote_desktop_follows_the_policy(string local, string? policy, ControlStatus expected)
    {
        var c = Run("P06", policy is null ? [("RDP.fDenyTSConnections", local)] : [("RDP.fDenyTSConnections", local), ("RDP.PolicyDenyTSConnections", policy)]);
        Assert.Equal(expected, c.Status);
        bool fromPolicy = policy is not (null or "lipsă");
        Assert.Contains(c.Evidence, e => e.Contains(fromPolicy ? @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services" : @"Control\Terminal Server"));
    }

    [Theory]
    [InlineData("activ", "0", ControlStatus.Neconform)]
    [InlineData("inactiv", "1", ControlStatus.Conform)]
    [InlineData("activ", "", ControlStatus.Nedeterminat)]
    [InlineData("", "lipsă", ControlStatus.Nedeterminat)]     // one profile unread, the others on: not an accusation
    [InlineData("inactiv", "lipsă", ControlStatus.Neconform)]
    public void P07_firewall_follows_the_policy(string localPublic, string policyPublic, ControlStatus expected) =>
        Assert.Equal(expected, Run("P07", ("Firewall.Domain", "activ"), ("Firewall.Private", "activ"), ("Firewall.Public", localPublic), ("Firewall.Policy.Public", policyPublic)).Status);

    [Fact]
    public void A02_the_policy_size_of_the_Security_log_wins()
    {
        var c = Run("A02", ("SecurityLog.MaxSizeMB", "512"), ("SecurityLog.PolicyMaxSizeKB", "32768"));
        Assert.Equal(ControlStatus.Neconform, c.Status);
        Assert.Contains("32 MB", c.Detail);
        Assert.Equal(ControlStatus.Conform, Run("A02", ("SecurityLog.MaxSizeMB", "20"), ("SecurityLog.PolicyMaxSizeKB", "196608")).Status);
        Assert.Equal(ControlStatus.Nedeterminat, Run("A02", ("SecurityLog.MaxSizeMB", "512"), ("SecurityLog.PolicyMaxSizeKB", "")).Status);
    }

    [Fact]
    public void P27_the_policy_time_source_wins() =>
        Assert.Contains("se sincronizează cu domeniul", Run("P27", ("Time.Type", "NoSync"), ("Time.NtpServer", "a"), ("Time.PolicyType", "NT5DS")).Detail);

    [Fact]
    public void P19_a_policy_that_forces_the_camera_on_beats_the_blocked_consent()
    {
        (string, string)[] blocked = [("Privacy.Webcam", "Deny"), ("Privacy.Microphone", "Deny")];
        Assert.Equal(ControlStatus.Conform, Run("P19", blocked).Status);
        Assert.Equal(ControlStatus.DeVerificat, Run("P19", [.. blocked, ("Privacy.PolicyCamera", "1")]).Status);
        Assert.Equal(ControlStatus.Nedeterminat, Run("P19", [.. blocked, ("Privacy.PolicyMicrophone", "")]).Status);
    }

    [Fact]
    public void The_collector_reads_the_exact_policy_keys()
    {
        var read = new List<string>();
        var s = new Dictionary<string, string>();
        StationFactCollector.ReadPolicyOverrides(s, (k, n) => { read.Add(k + "!" + n); return "lipsă"; });
        foreach (var expected in new[]
                 {
                     @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services!fDenyTSConnections",
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\DomainProfile!EnableFirewall",
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\StandardProfile!EnableFirewall",
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\PublicProfile!EnableFirewall",
                     @"SOFTWARE\Policies\Microsoft\Windows\EventLog\Security!MaxSize",
                     @"SOFTWARE\Policies\Microsoft\W32Time\Parameters!Type",
                     @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy!LetAppsAccessCamera",
                 })
            Assert.Contains(expected, read);
    }
}
