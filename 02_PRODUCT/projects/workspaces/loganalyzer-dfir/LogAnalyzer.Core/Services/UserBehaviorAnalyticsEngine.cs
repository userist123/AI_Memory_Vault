using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The logons worth a question to the owner of the account (page „Conectări de verificat”), from the named fields of Security 4624 and 4625: a logon that succeeds right after a row of
    /// failures, one account at two computers within a quarter of an hour, one account over the network on many computers and, as context only, logons outside the working hours.
    /// Nothing is compared with a person's habits: the data do not show them.
    /// </summary>
    public class UserBehaviorAnalyticsEngine
    {
        private static readonly TimeSpan Apart = TimeSpan.FromMinutes(15);
        /// <summary>Failures in a row, from the same source, before the logon that succeeds: 3 are a mistyped password, 20 are hardly ever typed by the owner.</summary>
        private const int Few = 3, Many = 20;
        /// <summary>A user reaches a few servers in the first minutes of the day (domain controller, files, printers) without knowing it.</summary>
        private const int ManyStations = 5;

        private static readonly string[] BySeverity = ["Critical", "High", "Medium", "Low", "Info"];

        private sealed record Use(ParsedEvent Event, EventFacts.LogonFact Logon, DateTime At)
        {
            public bool Succeeded => Event.EventId == 4624;
            public string Machine => EventFacts.Shown(OneLogon.Station(Event.MachineName) is { Length: > 0 } name ? name : "stație nenumită în eveniment", 80);
            /// <summary>„LAB-PC” and „LAB-PC.lab.local” are the same computer, before and after it joined the domain.</summary>
            public string Station => OneLogon.Station(Event.MachineName).Split('.')[0].ToUpperInvariant();
            /// <summary>An account of the computer itself: Windows writes the computer's NetBIOS name (at most 15 characters) as its domain.</summary>
            public bool IsLocal => Logon.Domain is { Length: > 0 } domain && Station.Length > 0 && domain.Equals(Station.Length > 15 ? Station[..15] : Station, StringComparison.OrdinalIgnoreCase);
            /// <summary>The name without the domain: a failed logon carries the domain as it was typed.</summary>
            public string Name => Logon.User.Split('@')[0].ToUpperInvariant();
            public string Account => EventFacts.Shown(EventFacts.Account(Logon.User, Logon.Domain), 120);
            /// <summary>The computer from which the logon came; "" at the computer itself or when the event does not show it.</summary>
            public string Source => FailedLogons.Source(Event) is var from && (from is "127.0.0.1" or "::1" || from.Equals(Station, StringComparison.OrdinalIgnoreCase)) ? "" : from;
            public string Told => $"pe [{Machine}] ({Logon.How}, {EventTimeText.Utc(At)})";
        }

        /// <param name="workingHours">Working hours from the procedure profile; <c>null</c> = not defined yet. Off-hours logons are context either way, never a High finding.</param>
        public List<UbaAnomalyItem> Evaluate(IEnumerable<ParsedEvent> events, WorkingHours? workingHours = null)
        {
            var logons = OneLogon.Once((events ?? []).Where(e => e is { EventId: 4624 or 4625 } && e.TimeCreated != default));
            var uses = logons
                .Select(e => (Event: e, Logon: EventFacts.Logon(e))).Where(x => x.Logon is { IsPerson: true })
                .Select(x => new Use(x.Event, x.Logon!, EventTimeText.ToUtc(x.Event.TimeCreated)))
                .OrderBy(u => u.At).ThenBy(u => u.Succeeded).ToList();
            var entered = uses.Where(u => u.Succeeded).ToList();
            var ended = logons.OrderBy(e => EventTimeText.ToUtc(e.TimeCreated)).GroupBy(e => OneLogon.Station(e.MachineName), StringComparer.OrdinalIgnoreCase).SelectMany(s => SigmaCorrelationEngine.Entries([.. s]))
                .ToDictionary(e => e.Success, e => e, ReferenceEqualityComparer.Instance);
            return [.. AfterFailures(uses, ended).Concat(OnManyStations(entered)).Concat(AtTwoStations(entered)).Concat(OutsideHours(entered, workingHours))
                .OrderBy(r => Array.IndexOf(BySeverity, r.Severity))];
        }

        /// <summary>
        /// Failures in a row for one account, on one station, from one source, and then a logon that succeeds within ten minutes of the last of them. A success in between starts the count again:
        /// whoever knows the password mistypes it once or twice, whoever guesses it fails until the end. Slow guessing is seen as well, because the row has no time limit; a series the alerts
        /// tell too (<paramref name="ended"/>, by its successful logon) has their words and their severity.
        /// </summary>
        private static IEnumerable<UbaAnomalyItem> AfterFailures(List<Use> uses, Dictionary<object, SigmaCorrelationEngine.Entry> ended)
        {
            foreach (var account in uses.GroupBy(u => (u.Station, u.Name, Source: u.Source.ToUpperInvariant())))
            {
                var entry = account.Where(u => ended.ContainsKey(u.Event)).MaxBy(u => ended[u.Event].Failures.Count);
                if (entry is not null)
                {
                    var told = FailedLogons.ThenEntered(ended[entry.Event]);
                    yield return Row(entry, told.Title, told.Severity, told.Explanation);
                }
                var failed = new List<Use>();
                (List<Use> Failed, Use Success, bool First)? most = null;
                bool entered = false;
                foreach (var use in account)
                {
                    if (!use.Succeeded)
                    {
                        if (!FailedLogons.HadRightPassword(use.Event)) failed.Add(use);
                        continue;
                    }
                    if (failed.Count > (most?.Failed.Count ?? 0) && !ended.ContainsKey(use.Event) && use.At - failed[^1].At <= FailedLogons.Window) most = ([.. failed], use, !entered);
                    entered = true;
                    failed.Clear();
                }
                // next to a serious row, another series is told only when it is as long as one
                if (most is not { } row || row.Failed.Count < (entry is null ? Few : FailedLogons.SameAccount)) continue;

                var source = row.Success.Source;
                bool guessed = row.Failed.Count >= Many && source.Length > 0 && row.First;
                string seen = $"Contul {row.Success.Account}, pe [{row.Success.Machine}]: {RoText.Count(row.Failed.Count, "autentificare eșuată", "autentificări eșuate")} la rând (Security 4625), {EventSeries.Period(row.Failed.Select(f => f.At))}, " +
                              $"apoi o conectare reușită la {EventTimeText.Utc(row.Success.At)} (Security 4624, {row.Success.Logon.How}){(source.Length > 0 ? $", toate de la {source}" : "")}. ";
                yield return Row(row.Success, "Conectare reușită după mai multe eșecuri", guessed ? "High" : row.Failed.Count >= FailedLogons.SameAccount ? "Medium" : "Info", seen +
                    (guessed ? $"În datele analizate, contul nu mai intrase de la {source} înainte de aceste eșecuri. Așa arată o parolă ghicită. Verificați ce calculator este {source} și cine îl folosește; dacă titularul contului nu recunoaște conectarea, tratați ca incident și schimbați parola."
                     : row.Failed.Count >= FailedLogons.SameAccount ? "Poate fi titularul care și-a greșit parola, un program care o mai folosește pe cea veche sau cineva care a ghicit-o. Întrebați titularul contului dacă el a intrat atunci."
                     : "De obicei, așa arată cineva care și-a greșit parola."));
            }
        }

        /// <summary>
        /// One account over the network (logon type 3) on many computers in a quarter of an hour. Local accounts count by their name: the same local administrator password on every station is what lets
        /// somebody go from one to the next.
        /// </summary>
        private static IEnumerable<UbaAnomalyItem> OnManyStations(List<Use> entered)
        {
            foreach (var account in entered.Where(u => u.Logon.Type == 3 && u.Station.Length > 0).GroupBy(u => (Local: u.IsLocal, Key: u.IsLocal ? u.Name : u.Account.ToUpperInvariant())))
            {
                var (stations, from, to) = EventSeries.Busiest(account.Select(u => (u.At, u.Station)), Apart);
                if (stations < ManyStations) continue;
                var inside = account.Where(u => u.At >= from && u.At <= to).ToList();
                var names = inside.DistinctBy(u => u.Station).Select(u => u.Machine).ToList();
                var sources = inside.Select(u => u.Source).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string who = account.Key.Local ? $"Conturile locale cu același nume, „{EventFacts.Shown(inside[0].Logon.User, 120)}”, au fost folosite" : $"Contul {inside[0].Account} a fost folosit";
                var row = Row(inside[^1], "Conectări prin rețea pe multe stații la interval scurt", "Medium",
                    $"{who} prin rețea pe {RoText.Count(stations, "calculator", "calculatoare")} în cel mult {RoText.Minutes(Apart.TotalMinutes)}, {EventSeries.Period([from, to])} (Security 4624, tip 3): {Listed(names)}. " +
                    (sources.Count > 0 ? $"Conectările au venit de la: {Listed(sources)}. " : "") +
                    "Așa lucrează un administrator, un program de inventariere sau de copiere de siguranță; la fel arată însă și cineva care trece cu aceeași parolă de pe un calculator pe altul. Verificați cine lucra atunci la calculatorul de la care au venit.");
                row.Workstation = Listed(names);
                yield return row;
            }
        }

        /// <summary>
        /// One account in front of two computers within a quarter of an hour. Only logons that need somebody at the screen count: a drive on a server connects by itself, from the same chair.
        /// Two local accounts with the same name are two accounts.
        /// </summary>
        private static IEnumerable<UbaAnomalyItem> AtTwoStations(List<Use> entered)
        {
            foreach (var account in entered.Where(u => u.Logon.IsInteractive && u.Station.Length > 0).GroupBy(u => u.IsLocal ? $"{u.Station}\\{u.Name}" : u.Account.ToUpperInvariant()))
            {
                var atKeyboards = Closest(account.Where(u => u.Logon.Type is not (10 or 12)));
                if ((atKeyboards ?? Closest(account)) is not var (first, second)) continue;
                var row = Row(second, "Conectări pe două stații la interval scurt", atKeyboards is not null ? "Low" : "Info",
                    $"Contul {second.Account} a intrat {first.Told} și {second.Told}, la {RoText.Minutes(Math.Round((second.At - first.At).TotalMinutes, 1))} distanță (Security 4624). " +
                    (atKeyboards is not null ? "Poate fi aceeași persoană, care lucrează la două calculatoare apropiate, sau mai mulți oameni care folosesc același cont. Întrebați titularul contului."
                               : "Remote Desktop se folosește de obicei exact așa: omul stă la un calculator și lucrează pe altul."));
                row.Workstation = $"{first.Machine}, {second.Machine}";
                yield return row;
            }
        }

        /// <summary>The two logons on different stations with the shortest time between them, at most a quarter of an hour. Sorted by time, they always stand next to each other.</summary>
        private static (Use First, Use Second)? Closest(IEnumerable<Use> uses)
        {
            var list = uses.ToList();
            (Use First, Use Second)? closest = null;
            for (int i = 1; i < list.Count; i++)
                if (list[i].Station != list[i - 1].Station && list[i].At - list[i - 1].At <= Apart && (closest is not { } c || list[i].At - list[i - 1].At < c.Second.At - c.First.At))
                    closest = (list[i - 1], list[i]);
            return closest;
        }

        /// <summary>
        /// Logons of a person outside the working hours, one row per account, as context. Without a defined programme the row speaks of the night (23:00-06:00) and says that nothing was compared.
        /// Services, scheduled tasks and drives connect all night with nobody at the computer and are left out; an event that does not show how the logon was done stays in.
        /// </summary>
        private static IEnumerable<UbaAnomalyItem> OutsideHours(List<Use> entered, WorkingHours? workingHours)
        {
            // the hour is the one of this computer: the event keeps only the moment, in UTC
            bool Outside(Use u)
            {
                var local = u.At.ToLocalTime();
                return workingHours is null ? local.Hour is >= 23 or < 6 : !workingHours.Contains(TimeOnly.FromDateTime(local));
            }

            foreach (var account in entered.Where(u => (u.Logon.IsInteractive || u.Logon.Type is null) && Outside(u)).GroupBy(u => u.IsLocal ? $"{u.Station}\\{u.Name}" : u.Account.ToUpperInvariant()))
            {
                var list = account.ToList();
                var stations = list.DistinctBy(u => u.Station).Select(u => u.Machine).ToList();
                var ways = list.GroupBy(u => u.Logon.How).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ({RoText.Number(g.Count())})");
                var row = Row(list[^1], workingHours is null ? "Conectare în timpul nopții (context)" : "Conectare în afara orelor de lucru (context)", "Info",
                    $"Contul {list[0].Account}: {RoText.Count(list.Count, "conectare", "conectări")} {(workingHours is null ? "noaptea" : "în afara programului de lucru")}, după ora acestui calculator, pe [{Listed(stations)}], {EventSeries.Period(list.Select(u => u.At))} (Security 4624): {string.Join(", ", ways)}. " +
                    (workingHours is null ? "Context, neevaluat: programul de lucru nu este definit (intervalul 23:00-06:00 este doar informație)."
                                          : $"Comparație cu programul de lucru al profilului ({workingHours.Describe()}); nu este o penalizare automată."));
                row.Workstation = Listed(stations);
                yield return row;
            }
        }

        private static UbaAnomalyItem Row(Use use, string type, string severity, string description) =>
            new() { Username = use.Account, Workstation = use.Machine, AnomalyType = type, Severity = severity, Description = description, Timestamp = use.Event.TimeCreated };

        private static string Listed(List<string> names) => string.Join(", ", names.Take(8)) + (names.Count > 8 ? $" și încă {RoText.Number(names.Count - 8)}" : "");
    }
}
