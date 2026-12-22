using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The alerts of a whole session. Events of the same kind on the same station (the same title, severity and technique) make one alert: it tells the first of them, counts
    /// them all and says what sets them apart. What another rule recognises is named on the alert that already holds the event, so that no hit is lost or told twice.
    /// </summary>
    public sealed class AlertGroups
    {
        private const int ItemsShown = 10;

        private sealed class Group(EventJudgement told, ParsedEvent first)
        {
            public EventJudgement Told = told;
            public ParsedEvent First = first;
            public int Judged;
            public readonly EventMatches Events = new();
            public readonly List<string> Items = [];
            public readonly HashSet<string> Seen = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<(string Rule, int Events)> AlsoSeenBy = [];
        }

        private readonly Dictionary<(string, string, string, string), Group> _groups = [];
        private readonly Dictionary<ParsedEvent, Group> _of = new(ReferenceEqualityComparer.Instance);

        public void Add(EventJudgement judgement, IReadOnlyList<ParsedEvent> events)
        {
            var first = events.Aggregate((a, b) => Earlier(b, a) ? b : a);
            var key = (judgement.Title, judgement.Severity, judgement.Technique, (first.MachineName ?? "").ToUpperInvariant());
            if (!_groups.TryGetValue(key, out var group)) _groups[key] = group = new Group(judgement, first);
            if (Earlier(first, group.First)) (group.Told, group.First) = (judgement, first);
            group.Judged++;
            if (judgement.Item.Length > 0 && group.Seen.Add(judgement.Item)) group.Items.Add(judgement.Item);
            foreach (var e in events)
            {
                group.Events.Add(e);
                _of.TryAdd(e, group);
            }
        }

        // an event without a time is told only when nothing else is
        private static bool Earlier(ParsedEvent a, ParsedEvent b) => a.TimeCreated.Ticks != 0 && (b.TimeCreated.Ticks == 0 || EventTimeText.ToUtc(a.TimeCreated) < EventTimeText.ToUtc(b.TimeCreated));

        /// <summary>Names a rule („regula Sigma „…””) on the alerts that hold its events; gives back the events no alert holds.</summary>
        public IReadOnlyList<ParsedEvent> Recognised(string rule, IEnumerable<ParsedEvent> events)
        {
            var alone = new List<ParsedEvent>();
            foreach (var g in events.ToLookup(e => _of.GetValueOrDefault(e)))
                if (g.Key is null) alone.AddRange(g);
                else g.Key.AlsoSeenBy.Add((rule, g.Count()));
            return alone;
        }

        /// <summary>The most serious first.</summary>
        public IEnumerable<DetectedIssue> Issues() => _groups.Values.OrderByDescending(g => g.Told.Rank).Select(Issue);

        private static DetectedIssue Issue(Group g)
        {
            var issue = g.Told.ToIssue(g.First);
            var parts = new List<string> { g.Told.Seen };
            if (g.Judged > 1)
            {
                var ends = g.Events.ToList().Select(e => e.TimeCreated);   // the first and the last in time are always among the held events
                var items = g.Items.Take(ItemsShown).Select(i => EventFacts.Shown(i, 160)).ToList();
                parts.Add($"În total {RoText.Count(g.Events.Count, "eveniment", "evenimente")} de același fel pe această stație, {EventSeries.Period(ends)}" +
                          (g.Items.Count < 2 ? "." : $": {string.Join("; ", items)}{(g.Items.Count > ItemsShown ? $"; și încă {RoText.Number(g.Items.Count - ItemsShown)}" : "")}."));
            }
            parts.Add(g.Told.Caution);
            if (g.AlsoSeenBy.Count > 0)
                parts.Add($"Recunoscut și de {string.Join(" și de ", g.AlsoSeenBy.Select(r => r.Rule + (r.Events == g.Events.Count ? "" : $" ({RoText.Number(r.Events)} din {RoText.Count(g.Events.Count, "eveniment", "evenimente")})")))}.");
            issue.Explanation = string.Join(" ", parts.Where(p => p.Length > 0));
            g.Events.AttachTo(issue);
            return issue;
        }
    }
}
