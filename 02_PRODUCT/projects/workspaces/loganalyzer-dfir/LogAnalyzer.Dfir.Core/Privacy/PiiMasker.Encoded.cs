using System.Buffers;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Dfir.Privacy;

/// <summary>
/// The same names written otherwise than as text: with percent signs, as an address writes them, with the numbers of their letters, as JSON and HTML write them, and inside the code of
/// „powershell -EncodedCommand”. Whoever reads a masked output can decode them, so what they say is masked like the text beside them.
/// </summary>
public sealed partial class PiiMasker
{
    /// <summary>Printed in place of a code whose text holds something that is masked.</summary>
    public const string CodeHidden = "[comandă codificată, ascunsă]";

    /// <summary>A text encoded again and again is followed so far; a code inside a code at this depth is not printed.</summary>
    private const int DeepestCode = 3;

    // ---- percent signs ----

    private static readonly SearchValues<char> PartEnds = SearchValues.Create("/\\?&#=\"'<>| \t\r\n\u00a0");

    /// <summary>„%BAtef%E3nescu”: an old program writes one byte for a letter, from the code page of this part of Europe.</summary>
    private static readonly Encoding OldPage = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
    private static readonly Regex OldEscape = Make("%([89A-Fa-f][0-9A-Fa-f])");

    private static string Unescaped(string part)
    {
        var read = Uri.UnescapeDataString(part);
        if (Uri.UnescapeDataString(read) != read) return read;                                      // encoded twice: the next reading decodes the rest
        return OldEscape.Replace(read, m => OldPage.GetString([Convert.ToByte(m.Groups[1].Value, 16)]) is var sign && IsLetter(sign) ? sign : m.Value);
    }

    /// <summary>The sign in the form that the address had for it.</summary>
    private static string Escaped(string sign, string part)
    {
        var escaped = Uri.EscapeDataString(sign);
        if (part.Contains(escaped, StringComparison.OrdinalIgnoreCase)) return escaped;
        var old = OldPage.GetBytes(sign);
        return OldPage.GetString(old) == sign && $"%{old[0]:X2}" is var one && part.Contains(one, StringComparison.OrdinalIgnoreCase) ? one : escaped;
    }

    private static bool IsEscape(string s, int at) => s[at] == '%' && at + 2 < s.Length && char.IsAsciiHexDigit(s[at + 1]) && char.IsAsciiHexDigit(s[at + 2]);

    /// <summary>
    /// „%C8%98tef%C4%83nescu.pdf”, „Popescu%20Ion”: every part of an address that is written with percent signs is read decoded. A part that names nobody stays as it is; in the others the signs
    /// that were encoded are encoded again, so the address keeps its form.
    /// </summary>
    private string MaskEncoded(string s, int depth)
    {
        StringBuilder? made = null;
        int copied = 0;
        for (int at = s.IndexOf('%'); at >= 0 && at < s.Length; at = at < s.Length ? s.IndexOf('%', at) : -1)
        {
            if (!IsEscape(s, at)) { at++; continue; }
            int from = s.AsSpan(copied, at - copied).LastIndexOfAny(PartEnds) + 1 + copied, to = s.AsSpan(at).IndexOfAny(PartEnds) is >= 0 and var n ? at + n : s.Length;
            var part = s[from..to];
            var read = Unescaped(part);
            at = to;
            if (read == part) continue;                                                             // „%95”: no letter of any text
            var masked = MaskAll(read, depth + 1);
            if (masked == read) continue;
            (made ??= new()).Append(s, copied, from - copied);
            foreach (var rune in masked.EnumerateRunes())
            {
                var sign = rune.ToString();
                bool encoded = sign == "%" ? part.Contains("%25", StringComparison.Ordinal) : read.Contains(sign, StringComparison.Ordinal) && !part.Contains(sign, StringComparison.Ordinal);
                made.Append(encoded ? Escaped(sign, part) : sign);
            }
            copied = to;
        }
        return made is null ? s : made.Append(s, copied, s.Length - copied).ToString();
    }

    // „%USERNAME%”, „%s”, „%1” stand in place of a name; in „%C8%99tefan” the percent sign begins a letter
    private static readonly Regex Variable = Make(@"^%(?:[\p{L}_][\w() -]*%(?![\p{L}\p{N}])|\w{0,2}$|(?![0-9A-Fa-f]{2}))");

