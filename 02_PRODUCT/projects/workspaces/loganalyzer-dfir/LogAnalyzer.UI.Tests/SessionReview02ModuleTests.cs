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
    /// <summary>A renamed Mimikatz is recognised by its module, with arguments too.</summary>
    public class SessionReview02ModuleTests
    {
        private const string Sys = @"C:\Windows\System32\";
        [Theory]
        [InlineData("m.exe \"lsadump::dcsync /user:krbtgt\" exit")]
        [InlineData("m.exe \"sekurlsa::pth /user:adm /ntlm:0\"")]
        [InlineData("m.exe \"SEKURLSA::LogonPasswords full\" exit")]
        [InlineData("m.exe 'lsadump::sam /system:s' exit")]
        [InlineData("m.exe \"privilege::debug\" \"sekurlsa::logonpasswords\" exit")]
        [InlineData("m.exe token::elevate")]
        public void A_module_with_arguments_is_a_password_command(string line)
        {
            var hit = EventRules.Judge(Started(@"C:\t\m.exe", line));
            Assert.Equal("High", hit?.Severity);
            Assert.Equal("T1003.001", hit!.Technique);
        }

        [Theory]
        [InlineData("app.exe \"privilege::debugger notes.txt\"")]
        [InlineData(@"app.exe C:\docs\sekurlsa::x.txt")]
        [InlineData("app.exe http://wiki/lsadump::dcsync")]
        [InlineData("findstr.exe \"sekurlsa::pth x\" a.log")]
        public void A_word_that_only_holds_the_name_is_not(string line) =>
            Assert.Null(EventRules.Judge(Started(Sys + line.Split(' ')[0], line)));
    }
}
