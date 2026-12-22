using System;
using System.Collections.Generic;
using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    public class ExplainableAiAndExportTests
    {
        [Fact]
        public void ExplainableAiRiskEngine_ComputesWeightedScoreAndFactors()
        {
            var engine = new ExplainableAiRiskEngine();
            var issues = new List<DetectedIssue>
            {
                new DetectedIssue
                {
                    Title = "Test Kerberoasting",
                    Severity = "High",
                    MitreTechniqueId = "T1558.003",
                    Explanation = "RC4 encryption requested in TGS ticket."
                }
            };

            var assessment = engine.Evaluate(issues, highEntropyCount: 2, masqueradingCount: 1, offHoursCount: 1, yaraMatchesCount: 1);

            Assert.NotNull(assessment);
            Assert.True(assessment.TotalScore > 0 && assessment.TotalScore <= 100);
            Assert.NotEmpty(assessment.Factors);
            Assert.Contains(assessment.Factors, f => f.MitreTechniqueId == "T1027");
            Assert.Contains(assessment.Factors, f => f.MitreTechniqueId == "T1036.003");
            Assert.False(string.IsNullOrWhiteSpace(assessment.ExecutiveSummaryRo));
        }
    }
}
