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
        StationFactCollector.ReadPolicyOverrides(f.Settings, (_, _) => StationFactCollector.Absent);   // the collector writes every key; none holds a policy
        foreach (var (k, v) in settings) f.Settings[k] = v;
        return ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == id);
    }

    /// <summary>A policy key that is not in the facts was never read: the local value may be overridden by it, so nothing is conform and nothing is an accusation (review R13B, L3).</summary>
    [Theory]
    [InlineData("P06", "RDP.PolicyDenyTSConnections", "RDP.fDenyTSConnections=1", @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services")]
    [InlineData("P06", "RDP.PolicyDenyTSConnections", "RDP.fDenyTSConnections=0", @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services")]
    [InlineData("P07", "Firewall.Policy.Public", "Firewall.Domain=activ;Firewall.Private=activ;Firewall.Public=activ", @"WindowsFirewall\PublicProfile")]
    [InlineData("P07", "Firewall.Policy.Standard", "Firewall.Domain=activ;Firewall.Private=activ;Firewall.Public=activ", @"WindowsFirewall\StandardProfile")]
    [InlineData("P19", "Privacy.PolicyCamera", "Privacy.Webcam=Deny;Privacy.Microphone=Deny", "LetAppsAccessCamera")]
    [InlineData("P19", "Privacy.PolicyMicrophone", "Privacy.Webcam=Deny;Privacy.Microphone=Deny", "LetAppsAccessMicrophone")]
    public void A_policy_key_that_was_not_read_leaves_the_check_undetermined_and_is_named(string id, string missing, string settings, string source)
    {
        var f = new StationFacts { CollectedUtc = DateTimeOffset.UtcNow, Posture = StationPosture.Standalone };
        StationFactCollector.ReadPolicyOverrides(f.Settings, (_, _) => StationFactCollector.Absent);
        Assert.True(f.Settings.Remove(missing), missing);
        foreach (var kv in settings.Split(';')) f.Settings[kv.Split('=')[0]] = kv.Split('=')[1];
        var c = ControlEvaluator.Evaluate(f).Checks.Single(x => x.Id == id);
        Assert.True(c.Status == ControlStatus.Nedeterminat, c.Status + " " + c.Detail);
        Assert.Contains(c.Evidence, e => e.Contains(source, StringComparison.Ordinal) && e.Contains("necitit", StringComparison.Ordinal));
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

    /// <summary>The policy of the private profile may stand in two keys: off in either is off, and the evidence names the one that decided (review R11B, H3).</summary>
    [Theory]
    [InlineData("0", "lipsă", "activ", ControlStatus.Neconform, "PrivateProfile")]         // the key of Windows Defender Firewall
    [InlineData("lipsă", "0", "activ", ControlStatus.Neconform, "StandardProfile")]        // the key of the old administrative template
    [InlineData("1", "0", "activ", ControlStatus.Neconform, "StandardProfile")]            // off hidden behind the other key
    [InlineData("0", "1", "activ", ControlStatus.Neconform, "PrivateProfile")]
    [InlineData("0", "0", "activ", ControlStatus.Neconform, "PrivateProfile, StandardProfile")]
    [InlineData("0", "", "activ", ControlStatus.Neconform, "PrivateProfile")]
    [InlineData("1", "lipsă", "inactiv", ControlStatus.Conform, "PrivateProfile")]
    [InlineData("1", "1", "inactiv", ControlStatus.Conform, "PrivateProfile, StandardProfile")]
    [InlineData("lipsă", "1", "activ", ControlStatus.Conform, "StandardProfile")]
    [InlineData("", "1", "activ", ControlStatus.Nedeterminat, "PrivateProfile")]           // the unread key may be the one that switches it off
    [InlineData("1", "", "activ", ControlStatus.Nedeterminat, "StandardProfile")]
    [InlineData("lipsă", "1", "inactiv", ControlStatus.Nedeterminat, "")]                  // „on” in the old key alone does not hide a local „off”
    [InlineData("lipsă", "1", "", ControlStatus.Nedeterminat, "")]
    [InlineData("lipsă", "lipsă", "inactiv", ControlStatus.Neconform, "")]
    public void P07_reads_both_policy_keys_of_the_private_profile(string privateKey, string oldKey, string local, ControlStatus expected, string decided)
    {
        var c = Run("P07", ("Firewall.Domain", "activ"), ("Firewall.Public", "activ"), ("Firewall.Private", local), ("Firewall.Policy.Private", privateKey), ("Firewall.Policy.Standard", oldKey));
        Assert.Equal(expected, c.Status);
        var named = c.Evidence.Where(e => e.Contains("are prioritate") || e.Contains("a hotărât")).Select(e => e.Split(" → ")[0].Split('\\')[^1]);
        Assert.Equal(decided, string.Join(", ", named));
        // every value read is shown as it was read
        foreach (var (key, value) in new[] { ("PrivateProfile", privateKey), ("StandardProfile", oldKey) })
            Assert.Equal(value != "lipsă", c.Evidence.Any(e => e.Contains($@"WindowsFirewall\{key} → EnableFirewall = {(value.Length == 0 ? "necitit" : value)} (politică")));
        if (decided.Length == 0) Assert.Contains(c.Evidence, e => e.Contains("setarea locală a firewall-ului, profilul privat: " + (local.Length == 0 ? "necitită" : local)));
    }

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

    /// <summary>The evidence shows the values as they were read, never the result of the choice as if it had been read (review R11B, L2).</summary>
    [Fact]
    public void P19_prints_the_raw_values_and_the_source_that_decided()
    {
        (string, string)[] blocked = [("Privacy.Webcam", "Deny"), ("Privacy.Microphone", "Deny")];
        var forced = Run("P19", [.. blocked, ("Privacy.PolicyCamera", "1")]);
        Assert.Contains(forced.Evidence, e => e.EndsWith(@"ConsentStore\webcam → Value = Deny"));
        Assert.Contains(forced.Evidence, e => e.Contains("LetAppsAccessCamera = 1"));
        Assert.Contains("Camera: a hotărât politica (LetAppsAccessCamera = 1)", forced.Evidence);
        Assert.Contains(forced.Evidence, e => e.StartsWith("Microfonul: a hotărât setarea din ConsentStore"));
        Assert.DoesNotContain(forced.Evidence, e => e.Contains("Allow"));
        Assert.Contains("Acces la cameră: permis prin politică; acces la microfon: blocat.", forced.Detail);

        var unread = Run("P19", [.. blocked, ("Privacy.PolicyMicrophone", "")]);
        Assert.Contains(unread.Evidence, e => e.EndsWith(@"ConsentStore\microphone → Value = Deny"));
        Assert.Contains(unread.Evidence, e => e.Contains("LetAppsAccessMicrophone = necitit"));
        Assert.Contains("nu s-a putut citi: politica pentru microfon.", unread.Detail);
        Assert.Contains("nu s-a putut citi: setarea pentru cameră.", Run("P19", ("Privacy.Microphone", "Deny")).Detail);
    }

    [Fact]
    public void P31_an_unread_access_setting_is_neither_blocked_nor_allowed()
    {
        var c = Run("P31", ("Hardware.Cameras", "1"), ("Hardware.Microphones", "0"), ("Hardware.Speakers", "0"), ("Privacy.Webcam", "Deny"), ("Privacy.Microphone", "Deny"), ("Privacy.PolicyCamera", ""));
        Assert.Equal(ControlStatus.DeVerificat, c.Status);
        Assert.Contains("cameră necitită", c.Detail);
        Assert.Contains("nu se știe dacă aplicațiile au acces", c.Detail);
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
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\PrivateProfile!EnableFirewall",    // the policy of the private profile
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\StandardProfile!EnableFirewall",   // the old administrative template
                     @"SOFTWARE\Policies\Microsoft\WindowsFirewall\PublicProfile!EnableFirewall",
                     @"SOFTWARE\Policies\Microsoft\Windows\EventLog\Security!MaxSize",
                     @"SOFTWARE\Policies\Microsoft\W32Time\Parameters!Type",
                     @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy!LetAppsAccessCamera",
                 })
            Assert.Contains(expected, read);
        Assert.Contains("Firewall.Policy.Private", s.Keys);
        Assert.Contains("Firewall.Policy.Standard", s.Keys);
    }
}
