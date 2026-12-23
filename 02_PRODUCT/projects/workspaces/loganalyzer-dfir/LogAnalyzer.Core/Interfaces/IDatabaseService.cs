using System;
using System.Collections.Generic;
using System.Linq;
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
        /// <summary>
        /// Where the rows come from and what is missing of them, kept in the database with the rows, so a later start still says it. Written before the first row of an import (then it says that
        /// the import did not end) and put right after the last one; gone with <see cref="ClearDatabase"/>. Null = the database does not know (empty, or filled by an older version).
        /// Known without reading the database, from <see cref="InitializeDatabase"/> on.
        /// </summary>
        DataOrigin? Origin => null;
        void KeepOrigin(DataOrigin origin) { }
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

        // Everything, for the rules: read a part at a time while it is asked for, so what is given may be more than the memory holds. „stop” is looked at between the parts.
        /// <summary>The events with one of these ids, the oldest first (those without a time before all).</summary>
        IEnumerable<ParsedEvent> GetAllEvents(IReadOnlyList<int> targetEventIds, CancellationToken stop) => GetEvents(int.MaxValue, 0, null!, null!, [.. targetEventIds], stop).Reverse();
        IEnumerable<RegistryArtifact> GetAllRegistryArtifacts(CancellationToken stop) => GetRegistryArtifacts(int.MaxValue, 0, null!, stop);

        /// <summary>The totals of what was saved here since the last <see cref="ClearDatabase"/>, known without reading the database; null when there was none.</summary>
        DatabaseTotals? KnownTotals => null;

        /// <summary>Rows stored by an older version that a read is bringing to the layout of this one right now, so it takes longer (once, after an update); 0 = none.</summary>
        (long Events, long Timeline) RowsToTakeOver => (0, 0);

        /// <summary>True once after a read or a save found that an older version of the application, started on the same Windows account, imported data of its own: the database holds that
        /// now, and what this version had stored is gone.</summary>
        bool OlderVersionReplacedTheData() => false;
    }

    /// <summary>The source of the rows of the working database.</summary>
    /// <param name="CaseId">The case they were taken from; "" = files loaded with the import.</param>
    /// <param name="Missing">What is missing of them, a sentence for the person who reads them; "" = nothing.</param>
    public sealed record DataOrigin(string CaseId, string Missing);

    /// <summary>How many events, registry values and distinct stations the working database holds.</summary>
    public sealed record DatabaseTotals(int Events, int RegistryValues, int Hosts);
}
