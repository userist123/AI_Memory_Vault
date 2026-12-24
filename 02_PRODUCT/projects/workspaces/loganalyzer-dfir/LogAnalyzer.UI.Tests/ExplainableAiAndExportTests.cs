using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

        /// <summary>T11-24: one level and not „MODERAT / RIDICAT”; the source of an alert is what it was made from and not its MITRE tactic; the row without points says what it is about.</summary>
        [Fact]
        public void The_level_is_one_word_and_the_source_of_an_alert_is_its_events()
        {
            DetectedIssue Alert(string severity, params int[] events) => new()
            {
                Title = "Alertă", Severity = severity, MitreTacticName = "Defense Evasion", RelatedEvents = events.Select(id => new ParsedEvent { EventId = id }).ToList(),
            };
            var issues = new List<DetectedIssue> { Alert("Critical", 4688, 4688), Alert("Critical", 4625, 4624, 4625), Alert("High", 20109), Alert("High"), Alert("Low", 1, 2, 3, 4, 5), Alert("Low") };
            var assessment = new ExplainableAiRiskEngine().Evaluate(issues, 0, 0, 0, 0);
            Assert.InRange(assessment.TotalScore, 40, 74);
            Assert.Equal("RIDICAT (scor euristic)", assessment.Level);
            Assert.Equal(["regula scorului", "evenimentul 4688", "evenimentele 4624, 4625", "tabelele aduse de colectare", "alertă fără evenimente atașate", "evenimentele 1, 2, 3, 4 și altele", "lista alertelor"],
                assessment.Factors.Select(f => f.EvidenceSource));
            var left = assessment.Factors[^1];
            Assert.Equal((0, "Încă 1 alertă nu intră în scor: se numără cele mai grave 5."), (left.WeightPoints, left.Description));
        }

        /// <summary>T16-5: the table showed 50 points under a score of 55, because the starting points were in no row. Also when nothing was found, and when the score stops at its limit.</summary>
        [Theory]
        [InlineData(0, 0, 0, 0, 0, 5)]
        [InlineData(0, 0, 3, 0, 5, 55)]
        [InlineData(1, 1, 1, 1, 7, 99)]
        [InlineData(9, 9, 9, 9, 9, 99)]
        public void The_points_in_the_table_add_up_to_the_score(int entropy, int masquerading, int night, int yara, int alerts, int score)
        {
            var issues = Enumerable.Range(0, alerts).Select(i => new DetectedIssue { Title = "Alertă " + i, Severity = score == 55 ? "High" : "Critical" });
            var assessment = new ExplainableAiRiskEngine().Evaluate(issues, entropy, masquerading, night, yara);
            Assert.Equal(score, assessment.TotalScore);
            Assert.Equal(score, assessment.Factors.Sum(f => f.WeightPoints));
            Assert.StartsWith("Punct de pornire: 5.", assessment.Factors[0].Description);
            Assert.All(assessment.Factors, f => Assert.False(string.IsNullOrWhiteSpace(f.Category) || string.IsNullOrWhiteSpace(f.EvidenceSource)));
            Assert.Equal(score == 99, assessment.Factors[^1].Category == "Limita scorului");
        }
    }
}
