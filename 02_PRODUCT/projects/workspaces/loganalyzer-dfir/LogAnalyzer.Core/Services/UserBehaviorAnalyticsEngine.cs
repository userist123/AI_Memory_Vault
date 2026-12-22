using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;

namespace LogAnalyzer.Core.Services
{
    public class UserBehaviorAnalyticsEngine
    {
        private static readonly HashSet<string> IgnoredSystemAccounts = new(StringComparer.OrdinalIgnoreCase)
        {
            "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "ANONYMOUS LOGON",
            "DWM-1", "DWM-2", "DWM-3", "UMFD-0", "UMFD-1", "UMFD-2", "-"
        };

        /// <param name="workingHours">Working hours from the procedure profile; <c>null</c> = not defined yet. Off-hours logons are context either way, never a High finding.</param>
        public List<UbaAnomalyItem> Evaluate(IEnumerable<ParsedEvent> events, WorkingHours? workingHours = null)
        {
            var anomalies = new List<UbaAnomalyItem>();
            if (events == null) return anomalies;

            var list = events.ToList();

            // 1. Autentificări în afara orelor (context, nu penalizare) - Agregat per Utilizator. Fără program de lucru definit se
            //    listează intervalul nocturn 23:00 - 06:00 ca informație, fără a-l considera o abatere.
            var offHoursLogons = list.Where(e => e.EventId == 4624 &&
                (workingHours is null ? Local(e).Hour >= 23 || Local(e).Hour < 6 : !workingHours.Contains(TimeOnly.FromDateTime(Local(e))))).ToList();
            string hoursNote = workingHours is null
                ? "Context, neevaluat: programul de lucru nu este definit (intervalul 23:00-06:00 este doar informație)."
                : $"Comparație cu programul de lucru al profilului ({workingHours.Describe()}); nu este o penalizare automată.";
            var validOffHours = offHoursLogons
                .Select(e => new { Event = e, User = ExtractTargetUser(e.Message) })
                .Where(x => IsRealUser(x.User))
                .GroupBy(x => x.User);

            foreach (var g in validOffHours)
            {
                var first = g.Min(x => x.Event.TimeCreated);
                var last = g.Max(x => x.Event.TimeCreated);
                anomalies.Add(new UbaAnomalyItem
                {
                    Username = g.Key,
                    Workstation = g.First().Event.MachineName ?? EventFields.Unknown,
                    AnomalyType = "Conectare în afara orelor de lucru (context)",
                    Severity = "Info",
                    RiskWeight = 0.0,
                    Description = $"Utilizatorul {g.Key} a înregistrat {g.Count()} autentificări în afara orelor între {EventTimeText.Utc(first)} și {EventTimeText.Utc(last)}. {hoursNote}",
                    Timestamp = last
                });
            }

            // 2. Detectare sesiuni concurente pe mai multe stații în interval scurt
            var logonsByUser = list.Where(e => e.EventId == 4624)
                .Select(e => new { Event = e, User = ExtractTargetUser(e.Message) })
                .Where(x => IsRealUser(x.User))
                .GroupBy(x => x.User);

            foreach (var userGroup in logonsByUser)
            {
                var userEvents = userGroup.Select(x => x.Event).OrderBy(e => e.TimeCreated).ToList();
                for (int i = 0; i < userEvents.Count - 1; i++)
                {
                    var e1 = userEvents[i];
                    var e2 = userEvents[i + 1];
                    if (!string.Equals(e1.MachineName, e2.MachineName, StringComparison.OrdinalIgnoreCase) &&
                        (e2.TimeCreated - e1.TimeCreated).TotalMinutes < 15)
                    {
                        anomalies.Add(new UbaAnomalyItem
                        {
                            Username = userGroup.Key,
                            Workstation = $"{e1.MachineName}, {e2.MachineName}",
                            AnomalyType = "Conectări pe două stații la interval scurt",
                            Severity = "Medium",
                            RiskWeight = 90.0,
                            Description = $"Contul {userGroup.Key} are conectări reușite (EID 4624) pe {e1.MachineName} și pe {e2.MachineName} la {Math.Round((e2.TimeCreated - e1.TimeCreated).TotalMinutes, 1)} minute distanță. Aceasta poate fi activitate normală.",
                            Timestamp = e2.TimeCreated
                        });
                        break;
                    }
                }
            }

            // 3. Detectare rafală de autentificări eșuate urmate de succes imediat (Brute-Force Compromise)
            var failedLogons = list.Where(e => e.EventId == 4625)
                .Select(e => new { Event = e, User = ExtractTargetUser(e.Message) })
                .Where(x => IsRealUser(x.User))
                .GroupBy(x => x.User);

            var successLogons = list.Where(e => e.EventId == 4624)
                .Select(e => new { Event = e, User = ExtractTargetUser(e.Message) })
                .Where(x => IsRealUser(x.User))
                .ToList();

            foreach (var userGroup in failedLogons)
            {
                if (userGroup.Count() >= 3)
                {
                    var lastFail = userGroup.Max(x => x.Event.TimeCreated);
                    var subsequentSuccess = successLogons.FirstOrDefault(s => s.User == userGroup.Key && s.Event.TimeCreated >= lastFail && (s.Event.TimeCreated - lastFail).TotalMinutes <= 5);

                    if (subsequentSuccess != null)
                    {
                        anomalies.Add(new UbaAnomalyItem
                        {
                            Username = userGroup.Key,
                            Workstation = subsequentSuccess.Event.MachineName ?? EventFields.Unknown,
                            AnomalyType = "Conectare reușită după mai multe eșecuri",
                            Severity = "High",
                            RiskWeight = 95.0,
                            Description = $"Contul {userGroup.Key} are {userGroup.Count()} conectări eșuate (EID 4625) în datele analizate, ultima la {EventTimeText.Utc(lastFail)}, și o conectare reușită la {EventTimeText.Utc(subsequentSuccess.Event.TimeCreated)}. Verificați dacă a fost ghicită parola.",
                            Timestamp = subsequentSuccess.Event.TimeCreated
                        });
                    }
                }
            }

            return anomalies;
        }

