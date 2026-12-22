using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>Rules that count: a hundred files in ten minutes say something that a hundred files in a month do not.</summary>
    internal static class EventSeries
    {
        /// <summary>
        /// The stretch of at most <paramref name="window"/> that holds the most different names, whatever their letter case. An event without a time cannot be placed in it and is
        /// not counted.
        /// </summary>
        public static (int Names, DateTime From, DateTime To) Busiest(IEnumerable<(DateTime Time, string Name)> uses, TimeSpan window)
        {
            var list = uses.Where(u => u.Time.Ticks != 0).Select(u => (At: EventTimeText.ToUtc(u.Time), u.Name)).OrderBy(u => u.At).ToList();
            var inside = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            (int Names, DateTime From, DateTime To) most = default;
            int first = 0;
            foreach (var (at, name) in list)
            {
                inside[name] = inside.GetValueOrDefault(name) + 1;
                for (; at - list[first].At > window; first++)
                    if (--inside[list[first].Name] == 0) inside.Remove(list[first].Name);
                if (inside.Count > most.Names) most = (inside.Count, list[first].At, at);
            }
            return most;
        }

        /// <summary>„la …” for one moment, „între … și …” for several; events without a time do not move the limits.</summary>
        public static string Period(IEnumerable<DateTime> times)
        {
            var known = times.Where(t => t.Ticks != 0).Select(EventTimeText.ToUtc).ToList();
            if (known.Count == 0) return "fără oră în evenimente";
            string from = EventTimeText.Utc(known.Min()), to = EventTimeText.Utc(known.Max());
            return from == to ? $"la {from}" : $"între {from} și {to}";
        }
    }
}
