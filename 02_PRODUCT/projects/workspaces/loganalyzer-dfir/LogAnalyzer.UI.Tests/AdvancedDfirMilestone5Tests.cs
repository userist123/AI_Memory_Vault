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
    public class AdvancedDfirMilestone5Tests
    {

        [Fact]
        public async Task UsbAndCrossPlatformParsers_ExtractArtifactsAndEnforceInvariants()
        {
            var usbParser = new UsbForensicsParser();
            var linuxParser = new CrossPlatformLogsParser();

            string tempSetupApi = Path.Combine(Path.GetTempPath(), "setupapi.dev.log");
            string tempAuditLog = Path.Combine(Path.GetTempPath(), "audit.log");

            try
            {
                string setupApiContent = @"[Device Install (Hardware initiated) - USBSTOR\Disk&Ven_SanDisk&Prod_Ultra_Fit&Rev_1.00\0123456789ABCDEF&0]";
                File.WriteAllText(tempSetupApi, setupApiContent);

                string auditLogContent = @"type=EXECVE msg=audit(1620000000.000:123): argc=2 a0=""/bin/bash"" a1=""-c""";
                File.WriteAllText(tempAuditLog, auditLogContent);

                Assert.True(usbParser.CanParse(tempSetupApi));
                Assert.True(linuxParser.CanParse(tempAuditLog));

                var usbResults = await usbParser.ParseAsync(tempSetupApi, "HOST-PC-01");
                Assert.NotEmpty(usbResults);
                Assert.Equal("Dispozitiv USB Conectat (setupapi.dev.log)", usbResults[0].ArtifactType);
                Assert.True(usbResults[0].Properties.ContainsKey("Hardware Serial Number (P16)"));
                Assert.Equal("0123456789ABCDEF&0", usbResults[0].Properties["Hardware Serial Number (P16)"]);

                var linuxResults = await linuxParser.ParseAsync(tempAuditLog, "LINUX-SERVER-01");
                Assert.NotEmpty(linuxResults);
                Assert.Equal("Linux auditd Execve / Syscall", linuxResults[0].ArtifactType);
                Assert.Equal("bash", linuxResults[0].Name);
            }
            finally
            {
                if (File.Exists(tempSetupApi)) File.Delete(tempSetupApi);
                if (File.Exists(tempAuditLog)) File.Delete(tempAuditLog);
            }
        }
    }
}
