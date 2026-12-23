using System.Text;

namespace LogAnalyzer.Dfir.Registers;

/// <summary>
/// The text of an imported file. A Romanian Excel saves „CSV” in the Windows-1250 code page, not in UTF-8: read as UTF-8 it loses ă, â, î, ș, ț without a word.
/// Read here: UTF-8 (with or without BOM), UTF-16 with BOM, and Windows-1250 when the bytes are not valid UTF-8. A code page without a letter writes „?” in its place: in a file that shows no
/// other letter outside ASCII a „?” that touches a letter is a lost one („?tefan Mo?”).
/// </summary>
public static class RegisterText
{
    public static string Decode(byte[] bytes, out string encoding)
    {
        ReadOnlySpan<byte> b = bytes;
        if (b is [0xFF, 0xFE, ..]) { encoding = "UTF-16"; return Encoding.Unicode.GetString(b[2..]); }
        if (b is [0xFE, 0xFF, ..]) { encoding = "UTF-16"; return Encoding.BigEndianUnicode.GetString(b[2..]); }
        bool bom = b is [0xEF, 0xBB, 0xBF, ..];
        try
        {
            encoding = "UTF-8";
            var text = new UTF8Encoding(false, true).GetString(bom ? b[3..] : b);
            return bom || b.ContainsAnyExceptInRange((byte)0, (byte)0x7F) ? text : LostLetter.Replace(text, "\uFFFD");
        }
        catch (DecoderFallbackException) when (!bom)
        {
            encoding = "Windows-1250 (Europa Centrală)";
            // 1250 has no ș and ț with comma below: an Excel that saves in it writes „?” in their place, so a „?” inside a word is a lost letter
            return LostLetter.Replace(CodePagesEncodingProvider.Instance.GetEncoding(1250)!.GetString(b), "\uFFFD");
        }
        catch (DecoderFallbackException)
        {
            encoding = "UTF-8";
            return Encoding.UTF8.GetString(b[3..]);   // says it is UTF-8 and is damaged: the damaged characters are refused row by row
        }
    }

    private static readonly System.Text.RegularExpressions.Regex LostLetter = new(@"(?<=\p{L})\?|\?(?=\p{L})", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Said for a row that is left out because of such a character.</summary>
    public const string DamagedRow = "rândul are litere pierdute la salvarea fișierului sau caractere care nu au putut fi citite; nu a fost adăugat. Salvați fișierul din nou ca „CSV UTF-8”; un „?” scris lângă o literă se scoate";

    public static string ReadFile(string path, out string encoding) => Decode(File.ReadAllBytes(path), out encoding);

    /// <summary>A character that stands for a byte nobody could read (or a control code no name holds).</summary>
    public static bool Damaged(string s) => s.Any(c => c == '\uFFFD' || c == '\0' || c is >= '\u0080' and <= '\u009F');
}
