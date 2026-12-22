using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// The one clock and the one date form of the control report: station time (the zone of <see cref="CaseClock"/>), "dd.MM.yyyy HH:mm". The report says once, at
/// its beginning, which zone that is; no sentence of the body carries a second zone or an ISO date.
/// </summary>
public static class ReportClock
{
    private static readonly CultureInfo Iv = CultureInfo.InvariantCulture;

    public static string Stamp(DateTimeOffset t) => CaseClock.Local(t).ToString("dd.MM.yyyy HH:mm", Iv);
    public static string Stamp(DateTimeOffset? t, string none = "necunoscută") => t is { } v ? Stamp(v) : none;
    /// <summary>For one record of a log: two records of the same minute stay distinguishable.</summary>
    public static string Seconds(DateTimeOffset t) => CaseClock.Local(t).ToString("dd.MM.yyyy HH:mm:ss", Iv);
    public static string Day(DateTimeOffset t) => CaseClock.Local(t).ToString("dd.MM.yyyy", Iv);
    public static string Day(DateTimeOffset? t) => t is { } v ? Day(v) : "necunoscută";
    public static string Day(DateOnly d) => d.ToString("dd.MM.yyyy", Iv);
    /// <summary>A wall-clock value the station gave as such (registry, NetworkList): printed as it is, never shifted.</summary>
    public static string Wall(DateTime? local) => local?.ToString("dd.MM.yyyy HH:mm", Iv) ?? "necunoscută";
    public static string WallDay(DateTime? local) => local?.ToString("dd.MM.yyyy", Iv) ?? "necunoscută";

    /// <summary>"UTC+2" for the zone at that moment.</summary>
    public static string Offset(DateTimeOffset at)
    {
        var o = CaseClock.Zone.GetUtcOffset(at);
        return o == TimeSpan.Zero ? "UTC" : $"UTC{(o < TimeSpan.Zero ? "-" : "+")}{Math.Abs(o.Hours)}{(o.Minutes == 0 ? "" : $":{Math.Abs(o.Minutes):00}")}";
    }

    /// <summary>Which zone the times are in. A zone with summer time is named with both offsets: each time is told with the one in force on its date.</summary>
    public static string ZoneSentence(DateTimeOffset at)
    {
        var sentence = $"Orele sunt cele ale stației ({Offset(at)} la data controlului).";
        var january = new DateTimeOffset(at.Year, 1, 15, 12, 0, 0, TimeSpan.Zero);
        var july = new DateTimeOffset(at.Year, 7, 15, 12, 0, 0, TimeSpan.Zero);
        var (a, b) = (CaseClock.Zone.GetUtcOffset(january), CaseClock.Zone.GetUtcOffset(july));
        return a == b ? sentence
            : $"{sentence} Fiecare oră este cea în vigoare la data evenimentului: {Offset(a > b ? january : july)} vara, {Offset(a > b ? july : january)} iarna.";
    }

    private static readonly Regex Iso = new(@"(?<![\w\\/.\-])(\d{4}-\d{2}-\d{2})(?:[ T](\d{2}:\d{2}(?::\d{2})?))?(\s?UTC\b|Z\b)?(?![\w\\/\-])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// For a sentence written by another part of the application (install date basis, device monitor lines, anchor texts): its ISO dates become the report's
    /// form, and a time marked UTC becomes station time. Never used on evidence taken from the station (commands, scripts, paths).
    /// </summary>
    public static string Localize(string text) => Iso.Replace(text ?? "", m =>
    {
        var date = m.Groups[1].Value; var time = m.Groups[2].Value;
        if (time.Length > 0 && m.Groups[3].Success &&
            DateTimeOffset.TryParse($"{date}T{time}Z", Iv, DateTimeStyles.AssumeUniversal, out var t))
            return time.Length > 5 ? Seconds(t) : Stamp(t);
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", Iv, DateTimeStyles.None, out var d)) return m.Value;
        return Day(d) + (time.Length > 0 ? " " + time : "") + m.Groups[3].Value;
    });
}
