using System;
using System.Collections.Generic;

namespace LogAnalyzer.Core.Models
{
    public class AttackStorylineNode
    {
        public int StageIndex { get; set; }
        public string StageName { get; set; } = string.Empty; // ex: "Initial Access", "Execution", "Persistence"
        public string StageIcon { get; set; } = string.Empty;
        public string TechniqueId { get; set; } = string.Empty; // ex: "T1110"
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string TargetHost { get; set; } = string.Empty;
        public string Severity { get; set; } = "High";
        public string SeverityColor { get; set; } = "#A84B0C" /* Registru theme token High */;
        /// <summary>UTC time of the earliest event of the stage; null = no alert of the stage has a time.</summary>
        public DateTime? Timestamp { get; set; }
        /// <summary>UTC time of the latest event of the stage.</summary>
        public DateTime? LastTimestamp { get; set; }
        /// <summary>Every alert grouped in this stage, earliest first.</summary>
        public List<DetectedIssue> Issues { get; set; } = new();
        public int UndatedCount { get; set; }

        public string TimeText => Timestamp is not { } first ? "fără oră"
            : LastTimestamp is { } last && last > first ? $"{Utc(first)} – {Utc(last)} UTC" : $"{Utc(first)} UTC";

        public string CountText => (Issues.Count == 1 ? "1 alertă" : $"{Issues.Count} alerte, se arată prima") + (UndatedCount > 0 && Timestamp is not null ? $"; fără oră: {UndatedCount}" : "");

        private static string Utc(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    public class AttackStoryline
    {
        public string IncidentTitle { get; set; } = "Etape posibile ale unui atac (corelare automată, nevalidată)";
        public string OverallSummary { get; set; } = string.Empty;
        public int TotalStagesDetected { get; set; }
        public string RiskLevel { get; set; } = "CRITIC";
        public List<AttackStorylineNode> Nodes { get; set; } = new();
    }
}
