namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// Settings Windows keeps in two places: the value under a policy key, when it is there, wins over the one the settings windows change. A policy value that
/// could not be read leaves the setting unknown (the local value may be overridden by it). The collector keeps both raw; the choice is made here.
/// </summary>
public static partial class ControlEvaluator
{
    /// <summary>
    /// A policy value as it was read: <see cref="Absent"/> = the key was read and holds no policy, "" = not read. The collector writes every key
    /// (<see cref="StationFactCollector.ReadPolicyOverrides"/>), so one that is missing from the facts was not read: unknown, never „no policy”.
    /// </summary>
    private static string Policy(StationFacts f, string key) => f.Settings.GetValueOrDefault(key, "");

    /// <summary>The value in force and whether the policy gave it (or would, had it been read).</summary>
    internal static (string Value, bool FromPolicy) Effective(StationFacts f, string policyKey, string localKey)
    {
        var policy = Policy(f, policyKey);
        return policy == Absent ? (f.Settings.GetValueOrDefault(localKey, ""), false) : (policy, true);
    }

    private static string FirewallProfileName(string profile) => profile switch { "Domain" => "de domeniu", "Private" => "privat", _ => "public" };

    /// <summary>
    /// The state of one firewall profile and one line per value read, saying which one decided. The private profile has two policy keys
    /// (<see cref="StationFactCollector.FirewallPolicyKeys"/>): off in either is off. A key that could not be read, or the old key alone asking for „on” over a
    /// local setting that is not on, leaves the state unknown: it is never taken as on.
    /// </summary>
    private static (string State, IReadOnlyList<string> Evidence) FirewallProfile(StationFacts f, string profile)
    {
        var local = f.Settings.GetValueOrDefault("Firewall." + profile, "");
        var localLine = $"setarea locală a firewall-ului, profilul {FirewallProfileName(profile)}: {(local.Length == 0 ? "necitită" : local)}";
        var policies = StationFactCollector.FirewallPolicyKeys.Where(k => k.Profile == profile || (profile == "Private" && k.Profile == "Standard"))
            .Select(k => (k.Key, Old: k.Profile == "Standard", Value: Policy(f, "Firewall.Policy." + k.Profile)))
            .Where(k => k.Value != Absent).ToList();
        if (policies.Count == 0) return (local, [localLine]);

        bool off = policies.Any(k => k.Value == "0"), unclear = !off && policies.Any(k => k.Value != "1");
        bool oldKeyAlone = !off && !unclear && policies.All(k => k.Old) && local != "activ";
        var lines = policies.Select(k =>
        {
            bool decides = off ? k.Value == "0" : !unclear || k.Value != "1";
            return $@"HKLM\SOFTWARE\Policies\Microsoft\WindowsFirewall\{k.Key} → EnableFirewall = {(k.Value.Length == 0 ? "necitit" : k.Value)} (politică{(k.Old ? " din modelul administrativ vechi" : "")}"
                + (oldKeyAlone ? "; setarea locală nu este pornită și nu se poate stabili care dintre ele se aplică)"
                    : !decides ? ")"
                    : off && policies.Count > 1 ? "; ea a hotărât: oprit într-una dintre chei înseamnă oprit)"
                    : "; are prioritate)");
        }).ToList();
        if (oldKeyAlone) lines.Add(localLine);
        return (off ? "inactiv" : unclear || oldKeyAlone ? "" : "activ", lines);
    }

    /// <summary>„Allow” when a policy forces the access of apps (LetAppsAccess… = 1), whatever the consent store says; a forced deny (2) covers only
    /// Store apps, so the consent store still decides there.</summary>
    private static string Consent(StationFacts f, string policyKey, string localKey)
    {
        var policy = Policy(f, policyKey);
        return policy == "1" ? "Allow" : policy.Length == 0 ? "" : f.Settings.GetValueOrDefault(localKey, "");
    }

    /// <summary>The evidence of P19 for one device: the values as they were read, then the source that decided (never the result written as if it had been read).</summary>
    private static IEnumerable<string> ConsentEvidence(StationFacts f, string device, string store, string localKey, string policyName, string policyKey)
    {
        static string Raw(string v) => v == Absent ? "nesetat" : v.Length == 0 ? "necitit" : v;
        var policy = Policy(f, policyKey);
        yield return $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{store} → Value = {Raw(f.Settings.GetValueOrDefault(localKey, ""))}";
        yield return $@"HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy → {policyName} = {Raw(policy)} (1 = forțat permis, are prioritate)";
        yield return $"{device}: " + (policy == "1" ? $"a hotărât politica ({policyName} = 1)"
            : policy.Length == 0 ? $"nu se poate stabili, politica ({policyName}) nu a putut fi citită și ar avea prioritate"
            : "a hotărât setarea din ConsentStore; nicio politică nu forțează accesul");
    }

    /// <summary>What could not be read for one device of P19 (empty = everything that decides was read).</summary>
    private static string ConsentUnread(StationFacts f, string device, string localKey, string policyKey)
    {
        var policy = Policy(f, policyKey);
        return policy.Length == 0 ? "politica pentru " + device : policy != "1" && f.Settings.GetValueOrDefault(localKey, "").Length == 0 ? "setarea pentru " + device : "";
    }

    // ---- Windows 11 „Protecția administratorului” ----------------------------------------------------------------------------------------

    /// <summary>
    /// With Administrator protection on, Windows 11 itself creates a hidden administrator account named admin_&lt;user&gt; at the first elevation. A name proves
    /// nothing (anyone can create an account with it), so the text says „poate fi” and how to check, and no result changes because of it.
    /// </summary>
    internal static bool MayBeWindowsAdminAccount(string name) => name.StartsWith("admin_", StringComparison.OrdinalIgnoreCase) && name.Length > "admin_".Length;

    internal const string WindowsAdminAccountCheck =
        "Verificați în Securitate Windows → Protecția contului dacă „Protecția administratorului” este pornită și dacă persoana al cărei nume urmează după „admin_” are cont pe stație; dacă nu, tratați contul ca pe unul creat de o persoană.";

    /// <summary>The sentence for the accounts of a list that may be the ones made by Windows; empty when there is none.</summary>
    internal static string WindowsAdminAccountNote(IEnumerable<string> names)
    {
        var found = names.Where(MayBeWindowsAdminAccount).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return found.Count == 0 ? ""
            : $" {string.Join(", ", found)}: {(found.Count == 1 ? "poate fi contul creat" : "pot fi conturile create")} chiar de Windows 11 când „Protecția administratorului” este pornită; numele singur nu dovedește acest lucru. {WindowsAdminAccountCheck}";
    }
}
