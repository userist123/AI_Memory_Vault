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
        public void EntropyFeatureExtractor_DetectsBase64Obfuscation()
        {
            var extractor = new EntropyFeatureExtractor();
            string obfuscatedScript = "$x = [System.Convert]::FromBase64String('aGVsbG8gd29ybGQgdGhpcyBpcyBhIHRlc3Qgb2YgcG93ZXJzaGVsbCBvYmZ1c2NhdGlvbiBwYXlsb2FkIGluamVjdGlvbg=='); IEX $x";

            var analysis = extractor.AnalyzeText(obfuscatedScript);

            Assert.NotNull(analysis);
            Assert.True(analysis.IsLikelyObfuscated);
            Assert.Equal("Critical", analysis.RiskScoreLevel);
            Assert.Contains("Base64", analysis.ObfuscationKind);
        }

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

        [Fact]
        public async Task SrumAndRdpParsers_IdentifyAndParseArtifacts()
        {
            var srumParser = new SrumParser();
            var rdpParser = new RdpBitmapCacheParser();

            string tempSrum = Path.Combine(Path.GetTempPath(), "test_SRUDB.dat");
            string tempRdp = Path.Combine(Path.GetTempPath(), "bcache24.bmc");

            try
            {
                File.WriteAllBytes(tempSrum, new byte[1024]);
                File.WriteAllBytes(tempRdp, new byte[1024]);

                Assert.True(srumParser.CanParse(tempSrum));
                Assert.True(rdpParser.CanParse(tempRdp));

                var srumResults = await srumParser.ParseAsync(tempSrum, "HOST-01");
                var rdpResults = await rdpParser.ParseAsync(tempRdp, "HOST-01");

                Assert.NotEmpty(srumResults);
                Assert.Equal("SRUM Network & Resource Usage", srumResults[0].ArtifactType);

                Assert.NotEmpty(rdpResults);
                Assert.Equal("RDP Bitmap Cache", rdpResults[0].ArtifactType);
            }
            finally
            {
                if (File.Exists(tempSrum)) File.Delete(tempSrum);
                if (File.Exists(tempRdp)) File.Delete(tempRdp);
            }
        }
    }
}
