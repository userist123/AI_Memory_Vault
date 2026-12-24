using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The page „Conectări de verificat”: which logons are worth a question, and that an ordinary working day is not one of them.</summary>
    public class LogonRowsTests
    {
        /// <summary>The events happen at nine in the morning of the computer that runs the test, whatever its time zone: the hour of a logon is judged in local time.</summary>
        private static List<UbaAnomalyItem> Rows(params ParsedEvent[] events)
        {
            foreach (var e in events.Where(e => e.TimeCreated.Kind == DateTimeKind.Utc)) e.TimeCreated = DateTime.SpecifyKind(e.TimeCreated, DateTimeKind.Local);
            return new UserBehaviorAnalyticsEngine().Evaluate(events);
        }
        private static ParsedEvent[] Failures(int count, string user, string ip, int from = 0, int every = 0, int logonType = 3) =>
            Enumerable.Range(0, count).Select(i => LogonFailed(user, ip, from + i * every, logonType: logonType)).ToArray();
        private static ParsedEvent AtNight(ParsedEvent e, int hour)
        {
            e.TimeCreated = new DateTime(2026, 11, 20, hour, 30, 0, DateTimeKind.Local);
            return e;
        }

        // ---------------------------------------------------------------- an ordinary day

        [Fact]
        public void A_user_who_opens_a_file_on_a_server_has_not_logged_on_at_two_stations()
        {
            // at the keyboard in the morning, then the drives on the server connect by themselves
            Assert.Empty(Rows(LoggedOn("ana", 2, "127.0.0.1"), LoggedOn("ana", 3, "192.0.2.31", 1, "SRV-FISIERE"), LoggedOn("ana", 3, "192.0.2.31", 2, "SRV-DOMENIU"), LoggedOn("ana", 3, "192.0.2.31", 3, "SRV-IMPRIMARE")));
        }

        [Fact]
        public void A_station_with_its_short_and_its_full_name_is_one_station() =>
            Assert.Empty(Rows(LoggedOn("ana", 2, "127.0.0.1"), LoggedOn("ana", 7, "127.0.0.1", 5, "LAB-PC.lab.local")));

        [Fact]
        public void Local_accounts_that_share_only_a_name_are_not_one_account()
        {
            ParsedEvent Local(string station, int minute)
            {
                var e = LoggedOn("operator", 2, "127.0.0.1", minute, station);
                e.Message = e.Message.Replace("Account Domain:\t\tLAB", "Account Domain:\t\t" + station);
                e.XmlData = e.XmlData!.Replace("<Data Name=\"TargetDomainName\">LAB<", $"<Data Name=\"TargetDomainName\">{station}<").Replace("<Data Name='TargetDomainName'>LAB<", $"<Data Name='TargetDomainName'>{station}<");
                return e;
            }
            Assert.Empty(Rows(Local("LAB-PC", 0), Local("LAB-PC2", 4)));
        }

        [Fact]
        public void Three_mistyped_passwords_in_a_month_are_not_a_guessed_password()
        {
            const int day = 24 * 60;
            Assert.Empty(Rows(LogonFailed("ana", "127.0.0.1", 0, logonType: 2), LoggedOn("ana", 2, "127.0.0.1", 1), LogonFailed("ana", "127.0.0.1", 9 * day, logonType: 2), LoggedOn("ana", 2, "127.0.0.1", 9 * day + 1),
                              LogonFailed("ana", "127.0.0.1", 20 * day, logonType: 2), LoggedOn("ana", 2, "127.0.0.1", 20 * day + 1)));
        }

        [Fact]
        public void Three_mistyped_passwords_in_a_row_are_only_an_information()
        {
            var row = Assert.Single(Rows([.. Failures(3, "ana", "127.0.0.1", logonType: 2), LoggedOn("ana", 2, "127.0.0.1", 1)]));
            Assert.Equal("Info", row.Severity);
            Assert.Contains("3 autentificări eșuate", row.Description);
            Assert.Contains("greșit", row.Description);
        }

        [Fact]
        public void Refusals_for_an_expired_password_are_not_wrong_passwords()
        {
            var refused = Enumerable.Range(0, 30).Select(i => LogonFailed("ana", "127.0.0.1", 0, "0xc0000071", 2));
            Assert.Empty(Rows([.. refused, LoggedOn("ana", 2, "127.0.0.1", 1)]));
        }

        [Fact]
        public void A_logon_at_the_keyboard_says_nothing_about_failures_that_came_from_another_computer() =>
            Assert.DoesNotContain(Rows([.. Failures(12, "ana", "192.0.2.99"), LoggedOn("ana", 2, "127.0.0.1", 1)]), r => r.Severity != "Info");

        [Fact]
        public void Failures_on_one_station_and_a_logon_on_another_are_not_joined() =>
            Assert.Empty(Rows([.. Failures(8, "ana", "192.0.2.31"), LoggedOn("ana", 3, "192.0.2.31", 1, "SRV-FISIERE")]));

        [Fact]
        public void A_program_with_the_old_password_next_to_its_owner_is_named_among_the_causes()
        {
            // the station knocks at the server with the saved old password while its user enters with the new one; the log shows only failures and then a logon (decision T11-8: one severity)
            var events = new List<ParsedEvent> { LoggedOn("ana", 3, "192.0.2.31", 0) };
            events.AddRange(Failures(40, "ana", "192.0.2.31", 1));
            events.Add(LoggedOn("ana", 3, "192.0.2.31", 3));
            var row = Assert.Single(Rows([.. events]));
            Assert.Equal("High", row.Severity);
            Assert.Contains("un program care o folosea pe cea veche", row.Description);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public void Services_tasks_and_mapped_drives_at_night_are_not_listed(int type) => Assert.Empty(Rows(AtNight(LoggedOn("ana", type), 2)));

        [Fact]
        public void Windows_and_computer_accounts_are_not_persons() =>
            Assert.Empty(Rows(AtNight(LoggedOn("SYSTEM", 2), 2), AtNight(LoggedOn("LAB-PC$", 2), 2), AtNight(LoggedOn("DWM-7", 2), 2), AtNight(LoggedOn("UMFD-12", 2), 3)));

        // ---------------------------------------------------------------- what is worth a question

        [Fact]
        public void A_night_logon_names_the_station_and_how_it_was_done()
        {
            var row = Assert.Single(Rows(AtNight(LoggedOn("ana", 10, "192.0.2.31"), 2), AtNight(LoggedOn("ana", 2, station: "LAB-PC2"), 3)));
            Assert.Equal("Info", row.Severity);
            Assert.Contains("LAB-PC", row.Description);
            Assert.Contains("LAB-PC2", row.Description);
            Assert.Contains("Remote Desktop", row.Description);
            Assert.Contains("ora acestui calculator", row.Description);
            // without a defined programme nobody can say that the hour is outside it
            Assert.DoesNotContain("în afara orelor", row.AnomalyType + row.Description);
        }

        [Fact]
        public void The_same_account_at_two_keyboards_is_a_question_and_not_an_accusation()
        {
            var row = Assert.Single(Rows(LoggedOn("ana", 2, "127.0.0.1"), LoggedOn("ana", 2, "127.0.0.1", 5, "LAB-PC2")));
            Assert.Equal("Low", row.Severity);
            Assert.Contains("LAB-PC", row.Workstation);
            Assert.Contains("LAB-PC2", row.Workstation);
            Assert.Contains("5 minute", row.Description);
            Assert.Contains("la tastatură", row.Description);
        }

        [Fact]
        public void Remote_Desktop_to_another_station_is_only_an_information() =>
            Assert.Equal("Info", Assert.Single(Rows(LoggedOn("ana", 2, "127.0.0.1"), LoggedOn("ana", 10, "192.0.2.31", 4, "SRV-FISIERE"))).Severity);

        [Fact]
        public void One_account_over_the_network_on_many_stations_in_a_quarter_of_an_hour_is_shown()
        {
            var many = Enumerable.Range(1, 6).Select(i => LoggedOn("admin.lab", 3, "192.0.2.66", i, $"LAB-PC{i}")).ToArray();
            var row = Assert.Single(Rows(many));
            Assert.Equal("Medium", row.Severity);
            Assert.Contains("6 calculatoare", row.Description);
            Assert.Contains("192.0.2.66", row.Description);
            Assert.Contains("administrator", row.Description);   // the honest explanation stands next to the bad one
        }

        [Fact]
        public void A_guessed_password_is_a_serious_finding_with_its_numbers()
        {
            var row = Assert.Single(Rows([.. Failures(25, "admin.lab", "203.0.113.7"), LoggedOn("admin.lab", 3, "203.0.113.7", 2)]));
            Assert.Equal("High", row.Severity);
            Assert.Contains("25 de autentificări eșuate", row.Description);
            Assert.Contains("203.0.113.7", row.Description);
            Assert.Equal("LAB-PC", row.Workstation);
        }

        [Fact]
        public void A_password_guessed_slowly_is_seen_as_well()
        {
            // one attempt every four minutes stays under every limit that counts ten minutes
            var row = Assert.Single(Rows([.. Failures(60, "admin.lab", "203.0.113.7", 0, 4), LoggedOn("admin.lab", 10, "203.0.113.7", 60 * 4)]));
            Assert.Equal("High", row.Severity);
            Assert.Contains("60 de autentificări eșuate", row.Description);
        }

        [Fact]
        public void Five_failures_and_a_logon_are_a_question_for_the_owner_of_the_account()
        {
            var row = Assert.Single(Rows([.. Failures(5, "ana", "192.0.2.31"), LoggedOn("ana", 3, "192.0.2.31", 1)]));
            Assert.Equal("High", row.Severity);
            Assert.Contains("Întrebați titularul", row.Description);
        }

        // ---------------------------------------------------------------- translated Windows, invented names, missing fields

        [Fact]
        public void The_fields_are_read_from_the_event_and_not_from_an_English_message()
        {
            var events = Failures(25, "admin.lab", "203.0.113.7").Append(LoggedOn("admin.lab", 3, "203.0.113.7", 2)).Select(Translated).ToArray();
            Assert.Equal("High", Assert.Single(Rows(events)).Severity);
        }

        [Fact]
        public void An_event_without_a_time_is_not_placed_in_the_night()
        {
            var e = LoggedOn("ana", 2);
            e.TimeCreated = default;
            Assert.Empty(new UserBehaviorAnalyticsEngine().Evaluate([e], new WorkingHours(new TimeOnly(8, 0), new TimeOnly(18, 0))));
        }

        [Fact]
        public void The_most_serious_row_stands_first()
        {
            var rows = Rows([AtNight(LoggedOn("ana", 2), 2), .. Failures(25, "admin.lab", "203.0.113.7"), LoggedOn("admin.lab", 3, "203.0.113.7", 2)]);
            Assert.Equal(["High", "Info"], rows.Select(r => r.Severity));
        }
    }
}
