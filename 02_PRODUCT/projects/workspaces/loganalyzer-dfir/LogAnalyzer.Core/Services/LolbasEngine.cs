using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class LolbasFinding
    {
        public string BinaryName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Severity { get; set; } = "Medium";
        public string CommandLine { get; set; } = string.Empty;
        public string ParentProcess { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string MitreTechniqueId { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// The starts of Windows programs that attackers also use. The start of such a program is not a finding: the shared rules (<see cref="EventRules"/>) must recognise
    /// its command line, or the program that started a console. The judgement is theirs, so that this list and the alerts never tell the same event in two ways.
    /// </summary>
    public class LolbasEngine
    {
        private static readonly string[] Programs =
            ["certutil.exe", "bitsadmin.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "wmic.exe", "cscript.exe", "wscript.exe", "installutil.exe", "msiexec.exe", "csc.exe", "vssadmin.exe", "hh.exe"];

        public List<LolbasFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var results = new List<LolbasFinding>();
            if (events == null) return results;

            foreach (var ev in events)
            {
                if (ev.EventId != 4688 && ev.EventId != 1) continue;
                if (EventFacts.Process(ev) is not { } start || !start.Command.Is(Programs) && !EventRules.IsConsoleFromServer(start)) continue;
                if (EventRules.Judge(ev) is not { } hit) continue;
                results.Add(new LolbasFinding
                {
                    BinaryName = start.Command.Program.ToLowerInvariant(), Category = hit.Title, Severity = hit.Severity, MitreTechniqueId = hit.Technique, Description = hit.Explanation,
                    CommandLine = EventFacts.Shown(start.Command.Text), ParentProcess = EventFacts.FileName(start.ParentImage).ToLowerInvariant(), Timestamp = ev.TimeCreated,
                });
            }

            return results;
        }
    }
}
