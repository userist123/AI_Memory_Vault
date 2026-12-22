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
    public class AdvancedDfirEnginesTests
    {

        [Fact]
        public void SigmaTranspilerService_GeneratesSplunkAndSentinelQueries()
        {
            var transpiler = new SigmaTranspilerService();
            var result = transpiler.Transpile(
                "Detect Mimikatz Execution",
                eventId: "4688",
                imageCondition: "mimikatz.exe",
                commandLineContains: "sekurlsa::logonpasswords");

            Assert.NotNull(result);
            Assert.Contains("index=security", result.SplunkSpl);
            Assert.Contains("EventCode=4688", result.SplunkSpl);
            Assert.Contains("sekurlsa::logonpasswords", result.SplunkSpl);

            Assert.Contains("SecurityEvent", result.SentinelKql);
            Assert.Contains("where EventID == 4688", result.SentinelKql);

            Assert.Contains("Get-WinEvent", result.PowerShellHunting);
            Assert.Contains("4688", result.PowerShellHunting);
        }

        [Fact]
        public async Task UserActivityParser_ParsesLnkShortcut()
        {
            var parser = new UserActivityParser();
            string tempLnk = Path.Combine(Path.GetTempPath(), $"test_shortcut_{Guid.NewGuid():N}.lnk");
            try
            {
                byte[] lnkBytes = new byte[100];
                lnkBytes[0] = 0x4C; // Header Size 76 bytes
                // Scriem o cale ASCII simplă în LNK
                byte[] pathBytes = System.Text.Encoding.ASCII.GetBytes("C:\\Confidential\\passwords.xlsx");
                Buffer.BlockCopy(pathBytes, 0, lnkBytes, 76, Math.Min(pathBytes.Length, 24));

                File.WriteAllBytes(tempLnk, lnkBytes);

                Assert.True(parser.CanParse(tempLnk));

                var results = await parser.ParseAsync(tempLnk, "CEO-LAPTOP");
                Assert.NotNull(results);
                Assert.NotEmpty(results);
                Assert.Equal("LNK Shortcut Activity", results[0].ArtifactType);
                Assert.Equal("CEO-LAPTOP", results[0].HostId);
            }
            finally
            {
                if (File.Exists(tempLnk)) File.Delete(tempLnk);
            }
        }
    }
}
