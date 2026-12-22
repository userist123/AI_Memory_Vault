using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Engines;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>WP1b: a cleared log is not "Critical / intentional" by itself, and the hour of a logon is context, not a penalty.</summary>
    public class LogClearLifecycleLegacyEngineTests
    {
        private static ParsedEvent Ev(int id, string msg = "", int hour = 12) => new()
        {
            EventId = id, MachineName = "SRV-01", Message = msg, TimeCreated = new DateTime(2026, 9, 19, hour, 0, 0, DateTimeKind.Utc),
            ProviderName = id == 4688 ? "Microsoft-Windows-Security-Auditing" : "Microsoft-Windows-Eventlog",
        };

        [Theory]
        [InlineData(1102)]
        [InlineData(104)]
        public void AnalysisEngine_clear_is_Medium_needs_verification_and_does_not_claim_intent(int id)
        {
            var issue = Assert.Single(new AnalysisEngine().AnalyzeEvents([Ev(id)]));
            Assert.Equal("Medium", issue.Severity);
            Assert.Contains("necesită verificare", issue.Explanation);
            Assert.DoesNotContain("intenționat", issue.Title + issue.Explanation, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("indicator puternic", issue.Explanation);
        }

        [Theory]
        [InlineData(1102, "")]
        [InlineData(104, "")]
        [InlineData(4688, "Process CommandLine: wevtutil cl Security")]
        public void LiveMonitoring_clear_is_Medium_never_Critical_and_does_not_claim_intent(int id, string msg)
        {
            var alert = new LiveSecurityMonitoringEngine().EvaluateLiveEvent(Ev(id, msg));
            Assert.NotNull(alert);
            Assert.Equal("Medium", alert!.Severity);
            Assert.Equal("T1070.001", alert.MitreTechniqueId);
            Assert.DoesNotContain("intenționat", alert.Title + alert.Explanation, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("CRITICĂ", alert.Title);
            Assert.Contains("necesită verificare", alert.Explanation);
        }

        [Fact]
        public void A_104_names_the_log_that_was_cleared_not_the_System_log_it_is_written_in()
        {
            // lab VM 2026-11-06: wevtutil cl "Windows PowerShell" was reported as "System golit"
            var ev = Ev(104);
            // the full record as EventRecord.ToXml() gives it: <System><Channel>System</Channel> comes first (review round 1)
            ev.XmlData = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-Eventlog'/><EventID>104</EventID>" +
                         "<Channel>System</Channel><Computer>WS-01</Computer></System><UserData><LogFileCleared><SubjectUserName>it.admin</SubjectUserName><SubjectDomainName>LAB</SubjectDomainName>" +
                         "<Channel>Windows PowerShell</Channel><BackupPath></BackupPath></LogFileCleared></UserData></Event>";
            var live = new LiveSecurityMonitoringEngine().EvaluateLiveEvent(ev)!;
            Assert.Contains("(Windows PowerShell)", live.Explanation);
            Assert.DoesNotContain("(System)", live.Explanation);
            Assert.Contains("Windows PowerShell", Assert.Single(new AnalysisEngine().AnalyzeEvents([ev])).Explanation);
            Assert.Equal("Security", LogClearAssessment.ClearedChannel(1102, null));
            Assert.Equal("", LogClearAssessment.ClearedChannel(104, null));
            Assert.Equal("Medium: x", new LogAnalyzer.Core.Models.DetectedIssue { Severity = "Medium", Title = "x" }.ToString());
        }

        [Fact]
        public void Sigma_event_log_cleared_rule_is_Medium()
        {
            var engine = new SigmaRuleEngine();
            var issue = Assert.Single(engine.EvaluateEvents([Ev(1102)]), i => i.MitreTechniqueId == "T1070.001");
            Assert.Equal("Medium", issue.Severity);
            Assert.DoesNotContain("intenționat", issue.Explanation, StringComparison.OrdinalIgnoreCase);
            var rule = engine.Rules.Single(r => r.MitreTechnique == "T1070.001");
            Assert.Equal("Medium", rule.Severity);
            Assert.Contains("level: medium", rule.YamlContent);
        }

        [Fact]
        public void Legacy_engines_use_the_shared_classifier_severity()
        {
            var shared = LogClearAssessment.Assess([new LogClearEvent("Security", DateTimeOffset.UtcNow, "")], null, [])[0].Severity.ToString();
            Assert.Equal(shared, new AnalysisEngine().AnalyzeEvents([Ev(1102)]).Single().Severity);
        }

        [Fact]
        public void ExplainableRisk_off_hours_logons_add_no_points_and_are_shown_as_context()
        {
            var engine = new ExplainableAiRiskEngine();
            var baseline = engine.Evaluate([], 0, 0, 0, 0);
            var night = engine.Evaluate([], 0, 0, 7, 0);
            Assert.Equal(baseline.TotalScore, night.TotalScore);
            var factor = Assert.Single(night.Factors, f => f.Category.Contains("Off-Hours"));
            Assert.Equal(0, factor.WeightPoints);
            Assert.Contains("neevaluat: programul de lucru nu este definit", factor.Description);
            Assert.DoesNotContain(baseline.Factors, f => f.Category.Contains("Off-Hours"));
        }

        [Fact]
        public void ExplainableRisk_with_working_hours_defined_compares_but_still_does_not_penalise()
        {
            var engine = new ExplainableAiRiskEngine();
            var baseline = engine.Evaluate([], 0, 0, 0, 0);
            var night = engine.Evaluate([], 0, 0, 7, 0, new WorkingHours(new TimeOnly(8, 0), new TimeOnly(18, 0)));
            Assert.Equal(baseline.TotalScore, night.TotalScore);
            var factor = Assert.Single(night.Factors, f => f.Category.Contains("Off-Hours"));
            Assert.Equal(0, factor.WeightPoints);
            Assert.Contains("08:00", factor.Description);
            Assert.DoesNotContain("neevaluat", factor.Description);
        }

        // the hour is the station's own: the engines compare local hours, and the tests also run on a computer that is not on UTC
        private static ParsedEvent Logon(int hour) => new()
        {
            EventId = 4624, MachineName = "WS-01", Message = "TargetUserName: bob", TimeCreated = new DateTime(2026, 9, 19, hour, 30, 0, DateTimeKind.Local),
        };

        [Fact]
        public void Uba_off_hours_logon_is_Info_context_with_zero_risk()
        {
            var item = Assert.Single(new UserBehaviorAnalyticsEngine().Evaluate([Logon(2), Logon(3)]));
            Assert.Equal("Info", item.Severity);
            Assert.Equal(0.0, item.RiskWeight);
            Assert.Contains("neevaluat: programul de lucru nu este definit", item.Description);
        }

        [Fact]
        public void Uba_with_working_hours_defined_reports_comparison_only()
        {
            var hours = new WorkingHours(new TimeOnly(8, 0), new TimeOnly(18, 0));
            var item = Assert.Single(new UserBehaviorAnalyticsEngine().Evaluate([Logon(2), Logon(12)], hours));
            Assert.Equal("Info", item.Severity);
            Assert.Equal(0.0, item.RiskWeight);
            Assert.Contains("08:00", item.Description);
        }

        [Fact]
        public void Anomaly_engine_night_logon_is_Info_context()
        {
            var issue = Assert.Single(new AnomalyDetectionEngine().DetectAnomalies([Logon(2)]), i => i.Title.Contains("Nocturnă"));
            Assert.Equal("Info", issue.Severity);
            Assert.DoesNotContain("atacator", issue.Explanation);
        }

        private static ParsedEvent Clear1102(string user) => new()
        {
            EventId = 1102, MachineName = "SRV-01", Message = "", ProviderName = "Microsoft-Windows-Eventlog",
            TimeCreated = new DateTime(2026, 9, 19, 12, 0, 0, DateTimeKind.Utc),
            XmlData = $"<EventData><Data Name=\"SubjectUserName\">{user}</Data><Data Name=\"SubjectDomainName\">CORP</Data></EventData>",
        };

        private static LogMaintenancePolicy ProfilePolicy() =>
            new([@"CORP\alice"], [new MaintenanceWindow(new DateTimeOffset(2026, 9, 19, 11, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 19, 13, 0, 0, TimeSpan.Zero))]);

        [Fact]
        public void AnalysisEngine_with_a_profile_policy_gives_Routine_Info_or_Unexpected_High_and_without_it_stays_Medium()
        {
            var engine = new AnalysisEngine { MaintenancePolicy = ProfilePolicy() };
            Assert.Equal("Info", Assert.Single(engine.AnalyzeEvents([Clear1102("alice")])).Severity);
            var bad = Assert.Single(engine.AnalyzeEvents([Clear1102("mallory")]));
            Assert.Equal("High", bad.Severity);
            Assert.Equal("Medium", Assert.Single(new AnalysisEngine().AnalyzeEvents([Clear1102("alice")])).Severity);
        }

        [Fact]
        public void LiveMonitoring_with_a_profile_policy_uses_the_lifecycle_too()
        {
            var live = new LiveSecurityMonitoringEngine { MaintenancePolicy = ProfilePolicy() };
            Assert.Equal("Info", live.EvaluateLiveEvent(Clear1102("alice"))!.Severity);
            Assert.Equal("High", live.EvaluateLiveEvent(Clear1102("mallory"))!.Severity);
        }

        [Fact]
        public void The_local_accounts_page_does_not_count_a_planned_clear_and_counts_an_unexpected_one()
        {
            var sam = new StandaloneSamAuditEngine { MaintenancePolicy = ProfilePolicy() };
            Assert.Equal(0, sam.GetSummary([Clear1102("alice")]).AuditPolicyTamperingCount);
            Assert.Equal("Info", Assert.Single(sam.Analyze([Clear1102("alice")])).Severity);
            Assert.Equal(1, sam.GetSummary([Clear1102("mallory")]).AuditPolicyTamperingCount);
            Assert.Equal("High", Assert.Single(sam.Analyze([Clear1102("mallory")])).Severity);
        }

        [Fact]
        public void Subject_is_read_from_event_data_and_from_user_data_xml()
        {
            Assert.Equal(("alice", "CORP"), LogClearAssessment.SubjectFromXml(Clear1102("alice").XmlData));
            Assert.Equal(("bob", "X"), LogClearAssessment.SubjectFromXml("<UserData><LogFileCleared><SubjectUserName>bob</SubjectUserName><SubjectDomainName>X</SubjectDomainName></LogFileCleared></UserData>"));
            Assert.Equal(("", ""), LogClearAssessment.SubjectFromXml(null));
            // EventRecord.ToXml writes apostrophes; the subject must be read the same way, on any machine (CI 2026-11-08: a regex timeout made it "")
            Assert.Equal(("carol", "LAB"), LogClearAssessment.SubjectFromXml("<EventData><Data Name='SubjectUserName'>carol</Data><Data Name='SubjectDomainName'>LAB</Data></EventData>"));
            Assert.Equal(("a&b", ""), LogClearAssessment.SubjectFromXml("<UserData><LogFileCleared><SubjectUserName>a&amp;b</SubjectUserName></LogFileCleared></UserData>"));
        }
    }
}
