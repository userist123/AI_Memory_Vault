using System.Globalization;
using System.Text;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// One name in every way it can be written: „Ștefănescu” with a comma below or with the old cedilla, composed or decomposed (NFD), with all, a part or none of its diacritics, in capitals or not.
/// The names of a case are compared on a folded copy; <see cref="Fold(string, out int[])"/> gives the way back to the original text.
/// </summary>
internal sealed class NameSpelling : IEqualityComparer<string>
{
    public static NameSpelling Same { get; } = new();

    /// <summary>A mark that stands on the letter before it (NFD) or cannot be seen: not a letter of its own.</summary>
    private const char Dropped = '\0';
    private static readonly char[] Table = [.. Enumerable.Range(0, 0x2000).Select(c => Compute((char)c))];

    private static char Compute(char c)
    {
        if (c < 0x80) return char.ToLowerInvariant(c);
        if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format) return Dropped;
        if (!char.IsLetter(c)) return c;
        var apart = c.ToString().Normalize(NormalizationForm.FormD);
        return char.ToLowerInvariant(apart.Skip(1).All(m => CharUnicodeInfo.GetUnicodeCategory(m) == UnicodeCategory.NonSpacingMark) ? apart[0] : c);
    }

    private static char Of(char c) => c < Table.Length ? Table[c] : Compute(c);

    public static string Fold(string s) => Fold(s, out _);

    /// <param name="at">The place in <paramref name="s"/> of every character of the folded copy; null when it is the same.</param>
    public static string Fold(string s, out int[]? at)
    {
        at = null;
        if (Ascii.IsValid(s)) return s.ToLowerInvariant();
        int dropped = 0;
        foreach (var c in s) if (Of(c) == Dropped) dropped++;
        if (dropped == 0) return string.Create(s.Length, s, static (made, from) => { for (int i = 0; i < made.Length; i++) made[i] = Of(from[i]); });
        var places = at = new int[s.Length - dropped];
        return string.Create(places.Length, (s, places), static (made, x) =>
        {
            for (int i = 0, n = 0; i < x.s.Length; i++)
                if (Of(x.s[i]) is not Dropped and var f) { made[n] = f; x.places[n++] = i; }
        });
    }

    /// <summary>Letters written apart from their diacritics (NFD) put together: a pattern that looks for letters does not see the end of a word at the mark.</summary>
    public static string Composed(string s)
    {
        if (s.AsSpan().IndexOfAnyInRange('\u0300', '\u036F') < 0) return s;
        var made = new StringBuilder(s.Length);
        foreach (var c in s)
            if (c is >= '\u0300' and <= '\u036F' && made.Length > 0 && char.IsLetter(made[^1]) && $"{made[^1]}{c}".Normalize(NormalizationForm.FormC) is { Length: 1 } one) made[^1] = one[0];
            else made.Append(c);
        return made.ToString();
    }

    public bool Equals(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        for (int i = 0, j = 0; ; i++, j++)
        {
            while (i < a.Length && Of(a[i]) == Dropped) i++;
            while (j < b.Length && Of(b[j]) == Dropped) j++;
            if (i >= a.Length || j >= b.Length) return i >= a.Length && j >= b.Length;
            if (Of(a[i]) != Of(b[j])) return false;
        }
    }

    public int GetHashCode(string s)
    {
        if (s.Length > 256) return string.GetHashCode(Fold(s).AsSpan());
        Span<char> folded = stackalloc char[s.Length];
        int n = 0;
        foreach (var c in s) if (Of(c) is not Dropped and var f) folded[n++] = f;
        return string.GetHashCode(folded[..n]);
    }
}
