using System;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Review Z1-M1: a service account with a stale password. The time grows with the number of events, not with its square.</summary>
    public class SessionScaleZ1Tests
    {
        private static readonly DateTime From = new(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc);

        private static ParsedEvent Logon(int id, int second, string ip, string extra = "") => new()
        {
            EventId = id, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = From.AddSeconds(second), Message = "",
            XmlData = $"<Event><EventData><Data Name='TargetUserName'>svc</Data><Data Name='LogonType'>3</Data><Data Name='IpAddress'>{ip}</Data>{extra}</EventData></Event>",
        };

        /// <summary>Six wrong passwords ten seconds apart, then a logon from the same address, again and again.</summary>
        private static ParsedEvent[] Stale(int events) =>
            Enumerable.Range(0, events).Select(i => i % 7 == 6 ? Logon(4624, i * 10, "203.0.113.9") : Logon(4625, i * 10, "203.0.113.9")).ToArray();

        /// <summary>Every logon comes from another address than the failures, so no series is ever closed: the case that read all failures again.</summary>
        private static ParsedEvent[] Elsewhere(int events) =>
            Enumerable.Range(0, events).Select(i => i % 2 == 1 ? Logon(4624, i * 10, "203.0.113.20") : Logon(4625, i * 10, "203.0.113.9")).ToArray();

        private static double Seconds(ParsedEvent[] events)
        {
            var clock = WorkClock.StartNew();
            new SigmaCorrelationEngine().CorrelateEvents(events);
            return clock.Elapsed.TotalSeconds;
        }

        [Fact]
        public void Four_times_the_events_do_not_take_sixteen_times_as_long()
        {
            Seconds(Elsewhere(500));   // warm up
            double small = Seconds(Elsewhere(4000)), large = Seconds(Elsewhere(16000));
            Assert.True(large < small * 9 + 0.5, $"{small:0.00} s / {large:0.00} s");
        }

        [Fact]
        public void Every_series_is_still_told_once_with_its_own_failures()
        {
            var found = new SigmaCorrelationEngine().CorrelateEvents(Stale(700));
            Assert.Equal(100, found.Count);
            Assert.All(found, f => Assert.Equal(7, f.InvolvedEventsCount));
        }
    }
}
