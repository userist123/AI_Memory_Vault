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

        /// <summary>Failed logons kept for <see cref="FailureWindow"/>: (station, source address) → (account, time). Per station and per source, never global.</summary>
        private readonly Dictionary<string, List<(string? User, DateTime Utc)>> _failures = new(StringComparer.OrdinalIgnoreCase);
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
            if (FailedLogons.HadRightPassword(ev)) return null;
            var at = ev.TimeCreated == default ? DateTime.UtcNow : ev.TimeCreated.ToUniversalTime();
            var user = FailedLogons.User(ev);
            var source = FailedLogons.Source(ev);
            var key = $"{ev.MachineName}|{source}";
            if (!_failures.TryGetValue(key, out var list)) _failures[key] = list = new();
            list.RemoveAll(f => at - f.Utc > FailureWindow);
            list.Add((user, at));
            if (_failures.Count > 500)
                foreach (var k in _failures.Where(p => p.Value.Count == 0 || at - p.Value[^1].Utc > FailureWindow).Select(p => p.Key).ToList()) _failures.Remove(k);

            var when = $"în ultimele {RoText.Minutes(FailureWindow.TotalMinutes)}";
            int accounts = list.Where(f => f.User is not null).Select(f => f.User).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (accounts >= SprayAccountsThreshold) return FailedLogons.OnManyAccounts(ev.MachineName ?? "", source, accounts, when).ToIssue(ev);
            if (user is null) return null;   // without a name nothing can be said about „the same account”
            int same = list.Count(f => user.Equals(f.User, StringComparison.OrdinalIgnoreCase));
            return same < SameAccountThreshold ? null : FailedLogons.OnOneAccount(ev.MachineName ?? "", user, source, same, when).ToIssue(ev);
        }
    }
}
