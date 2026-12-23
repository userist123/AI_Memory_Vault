using System.Globalization;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Flow;

/// <summary>
/// The date until which the accreditation of the station is valid, written by the officer beside his „Da” to <see cref="CheckId"/>. The program has no document to compare it
/// with, so every sentence says whose statement it is. It is judged against the day of the CONTROL, never of the print: a report made again later says the same number of days.
/// </summary>
public static class AccreditationDate
{
    public const string CheckId = "M01";
    /// <summary>With fewer days left than this the sentence asks for the renewal.</summary>
    public const int RenewWithinDays = 60;

    private const int FirstYear = 2000, LastYear = 2099;
    private static readonly string[] Forms = ["d.M.yyyy", "yyyy-MM-dd"];

    public const string NotADate = "Ce este scris nu este o dată din calendar în forma zz.ll.aaaa (de exemplu 30.06.2027).";
    public static readonly string NotAYear = $"Anul trebuie să fie între {FirstYear} și {LastYear}.";

    /// <summary>
    /// What the officer typed. An empty box is no date (true, null). Only a whole date of the calendar is taken, with the day first or in the form 2027-06-30; anything else is refused
    /// with a sentence, so the date in the report is never another one than the date he wrote.
    /// </summary>
    public static bool TryRead(string? typed, out DateOnly? until, out string problem)
    {
        until = null; problem = "";
        var text = (typed ?? "").Trim();
        if (text.Length == 0) return true;
        if (text.Length > 10 || !DateOnly.TryParseExact(text, Forms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) { problem = NotADate; return false; }
        if (date.Year is < FirstYear or > LastYear) { problem = NotAYear; return false; }
        until = date;
        return true;
    }

    /// <summary>The day of a control, as its report prints it.</summary>
    public static DateOnly DayOf(DateTimeOffset controlUtc) => DateOnly.FromDateTime(CaseClock.Local(controlUtc).DateTime);

    /// <summary>„Da”, with a date that had passed on the day of the control. The last day is still a valid one. Without the day of the control nothing is judged.</summary>
    public static bool Expired(ManualCheckResult? result, DateOnly? controlDay) => Declared(result) is { } until && until < controlDay;

    /// <summary>The date of the accreditation in these answers when it had passed on the day of the control; null = no date, or a valid one.</summary>
    public static DateOnly? ExpiredIn(IEnumerable<ManualCheckResult>? results, DateOnly? controlDay) =>
        results?.FirstOrDefault(r => r.Id == CheckId) is { } r && Expired(r, controlDay) ? r.ValidUntil : null;

    /// <summary>The date counts only beside the „Da” it was written for: „NU” says that the station is in no accreditation document.</summary>
    public static DateOnly? Declared(ManualCheckResult? result) => result is { Id: CheckId, Answer: ManualAnswer.Yes } ? result.ValidUntil : null;

    /// <summary>What a person reads about the date, without the full stop.</summary>
    public static string Sentence(DateOnly until, DateOnly controlDay)
    {
        int left = until.DayNumber - controlDay.DayNumber;
        if (left < 0) return $"Acreditarea declarată a expirat la {Text(until)}";
        var rest = left switch { 0 => "ziua controlului este ultima", 1 => "mai este o zi", _ => $"mai sunt {RoText.Count(left, "zi", "zile")}" };
        return $"Acreditarea este valabilă până la {Text(until)} ({rest}), după declarația ofițerului" + (left < RenewWithinDays ? "; pregătiți reînnoirea" : "");
    }

    /// <summary>The renewal is due: valid on the day of the control, with fewer than <see cref="RenewWithinDays"/> days left.</summary>
    public static bool RenewalDue(ManualCheckResult? result, DateOnly controlDay) =>
        Declared(result) is { } until && until.DayNumber - controlDay.DayNumber is >= 0 and < RenewWithinDays;

    /// <summary>How a deviation of the controller is told: „răspuns NU”, or the „Da” whose accreditation had expired.</summary>
    public static string DeviationWords(string checkId, DateOnly? expired) =>
        checkId == CheckId && expired is { } day ? $"răspuns Da, dar acreditarea declarată a expirat la {Text(day)}" : "răspuns NU";

    public static string Text(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
}
