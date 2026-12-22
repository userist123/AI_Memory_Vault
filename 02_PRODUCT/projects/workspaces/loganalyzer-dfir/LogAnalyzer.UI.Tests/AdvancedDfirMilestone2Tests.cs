using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Parsers;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    public class AdvancedDfirMilestone2Tests
    {

        [Fact]
        public void KerberosAdAttackEngine_DetectsDcSyncAndAsRepRoasting()
        {
            var engine = new KerberosAdAttackEngine();
            var events = new List<ParsedEvent>
            {
                // as a domain controller writes them (the one-line messages that stood here named no account, no result and no rights)
                WindowsEvents.DirectoryObjectUsed("ana", WindowsEvents.GetChanges),
                WindowsEvents.LogonTicket("svc_vechi", "0", minute: 1)
            };

            var findings = engine.AnalyzeEvents(events);

            Assert.NotNull(findings);
            Assert.Contains(findings, f => f.MitreTechniqueId == "T1003.006"); // DCSync
            Assert.Contains(findings, f => f.MitreTechniqueId == "T1558.004"); // AS-REP Roasting
        }
    }
}
