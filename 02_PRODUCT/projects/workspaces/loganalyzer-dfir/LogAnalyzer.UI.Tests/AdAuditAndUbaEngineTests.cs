using System;
using System.Collections.Generic;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    public class AdAuditAndUbaEngineTests
    {
        [Fact]
        public void StandaloneSamAuditEngine_Detects_LocalAdminTamperingAndUsbStorage()
        {
            var engine = new StandaloneSamAuditEngine();
            var events = new List<ParsedEvent>
            {
                // as Windows writes them (the invented messages that stood here named no member, no group and no device)
                WindowsEvents.GroupChanged(4732, "-", "S-1-5-21-1-2-3-1105", "Administrators", "S-1-5-32-544"),
                WindowsEvents.AuditPolicyChanged("ana", "%%8448"),
                WindowsEvents.DriverInstalled(@"USBSTOR\Disk&Ven_Contoso&Prod_Stick&Rev_1.00\TESTSERIAL01&0", "{4d36e967-e325-11ce-bfc1-08002be10318}", "Disk drive"),
                WindowsEvents.PrivilegesAssigned("admin.lab")
            };

            var summary = engine.GetSummary(events);
            var findings = engine.Analyze(events);

            Assert.Equal(1, summary.LocalAdminGroupModifications);
            Assert.Equal(1, summary.AuditPolicyTamperingCount);
            Assert.Equal(1, summary.UsbStorageEventsCount);
            Assert.Equal(1, summary.HighPrivilegeAssignmentsCount);

            Assert.Equal(4, findings.Count);
            Assert.Contains(findings, f => f.FindingType.Contains("Administrators"));
            Assert.Contains(findings, f => f.FindingType.Contains("Audit") || f.FindingType.Contains("auditpol"));
            Assert.Contains(findings, f => f.FindingType.Contains("USB"));
            Assert.Contains(findings, f => f.FindingType.Contains("SeDebugPrivilege"));
        }

        [Fact]
        public void EmployeeActivityAuditEngine_Calculates_WorkHoursAndLockStates()
        {
            var engine = new EmployeeActivityAuditEngine();
            var events = new List<ParsedEvent>
            {
                new ParsedEvent { EventId = 4624, Message = "TargetUserName: analyst_john", MachineName = "WS01", TimeCreated = DateTime.UtcNow.Date.AddHours(8) },
                new ParsedEvent { EventId = 4800, Message = "TargetUserName: analyst_john", MachineName = "WS01", TimeCreated = DateTime.UtcNow.Date.AddHours(12) },
                new ParsedEvent { EventId = 4801, Message = "TargetUserName: analyst_john", MachineName = "WS01", TimeCreated = DateTime.UtcNow.Date.AddHours(13) },
                new ParsedEvent { EventId = 4634, Message = "TargetUserName: analyst_john", MachineName = "WS01", TimeCreated = DateTime.UtcNow.Date.AddHours(17) }
            };

            var activities = engine.AnalyzeWorkHours(events);

            Assert.Single(activities);
            var a = activities[0];
            Assert.Equal("analyst_john", a.Username);
            Assert.Equal(1, a.LockCount);
            Assert.Equal(1, a.UnlockCount);
            Assert.Equal("Închisă", a.SessionStatus);
            Assert.True(a.ActiveHours > 0);
        }

        [Fact]
        public void AdAuditHtmlReportService_Generates_ValidHtmlWithStyles()
        {
            var service = new AdAuditHtmlReportService();
            var adSummary = new AdAuditSummary { TotalAdEventsAnalyzed = 500, KerberosAttacksDetected = 2 };
            var samSummary = new StandaloneSamSummary { LocalAdminGroupModifications = 1 };

            var html = service.GenerateHtmlReport(adSummary, samSummary, new List<KerberosAdFinding>(), new List<StandaloneSamFinding>(), new List<UbaAnomalyItem>(), new List<ComplianceCheckResult>());

            Assert.NotNull(html);
            Assert.Contains("<!DOCTYPE html>", html);
            Assert.Contains("LogAnalyzer | Raport din evenimentele analizate", html);
            Assert.Contains("500", html);
        }

        [Fact]
        public void AdAuditPdfReportService_Generates_ValidPdfFile()
        {
            var service = new AdAuditPdfReportService();
            var adSummary = new AdAuditSummary { TotalAdEventsAnalyzed = 500, KerberosAttacksDetected = 2 };
            var samSummary = new StandaloneSamSummary { LocalAdminGroupModifications = 1 };
            var tempPdf = System.IO.Path.GetTempFileName() + ".pdf";

            try
            {
                service.GeneratePdfReport(
                    tempPdf,
                    adSummary,
                    samSummary,
                    new List<KerberosAdFinding>(),
                    new List<StandaloneSamFinding>(),
                    new List<UbaAnomalyItem>(),
                    new List<ComplianceCheckResult>(),
                    isAirGapped: true);

                Assert.True(System.IO.File.Exists(tempPdf));
                var fileInfo = new System.IO.FileInfo(tempPdf);
                Assert.True(fileInfo.Length > 500);
            }
            finally
            {
                if (System.IO.File.Exists(tempPdf)) System.IO.File.Delete(tempPdf);
            }
        }

        /// <summary>T19: the only grave sign of a session stood after 200,000 observations, on the page and in the report.</summary>
        [Fact]
        public void The_gravest_rows_of_both_engines_come_first()
        {
            var station = new StandaloneSamAuditEngine().Analyze([
                WindowsEvents.AccountCreated("ana", "nou"),
                WindowsEvents.GroupChanged(4733, "-", "S-1-5-21-1-2-3-1105", "Administrators", "S-1-5-32-544"),
                WindowsEvents.AuditPolicyChanged("ana", "%%8448")]).Select(f => f.Severity).ToList();
            Assert.Equal(station.OrderByDescending(Rank), station);
            Assert.True(station.Distinct().Count() > 1);
            static int Rank(string severity) => Array.IndexOf(["Info", "Low", "Medium", "High", "Critical"], severity);
            Assert.Equal(["b", "c", "a", "d"], ReportRows.GravestFirst([("a", "Info"), ("b", "High"), ("c", "High"), ("d", "Info")], r => r.Item2).Select(r => r.Item1));
        }

        /// <summary>A log made with hundreds of thousands of names gives as many rows: a PDF of all of them took minutes and gigabytes.</summary>
        [Fact]
        public void A_report_of_very_many_rows_holds_the_gravest_and_the_newest_and_says_how_many_there_are()
        {
            var start = new DateTime(2026, 2, 14, 10, 0, 0, DateTimeKind.Utc);
            var rows = Enumerable.Range(0, 3_000).Select(i => new KerberosAdFinding { AttackType = "Tichet", Severity = i == 0 ? "High" : "Info", TargetAccount = $"cont-{i:0000}", Timestamp = start.AddMinutes(i) }).ToList();

            var shown = ReportRows.Of(rows, f => f.Severity, f => f.Timestamp, out var left);
            Assert.Equal(rows.Take(1).Concat(rows.Skip(3_000 - ReportRows.Limit + 1).Reverse()), shown);   // the grave one, which is the oldest, stands first, then the newest
            Assert.StartsWith("În tabel sunt 1.000 din 3.000 de rânduri: cele mai grave", left);

            var html = new AdAuditHtmlReportService().GenerateHtmlReport(new AdAuditSummary(), new StandaloneSamSummary(), rows, [], [], [], isAirGapped: false);
            Assert.Contains(HtmlText.Encode(left), html);
            Assert.Equal(ReportRows.Limit, html.Split("<td>cont-").Length - 1);
            Assert.Equal(rows.Count, new AdAuditReportService().GenerateCsvReport(new AdAuditSummary(), rows, []).Split("cont-").Length - 1);   // the file the sentence sends to

            Assert.Same(shown, ReportRows.Of(shown, f => f.Severity, f => f.Timestamp, out var none));
            Assert.Equal("", none);
            var folder = Directory.CreateTempSubdirectory("la-report-rows-");
            try
            {
                long Size(IReadOnlyList<KerberosAdFinding> of)
                {
                    var file = Path.Combine(folder.FullName, $"{of.Count}.pdf");
                    new AdAuditPdfReportService().GeneratePdfReport(file, new AdAuditSummary(), new StandaloneSamSummary(), of, [], [], [], isAirGapped: false);
                    return new FileInfo(file).Length;
                }
                Assert.InRange(Size(rows), 1, Size(shown) * 11 / 10);   // the same table and one sentence more

                // the alerts of the session: a log cleared thousands of times gives as many
                var alerts = Enumerable.Range(0, 3_000).Select(i => new DetectedIssue { Title = $"Jurnal golit {i:0000}", Severity = "High", CreatedAt = start.AddMinutes(i) }).ToList();
                long Session(List<DetectedIssue> of)
                {
                    var file = Path.Combine(folder.FullName, $"sesiune-{of.Count}.pdf");
                    PdfReportService.GenerateReport(file, of, [], "");
                    return new FileInfo(file).Length;
                }
                Assert.InRange(Session(alerts), 1, Session(alerts[..ReportRows.Limit]) * 11 / 10);
            }
            finally { folder.Delete(recursive: true); }
        }

        [Fact]
        public void SanitizationPdfCertificateGenerator_Generates_ValidPdfCertificate()
        {
            var gen = new SanitizationPdfCertificateGenerator();
            var data = new SanitizationCertificateData
            {
                CertificateId = "SAN-TEST-12345",
                DeviceVendor = "SanDisk",
                DeviceModel = "Ultra USB 3.0",
                HardwareSerialNumber = "4C53000123456789",
                DeviceCapacityBytes = 32000000000,
                SanitizationMethodName = "NIST SP 800-88r2 Clear (1 Pass Zeroize)",
                TotalPasses = 1,
                PreSanitizationSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                PostSanitizationSha256 = "0000000000000000000000000000000000000000000000000000000000000000",
                PrimaryOperator = "Analyst Popescu",
                VerifierOperator = "Ofițer Ionescu",
                TamperEvidentAuditHash = "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899",
                IsVerifiedZeroized = true
            };

            var tempPdf = System.IO.Path.GetTempFileName() + ".pdf";
            try
            {
                gen.GeneratePdfCertificate(tempPdf, data);
                Assert.True(System.IO.File.Exists(tempPdf));
                var fileInfo = new System.IO.FileInfo(tempPdf);
                Assert.True(fileInfo.Length > 500);
            }
            finally
            {
                if (System.IO.File.Exists(tempPdf)) System.IO.File.Delete(tempPdf);
            }
        }

        [Fact]
        public void DnsAuditEngine_Detects_DnsRecordAndZoneTampering()
        {
            var engine = new DnsAuditEngine();
            var events = new List<ParsedEvent>
            {
                new ParsedEvent { EventId = 515, ProviderName = "Microsoft-Windows-DNSServer", Message = "DNS record created", TimeCreated = DateTime.UtcNow },
                new ParsedEvent { EventId = 516, ProviderName = "Microsoft-Windows-DNSServer", Message = "DNS record deleted", TimeCreated = DateTime.UtcNow }
            };

            var findings = engine.Analyze(events);

            Assert.Equal(2, findings.Count);
            Assert.Contains(findings, f => f.FindingType.Contains("Creare") || f.FindingType.Contains("Modificare"));
            Assert.Contains(findings, f => f.FindingType.Contains("tergere") || f.FindingType.Contains("Record") || f.FindingType.Contains("DNS"));
        }

        [Fact]
        public void ComplianceAuditEngine_Evaluates_Hg585AndNis2()
        {
            var engine = new ComplianceAuditEngine();
            var adSummary = new AdAuditSummary { KerberosAttacksDetected = 1 };
            var samSummary = new StandaloneSamSummary { UsbStorageEventsCount = 1 };

            var results = engine.Evaluate(new List<ParsedEvent>(), adSummary, samSummary, 0, 1);

            Assert.NotEmpty(results);
            // Only what the summaries show can set a verdict; nothing here proves conformity, so no CONFORM at all.
            Assert.DoesNotContain(results, r => r.Status == ComplianceStatus.Conform);
            Assert.Contains(results, r => r.Framework.Contains("585") && r.Status == ComplianceStatus.NotAssessed);
            Assert.Contains(results, r => r.Framework.Contains("NIS2") && r.Status == ComplianceStatus.NotAssessed);
            Assert.Contains(results, r => r.Framework.Contains("27042") && r.Status == ComplianceStatus.NotAssessed);
            Assert.Contains(results, r => r.Framework.Contains("GDPR") && r.Status == ComplianceStatus.Attention);
        }

        [Fact]
        public void AdAttributeDeltaEngine_Extracts_AttributeModifications()
        {
            var engine = new AdAttributeDeltaEngine();
            var events = new List<ParsedEvent>
            {
                new ParsedEvent { EventId = 5136, Message = "Object DN: CN=AdminSDHolder,CN=System,DC=lab,DC=local\nAttribute LDAP Display Name: adminCount\nAttribute Value: 1\nOperation Type: Value Added\nAccount Name: attacker_admin", TimeCreated = DateTime.UtcNow },
                new ParsedEvent { EventId = 4738, Message = "Target Account Name: svc_backup\nSubject: Account Name: admin\nDon't Require Preauth", TimeCreated = DateTime.UtcNow }
            };

            var deltas = engine.ExtractDeltas(events);

            Assert.Equal(2, deltas.Count);
            Assert.Contains(deltas, d => d.AttributeName.Contains("adminCount"));
            Assert.Contains(deltas, d => d.AttributeName.Contains("DONT_REQ_PREAUTH"));
        }

        [Fact]
        public void FileServerAuditEngine_Detects_RansomwareAndSensitiveDirectoryAccess()
        {
            var engine = new FileServerAuditEngine();
            var events = new List<ParsedEvent>();
            // 4663 as Windows writes it: the right that was used is a field (AccessMask), not a word after the file name
            for (int i = 0; i < 6; i++) events.Add(WindowsEvents.FileAccessed($@"D:\Data\document_{i}.locked", "0x2"));
            events.Add(WindowsEvents.FileAccessed(@"D:\Confidential\salarii.xlsx", "0x1"));

            var findings = engine.Analyze(events);

            Assert.Equal(2, findings.Count);
            Assert.Contains(findings, f => f.ActivityType.Contains("Ransomware"));
            Assert.Contains(findings, f => f.ActivityType.Contains("Acces") || f.ActivityType.Contains("Confiden"));
        }

    }
}
