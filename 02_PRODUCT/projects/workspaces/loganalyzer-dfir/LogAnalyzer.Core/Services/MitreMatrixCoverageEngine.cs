using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class MitreMatrixCoverageEngine
    {
        private static readonly List<(string TacticId, string TacticName, List<(string Id, string Name)> Techs)> _matrixDef = new()
        {
            ("TA0001", "Initial Access", new List<(string, string)>
            {
                ("T1190", "Exploit Public-Facing App"),
                ("T1566", "Phishing"),
                ("T1078", "Valid Accounts"),
                ("T1133", "External Remote Services"),
                ("T1091", "Replication Through Removable Media"),
                ("T1200", "Hardware Additions")
            }),
            ("TA0002", "Execution", new List<(string, string)>
            {
                ("T1059", "Command and Scripting"),
                ("T1204", "User Execution"),
                ("T1047", "WMI Execution"),
                ("T1569", "System Services")
            }),
            ("TA0003", "Persistence", new List<(string, string)>
            {
                ("T1547", "Boot/Logon Autostart"),
                ("T1053", "Scheduled Task/Job"),
                ("T1136", "Create Account"),
                ("T1505", "Server Software (Web Shell)")
            }),
            ("TA0004", "Privilege Escalation", new List<(string, string)>
            {
                ("T1068", "Exploitation for PrivEsc"),
                ("T1548", "Abuse Elevation Control (UAC)"),
                ("T1134", "Access Token Manipulation"),
                ("T1078.002", "Domain Accounts")
            }),
            ("TA0005", "Defense Evasion", new List<(string, string)>
            {
                ("T1070", "Indicator Removal on Host"),
                ("T1027", "Obfuscated Files/Info"),
                ("T1036", "Masquerading"),
                ("T1218", "System Binary Proxy (LOLBAS)")
            }),
            ("TA0006", "Credential Access", new List<(string, string)>
            {
                ("T1003", "OS Credential Dumping (LSASS)"),
                ("T1110", "Brute Force"),
                ("T1558", "Steal/Forge Kerberos Tickets"),
                ("T1555", "Credentials from Password Stores")
            }),
            ("TA0007", "Discovery", new List<(string, string)>
            {
                ("T1087", "Account Discovery"),
                ("T1083", "File and Directory Discovery"),
                ("T1082", "System Info Discovery"),
                ("T1018", "Remote System Discovery")
            }),
            ("TA0008", "Lateral Movement", new List<(string, string)>
            {
                ("T1021", "Remote Services (RDP/SMB)"),
                ("T1570", "Lateral Tool Transfer"),
                ("T1550", "Use Alternate Auth Material (PtH)"),
                ("T1563", "Remote Service Session Hijacking")
            }),
            ("TA0009", "Collection", new List<(string, string)>
            {
                ("T1005", "Data from Local System"),
                ("T1114", "Email Collection"),
                ("T1560", "Archive Collected Data"),
                ("T1074", "Data Staged")
            }),
            ("TA0011", "Command and Control", new List<(string, string)>
            {
                ("T1071", "Application Layer Protocol"),
                ("T1573", "Encrypted Channel"),
                ("T1105", "Ingress Tool Transfer"),
                ("T1095", "Non-Application Layer Protocol"),
                ("T1219", "Remote Access Tools")
            }),
            ("TA0010", "Exfiltration", new List<(string, string)>
            {
                ("T1041", "Exfiltration Over C2"),
                ("T1048", "Exfiltration Over Alternative Protocol"),
                ("T1567", "Exfiltration Over Web Service"),
                ("T1052", "Exfiltration Over Physical Medium")
            }),
            ("TA0040", "Impact", new List<(string, string)>
            {
                ("T1486", "Data Encrypted for Impact (Ransomware)"),
                ("T1489", "Service Stop"),
                ("T1490", "Inhibit System Recovery (VSS Delete)")
            })
        };

        /// <param name="ruleTechniques">The technique ids of the rules really loaded (tags attack.tXXXX); null = the catalog is not available, so no coverage is stated.</param>
        public MitreMatrixHeatmap GenerateHeatmap(IEnumerable<DetectedIssue> detectedIssues, IReadOnlyCollection<string>? ruleTechniques = null)
        {
            var heatmap = new MitreMatrixHeatmap();
            var observed = (detectedIssues ?? Enumerable.Empty<DetectedIssue>())
                .Where(i => !i.IsTestAlert && !string.IsNullOrWhiteSpace(i.MitreTechniqueId))
                // a correlated alert carries more than one technique („T1110.001 / T1078”): it counts for each of them
                .SelectMany(i => i.MitreTechniqueId.Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(id => (Id: id.ToUpperInvariant(), Issue: i)))
                .GroupBy(x => x.Id, x => x.Issue)
                .ToDictionary(g => g.Key, g => g.Distinct().ToList());
            var placed = new HashSet<string>();

            // a cell counts its own id and its sub-techniques; an alert for the parent is not evidence for one sub-technique
            static bool Under(string id, string cell) => id.Equals(cell, StringComparison.OrdinalIgnoreCase) || id.StartsWith(cell + ".", StringComparison.OrdinalIgnoreCase);

            MitreTechniqueCell Cell(string tacticId, string tacticName, string id, string name, List<DetectedIssue> alerts) => new()
            {
                TacticId = tacticId, TacticName = tacticName, TechniqueId = id, TechniqueName = WithNumbers(name, id, alerts), Issues = alerts, DetectedCount = alerts.Count,
                IsCoveredByRules = ruleTechniques is null ? null : ruleTechniques.Any(r => Under(r, id)),
            };

            foreach (var colDef in _matrixDef)
            {
                var col = new MitreTacticColumn { TacticId = colDef.TacticId, TacticName = RomanianTactic(colDef.TacticName), TotalTechniques = colDef.Techs.Count };
                foreach (var tech in colDef.Techs)
                {
                    var keys = observed.Keys.Where(k => Under(k, tech.Id)).ToList();
                    placed.UnionWith(keys);
                    col.Techniques.Add(Cell(colDef.TacticId, col.TacticName, tech.Id, tech.Name, keys.SelectMany(k => observed[k]).Distinct().ToList()));
                }
                col.DetectedTechniquesCount = col.Techniques.Count(t => t.IsDetected);
                col.CoveragePercentage = ruleTechniques is null ? null : Math.Round(100.0 * col.Techniques.Count(t => t.IsCoveredByRules == true) / col.Techniques.Count, 1);
                heatmap.Columns.Add(col);
            }

            int cells = heatmap.Columns.Sum(c => c.Techniques.Count);
            heatmap.MatrixTechniques = cells;
            heatmap.CoveredTechniques = ruleTechniques is null ? null : heatmap.Columns.Sum(c => c.Techniques.Count(t => t.IsCoveredByRules == true));
            heatmap.OverallVisibilityCoverage = heatmap.CoveredTechniques is { } covered ? Math.Round(100.0 * covered / cells, 1) : null;

            // detections outside the listed techniques are shown, never dropped
            var others = observed.Keys.Where(k => !placed.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (others.Count > 0)
            {
                var col = new MitreTacticColumn { TacticId = "", TacticName = "Alte tehnici detectate", TotalTechniques = others.Count, DetectedTechniquesCount = others.Count };
                foreach (var id in others) col.Techniques.Add(Cell("", col.TacticName, id, "Tehnică din afara listei matricei", observed[id]));
                heatmap.Columns.Add(col);
            }

            heatmap.TotalObservedTechniques = heatmap.Columns.Sum(c => c.DetectedTechniquesCount);
            return heatmap;
        }

        // a revoked number, of the cell or of an alert counted in it, is said with the number used today
        private static string WithNumbers(string name, string id, List<DetectedIssue> alerts)
        {
            var note = Dfir.Analysis.AttackNumbers.Note(alerts.SelectMany(a => a.MitreTechniqueId.Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Prepend(id)
                .Where(t => t.Equals(id, StringComparison.OrdinalIgnoreCase) || t.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)));
            return note.Length == 0 ? name : $"{name}\n{note}";
        }

        private static string RomanianTactic(string tactic) => tactic switch
        {
            "Initial Access" => "Acces inițial", "Execution" => "Execuție", "Persistence" => "Persistență",
            "Privilege Escalation" => "Escaladarea privilegiilor", "Defense Evasion" => "Evitarea apărării",
            "Credential Access" => "Accesul la credențiale", "Discovery" => "Descoperire", "Lateral Movement" => "Mișcare laterală",
            "Collection" => "Colectarea datelor", "Command and Control" => "Comandă și control", "Exfiltration" => "Exfiltrare", _ => tactic,
        };
    }
}
