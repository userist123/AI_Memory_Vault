using System;
using System.Collections.Generic;
using System.Linq;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The technique numbers the rules of this application still use and that MITRE ATT&amp;CK has revoked, each with the number that replaced
/// it („revoked-by” in the enterprise data of ATT&amp;CK 20.1). The page „Tehnici de atac” and the report say both, from this one list.
/// </summary>
public static class AttackNumbers
{
    private static readonly Dictionary<string, string> Replaced = new(StringComparer.OrdinalIgnoreCase)
    {
        ["T1562"] = "T1685", ["T1562.001"] = "T1685", ["T1562.002"] = "T1685.001", ["T1562.004"] = "T1686",
        ["T1070.001"] = "T1685.005", ["T1574.002"] = "T1574.001",
    };

    /// <summary>The number used today instead of <paramref name="technique"/>; null when the number was not revoked.</summary>
    public static string? Current(string? technique) => Replaced.GetValueOrDefault((technique ?? "").Trim());

    /// <summary>One sentence for the revoked numbers among <paramref name="techniques"/>; "" when there is none.</summary>
    public static string Note(IEnumerable<string> techniques)
    {
        var pairs = techniques.Select(t => t.Trim().ToUpperInvariant()).Distinct().Where(t => Current(t) is not null)
            .OrderBy(t => t, StringComparer.Ordinal).Select(t => $"{t} este azi {Current(t)}").ToList();
        return pairs.Count == 0 ? "" : $"Numere retrase din ATT&CK: {string.Join(", ", pairs)}.";
    }
}
