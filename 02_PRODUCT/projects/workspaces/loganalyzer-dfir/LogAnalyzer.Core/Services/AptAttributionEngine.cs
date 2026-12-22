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
        public string TechniquesText => $"Tehnici raportate public și pentru {ActorName}: {string.Join(", ", MatchedTechniques)}";
    }

    public class AptAttributionEngine
    {
        // The technique lists are the application's own selection and were not re-checked against the linked pages; the page says so.
        private static readonly (string Name, string Id, string Techniques)[] KnownActors =
        [
            ("APT29", "G0016", "T1059.001 T1547.001 T1562.001 T1027 T1053.005 T1071.004"),
            ("APT28", "G0007", "T1059.001 T1003.001 T1070.001 T1110 T1071.004 T1548.002"),
            ("Lazarus Group", "G0032", "T1059.001 T1003.001 T1490 T1548.002 T1136.001 T1053.005"),
            ("Sandworm Team", "G0034", "T1070.001 T1490 T1059.001 T1562.001 T1543.003 T1003.001"),
            ("Volt Typhoon", "G1017", "T1059.001 T1078 T1021 T1071.004 T1547.001 T1003.001"),
            ("Scattered Spider", "G1015", "T1621 T1078.004 T1556 T1562.001 T1059.001 T1071.004")
        ];

        public List<AptActorProfile> EvaluateAttribution(IEnumerable<DetectedIssue> issues)
        {
            // an alert may carry several ids ("T1110.001 / T1078"); test alerts are not observations
            var observed = (issues ?? []).Where(i => !i.IsTestAlert)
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
                .Where(a => a.MatchedTechniques.Count > 0)
                .OrderByDescending(a => a.MatchedTechniques.Count).ThenBy(a => a.ActorName, StringComparer.Ordinal)
                .ToList();
        }
    }
}
