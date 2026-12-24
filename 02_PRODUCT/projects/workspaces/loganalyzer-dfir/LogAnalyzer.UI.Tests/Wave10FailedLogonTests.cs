using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Network;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Wave 10: guessing does not disappear when the account locks; locked accounts and lockouts are told.</summary>
    public class Wave10FailedLogonTests
    {
        private const string One = "Autentificări eșuate repetate pentru același cont";
        private const string Many = "Autentificări eșuate pe multe conturi, din aceeași sursă";
        private const string ManyLocked = "Încercări pe multe conturi blocate, din aceeași sursă";

        /// <summary>„user w|l count [minute] [source]”, one group after another; w = wrong password, l = the account was locked.</summary>
        private static List<ParsedEvent> Events(string plan) => plan.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SelectMany(group =>
        {
            var p = group.Split(' ');
            var users = p[0].Contains('#') ? Enumerable.Range(0, int.Parse(p[0].Split('#')[1])).Select(i => p[0].Split('#')[0] + i).ToArray() : [p[0]];
            return users.SelectMany(u => Enumerable.Range(0, int.Parse(p[2])).Select(_ => Event(4625, Security, "Security", "An account failed to log on.",
                Data(("TargetUserName", u), ("Status", p[1] == "l" ? "0xc0000234" : "0xc000006d"), ("SubStatus", p[1] == "l" ? "0x0" : "0xc000006a"),
                    ("IpAddress", p.Length > 4 ? p[4] : "192.0.2.7"), ("LogonType", "3")), p.Length > 3 ? int.Parse(p[3]) : 0)));
        }).ToList();

        [Theory]
        [InlineData("ana w 5", One)]
        [InlineData("ana w 3 0; ana l 10 1", One)]
        [InlineData("ana w 1 0; ana l 4 1", One)]
        [InlineData("ana w 4 0; ana l 1 1", One)]
        [InlineData("svc l 10 0 127.0.0.1", "")]
        [InlineData("ana w 3 0; ana l 10 1 198.51.100.9", "")]
        [InlineData("ana w 4 0; ion l 10 1", "")]
        [InlineData("ana w 4 0; ana l 10 20", "")]
        [InlineData("u#12 l 1", ManyLocked)]
        [InlineData("u#9 l 1", "")]
        [InlineData("u#10 w 1 0; u#10 l 1 1", Many)]
        public void Session_and_live_count_the_same(string plan, string title)
        {
            var events = Events(plan);
            var session = FailedLogons.Judge(events).Where(j => j.Judgement.Severity != "Info").Select(j => j.Judgement.Title).Distinct().ToList();
            var rules = new LiveSecurityMonitoringEngine();
            var live = events.Select(rules.EvaluateLiveEvent).Where(a => a is not null).Select(a => a!.Title).Distinct().ToList();
            string[] expected = title.Length == 0 ? [] : [title];
            Assert.Equal(expected, session);
            Assert.Equal(expected, live);
        }

        [Fact]
        public void A_lockout_is_an_alert_of_its_own()
        {
            var e = Event(4740, Security, "Security", "A user account was locked out.", Data(("TargetUserName", "ana"), ("TargetDomainName", "LAB-WS02"), ("SubjectUserName", "LAB-DC$")));
            var alert = new LiveSecurityMonitoringEngine().EvaluateLiveEvent(e)!;
            Assert.Equal("Cont blocat de Windows", alert.Title);
            Assert.Contains("„ana”", alert.Explanation);
            Assert.Contains("LAB-WS02", alert.Explanation);
        }
    }
}
