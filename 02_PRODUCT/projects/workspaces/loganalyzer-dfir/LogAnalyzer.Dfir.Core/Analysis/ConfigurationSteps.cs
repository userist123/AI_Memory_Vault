using MV = LogAnalyzer.Dfir.Presentation.ManualVerification;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// What to do about a configuration finding: the action and who does it, then how it is checked again after the change. What must be checked, noted or saved before the change is
/// in the action itself, ahead of the change (tester P3-10): the action is the first step, so it is what „Ce faceți” and the remediation list print, and a check written after it is read too late.
/// </summary>
internal static class ConfigurationSteps
{
    private const string Who = " Face: administratorul calculatorului.";

    /// <summary>
    /// The first words of every step that changes the station (deletes, moves, stops, starts or restarts something, sets a value or a password), here and in <c>owner_actions.json</c>:
    /// the change can destroy what a specialist still has to see.
    /// </summary>
    public const string Gate = "După ce un specialist a verificat constatările grave și a salvat probele: ";

    public static List<string> For(string rule, string recheck, string? action = null) =>
        [(action ?? OwnerActions.ForRule(rule) ?? OwnerActions.Fallback) + Who, "După remediere, verificați din nou: " + recheck];

    /// <summary>The registry values named by the evidence are read again on the station.</summary>
    public static string Registry(IEnumerable<string> locators)
    {
        var commands = locators.Select(l =>
        {
            int hive = l.IndexOf('\\'), name = l.LastIndexOf('\\');
            return hive > 0 && name > hive ? MV.RegQuery("HKLM\\" + l[..name], l[(name + 1)..]) : "";
        }).Where(c => c.Length > 0 && !c.Contains("DefaultPassword", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return commands.Count == 0 ? "faceți o nouă colectare și rulați din nou analiza."
            : $"rulați {(commands.Any(MV.OnlyInPowerShell) ? "numai în PowerShell " : "")}„{string.Join("”, „", commands)}” și faceți apoi o nouă colectare: constatarea nu trebuie să mai apară.";
    }
}