    // ---- letters written by their number ----

    /// <summary>„\u0218tef” (JSON), „%u0218tef” (an old script), „&#536;tef”, „&#x218;tef”, „&icirc;” (HTML and XML, also encoded twice: „&amp;#536;”): each is one letter.</summary>
    private static readonly Regex NumberedLetter = Make(@"(?<!\\)(?<pre>\\*)\\u(?<x>[0-9A-Fa-f]{4})|%u(?<x>[0-9A-Fa-f]{4})|&(?:amp;){0,3}(?<e>#[0-9]{1,7};|#[xX][0-9A-Fa-f]{1,6};|[A-Za-z]{2,8};)");
    /// <summary>What stands before „\u0219” when it is a folder: „C:\Users\u0219\x”, „\\srv\u0219”. JSON writes such a path with the signs doubled.</summary>
    private static readonly Regex PathBefore = Make(@"(?:(?<![\p{L}\p{N}])[A-Za-z]:|(?<![^\s""'(=,;„])\\)\\(?![\\""])(?: (?!\\)|[^ ""„”<>|\r\n])*$");
    private const int LongestPath = 260;

    private static bool IsLetter(string sign) => sign.EnumerateRunes().All(r => Rune.IsLetterOrDigit(r) || Rune.GetUnicodeCategory(r) == UnicodeCategory.NonSpacingMark);

    /// <summary>The text with these letters as themselves. The other signs („\u0022”, „&lt;”) stay written as they were, so what is not a name keeps its form.</summary>
    private static string WithLetters(string s) =>
        !s.Contains('&') && !s.Contains("\\u", StringComparison.Ordinal) && !s.Contains("%u", StringComparison.Ordinal) ? s : NumberedLetter.Replace(s, m =>
        {
            if (m.Groups["e"].Success) return WebUtility.HtmlDecode("&" + m.Groups["e"].Value) is var sign && IsLetter(sign) ? sign : m.Value;
            var letter = ((char)Convert.ToUInt16(m.Groups["x"].Value, 16)).ToString();
            var before = m.Groups["pre"].Value;                                                     // „C:\\Users\\\u0219tef”: a sign of the path, then the letter
            bool folder = before.Length == 0 && m.Value[0] == '\\' && PathBefore.IsMatch(s.AsSpan(Math.Max(0, m.Index - LongestPath), Math.Min(m.Index, LongestPath) + 1));
            return folder || !IsLetter(letter) ? m.Value : before.Length < 2 ? letter : before + letter;
        });

    // ---- the code of a command ----

    private static readonly SearchValues<char> CodeSigns = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/");

    /// <summary>
    /// The code of „-EncodedCommand” is found by what it says, not by the word before it, which has a dozen spellings: Base64 that reads as a text of UTF-16. When something in that text is
    /// masked, no piece of the code is printed.
    /// </summary>
    private string MaskCodes(string s, int depth)
    {
        if (s.AsSpan().Count('A') < 2) return s;                                                    // the shortest code that is read has two
        StringBuilder? made = null;
        int copied = 0;
        for (int i = 0; i < s.Length;)
        {
            int from = s.AsSpan(i).IndexOfAny(CodeSigns);
            if (from < 0) break;
            from += i;
            int to = s.AsSpan(from).IndexOfAnyExcept(CodeSigns) is >= 0 and var n ? from + n : s.Length;
            i = to;
            // every other byte of such a text is a zero, which Base64 writes with „A”: an ordinary word is not decoded
            if (to - from < 16 || s.AsSpan(from, to - from).Count('A') * 8 < to - from || SecretMask.Decoded(s[from..to]) is not { } said) continue;
            if (to < s.Length && s[to] == '…') said += "…";                                         // a code that was cut can end inside a name
            if (!SaysAName(said, depth)) continue;
            while (i < s.Length && s[i] == '=') i++;
            (made ??= new()).Append(s, copied, from - copied).Append(CodeHidden);
            copied = i;
        }
        return made is null ? s : made.Append(s, copied, s.Length - copied).ToString();
    }

    private bool SaysAName(string said, int depth) => depth >= DeepestCode || !NameSpelling.Same.Equals(Restore(MaskAll(said, depth + 1)), said);
}
