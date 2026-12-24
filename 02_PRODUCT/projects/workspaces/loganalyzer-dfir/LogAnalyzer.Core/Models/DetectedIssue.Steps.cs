using System.Collections.Generic;

namespace LogAnalyzer.Core.Models
{
    public partial class DetectedIssue
    {
        /// <summary>What to do next, when the alert is a finding of a case: the steps of the finding itself. Empty for an alert made from files, whose steps are in its explanation.</summary>
        public IReadOnlyList<string> RecommendedNextSteps { get; set; } = [];
    }
}
