using MV = LogAnalyzer.Dfir.Presentation.ManualVerification;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// What to do about a configuration finding, in this order: the action and who does it, how it is checked again after the change, and what to check before changing
/// (the step of the rule contract). The action is the first step, so it is what „Ce faceți” and the remediation list print.
/// </summary>
internal static class ConfigurationSteps
{
    private const string Who = " Face: administratorul calculatorului.";

    public static List<string> For(string rule, string recheck, string? action = null)
    {
        var steps = new List<string> { (action ?? OwnerActions.ForRule(rule) ?? OwnerActions.Fallback) + Who, "După remediere, verificați din nou: " + recheck };
        steps.AddRange((RuleContracts.For(rule)?.NextSteps ?? []).Select(s => "Înainte de schimbare: " + s));
        return steps;
    }

    /// <summary>The registry values named by the evidence are read again on the station.</summary>
    public static string Registry(IEnumerable<string> locators)
    {
        var commands = locators.Select(l =>
        {
            int hive = l.IndexOf('\\'), name = l.LastIndexOf('\\');
            return hive > 0 && name > hive ? MV.RegQuery("HKLM\\" + l[..name], l[(name + 1)..]) : "";
        }).Where(c => c.Length > 0 && !c.Contains("DefaultPassword", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        return commands.Count == 0 ? "faceți o nouă colectare și rulați din nou analiza."
            : $"rulați „{string.Join("”, „", commands)}” și faceți apoi o nouă colectare: constatarea nu trebuie să mai apară.";
    }
}
