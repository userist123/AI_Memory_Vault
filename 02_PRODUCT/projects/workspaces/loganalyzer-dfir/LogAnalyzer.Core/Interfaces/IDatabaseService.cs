using System;
using System.Collections.Generic;
using System.Threading;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Interfaces
{
    public interface IDatabaseService
    {
        void InitializeDatabase();
        /// <summary>Why the stored database can no longer be read (in Romanian, for the operator): its key belongs to a reset Windows profile, or the key or the file is damaged.
        /// Null for any other failure: a database in use, on a full disk or in a read-only folder is a condition to remove, not a file to replace.</summary>
        string? WhyUnreadable(Exception error);
        /// <summary>Renames an unreadable database and its key (nothing is deleted), so that <see cref="InitializeDatabase"/> creates a new one.</summary>
        void SetAsideUnreadable();
        void ClearDatabase();
        /// <summary>Compacts the database when it is mostly empty pages; returns the bytes given back (0 when nothing was done).</summary>
        long CompactIfWasteful() => 0;
        void SaveEvents(IEnumerable<ParsedEvent> events);
        void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts);
        void SaveTimeline(IEnumerable<TimelineItem> timelineItems);
        
        IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds);
        int GetEventsCount(string search, string profileName, List<int> targetEventIds);
        
        IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search);
        int GetRegistryArtifactsCount(string search);
        
        IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search);
        int GetTimelineCount(string search);
        
        int GetUniqueHostsCount();

        // The same reads for a page: they stop (OperationCanceledException) when the page does not want them any more. Never called on the window's thread.
        IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetEvents(limit, offset, search, profileName, targetEventIds); }
        int GetEventsCount(string search, string profileName, List<int> targetEventIds, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetEventsCount(search, profileName, targetEventIds); }
        IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetRegistryArtifacts(limit, offset, search); }
        int GetRegistryArtifactsCount(string search, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetRegistryArtifactsCount(search); }
        IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetTimeline(limit, offset, search); }
        int GetTimelineCount(string search, CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetTimelineCount(search); }
        int GetUniqueHostsCount(CancellationToken stop)
        { stop.ThrowIfCancellationRequested(); return GetUniqueHostsCount(); }

        /// <summary>The totals of the database when they are known without reading it (after a <see cref="ClearDatabase"/> or a first count in this process); null when they are not.</summary>
        DatabaseTotals? KnownTotals => null;
    }

    /// <summary>How many events, registry values and distinct stations the working database holds.</summary>
    public sealed record DatabaseTotals(int Events, int RegistryValues, int Hosts);
}
