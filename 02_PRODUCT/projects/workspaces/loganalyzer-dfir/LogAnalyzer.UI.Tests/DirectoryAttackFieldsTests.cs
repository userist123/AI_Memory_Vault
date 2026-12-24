using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The Kerberos and directory rows of the Active Directory page: read from the fields of 4768, 4769, 4662, 4742 and 5137, never from words of the message.</summary>
    public class DirectoryAttackFieldsTests
    {
        // every log of these tests also goes the way of a session of any length: only the kinds that are asked from the database, reduced to the events that matter
        private static RelevantEvents Matter(ParsedEvent[] events) => KerberosAdAttackEngine.Relevant(events.Where(e => KerberosAdAttackEngine.EventIds.Contains(e.EventId)));

        private static List<KerberosAdFinding> Analyze(params ParsedEvent[] events)
        {
            var rows = new KerberosAdAttackEngine().Analyze(events);
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(rows), System.Text.Json.JsonSerializer.Serialize(new KerberosAdAttackEngine().Analyze(Matter(events))));
            return rows;
        }

        private static AdAuditSummary Summary(params ParsedEvent[] events)
        {
            var (all, reduced) = (new KerberosAdAttackEngine().GetSummary(events), new KerberosAdAttackEngine().GetSummary(Matter(events)));
            reduced.TotalAdEventsAnalyzed = all.TotalAdEventsAnalyzed;     // how many were read is the only difference
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(all), System.Text.Json.JsonSerializer.Serialize(reduced));
            return all;
        }

        // ---------------------------------------------------------------- service tickets

        [Fact]
        public void An_rc4_ticket_for_a_computer_or_for_krbtgt_is_not_reported() =>
            Assert.Empty(Analyze(ServiceTicket("ana", "SRV01$"), ServiceTicket("ana", "SRV02$"), ServiceTicket("ana", "SRV03$"), ServiceTicket("ana", "SRV04$"), ServiceTicket("ana", "SRV05$"), ServiceTicket("ana", "krbtgt"), ServiceTicket("WS01$", "krbtgt/ALT.LOCAL")));

        [Fact]
        public void A_single_rc4_ticket_for_a_service_account_is_an_observation_not_an_attack()
        {
            var row = Assert.Single(Analyze(ServiceTicket("ana", "svc_sql"), ServiceTicket("dan", "svc_sql", minute: 3), ServiceTicket("ana", "svc_web", "0x12")));
            Assert.Equal("Tichet RC4 cerut pentru un cont de serviciu", row.AttackType);
            Assert.Equal(("Info", "", "svc_sql", "192.0.2.31"), (row.Severity, row.MitreTechniqueId, row.TargetAccount, row.ClientIp));
            Assert.Contains("2 cereri", row.Description);
            Assert.DoesNotContain("Kerberoasting", row.AttackType + row.Description + row.ContainmentActionRo);
            Assert.Equal(0, Summary(ServiceTicket("ana", "svc_sql")).KerberosAttacksDetected);   // the counter of the page counts indications of an attack
        }

        [Theory]
        [InlineData(3, "Medium")]
        [InlineData(4, "Medium")]
        [InlineData(5, "High")]
        [InlineData(9, "High")]
        public void One_account_that_asks_for_many_different_service_accounts_is_an_indication(int services, string severity)
        {
            var events = Enumerable.Range(0, services).Select(i => ServiceTicket("ana", "svc_" + i, minute: i / 2)).Append(ServiceTicket("dan", "svc_0")).ToArray();
            var row = Assert.Single(Analyze(events), f => f.MitreTechniqueId.Length > 0);
            Assert.Equal((severity, "T1558.003", "192.0.2.31"), (row.Severity, row.MitreTechniqueId, row.ClientIp));
            Assert.Contains("Kerberoasting", row.AttackType);
            Assert.Contains($"{services} conturi de serviciu diferite", row.Description);
            Assert.Contains("ana@LAB.LOCAL", row.Description);
            Assert.Contains("svc_0", row.TargetAccount);
            Assert.Equal(1, Summary(events).KerberosAttacksDetected);
        }

        [Fact]
        public void The_same_on_a_german_controller_and_without_the_xml()
        {
            Assert.Equal("T1558.003", Assert.Single(Analyze([.. Enumerable.Range(0, 5).Select(i => Translated(ServiceTicket("ana", "svc_" + i)))])).MitreTechniqueId);
            Assert.Equal("T1558.003", Assert.Single(Analyze([.. Enumerable.Range(0, 5).Select(i => MessageOnly(ServiceTicket("ana", "svc_" + i)))])).MitreTechniqueId);
        }

        [Fact]
        public void Refused_tickets_other_encryption_and_requests_spread_over_a_day_are_no_attack()
        {
            Assert.Empty(Analyze([.. Enumerable.Range(0, 8).Select(i => ServiceTicket("ana", "svc_" + i, status: "0x20"))]));
            Assert.Empty(Analyze([.. Enumerable.Range(0, 8).Select(i => ServiceTicket("ana", "svc_" + i, "0x12"))]));
            Assert.All(Analyze([.. Enumerable.Range(0, 8).Select(i => ServiceTicket("ana", "svc_" + i, minute: i * 60))]), f => Assert.Equal("Info", f.Severity));
            // „0x17” somewhere else in the event: the port, the options, the account's name
            Assert.Empty(Analyze([.. Enumerable.Range(0, 8).Select(i => ServiceTicket("user0x17", "svc_" + i, "0x12"))]));
        }

        // ---------------------------------------------------------------- tickets without pre-authentication

        [Fact]
        public void A_ticket_without_pre_authentication_names_the_account_and_where_it_was_asked_from()
        {
            var row = Assert.Single(Analyze(LogonTicket("svc_vechi", "0"), LogonTicket("ana"), LogonTicket("WS01$", "0"), LogonTicket("dan", "0", status: "0x6")));
            Assert.Equal(("Medium", "T1558.004", "svc_vechi", "192.0.2.31"), (row.Severity, row.MitreTechniqueId, row.TargetAccount, row.ClientIp));
            Assert.Equal("High", Assert.Single(Analyze(LogonTicket("svc_vechi", "0", "0x17"))).Severity);
            Assert.DoesNotContain("Roasting", row.AttackType + row.Description);   // a ticket was given; nobody is seen to try the password
        }

        // ---------------------------------------------------------------- directory replication

        [Fact]
        public void A_person_who_asks_for_all_the_password_data_of_the_directory_is_reported()
        {
            var row = Assert.Single(Analyze(DirectoryObjectUsed("ana", GetChanges), DirectoryObjectUsed("ana", GetChangesAll)));
            Assert.Equal(("High", "T1003.006", @"LAB\ana"), (row.Severity, row.MitreTechniqueId, row.TargetAccount));
            Assert.Contains("Replicating Directory Changes All", row.Description);
            Assert.Equal(row.Description, Assert.Single(Analyze(MessageOnly(DirectoryObjectUsed("ana", GetChanges)), MessageOnly(DirectoryObjectUsed("ana", GetChangesAll)))).Description);
        }

        [Fact]
        public void Without_the_right_to_passwords_or_from_the_synchronisation_account_the_severity_is_lower()
        {
            Assert.Equal("Medium", Assert.Single(Analyze(DirectoryObjectUsed("svc_portal", GetChanges))).Severity);
            var sync = Assert.Single(Analyze(DirectoryObjectUsed("MSOL_0123456789ab", GetChangesAll)));
            Assert.Equal("Medium", sync.Severity);
            Assert.Contains("Microsoft Entra Connect", sync.Description);
            Assert.Equal("High", Assert.Single(Analyze(DirectoryObjectUsed("MSOL_admin", GetChangesAll))).Severity);   // only the form of the name the installer gives
        }

        [Fact]
        public void Controllers_replicate_with_their_computer_accounts_whatever_their_names()
        {
            Assert.Empty(Analyze(DirectoryObjectUsed("SRV-AD01$", GetChangesAll)));   // the controller that wrote the log
            var partner = Assert.Single(Analyze(DirectoryObjectUsed("BUC-NTDS2$", GetChangesAll), DirectoryObjectUsed("BUC-NTDS2$", GetChanges)));
            Assert.Equal(("Info", "", @"LAB\BUC-NTDS2$"), (partner.Severity, partner.MitreTechniqueId, partner.TargetAccount));
            Assert.Contains("în mod normal", partner.Description);
            // a person's account is not a controller because of its name
            Assert.Equal("High", Assert.Single(Analyze(DirectoryObjectUsed("DC-admin", GetChangesAll))).Severity);
        }

        [Fact]
        public void Other_rights_on_the_directory_are_not_replication() =>
            Assert.Empty(Analyze(DirectoryObjectUsed("ana", "{00299570-246d-11d0-a768-00aa006e0529}")));   // reset of a password

        // ---------------------------------------------------------------- a computer that registers as a controller

        [Fact]
        public void A_computer_that_gets_the_service_names_of_a_controller_is_reported_once()
        {
            string[] names = ["HOST/WS07.lab.local", "E3514235-4B06-11D1-AB04-00C04FC2DCD2/00000000-0000-0000-0000-000000000001/lab.local", "GC/WS07.lab.local/lab.local"];
            var row = Assert.Single(Analyze(ComputerChanged("WS07$", "ana", names), ComputerChanged("WS07$", "ana", names)));
            Assert.Equal(("Medium", "T1207", "WS07$"), (row.Severity, row.MitreTechniqueId, row.TargetAccount));
            Assert.Contains(@"LAB\ana", row.Description);
            Assert.Contains("promovat", row.Description);
            Assert.Equal("T1207", Assert.Single(Analyze(MessageOnly(ComputerChanged("WS07$", "ana", names)))).MitreTechniqueId);
        }

        [Fact]
        public void A_promoted_server_is_not_an_attack_and_a_controller_that_vanishes_at_once_is_an_indication()
        {
            ParsedEvent Settings(int id, int minute, string computer = "SRV09")
            {
                var e = DirectoryObject(id, $"CN=NTDS Settings,CN={computer},CN=Servers,CN=Sediu,CN=Sites,CN=Configuration,DC=lab,DC=local", "nTDSDSA", "ana");
                e.TimeCreated = e.TimeCreated.AddMinutes(minute);
                return e;
            }
            var names = ComputerChanged("SRV09$", "ana", "GC/SRV09.lab.local/lab.local");
            foreach (var events in new ParsedEvent[][] { [names, Settings(5137, 0)], [Settings(5137, 0), Settings(5141, 60 * 24 * 90)], [Settings(5137, 0), Settings(5141, 2, "SRV10")], [Settings(5141, 0), Settings(5137, 5)] })
            {
                var promoted = Assert.Single(Analyze(events));   // made, and kept: also when the server is retired months later or another one was taken out
                Assert.Equal(("Medium", "SRV09$"), (promoted.Severity, promoted.TargetAccount));
                Assert.DoesNotContain("DCShadow", promoted.AttackType);
                Assert.Contains("server promovat", promoted.Description);
            }
            foreach (var events in new ParsedEvent[][] { [names, Settings(5137, 0), Settings(5141, 1)], [Translated(Settings(5137, 0)), Translated(Settings(5141, 0))], [MessageOnly(Settings(5137, 0)), MessageOnly(Settings(5141, 10))] })
            {
                var shadow = Assert.Single(Analyze(events));
                Assert.Equal(("High", "T1207", "SRV09$"), (shadow.Severity, shadow.MitreTechniqueId, shadow.TargetAccount));
                Assert.Contains("DCShadow", shadow.AttackType);
                Assert.Contains("EID 5141", shadow.Description);
            }
        }

        [Fact]
        public void Ordinary_changes_of_computers_and_new_objects_are_not_reported()
        {
            Assert.Empty(Analyze(
                ComputerChanged("WS07$", "WS07$"),                                                                      // the monthly change of its password
                ComputerChanged("WS07$", "admin.lab", "HOST/WS07.lab.local", "TERMSRV/WS07.lab.local", "MSSQLSvc/WS07.lab.local:1433"),
                ComputerChanged("SRV-AD01$", "SRV-AD01$", "GC/SRV-AD01.lab.local/lab.local"),                           // a controller writes its own names
                ComputerChanged("WS08$", "admin.lab", "HTTP/portal.lab.local/GC/x"),
                DirectoryObject(5137, "CN=GC/nTDSDSA,OU=Persoane,DC=lab,DC=local", "user", "admin.lab")));
        }

        // ---------------------------------------------------------------- the counters

        [Fact]
        public void The_group_counter_counts_the_groups_that_rule_the_domain_by_their_sid()
        {
            string Group(int rid) => $"S-1-5-21-1-2-3-{rid}";
            var s = Summary(
                GroupChanged(4728, "CN=Dan,CN=Users,DC=lab,DC=local", Group(1106), "Administratoren", Group(512), groupDomain: "LAB"),
                GroupChanged(4756, "CN=Dan,CN=Users,DC=lab,DC=local", Group(1106), "Schema Admins", Group(518), groupDomain: "LAB"),
                GroupChanged(4732, "-", Group(512), "Administrators", "S-1-5-32-544", shownMember: @"LAB\Domain Admins"),        // Domain Admins put INTO a local group when a station joins the domain
                GroupChanged(4728, "CN=Domain Admins,CN=Users,DC=lab,DC=local", Group(512), "Imprimante", Group(1200), groupDomain: "LAB"),
                GroupChanged(4732, "-", Group(1106), "Remote Desktop Users", "S-1-5-32-555"));
            Assert.Equal(2, s.PrivilegedGroupChanges);
            Assert.Equal(1, Summary(MessageOnly(GroupChanged(4728, "CN=Dan", Group(1106), "Domain Admins", Group(512), groupDomain: "LAB"))).PrivilegedGroupChanges);
        }

        /// <summary>T14-7: „Administrators” has the same SID on a station and on a controller; only the second rules the domain, and only a controller writes 4768, 4769, 5136…</summary>
        [Fact]
        public void An_account_added_to_Administrators_counts_only_where_the_record_shows_a_domain_controller()
        {
            ParsedEvent Added(string machine, int id = 4732, string sid = "S-1-5-32-544")
            {
                var e = GroupChanged(id, "-", "S-1-5-21-1-2-3-1106", "Administrators", sid);
                e.MachineName = machine;
                return e;
            }
            var ticket = ServiceTicket("ana", "svc_sql", "0x12");        // written by SRV-AD01.lab.local
            Assert.Equal(1, Summary(ticket, Added("SRV-AD01.lab.local")).PrivilegedGroupChanges);
            Assert.Equal(1, Summary(Added("srv-ad01"), ticket).PrivilegedGroupChanges);
            Assert.Equal(0, Summary(Added("SRV-AD01.lab.local")).PrivilegedGroupChanges);                                  // nothing says that it is a controller
            Assert.Equal(0, Summary(ticket, Added(Host)).PrivilegedGroupChanges);                                          // a station of the same domain
            Assert.Equal(0, Summary(ticket, Added("SRV-AD01.lab.local", sid: "S-1-5-32-555")).PrivilegedGroupChanges);      // another group of the controller
            Assert.Equal(0, Summary(ticket, Added("SRV-AD01.lab.local", id: 4733)).PrivilegedGroupChanges);                // taken out: the card counts what was added

            // two tables that name no station: the two events need not be of the same one
            foreach (var unnamed in new[] { "", "necunoscută" })
            {
                var nowhere = ServiceTicket("ana", "svc_sql", "0x12");
                nowhere.MachineName = unnamed;
                Assert.Equal(0, Summary(nowhere, Added(unnamed)).PrivilegedGroupChanges);
            }
        }

        [Fact]
        public void The_policy_counter_counts_policy_objects_not_words()
        {
            var s = Summary(
                DirectoryObject(5136, "CN={31B2F340-016D-11D2-945F-00C04FB984F9},CN=Policies,CN=System,DC=lab,DC=local", "groupPolicyContainer", "admin.lab"),
                DirectoryObject(5136, "CN=groupPolicyContainer readers,OU=Grupuri,DC=lab,DC=local", "group", "admin.lab"),
                DirectoryObject(5137, "CN=Ana,OU=Persoane,DC=lab,DC=local", "user", "admin.lab"));
            Assert.Equal(1, s.GpoPolicyChanges);
        }

        [Fact]
        public void A_new_finding_holds_nothing_invented()
        {
            var empty = new KerberosAdFinding();
            Assert.Equal(("", "", ""), (empty.Severity, empty.ContainmentActionRo, empty.ClientIp));
            Assert.Equal(default, empty.Timestamp);
        }

        [Fact]
        public void Every_row_says_what_to_check_and_nothing_in_english()
        {
            var rows = Analyze([.. Enumerable.Range(0, 5).Select(i => ServiceTicket("ana", "svc_" + i)), ServiceTicket("dan", "svc_9"), LogonTicket("svc_vechi", "0"), DirectoryObjectUsed("ana", GetChangesAll), DirectoryObjectUsed("BUC-NTDS2$", GetChangesAll),
                ComputerChanged("WS07$", "ana", "GC/WS07.lab.local/lab.local")]);
            Assert.Equal(6, rows.Count);
            Assert.All(rows, r =>
            {
                Assert.NotEmpty(r.ContainmentActionRo);
                Assert.DoesNotContain("Credential Access", r.Category);
                Assert.DoesNotContain("Defense Evasion", r.Category);
                Assert.NotEqual(default, r.Timestamp);
                Assert.True(r.Severity is "Info" == (r.MitreTechniqueId.Length == 0));
            });
        }
    }
}
