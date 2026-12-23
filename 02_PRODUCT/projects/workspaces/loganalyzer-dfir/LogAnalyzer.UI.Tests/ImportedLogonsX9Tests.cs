using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>
    /// Wrong passwords and then a logon of the same account are one alert, with the same severity and the same words in the alerts, in the scenarios and among the logons to check; the same
    /// logon read from two exported files counts once and is never two stations.
    /// </summary>
    public class ImportedLogonsX9Tests
    {
        private const string Title = "Parole greșite urmate de o autentificare reușită a aceluiași cont";

        private static ParsedEvent At(ParsedEvent e, int seconds)
        {
            e.TimeCreated = T0.AddSeconds(seconds);
            return e;
        }

        private static IEnumerable<ParsedEvent> Failures(string user, string ip, int count, int from = 0) => Enumerable.Range(0, count).Select(i => At(LogonFailed(user, ip), from + i * 20));

        /// <summary>The row of a list exported without the column of the computer: only the message.</summary>
        private static ParsedEvent Unnamed(ParsedEvent e, string station = "necunoscută") => new() { EventId = e.EventId, ProviderName = e.ProviderName, MachineName = station, TimeCreated = e.TimeCreated, Message = e.Message, Level = e.Level };

        private static ParsedEvent Numbered(ParsedEvent e, int record)
        {
            e.XmlData = e.XmlData!.Replace("<Channel>", $"<EventRecordID>{record}</EventRecordID><Channel>", StringComparison.Ordinal);
            return e;
        }

        private static List<DetectedIssue> Alerts(IEnumerable<ParsedEvent> events) => new AnalysisEngine().AnalyzeEvents(events).Where(i => i.Title.Contains("utentific", StringComparison.Ordinal)).ToList();

        [Fact]
        public void A_logon_after_wrong_passwords_is_one_alert_with_one_severity_and_the_same_words_everywhere()
        {
            ParsedEvent[] events = [.. Failures("admin.lab", "203.0.113.7", 12), At(LoggedOn("admin.lab", 10, "203.0.113.7"), 300)];

            var alert = Assert.Single(Alerts(events));
            Assert.Equal((Title, "High", 13), (alert.Title, alert.Severity, alert.MatchCount));
            Assert.StartsWith("Cineva a intrat cu contul „LAB\\admin.lab”, pe [LAB-PC], după 12 parole greșite încercate din sursa 203.0.113.7.", alert.Explanation);
            Assert.Contains("12 autentificări eșuate", alert.Explanation);
            Assert.Contains("schimbați parola contului", alert.Explanation);
            Assert.DoesNotContain("și-a uitat parola", alert.Explanation);

            var scenario = Assert.Single(new SigmaCorrelationEngine().CorrelateEvents(events));
            Assert.Equal((Title, "High"), (scenario.AttackScenario, scenario.Severity));
            Assert.StartsWith(scenario.Description, alert.Explanation);
            Assert.Contains("schimbați parola contului", scenario.ContainmentActionRo);

            var row = Assert.Single(new UserBehaviorAnalyticsEngine().Evaluate(events), r => r.Severity != "Info");
            Assert.Equal((Title, "High", alert.Explanation), (row.AnomalyType, row.Severity, row.Description));
        }

        [Fact]
        public void Wrong_passwords_before_the_counted_ones_are_told_in_the_same_alert_and_not_in_a_second_one()
        {
            // half an hour of attempts: the ten minutes before the logon are the series, the rest is said next to it
            ParsedEvent[] events = [.. Enumerable.Range(0, 30).Select(i => At(LogonFailed("ana", "203.0.113.7"), i * 60)), At(LoggedOn("ana", 3, "203.0.113.7"), 30 * 60)];
            var alert = Assert.Single(Alerts(events));
            Assert.Equal(("High", 31), (alert.Severity, alert.MatchCount));
            Assert.Contains("după 11 parole greșite", alert.Explanation);
            Assert.Contains("contul mai avea 19 autentificări eșuate din aceeași sursă", alert.Explanation);
        }

        [Fact]
        public void The_mild_words_stay_for_a_series_without_a_logon_and_say_what_is_known_about_one()
        {
            var alone = Assert.Single(Alerts(Failures("ana", "203.0.113.7", 12)));
            Assert.Equal("Medium", alone.Severity);
            Assert.Contains("nu se poate spune dacă cineva a intrat după ele", alone.Explanation);

            var nobody = Assert.Single(Alerts([.. Failures("ana", "203.0.113.7", 12), At(LoggedOn("ion", 2, "127.0.0.1"), 400)]));
            Assert.Contains("După ele, contul nu mai are nicio autentificare reușită în evenimentele citite.", nobody.Explanation);

            // the owner enters at the keyboard while somebody else guesses from outside: a fact on the alert, not the end of the series
            var owner = Assert.Single(Alerts([.. Failures("ana", "203.0.113.7", 12), At(LoggedOn("ana", 2, "127.0.0.1"), 400)]));
            Assert.Equal("Medium", owner.Severity);
            Assert.Contains("După ele, contul a intrat la 2026-11-20 09:06:40", owner.Explanation);
        }

        [Fact]
        public void A_slow_guessing_of_another_day_keeps_its_own_row_next_to_a_quick_one()
        {
            const int day = 24 * 60;
            var slow = Enumerable.Range(0, 60).Select(i => LogonFailed("ana", "203.0.113.7", day + i * 4));
            var rows = new UserBehaviorAnalyticsEngine().Evaluate([.. Failures("ana", "203.0.113.7", 6), LoggedOn("ana", 3, "203.0.113.7", 3), .. slow, LoggedOn("ana", 3, "203.0.113.7", day + 60 * 4)]).Where(r => r.Severity != "Info").ToList();
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => r.AnomalyType == Title && r.Description.Contains("după 6 parole greșite", StringComparison.Ordinal));
            Assert.Contains(rows, r => r.Description.Contains("60 de autentificări eșuate", StringComparison.Ordinal));
        }

        [Fact]
        public void One_password_tried_on_many_accounts_names_the_account_that_got_in_from_the_same_source()
        {
            ParsedEvent[] tried = [.. Enumerable.Range(0, 12).Select(i => At(LogonFailed("cont" + i, "203.0.113.7"), i * 10))];
            Assert.DoesNotContain("a intrat apoi", Assert.Single(Alerts([.. tried, At(LoggedOn("cont3", 3, "192.0.2.31"), 200), At(LoggedOn("ion", 3, "203.0.113.7"), 200)])).Explanation);
            var alert = Assert.Single(Alerts([.. tried, At(LoggedOn("cont3", 3, "203.0.113.7"), 200)]));
            Assert.Equal("High", alert.Severity);
            Assert.Contains("Din aceeași sursă a intrat apoi unul dintre ele (Security 4624): „cont3”.", alert.Explanation);
        }

        [Fact]
        public void The_same_logon_in_two_exports_counts_once_and_is_no_second_station()
        {
            List<ParsedEvent> log = [.. Failures("ana", "203.0.113.7", 12), At(LoggedOn("ana", 2, "203.0.113.7"), 300)];
            ParsedEvent[] both = [.. log, .. log.Skip(7).Select(e => Unnamed(e))];

            var alert = Assert.Single(Alerts(both));
            Assert.Equal(("High", 13), (alert.Severity, alert.MatchCount));
            Assert.Contains("după 12 parole greșite", alert.Explanation);
            Assert.DoesNotContain("necunoscut", alert.Explanation);
            Assert.Equal(13, Assert.Single(new SigmaCorrelationEngine().CorrelateEvents(both)).InvolvedEventsCount);
            var row = Assert.Single(new UserBehaviorAnalyticsEngine().Evaluate(both), r => !r.AnomalyType.Contains("context", StringComparison.Ordinal));
            Assert.Equal((Title, "LAB-PC"), (row.AnomalyType, row.Workstation));
        }

        [Theory]
        [InlineData("necunoscută")]
        [InlineData("-")]
        [InlineData("")]
        [InlineData("localhost")]
        public void A_row_without_a_station_never_puts_a_person_at_two_computers(string station)
        {
            // another minute, so it is another logon: still nothing says at which computer
            var rows = new UserBehaviorAnalyticsEngine().Evaluate([LoggedOn("ana", 2, "127.0.0.1"), Unnamed(LoggedOn("ana", 2, "127.0.0.1", 4), station)]);
            Assert.DoesNotContain(rows, r => r.AnomalyType.Contains("două stații", StringComparison.Ordinal));
            Assert.All(rows, r => Assert.DoesNotContain("necunoscut", r.Description + r.Workstation));
        }

        [Fact]
        public void A_file_read_twice_counts_its_records_once_and_several_attempts_in_one_second_stay_several()
        {
            ParsedEvent[] Read() => [.. Enumerable.Range(0, 6).Select(i => Numbered(LogonFailed("ana", "203.0.113.7"), 100 + i))];
            Assert.Equal(6, OneLogon.Once([.. Read(), .. Read()]).Count);
            Assert.Equal(6, OneLogon.Once([.. Read(), .. Read().Select(e => Unnamed(e))]).Count);
            // more attempts in the list than in the log: the ones the log does not have stay
            Assert.Equal(8, OneLogon.Once([.. Read(), .. Read().Select(e => Unnamed(e)), Unnamed(LogonFailed("ana", "203.0.113.7")), Unnamed(LogonFailed("ana", "203.0.113.7"))]).Count);
            // the same second and account on another station, from another address or for another account are other logons
            var other = LogonFailed("ana", "203.0.113.7");
            other.MachineName = "LAB-PC2";
            Assert.Equal(9, OneLogon.Once([.. Read(), other, Unnamed(LogonFailed("ana", "203.0.113.9")), Unnamed(LogonFailed("ion", "203.0.113.7"))]).Count);
        }
    }
}
