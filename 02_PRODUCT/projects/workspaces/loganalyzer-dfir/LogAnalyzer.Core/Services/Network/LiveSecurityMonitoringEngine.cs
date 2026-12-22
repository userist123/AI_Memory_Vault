using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services.Network
{
    /// <summary>
    /// The live alerts: one new event at a time, judged by <see cref="EventRules"/> on its named fields (never on words in its message), plus the failed logons, which count
    /// only as a series. An event that does not carry the fields a rule needs raises nothing.
    /// </summary>
    public class LiveSecurityMonitoringEngine
    {
        public const string TestAlertTitle = "[Test — nu este o alertă reală] Mesaj de test al căii de alertare";

        /// <summary>Approved accounts and maintenance windows from the procedure profile (WP15a); <c>null</c> = no profile, log clears stay NotAssessed.</summary>
        public LogMaintenancePolicy? MaintenancePolicy { get; set; }

        /// <summary>Failed logons kept for <see cref="FailureWindow"/>, by station and source address, never global.</summary>
        private readonly Dictionary<string, Failures> _failures = new(StringComparer.OrdinalIgnoreCase);
        private const int LeastSources = 500;
        private int _cleanAt = LeastSources;
        public static readonly TimeSpan FailureWindow = FailedLogons.Window;
        public const int SameAccountThreshold = FailedLogons.SameAccount, SprayAccountsThreshold = FailedLogons.ManyAccounts;

        /// <summary>A named field of the event's XML (EventData/UserData), or null.</summary>
        public static string? Field(string? xml, string name) => EventFields.Xml(xml, name);

        /// <summary>
        /// Evaluează în memorie un eveniment nou sosit în timp real și returnează o alertă dacă câmpurile lui se potrivesc cu o regulă.
        /// </summary>
        public DetectedIssue? EvaluateLiveEvent(ParsedEvent ev)
        {
            var issue = Evaluate(ev);
            if (issue is not null && issue.Plain.Length == 0) issue.Plain = LivePlain.Tell(issue, ev, TimeZoneInfo.Local);
            return issue;
        }

        private DetectedIssue? Evaluate(ParsedEvent ev)
        {
            if (ev == null) return null;
            if (EventRules.Judge(ev, MaintenancePolicy) is { } judged) return judged.ToIssue(ev);
            if (FailedLogons.Is(ev) && TrackFailedLogon(ev) is { } failure) return failure;
            // The test of the alert path: its message is all it carries, so this is the one rule that reads the message. It is labelled so it cannot be mistaken for a real detection.
            if ((ev.Message ?? "").Contains("simulare dfir", StringComparison.OrdinalIgnoreCase))
                return new DetectedIssue
                {
                    Title = TestAlertTitle,
                    Severity = "High",
                    MitreTechniqueId = "T1059.001",
                    MitreTacticName = EventRules.TacticOf("T1059.001"),
                    Explanation = $"Alertă de test, nu o detecție reală. Mesajul de test primit de pe [{ev.MachineName}] a declanșat calea de alertare; nu indică vreo activitate malițioasă.",
                    IsTestAlert = true,
                    CreatedAt = EventTimeText.ToUtc(ev.TimeCreated),
                    RelatedEvents = new List<ParsedEvent> { ev }
                };
            return null;
        }

        /// <summary>Failed logons (4625): the same account (T1110.001) or many accounts from the same source (T1110.003).</summary>
        private DetectedIssue? TrackFailedLogon(ParsedEvent ev)
        {
            bool locked = FailedLogons.IsLocked(ev);
            if (!locked && FailedLogons.HadRightPassword(ev)) return null;
            var at = ev.TimeCreated == default ? DateTime.UtcNow : ev.TimeCreated.ToUniversalTime();
            var user = FailedLogons.User(ev);
            var source = FailedLogons.Source(ev);
            var key = $"{ev.MachineName}|{source}";
            var failures = Counted(key, at);
            if (locked && user is null) return null;
            // a refusal on a locked account continues a guessing only after a wrong password for it, from this source; the others are counted apart
            bool apart = locked && !failures.WrongBefore(user!, at);
            if (apart) failures = Counted(key + "|locked", at);
            failures.Add(user, at, locked);
            if (_failures.Count > _cleanAt)
            {
                foreach (var k in _failures.Where(p => at - p.Value.Newest > FailureWindow).Select(p => p.Key).ToList()) _failures.Remove(k);
                _cleanAt = Math.Max(LeastSources, 2 * _failures.Count);   // with many sources at once, not every event reads them all
            }

            var when = $"în ultimele {RoText.Minutes(FailureWindow.TotalMinutes)}";
            if (apart) return failures.Accounts >= SprayAccountsThreshold ? FailedLogons.OnLockedAccounts(ev.MachineName ?? "", source, failures.Accounts, when).ToIssue(ev) : null;
            if (failures.Accounts >= SprayAccountsThreshold) return FailedLogons.OnManyAccounts(ev.MachineName ?? "", source, failures.Accounts, when).ToIssue(ev);
            if (user is null) return null;   // without a name nothing can be said about „the same account”
            return failures.Of(user) is >= SameAccountThreshold and var same ? FailedLogons.OnOneAccount(ev.MachineName ?? "", user, source, same, when, failures.LockedOf(user)).ToIssue(ev) : null;
        }

        private Failures Counted(string key, DateTime at)
        {
            var kept = Kept(key);
            // came late, or the clock of the station was set back: apart from the newer ones
            return kept.Newest - at > FailureWindow ? Kept(key + "|late") : kept;
        }

        private Failures Kept(string key) => _failures.TryGetValue(key, out var kept) ? kept : _failures[key] = new();

        /// <summary>
        /// The failed logons of one source on one station, in the <see cref="FailureWindow"/> that ends with the newest. The counts are kept as the failures come and go: an attack
        /// brings hundreds a second, and they are judged between two refreshes of the window.
        /// </summary>
        private sealed class Failures
        {
            private readonly PriorityQueue<(string? User, bool Locked), DateTime> _kept = new();   // the oldest leaves first, in whatever order they came
            private readonly Dictionary<string, int> _perAccount = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, int> _locked = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, DateTime> _lastWrong = new(StringComparer.OrdinalIgnoreCase);

            public DateTime Newest { get; private set; }
            public int Accounts => _perAccount.Count;
            public int Of(string user) => _perAccount.GetValueOrDefault(user);

            public int LockedOf(string user) => _locked.GetValueOrDefault(user);
            public bool WrongBefore(string user, DateTime at) => _lastWrong.TryGetValue(user, out var wrong) && at >= wrong && at - wrong <= FailureWindow;

            public void Add(string? user, DateTime at, bool locked)
            {
                if (Newest - at > FailureWindow)   // the clock was set back: what was counted before says nothing about now
                {
                    _kept.Clear();
                    _perAccount.Clear();
                    _locked.Clear();
                    _lastWrong.Clear();
                    Newest = at;
                }
                if (at > Newest) Newest = at;
                _kept.Enqueue((user, locked), at);
                if (user is not null)
                {
                    _perAccount[user] = Of(user) + 1;
                    if (locked) _locked[user] = LockedOf(user) + 1;
                    else if (!_lastWrong.TryGetValue(user, out var last) || at > last) _lastWrong[user] = at;
                }
                while (_kept.TryPeek(out var gone, out var time) && Newest - time > FailureWindow)
                {
                    _kept.Dequeue();
                    if (gone.User is null) continue;
                    if (gone.Locked) _locked[gone.User]--;
                    if (--_perAccount[gone.User] == 0)
                    {
                        _perAccount.Remove(gone.User);
                        _locked.Remove(gone.User);
                        _lastWrong.Remove(gone.User);
                    }
                }
            }
        }
    }
}
