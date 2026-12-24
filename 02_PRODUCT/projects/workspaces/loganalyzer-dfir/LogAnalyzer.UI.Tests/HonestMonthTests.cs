using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.Infrastructure;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// A month of ordinary work on an honest station and its domain, given to every engine at once: no engine may give a High or Critical alert, name an actor or build a stage of an attack.
    /// The month is read three times: as Windows writes it, with the messages of a German Windows, and exported without the XML of the events.
    /// </summary>
    public class HonestMonthTests
    {
        private const string Lsass = @"C:\Windows\System32\lsass.exe", KeyboardClass = "{4d36e96b-e325-11ce-bfc1-08002be10318}", MonitorClass = "{4d36e96e-e325-11ce-bfc1-08002be10318}",
            DiskClass = "{4d36e967-e325-11ce-bfc1-08002be10318}";

        private static ParsedEvent At(ParsedEvent e, int day, int hour, int minute)
        {
            e.TimeCreated = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc).AddDays(day).AddHours(hour).AddMinutes(minute);
            return e;
        }

        private static List<ParsedEvent> Month()
        {
            var all = new List<ParsedEvent>();
            for (int day = 0; day < 28; day++)
            {
                if (day % 7 >= 5) continue;   // the week-end
                all.Add(At(LoggedOn("LAB-PC$", 3, "192.0.2.10"), day, 6, 1));
                all.Add(At(LoggedOn("SYSTEM", 5), day, 6, 2));
                if (day % 4 == 0) all.Add(At(LogonFailed("ana", "127.0.0.1", logonType: 2), day, 6, 4));   // a mistyped password now and then, three times once
                if (day == 14) for (int i = 0; i < 2; i++) all.Add(At(LogonFailed("ana", "127.0.0.1", logonType: 2), day, 6, 5));
                all.Add(At(LoggedOn("ana", 2, "127.0.0.1"), day, 6, 6));
                all.Add(At(LoggedOn("ana", 3, "192.0.2.31", station: "SRV-FISIERE"), day, 6, 7));
                for (int unlock = 0; unlock < 6; unlock++) all.Add(At(LoggedOn("ana", 7, "127.0.0.1"), day, 7 + unlock, 40));
                all.Add(At(LoggedOn("admin.lab", 10, "192.0.2.40"), day, 9, 15));
                all.Add(At(PrivilegesAssigned("admin.lab"), day, 9, 15));
                all.Add(At(PrivilegesAssigned("SYSTEM"), day, 6, 0));
                for (int file = 0; file < 40; file++) all.Add(At(FileAccessed($@"D:\Date\Dosar {day}\raport {file}.docx", file % 3 == 0 ? "0x2" : "0x1"), day, 10, file));
                for (int file = 0; file < 4; file++) all.Add(At(FileAccessed($@"D:\Date\Dosar {day}\~WRL{file:0000}.tmp", "0x10000", process: @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE"), day, 10, file));
                all.Add(At(LogonTicket("ana"), day, 6, 6));
                all.Add(At(ServiceTicket("ana", "SRV-FISIERE$", "0x12"), day, 6, 7));
                all.Add(At(ServiceTicket("ana", "krbtgt", "0x12"), day, 12, 7));
                if (day % 7 == 1) all.Add(At(ServiceTicket("ana", "svc_vechi", "0x17"), day, 11, 7));   // one old service still uses RC4
                all.Add(At(DirectoryObjectUsed("SRV-AD02$", GetChangesAll), day, 5, 30));   // the controllers copy from each other
            }

            int at = 0;
            foreach (var (parent, line) in OrdinaryCommands.All)
            {
                var program = OrdinaryCommands.ImageOf(line);
                all.Add(At(Started(program, line, OrdinaryCommands.Full(parent)), at % 5, 8, at % 60));
                all.Add(At(SysmonStarted(program, line, OrdinaryCommands.Full(parent)), at % 5, 8, at++ % 60));
            }

            string[] scripts =
            [
                "function prompt { \"PS $($executionContext.SessionState.Path.CurrentLocation)> \" }",
                "Import-Module ActiveDirectory; Get-ADUser -Filter * -Properties LastLogonDate | Export-Csv C:\\Rapoarte\\utilizatori.csv -NoTypeInformation",
                "Get-WinEvent -FilterHashtable @{LogName='Security';Id=4625} -MaxEvents 100 | Format-Table TimeCreated, Message",
                "# atenție: nu rulați niciodată mimikatz, vssadmin delete shadows sau wevtutil cl Security\r\nGet-Service | Where-Object Status -eq 'Running'",
                "Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.MessageBox]::Show('Copierea s-a terminat')",
                "Compress-Archive -Path C:\\Logs -DestinationPath D:\\backup\\logs.zip -Force",
                "$disk = Get-CimInstance Win32_LogicalDisk; $disk | Select-Object DeviceID, FreeSpace",
                "Get-MpComputerStatus | Select-Object RealTimeProtectionEnabled, AntivirusSignatureLastUpdated",
                "Get-ChildItem 'D:\\Date' -Recurse | Get-FileHash -Algorithm SHA256 | Export-Csv C:\\Rapoarte\\hash.csv",
                "Install-WindowsFeature RSAT-AD-PowerShell; Set-ExecutionPolicy RemoteSigned -Scope LocalMachine -Force",
            ];
            foreach (var script in scripts) all.Add(At(Script(script, @"C:\Scripts\zilnic.ps1"), 2, 9, 20));
            all.Add(At(EngineStarted(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -File C:\Scripts\zilnic.ps1"), 2, 9, 20));

            (string Name, string File)[] services =
            [
                ("Google Chrome Elevation Service", "\"C:\\Program Files\\Google\\Chrome\\Application\\131.0.6778.86\\elevation_service.exe\""),
                ("Mozilla Maintenance Service", "\"C:\\Program Files (x86)\\Mozilla Maintenance Service\\maintenanceservice.exe\""),
                ("Microsoft Office Click-to-Run Service", "\"C:\\Program Files\\Common Files\\Microsoft Shared\\ClickToRun\\OfficeClickToRun.exe\" /service"),
                ("Microsoft Defender Antivirus Network Inspection Service", "\"C:\\ProgramData\\Microsoft\\Windows Defender\\Platform\\4.18.24090.11-0\\NisSrv.exe\""),
                ("Windows Installer", @"C:\Windows\system32\msiexec.exe /V"),
                ("Print Server Service", @"C:\Windows\System32\spool\drivers\x64\3\PrintServerSvc.exe"),
                ("SQL Server (LOCAL)", "\"C:\\Program Files\\Microsoft SQL Server\\MSSQL16.LOCAL\\MSSQL\\Binn\\sqlservr.exe\" -sLOCAL"),
            ];
            foreach (var (name, file) in services)
            {
                all.Add(At(ServiceInstalled(name, file), 8, 9, 30));
                all.Add(At(ServiceInstalledAudit(name, file, "admin.lab"), 8, 9, 30));
            }
            foreach (var driver in new[] { @"C:\ProgramData\Microsoft\Windows Defender\Definition Updates\{00000000-0000-0000-0000-000000000002}\MpKslDrv.sys", @"C:\Windows\System32\drivers\WdFilter.sys", @"C:\Windows\SysmonDrv.sys",
                                           @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_0000000000000000\nvlddmkm.sys", @"C:\Windows\System32\drivers\e1d68x64.sys" })
            {
                all.Add(At(DriverLoaded(driver), 8, 6, 1));
                all.Add(At(ServiceInstalled(System.IO.Path.GetFileNameWithoutExtension(driver.Replace('\\', '/')), @"\??\" + driver, "kernel mode driver", "demand start", ""), 8, 6, 1));
            }

            foreach (var (source, mask) in new[] { (@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.24090.11-0\MsMpEng.exe", "0x1010"), (@"C:\Windows\System32\svchost.exe", "0x1000"), (@"C:\Windows\System32\wbem\WmiPrvSE.exe", "0x1410"),
                                                   (@"C:\Windows\System32\csrss.exe", "0x1fffff"), (@"C:\Windows\System32\Taskmgr.exe", "0x1000") })
                all.Add(At(ProcessOpened(source, Lsass, mask), 9, 10, 1));

            // a monitor with a USB hub, a keyboard, a projector and the registered stick of the office
            all.Add(At(DeviceRecognised(@"USB\VID_0000&PID_0001\5&1&0&1", "USB Composite Device", "USB", "{36fc9e60-c465-11cf-8056-444553540000}", @"USB\COMPOSITE"), 10, 7, 1));
            all.Add(At(DeviceRecognised(@"HID\VID_0000&PID_0002&MI_00\7&1&0&0000", "HID Keyboard Device", "Keyboard", KeyboardClass, "-"), 10, 7, 1));
            all.Add(At(DeviceRecognised(@"DISPLAY\LAB0001\5&1&0&UID1", "Generic PnP Monitor", "Monitor", MonitorClass, @"*PNP09FF"), 10, 7, 1));
            all.Add(At(DriverInstalled(@"DISPLAY\LAB0001\5&1&0&UID1", MonitorClass, "Generic PnP Monitor"), 10, 7, 2));
            all.Add(At(DriverInstalled(@"HID\VID_0000&PID_0002&MI_00\7&1&0&0000", KeyboardClass, "HID Keyboard Device"), 10, 7, 2));
            all.Add(At(DriverInstalled(@"USBSTOR\Disk&Ven_Contoso&Prod_Stick&Rev_1.00\TESTSERIAL01&0", DiskClass, "Disk drive"), 10, 7, 3));
            all.Add(At(DeviceServiceAdded(@"USBSTOR\Disk&Ven_Contoso&Prod_Stick&Rev_1.00\TESTSERIAL01&0", "disk"), 10, 7, 3));

            // the administrator's changes: a new colleague, Remote Desktop for her, an auditing subcategory switched on
            all.Add(At(AccountCreated("ioana"), 11, 9, 20));
            all.Add(At(GroupChanged(4732, "-", "S-1-5-21-1-2-3-1106", "Users", "S-1-5-32-545", shownMember: @"LAB-PC\ioana"), 11, 9, 20));
            all.Add(At(GroupChanged(4732, "-", "S-1-5-21-1-2-3-1106", "Remote Desktop Users", "S-1-5-32-555", shownMember: @"LAB-PC\ioana"), 11, 9, 21));
            all.Add(At(AuditPolicyChanged("LAB-PC$", "%%8449, %%8451"), 11, 6, 1));
            all.Add(At(ComputerChanged("LAB-PC$", "LAB-PC$"), 11, 6, 1));
            all.Add(At(DirectoryObject(5136, "CN={31B2F340-016D-11D2-945F-00C04FB984F9},CN=POLICIES,CN=SYSTEM,DC=lab,DC=local", "groupPolicyContainer", "admin.lab"), 11, 9, 40));
            all.Add(At(AccountDeleted("mihai"), 12, 9, 20));
            return all.OrderBy(e => e.TimeCreated).ToList();
        }

        private static List<ParsedEvent> Month(string form) =>
            Month().Select(e => form switch { "tradus" => Translated(e), "fără XML" => MessageOnly(e), _ => e }).ToList();

        public static readonly TheoryData<string> Forms = new("Windows", "tradus", "fără XML");

        private static bool Serious(string severity) => severity is "High" or "Critical";

        [Theory, MemberData(nameof(Forms))]
        public void The_analysis_of_the_session_accuses_nobody(string form)
        {
            var issues = new AnalysisEngine().AnalyzeEvents(Month(form)).ToList();
            Assert.Equal([], issues.Where(i => Serious(i.Severity)).Select(i => $"{i.Severity} {i.Title}: {i.Explanation}"));
            Assert.Empty(new AptAttributionEngine().EvaluateAttribution(issues));
            Assert.Empty(new AttackStorylineEngine().GenerateStoryline(issues).Nodes);
        }

        [Theory, MemberData(nameof(Forms))]
        public void The_live_alerts_accuse_nobody(string form)
        {
            var live = new LiveSecurityMonitoringEngine();
            Assert.Equal([], Month(form).Select(live.EvaluateLiveEvent).Where(a => a is not null && Serious(a.Severity)).Select(a => $"{a!.Severity} {a.Title}: {a.Explanation}"));
        }

        [Theory, MemberData(nameof(Forms))]
        public void The_audit_pages_accuse_nobody(string form)
        {
            var month = Month(form);
            var told = new StandaloneSamAuditEngine().Analyze(month).Select(f => (f.Severity, Text: f.FindingType + ": " + f.Description))
                .Concat(new KerberosAdAttackEngine().Analyze(month).Select(f => (f.Severity, Text: f.AttackType + ": " + f.Description)))
                .Concat(new FileServerAuditEngine().Analyze(month).Select(f => (f.Severity, Text: f.Description)))
                .Concat(new UserBehaviorAnalyticsEngine().Evaluate(month).Select(f => (f.Severity, Text: f.AnomalyType + ": " + f.Description)))
                .Concat(new AnomalyDetectionEngine().DetectAnomalies(month).Select(f => (f.Severity, Text: f.Title + ": " + f.Explanation)));
            Assert.Equal([], told.Where(t => Serious(t.Severity)).Select(t => $"{t.Severity} {t.Text}"));
            var ad = new KerberosAdAttackEngine().GetSummary(month);
            Assert.Equal(0, ad.KerberosAttacksDetected);
            Assert.DoesNotContain(new ComplianceAuditEngine().Evaluate(month, ad, new StandaloneSamAuditEngine().GetSummary(month), 0, 0), r => r.Status == ComplianceStatus.NonConform);
        }

        [Theory, MemberData(nameof(Forms))]
        public void The_explanation_of_an_event_accuses_nobody(string form) =>
            Assert.Equal([], Month(form).Select(ForensicEventKnowledgeService.GetAssessment).Where(a => a.SeverityRo is "Critică" or "Ridicată").Select(a => $"{a.SeverityRo} {a.TitleRo}: {a.ThreatScenarioRo}"));

        [Fact]
        public void The_registry_of_an_honest_station_accuses_nobody()
        {
            const string run = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", machineRun = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", policies = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
            (string Key, string Name, string Data)[] values =
            [
                (run, "OneDrive", "\"C:\\Users\\user\\AppData\\Local\\Microsoft\\OneDrive\\OneDrive.exe\" /background"),
                (run, "com.squirrel.Teams.Teams", "C:\\Users\\user\\AppData\\Local\\Microsoft\\Teams\\Update.exe --processStart \"Teams.exe\" --process-start-args \"--system-initiated\""),
                (run, "MicrosoftEdgeAutoLaunch_00", "\"C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe\" --no-startup-window --win-session-start"),
                (machineRun, "SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe"),
                (machineRun, "RtkAudUService", "\"C:\\Windows\\System32\\DriverStore\\FileRepository\\realtekservice.inf_amd64_0000000000000000\\RtkAudUService64.exe\" -background"),
                (policies, "EnableLUA", "dword:00000001"), (policies, "ConsentPromptBehaviorAdmin", "dword:00000005"),
                (@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecurityProviders\WDigest", "UseLogonCredential", "dword:00000000"),
                (@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", "dword:00000000"),
                (@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp", "UserAuthentication", "dword:00000001"),
            ];
            var issues = new AnalysisEngine().AnalyzeRegistry(values.Select(v => new RegistryArtifact { KeyPath = v.Key, ValueName = v.Name, ValueData = v.Data }));
            Assert.Equal([], issues.Where(i => i.Severity is not ("Info" or "Low")).Select(i => $"{i.Severity} {i.Title}: {i.Explanation}"));
        }
    }
}
