using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Interfaces
{
    /// <summary>What the stored events can be put in order by.</summary>
    public enum EventColumn { Time, EventId, Level, Provider, Station }

    /// <summary>The order of ALL the stored events, not of a page. Rows with the same value keep the order of time, the newest first; rows without a value come last in both directions.</summary>
    /// <param name="Descending">From the highest down: the newest first, the most serious level first, names from Z to A.</param>
    public sealed record EventOrder(EventColumn Column, bool Descending)
    {
        /// <summary>The order the pages had from the beginning.</summary>
        public static readonly EventOrder NewestFirst = new(EventColumn.Time, true);

        /// <summary>How serious a level is, whatever name an older version stored for it; 0 = a level of another kind.</summary>
        public static int SeverityOf(string? level) => EventLevels.Canonical(level) switch
        {
            EventLevels.Critical => 5,
            EventLevels.Error or "High" => 4,
            EventLevels.Warning => 3,
            EventLevels.Information => 2,
            EventLevels.Verbose => 1,
            _ => 0,
        };

        /// <summary>The levels by how serious they are, the least serious first; those of another kind before them, by name.</summary>
        public static readonly IComparer<string> Severity = Comparer<string>.Create((a, b) =>
            SeverityOf(a) is var x && SeverityOf(b) is var y && x != y ? x.CompareTo(y) : x > 0 ? 0 : System.StringComparer.OrdinalIgnoreCase.Compare(a, b));

        /// <summary>A list that is wholly in memory in this order, by the same rules as the stored events.</summary>
        public List<ParsedEvent> Sort(IEnumerable<ParsedEvent> events)
        {
            var newest = events.OrderByDescending(e => e.TimeCreated.Ticks == 0 ? default : e.TimeCreated.ToUniversalTime()).ToList();
            if (Column == EventColumn.Time) { if (!Descending) newest.Reverse(); return newest; }
            if (Column == EventColumn.EventId) return [.. Descending ? newest.OrderByDescending(e => e.EventId) : newest.OrderBy(e => e.EventId)];
            string? Of(ParsedEvent e) => (Column switch { EventColumn.Level => e.Level, EventColumn.Provider => e.ProviderName, _ => e.MachineName }) is { } v && !string.IsNullOrWhiteSpace(v) ? v : null;
            var order = Column == EventColumn.Level ? Severity : System.StringComparer.OrdinalIgnoreCase;
            var known = newest.Where(e => Of(e) is not null);
            return [.. Descending ? known.OrderByDescending(e => Of(e)!, order) : known.OrderBy(e => Of(e)!, order), .. newest.Where(e => Of(e) is null)];
        }
    }

    /// <summary>A working database that puts all its events in the order of a column, away from the window's thread.</summary>
    public interface ISortedEvents
    {
        /// <summary>A page of the events that pass the same filter as <see cref="IDatabaseService.GetEvents(int, int, string, string, List{int}, CancellationToken)"/>, in this order.</summary>
        IReadOnlyList<ParsedEvent> GetEvents(EventOrder order, int limit, int offset, string? search, List<int>? targetEventIds, CancellationToken stop);
    }
}
