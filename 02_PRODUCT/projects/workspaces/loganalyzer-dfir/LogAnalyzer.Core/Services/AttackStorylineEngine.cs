using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Puts each high or critical alert in one stage of an attack: the tactic its rule names, else the tactic of its technique. The words of a title decide nothing („Masquerading” once made one alert
    /// into two stages), and what has no stage is named after the stages, never dropped.
    /// </summary>
    public class AttackStorylineEngine
    {
        /// <summary>The alerts of one stage with a known time; default: the events attached to the alert (never <c>CreatedAt</c>, the time of the analysis).</summary>
        private static (DateTime? First, DateTime? Last) EventTimes(DetectedIssue issue)
        {
            var t = (issue.RelatedEvents ?? new()).Where(e => e.TimeCreated != default).Select(e => e.TimeCreated.ToUniversalTime()).ToList();
            return t.Count == 0 ? (null, null) : (t.Min(), t.Max());
        }

        /// <param name="Techniques">MITRE ATT&amp;CK techniques, without the number of the sub-technique. One that serves several tactics stands where an analyst looks for it first.</param>
        private sealed record Stage(string Tactic, string Techniques)
        {
            public string Name { get; } = RoLabels.Category(Tactic);
        }

        private static readonly Stage[] Stages =
        [
            new("Initial Access", "T1078 T1091 T1133 T1189 T1190 T1195 T1199 T1200 T1566"),
            new("Execution", "T1047 T1059 T1106 T1129 T1203 T1204 T1569"),
            new("Persistence", "T1037 T1053 T1098 T1136 T1137 T1197 T1505 T1542 T1543 T1546 T1547 T1554 T1574"),
            new("Privilege Escalation", "T1068 T1134 T1548 T1611"),
            new("Defense Evasion", "T1006 T1014 T1027 T1036 T1055 T1070 T1112 T1127 T1140 T1202 T1207 T1218 T1222 T1484 T1497 T1553 T1562 T1564 T1599 T1620"),
            new("Credential Access", "T1003 T1040 T1056 T1110 T1187 T1212 T1539 T1552 T1555 T1556 T1557 T1558 T1606 T1621 T1649"),
            new("Discovery", "T1007 T1012 T1016 T1018 T1033 T1046 T1049 T1057 T1069 T1082 T1083 T1087 T1124 T1135 T1201 T1482 T1518"),
            new("Lateral Movement", "T1021 T1072 T1210 T1534 T1550 T1563 T1570"),
            new("Collection", "T1005 T1025 T1039 T1074 T1113 T1114 T1115 T1119 T1123 T1125 T1213 T1560"),
            new("Command and Control", "T1001 T1008 T1071 T1090 T1095 T1102 T1104 T1105 T1132 T1219 T1568 T1571 T1572 T1573"),
            new("Exfiltration", "T1011 T1020 T1029 T1030 T1041 T1048 T1052 T1537 T1567"),
            new("Impact", "T1485 T1486 T1489 T1490 T1491 T1495 T1496 T1498 T1499 T1529 T1531 T1561 T1565"),
        ];

        private static readonly Dictionary<string, Stage> ByTechnique =
            Stages.SelectMany(s => s.Techniques.Split(' ').Select(t => (Id: t, Stage: s))).ToDictionary(x => x.Id, x => x.Stage, StringComparer.OrdinalIgnoreCase);

        /// <summary>Categories of the case findings that tell how a station is set up or used, not what somebody did to it; a technique on such a finding says what the setting would allow.</summary>
        private static readonly HashSet<string> NotAStep =
            new(new[] { "Configurație", "Control gap", "Air-gap integrity", "Removable media" }.Select(RoLabels.Category), StringComparer.OrdinalIgnoreCase);

        private static Stage? StageOf(DetectedIssue issue)
        {
            var category = RoLabels.Category((issue.MitreTacticName ?? "").Trim());
            if (NotAStep.Contains(category)) return null;
            // „Comandă și control / Exfiltrare” stands with the first of the two
            if (category.Length > 0 && Stages.FirstOrDefault(s => category.StartsWith(s.Name, StringComparison.OrdinalIgnoreCase)) is { } named) return named;
            // a correlated alert carries more than one technique („T1110.001 / T1078”)
            return (issue.MitreTechniqueId ?? "").Split(['/', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => ByTechnique.GetValueOrDefault(id.Split('.')[0])).FirstOrDefault(s => s is not null);
        }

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

            var staged = issueList.Select(i => (Issue: i, Stage: StageOf(i))).ToList();
            var elsewhere = staged.Where(x => x.Stage is null).Select(x => x.Issue.Title).ToList();
            var found = new List<(Stage Stage, AttackStorylineNode Node)>();
            foreach (var stage in Stages)
            {
                var matching = staged.Where(x => x.Stage == stage)
                    .Select(x => (x.Issue, Time: times(x.Issue)))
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
            if (nodes.Count > 0)
            {
                int alerts = nodes.Sum(n => n.Issues.Count);
                sb.AppendLine($"Corelarea automată a așezat {RoText.CountFem(alerts, "alertă ridicată sau critică", "alerte ridicate sau critice")} {(nodes.Count == 1 ? "într-o etapă a unui atac" : $"în {RoText.Count(nodes.Count, "etapă", "etape")} ale unui atac")}, după tacticile MITRE ATT&CK. " +
                              "Este o grupare după felul alertelor, nu o reconstituire verificată a unui atac: fiecare etapă se confirmă pe probe.");
                foreach (var f in found)
                    sb.AppendLine($"• {f.Stage.Name}: {f.Node.Title}{(f.Node.Issues.Count > 1 ? $", prima din {RoText.Count(f.Node.Issues.Count, "alertă", "alerte")}" : "")} ({f.Node.TimeText}).");
            }
            else sb.AppendLine("Nicio alertă ridicată sau critică nu s-a putut așeza într-o etapă. Aceasta nu dovedește că nu a avut loc un atac.");
            if (elsewhere.Count > 0)
                sb.AppendLine($"{RoText.Capitalize(RoText.CountFem(elsewhere.Count, "alertă ridicată sau critică nu ține", "alerte ridicate sau critice nu țin"))} de o etapă a unui atac (de exemplu o setare a stației) și {(elsewhere.Count == 1 ? "rămâne" : "rămân")} în lista de alerte: " +
                              $"{string.Join("; ", elsewhere.Take(10))}{(elsewhere.Count > 10 ? $" și încă {RoText.Number(elsewhere.Count - 10)}" : "")}.");

            storyline.OverallSummary = sb.ToString().TrimEnd();
            // the shown level is the highest severity among the grouped alerts, not a score made from the number of stages
            storyline.RiskLevel = nodes.Any(n => n.Severity == "Critical") ? "CRITIC" : nodes.Count > 0 ? "RIDICAT" : "NEDETERMINAT";
            if (nodes.Count == 0) storyline.IncidentTitle = "Nicio etapă de atac grupată";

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
