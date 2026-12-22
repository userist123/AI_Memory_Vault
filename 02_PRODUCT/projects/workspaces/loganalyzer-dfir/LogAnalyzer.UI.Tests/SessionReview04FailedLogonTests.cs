using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.Infrastructure;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Only a wrong password or an unknown name is a guess; another refusal is told by its reason.</summary>
    public class SessionReview04FailedLogonTests
    {
        private const string Sys = @"C:\Windows\System32\";
        private static ParsedEvent Refused(string user, string? status, string? sub, int minute = 0) =>
            Event(4625, Security, "Security", "An account failed to log on.",
                Data(("TargetUserName", user), ("Status", status), ("SubStatus", sub), ("IpAddress", "192.0.2.7"), ("LogonType", "3")), minute);

        private static List<DetectedIssue> Live(IEnumerable<ParsedEvent> events)
        {
            var rules = new LiveSecurityMonitoringEngine();
            return events.Select(rules.EvaluateLiveEvent).Where(a => a is not null).Select(a => a!).ToList();
        }

        [Theory]
        [InlineData("0xc000005e", "0x0", "controler de domeniu")]
        [InlineData("0xc0000234", "0x0", "blocat")]
        [InlineData("0xc000006d", "0xc0000071", "parolă expirată")]
        [InlineData("0xc000006e", "0xc0000072", "dezactivat")]
        [InlineData("0xc000006f", "0x0", "orelor permise")]
        [InlineData("0xc0000070", "0x0", "stație")]
        [InlineData("0xc0000193", "0x0", "cont expirat")]
        public void Another_refusal_is_no_guess_and_names_its_reason(string status, string sub, string reason)
        {
            var same = Enumerable.Range(0, 6).Select(i => Refused("ana", status, sub)).ToList();
            var many = Enumerable.Range(0, 12).Select(i => Refused("u" + i, status, sub)).ToList();
            Assert.Empty(Live(same));
            if (status == "0xc0000234")   // wave 10: many locked accounts tried from one source are told; they are still no password guess
            {
                Assert.Equal("Încercări pe multe conturi blocate, din aceeași sursă", Assert.Single(Live(many).Select(a => a.Title).Distinct()));
                Assert.Contains(reason, Assert.Single(FailedLogons.Judge(same)).Judgement.Explanation);
                return;
            }
            Assert.Empty(Live(many));
            var told = Assert.Single(FailedLogons.Judge(many)).Judgement;
            Assert.Equal("Info", told.Severity);
            Assert.Contains(reason, told.Explanation);
        }

        [Theory]
        [InlineData("0xc000006d", "0xc000006a")]
        [InlineData("0xc000006d", "0xc0000064")]
        [InlineData("0xc000006d", "0x0")]
        [InlineData("0xC000006D", "0xC000006A")]
        [InlineData(null, null)]
        public void A_wrong_password_or_name_still_counts(string? status, string? sub)
        {
            Assert.NotEmpty(Live(Enumerable.Range(0, 5).Select(_ => Refused("ana", status, sub))));
            Assert.Contains(Live(Enumerable.Range(0, 10).Select(i => Refused("u" + i, status, sub))), a => a.MitreTechniqueId == "T1110.003");
        }
    }
}
