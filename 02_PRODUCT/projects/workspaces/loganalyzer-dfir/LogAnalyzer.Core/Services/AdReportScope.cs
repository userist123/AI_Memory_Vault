using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>What the AD / station reports were made from: how much was read, of which period, and whether the logs a conclusion needs were there.</summary>
    public sealed record AdReportScope(int EventsInStore, int EventsRead, int SecurityEvents, int? KerberosEvents, DateTime FirstUtc, DateTime LastUtc)
    {
        public const int ReadLimit = 50_000;
        public const string NotLoaded = "Neevaluat: jurnalul de securitate nu a fost încărcat.";
        public const string NoKerberos = "Kerberoasting și AS-REP Roasting: neevaluate, nu există evenimente Kerberos (4768, 4769, 4771) în cele citite; ele apar în jurnalul de securitate al unui controlor de domeniu.";

        public bool SecurityLoaded => SecurityEvents > 0;

        public static AdReportScope From(IReadOnlyCollection<ParsedEvent> read, int eventsInStore)
        {
            var timed = read.Where(e => e.TimeCreated != default).Select(e => EventTimeText.ToUtc(e.TimeCreated)).ToList();
            return new(eventsInStore, read.Count,
                read.Count(e => (e.ProviderName ?? "").Contains("Security-Auditing", StringComparison.OrdinalIgnoreCase)
                                || (e.EventId == 1102 && (e.ProviderName ?? "").Contains("Eventlog", StringComparison.OrdinalIgnoreCase))),
                read.Count(e => e.EventId is 4768 or 4769 or 4771),
                timed.DefaultIfEmpty().Min(), timed.DefaultIfEmpty().Max());
        }

        /// <summary>For a caller that has only the number of events: nothing else is stated about them.</summary>
        public static AdReportScope CountOnly(int events) => new(events, events, events, null, default, default);

        public IReadOnlyList<string> Lines() =>
        [
            $"Evenimente citite pentru acest raport: {EventsRead} din {EventsInStore} din baza de lucru"
                + (EventsInStore > EventsRead ? $". A fost atinsă limita de {ReadLimit} (cele mai noi); restul evenimentelor nu intră în raport." : $" (limita: {ReadLimit})."),
            FirstUtc == default ? "Perioada evenimentelor citite: necunoscută."
                : $"Perioada evenimentelor citite: {EventTimeText.Utc(FirstUtc)} – {EventTimeText.Utc(LastUtc)}.",
            SecurityLoaded ? "Toate orele sunt în UTC." : NotLoaded + " Toate orele sunt în UTC.",
        ];
    }
}
