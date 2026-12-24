using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// „PlainStory” puts the person before a PlainWhat that begins with a small letter („Cineva … a conectat”). So such a text is a verb clause in the singular;
/// anything else (a noun, a plural) is a whole clause and begins with a capital. Source scan of every literal that can begin a PlainWhat.
/// Correlation.cs is left out: its two „în transcrierea / în istoricul …” sentences belong to another work package.
/// </summary>
public sealed class PlainWhatClauseTests
{
    private static string CoreFolder([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(here)!)!, "LogAnalyzer.Dfir.Core");

    /// <summary>The string literals that can be the first words of the expression starting at <paramref name="i"/>: after „=”, „?”, „:” or „(”, before any „+”.</summary>
    private static IEnumerable<string> Heads(string text, int i)
    {
        int depth = 0, tail = int.MaxValue;
        bool head = true;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"' || (c == '$' && i + 1 < text.Length && text[i + 1] == '"'))
            {
                i = text.IndexOf('"', i) + 1;
                var literal = new StringBuilder();
                for (var braces = 0; i < text.Length && (text[i] != '"' || braces > 0); i++)
                {
                    if (text[i] == '\\') i++;
                    else if (text[i] == '{') braces++;
                    else if (text[i] == '}') braces--;
                    literal.Append(text[i]);
                }
                if (head && depth < tail) yield return literal.ToString();
                head = false;
            }
            else if (c is '(' or '[' or '{') { depth++; head = c == '('; }
            else if (c is ')' or ']' or '}') { if (--depth < 0) yield break; if (depth < tail - 1) tail = int.MaxValue; head = false; }
            else if (c is ',' or ';') { if (depth == 0) yield break; head = false; }
            else if (c == '+') { tail = Math.Min(tail, depth + 1); head = false; }
            else if (c is '?' or ':') head = true;
            else if (!char.IsWhiteSpace(c)) head = false;
            i++;
        }
    }

    [Fact]
    public void A_PlainWhat_that_begins_with_a_small_letter_is_a_verb_clause()
    {
        var bad = new List<string>();
        var seen = 0;
        foreach (var file in Directory.EnumerateFiles(CoreFolder(), "*.cs", SearchOption.AllDirectories).Where(f => !f.EndsWith("Correlation.cs", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\b(?:PlainWhat|vssPlain)\s*=(?!=)"))
                foreach (var s in Heads(text, m.Index + m.Length))
                {
                    seen++;
                    if (s.Length > 0 && char.IsLower(s[0]) && !Regex.IsMatch(s, "^(a|s-a|are) ")) bad.Add($"{Path.GetFileName(file)}: {s}");
                }
        }
        Assert.True(seen > 40, $"the scan found only {seen} texts");
        Assert.Empty(bad);
    }
}
