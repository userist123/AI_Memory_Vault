using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class DnsAuditEngine
    {
        public List<DnsAuditFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var findings = new List<DnsAuditFinding>();
            if (events == null) return findings;

            var list = events.ToList();

            // the audit channel Microsoft-Windows-DNSServer/Audit: zones and records; 256..280 are query events of the analytic log
            var dnsEvents = list.Where(e => e.EventId is 513 or 515 or 516 or 519 or 520
                && (e.ProviderName ?? "").Contains("DNSServer", StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var e in dnsEvents)
            {
                string findingType = e.EventId switch
                {
                    513 => "Ștergere zonă DNS",
                    515 => "Creare înregistrare DNS",
                    516 => "Ștergere înregistrare DNS",
                    519 => "Creare înregistrare DNS (actualizare dinamică)",
                    _ => "Ștergere înregistrare DNS (actualizare dinamică)",
                };
                string name = EventFields.Get(e, "NAME", "QueryName", "RecordName", "Record Name", "Node");

                findings.Add(new DnsAuditFinding
                {
                    FindingType = findingType,
                    Severity = "Medium",
                    RecordName = name,
                    ZoneName = EventFields.Get(e, "Zone", "ZoneName", "Zone Name", "Zone"),
                    MitreTechniqueId = "T1071.004",
                    Description = $"Operațiune DNS înregistrată în jurnalul de audit (EID {e.EventId}): {findingType}; înregistrare: {name}.",
                    RemediationActionRo = "Verificați dacă modificarea a fost cerută și autorizată.",
                    Timestamp = e.TimeCreated
                });
            }

            return findings;
        }
    }
}
