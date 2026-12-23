using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The same logon read from two files (the log of a station and a list exported from it) is one logon and counts once. Two rows are the same logon when they have the same second, the same
    /// account and the same number, of the logon or of the record. A row without numbers is joined only to a row written by another kind of file, one to one: in the same file the same second can
    /// hold several attempts.
    /// </summary>
    public static class OneLogon
    {
        /// <summary>The name of the station, "" when the row names none: „necunoscută” is what the reader of a list without that column writes, „-” and „localhost” are no computer.</summary>
        public static string Station(string? machine)
        {
            var name = (machine ?? "").Trim();
            return name is "-" or "." || name.Equals("necunoscută", StringComparison.OrdinalIgnoreCase) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "" : name;
        }

        /// <summary>The events in the same order, without the second copy of a logon (4624) or of a refused one (4625). All other events stay.</summary>
        public static List<ParsedEvent> Once(IEnumerable<ParsedEvent> events)
        {
            var list = events.ToList();
            var copies = new HashSet<ParsedEvent>(ReferenceEqualityComparer.Instance);
            foreach (var second in list.Where(e => e is { EventId: 4624 or 4625 } && e.TimeCreated != default).GroupBy(e => (e.EventId, EventTimeText.ToUtc(e.TimeCreated).Ticks / TimeSpan.TicksPerSecond)))
                if (second.Skip(1).Any())
                    foreach (var account in second.GroupBy(Account))
                        if (account.Key.Length > 0 && account.Skip(1).Any()) FindCopies(account.Select(Read).ToList(), copies);
            return copies.Count == 0 ? list : list.Where(e => e is null || !copies.Contains(e)).ToList();
        }

        /// <summary>The account without its domain: one file writes „ana”, another „LAB\ana” or „ana@lab.local”.</summary>
        private static string Account(ParsedEvent e) => (EventFacts.Logon(e)?.User ?? "").Split('\\')[^1].Split('@')[0].ToUpperInvariant();

        private sealed record Row(ParsedEvent Event, string Station, string? Logon, string? Record, string? Address, string? Workstation, bool Fields)
        {
            /// <summary>What kind of file wrote the row: with or without the station, the named fields and the number of the record.</summary>
            public int Kind => (Station.Length > 0 ? 4 : 0) + (Record is not null ? 2 : 0) + (Fields ? 1 : 0);
            /// <summary>The kinds of file whose copy of this logon was already found.</summary>
            public HashSet<int> Joined { get; } = [];
        }

        private static Row Read(ParsedEvent e)
        {
            var logon = e.EventId == 4624 ? EventFacts.Field(e, "TargetLogonId", "Logon ID", "New Logon")?.ToLowerInvariant() : null;
            return new(e, Station(e.MachineName).Split('.')[0], logon == "0x0" ? null : logon, Record(e.XmlData), SigmaCorrelationEngine.Address(e), SigmaCorrelationEngine.Workstation(e), EventFields.HasXml(e));
        }

        private static string? Record(string? xml)
        {
            const string open = "<EventRecordID>";
            int at = xml?.IndexOf(open, StringComparison.Ordinal) ?? -1;
            if (at < 0) return null;
            int end = xml!.IndexOf('<', at += open.Length);
            return end > at ? xml[at..end].Trim() : null;
        }

        private static void FindCopies(List<Row> rows, HashSet<ParsedEvent> copies)
        {
            if (rows.TrueForAll(r => r.Kind == rows[0].Kind))
            {
                // one kind of file: only the numbers can tell that two rows are the same logon
                var seen = new Dictionary<string, ParsedEvent>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in rows)
                    if ((r.Logon ?? r.Record) is { } number && !seen.TryAdd($"{r.Station}|{number}", r.Event) && !ReferenceEquals(seen[$"{r.Station}|{number}"], r.Event)) copies.Add(r.Event);
                return;
            }
            var kept = new List<Row>();
            foreach (var row in rows.OrderByDescending(r => r.Kind))   // the row that says most stays
                if (kept.Find(k => Same(k, row)) is not { } same) kept.Add(row);
                else if (!ReferenceEquals(same.Event, row.Event))
                {
                    same.Joined.Add(row.Kind);
                    copies.Add(row.Event);
                }
        }

        private static bool Same(Row a, Row b)
        {
            static bool Differ(string? x, string? y) => x is { Length: > 0 } && y is { Length: > 0 } && !x.Equals(y, StringComparison.OrdinalIgnoreCase);
            if (Differ(a.Station, b.Station)) return false;
            if (a.Logon is not null && b.Logon is not null) return a.Logon == b.Logon;
            if (a.Record is not null && b.Record is not null) return a.Record == b.Record;
            return a.Kind != b.Kind && !a.Joined.Contains(b.Kind) && !Differ(a.Address, b.Address) && !Differ(a.Workstation, b.Workstation);
        }
    }
}
