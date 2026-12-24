using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Coverage;

/// <summary>One source's events per day over the shown period, and the empty days inside the period the source was writing.</summary>
public sealed class CoverageTimelineRow
{
    public string Source { get; init; } = "";
    public int[] PerDay { get; init; } = [];
    public int Total => PerDay.Sum();
    /// <summary>Events of the source with an hour, on days that are not on the map: it has them, they are only not counted in <see cref="Total"/> (T14-5).</summary>
    public int OffMap { get; init; }
    public DateTimeOffset? FirstUtc { get; init; }
    public DateTimeOffset? LastUtc { get; init; }
    /// <summary>Runs of empty days strictly between the first and the last day with events (start day index, length).</summary>
    public List<(int Start, int Days)> Gaps { get; } = [];
}

/// <summary>
/// Master plan 6.4, coverage in time: for each source of the timeline, how many events fall on each day of the period, and where a log that
/// writes every day (<see cref="WritesDaily"/>) has silent days between days it wrote. A source that writes only when something happens (USB,
/// files, programs) has no gaps: a day without a stick is not a missing record. A silent day is a CANDIDATE gap, never proof of deletion: the station may have been off, the
/// channel quiet, or the log rolled over (the first day of a source is often where retention cut it). Events without a UTC time are counted apart.
/// </summary>
public sealed class CoverageTimeline
{
    public const int MaxDays = 400;

    public DateOnly FirstDay { get; init; }
    public int Days { get; init; }
    public List<CoverageTimelineRow> Rows { get; } = [];
    public int WithoutTime { get; init; }
    public bool Truncated { get; init; }
    public int OffMap => Rows.Sum(r => r.OffMap);

    /// <summary>The number at a source. „0” would say that the source has nothing, so what is off the map is said beside it.</summary>
    public string TotalText(CoverageTimelineRow r) => r.OffMap == 0 ? RoText.Number(r.Total)
        : $"{RoText.Number(r.Total)} în {(Truncated ? "zilele arătate" : "perioadă")}, {RoText.Number(r.OffMap)} în afara {(Truncated ? "lor" : "ei")}";

    /// <summary>Where every event of the timeline is: on the map, on other days, without an hour, at a source that is not listed. The numbers add up to <paramref name="all"/> (T14-5).</summary>
    public string EventsLine(int all, int listedSources)
    {
        int unlisted = Rows.Skip(listedSources).Sum(r => r.Total), shown = Rows.Sum(r => r.Total) - unlisted;
        string Events(int n) => RoText.Count(n, "eveniment", "evenimente");
        return $"pe hartă: {Events(shown)} din {RoText.Number(all)}" +
            (unlisted > 0 ? $"; {Events(unlisted)} {(unlisted == 1 ? "este" : "sunt")} la sursele care nu încap pe hartă" : "") +
            (OffMap > 0 ? $"; {Events(OffMap)} {(OffMap == 1 ? "este" : "sunt")} în afara {(Truncated ? "zilelor arătate" : "perioadei cazului")}" : "") +
            (WithoutTime > 0 ? $"; {Events(WithoutTime)} fără oră UTC {(WithoutTime == 1 ? "nu apare" : "nu apar")} pe hartă" : "");
    }

    public DateOnly Day(int i) => FirstDay.AddDays(i);

    /// <summary>The legend of the map, for the page: what a filled cell, an empty cell and a listed gap mean.</summary>
    public const string Legend = "Celulă închisă la culoare, cu punct (•): în ziua aceea sursa are înregistrări în cronologie (cu cât e mai închisă, cu atât mai multe; numărul lor apare când țineți mausul pe celulă). " +
        "Celulă albă: nicio înregistrare în ziua aceea. Celulă cu semnul „?”: zi dintr-o lacună posibilă. Lacunele posibile se caută numai în jurnalele Windows care scriu de obicei zilnic " +
        "(Securitate, Sistem, Aplicație, Sysmon); celelalte surse scriu doar când se întâmplă ceva, iar o zi goală la ele nu înseamnă că lipsește ceva.";

