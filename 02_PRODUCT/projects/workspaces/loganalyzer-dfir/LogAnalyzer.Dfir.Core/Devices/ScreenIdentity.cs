using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// What a screen says about itself: the first 128 bytes of its EDID, as Windows keeps them in the registry (layout: Linux v6.12 include/drm/drm_edid.h). Maker (three letters), product code,
/// serial, year and the texts of the display descriptors 0xFC (name), 0xFF (serial) and 0xFE (other text); the extension blocks are not read.
/// The bytes come from the screen, so whoever builds a device chooses them: a wrong checksum is told, a text is cleaned, a year that cannot be real and a serial that every screen of a kind
/// carries are left out.
/// </summary>
public sealed record ScreenIdentity(string Maker, string ProductCode, uint SerialNumber, string SerialText, string Name, string OtherText, int? Year, bool YearOfModel, bool ChecksumValid)
{
    public const int BlockBytes = 128;
    private const int FirstDescriptor = 54, DescriptorBytes = 18, TextAt = 5, MaxTextChars = 64;
    private static ReadOnlySpan<byte> Header => [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];

    /// <summary>The serial that tells this screen from another of its kind: the text, else the number; "" when the screen gives none.</summary>
    public string Serial => !IsPlaceholder(SerialText) ? SerialText : SerialNumber is 0 or 0x01010101 or uint.MaxValue || IsSequence(Written(SerialNumber)) ? "" : Written(SerialNumber);

    /// <summary>What the maker left in the place of the serial, when the screen gives none: „N/A”, „0000000000000”.</summary>
    public string NoRealSerial => Serial.Length == 0 ? SerialText : "";

    private static string Written(uint n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The identity in <paramref name="edid"/>; null when it is shorter than a block or has another header (nothing is guessed from it). <paramref name="thisYear"/>: a later year is not real.</summary>
    public static ScreenIdentity? Read(ReadOnlySpan<byte> edid, int thisYear)
    {
        if (edid.Length < BlockBytes || !edid[..Header.Length].SequenceEqual(Header)) return null;
        var b = edid[..BlockBytes];
        int sum = 0;
        foreach (var x in b) sum += x;

        // three letters of five bits, A = 1
        int packed = BinaryPrimitives.ReadUInt16BigEndian(b[8..]);
        Span<char> letters = [(char)('@' + (packed >> 10 & 0x1F)), (char)('@' + (packed >> 5 & 0x1F)), (char)('@' + (packed & 0x1F))];
        bool known = true;
        foreach (var c in letters) known &= char.IsAsciiLetterUpper(c);

        string name = "", serial = "", other = "";
        for (int at = FirstDescriptor; at + DescriptorBytes <= BlockBytes - 2; at += DescriptorBytes)
        {
            var d = b.Slice(at, DescriptorBytes);
            if (d[0] != 0 || d[1] != 0 || d[2] != 0) continue;   // a timing, not a text
            switch (d[3])
            {
                case 0xFC: name = Join(name, TextOf(d[TextAt..])); break;
                case 0xFF: serial = Join(serial, TextOf(d[TextAt..])); break;
                case 0xFE: other = Join(other, TextOf(d[TextAt..])); break;
            }
        }
        int year = 1990 + b[17];   // 0 is „not given”: the format is of 1994; a week of 255 says that it is the year of the model, not the one it was made in
        return new(known ? new string(letters) : "", BinaryPrimitives.ReadUInt16LittleEndian(b[10..]).ToString("X4", CultureInfo.InvariantCulture), BinaryPrimitives.ReadUInt32LittleEndian(b[12..]),
            serial, name, other, b[17] == 0 || year > thisYear + 1 ? null : year, b[16] == 0xFF, sum % 256 == 0);
    }

    /// <summary>The text of a descriptor ends at a line feed, or fills its 13 bytes. One byte is one character, so a hidden or a writing-direction character cannot come from here unseen.</summary>
    private static string TextOf(ReadOnlySpan<byte> raw)
    {
        int end = raw.IndexOfAny((byte)'\n', (byte)0);
        return RemoteToolLogText.Sane(Encoding.Latin1.GetString(end < 0 ? raw : raw[..end]), MaxTextChars);
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : b.Length == 0 ? a : a + " " + b;

    /// <summary>What makers leave in the place of a serial, without spaces and marks: „N/A”, „S/N”, „Serial Number”.</summary>
    private static readonly HashSet<string> NotWritten = new(StringComparer.OrdinalIgnoreCase)
        { "NA", "NONE", "NULL", "SERIAL", "SERIALNO", "SERIALNUMBER", "SN", "UNKNOWN", "DEFAULT", "16843009", "01010101", "0x01010101" };

    /// <summary>A text that names no single screen: none, one character repeated („0000000000000”), the digits in their order („1234567890123”), a word for „not given”, or 0x01010101 written as text.</summary>
    private static bool IsPlaceholder(string s)
    {
        var bare = string.Concat(s.Where(char.IsLetterOrDigit));
        return bare.Length == 0 || bare.All(c => c == bare[0]) || NotWritten.Contains(bare) || IsSequence(bare);
    }

    /// <summary>„123456…”, „0123456789…”: at least six digits, each one more than the digit before it.</summary>
    private static bool IsSequence(string s)
    {
        if (s.Length < 6 || s[0] is not ('0' or '1')) return false;
        for (int i = 0; i < s.Length; i++) if (!char.IsAsciiDigit(s[i]) || i > 0 && s[i] - '0' != (s[i - 1] - '0' + 1) % 10) return false;
        return true;
    }
}
