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
    /// The starts of Windows programs that attackers also use. The start of such a program is not a finding: its command line must be one the shared rules
    /// (<see cref="EventRules"/>) recognise. Besides those: regsvr32 told to run a script from a network address or through scrobj.dll, and a console started by
    /// an Office program or a web or database server, both by the whole file name.
    /// </summary>
    public class LolbasEngine
    {
        private static readonly string[] Programs =
            ["certutil.exe", "bitsadmin.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "wmic.exe", "cscript.exe", "wscript.exe", "installutil.exe", "msiexec.exe", "csc.exe", "vssadmin.exe", "hh.exe"];

        private static readonly string[] Parents = ["w3wp.exe", "sqlservr.exe", "winword.exe", "excel.exe", "powerpnt.exe", "outlook.exe", "httpd.exe", "nginx.exe"];
        private static readonly string[] Consoles = ["cmd.exe", "powershell.exe", "pwsh.exe", "whoami.exe"];

        public List<LolbasFinding> Analyze(IEnumerable<ParsedEvent> events)
        {
            var results = new List<LolbasFinding>();
            if (events == null) return results;

            foreach (var ev in events)
            {
                if (ev.EventId != 4688 && ev.EventId != 1) continue;
                if (EventFacts.Process(ev) is not { } start) continue;
                var parent = EventFacts.FileName(start.ParentImage).ToLowerInvariant();
                LolbasFinding Found(string category, string severity, string technique, string description) => new()
                {
                    BinaryName = start.Command.Program.ToLowerInvariant(), Category = category, Severity = severity, MitreTechniqueId = technique, Description = description,
                    CommandLine = EventFacts.Shown(start.Command.Text), ParentProcess = parent, Timestamp = ev.TimeCreated,
                };

                if (start.Command.Is(Programs))
                {
                    if (EventRules.Judge(ev) is { } hit) results.Add(Found(hit.Title, hit.Severity, hit.Technique, hit.Explanation));
                    else if (RemoteScriptlet(start.Command) is { } severity)
                        results.Add(Found("regsvr32 pornit ca să ruleze un script (scrobj.dll)", severity, "T1218.010",
                            $"{EventRules.On(ev)} a pornit regsvr32 cu un script dat prin opțiunea /i. Comanda: „{EventFacts.Shown(start.Command.Text)}”. " +
                            "Înregistrarea obișnuită a unei biblioteci nu are nevoie de aceasta. Evenimentul nu arată ce face scriptul: verificați adresa sau fișierul."));
                }

                if (Parents.Contains(parent, StringComparer.OrdinalIgnoreCase) && start.Command.Is(Consoles))
                    results.Add(Found("Consolă de comandă pornită de un program Office sau de un server", "High", "T1059",
                        $"{EventRules.On(ev)} programul {parent} a pornit {start.Command.Program}{EventRules.By(ev)} ({start.Where}). " +
                        "Așa arată un document sau o pagină de server care rulează comenzi, dar și unele macrocomenzi, suplimente și lucrări de administrare: verificați linia de comandă."));
            }

            return results;
        }

        /// <summary>regsvr32 with a script in /i: High when it comes from a network address, Medium when scrobj.dll runs a local one; null otherwise.</summary>
        private static string? RemoteScriptlet(CommandFact c)
        {
            if (!c.Is("regsvr32.exe") || c.Option("i") is not { Length: > 0 } script) return null;
            if (script.Contains("://", StringComparison.Ordinal)) return "High";
            return c.Args.Any(a => EventFacts.FileName(a).Equals("scrobj.dll", StringComparison.OrdinalIgnoreCase) || EventFacts.FileName(a).Equals("scrobj", StringComparison.OrdinalIgnoreCase)) ? "Medium" : null;
        }
    }
}
