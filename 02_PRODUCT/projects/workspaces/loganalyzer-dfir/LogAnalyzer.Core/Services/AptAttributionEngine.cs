using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>An actor for which some of the observed techniques are also reported. Never an attribution, never a score.</summary>
    public class AptActorProfile
    {
        /// <summary>What a screen reader announces for the item (the default was the class name, lab 2026-11-10).</summary>
        public override string ToString() => ActorName;
        public string ActorName { get; set; } = string.Empty;
        /// <summary>The public source: the group number in MITRE ATT&amp;CK (no web address in the product: air-gapped editions).</summary>
        public string Source { get; set; } = string.Empty;
        public List<string> MatchedTechniques { get; set; } = new();
        public string TechniquesText => $"Tehnici raportate public și pentru {ActorName}: {string.Join(", ", MatchedTechniques.Select(AptAttributionEngine.Numbered))}. " +
                                        "Aceleași tehnici sunt folosite de multe alte grupuri și, unele, de administratori: potrivirea nu arată cine a făcut acțiunile din alerte.";
    }

    public class AptAttributionEngine
    {
        /// <summary>
        /// The application's own selection of groups and techniques. Every pair stands in the published data of ATT&amp;CK 20.1 (checked 2026-12-22), for the group itself or for a
        /// campaign attributed to it; a pair is added only after it was looked up there, and P5AttributionHonestyTests holds the same list.
        /// </summary>
        public static readonly IReadOnlyList<(string Name, string Id, string Techniques)> KnownActors =
        [
            ("APT29", "G0016", "T1059.001 T1547.001 T1562.001 T1027 T1053.005"),
            ("APT28", "G0007", "T1059.001 T1003.001 T1070.001 T1110"),
            ("Sandworm Team", "G0034", "T1490 T1059.001 T1562.001 T1003.001"),
            ("Volt Typhoon", "G1017", "T1059.001 T1078 T1021 T1003.001"),
            ("Scattered Spider", "G1015", "T1621 T1078.004 T1556 T1562.001 T1059.001"),
        ];

        /// <summary>With fewer techniques in common almost any incident would point at a group.</summary>
        public const int LeastTechniques = 3;

        /// <summary>ATT&amp;CK 19 gave two of the techniques new numbers; the group pages carry the new ones, the alerts of this application the old ones.</summary>
        internal static string Numbered(string technique) => technique switch { "T1562.001" => "T1562.001 (din versiunea 19: T1685)", "T1070.001" => "T1070.001 (din versiunea 19: T1685.005)", _ => technique };

        /// <summary>
        /// Groups for which at least <see cref="LeastTechniques"/> of the observed techniques are reported. Counted are the alerts that need checking (Medium and above); with no
        /// High or Critical one among them nothing is compared: everyday administration shares techniques with every group.
        /// </summary>
        public List<AptActorProfile> EvaluateAttribution(IEnumerable<DetectedIssue> issues)
        {
            var alerts = (issues ?? []).Where(i => !i.IsTestAlert && i.Severity is "Critical" or "High" or "Medium").ToList();   // test alerts are not observations
            if (!alerts.Any(i => i.Severity is "Critical" or "High")) return [];
            // an alert may carry several ids ("T1110.001 / T1078")
            var observed = alerts
                .SelectMany(i => System.Text.RegularExpressions.Regex.Matches((i.MitreTechniqueId ?? "").ToUpperInvariant(), @"T\d{4}(\.\d{3})?").Select(m => m.Value))
                .Distinct().ToList();

            return KnownActors
                .Select(a => new AptActorProfile
                {
                    ActorName = a.Name,
                    Source = $"MITRE ATT&CK, pagina grupului {a.Id}",
                    // the listed technique itself, or one of its sub-techniques: a parent observed does not prove a sub-technique
                    MatchedTechniques = a.Techniques.Split(' ').Where(t => observed.Any(o => o == t || o.StartsWith(t + ".", StringComparison.Ordinal))).ToList(),
                })
                .Where(a => a.MatchedTechniques.Count >= LeastTechniques)
                .OrderByDescending(a => a.MatchedTechniques.Count).ThenBy(a => a.ActorName, StringComparer.Ordinal)
                .ToList();
        }
    }
}
