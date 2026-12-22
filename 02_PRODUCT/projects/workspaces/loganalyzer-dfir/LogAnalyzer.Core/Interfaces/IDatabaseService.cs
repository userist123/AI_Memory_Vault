using System;
using System.Collections.Generic;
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
    }
}