    private static bool WritesDaily(string source) =>
        source.Equals("EventLog:Security", StringComparison.OrdinalIgnoreCase) || source.Equals("EventLog:System", StringComparison.OrdinalIgnoreCase) ||
        source.Equals("EventLog:Application", StringComparison.OrdinalIgnoreCase) || source.Equals("EventLog:Microsoft-Windows-Sysmon/Operational", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gaps shorter than <paramref name="minGapDays"/> days are not listed (a quiet weekend is normal).</summary>
    public static CoverageTimeline Build(IReadOnlyList<TimelineEvent> timeline, DateTimeOffset? fromUtc = null, DateTimeOffset? toUtc = null, int minGapDays = 2)
    {
        var timed = timeline.Where(e => e.Time.Utc is not null).ToList();
        if (timed.Count == 0) return new CoverageTimeline { FirstDay = DateOnly.FromDateTime(DateTime.UtcNow), Days = 0, WithoutTime = timeline.Count };
        var lo = fromUtc ?? timed.Min(e => e.Time.Utc!.Value);
        var hi = toUtc ?? timed.Max(e => e.Time.Utc!.Value);
        if (hi < lo) (lo, hi) = (hi, lo);
        var first = DateOnly.FromDateTime(lo.UtcDateTime);
        int days = DateOnly.FromDateTime(hi.UtcDateTime).DayNumber - first.DayNumber + 1;
        bool truncated = days > MaxDays;
        if (truncated) { first = DateOnly.FromDateTime(hi.UtcDateTime).AddDays(-(MaxDays - 1)); days = MaxDays; }   // the most recent part is kept
        var c = new CoverageTimeline { FirstDay = first, Days = days, WithoutTime = timeline.Count - timed.Count, Truncated = truncated };
        foreach (var g in timed.GroupBy(e => e.Source, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()))
        {
            var per = new int[days];
            foreach (var e in g)
            {
                int i = DateOnly.FromDateTime(e.Time.Utc!.Value.UtcDateTime).DayNumber - first.DayNumber;
                if (i >= 0 && i < days) per[i]++;
            }
            var row = new CoverageTimelineRow { Source = g.Key, PerDay = per, OffMap = g.Count() - per.Sum(), FirstUtc = g.Min(e => e.Time.Utc), LastUtc = g.Max(e => e.Time.Utc) };
            int firstActive = Array.FindIndex(per, x => x > 0), lastActive = Array.FindLastIndex(per, x => x > 0);
            for (int i = firstActive + 1; WritesDaily(g.Key) && firstActive >= 0 && i < lastActive; i++)
            {
                if (per[i] > 0) continue;
                int j = i;
                while (j < lastActive && per[j] == 0) j++;
                if (j - i >= minGapDays) row.Gaps.Add((i, j - i));
                i = j;
            }
            c.Rows.Add(row);
        }
        return c;
    }

    /// <summary>What stands above the listed gaps. „niciuna” is said only when a log that writes every day was there to be searched; „” when the map is empty.</summary>
    public string GapTitle => Rows.Count == 0 ? "" : Rows.Any(r => r.Gaps.Count > 0) ? "Lacune posibile:"
        : Rows.Any(r => WritesDaily(r.Source)) ? "Lacune posibile: niciuna."
        : "Lacune posibile: nu s-au putut căuta. Cronologia nu are niciunul dintre jurnalele care scriu zilnic (Securitate, Sistem, Aplicație, Sysmon).";

    /// <summary>The candidate gaps in words, with the reasons that are not tampering.</summary>
    public IEnumerable<string> GapLines() =>
        Rows.SelectMany(r => r.Gaps.Select(g =>
            $"{TimelineSourceNames.Title(r.Source)}: nicio înregistrare între {Day(g.Start):yyyy-MM-dd} și {Day(g.Start + g.Days - 1):yyyy-MM-dd} ({g.Days} zile), deși jurnalul scrie de obicei zilnic și are înregistrări înainte și după — " +
            "lacună posibilă: stația oprită, jurnal golit sau suprascris; se confirmă cu alte surse."));
}
