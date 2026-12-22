using System;

namespace LogAnalyzer.Core.Models
{
    public partial class DetectedIssue
    {
        /// <summary>
        /// The last time what the alert reports is seen in the evidence, when its source knows it and the attached events may not reach it (a finding of a case);
        /// null = the attached events say it all.
        /// </summary>
        public DateTime? LastSeenUtc { get; set; }
    }
}
