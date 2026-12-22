using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The files and shares named by Security 4663 (a right was used), 4656 (a handle was asked for) and 5145 (a client asked for a file of a share). Judged are the path, the
    /// access mask and the account of the event; letters elsewhere in its message mean nothing.
    /// </summary>
    public class FileServerAuditEngine
    {
        private static readonly string[] RansomwareExtensions = [".locked", ".crypto"];
        private const int LeastFiles = 5;
        private static readonly TimeSpan ShortTime = TimeSpan.FromMinutes(10);

        // the Romanian spelling with diacritics is found too
        private static readonly string[] SensitiveNames = ["Confidential", "salarii"];

        public List<FileServerAuditFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var findings = new List<FileServerAuditFinding>();
            if (events == null) return findings;

            var uses = events.Where(e => e.EventId is 4663 or 5145 or 4656)
                .Select(e => (Event: e, File: EventFacts.FileUsed(e))).Where(u => u.File is not null)
                .Select(u => new Use(u.Event.TimeCreated, u.Event.EventId, u.File!, EventFacts.Actor(u.Event) ?? EventFields.Unknown, string.IsNullOrWhiteSpace(u.Event.MachineName) ? EventFields.Unknown : u.Event.MachineName))
                .ToList();

            // 1. Multe fișiere diferite cu o extensie folosită de ransomware, scrise sau redenumite într-un timp scurt de același cont
            foreach (var g in uses.Where(u => u.EventId != 4656 && u.File.Changes && Extension(u.File.Path) is not null).GroupBy(u => (u.Server, u.Account)))
            {
                var busiest = EventSeries.Busiest(g.Select(u => (u.Time, u.File.Path)), ShortTime);
                if (busiest.Names < LeastFiles) continue;
                var extensions = string.Join(" / ", g.Select(u => Extension(u.File.Path)!).Distinct().Order());
                var files = g.Select(u => u.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                findings.Add(new FileServerAuditFinding
                {
                    ActivityType = $"Indiciu de Ransomware: scriere sau redenumire cerută pe multe fișiere {extensions}",
                    Severity = "High",
                    SharePathOrFileName = FirstOf(files),
                    AccessedBy = g.Key.Account,
                    ServerHost = g.Key.Server,
                    MitreTechniqueId = "T1486",
                    Description = $"Contul {g.Key.Account} a cerut scriere, redenumire sau ștergere pe {RoText.Count(busiest.Names, "fișier diferit", "fișiere diferite")} cu extensia {extensions} în cel mult {RoText.Minutes((int)ShortTime.TotalMinutes)} "
                        + $"({EventTimeText.Utc(busiest.From)} – {EventTimeText.Utc(busiest.To)}); în toate evenimentele analizate: {RoText.Count(files.Count, "fișier", "fișiere")}. "
                        + "Calea și dreptul cerut sunt citite din evenimentele 4663 / 5145 (câmpul AccessMask). Evenimentele nu arată dacă fișierele sunt criptate.",
                    RemediationActionRo = "Verificați dacă fișierele se mai deschid și ce program le-a scris (câmpul ProcessName din evenimentul 4663). Dacă sunt criptate, întrerupeți conexiunea contului la server și păstrați jurnalele.",
                    Timestamp = g.Max(u => u.Time)
                });
            }

            // 2. Acces pe o cale cu nume sensibil: un rând pentru fiecare cont, fără acuzație
            foreach (var g in uses.Where(u => IsSensitive(u.File.Path)).GroupBy(u => (u.Server, u.Account)))
            {
                var paths = g.OrderBy(u => u.Time).Select(u => u.File.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var ids = string.Join(" / ", g.Select(u => u.EventId).Distinct().Order());
                findings.Add(new FileServerAuditFinding
                {
                    ActivityType = "Acces pe o cale cu nume sensibil",
                    Severity = "Info",
                    SharePathOrFileName = FirstOf(paths),
                    AccessedBy = g.Key.Account,
                    ServerHost = g.Key.Server,
                    Description = $"{RoText.Count(g.Count(), "eveniment", "evenimente")} de acces (EID {ids}) de la contul {g.Key.Account} pe {RoText.CountFem(paths.Count, "cale", "căi diferite")} cu „Confidential” sau „salarii” în nume, "
                        + $"între {EventTimeText.Utc(g.Min(u => u.Time))} și {EventTimeText.Utc(g.Max(u => u.Time))}. "
                        + (g.Any(u => u.EventId != 4663) ? "Evenimentele 4656 și 5145 arată accesul cerut, nu neapărat acordat. " : "") + "Aplicația nu știe dacă accesul era permis.",
                    RemediationActionRo = "Dacă accesul nu ține de atribuțiile titularului, verificați permisiunile folderului și grupurile care dau accesul.",
                    Timestamp = g.Max(u => u.Time)
                });
            }

            return findings;
        }

        private sealed record Use(DateTime Time, int EventId, EventFacts.FileUse File, string Account, string Server);

        /// <summary>The end of the file's name, when it is one of the extensions looked for.</summary>
        private static string? Extension(string path)
        {
            var name = EventFacts.FileName(path);
            return RansomwareExtensions.FirstOrDefault(x => name.Length > x.Length && name.EndsWith(x, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsSensitive(string path) =>
            SensitiveNames.Any(n => CultureInfo.InvariantCulture.CompareInfo.IndexOf(path, n, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

        private static string FirstOf(List<string> paths) => EventFacts.Shown(paths[0]) + (paths.Count > 1 ? $" (și încă {RoText.Number(paths.Count - 1)})" : "");
    }
}
