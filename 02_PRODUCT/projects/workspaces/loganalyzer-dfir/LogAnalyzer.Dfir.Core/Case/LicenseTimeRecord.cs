using System.Globalization;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// What the sealed auth audit says about licences and time. The expiry of a licence is measured against the highest time the station has EVER recorded (no
/// "suspect" skipping, no reset at "clock.ack": the clock baseline of <see cref="ClockMemory"/> deliberately forgets a later time after a correction, which would
/// let a clock set back before the expiry date give full rights again).
/// <para>
/// One start with a clock wrongly set in the future would then refuse every licence for ever, a new one too. So a licence this station has never met gets its OWN
/// time (<see cref="OwnTimeEvent"/>): its expiry is measured from its signed issue date on, without the times recorded before it was met. It is given once, at the
/// first activation, to that licence only. Every other licence stays measured against all the records, so a new licence never reopens the period of an old one,
/// and each licence gives at most its own signed period.
/// </para>
/// Accepted residual: an administrator can delete the audit file, and the recorded times go with it. The accounts and cards stay, in their own files; the audit no
/// longer vouches for them, so card sign-in is refused until the primary administrator accepts the state. A licence that was issued but never used can still be used
/// after its calendar end on a station kept on a false clock, once and at most for its own length (the reports of such a station carry the clock warning).
/// </summary>
public sealed class LicenseTimeRecord
{
    public const string SeenEvent = "licence.seen";
    public const string OwnTimeEvent = "licence.own_time";

    private readonly List<DateTime> _clock = [];                                          // the recorded times, in chain order
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int After, DateTime FromUtc)> _ownTime = new(StringComparer.Ordinal);

    public static LicenseTimeRecord Read(string auditPath)
    {
        var record = new LicenseTimeRecord();
        foreach (var e in ClockMemory.ReadEntries(auditPath))
            if (e.Event is ClockMemory.Event or ClockMemory.AckEvent) { if (e.WhenUtc is { } when) record._clock.Add(when.UtcDateTime); }
            else record.Add(e.Event, e.Detail);
        return record;
    }

    /// <summary>The detail of the entry that remembers a licence (id only, never the licence text or its holder).</summary>
    public static string SeenDetail(string licenseId) => $"licence_id={licenseId}";

    /// <summary>The detail of the entry that gives a licence its own time: the signed issue date, and the recorded time that does not count for it.</summary>
    public static string OwnTimeDetail(string licenseId, DateTime issuedUtcDate, DateTime previousUtc) =>
        $"licence_id={licenseId}; issued={Day(issuedUtcDate)}; previous={previousUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Adds one licence entry of the audit, read or just written (the same rules, so the state in memory is what the next start reads); any other entry is
    /// ignored. A licence already met never gets an own time, whatever a later entry says; an own time without a readable issue date only counts as "met".
    /// </summary>
    public void Add(string ev, string detail)
    {
        if (ev is not (SeenEvent or OwnTimeEvent) || Value(detail, "licence_id") is not { Length: > 0 } id) return;
        if (_seen.Add(id) && ev == OwnTimeEvent
            && DateTime.TryParseExact(Value(detail, "issued"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var from))
            _ownTime[id] = (_clock.Count, from);
    }

    public bool HasSeen(string licenseId) => _seen.Contains(licenseId);

    /// <summary>The recorded time the expiry of this licence is measured against (UTC); <see cref="DateTime.MinValue"/> when nothing was recorded.</summary>
    public DateTime FloorFor(string licenseId)
    {
        var (after, floor) = _ownTime.TryGetValue(licenseId, out var own) ? own : (0, DateTime.MinValue);
        for (var i = after; i < _clock.Count; i++) if (_clock[i] > floor) floor = _clock[i];
        return floor;
    }

    /// <summary>An id that can be written in an audit detail and read back unchanged.</summary>
    public static bool IsRecordableId(string? licenseId) =>
        licenseId is { Length: > 0 and <= 64 } && licenseId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Value(string detail, string key) =>
        detail.Split("; ").Select(p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == key)?[1];
}
