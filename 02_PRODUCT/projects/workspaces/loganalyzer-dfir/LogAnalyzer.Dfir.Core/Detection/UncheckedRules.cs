using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Detection;

/// <summary>A loaded rule that had nothing to check on this case, and what it was missing.</summary>
public sealed record UncheckedRule(string RuleId, string Title, string Missing);

public static class UncheckedRules
{
    /// <summary>What is missing, with the number of rules that wait for it: "jurnalul X (lipsește din caz): 12 reguli; …".</summary>
    public static string Describe(IReadOnlyCollection<UncheckedRule> rules) =>
        string.Join("; ", rules.GroupBy(r => r.Missing, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}: {RoText.Count(g.Count(), "regulă", "reguli")}"));
}