        /// <summary>Working hours are local hours: the event's instant in this computer's time zone.</summary>
        private static DateTime Local(ParsedEvent e) => EventTimeText.ToUtc(e.TimeCreated).ToLocalTime();

        private static bool IsRealUser(string? user)
        {
            if (string.IsNullOrEmpty(user)) return false;
            if (user.EndsWith("$") || IgnoredSystemAccounts.Contains(user)) return false;
            return true;
        }

        private static string ExtractTargetUser(string? message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;

            // 1. Căutare prioritară în TargetUserName (specific evenimentelor EID 4624/4625)
            var match = Regex.Match(message, @"TargetUserName:\s*([^\r\n\t]+)", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                var u = match.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(u) && !u.Equals("-")) return u;
            }

            // 2. Căutare în secțiunea 'New Logon:' sau 'Target Account:'
            int newLogonIdx = message.IndexOf("New Logon:", StringComparison.OrdinalIgnoreCase);
            if (newLogonIdx >= 0)
            {
                var sub = message.Substring(newLogonIdx);
                var subMatch = Regex.Match(sub, @"Account Name:\s*([^\r\n\t]+)", RegexOptions.IgnoreCase);
                if (subMatch.Success)
                {
                    var u = subMatch.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(u) && !u.Equals("-")) return u;
                }
            }

            // 3. Fallback pe 'Account Name:'
            var generalMatch = Regex.Match(message, @"Account Name:\s*([^\r\n\t]+)", RegexOptions.IgnoreCase);
            if (generalMatch.Success)
            {
                var u = generalMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(u) && !u.Equals("-")) return u;
            }

            return string.Empty;
        }
    }
}
