using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Infrastructure.Services
{
    public partial class DatabaseService : ISortedEvents
    {
        /// <inheritdoc/>
        public IReadOnlyList<ParsedEvent> GetEvents(EventOrder order, int limit, int offset, string? search, List<int>? targetEventIds, CancellationToken stop) =>
            Read(stop, () => _events.Page(EventsFilter(search, targetEventIds), order.Column switch
            {
                EventColumn.EventId => -1,
                EventColumn.Provider => Array.IndexOf(EventColumns.Few, "ProviderName"),
                EventColumn.Level => Array.IndexOf(EventColumns.Few, "Level"),
                EventColumn.Station => Array.IndexOf(EventColumns.Few, "MachineName"),
                _ => null,
            }, order.Descending, order.Column == EventColumn.Level ? EventOrder.Severity : null, limit, offset, stop)).Select(row => new ParsedEvent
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
            }).ToList();
    }
}
