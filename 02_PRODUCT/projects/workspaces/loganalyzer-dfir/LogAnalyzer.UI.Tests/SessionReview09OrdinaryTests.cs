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
    /// <summary>certutil asking Windows Update is ordinary; a service from a share is not Low.</summary>
    public class SessionReview09OrdinaryTests
    {
        private const string Sys = @"C:\Windows\System32\";
        [Theory]
        [InlineData("certutil -verifyctl -f -split http://ctldl.windowsupdate.com/msdownload/update/v3/static/trustedr/en/disallowedcertstl.cab")]
        [InlineData("certutil -verifyctl AuthRoot")]
        public void Verifying_the_trust_list_from_microsoft_is_ordinary(string line) => Assert.Null(EventRules.Judge(Started(Sys + "certutil.exe", line)));

        [Theory]
        [InlineData("certutil -verifyctl -f -split http://203.0.113.9/x.cab")]
        [InlineData("certutil -verifyctl -f http://windowsupdate.com.example.net/x.cab")]
        [InlineData("certutil -urlcache -f http://ctldl.windowsupdate.com/x.cab")]
        public void Another_host_or_another_verb_is_still_high(string line) => Assert.Equal("High", EventRules.Judge(Started(Sys + "certutil.exe", line))?.Severity);

        [Fact]
        public void A_service_whose_program_is_on_a_share_is_at_least_medium() =>
            Assert.Equal("Medium", EventRules.Judge(ServiceInstalled("s", @"\\host\ADMIN$\x.exe"))?.Severity);

        [Fact]
        public void After_a_network_logon_it_is_high_in_the_alerts_and_in_the_correlation()
        {
            var logon = Event(4624, Security, "Security", "An account was successfully logged on.",
                Data(("TargetUserSid", "S-1-5-21-1-2-3-1104"), ("TargetUserName", "ana"), ("LogonType", "3"), ("IpAddress", "192.0.2.9")));
            var service = ServiceInstalled("s", @"\\host\ADMIN$\x.exe");
            Assert.Equal("High", Assert.Single(new AnalysisEngine().AnalyzeEvents([logon, service]), i => i.Title.Contains("Serviciu")).Severity);
            Assert.Equal("High", Assert.Single(new SigmaCorrelationEngine().CorrelateEvents([logon, service])).Severity);
            Assert.Equal("Medium", Assert.Single(new AnalysisEngine().AnalyzeEvents([service])).Severity);
        }
    }
}
