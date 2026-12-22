using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// The one clock of a case. Every sentence, title and chain step of an investigation tells a time in the zone recorded in the case, with UTC in brackets.
/// The analysis sets it once (<see cref="Use"/>) and the rules read it, so no rule formats a time with the zone of the computer that happens to run it.
/// </summary>
public static class CaseClock
{
    private static readonly AsyncLocal<TimeZoneInfo?> InUse = new();

    private static volatile TimeZoneInfo? _shown;

    /// <summary>The zone of the case this call works on, else of the case open on the screen (<see cref="ShowCase"/>), else this computer's zone.</summary>
    public static TimeZoneInfo Zone => InUse.Value ?? _shown ?? TimeZoneInfo.Local;

    /// <summary>
    /// Called by the screen that opens a case (and with null when it closes it), so every page tells times in the zone of that case, not of this computer.
    /// A case with no zone recorded, or an unknown one, leaves this computer's zone.
    /// </summary>
    public static void ShowCase(CaseInfo? info) => _shown = info is not null && Of(info) is (var zone, true) ? zone : null;

    /// <summary>The zone recorded in the case. When the case records none, or one this computer does not know, it is this computer's zone and <c>Known</c> is false, so the reader can be told.</summary>
    public static (TimeZoneInfo Zone, bool Known) Of(CaseInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.Timezone))
            try { return (TimeZoneInfo.FindSystemTimeZoneById(info.Timezone.Trim()), true); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        return (TimeZoneInfo.Local, false);
    }

    /// <summary>Makes <paramref name="zone"/> the clock of this call and of the tasks it starts, until the result is disposed.</summary>
    public static IDisposable Use(TimeZoneInfo zone)
    {
        var before = InUse.Value;
        InUse.Value = zone;
        return new Restore(before);
    }

    private sealed class Restore(TimeZoneInfo? before) : IDisposable
    {
        public void Dispose() => InUse.Value = before;
    }

    /// <summary>"2026-10-11 14:05 (UTC 11:05)"; "2026-10-11 11:05 UTC" when the zone itself is UTC (the time is not said twice); "ora necunoscută" without a time.</summary>
    public static string At(DateTimeOffset? t, TimeZoneInfo? zone = null)
    {
        if (t is not { } time) return "ora necunoscută";
        var z = zone ?? Zone;
        return IsUtc(z) ? $"{time.ToUniversalTime():yyyy-MM-dd HH:mm} UTC" : RoText.LocalWithUtc(time, z);
    }

    /// <summary><see cref="At"/> with the seconds, for a sentence that compares two times of one file.</summary>
    public static string AtSeconds(DateTimeOffset t, TimeZoneInfo? zone = null)
    {
        var z = zone ?? Zone;
        var utc = t.ToUniversalTime();
        if (IsUtc(z)) return $"{utc:yyyy-MM-dd HH:mm:ss} UTC";
        var local = TimeZoneInfo.ConvertTime(t, z);
        return $"{local:yyyy-MM-dd HH:mm:ss} (UTC {(local.Date == utc.Date ? "" : utc.ToString("yyyy-MM-dd "))}{utc:HH:mm:ss})";
    }

    /// <summary>The first and the last time; one of them when the other is missing or prints the same; "ora necunoscută" without any.</summary>
    public static string Span(DateTimeOffset? first, DateTimeOffset? last, TimeZoneInfo? zone = null)
    {
        if ((first ?? last) is not { } a) return At(null);
        string from = At(a, zone), to = At(last ?? a, zone);
        return from == to ? from : $"{from} – {to}";
    }

    /// <summary>"între X și Y" inside a sentence; "la X" when both ends print the same, so a time is never said twice.</summary>
    public static string Between(DateTimeOffset? first, DateTimeOffset? last, TimeZoneInfo? zone = null)
    {
        if (first is not { } a) return last is { } only ? $"între o oră necunoscută și {At(only, zone)}" : "la o oră necunoscută";
        if (last is not { } b) return $"între {At(a, zone)} și o oră necunoscută";
        string from = At(a, zone), to = At(b, zone);
        return from == to ? $"la {from}" : $"între {from} și {to}";
    }

    /// <summary>The same moment as the clock of the case shows it, for a day, a night or a working-hours question.</summary>
    public static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Zone);

    /// <summary>A time a source wrote as text (ISO 8601, UTC), told on the clock of the case; text that is no time is kept as written.</summary>
    public static string AtText(string written) =>
        DateTimeOffset.TryParse(written, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) && written.Contains('-') && written.Contains(':')
            ? At(t) : written;

    private static bool IsUtc(TimeZoneInfo zone) => zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime;
}
