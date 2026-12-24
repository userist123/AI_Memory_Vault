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

            foreach (var station in OneLogon.Once(events.Where(e => e is not null)).OrderBy(At).GroupBy(e => OneLogon.Station(e.MachineName), StringComparer.OrdinalIgnoreCase))
            {
                PasswordsThenLogon(station.ToList(), findings);
                BackupsRemoved(station, findings);
                ServiceAfterNetworkLogon(station.ToList(), findings);
            }
            return findings;
        }

        private static DateTime At(ParsedEvent e) => EventTimeText.ToUtc(e.TimeCreated);

        /// <summary>A record without a time: it cannot be put before or after another one.</summary>
        private static bool Untimed(ParsedEvent e) => e.TimeCreated == default;

        private static bool IsSuccess(ParsedEvent e) => e.EventId == 4624 && EventFacts.Logon(e) is { Type: 2 or 3 or 7 or 10 or 11 } logon && !logon.User.EndsWith('$');

        /// <summary>Failures of one account that share what the source test reads, in time order, so that a window is found by two binary searches.</summary>
        private sealed class Series
        {
            private readonly List<(DateTime Time, ParsedEvent Event)> _failures = new();

            public void Add(DateTime time, ParsedEvent e) => _failures.Add((time, e));

            /// <summary>How many times are before <paramref name="time"/>; with <paramref name="including"/>, also those equal to it.</summary>
            private int Below(DateTime time, bool including)
            {
                int low = 0, high = _failures.Count;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (_failures[middle].Time < time || including && _failures[middle].Time == time) low = middle + 1; else high = middle;
                }
                return low;
            }

            public DateTime? Last(DateTime after, DateTime until) => Below(until, true) is > 0 and var n && _failures[n - 1].Time > after ? _failures[n - 1].Time : null;

            /// <summary>Where the failures later than <paramref name="after"/> start in the list, where those of the window start and where they end.</summary>
            public (int Start, int From, int End) Between(DateTime after, DateTime from, DateTime until)
            {
                int start = Below(after, true), low = Math.Max(start, Below(from, false));
                return (start, low, Math.Max(low, Below(until, true)));
            }

            public IEnumerable<ParsedEvent> Events(int from, int end) => _failures.GetRange(from, end - from).Select(f => f.Event);
        }

        private sealed class Failures
        {
            private static readonly Series None = new();
            private readonly Series _all = new(), _noAddress = new();
            private readonly Dictionary<string, Series> _byAddress = new(StringComparer.OrdinalIgnoreCase), _byName = new(StringComparer.OrdinalIgnoreCase), _noAddressByName = new(StringComparer.OrdinalIgnoreCase);

            private static void Into(Dictionary<string, Series> map, string key, DateTime time, ParsedEvent e)
            {
                if (!map.TryGetValue(key, out var series)) map[key] = series = new Series();
                series.Add(time, e);
            }

            private static Series Of(Dictionary<string, Series> map, string key) => map.GetValueOrDefault(key) ?? None;

            public void Add(ParsedEvent e)
            {
                var time = At(e);
                var name = Workstation(e) ?? "";
                _all.Add(time, e);
                Into(_byName, name, time, e);
                if (Address(e) is { } address) Into(_byAddress, address, time, e);
                else
                {
                    _noAddress.Add(time, e);
                    Into(_noAddressByName, name, time, e);
                }
            }

            /// <summary>The disjoint groups that hold the failures with the same source as <paramref name="success"/> (the same source where both events name one).</summary>
            public Series[] SameSource(ParsedEvent success)
            {
                var name = Workstation(success);
                if (Address(success) is { } address)
                    return name is null ? [Of(_byAddress, address), _noAddress] : [Of(_byAddress, address), Of(_noAddressByName, ""), Of(_noAddressByName, name)];
                return name is null ? [_all] : [Of(_byName, ""), Of(_byName, name)];
            }
        }

        /// <summary>
        /// A series of wrong passwords for one account and the logon of the same account that ended it. <paramref name="Earlier"/>: the wrong passwords before that series, from the same source,
        /// which no other entry holds.
        /// </summary>
        internal sealed record Entry(ParsedEvent Success, EventFacts.LogonFact Logon, List<ParsedEvent> Failures, List<ParsedEvent> Earlier);

        /// <summary>Who got in after wrong passwords, on one station whose events are in time order. The alerts, the scenarios and the logons to check all take it from here.</summary>
        internal static List<Entry> Entries(IReadOnlyList<ParsedEvent> station)
        {
            var failures = new Dictionary<string, Failures>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in station)
                if (!Untimed(e) && FailedLogons.Is(e) && !FailedLogons.HadRightPassword(e) && FailedLogons.User(e) is { } user)
                {
                    if (!failures.TryGetValue(user, out var list)) failures[user] = list = new Failures();
                    list.Add(e);
                }

            var entries = new List<Entry>();
            var used = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            foreach (var success in failures.Count == 0 ? [] : station)
            {
                if (Untimed(success) || !IsSuccess(success)) continue;
                var logon = EventFacts.Logon(success)!;
                var after = used.GetValueOrDefault(logon.User);
                if (!failures.TryGetValue(logon.User, out var all)) continue;
                var groups = all.SameSource(success);
                var at = At(success);
                // the series ends at most one window before the logon and is at most one window long
                var last = groups.Max(g => g.Last(after, at));
                if (last is not { } end || at - end > FailedLogons.Window) continue;
                var from = end - DateTime.MinValue > FailedLogons.Window ? end - FailedLogons.Window : DateTime.MinValue;
                var parts = groups.Select(g => (Group: g, Place: g.Between(after, from, end))).ToList();
                if (parts.Sum(p => p.Place.End - p.Place.From) < FailedLogons.SameAccount) continue;
                used[logon.User] = at;
                entries.Add(new(success, logon, [.. parts.SelectMany(p => p.Group.Events(p.Place.From, p.Place.End)).OrderBy(At)], [.. parts.SelectMany(p => p.Group.Events(p.Place.Start, p.Place.From)).OrderBy(At)]));
            }
            return entries;
        }

        private static void PasswordsThenLogon(List<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var timed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var untimed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var untimedFailures = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var entered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in station)
            {
                if (FailedLogons.Is(e) && !FailedLogons.HadRightPassword(e) && FailedLogons.User(e) is { } user)
                {
                    if (Untimed(e))
                    {
                        untimed[user] = untimed.GetValueOrDefault(user) + 1;
                        untimedFailures[user] = untimedFailures.GetValueOrDefault(user) + 1;
                    }
                    else timed[user] = timed.GetValueOrDefault(user) + 1;
                }
                else if (IsSuccess(e))
                {
                    var name = EventFacts.Logon(e)!.User;
                    entered.Add(name);
                    if (Untimed(e)) untimed[name] = untimed.GetValueOrDefault(name) + 1;
                }
            }

            var told = new Dictionary<string, MultiEventCorrelationFinding>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Entries(station))
            {
                var judged = FailedLogons.ThenEntered(entry);
                DateTime first = At(entry.Failures[0]), at = At(entry.Success);
                var finding = new MultiEventCorrelationFinding
                {
                    AttackScenario = judged.Title,
                    Severity = judged.Severity,
                    Description = $"{judged.Seen} {FailedLogons.WhoEntered}",
                    MitreTechniqueId = "T1110.001 / T1078",
                    TimeWindow = at - first,
                    InvolvedEventsCount = entry.Failures.Count + 1,
                    FirstEventUtc = first,
                    LastEventUtc = at,
                    ContainmentActionRo = "Propunere: " + char.ToLowerInvariant(FailedLogons.AskTheOwner[0]) + FailedLogons.AskTheOwner[1..]
                };
                findings.Add(finding);
                told[entry.Logon.User] = finding;
            }

            // what could not be put in order is said, never silently left out
            foreach (var (user, count) in untimed)
            {
                var left = $"{RoText.Count(count, "autentificare a acestui cont nu are oră și nu a fost luată în calcul", "autentificări ale acestui cont nu au oră și nu au fost luate în calcul")}.";
                if (told.TryGetValue(user, out var finding)) finding.Description += " " + left;
                else if (entered.Contains(user) && timed.GetValueOrDefault(user) + untimedFailures.GetValueOrDefault(user) >= FailedLogons.SameAccount)
                    findings.Add(new MultiEventCorrelationFinding
                    {
                        AttackScenario = "Autentificări fără oră: ordinea lor nu a putut fi verificată",
                        Severity = "Low",
                        Description = $"Contul „{EventFacts.Shown(user, 120)}” are autentificări eșuate (Security 4625) și reușite (Security 4624). {left} " +
                                      "De aceea nu se poate spune dacă parole greșite au fost urmate de o autentificare reușită.",
                        MitreTechniqueId = "T1110.001",
                        InvolvedEventsCount = count,
                        ContainmentActionRo = "Propunere: verificați în jurnalul original orele acestor evenimente."
                    });
            }
        }

        /// <summary>The index of the first event, in time order, after <paramref name="time"/>.</summary>
        private static int FirstAfter(IReadOnlyList<ParsedEvent> events, DateTime time)
        {
            int low = 0, high = events.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (At(events[middle]) <= time) low = middle + 1; else high = middle;
            }
            return low;
        }

        internal static string? Address(ParsedEvent e)
        {
            var a = EventFacts.Field(e, "IpAddress", "Source Network Address");
            if (a?.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase) is true) a = a[7..];
            return a == "::1" ? "127.0.0.1" : a;
        }

        internal static string? Workstation(ParsedEvent e) => EventFacts.Field(e, "WorkstationName", "Workstation Name");

        private static void BackupsRemoved(IEnumerable<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var hits = new List<(ParsedEvent Event, EventJudgement Judgement)>();
            foreach (var e in station)
                if ((EventFacts.Process(e) is not null || EventFacts.Script(e) is not null) && EventRules.Judge(e) is { Technique: "T1490" } judged)
                    hits.Add((e, judged));
            if (hits.Count == 0) return;

            var strongest = hits.MaxBy(h => h.Judgement.Rank).Judgement;
            var dated = hits.Where(h => !Untimed(h.Event)).Select(h => At(h.Event)).ToList();   // already in time order
            var (first, last) = dated.Count > 0 ? (dated[0], dated[^1]) : (default(DateTime), default(DateTime));
            int undated = hits.Count - dated.Count;
            findings.Add(new MultiEventCorrelationFinding
            {
                AttackScenario = strongest.Title,
                Severity = strongest.Severity,
                Description = strongest.Explanation + (hits.Count > 1 ? $" Comenzi de acest fel găsite pe aceeași stație: {RoText.Number(hits.Count)}." : "") +
                              (undated > 0 ? $" {RoText.Count(undated, "comandă nu are oră în jurnal și nu intră în intervalul arătat", "comenzi nu au oră în jurnal și nu intră în intervalul arătat")}." : ""),
                MitreTechniqueId = "T1490",
                TimeWindow = last - first,
                InvolvedEventsCount = hits.Count,
                FirstEventUtc = first,
                LastEventUtc = last,
                ContainmentActionRo = "Propunere: aflați cine a dat comanda și dacă mai există copiile de siguranță. Dacă nu este o operație cunoscută, luați în calcul deconectarea stației de la rețea și copierea memoriei înainte de repornire."
            });
        }

        /// <summary>A person logged on through the network at most a minute before the event, on the same station. Without a time on either, "before" is unknown.</summary>
        private static ParsedEvent? LogonBefore(IReadOnlyList<ParsedEvent> logons, ParsedEvent e) =>
            !Untimed(e) && FirstAfter(logons, At(e)) is > 0 and var n && At(e) - At(logons[n - 1]) <= ServiceAfterLogon ? logons[n - 1] : null;

        private static bool IsNetworkLogon(ParsedEvent e) => e.EventId == 4624 && EventFacts.Logon(e) is { Type: 3, IsPerson: true };

        /// <summary>A service whose program is on a share, installed right after a network logon, is High: the judgement of the event alone, raised by what came before it.</summary>
        /// <param name="last">The last network logon of each station: all that a service among the events after these can follow.</param>
        public static Func<ParsedEvent, EventJudgement, EventJudgement> RaiseAfterNetworkLogon(IEnumerable<ParsedEvent> events, out List<ParsedEvent> last)
        {
            var logons = events.Where(e => !Untimed(e) && IsNetworkLogon(e)).OrderBy(At).GroupBy(e => e.MachineName ?? "", StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            last = logons.Values.Select(there => there[^1]).ToList();
            return (e, judged) => judged.Rank < 3 && EventFacts.Service(e) is { } service && EventRules.RunsFromShare(service.Command) && logons.TryGetValue(e.MachineName ?? "", out var there) && LogonBefore(there, e) is { } logon
                ? judged with { Severity = "High", Seen = $"{judged.Seen} Cu cel mult un minut înainte, contul „{EventFacts.Shown(EventFacts.Logon(logon)!.User, 120)}” s-a autentificat prin rețea (Security 4624, tip 3)." }
                : judged;
        }

        private static void ServiceAfterNetworkLogon(List<ParsedEvent> station, List<MultiEventCorrelationFinding> findings)
        {
            var logons = station.Where(e => !Untimed(e) && IsNetworkLogon(e)).ToList();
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
