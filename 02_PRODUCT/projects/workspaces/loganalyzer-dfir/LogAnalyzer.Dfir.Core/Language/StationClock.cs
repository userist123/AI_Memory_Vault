using System.Globalization;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// The clock of the texts that are not part of a case (a case has <see cref="CaseClock"/>): never the clock of the computer.
/// A table or a card of a page follows „Ora din tabele” (<see cref="Shown"/>); what the application did is told in Romania's time (<see cref="Romanian"/>).
/// </summary>
public static class StationClock
{
    public static TimeZoneInfo Romania { get; } = Find("GTB Standard Time", "Europe/Bucharest");

    /// <summary>Set by the table clock of the application: the moment on the chosen clock, with the name of that clock.</summary>
    public static Func<DateTimeOffset, string, string>? Chosen { get; set; }

    /// <summary>„2026-12-23 10:00 (România)” or „2026-12-23 08:00 (UTC)”: it says its clock, so a text built before a change of the setting stays true.</summary>
    public static string Shown(DateTimeOffset moment, string format = "yyyy-MM-dd HH:mm") => Chosen?.Invoke(moment, format) ?? $"{Romanian(moment, format)} (România)";

    /// <summary>The moment on Romania's clock. The hour that the change to winter time makes twice carries its offset. The caller says the zone.</summary>
    public static string Romanian(DateTimeOffset moment, string format)
    {
        var there = TimeZoneInfo.ConvertTime(moment, Romania);
        var text = there.DateTime.ToString(format, CultureInfo.InvariantCulture);
        return Romania.IsAmbiguousTime(there.DateTime) ? $"{text} (+{there.Offset:hh\\:mm})" : text;
    }

    /// <summary>The day of a moment in Romania's calendar, the one the registers and the orders are written in. 01.11, 00:00 in Romania is still 31.10 in UTC.</summary>
    public static DateOnly Day(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Romania).DateTime);

    /// <summary>The Romanian zone of this computer; where Windows has none, the same rule written here.</summary>
    public static TimeZoneInfo Find(params string[] ids)
    {
        foreach (var id in ids)
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
        // the rule of the European Union: summer time from the last Sunday of March, 03:00, to the last Sunday of October, 04:00
        var change = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 4, 0, 0), 10, 5, DayOfWeek.Sunday));
        return TimeZoneInfo.CreateCustomTimeZone("Romania", TimeSpan.FromHours(2), "ora României", "ora României", "ora de vară a României", [change]);
    }
}
