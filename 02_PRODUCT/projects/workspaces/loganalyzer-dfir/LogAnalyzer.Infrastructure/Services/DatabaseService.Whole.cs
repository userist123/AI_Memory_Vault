using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Infrastructure.Services
{
    public partial class DatabaseService
    {
        /// <summary>How many rows one short read of <see cref="GetAllEvents"/> and <see cref="GetAllRegistryArtifacts"/> brings.</summary>
        internal int WholePage { get; init; } = 10_000;

        /// <inheritdoc/>
        public IEnumerable<ParsedEvent> GetAllEvents(IReadOnlyList<int> targetEventIds, CancellationToken stop)
        {
            // where the last row stood: its instant, and how many rows of that instant were given (the oldest saved first, the reverse of the pages)
            var (at, given) = (0L, 0);
            foreach (var rows in Unmixed(stop, () => Read(stop, () =>
            {
                var filter = new BlockFilter(null, null, [.. targetEventIds], at);
                var left = Math.Max(0, _events.Count(filter, stop) - given);   // the newest are the first ones
                var take = Math.Min(WholePage, left);
                return _events.Page(filter, take, left - take, stop);
            })))
            {
                Array.Reverse(rows);
                var last = rows[^1].Ticks;
                (at, given) = (last, rows.Count(r => r.Ticks == last) + (last == at ? given : 0));
                foreach (var row in rows) yield return Event(row);
            }
        }

        /// <inheritdoc/>
        public IEnumerable<RegistryArtifact> GetAllRegistryArtifacts(CancellationToken stop)
        {
            long last = 0;
            foreach (var rows in Unmixed(stop, () => ReadSql(stop, connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT HiveType, Category, KeyPath, ValueName, ValueData, SuspicionLevel, Id FROM RegistryArtifacts WHERE Id > $last ORDER BY Id LIMIT $limit";
                command.Parameters.AddWithValue("$last", last);
                command.Parameters.AddWithValue("$limit", WholePage);
                using var reader = command.ExecuteReader();
                string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
                var page = new List<(long Id, RegistryArtifact Value)>();
                while (reader.Read())
                    page.Add((reader.GetInt64(6), new RegistryArtifact { HiveType = Text(0), Category = Text(1), KeyPath = Text(2), ValueName = Text(3), ValueData = Text(4), SuspicionLevel = Text(5) }));
                return page.ToArray();
            })))
            {
                last = rows[^1].Id;
                foreach (var (_, value) in rows) yield return value;
            }
        }

        /// <summary>
        /// The pages until an empty one. Each is a read of its own, so another window may put other data in the place of these between two of them: then the reading ends with an error,
        /// because the rows of two sets together would give alerts of neither.
        /// </summary>
        private IEnumerable<T[]> Unmixed<T>(CancellationToken stop, Func<T[]> next)
        {
            long DataSet() => ReadSql(stop, connection =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Id FROM DataSet";
                return Convert.ToInt64(command.ExecuteScalar());
            });
            var first = DataSet();
            while (true)
            {
                var page = next();
                if (DataSet() != first) throw new IOException("datele din baza de lucru au fost înlocuite în timp ce erau citite");
                if (page.Length == 0) yield break;
                yield return page;
            }
        }
    }
}
