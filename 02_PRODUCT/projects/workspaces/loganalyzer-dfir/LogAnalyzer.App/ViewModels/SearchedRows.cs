using System;
using System.Collections.Generic;
using System.Threading;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The working database as the list of a search and the page it opens read it: only the rows that hold every word. The filters of the page (severities, numbers, period, category) work as
    /// before; what a person writes in the filter of a page is still looked for exactly as written, that page reads the database itself.
    /// </summary>
    internal sealed class SearchedRows : IDatabaseService, ISortedEvents
    {
        private readonly IDatabaseService _all;
        private readonly IWordSearch _found;
        private readonly SearchWords _words;

        private SearchedRows(IDatabaseService all, IWordSearch found, SearchWords words) => (_all, _found, _words) = (all, found, words);

        /// <summary>The rows with these words, and the text still to be given as a filter: none, or, over a database that cannot search by words, the whole typed text.</summary>
        public static (IDatabaseService Rows, string Text) Of(IDatabaseService database, string typed) =>
            Of(database, GlobalSearch.RowWordsOf(typed), typed);

        public static (IDatabaseService Rows, string Text) Of(IDatabaseService database, SearchWords words, string typed) =>
            database is IWordSearch found ? (new SearchedRows(database, found, words), "") : (database, typed);

        public IReadOnlyList<ParsedEvent> GetEvents(EventOrder order, int limit, int offset, string? search, List<int>? targetEventIds, CancellationToken stop) =>
            _found.GetEvents(_words, order, limit, offset, search, targetEventIds, stop);
        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds, CancellationToken stop) =>
            _found.GetEvents(_words, EventOrder.NewestFirst, limit, offset, search, targetEventIds, stop);
        public int GetEventsCount(string search, string profileName, List<int> targetEventIds, CancellationToken stop) => _found.GetEventsCount(_words, search, targetEventIds, stop);
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search, CancellationToken stop) => _found.GetRegistryArtifacts(_words, limit, offset, search, stop);
        public int GetRegistryArtifactsCount(string search, CancellationToken stop) => _found.GetRegistryArtifactsCount(_words, search, stop);
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search, CancellationToken stop) => _found.GetTimeline(_words, limit, offset, search, stop);
        public int GetTimelineCount(string search, CancellationToken stop) => _found.GetTimelineCount(_words, search, stop);

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) => GetEvents(limit, offset, search, profileName, targetEventIds, CancellationToken.None);
        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => GetEventsCount(search, profileName, targetEventIds, CancellationToken.None);
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => GetRegistryArtifacts(limit, offset, search, CancellationToken.None);
        public int GetRegistryArtifactsCount(string search) => GetRegistryArtifactsCount(search, CancellationToken.None);
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => GetTimeline(limit, offset, search, CancellationToken.None);
        public int GetTimelineCount(string search) => GetTimelineCount(search, CancellationToken.None);
        public int GetUniqueHostsCount() => _all.GetUniqueHostsCount();
        public string? WhyUnreadable(Exception error) => _all.WhyUnreadable(error);

        // only read
        private static NotSupportedException OnlyRead() => new("Rândurile unei căutări se citesc, nu se schimbă.");
        public void InitializeDatabase() => throw OnlyRead();
        public void SetAsideUnreadable() => throw OnlyRead();
        public void ClearDatabase() => throw OnlyRead();
        public void SaveEvents(IEnumerable<ParsedEvent> events) => throw OnlyRead();
        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts) => throw OnlyRead();
        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems) => throw OnlyRead();
    }
}
