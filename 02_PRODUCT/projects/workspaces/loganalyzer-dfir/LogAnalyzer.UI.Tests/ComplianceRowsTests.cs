using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Wave 6, W5 finding 10: a row of the orientation matrix says what was counted; no text it names has a limit under which something is in order.</summary>
    public class ComplianceRowsTests
    {
        private static ComplianceCheckResult Row(string framework, AdAuditSummary ad, StandaloneSamSummary sam, int yara = 0, int others = 0) =>
            new ComplianceAuditEngine().Evaluate([], ad, sam, yara, others).Single(r => r.Framework.Contains(framework));

        [Fact]
        public void One_detection_is_counted_and_no_limit_is_invented()
        {
            var row = Row("NIS2", new AdAuditSummary { KerberosAttacksDetected = 1 }, new StandaloneSamSummary());
            Assert.Contains("Active Directory: 1.", row.EvidenceSummary);
            Assert.Contains("YARA", row.EvidenceSummary);
            Assert.Contains("nu o evaluare a conformității", row.EvidenceSummary);
            Assert.DoesNotContain("Absența", row.EvidenceSummary);
            Assert.StartsWith("Verificați detecțiile", row.RequiredAction);
            foreach (int n in new[] { 0, 1, 2, 7 })
                foreach (var r in new ComplianceAuditEngine().Evaluate([], new AdAuditSummary { KerberosAttacksDetected = n, PrivilegedGroupChanges = n }, new StandaloneSamSummary { UsbStorageEventsCount = n }, n, n))
                    Assert.DoesNotContain("prag", r.EvidenceSummary + r.RequiredAction, System.StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Words_found_by_the_text_rules_are_told_but_accuse_nobody()
        {
            // two ordinary scripts that download a list: the YARA rule finds the word in both
            var row = Row("NIS2", new AdAuditSummary(), new StandaloneSamSummary(), yara: 2);
            Assert.Equal(ComplianceStatus.NotAssessed, row.Status);
            Assert.Contains("în comenzile și scripturile rulate: 2.", row.EvidenceSummary);
            Assert.StartsWith("Verificați detecțiile", row.RequiredAction);
        }

        [Fact]
        public void A_row_never_says_that_nothing_was_seen_next_to_a_count()
        {
            var row = Row("GDPR", new AdAuditSummary(), new StandaloneSamSummary(), others: 3);
            Assert.Contains("Alte constatări ale analizei evenimentelor: 3.", row.EvidenceSummary);
            Assert.DoesNotContain("Nu s-a observat nimic", row.EvidenceSummary);
            Assert.Contains("nu dovedește conformitatea", row.EvidenceSummary);
        }

        [Fact]
        public void Each_number_of_the_first_row_stands_next_to_what_it_counts()
        {
            var row = Row("585", new AdAuditSummary { PrivilegedGroupChanges = 1, GpoPolicyChanges = 2 }, new StandaloneSamSummary { LocalAdminGroupModifications = 3, AuditPolicyTamperingCount = 4 });
            Assert.Equal(ComplianceStatus.Attention, row.Status);
            Assert.Contains("administratori ai domeniului: 1.", row.EvidenceSummary);
            Assert.Contains("administratori al stației: 3.", row.EvidenceSummary);
            Assert.Contains("politicilor de domeniu sau de grup: 2.", row.EvidenceSummary);
            Assert.Contains("jurnalului Security, de verificat: 4.", row.EvidenceSummary);
        }
    }
}
