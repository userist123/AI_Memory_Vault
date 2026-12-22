using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class AttackStorylineEngine
    {
        /// <summary>The alerts of one stage with a known time; default: the events attached to the alert (never <c>CreatedAt</c>, the time of the analysis).</summary>
        private static (DateTime? First, DateTime? Last) EventTimes(DetectedIssue issue)
        {
            var t = (issue.RelatedEvents ?? new()).Where(e => e.TimeCreated != default).Select(e => e.TimeCreated.ToUniversalTime()).ToList();
            return t.Count == 0 ? (null, null) : (t.Min(), t.Max());
        }

        private sealed record Stage(string Name, string[] Techniques, string[] Words, string Narrative);

        private static readonly Stage[] Stages =
        {
            new("Acces inițial (Initial Access)", new[] { "T1190", "T1110", "T1133" }, new[] { "Brute Force", "Autentificare" }, "Punct de intrare"),
            new("Execuție (Execution)", new[] { "T1059", "T1204", "T1047" }, new[] { "PowerShell", "Execuție", "Entropie" }, "Execuție"),
            new("Persistență (Persistence)", new[] { "T1547", "T1053", "T1136", "T1543" }, new[] { "Persistență", "Run", "Serviciu", "Sarcină" }, "Persistență"),
            new("Escaladarea privilegiilor (Privilege Escalation)", new[] { "T1548", "T1068", "T1098" }, new[] { "Privilegii", "Masquerading", "UAC", "Kernel" }, "Escaladare de privilegii"),
            new("Evitarea apărării (Defense Evasion)", new[] { "T1070", "T1562", "T1036" }, new[] { "șters", "Defender", "Evaziune", "Excludere" }, "Evitarea apărării"),
            new("Accesul la credențiale (Credential Access)", new[] { "T1003", "T1555" }, new[] { "Mimikatz", "WDigest", "Parole", "LSASS" }, "Accesul la credențiale"),
            new("Impact și comandă-control (Impact / C2)", new[] { "T1490", "T1486", "T1071" }, new[] { "Ransomware", "Shadow", "C2", "Cobalt" }, "Impact"),
        };

        public AttackStoryline GenerateStoryline(IEnumerable<DetectedIssue> issues, Func<DetectedIssue, (DateTime? First, DateTime? Last)>? times = null)
        {
            times ??= EventTimes;
            var storyline = new AttackStoryline();
            // Evaluation 2026-11-05: low / informational alerts ("Serviciul de jurnalizare s-a oprit la oprirea sistemului (normal)") were placed
            // as attack stages; only high and critical alerts, never test alerts, take part in the grouping.
            var issueList = (issues ?? Enumerable.Empty<DetectedIssue>()).Where(i => !i.IsTestAlert && (i.Severity is "High" or "Critical")).ToList();

            if (issueList.Count == 0)
            {
                storyline.IncidentTitle = "Nicio etapă de atac grupată";
                storyline.OverallSummary = "Nu există alerte ridicate sau critice de grupat pe etape. Aceasta nu dovedește că nu a avut loc un atac.";
                storyline.RiskLevel = "NEDETERMINAT";
                return storyline;
            }

            var found = new List<(Stage Stage, AttackStorylineNode Node)>();
            foreach (var stage in Stages)
            {
                var matching = issueList
                    .Where(i => stage.Techniques.Any(t => (i.MitreTechniqueId ?? "").StartsWith(t, StringComparison.OrdinalIgnoreCase)) || stage.Words.Any(i.Title.Contains))
                    .Select(i => (Issue: i, Time: times(i)))
                    .OrderBy(x => x.Time.First ?? DateTime.MaxValue).ToList();
                if (matching.Count == 0) continue;

                var head = matching[0].Issue;
                var severity = matching.Any(x => x.Issue.Severity == "Critical") ? "Critical" : "High";
                found.Add((stage, new AttackStorylineNode
                {
                    StageName = stage.Name,
                    TechniqueId = head.MitreTechniqueId ?? "",
                    Title = head.Title,
                    Description = head.Explanation,
                    Severity = severity,
                    SeverityColor = GetSeverityColor(severity),
                    Timestamp = matching[0].Time.First,
                    LastTimestamp = matching.Max(x => x.Time.Last),
                    Issues = matching.Select(x => x.Issue).ToList(),
                    UndatedCount = matching.Count(x => x.Time.First is null),
                }));
            }

            // the order in which things happened: by the first event of each stage; stages without a time go last
            found = found.OrderBy(f => f.Node.Timestamp is null).ThenBy(f => f.Node.Timestamp).ToList();
            for (int i = 0; i < found.Count; i++)
            {
                found[i].Node.StageIndex = i + 1;
                found[i].Node.StageName = $"{i + 1}. {found[i].Node.StageName}";
            }
            var nodes = found.Select(f => f.Node).ToList();
            storyline.Nodes = nodes;
            storyline.TotalStagesDetected = nodes.Count;

            var sb = new StringBuilder();
            sb.AppendLine($"Corelarea automată a găsit alerte ridicate sau critice pentru {nodes.Count} etape ale lanțului de atac (Cyber Kill Chain). Este o grupare după tipul alertelor, nu o reconstituire verificată a unui atac: fiecare etapă se confirmă pe probe.");
            foreach (var f in found) sb.AppendLine($"• {f.Stage.Narrative}: {f.Node.Title} ({f.Node.TimeText}).");

            storyline.OverallSummary = sb.ToString();
            // the shown level is the highest severity among the grouped alerts, not a score made from the number of stages
            storyline.RiskLevel = nodes.Any(n => n.Severity == "Critical") ? "CRITIC" : "RIDICAT";

            return storyline;
        }

        private string GetSeverityColor(string severity) => severity switch
        {
            "Critical" => "#A3201C" /* Registru theme token Critical */,
            "High" => "#A84B0C" /* Registru theme token High */,
            "Medium" => "#7A5D00" /* Registru theme token Medium */,
            _ => "#285F7E" /* Registru theme token Low */
        };
    }
}
