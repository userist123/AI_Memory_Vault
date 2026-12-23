using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LogAnalyzer.Core.Models
{
    /// <summary>
    /// The events behind one alert, collected one at a time: at most <see cref="Cap"/> references are held, however many match; the earliest and the
    /// latest dated one are always among them and <see cref="Count"/> is the real total.
    /// </summary>
    public sealed class EventMatches
    {
        public const int Cap = 200;

        private readonly List<(long Place, ParsedEvent Event)> _first = new();
        private (long Place, ParsedEvent Event)? _earliest, _latest;

        public int Count { get; private set; }

        public ParsedEvent? Earliest => _earliest?.Event ?? _first.FirstOrDefault().Event;

        public void Add(ParsedEvent ev) => Add(ev, Count);

        /// <param name="place">Where the event stands in the list it comes from, when the events are not added in that order: the first ones of the list are held, as when they are.</param>
        public void Add(ParsedEvent ev, long place)
        {
            Count++;
            int at = _first.Count;
            while (at > 0 && _first[at - 1].Place > place) at--;
            if (at < Cap)
            {
                _first.Insert(at, (place, ev));
                if (_first.Count > Cap) _first.RemoveAt(Cap);
            }
            if (ev.TimeCreated == default) return;
            var t = EventTimeText.ToUtc(ev.TimeCreated);
            if (_earliest is not { } e || EventTimeText.ToUtc(e.Event.TimeCreated) is var first && (t < first || t == first && place < e.Place)) _earliest = (place, ev);
            if (_latest is not { } l || EventTimeText.ToUtc(l.Event.TimeCreated) is var last && (t > last || t == last && place < l.Place)) _latest = (place, ev);
        }

        /// <summary>The held events by time, those without a time last.</summary>
        public List<ParsedEvent> ToList()
        {
            var ends = new[] { _earliest?.Event, _latest?.Event }.OfType<ParsedEvent>().Distinct().ToList();
            var held = ends.Concat(_first.Select(h => h.Event).Where(e => !ends.Contains(e)).Take(Cap - ends.Count));
            return held.OrderBy(e => e.TimeCreated == default).ThenBy(e => EventTimeText.ToUtc(e.TimeCreated)).ToList();
        }

        /// <summary>Puts the events and the real total on the alert; the text says when only a part is attached.</summary>
        public void AttachTo(DetectedIssue issue)
        {
            issue.RelatedEvents = ToList();
            issue.MatchCount = Count;
            if (Count > Cap)
                issue.Explanation += string.Create(CultureInfo.GetCultureInfo("ro-RO"),
                    $" Evenimente atașate: {Cap} din {Count:N0} potrivite (primul și ultimul în timp sunt incluse).");
        }

        public static void Attach(DetectedIssue issue, ParsedEvent ev)
        {
            var one = new EventMatches();
            one.Add(ev);
            one.AttachTo(issue);
        }
    }
}
