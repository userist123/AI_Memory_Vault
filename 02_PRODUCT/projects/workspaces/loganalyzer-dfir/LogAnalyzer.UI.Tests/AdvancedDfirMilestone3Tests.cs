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
    public class AdvancedDfirMilestone3Tests
    {
        [Fact]
        public async Task VolatilityBridgeParser_ParsesMalfindJson()
        {
            var parser = new VolatilityBridgeParser();
            string tempJson = Path.Combine(Path.GetTempPath(), "windows.malfind.json");
            try
            {
                string jsonContent = @"[
                    {
                        ""PID"": 1420,
                        ""Process"": ""lsass.exe"",
                        ""Protection"": ""PAGE_EXECUTE_READWRITE"",
                        ""Start VPN"": ""0x7ffb12340000""
                    }
                ]";
                File.WriteAllText(tempJson, jsonContent);

                Assert.True(parser.CanParse(tempJson));

                var results = await parser.ParseAsync(tempJson, "RAM-DUMP-HOST-01");
                Assert.NotNull(results);
                Assert.Single(results);
                Assert.Equal("Injecție Memorie RAM (Volatility malfind)", results[0].ArtifactType);
                Assert.Equal("T1055.012", results[0].MitreTechniqueId);
                Assert.Equal("lsass.exe (PID 1420)", results[0].Name);
            }
            finally
            {
                if (File.Exists(tempJson)) File.Delete(tempJson);
            }
        }

        [Fact]
        public async Task M365EntraIdLogsParser_ParsesCloudSignInTelemetry()
        {
            var parser = new M365EntraIdLogsParser();
            string tempSignIn = Path.Combine(Path.GetTempPath(), "signin_logs_entra.json");
            try
            {
                string jsonContent = @"[
                    {
                        ""userPrincipalName"": ""admin@sec-corp.ro"",
                        ""ipAddress"": ""198.51.100.99"",
                        ""location"": {
                            ""city"": ""Bucharest"",
                            ""countryOrRegion"": ""Romania""
                        },
                        ""status"": {
                            ""errorCode"": 0
                        }
                    }
                ]";
                File.WriteAllText(tempSignIn, jsonContent);

                Assert.True(parser.CanParse(tempSignIn));

                var results = await parser.ParseAsync(tempSignIn, "M365-TENANT");
                Assert.NotNull(results);
                Assert.Single(results);
                Assert.Equal("Entra ID Sign-in Telemetry", results[0].ArtifactType);
                Assert.Equal("T1078.004", results[0].MitreTechniqueId);
                Assert.Equal("Autentificare admin@sec-corp.ro", results[0].Name);
            }
            finally
            {
                if (File.Exists(tempSignIn)) File.Delete(tempSignIn);
            }
        }
    }
}
