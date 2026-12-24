using System;
using System.Collections.Generic;
using System.Threading;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Interfaces
{
    /// <summary>A typed word and the other names of the same thing: one of them is enough.</summary>
    /// <param name="Typed">Looked for in everything a row holds.</param>
    /// <param name="Forms">Looked for where a person reads what the row means. Not in the fields of an event: nearly every security event has a field „Logon ID”, whatever it is about.</param>
    /// <param name="Recorded">What Windows itself writes for it (a status code), so certain that it is looked for in everything too.</param>
    public sealed record SearchWord(string Typed, IReadOnlyList<string> Forms, IReadOnlyList<string> Recorded)
    {
        public IReadOnlyList<string> All { get; } = [Typed, .. Recorded, .. Forms];
    }

    /// <summary>A typed text split in words: a row is found when it holds ALL of them, wherever each stands. Capitals and diacritics do not matter.</summary>
    /// <param name="Line">The line the tables show for an event. It is made from the event and stored nowhere, and it is what a person reads, so the words are looked for in it too.</param>
    public sealed record SearchWords(IReadOnlyList<SearchWord> Words, Func<ParsedEvent, string> Line)
    {
        /// <summary>When given (one place for each word), a search of the events writes here how many rows hold each word alone; the same pass counts them.</summary>
        public int[]? Each { get; init; }
    }

    /// <summary>
    /// A working database that finds rows by words. <c>filter</c> is the filter the pages use with <see cref="IDatabaseService"/> (severities, numbers, period, category); all the rows are
    /// looked through, there is no limit. Never called on the window's thread.
    /// </summary>
    public interface IWordSearch
    {
        int GetEventsCount(SearchWords words, string? filter, List<int>? targetEventIds, CancellationToken stop);
        IReadOnlyList<ParsedEvent> GetEvents(SearchWords words, EventOrder order, int limit, int offset, string? filter, List<int>? targetEventIds, CancellationToken stop);
        int GetTimelineCount(SearchWords words, string? filter, CancellationToken stop);
        IReadOnlyList<TimelineItem> GetTimeline(SearchWords words, int limit, int offset, string? filter, CancellationToken stop);
        int GetRegistryArtifactsCount(SearchWords words, string? filter, CancellationToken stop);
        IReadOnlyList<RegistryArtifact> GetRegistryArtifacts(SearchWords words, int limit, int offset, string? filter, CancellationToken stop);
    }
}
