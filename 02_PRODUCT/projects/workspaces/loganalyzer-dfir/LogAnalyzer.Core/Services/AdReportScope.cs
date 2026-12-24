using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>What the AD / station reports were made from: how much was read, of which period, and whether the logs a conclusion needs were there.</summary>
    public sealed record AdReportScope(int EventsInStore, int EventsRead, int SecurityEvents, int? KerberosEvents, DateTime FirstUtc, DateTime LastUtc)
    {
        public const int ReadLimit = 50_000;
        public const string NotLoaded = "Neevaluat: jurnalul de securitate nu a fost încărcat.";
        public const string NoKerberos = "Kerberoasting și AS-REP Roasting: neevaluate, nu există evenimente Kerberos (4768, 4769, 4771) în cele citite; ele apar în jurnalul de securitate al unui controlor de domeniu.";

        public const string NoDeviceSource = "Dispozitive de stocare USB: neevaluate, în evenimentele citite nu există nicio sursă de evenimente despre dispozitive (de exemplu Security 6416, UserPnp, Kernel-PnP sau DriverFrameworks).";

        public bool SecurityLoaded => SecurityEvents > 0 || Signs is { Security: true };
        public bool KerberosLoaded => Signs?.Kerberos ?? KerberosEvents != 0;
        public bool DevicesLoaded => DeviceEvents > 0 || Signs is { Devices: true };

        /// <summary>
        /// More events are in the store than were read, and the two engines that look for rare events (accounts, groups, policies, Kerberos, storage media) looked in all of them:
        /// which logs they found there. Null = they had only the events read.
        /// </summary>
        public WholeStore? Signs { get; init; }

        /// <param name="Cut">Which events were left out for the limit of the memory (<see cref="RelevantEvents.Cut"/>); "" = none.</param>
        public sealed record WholeStore(bool Security, bool Kerberos, bool Devices, string Cut);

        /// <summary>Events that show a device (any kind): without one, „no USB stick” was never looked at.</summary>
        public int DeviceEvents { get; init; }

        /// <summary>Events that show access to files or shares (4663, 5140, 5145).</summary>
        public int FileEvents { get; init; }

        /// <summary>What an import that was stopped or broke off left out, in a sentence; empty when nothing is known to be missing.</summary>
        public string Missing { get; init; } = "";

        public static bool IsDeviceEvent(ParsedEvent e) => EventFacts.Device(e) is not null;

        /// <summary>Whether a figure may be printed: something was counted, or the log that could show it was read.</summary>
        public bool Evaluated(int count, Source source) => count > 0 || source switch
        {
            Source.Devices => DevicesLoaded,
            Source.Files => FileEvents > 0,
            Source.Kerberos => SecurityLoaded && KerberosLoaded,
            Source.Logons => SecurityEvents > 0,
            _ => SecurityLoaded,
        };

        /// <summary>Files and logons are looked for only in the events read, the others also in the rest of the store (<see cref="Signs"/>).</summary>
        public enum Source { Security, Kerberos, Devices, Files, Logons }

        public static AdReportScope From(IReadOnlyCollection<ParsedEvent> read, int eventsInStore)
        {
            var timed = read.Where(e => e.TimeCreated != default).Select(e => EventTimeText.ToUtc(e.TimeCreated)).ToList();
            return new(eventsInStore, read.Count,
                read.Count(e => (e.ProviderName ?? "").Contains("Security-Auditing", StringComparison.OrdinalIgnoreCase)
                                || (e.EventId == 1102 && (e.ProviderName ?? "").Contains("Eventlog", StringComparison.OrdinalIgnoreCase))),
                read.Count(e => e.EventId is 4768 or 4769 or 4771),
                timed.DefaultIfEmpty().Min(), timed.DefaultIfEmpty().Max())
            {
                DeviceEvents = read.Count(IsDeviceEvent),
                FileEvents = read.Count(e => e.EventId is 4663 or 5140 or 5145),
            };
        }

        /// <summary>Why nothing is said of the logons, which are looked for only in the events read; "" = they were.</summary>
        public string LogonsNotEvaluated => SecurityEvents > 0 ? "" : SecurityLoaded ? $"Neevaluat: conectările se caută numai în cele mai noi {RoText.Count(EventsRead, "eveniment", "evenimente")}, iar acestea nu sunt din jurnalul de securitate." : NotLoaded;

        /// <summary>More events are loaded than were read, so a figure of the events read is not one of all of them: „numai în cele mai noi 50.000”; "" = all were read.</summary>
        public string OnlyNewest => EventsInStore > EventsRead ? $"numai în cele mai noi {RoText.Number(EventsRead)}" : "";

        /// <summary>For a table of logons without a row: why nothing was looked for, or where.</summary>
        public string NoLogons => LogonsNotEvaluated is { Length: > 0 } not ? not
            : $"Nicio conectare de semnalat în {(EventsInStore > EventsRead ? $"cele mai noi {RoText.Number(EventsRead)} din {RoText.Count(EventsInStore, "eveniment", "evenimente")}" : "evenimentele analizate")}. Aceasta nu dovedește că nu a existat un atac.";

        /// <summary>For a caller that has only the number of events: nothing else is stated about them.</summary>
        public static AdReportScope CountOnly(int events) => new(events, events, events, null, default, default);

        public IReadOnlyList<string> Lines() =>
        [
            $"Evenimente citite pentru acest raport: {RoText.Number(EventsRead)} din {RoText.Number(EventsInStore)} din baza de lucru"
                + (EventsInStore <= EventsRead ? $" (limita: {RoText.Number(ReadLimit)})."
                    : $". A fost atinsă limita de {RoText.Number(ReadLimit)} (cele mai noi); " + (Signs is null ? "restul evenimentelor nu intră în raport."
                        : $"conturile, grupurile, politicile, drepturile, indiciile Kerberos/AD și mediile de stocare au fost căutate în toate cele {RoText.Number(EventsInStore)}.")),
            // T19: a report said „0” of the logons, in green, about a session whose wrong passwords were older than the events read
            .. Signs is null ? Array.Empty<string>() : [$"Conectările de verificat și accesul la fișiere au fost căutate {OnlyNewest}: ce este mai vechi nu apare aici. Parolele greșite urmate de o intrare reușită se caută în toate evenimentele; alertele despre ele sunt pe pagina „Amenințări și detecții”."],
            .. Signs is { Cut.Length: > 0 } ? [Signs.Cut] : Array.Empty<string>(),
            .. Missing.Length > 0 ? [Missing] : Array.Empty<string>(),
            FirstUtc == default ? "Perioada evenimentelor citite: necunoscută."
                : $"Perioada evenimentelor citite: {EventTimeText.Utc(FirstUtc)} – {EventTimeText.Utc(LastUtc)}.",
            SecurityLoaded ? "Toate orele sunt în UTC." : NotLoaded + " Toate orele sunt în UTC.",
            .. DevicesLoaded || KerberosEvents is null ? Array.Empty<string>() : [NoDeviceSource],
        ];
    }
}
