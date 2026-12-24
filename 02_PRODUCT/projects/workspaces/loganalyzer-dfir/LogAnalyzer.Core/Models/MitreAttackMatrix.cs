using System;
using System.Collections.Generic;

namespace LogAnalyzer.Core.Models
{
    public class MitreTechniqueCell
    {
        public string TacticId { get; set; } = string.Empty;
        public string TacticName { get; set; } = string.Empty;
        public string TechniqueId { get; set; } = string.Empty;
        public string TechniqueName { get; set; } = string.Empty;
        public int DetectedCount { get; set; } = 0;
        public bool IsDetected => DetectedCount > 0;
        /// <summary>Null when the rule catalog is not available.</summary>
        public bool? IsCoveredByRules { get; set; }
        /// <summary>The alerts counted in this cell.</summary>
        public List<DetectedIssue> Issues { get; set; } = new();
        public string CountText => DetectedCount == 0 ? "" : DetectedCount == 1 ? "1 alertă" : $"{DetectedCount} alerte";
        public string CoverageText => IsCoveredByRules switch { true => "are regulă încărcată", false => "fără regulă încărcată", _ => "acoperire necunoscută" };
        public string TooltipText => $"{TechniqueId}: {TechniqueName}\nAlerte: {DetectedCount}\n{CoverageText}";
        public override string ToString() => $"{TechniqueId} {TechniqueName} · {TacticName}" + (IsDetected ? $" · {CountText}" : "");
    }

    public class MitreTacticColumn
    {
        public string TacticId { get; set; } = string.Empty;
        public string TacticName { get; set; } = string.Empty;
        public int TotalTechniques { get; set; }
        public int DetectedTechniquesCount { get; set; }
        public double? CoveragePercentage { get; set; }
        public List<MitreTechniqueCell> Techniques { get; set; } = new();
    }

    public class MitreMatrixHeatmap
    {
        public List<MitreTacticColumn> Columns { get; set; } = new();
        public int TotalObservedTechniques { get; set; }
        public int MatrixTechniques { get; set; }
        public int? CoveredTechniques { get; set; }
        /// <summary>Share of the matrix techniques with at least one loaded rule; null when the catalog is not available.</summary>
        public double? OverallVisibilityCoverage { get; set; }
    }
}
