namespace LogAnalyzer.Dfir.Detection;

/// <summary>
/// What the arguments of Set-MpPreference / Add-MpPreference weaken: protections switched off and exclusions added. PowerShell takes any unambiguous start of a
/// parameter name. The names are the ones the investigation engine knows (Correlation.DefenderCommand); a test keeps the two in step.
/// </summary>
public static class DefenderPreferences
{
    public static readonly IReadOnlyList<string> Switches =
        ["DisableRealtimeMonitoring", "DisableBehaviorMonitoring", "DisableIOAVProtection", "DisableScriptScanning", "DisableBlockAtFirstSeen",
         "DisableIntrusionPreventionSystem", "DisableArchiveScanning"];
    public static readonly IReadOnlyList<string> Exclusions = ["ExclusionPath", "ExclusionExtension", "ExclusionProcess", "ExclusionIpAddress"];

    /// <param name="Parameter">The full name of the parameter.</param>
    /// <param name="Values">The excluded paths, extensions, processes or addresses; empty for a switch.</param>
    public sealed record Weakening(string Parameter, bool IsExclusion, IReadOnlyList<string> Values);

    /// <param name="args">The words after the name of the cmdlet.</param>
    public static IReadOnlyList<Weakening> Read(IReadOnlyList<string> args)
    {
        var found = new List<Weakening>();
        for (int i = 0; i < args.Count; i++)
        {
            if (!IsParameter(args[i])) continue;
            var word = args[i][1..];
            int colon = word.IndexOf(':');
            string name = colon < 0 ? word : word[..colon], inline = colon < 0 ? "" : word[(colon + 1)..];
            if (Full(name) is not { } full) continue;
            var values = new List<string>();
            if (inline.Length > 0) values.Add(inline);
            else
                for (int j = i + 1; j < args.Count && !IsParameter(args[j]); j++) values.Add(args[j]);
            if (Switches.Contains(full))
            {
                if (values.Count > 0 && IsTrue(values)) found.Add(new Weakening(full, false, []));
                continue;
            }
            // „C:\Temp,C:\”, „'a', 'b'” and „@('a','b')” are lists; a quotation mark right after a backslash can leave the rest of the line in the same word
            var list = values.SelectMany(v => v.Split(',')).Select(Item).Where(v => v.Length > 0).ToList();
            if (list.Count > 0) found.Add(new Weakening(full, true, list));
        }
        return found;
    }

    /// <summary>A value written as PowerShell lets it be written, reduced to its word: „'True'”, „([bool]1)”, „$True,” and „1” are all a plain literal.</summary>
    internal static string Literal(string value)
    {
        var v = value.ToLowerInvariant().Replace("[system.boolean]", "").Replace("[boolean]", "").Replace("[bool]", "").Replace("[int]", "");
        return v.Trim('"', '\'', ',', '(', ')', '{', '}', ';', ' ');
    }

    // „[bool] 1” is two words
    private static bool IsTrue(List<string> values) =>
        (Literal(values[0]) is { Length: > 0 } first ? first : values.Count > 1 ? Literal(values[1]) : "") is "1" or "$true" or "true";

    private static string Item(string value)
    {
        var v = value.Trim().TrimStart('@', '(').Trim();
        // counted once: the value is written by whoever ran the command, and may be nothing but brackets
        int spare = v.Count(c => c == ')') - v.Count(c => c == '('), end = v.Length;
        bool braceOpened = v.Contains('{');
        while (end > 0 && (char.IsWhiteSpace(v[end - 1]) || v[end - 1] == ')' && spare > 0 || v[end - 1] == '}' && !braceOpened))
            if (v[--end] == ')') spare--;
        v = v[..end];
        return v.TrimStart('"', '\'').Split('"', '\'')[0].Trim();
    }

    // PowerShell takes the long dashes too
    private static bool IsParameter(string word) => word.Length > 1 && word[0] is '-' or '\u2013' or '\u2014' or '\u2015';

    private static string? Full(string name)
    {
        if (name.Length <= "Disable".Length) return null;
        var names = Switches.Concat(Exclusions).Where(n => n.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return names.Count == 1 ? names[0] : null;
    }
}
