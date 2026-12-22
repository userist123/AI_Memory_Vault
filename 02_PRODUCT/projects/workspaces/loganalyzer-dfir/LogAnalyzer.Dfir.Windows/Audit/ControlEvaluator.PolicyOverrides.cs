namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// Settings Windows keeps in two places: the value under a policy key, when it is there, wins over the one the settings windows change. A policy value that
/// could not be read leaves the setting unknown (the local value may be overridden by it). The collector keeps both raw; the choice is made here.
/// </summary>
public static partial class ControlEvaluator
{
    /// <summary>The value in force and whether the policy gave it. A missing policy entry = no policy.</summary>
    internal static (string Value, bool FromPolicy) Effective(StationFacts f, string policyKey, string localKey)
    {
        var policy = f.Settings.GetValueOrDefault(policyKey, Absent);
        return policy == Absent ? (f.Settings.GetValueOrDefault(localKey, ""), false) : (policy, true);
    }

    private static (string State, string Evidence) FirewallProfile(StationFacts f, string profile)
    {
        var (v, fromPolicy) = Effective(f, "Firewall.Policy." + profile, "Firewall." + profile);
        var key = profile == "Private" ? "StandardProfile" : profile + "Profile";
        if (!fromPolicy) return (v, $"setarea locală a firewall-ului, profil {key}: {(v.Length == 0 ? "necitită" : v)}");
        var state = v == "1" ? "activ" : v == "0" ? "inactiv" : "";
        return (state, $@"HKLM\SOFTWARE\Policies\Microsoft\WindowsFirewall\{key} → EnableFirewall = {(v.Length == 0 ? "necitit" : v)} (politică; are prioritate)");
    }

    /// <summary>„Allow” when a policy forces the access of apps (LetAppsAccess… = 1), whatever the consent store says; a forced deny (2) covers only
    /// Store apps, so the consent store still decides there.</summary>
    private static string Consent(StationFacts f, string policyKey, string localKey)
    {
        var policy = f.Settings.GetValueOrDefault(policyKey, Absent);
        return policy == "1" ? "Allow" : policy.Length == 0 ? "" : f.Settings.GetValueOrDefault(localKey, "");
    }
}
