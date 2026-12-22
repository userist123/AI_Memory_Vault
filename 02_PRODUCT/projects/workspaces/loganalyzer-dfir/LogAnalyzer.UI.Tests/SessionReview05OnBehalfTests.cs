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
    /// <summary>Who started a program and for whom are two things.</summary>
    public class SessionReview05OnBehalfTests
    {
        private const string Sys = @"C:\Windows\System32\";
        private static ParsedEvent For(string target) =>
            Event(4688, Security, "Security", "A new process has been created.",
                Data(("SubjectUserSid", "S-1-5-18"), ("SubjectUserName", Host + "$"), ("SubjectDomainName", "LAB"), ("NewProcessName", Sys + "vssadmin.exe"),
                     ("CommandLine", "vssadmin.exe delete shadows /all /quiet"), ("TargetUserSid", "S-1-5-21-1-2-3-1104"), ("TargetUserName", target), ("TargetDomainName", "LAB")));

        [Fact]
        public void The_account_the_program_was_started_for_is_named()
        {
            var e = For("ana");
            var judged = EventRules.Judge(e)!;
            Assert.Contains("pentru contul „LAB\\ana”", judged.Explanation);
            var plain = new LiveSecurityMonitoringEngine().EvaluateLiveEvent(e)!.Plain;
            Assert.Contains("Windows", plain);
            Assert.Contains("pentru contul „ana”", plain);
        }

        [Theory]
        [InlineData("-")]
        [InlineData("LAB-PC$")]
        public void Without_another_target_nothing_is_added(string target) => Assert.DoesNotContain("pentru contul", EventRules.Judge(For(target))!.Explanation);
    }
}
