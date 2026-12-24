using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.Infrastructure.Services
{
    public partial class DatabaseService : IWordSearch
    {
        /// <inheritdoc/>
        int IWordSearch.GetEventsCount(SearchWords words, string? filter, List<int>? targetEventIds, CancellationToken stop) =>
            Read(stop, () => _events.Count(EventsFilter(filter, targetEventIds), InEvents(words, filter), stop));

        /// <inheritdoc/>
        IReadOnlyList<ParsedEvent> IWordSearch.GetEvents(SearchWords words, EventOrder order, int limit, int offset, string? filter, List<int>? targetEventIds, CancellationToken stop) =>
            Read(stop, () => _events.Page(EventsFilter(filter, targetEventIds), InEvents(words, filter), order.Column switch
            {
                EventColumn.EventId => -1,
                EventColumn.Provider => Array.IndexOf(EventColumns.Few, "ProviderName"),
                EventColumn.Level => Array.IndexOf(EventColumns.Few, "Level"),
                EventColumn.Station => Array.IndexOf(EventColumns.Few, "MachineName"),
                _ => null,
            }, order.Descending, order.Column == EventColumn.Level ? EventOrder.Severity : null, limit, offset, stop)).Select(Event).ToList();

        /// <inheritdoc/>
        int IWordSearch.GetTimelineCount(SearchWords words, string? filter, CancellationToken stop) => Read(stop, () => _timeline.Count(TimelineFilter(filter), InTimeline(words, filter), stop));

        /// <inheritdoc/>
        IReadOnlyList<TimelineItem> IWordSearch.GetTimeline(SearchWords words, int limit, int offset, string? filter, CancellationToken stop) =>
            Read(stop, () => _timeline.Page(TimelineFilter(filter), InTimeline(words, filter), null, true, null, limit, offset, stop)).Select(row => new TimelineItem
            {
                Timestamp = Time(row.Ticks),
                Source = row.Few[0] ?? string.Empty,
                Category = row.Few[1] ?? string.Empty,
                Severity = row.Few[2],
                MitreTags = row.Few[3],
                UserOrHost = row.Few[4] ?? string.Empty,
                Description = row.Text ?? string.Empty,
            }).ToList();

        /// <inheritdoc/>
        int IWordSearch.GetRegistryArtifactsCount(SearchWords words, string? filter, CancellationToken stop) => ReadSql(stop, connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM RegistryArtifacts" + RegistryWhere(command, filter) + HoldsWords(command, words);
            return Convert.ToInt32(command.ExecuteScalar());
        });

        /// <inheritdoc/>
        IReadOnlyList<RegistryArtifact> IWordSearch.GetRegistryArtifacts(SearchWords words, int limit, int offset, string? filter, CancellationToken stop) => ReadSql(stop, connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT HiveType, Category, KeyPath, ValueName, ValueData, SuspicionLevel FROM RegistryArtifacts" + RegistryWhere(command, filter) + HoldsWords(command, words) + " ORDER BY Id LIMIT $limit OFFSET $offset";
            AddPage(command, limit, offset);
            using var reader = command.ExecuteReader();
            string? Text(int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
            var list = new List<RegistryArtifact>();
            while (reader.Read()) list.Add(new RegistryArtifact { HiveType = Text(0), Category = Text(1), KeyPath = Text(2), ValueName = Text(3), ValueData = Text(4), SuspicionLevel = Text(5) });
            return list;
        });

        private static ParsedEvent Event(BlockRow row) => new()
        {
            EventId = row.Number,
            TimeCreated = Time(row.Ticks),
            ProviderName = row.Few[0],
            Level = row.Few[1],
            MachineName = row.Few[2],
            Message = row.Text,
            XmlData = row.Shown[0],
            OfficialDescription = row.Shown[1],
            TacticalExample = row.Shown[2],
            ReferenceUrl = row.Shown[3],
            PotentialCriticality = row.Shown[4],
        };

        // the text a page filters by besides the words is one more word, written only as it is
        private static BlockWords InEvents(SearchWords words, string? filter)
        {
            string[] typed = [.. EventFilter.Parse(filter).Text is { } text && !string.IsNullOrWhiteSpace(text) ? new[] { text } : []];
            return new BlockWords([.. words.Words.Select(w => new[] { w.Typed }.Concat(w.Recorded).ToArray()), .. typed.Select(t => new[] { t })],
                [.. words.Words.Select(w => w.All.ToArray()), .. typed.Select(t => new[] { t })], row => words.Line(Event(row))) { Each = words.Each };
        }

        /// <summary>A row of the timeline has one text, the one that is shown: every form is looked for in it.</summary>
        private static BlockWords InTimeline(SearchWords words, string? filter)
        {
            string[] typed = [.. EventFilter.Parse(filter).Text is { } text && !string.IsNullOrWhiteSpace(text) ? new[] { text } : []];
            return new BlockWords([.. words.Words.Select(w => w.All.ToArray()), .. typed.Select(t => new[] { t })], [], null);
        }

        private static string HoldsWords(SqliteCommand command, SearchWords words)
        {
            LikePattern[][] all = [.. words.Words.Select(w => w.All.Select(f => new LikePattern(f)).ToArray())];
            command.Connection!.CreateFunction("holdswords", (string? path, string? name, string? data, string? category) =>
                Array.TrueForAll(all, forms => Array.Exists(forms, f => f.Matches(path) || f.Matches(name) || f.Matches(data) || f.Matches(category))), isDeterministic: true);
            return " AND holdswords(KeyPath, ValueName, ValueData, Category)";
        }
    }
}
