using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class FileServerAuditEngine
    {
        public List<FileServerAuditFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var findings = new List<FileServerAuditFinding>();
            if (events == null) return findings;

            var list = events.ToList();

            var fileEvents = list.Where(e => (e.EventId == 4663 || e.EventId == 5145 || e.EventId == 4656) && e.Message != null && 
                (e.Message.Contains(".locked", StringComparison.OrdinalIgnoreCase) ||
                 e.Message.Contains(".crypto", StringComparison.OrdinalIgnoreCase) ||
                 e.Message.Contains("Share Name:", StringComparison.OrdinalIgnoreCase) ||
                 e.Message.Contains("Object Name:", StringComparison.OrdinalIgnoreCase))).ToList();

            // 1. Multe accese la nume cu extensii folosite de ransomware
            var lockedEvents = fileEvents.Where(e => e.Message != null && (e.Message.Contains(".locked", StringComparison.OrdinalIgnoreCase) || e.Message.Contains(".crypto", StringComparison.OrdinalIgnoreCase))).ToList();
            if (lockedEvents.Count >= 5)
            {
                findings.Add(new FileServerAuditFinding
                {
                    ActivityType = "Indiciu de Ransomware: multe accese la fișiere .locked / .crypto",
                    Severity = "High",
                    SharePathOrFileName = ShareOrFile(lockedEvents[0]),
                    AccessedBy = UserOf(lockedEvents[0]),
                    ServerHost = lockedEvents[0].MachineName ?? EventFields.Unknown,
                    MitreTechniqueId = "T1486",
                    Description = $"{lockedEvents.Count} evenimente de acces (4663 / 5145 / 4656) la nume cu extensia .locked sau .crypto. Coloanele arată primul eveniment. Evenimentele nu arată dacă fișierele sunt criptate.",
                    RemediationActionRo = "Verificați fișierele și sesiunea contului; dacă sunt criptate, deconectați sesiunea SMB.",
                    Timestamp = lockedEvents.Max(e => e.TimeCreated)
                });
            }

            // 2. Acces pe o cale cu nume sensibil
            var sensitiveEvents = fileEvents.Where(e => e.Message != null && (e.Message.Contains("Confidential", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("salarii", StringComparison.OrdinalIgnoreCase))).ToList();
            foreach (var se in sensitiveEvents)
            {
                findings.Add(new FileServerAuditFinding
                {
                    ActivityType = "Acces pe o cale cu nume sensibil",
                    Severity = "Medium",
                    SharePathOrFileName = ShareOrFile(se),
                    AccessedBy = UserOf(se),
                    ServerHost = se.MachineName ?? EventFields.Unknown,
                    MitreTechniqueId = "T1039",
                    Description = $"Acces înregistrat (EID {se.EventId}) pe o cale care conține „Confidential” sau „salarii”. Aplicația nu știe dacă accesul era permis.",
                    RemediationActionRo = "Verificați permisiunile NTFS și apartenența la grupul de acces.",
                    Timestamp = se.TimeCreated
                });
            }

            return findings;
        }

        private static string UserOf(ParsedEvent e) => EventFields.Find(e, "SubjectUserName", "TargetUserName", "Account Name", "Caller") ?? EventFields.Unknown;

        private static string ShareOrFile(ParsedEvent e) =>
            EventFields.Find(e, "ObjectName", "Object Name", "File Name") ?? EventFields.Get(e, "ShareName", "Share Name");
    }
}
