using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>One record without a time, or many in one window, never ends or stalls the session correlation.</summary>
    public class SessionUntimedM2Tests
    {
        private static readonly DateTime Start = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

        private static ParsedEvent Logon(int id, DateTime at, string user = "ana", string? address = "10.0.0.7")
        {
            var e = WindowsEvents.Event(id, WindowsEvents.Security, "Security", "", WindowsEvents.Data(("TargetUserName", user), ("LogonType", "3"), ("IpAddress", address ?? "-")));
            e.TimeCreated = at;
            return e;
        }

        private static IEnumerable<ParsedEvent> Wrong(int n, string user = "ana") => Enumerable.Range(0, n).Select(i => Logon(4625, Start.AddSeconds(i), user));

        [Fact]
        public void A_logon_without_a_time_does_not_end_the_analysis_and_is_told()
        {
            var found = new SigmaCorrelationEngine().CorrelateEvents([.. Wrong(6), Logon(4624, default), .. Wrong(6, "ion"), Logon(4624, Start.AddMinutes(1), "ion")]);
            Assert.Equal("High", Assert.Single(found, f => f.Description.Contains("ion")).Severity);
            var unordered = Assert.Single(found, f => f.Description.Contains("„ana”"));
            Assert.Equal("Low", unordered.Severity);
            Assert.Contains("nu are oră", unordered.Description);
        }

        [Fact]
        public void The_series_and_its_first_time_are_as_before()
        {
            var found = Assert.Single(new SigmaCorrelationEngine().CorrelateEvents(
                [.. Wrong(5), Logon(4625, Start.AddSeconds(9), address: "10.9.9.9"), Logon(4625, Start.AddSeconds(10), address: null), Logon(4624, Start.AddMinutes(1))]));
            Assert.Equal(7, found.InvolvedEventsCount);
            Assert.Equal(Start, found.FirstEventUtc);
        }

        [Fact]
        public void Many_logons_in_one_window_are_counted_quickly()
        {
            var events = new List<ParsedEvent>();
            for (int i = 0; i < 16000; i++) events.Add(Logon(4625, Start.AddMilliseconds(i), address: "10.0.0.8"));
            for (int i = 0; i < 16000; i++) events.Add(Logon(4624, Start.AddMilliseconds(16000 + i)));
            var watch = WorkClock.StartNew();
            Assert.Empty(new SigmaCorrelationEngine().CorrelateEvents(events));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        }

        /// <summary>The counting by groups gives what reading every failure for every logon gave.</summary>
        [Fact]
        public void Random_sessions_give_the_results_of_the_plain_reading()
        {
            string?[] addresses = [null, "10.0.0.7", "10.0.0.8"], names = [null, "PC-A", "PC-B"];
            for (int seed = 0; seed < 300; seed++)
            {
                var random = new Random(seed);
                var events = Enumerable.Range(0, 60).Select(_ =>
                {
                    int id = random.Next(5) == 0 ? 4624 : 4625;
                    var (address, name) = (addresses[random.Next(3)], names[random.Next(3)]);
                    var e = WindowsEvents.Event(id, WindowsEvents.Security, "Security", "",
                        WindowsEvents.Data(("TargetUserName", "ana"), ("LogonType", "3"), ("IpAddress", address ?? "-"), ("WorkstationName", name ?? "-")));
                    e.TimeCreated = Start.AddSeconds(random.Next(2400));
                    return (Event: e, Address: address, Name: name);
                }).OrderBy(x => x.Event.TimeCreated).ToList();

                var expected = new List<(int, DateTime, DateTime)>();
                var used = DateTime.MinValue;
                var window = LogAnalyzer.Core.Services.FailedLogons.Window;
                foreach (var s in events.Where(x => x.Event.EventId == 4624))
                {
                    var before = events.Where(f => f.Event.EventId == 4625 && f.Event.TimeCreated > used && f.Event.TimeCreated <= s.Event.TimeCreated
                        && (f.Address is not null && s.Address is not null ? f.Address == s.Address : f.Name is null || s.Name is null || f.Name == s.Name)).Select(f => f.Event.TimeCreated).ToList();
                    if (before.Count == 0 || s.Event.TimeCreated - before[^1] > window) continue;
                    var series = before.Where(t => before[^1] - t <= window).ToList();
                    if (series.Count < LogAnalyzer.Core.Services.FailedLogons.SameAccount) continue;
                    used = s.Event.TimeCreated;
                    expected.Add((series.Count + 1, series[0], s.Event.TimeCreated));
                }

                var found = new SigmaCorrelationEngine().CorrelateEvents(events.Select(x => x.Event).ToList())
                    .Select(f => (f.InvolvedEventsCount, f.FirstEventUtc, f.LastEventUtc)).ToList();
                Assert.True(expected.SequenceEqual(found), $"seed {seed}: {string.Join(";", expected)} / {string.Join(";", found)}");
            }
        }
    }
}
