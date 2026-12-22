using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The key under which repetitions of one PowerShell command or script are one finding (customer run 2026-12-22: 139 findings that differed only by the
/// GUID of a temporary file). ONLY a bare GUID and a random file name under a temporary folder are replaced by a placeholder. Addresses, URLs, domains,
/// ports, account names, switches and encoded payloads are never touched; an encoded command is compared by its whole DECODED text. A GUID that names
/// something (braced or CLSID form, part of a URL, a network path or a domain) is kept.
/// </summary>
internal static class GroupKeys
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private const int MaxInput = 32_768;

    private static readonly Regex Guid = new(@"(?<![0-9A-Za-z{.@])[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}(?![0-9A-Za-z}@])(?!\.(?!(?:ps1|tmp|out|log|txt|xml|bat|cmd|vbs|json|zip|pid|err|dat|lock)(?![\w.-])))",
        RegexOptions.CultureInvariant, Limit);

    private const string TempFolder = @"(?<=(?:[\\/]|\$env:|%)(?:temp|tmp)%?[\\/])";

    /// <summary>GetTempFileName ("tmp1A2B.tmp"); only the .tmp form, never a program.</summary>
    private static readonly Regex TempName = new(TempFolder + @"tmp[0-9A-F]{3,8}(?=\.tmp(?![\w.]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    /// <summary>GetRandomFileName ("k3jd9fsa.x2p"): 8 characters with a digit and a 3-character extension that is not one of a program, script or document.</summary>
    private static readonly Regex RandomName = new(TempFolder + @"(?=[a-z]*[0-9])[a-z0-9]{8}(?=\.(?!(?:exe|dll|sys|scr|com|cpl|msi|ps1|bat|cmd|vbs|js|hta|wsf|lnk|jar|zip|7z|rar|doc|xls|pdf|txt|log|xml)(?![\w.]))[a-z0-9]{3}(?![\w.]))",
        RegexOptions.CultureInvariant, Limit);

    /// <summary>The same encoded-command switch forms as <see cref="Correlation.DecodedCommand"/>.</summary>
    private static readonly Regex Encoded = new(@"\s[-/](?:e|en|enc|enco|encod|encode|encoded|encodedc|encodedco|encodedcom|encodedcomm|encodedcomma|encodedcomman|encodedcommand|ec)\s+[""']?(?<b>[A-Za-z0-9+/=]{8,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    private static readonly Regex LongToken = new(@"[A-Za-z0-9+/]{24,}", RegexOptions.CultureInvariant, Limit);

    /// <summary>The text with the variable identifiers replaced; the text itself when a match runs out of time (then nothing is merged).</summary>
    internal static string Normalize(string text)
    {
        try
        {
            var t = Guid.Replace(text, m => NamesSomething(text, m) ? m.Value : "<id>");
            return RandomName.Replace(TempName.Replace(t, "<temp>"), "<temp>");
        }
        catch (RegexMatchTimeoutException) { return text; }
    }

    /// <summary>A GUID that is part of a URL or network path, or that names a COM class (CLSID form or "new:" moniker).</summary>
    private static bool NamesSomething(string text, Match m)
    {
        int start = m.Index;
        while (start > 0 && m.Index - start < 2048 && !IsBreak(text[start - 1])) start--;
        var before = text[start..m.Index];
        if (before.Contains("://", StringComparison.Ordinal) || before.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        if (before.EndsWith("new:", StringComparison.OrdinalIgnoreCase)) return true;   // a COM moniker: the GUID is the class
        int from = Math.Max(0, m.Index - 48);
        return text.AsSpan(from, m.Index - from).Contains("clsid", StringComparison.OrdinalIgnoreCase);
        static bool IsBreak(char c) => char.IsWhiteSpace(c) || c is '"' or '\'';
    }

    /// <summary>The key of one command line (or typed command).</summary>
    internal static string Command(string commandLine)
    {
        if (commandLine.Length > MaxInput) return "raw:" + commandLine;
        try
        {
            var m = Encoded.Match(commandLine);
            if (!m.Success) return Cased(Normalize(commandLine));
            var b = m.Groups["b"];
            var decoded = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(b.Value));
            return Cased(Normalize(commandLine[..b.Index] + "<enc>" + commandLine[(b.Index + b.Length)..])) + "\u0001" + Normalize(decoded);
        }
        catch (Exception ex) when (ex is FormatException or RegexMatchTimeoutException) { return "raw:" + commandLine; }
    }

    /// <summary>PowerShell ignores case, an embedded payload does not: the case is kept when the text carries a long token.</summary>
    private static string Cased(string s) => LongToken.IsMatch(s) ? s : s.ToLowerInvariant();

    /// <summary>At most <paramref name="max"/> of the time-ordered items, always with the first and the last.</summary>
    internal static List<T> FirstAndLast<T>(IReadOnlyList<T> items, int max = 20) =>
        items.Count <= max ? [.. items] : [.. items.Take(max - 1), items[^1]];
}
