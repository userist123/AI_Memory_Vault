using System.Text;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The CSV of the monitor's device list (pure): ';' separator (the Romanian Excel's list separator), values quoted when they hold ';', '"' or a line break
/// (quotes doubled), CRLF line ends, UTF-8 with a byte-order mark so Excel reads the diacritics. A value that starts like a formula ('=', '+', '-', '@', tab, CR) is
/// prefixed with an apostrophe so a spreadsheet never runs it (the device names and labels come from the device).
/// </summary>
public static class DeviceCsv
{
    public const char Separator = ';';

    /// <summary>The columns of the monitor page, in order; the first row of the file.</summary>
    public static readonly IReadOnlyList<string> Headers =
    [
        "Stare", "Nume", "Tip", "Producător", "Model", "VID", "PID", "Serie", "Capacitate", "Literă", "Etichetă", "Utilizator",
        "Prima apariție", "Ultima conectare", "Ultima deconectare", "Nr. de înregistrare", "Registru", "Alertă",
    ];

    public static string Quote(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v;
        return v.IndexOfAny([Separator, '"', '\r', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    public static string Line(IEnumerable<string?> cells) => string.Join(Separator, cells.Select(Quote));

    /// <summary>The name proposed for the file: the period of the list, by the clock of the station.</summary>
    public static string FileName(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        static string Stamp(DateTimeOffset t) => t.ToLocalTime().ToString("yyyyMMdd_HHmm", System.Globalization.CultureInfo.InvariantCulture);
        return $"Dispozitive_{Stamp(fromUtc)}-{Stamp(toUtc)}.csv";
    }

    /// <summary>The line under the rows: which list this is, for which period, and whose clock the hours of the file follow.</summary>
    /// <param name="missing">What the list does not have, and why ("" = nothing is known to be missing).</param>
    public static string Note(DateTimeOffset fromUtc, DateTimeOffset toUtc, int rows, string filter, string missing = "") =>
        $"Monitor dispozitive, perioada {DeviceText.LocalTime(fromUtc)} – {DeviceText.LocalTime(toUtc)} (cât a rulat monitorul în acest timp). Lista „{filter}”: " +
        $"{LogAnalyzer.Dfir.Language.RoText.Count(rows, "rând", "rânduri")}. Orele din fișier sunt ale ceasului stației (acum UTC{toUtc.ToLocalTime().ToString("zzz", System.Globalization.CultureInfo.InvariantCulture)})." +
        (missing.Length > 0 ? " " + missing : "");

    /// <summary>The whole file as text: the header row, then one row per device, then <paramref name="note"/> (<see cref="Note"/>) under them, so that the first line stays the header.</summary>
    public static string Build(IEnumerable<IReadOnlyList<string>> rows, string note = "")
    {
        var sb = new StringBuilder();
        sb.Append(Line(Headers)).Append("\r\n");
        foreach (var r in rows) sb.Append(Line(r)).Append("\r\n");
        if (note.Length > 0) sb.Append(Quote(note)).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>The bytes of the file: the UTF-8 byte-order mark and the text.</summary>
    public static byte[] ToBytes(IEnumerable<IReadOnlyList<string>> rows, string note = "")
    {
        var body = new UTF8Encoding(false).GetBytes(Build(rows, note));
        return [.. Encoding.UTF8.GetPreamble(), .. body];
    }
}
