using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The alerts of a whole session. Events of the same kind on the same station (the same title, severity and technique) make one alert: it tells the first of them, counts
    /// them all and says what sets them apart. What another rule recognises is named on the alert that already holds the event, so that no hit is lost or told twice.
    /// A long session is given in parts: of a part that is over only what the alerts show stays here (<see cref="ForgetEvents"/>).
    /// </summary>
    public sealed class AlertGroups
    {
        private const int ItemsShown = 10;

        private sealed class Group(EventJudgement told, ParsedEvent first, long firstPlace, long place)
        {
            public EventJudgement Told = told;
            public ParsedEvent First = first;
            public long FirstPlace = firstPlace, Place = place;
            public int Judged;
            public readonly EventMatches Events = new();
            /// <summary>The first <see cref="ItemsShown"/> different ones; the others are only counted.</summary>
            public readonly List<(long Place, string Text)> Items = [];
            public readonly HashSet<UInt128> Seen = [];
            public readonly Dictionary<string, int> AlsoSeenBy = [];

            public void AddItem(string item, long place)
            {
                // 16 bytes for each different text and not the text: a log can hold a million different commands
                Seen.Add(BinaryPrimitives.ReadUInt128LittleEndian(SHA256.HashData(MemoryMarshal.AsBytes(item.ToUpperInvariant().AsSpan()))));
                int known = Items.FindIndex(i => i.Text.Equals(item, StringComparison.OrdinalIgnoreCase));
                if (known >= 0 && Items[known].Place <= place) return;
                if (known >= 0) Items.RemoveAt(known);
                int at = Items.FindLastIndex(i => i.Place <= place) + 1;
                if (at < ItemsShown) Items.Insert(at, (place, item));
                if (Items.Count > ItemsShown) Items.RemoveAt(ItemsShown);
            }
        }

        private readonly Dictionary<(string, string, string, string), Group> _groups = [];
        private readonly Dictionary<ParsedEvent, Group> _of = new(ReferenceEqualityComparer.Instance);
        private long _next = long.MaxValue / 2;

        /// <summary>After everything that was added so far and everything that has a place of its own.</summary>
        public void Add(EventJudgement judgement, IReadOnlyList<ParsedEvent> events)
        {
            Add(judgement, events, _next);
            _next += events.Count;
        }

        /// <param name="place">Where the first of the events stands in the whole session; the others follow it. Whatever the order in which they are added, the alerts are those of the session in one piece.</param>
        public void Add(EventJudgement judgement, IReadOnlyList<ParsedEvent> events, long place)
        {
            int at = 0;
            for (int i = 1; i < events.Count; i++) if (Earlier(events[i], events[at])) at = i;
            var first = events[at];
            var key = (judgement.Title, judgement.Severity, judgement.Technique, (first.MachineName ?? "").ToUpperInvariant());
            if (!_groups.TryGetValue(key, out var group)) _groups[key] = group = new Group(judgement, first, place + at, place);
            if (Earlier(first, group.First) || place + at < group.FirstPlace && !Earlier(group.First, first)) (group.Told, group.First, group.FirstPlace) = (judgement, first, place + at);
            group.Place = Math.Min(group.Place, place);
            group.Judged++;
            if (judgement.Item.Length > 0) group.AddItem(judgement.Item, place);
            foreach (var e in events)
            {
                group.Events.Add(e, place++);
                _of.TryAdd(e, group);
            }
        }

        /// <summary>A part of the session is over: no rule will be named on its events any more.</summary>
        public void ForgetEvents() => _of.Clear();

        // an event without a time is told only when nothing else is
        private static bool Earlier(ParsedEvent a, ParsedEvent b) => a.TimeCreated.Ticks != 0 && (b.TimeCreated.Ticks == 0 || EventTimeText.ToUtc(a.TimeCreated) < EventTimeText.ToUtc(b.TimeCreated));

        /// <summary>Names a rule („regula Sigma „…””) on the alerts that hold its events; gives back the events no alert holds.</summary>
        public IReadOnlyList<ParsedEvent> Recognised(string rule, IEnumerable<ParsedEvent> events)
        {
            var alone = new List<ParsedEvent>();
            foreach (var g in events.ToLookup(e => _of.GetValueOrDefault(e)))
                if (g.Key is null) alone.AddRange(g);
                else g.Key.AlsoSeenBy[rule] = g.Key.AlsoSeenBy.GetValueOrDefault(rule) + g.Count();
            return alone;
        }

        /// <summary>The most serious first.</summary>
        /// <param name="rules">The names given to <see cref="Recognised"/>, in the order in which an alert tells them; none = as they came.</param>
        public IEnumerable<DetectedIssue> Issues(IReadOnlyList<string>? rules = null)
        {
            var told = (rules ?? []).Distinct().Select((rule, i) => (rule, i)).ToDictionary(r => r.rule, r => r.i);
            return _groups.Values.OrderByDescending(g => g.Told.Rank).ThenBy(g => g.Place).Select(g => Issue(g, [.. g.AlsoSeenBy.OrderBy(r => told.GetValueOrDefault(r.Key))]));
        }

        private static DetectedIssue Issue(Group g, IReadOnlyList<KeyValuePair<string, int>> alsoSeenBy)
        {
            var issue = g.Told.ToIssue(g.First);
            var parts = new List<string> { g.Told.Seen };
            if (g.Judged > 1)
            {
                var ends = g.Events.ToList().Select(e => e.TimeCreated);   // the first and the last in time are always among the held events
                var items = g.Items.Select(i => EventFacts.Shown(i.Text, 160)).ToList();
                parts.Add($"În total {RoText.Count(g.Events.Count, "eveniment", "evenimente")} de același fel pe această stație, {EventSeries.Period(ends)}" +
                          (g.Seen.Count < 2 ? "." : $": {string.Join("; ", items)}{(g.Seen.Count > ItemsShown ? $"; și încă {RoText.Number(g.Seen.Count - ItemsShown)}" : "")}."));
            }
            parts.Add(g.Told.Caution);
            if (alsoSeenBy.Count > 0)
                parts.Add($"Recunoscut și de {string.Join(" și de ", alsoSeenBy.Select(r => r.Key + (r.Value == g.Events.Count ? "" : $" ({RoText.Number(r.Value)} din {RoText.Count(g.Events.Count, "eveniment", "evenimente")})")))}.");
            issue.Explanation = string.Join(" ", parts.Where(p => p.Length > 0));
            g.Events.AttachTo(issue);
            return issue;
        }
    }
}
