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

        private readonly List<ParsedEvent> _first = new();
        private ParsedEvent? _earliest, _latest;

        public int Count { get; private set; }

        public ParsedEvent? Earliest => _earliest ?? _first.FirstOrDefault();

        public void Add(ParsedEvent ev)
        {
            Count++;
            if (_first.Count < Cap) _first.Add(ev);
            if (ev.TimeCreated == default) return;
            var t = EventTimeText.ToUtc(ev.TimeCreated);
            if (_earliest is null || t < EventTimeText.ToUtc(_earliest.TimeCreated)) _earliest = ev;
            if (_latest is null || t > EventTimeText.ToUtc(_latest.TimeCreated)) _latest = ev;
        }

        /// <summary>The held events by time, those without a time last.</summary>
        public List<ParsedEvent> ToList()
        {
            var ends = new[] { _earliest, _latest }.OfType<ParsedEvent>().Distinct().ToList();
            var held = ends.Concat(_first.Where(e => !ends.Contains(e)).Take(Cap - ends.Count));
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
