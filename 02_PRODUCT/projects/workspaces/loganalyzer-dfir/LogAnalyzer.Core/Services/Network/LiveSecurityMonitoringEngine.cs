using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;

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
        public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);
        public const int SameAccountThreshold = 5, SprayAccountsThreshold = 10;

        /// <summary>
        /// Why Windows refused a logon whose password was right: password expired or to be changed, account disabled or expired, wrong hours, wrong station, logon type not
        /// granted. Such refusals (a service with an expired password makes thousands) are not guessed passwords.
        /// </summary>
        private static readonly HashSet<string> NotAWrongPassword = new(StringComparer.OrdinalIgnoreCase)
            { "0xc0000071", "0xc0000224", "0xc0000072", "0xc0000193", "0xc000006f", "0xc0000070", "0xc000015b" };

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
            if (ev.EventId == 4625 && EventFacts.From(ev, "Security") && TrackFailedLogon(ev) is { } failure) return failure;
            // The test of the alert path: its message is all it carries, so this is the one rule that reads the message. It is labelled so it cannot be mistaken for a real detection.
            if ((ev.Message ?? "").Contains("simulare dfir", StringComparison.OrdinalIgnoreCase))
                return new DetectedIssue
                {
                    Title = TestAlertTitle,
                    Severity = "High",
                    MitreTechniqueId = "T1059.001",
                    MitreTacticName = "Execution",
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
            // Status is the general reason (0xC000006D), SubStatus the exact one
            if (NotAWrongPassword.Contains(EventFacts.Field(ev, "SubStatus", "Sub Status") ?? "") || NotAWrongPassword.Contains(EventFacts.Field(ev, "Status", "Status") ?? "")) return null;
            var at = ev.TimeCreated == default ? DateTime.UtcNow : ev.TimeCreated.ToUniversalTime();
            var user = EventFacts.Field(ev, "TargetUserName", "Account Name", "Account For Which Logon Failed");
            var source = EventFacts.Field(ev, "IpAddress", "Source Network Address") ?? EventFacts.Field(ev, "WorkstationName", "Workstation Name") ?? "(sursă necunoscută)";
            var key = $"{ev.MachineName}|{source}";
            if (!_failures.TryGetValue(key, out var list)) _failures[key] = list = new();
            list.RemoveAll(f => at - f.Utc > FailureWindow);
            list.Add((user, at));
            if (_failures.Count > 500)
                foreach (var k in _failures.Where(p => p.Value.Count == 0 || at - p.Value[^1].Utc > FailureWindow).Select(p => p.Key).ToList()) _failures.Remove(k);

            DetectedIssue Alert(string title, string severity, string technique, string text) => new()
            {
                Title = title, Severity = severity, MitreTechniqueId = technique, MitreTacticName = "Credential Access", Explanation = text,
                CreatedAt = EventTimeText.ToUtc(ev.TimeCreated), RelatedEvents = new List<ParsedEvent> { ev }
            };

            int accounts = list.Where(f => f.User is not null).Select(f => f.User).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (accounts >= SprayAccountsThreshold)
                return Alert("Autentificări eșuate pe multe conturi, din aceeași sursă", "High", "T1110.003",
                    $"Din sursa {source}, pe [{ev.MachineName}], s-au încercat fără succes {accounts} conturi diferite în ultimele {FailureWindow.TotalMinutes:0} minute (Security 4625). " +
                    "Așa arată încercarea acelorași parole pe multe conturi; la fel arată însă și un server prin care se conectează mulți utilizatori. " +
                    "Verificați ce calculator este sursa și dacă vreunul din conturi a reușit apoi să intre (eveniment 4624).");
            if (user is null) return null;   // without a name nothing can be said about „the same account”
            int same = list.Count(f => user.Equals(f.User, StringComparison.OrdinalIgnoreCase));
            if (same < SameAccountThreshold) return null;
            // lab 2026-11-10: PowerShell Direct from the Hyper-V host leaves failed logons for this placeholder account inside the virtual machine;
            // the alert stays (someone administers the machine from the host), but as a low one that says what it is
            if (user.Equals(PowerShellDirectAccount, StringComparison.OrdinalIgnoreCase))
                return Alert("Conexiuni PowerShell Direct de pe gazda Hyper-V", "Low", "T1110.001",
                    $"Contul tehnic {user} a primit {same} autentificări eșuate pe [{ev.MachineName}] în ultimele {FailureWindow.TotalMinutes:0} minute. " +
                    "Nu este un cont real și nu este o parolă ghicită: fiecare conexiune PowerShell Direct făcută de pe gazda Hyper-V lasă o astfel de urmă în mașina virtuală. " +
                    "Verificați cine administrează gazda și dacă aceste conexiuni erau așteptate.");
            return Alert("Autentificări eșuate repetate pentru același cont", "Medium", "T1110.001",
                $"Contul {user} a primit {same} autentificări eșuate din sursa {source} pe [{ev.MachineName}] în ultimele {FailureWindow.TotalMinutes:0} minute (Security 4625). " +
                "Poate fi un utilizator care și-a uitat parola, un program care o mai folosește pe cea veche sau cineva care o ghicește. Întrebați titularul contului; dacă nu a fost el, tratați ca incident.");
        }

        internal const string PowerShellDirectAccount = "?<PSDirectVMLegacy>";
    }
}
