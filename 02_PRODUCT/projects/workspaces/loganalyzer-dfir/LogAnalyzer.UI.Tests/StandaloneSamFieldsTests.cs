using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// „Conturi locale și USB” on events as Windows writes them: who was added to the administrators and by whom, which devices are USB storage, and what Windows writes
    /// at every administrator logon.
    /// </summary>
    public class StandaloneSamFieldsTests
    {
        private const string Administrators = "S-1-5-32-544", Member = "S-1-5-21-1-2-3-1105";
        private const string DiskClass = "{4d36e967-e325-11ce-bfc1-08002be10318}", UsbClass = "{36fc9e60-c465-11cf-8056-444553540000}", WpdClass = "{eec5ad98-8080-425f-922a-dabf3de3f69a}";
        private const string Stick = @"USBSTOR\Disk&Ven_Contoso&Prod_Stick_3.0&Rev_PMAP\TESTSERIAL01&0";

        // every log of these tests also goes the way of a session of any length: only the kinds that are asked from the database, reduced to the events that matter
        private static RelevantEvents Matter(ParsedEvent[] events) => StandaloneSamAuditEngine.Relevant(events.Where(e => StandaloneSamAuditEngine.EventIds.Contains(e.EventId)),
            events.Where(e => StandaloneSamAuditEngine.NamingEventIds.Contains(e.EventId)));

        private static List<StandaloneSamFinding> Findings(params ParsedEvent[] events)
        {
            var rows = new StandaloneSamAuditEngine().Analyze(events);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(rows), System.Text.Json.JsonSerializer.Serialize(new StandaloneSamAuditEngine().Analyze(Matter(events))));
            return rows;
        }

        private static StandaloneSamSummary Summary(params ParsedEvent[] events)
        {
            var all = new StandaloneSamAuditEngine().GetSummary(events);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(all), System.Text.Json.JsonSerializer.Serialize(new StandaloneSamAuditEngine().GetSummary(Matter(events))));
            return all;
        }
        private static string AllText(StandaloneSamFinding f) => $"{f.FindingType} | {f.TargetAccountOrResource} | {f.SourceProcessOrDevice} | {f.Description} | {f.RemediationActionRo}";

        private static ParsedEvent[] StickEvents(int minute = 0) =>
        [
            DeviceRecognised(@"USB\VID_1111&PID_2222\TESTSERIAL01", "USB Mass Storage Device", "USB", UsbClass, @"USB\Class_08&SubClass_06&Prot_50 USB\Class_08&SubClass_06 USB\Class_08", minute),
            DeviceRecognised(Stick, "Contoso Stick 3.0 USB Device", "DiskDrive", DiskClass, @"USBSTOR\Disk USBSTOR\RAW GenDisk", minute),
            DeviceRecognised(@"STORAGE\Volume\_??_USBSTOR#Disk&Ven_Contoso&Prod_Stick_3.0&Rev_PMAP#TESTSERIAL01&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", "Volume", "Volume", "{71a27cdd-812a-11d0-bec7-08002be2092f}", @"STORAGE\Volume", minute),
            DeviceRecognised(@"SWD\WPDBUSENUM\_??_USBSTOR#Disk&Ven_Contoso&Prod_Stick_3.0&Rev_PMAP#TESTSERIAL01&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", "STICK", "WPD", WpdClass, @"wpdbusenum\fs", minute),
        ];

        // ---------------------------------------------------------------- the group of administrators

        [Fact]
        public void The_account_that_was_added_is_the_member_and_the_administrator_is_who_made_the_change()
        {
            var f = Assert.Single(Findings(GroupChanged(4732, "-", Member, "Administrators", Administrators)));

            Assert.Contains("adăugat în grupul local Administrators", f.FindingType);
            Assert.DoesNotContain("admin.lab", f.TargetAccountOrResource);
            Assert.Contains(Member, f.TargetAccountOrResource);
            Assert.Contains("un cont al cărui nume nu apare în eveniment", f.Description);
            Assert.Contains(@"LAB\admin.lab", f.SourceProcessOrDevice);
            Assert.Contains(@"din contul „LAB\admin.lab”", f.Description);
            Assert.Equal("Medium", f.Severity);
            Assert.Equal("T1098", f.MitreTechniqueId);
        }

        [Fact]
        public void The_name_of_the_added_account_comes_from_the_event_that_created_it()
        {
            var f = Assert.Single(Findings(AccountCreated("svc-backup"), GroupChanged(4732, "-", Member, "Administrators", Administrators)), x => x.FindingType.Contains("Administrators"));

            Assert.Equal("svc-backup", f.TargetAccountOrResource);
            Assert.Contains($"contul „svc-backup” (SID {Member}) a fost adăugat în grupul „Administrators” (SID {Administrators})", f.Description);
        }

        [Theory]
        [InlineData("Administratori")]
        [InlineData("Administratoren")]
        public void A_Windows_in_another_language_has_the_same_group_under_another_name(string group)
        {
            var e = Translated(GroupChanged(4732, "-", Member, group, Administrators));

            Assert.Contains($"„{group}”", Assert.Single(Findings(e)).Description);
            Assert.Equal(1, Summary(e).LocalAdminGroupModifications);
        }

        [Theory]
        [InlineData("Hyper-V Administrators", "S-1-5-32-578")]
        [InlineData("Storage Replica Administrators", "S-1-5-32-582")]
        [InlineData("Remote Desktop Users", "S-1-5-32-555")]
        [InlineData("DNS Administrators", "S-1-5-21-1-2-3-1101")]
        public void Another_group_with_administrators_in_its_name_is_not_the_group_of_administrators(string group, string sid)
        {
            foreach (var e in new[] { GroupChanged(4732, "-", Member, group, sid), MessageOnly(GroupChanged(4732, "-", Member, group, sid)) })
            {
                Assert.Empty(Findings(e));
                Assert.Equal(0, Summary(e).LocalAdminGroupModifications);
            }
        }

        [Fact]
        public void Taking_an_account_out_is_not_told_as_adding_it()
        {
            var both = new[] { GroupChanged(4732, "-", Member, "Administrators", Administrators), GroupChanged(4733, "-", Member, "Administrators", Administrators) };

            Assert.Equal(2, Summary(both).LocalAdminGroupModifications);
            var removed = Assert.Single(Findings(both), f => f.FindingType.Contains("scos din grupul local Administrators"));
            Assert.Contains("a fost scos din grupul „Administrators”", removed.Description);
            Assert.DoesNotContain("adăugat", AllText(removed));
            Assert.Equal("", removed.MitreTechniqueId);
        }

        [Fact]
        public void An_event_without_its_XML_is_read_from_the_labels_of_its_message()
        {
            var f = Assert.Single(Findings(MessageOnly(GroupChanged(4732, "-", Member, "Administrators", Administrators))));

            Assert.Equal(@"LAB-PC\ana", f.TargetAccountOrResource);
            Assert.Contains(@"din contul „LAB\admin.lab”", f.Description);
        }

        [Fact]
        public void The_same_change_by_the_same_account_is_one_row_with_its_count()
        {
            var f = Assert.Single(Findings(Enumerable.Range(0, 3).Select(_ => GroupChanged(4732, "-", Member, "Administrators", Administrators)).ToArray()));
            Assert.Contains("de 3 ori", f.Description);
        }

        // ---------------------------------------------------------------- local accounts

        [Fact]
        public void A_local_account_that_was_created_or_deleted_is_named_with_who_did_it()
        {
            var events = new[] { AccountCreated("svc-backup"), AccountDeleted("old") };

            Assert.Equal((1, 1), (Summary(events).LocalAccountsCreated, Summary(events).LocalAccountsDeleted));
            var findings = Findings(events);
            Assert.Contains(findings, f => f.FindingType == "Cont local creat" && f.TargetAccountOrResource == "svc-backup" && f.Description.Contains(@"din contul „LAB\admin.lab”"));
            Assert.Contains(findings, f => f.FindingType == "Cont local șters" && f.TargetAccountOrResource == "old");
        }

        [Fact]
        public void An_account_of_the_domain_is_not_counted_as_one_of_the_station()
        {
            var events = new[] { AccountCreated("ana.pop", domain: "LAB"), AccountDeleted("old", domain: "LAB") };

            Assert.Equal((0, 0), (Summary(events).LocalAccountsCreated, Summary(events).LocalAccountsDeleted));
            Assert.Empty(Findings(events));
        }

        // ---------------------------------------------------------------- storage

        [Fact]
        public void A_monitor_a_keyboard_and_a_printer_are_not_storage()
        {
            var events = new[]
            {
                DeviceRecognised(@"DISPLAY\GSM5B08\5&12ab34cd&0&UID4353", "Generic PnP Monitor", "Monitor", "{4d36e96e-e325-11ce-bfc1-08002be10318}", "*PNP09FF"),
                DeviceRecognised(@"USB\VID_3333&PID_4444\6&1a2b3c4d&0&2", "USB Input Device", "HIDClass", "{745a17a0-74d3-11d0-b6fe-00a0c90f57da}", @"USB\Class_03&SubClass_01&Prot_01 USB\Class_03"),
                DeviceRecognised(@"USBPRINT\ContosoPrinter\7&1a2b3c4d&0&USB001", "Contoso Printer", "Printer", "{4d36e979-e325-11ce-bfc1-08002be10318}", @"USB\Class_07"),
                DriverInstalled(@"DISPLAY\GSM5B08\5&12ab34cd&0&UID4353", "{4d36e96e-e325-11ce-bfc1-08002be10318}", "Generic PnP Monitor"),
                DeviceServiceAdded(@"USB\VID_3333&PID_4444\6&1a2b3c4d&0&2", "HidUsb"),
            };

            Assert.Equal(0, Summary(events).UsbStorageEventsCount);
            Assert.Empty(Findings(events));
        }

        [Fact]
        public void A_text_that_only_speaks_about_USBSTOR_is_not_a_device()
        {
            var events = new[]
            {
                Script(@"Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Enum\USBSTOR\*\*' | Select-Object FriendlyName, PSChildName"),   // this application's own collection
                Started(@"C:\Windows\System32\reg.exe", @"reg query HKLM\SYSTEM\CurrentControlSet\Services\USBSTOR /v Start"),
            };

            Assert.Equal(0, Summary(events).UsbStorageEventsCount);
            Assert.Empty(Findings(events));
        }

        [Fact]
        public void One_stick_is_one_device_however_many_events_it_writes()
        {
            ParsedEvent[] events = [.. StickEvents(), DriverInstalled(Stick, DiskClass, "Disk drive"), DeviceServiceAdded(@"USB\VID_1111&PID_2222\TESTSERIAL01", "USBSTOR"), .. StickEvents(minute: 300)];

            Assert.Equal(1, Summary(events).UsbStorageEventsCount);
            var f = Assert.Single(Findings(events));
            Assert.Equal("Mediu de stocare USB recunoscut de Windows", f.FindingType);
            Assert.Contains("Contoso Stick 3.0", f.TargetAccountOrResource);
            Assert.Contains("TESTSERIAL01", f.TargetAccountOrResource);
            Assert.Contains("Security 6416, UserPnp 20001, UserPnp 20003", f.SourceProcessOrDevice);
            Assert.Contains("nu ce fișiere s-au citit sau s-au copiat", f.Description);
            Assert.Contains("la prima conectare", f.Description);
            Assert.Equal("Medium", f.Severity);
            Assert.Equal("", f.MitreTechniqueId);   // a connected stick is not an exfiltration
        }

        [Fact]
        public void Two_sticks_are_two_devices() =>
            Assert.Equal(2, Summary([.. StickEvents(), DeviceRecognised(@"USBSTOR\Disk&Ven_Contoso&Prod_Stick_3.0&Rev_PMAP\TESTSERIAL02&0", "Contoso Stick 3.0 USB Device", "DiskDrive", DiskClass, @"USBSTOR\Disk", 1)]).UsbStorageEventsCount);

        [Fact]
        public void A_stick_without_a_serial_is_one_device_and_says_so()
        {
            var events = new[]
            {
                DeviceRecognised(@"USB\VID_1111&PID_2222\5&2a2b2c2d&0&3", "USB Mass Storage Device", "USB", UsbClass, @"USB\Class_08&SubClass_06&Prot_50 USB\Class_08"),
                DeviceRecognised(@"USBSTOR\Disk&Ven_Contoso&Prod_Stick&Rev_1.00\7&1a2b3c4d&0", "Contoso Stick USB Device", "DiskDrive", DiskClass, @"USBSTOR\Disk"),
                DeviceRecognised(@"STORAGE\Volume\_??_USBSTOR#Disk&Ven_Contoso&Prod_Stick&Rev_1.00#7&1a2b3c4d&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", "Volume", "Volume", "{71a27cdd-812a-11d0-bec7-08002be2092f}", @"STORAGE\Volume"),
            };

            Assert.Equal(1, Summary(events).UsbStorageEventsCount);
            Assert.Contains("fără serie proprie", Assert.Single(Findings(events)).TargetAccountOrResource);
        }

        [Fact]
        public void A_phone_is_a_portable_device_and_a_disk_on_UASP_is_USB_storage()
        {
            var phone = DeviceRecognised(@"USB\VID_5555&PID_6666&MI_00\6&1a2b3c4d&0&0000", "Telefon", "WPD", WpdClass, @"USB\MS_COMP_MTP USB\Class_06&SubClass_01&Prot_01");
            var uasp = DeviceRecognised(@"USB\VID_7777&PID_8888\TESTSERIAL03", "USB Attached SCSI (UAS) Mass Storage Device", "SCSIAdapter", "{4d36e97b-e325-11ce-bfc1-08002be10318}", @"USB\Class_08&SubClass_06&Prot_62 USB\Class_08");

            Assert.Contains("Dispozitiv portabil USB", Assert.Single(Findings(phone)).FindingType);
            Assert.Equal("Mediu de stocare USB recunoscut de Windows", Assert.Single(Findings(uasp)).FindingType);
            Assert.Equal(2, Summary(phone, uasp).UsbStorageEventsCount);
        }

        [Fact]
        public void An_internal_disk_is_information_and_is_never_called_USB()
        {
            var disk = DeviceRecognised(@"SCSI\Disk&Ven_NVMe&Prod_Contoso_SSD\5&1a2b3c4d&0&000000", "Contoso SSD", "DiskDrive", DiskClass, @"SCSI\Disk SCSI\RAW");

            var f = Assert.Single(Findings(disk));
            Assert.Equal("Info", f.Severity);
            Assert.Contains("nu arată că este pe USB", f.FindingType);
            Assert.Equal(0, Summary(disk).UsbStorageEventsCount);
        }

        [Fact]
        public void The_other_logs_that_name_the_device_are_read_from_their_fields()
        {
            Assert.Equal(1, Summary(DeviceConfigured(Stick, DiskClass, "disk", 400), DeviceConfigured(Stick, DiskClass, "disk")).UsbStorageEventsCount);
            Assert.Equal(1, Summary(DeviceConfigured(@"USB\VID_1111&PID_2222\TESTSERIAL01", UsbClass, "USBSTOR")).UsbStorageEventsCount);
            Assert.Equal(0, Summary(DeviceConfigured(@"USB\VID_3333&PID_4444\6&1a2b3c4d&0&2", "{745a17a0-74d3-11d0-b6fe-00a0c90f57da}", "HidUsb")).UsbStorageEventsCount);
        }

        [Fact]
        public void The_USB_history_of_the_station_counts_the_device_but_claims_no_time_of_connection()
        {
            var row = UsbHistoryRow("Disk&Ven_Contoso&Prod_Stick_3.0&Rev_PMAP", "TESTSERIAL01&0", "Contoso Stick 3.0 USB Device");

            Assert.Contains("ora conectării nu este cunoscută", Assert.Single(Findings(row)).Description);
            Assert.Equal(1, Summary([row, .. StickEvents()]).UsbStorageEventsCount);   // the same stick
            var both = Assert.Single(Findings([row, .. StickEvents()]));
            Assert.Equal(T0, both.Timestamp);   // the time of the events, not the time of the collection
        }

        // ---------------------------------------------------------------- rights at logon

        [Fact]
        public void Thirty_logons_of_an_administrator_are_one_row_of_information()
        {
            var events = Enumerable.Range(0, 30).Select(day => PrivilegesAssigned("admin.lab", day * 1440)).ToArray();

            Assert.Equal(30, Summary(events).HighPrivilegeAssignmentsCount);
            var f = Assert.Single(Findings(events));
            Assert.Equal("Drepturi speciale atribuite la autentificare (SeDebugPrivilege)", f.FindingType);
            Assert.Equal(("Info", ""), (f.Severity, f.MitreTechniqueId));
            Assert.Equal(@"LAB\admin.lab", f.TargetAccountOrResource);
            Assert.Contains("de 30 de ori", f.Description);
            Assert.Contains("nu că au fost folosite", f.Description);
            foreach (var word in new[] { "lsass", "solicitare", "memori" }) Assert.DoesNotContain(word, AllText(f), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void The_accounts_of_Windows_are_left_out_and_an_account_disguised_as_a_computer_is_not()
        {
            var events = new[] { PrivilegesAssigned("SYSTEM"), PrivilegesAssigned("LAB-PC$"), PrivilegesAssigned("DWM-1") };
            Assert.Equal(0, Summary(events).HighPrivilegeAssignmentsCount);
            Assert.Empty(Findings(events));

            Assert.Equal(@"LAB\backup$", Assert.Single(Findings(PrivilegesAssigned("backup$"))).TargetAccountOrResource);
        }

        [Fact]
        public void The_rights_are_read_in_every_language_and_without_the_XML()
        {
            Assert.Equal(@"LAB\admin.lab", Assert.Single(Findings(Translated(PrivilegesAssigned("admin.lab")))).TargetAccountOrResource);
            Assert.Equal(@"LAB\admin.lab", Assert.Single(Findings(MessageOnly(PrivilegesAssigned("admin.lab")))).TargetAccountOrResource);
        }

        // ---------------------------------------------------------------- audit policy and the security log

        [Fact]
        public void The_audit_policy_set_by_Windows_is_information_and_is_not_counted_as_tampering()
        {
            var events = new[] { AuditPolicyChanged("LAB-PC$", "%%8449"), AuditPolicyChanged("SYSTEM", "%%8448, %%8451") };

            Assert.Equal(0, Summary(events).AuditPolicyTamperingCount);
            Assert.All(Findings(events), f => Assert.Equal(("Info", ""), (f.Severity, f.MitreTechniqueId)));
        }

        [Fact]
        public void Auditing_switched_off_by_a_person_is_seen_with_what_was_stopped_and_by_whom()
        {
            var events = new[] { AuditPolicyChanged("ana", "%%8448"), AuditPolicyChanged("ana", "%%8450", "{0cce9215-69ae-11d9-bed3-505054503030}", 1) };

            Assert.Equal(2, Summary(events).AuditPolicyTamperingCount);
            var f = Assert.Single(Findings(events));
            Assert.Equal(("High", "T1562.002"), (f.Severity, f.MitreTechniqueId));
            Assert.Contains("2 schimbări opresc înregistrarea unor evenimente (categorii, cu numele din Windows: Process Creation, Logon)", f.Description);
            Assert.Contains(@"LAB\ana", f.SourceProcessOrDevice);
            Assert.DoesNotContain("auditpol", AllText(f), StringComparison.OrdinalIgnoreCase);   // the event does not name a program

            Assert.Equal("High", Assert.Single(Findings(MessageOnly(AuditPolicyChanged("ana", "%%8448")))).Severity);
        }

        [Fact]
        public void More_auditing_is_a_change_but_not_a_technique_of_an_attack()
        {
            var f = Assert.Single(Findings(AuditPolicyChanged("ana", "%%8449, %%8451")));

            Assert.Equal(("Medium", ""), (f.Severity, f.MitreTechniqueId));
            Assert.Contains("nu opresc înregistrarea", f.Description);
        }

        [Fact]
        public void A_cleared_security_log_names_who_cleared_it_and_no_program()
        {
            var f = Assert.Single(Findings(LogCleared(1102, "Security")));

            Assert.Equal(1, Summary(LogCleared(1102, "Security")).AuditPolicyTamperingCount);
            Assert.Equal("T1070.001", f.MitreTechniqueId);
            Assert.Contains(@"LAB\ana", f.SourceProcessOrDevice);
            Assert.DoesNotContain("wevtutil", AllText(f), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Event_1102_of_the_Remote_Desktop_client_is_not_a_cleared_log()
        {
            var e = Event(1102, "Microsoft-Windows-TerminalServices-ClientActiveXCore", "Microsoft-Windows-TerminalServices-RDPClient/Operational", "The client has initiated a multi-transport connection to the server SRV01.", Data(("Name", "ServerAddress"), ("Value", "SRV01")));

            Assert.Equal(0, Summary(e).AuditPolicyTamperingCount);
            Assert.Empty(Findings(e));
        }

        [Fact]
        public void No_row_is_critical_and_every_row_explains_itself()
        {
            var findings = Findings([GroupChanged(4732, "-", Member, "Administrators", Administrators), AccountCreated("x"), AuditPolicyChanged("ana", "%%8448"), LogCleared(1102, "Security"), PrivilegesAssigned("ana"), .. StickEvents()]);

            Assert.Equal(6, findings.Count);
            Assert.All(findings, f =>
            {
                Assert.NotEqual("Critical", f.Severity);
                Assert.All(new[] { f.FindingType, f.Category, f.TargetAccountOrResource, f.SourceProcessOrDevice, f.Description, f.RemediationActionRo }, t => Assert.False(string.IsNullOrWhiteSpace(t)));
                Assert.DoesNotContain("  ", AllText(f));
            });
        }
    }
}
