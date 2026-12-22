using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// The one clock of a case. Every sentence, title and chain step of an investigation tells a time in the zone recorded in the case, with UTC in brackets.
/// The analysis sets it once (<see cref="Use"/>) and the rules read it, so no rule formats a time with the zone of the computer that happens to run it.
/// </summary>
public static class CaseClock
{
    private static readonly AsyncLocal<TimeZoneInfo?> InUse = new();

    /// <summary>The zone of the case this call works on; this computer's zone when nobody set one.</summary>
    public static TimeZoneInfo Zone => InUse.Value ?? TimeZoneInfo.Local;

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

    /// <summary>The first and the last time; one of them when the other is missing or prints the same; "ora necunoscută" without any.</summary>
    public static string Span(DateTimeOffset? first, DateTimeOffset? last, TimeZoneInfo? zone = null)
    {
        if ((first ?? last) is not { } a) return At(null);
        string from = At(a, zone), to = At(last ?? a, zone);
        return from == to ? from : $"{from} – {to}";
    }

    /// <summary>The same moment as the clock of the case shows it, for a day, a night or a working-hours question.</summary>
    public static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, Zone);

    private static bool IsUtc(TimeZoneInfo zone) => zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime;
}
