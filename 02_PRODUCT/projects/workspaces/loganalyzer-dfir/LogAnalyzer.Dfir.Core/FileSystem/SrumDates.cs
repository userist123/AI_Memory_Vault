using System.Globalization;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.FileSystem;

/// <summary>
/// The dates that a row of the SRUM database can have, for both of its readers (the network tables and <see cref="SrumResourceUse"/>): from the year in which SRUM appeared to one day after the file was
/// collected or read, whichever is later. The clock of the collection is that of the station: one that was ahead is the clock of the rows too, and one that was behind (a dead battery, or set back before
/// the control) says nothing against rows that are newer than it (review R34-1).
/// A date outside comes from a damaged or forged database, or from a clock that was wrong. Such a row is never placed in time and never lost without a word: it is counted here by the kind of its date.
/// </summary>
public sealed class SrumDates
{
    /// <summary>SRUM exists since Windows 8; an earlier date is not a time of its rows.</summary>
    public const int MinYear = 2012;

    private static readonly DateTime From = new(MinYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly DateTime _to;
    private long _none, _early, _late;
    private DateTime _lateFrom = DateTime.MaxValue, _lateTo = DateTime.MinValue;

    /// <param name="collectedUtc">When the file was collected. One that is missing or cannot be true (before SRUM existed, the end of the calendar) counts for nothing.</param>
    /// <param name="analysedUtc">When it is read; null = now, by the clock of this computer.</param>
    public SrumDates(DateTimeOffset collectedUtc = default, DateTimeOffset? analysedUtc = null)
    {
        DateTime read = (analysedUtc ?? DateTimeOffset.UtcNow).UtcDateTime, taken = collectedUtc.UtcDateTime;
        _to = (taken.Year < 9999 && taken > read ? taken : read) + RemoteToolLogText.FutureTolerance;
    }

    /// <summary>The time written in a row, or null when it cannot be one; a row refused is counted.</summary>
    public DateTime? Of(double? ole)
    {
        if (ole is not { } v || !(v > -657435.0 && v < 2958466.0)) { _none++; return null; }   // the range of DateTime.FromOADate; the comparison is false for NaN
        DateTime at;
        try { at = DateTime.SpecifyKind(DateTime.FromOADate(v), DateTimeKind.Utc); }
        catch (ArgumentException) { _none++; return null; }                                    // the last fraction of a millisecond of the range rounds out of it
        if (at < From) { _early++; return null; }
        if (at <= _to) return at;
        _late++;
        if (at < _lateFrom) _lateFrom = at;
        if (at > _lateTo) _lateTo = at;
        return null;
    }

    /// <summary>Whether another time written in such a row can be true. It does not count: the row itself has its own time.</summary>
    public bool CanBe(DateTime utc) => utc >= From && utc <= _to;

    /// <summary>How many rows were refused.</summary>
    public long Refused => _none + _early + _late;

    /// <summary>How many rows were refused for each kind of date: „2 fără o dată din calendar; 5 dinaintea anului 2012, când SRUM nu exista; 12 de după colectare (2064-01-03 – 2064-02-01, UTC)”.</summary>
    public string Kinds
    {
        get
        {
            var said = new List<string>();
            if (_none > 0) said.Add($"{RoText.Number(_none)} fără o dată din calendar");
            if (_early > 0) said.Add($"{RoText.Number(_early)} dinaintea anului {MinYear}, când SRUM nu exista");
            if (_late > 0) said.Add($"{RoText.Number(_late)} de după colectare ({Day(_lateFrom)}{(_lateFrom.Date == _lateTo.Date ? "" : " – " + Day(_lateTo))}, UTC)");
            return string.Join("; ", said);
        }
    }

    /// <summary>
    /// The start of the interval that a row counts. Windows writes a row when the interval ends, about once an hour, so the row of 00:00 is the last hour of the day before (review R28-7).
    /// </summary>
    public static DateTime Began(DateTime writtenUtc) => writtenUtc.Ticks > TimeSpan.TicksPerHour ? writtenUtc.AddHours(-1) : writtenUtc;

    /// <summary>The day (UTC) in which a row is counted: the one in which its interval began.</summary>
    public static DateOnly DayOf(DateTime writtenUtc) => DateOnly.FromDateTime(Began(writtenUtc));

    private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
