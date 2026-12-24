using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The events of a log of any length that one engine needs, in the order of the log: from them its rules and its counters give the same as from the whole log
    /// (<see cref="KerberosAdAttackEngine.Relevant"/>, <see cref="StandaloneSamAuditEngine.Relevant"/>). At most <see cref="Limit"/> are held: when more matter, the oldest of the most
    /// numerous kind are left out, so that a flood of one kind never pushes out the few events of another, and <see cref="Cut"/> says so.
    /// </summary>
    public sealed class RelevantEvents : IReadOnlyList<ParsedEvent>
    {
        public const int Limit = 200_000;

        /// <summary>The kind of an event kept only for the computer that wrote it.</summary>
        internal const int NamesTheComputer = 0;

        private readonly IReadOnlyList<ParsedEvent> _events;
        private RelevantEvents(IReadOnlyList<ParsedEvent> events) => _events = events;

        /// <summary>Which events were left out for the limit, in whole sentences; "" = none.</summary>
        public string Cut { get; private init; } = "";

        /// <summary>The name of an account by its SID, from events that are not held; null = nobody needed one.</summary>
        internal Func<string, string?>? NameOf { get; init; }

        /// <param name="chosen">The events that matter, oldest first, each with its kind: the event id, or -id for the more numerous part of it that must not push out the other.</param>
        internal static RelevantEvents Of(IEnumerable<(ParsedEvent Event, int Kind)> chosen, int limit)
        {
            var kinds = new Dictionary<int, Queue<(int At, ParsedEvent Event)>>();
            var left = new SortedDictionary<int, int>();
            int at = 0, held = 0;
            foreach (var (e, kind) in chosen)
            {
                if (!kinds.TryGetValue(kind, out var same)) kinds[kind] = same = new();
                same.Enqueue((at++, e));
                if (++held <= limit) continue;
                var most = kinds.MaxBy(k => k.Value.Count);
                most.Value.Dequeue();
                held--;
                left[Math.Abs(most.Key)] = left.GetValueOrDefault(Math.Abs(most.Key)) + 1;
            }
            int Kept(int id) => (kinds.TryGetValue(id, out var a) ? a.Count : 0) + (id != 0 && kinds.TryGetValue(-id, out var b) ? b.Count : 0);
            return new(kinds.Values.SelectMany(k => k).OrderBy(x => x.At).Select(x => x.Event).ToList())
            {
                Cut = string.Join(" ", left.Select(l => (l.Key == NamesTheComputer ? "Evenimentele vin de la prea multe calculatoare: ca posibile controlere de domeniu s-au folosit"
                    : $"Evenimentele {l.Key} care contează sunt prea multe pentru memorie: s-au folosit") + $" numai cele mai noi {RoText.Number(Kept(l.Key))} din {RoText.Number(Kept(l.Key) + l.Value)}.")),
            };
        }

        /// <summary>The same events in the order in which the pages read them.</summary>
        public RelevantEvents NewestFirst() => new(_events.Reverse().ToList()) { Cut = Cut, NameOf = NameOf };

        internal RelevantEvents WithNames(Func<string, string?> nameOf) => new(_events) { Cut = Cut, NameOf = nameOf };

        public int Count => _events.Count;
        public ParsedEvent this[int index] => _events[index];
        public IEnumerator<ParsedEvent> GetEnumerator() => _events.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
