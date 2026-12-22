using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    public class MultiEventCorrelationFinding
    {
        public string AttackScenario { get; set; } = string.Empty;
        public string Severity { get; set; } = "Medium";
        public string Description { get; set; } = string.Empty;
        public string MitreTechniqueId { get; set; } = "T1078";
        public TimeSpan TimeWindow { get; set; }
        public int InvolvedEventsCount { get; set; }
        public DateTime FirstEventUtc { get; set; }
        public DateTime LastEventUtc { get; set; }
        public string ContainmentActionRo { get; set; } = string.Empty;
    }

    /// <summary>
    /// Scenarios made of several events, on their named fields: a series of wrong passwords followed by a logon of the same account, commands the shared rules
    /// (<see cref="EventRules"/>) judge as removing backups or recovery, and a service that stands out, installed right after a network logon of a named account.
    /// </summary>
    public class SigmaCorrelationEngine
    {
        private static readonly string[] Interpreters = ["cmd.exe", "powershell.exe", "pwsh.exe", "mshta.exe", "wscript.exe", "cscript.exe"];
        private static readonly TimeSpan ServiceAfterLogon = TimeSpan.FromSeconds(60);

        public List<MultiEventCorrelationFinding> CorrelateEvents(IEnumerable<ParsedEvent> events)
        {
            var findings = new List<MultiEventCorrelationFinding>();
            if (events == null) return findings;

            foreach (var station in events.Where(e => e is not null).OrderBy(At).GroupBy(e => e.MachineName ?? "", StringComparer.OrdinalIgnoreCase))
            {
                PasswordsThenLogon(station.ToList(), findings);
                BackupsRemoved(station, findings);
                ServiceAfterNetworkLogon(station.ToList(), findings);
            }
            return findings;
        }

        private static DateTime At(ParsedEvent e) => EventTimeText.ToUtc(e.TimeCreated);

        private static void PasswordsThenLogon(List<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var failures = station.Where(e => FailedLogons.Is(e) && !FailedLogons.HadRightPassword(e) && FailedLogons.User(e) is not null)
                .GroupBy(e => FailedLogons.User(e)!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var used = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var success in station)
            {
                if (success.EventId != 4624 || EventFacts.Logon(success) is not { Type: 2 or 3 or 7 or 10 or 11 } logon || logon.User.EndsWith('$')) continue;
                var after = used.GetValueOrDefault(logon.User);
                if (!failures.TryGetValue(logon.User, out var all)) continue;
                // the series ends at most one window before the logon and is at most one window long: older failures are never read (they are in time order)
                var oldest = At(success) - 2 * FailedLogons.Window;
                int from = FirstAt(all, oldest);
                var before = new List<ParsedEvent>();
                for (int i = from; i < all.Count && At(all[i]) <= At(success); i++)
                    if (At(all[i]) > after && SameSource(all[i], success)) before.Add(all[i]);
                if (before.Count < FailedLogons.SameAccount || At(success) - At(before[^1]) > FailedLogons.Window) continue;
                var series = before.Where(f => At(before[^1]) - At(f) <= FailedLogons.Window).ToList();
                if (series.Count < FailedLogons.SameAccount) continue;
                used[logon.User] = At(success);

                // from another computer or through the network it is worth an alarm; typed at this computer it is most often its owner
                bool remote = logon.Type is 3 or 10 || series.Any(FromElsewhere);
                var account = EventFacts.Shown(logon.User, 120);
                findings.Add(new MultiEventCorrelationFinding
                {
                    AttackScenario = "Parole greșite urmate de o autentificare reușită a aceluiași cont",
                    Severity = remote ? "High" : "Medium",
                    Description = $"{EventRules.On(success)}, contul „{account}” a avut {RoText.Count(series.Count, "autentificare eșuată", "autentificări eșuate")} (Security 4625), " +
                                  $"urmate de o autentificare reușită a aceluiași cont, {logon.How} (Security 4624). Cauza poate fi simplă: utilizatorul și-a amintit parola sau un program a primit parola nouă. " +
                                  "Poate fi și cineva care a ghicit-o. Întrebați titularul contului dacă el a intrat atunci.",
                    MitreTechniqueId = "T1110.001 / T1078",
                    TimeWindow = At(success) - At(series[0]),
                    InvolvedEventsCount = series.Count + 1,
                    FirstEventUtc = At(series[0]),
                    LastEventUtc = At(success),
                    ContainmentActionRo = "Propunere: întrebați titularul contului. Dacă nu a fost el, schimbați parola contului, închideți sesiunile lui și verificați calculatorul de unde au venit încercările."
                });
            }
        }

        /// <summary>The index of the first event, in time order, at or after <paramref name="time"/>.</summary>
        private static int FirstAt(List<ParsedEvent> events, DateTime time)
        {
            int low = 0, high = events.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (At(events[middle]) < time) low = middle + 1; else high = middle;
            }
            return low;
        }

        private static string? Address(ParsedEvent e)
        {
            var a = EventFacts.Field(e, "IpAddress", "Source Network Address");
            if (a?.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) is true) a = a[7..];
            return a == "::1" ? "127.0.0.1" : a;
        }

        private static string? Workstation(ParsedEvent e) => EventFacts.Field(e, "WorkstationName", "Workstation Name");

        /// <summary>The same source where both events name one.</summary>
        private static bool SameSource(ParsedEvent failure, ParsedEvent success) =>
            Address(failure) is { } a && Address(success) is { } b ? a.Equals(b, StringComparison.OrdinalIgnoreCase)
            : Workstation(failure) is not { } x || Workstation(success) is not { } y || x.Equals(y, StringComparison.OrdinalIgnoreCase);

        private static bool FromElsewhere(ParsedEvent e) =>
            Address(e) is { } a && a != "127.0.0.1" || Workstation(e) is { } name && !EventRules.IsThisComputer(name, e.MachineName);

        private static void BackupsRemoved(IEnumerable<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var hits = new List<(ParsedEvent Event, EventJudgement Judgement)>();
            foreach (var e in station)
                if ((EventFacts.Process(e) is not null || EventFacts.Script(e) is not null) && EventRules.Judge(e) is { Technique: "T1490" } judged)
                    hits.Add((e, judged));
            if (hits.Count == 0) return;

            var strongest = hits.MaxBy(h => h.Judgement.Rank).Judgement;
            findings.Add(new MultiEventCorrelationFinding
            {
                AttackScenario = strongest.Title,
                Severity = strongest.Severity,
                Description = strongest.Explanation + (hits.Count > 1 ? $" Comenzi de acest fel găsite pe aceeași stație: {RoText.Number(hits.Count)}." : ""),
                MitreTechniqueId = "T1490",
                TimeWindow = At(hits[^1].Event) - At(hits[0].Event),
                InvolvedEventsCount = hits.Count,
                FirstEventUtc = At(hits[0].Event),
                LastEventUtc = At(hits[^1].Event),
                ContainmentActionRo = "Propunere: aflați cine a dat comanda și dacă mai există copiile de siguranță. Dacă nu este o operație cunoscută, luați în calcul deconectarea stației de la rețea și copierea memoriei înainte de repornire."
            });
        }

        /// <summary>A person logged on through the network at most a minute before the event, on the same station.</summary>
        private static ParsedEvent? LogonBefore(IEnumerable<ParsedEvent> logons, ParsedEvent e) =>
            logons.LastOrDefault(l => At(l) <= At(e) && At(e) - At(l) <= ServiceAfterLogon);

        private static bool IsNetworkLogon(ParsedEvent e) => e.EventId == 4624 && EventFacts.Logon(e) is { Type: 3, IsPerson: true };

        /// <summary>A service whose program is on a share, installed right after a network logon, is High: the judgement of the event alone, raised by what came before it.</summary>
        public static Func<ParsedEvent, EventJudgement, EventJudgement> RaiseAfterNetworkLogon(IEnumerable<ParsedEvent> events)
        {
            var logons = events.Where(IsNetworkLogon).OrderBy(At).ToLookup(e => e.MachineName ?? "", StringComparer.OrdinalIgnoreCase);
            return (e, judged) => judged.Rank < 3 && EventFacts.Service(e) is { } service && EventRules.RunsFromShare(service.Command) && LogonBefore(logons[e.MachineName ?? ""], e) is { } logon
                ? judged with { Severity = "High", Seen = $"{judged.Seen} Cu cel mult un minut înainte, contul „{EventFacts.Shown(EventFacts.Logon(logon)!.User, 120)}” s-a autentificat prin rețea (Security 4624, tip 3)." }
                : judged;
        }

        private static void ServiceAfterNetworkLogon(List<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var logons = station.Where(IsNetworkLogon).ToList();
            if (logons.Count == 0) return;
            var told = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in station)
            {
                if (EventFacts.Service(e) is not { } service || EventRules.NewService(e) is not { Rank: >= 2 } judged) continue;
                if (LogonBefore(logons, e) is not { } logon) continue;
                if (!told.Add(service.Name)) continue;   // Security 4697 writes the installation a second time
                var fact = EventFacts.Logon(logon)!;
                bool remoteTool = judged.Rank >= 3 || EventRules.RunsFromShare(service.Command) || service.Name.Equals("PSEXESVC", StringComparison.OrdinalIgnoreCase) || service.Command.Is("psexesvc.exe") || service.Command.Is(Interpreters);
                findings.Add(new MultiEventCorrelationFinding
                {
                    AttackScenario = "Serviciu nou instalat imediat după o autentificare prin rețea",
                    Severity = remoteTool ? "High" : "Medium",
                    Description = $"Contul „{EventFacts.Shown(fact.User, 120)}” s-a autentificat prin rețea (Security 4624, tip 3), iar în cel mult un minut a fost instalat un serviciu. {judged.Explanation} " +
                                  "Uneltele de administrare instalează servicii tot așa; verificați cine le-a cerut.",
                    MitreTechniqueId = "T1021.002 / T1569.002",
                    TimeWindow = At(e) - At(logon),
                    InvolvedEventsCount = 2,
                    FirstEventUtc = At(logon),
                    LastEventUtc = At(e),
                    ContainmentActionRo = "Propunere: verificați fișierul serviciului și semnătura lui și calculatorul de unde a venit autentificarea. Dacă instalarea nu a fost cerută, opriți serviciul."
                });
            }
        }
    }
}
