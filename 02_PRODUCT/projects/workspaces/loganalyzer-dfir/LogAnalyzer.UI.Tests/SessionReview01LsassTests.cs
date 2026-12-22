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
    /// <summary>A memory read of LSASS by a program from outside Windows and Program Files is seen.</summary>
    public class SessionReview01LsassTests
    {
        private const string Sys = @"C:\Windows\System32\";
        private const string Lsass = Sys + "lsass.exe";
        private const string Unknown = @"C:\Windows\SYSTEM32\ntdll.dll+9d4e4|UNKNOWN(00000225A1B2C3D4)";

        [Theory]
        [InlineData(@"C:\Users\user\Desktop\m.exe", "0x1010", "Medium")]
        [InlineData(@"C:\t\m.exe", "0x1010", "Medium")]
        [InlineData(@"D:\tools\m.exe", "0x1fffff", "Medium")]
        public void A_memory_read_from_outside_the_system_folders_is_to_be_checked(string source, string mask, string severity)
        {
            var hit = EventRules.Judge(ProcessOpened(source, Lsass, mask));
            Assert.Equal(severity, hit?.Severity);
            Assert.Equal("T1003.001", hit!.Technique);
        }

        [Theory]
        [InlineData(@"C:\t\m.exe", "0x1fffff")]
        [InlineData(@"C:\Users\user\Desktop\m.exe", "0x1010")]
        public void With_code_of_no_file_in_the_call_trace_it_is_high(string source, string mask) =>
            Assert.Equal("High", EventRules.Judge(ProcessOpened(source, Lsass, mask, Unknown))?.Severity);

        [Theory]
        [InlineData(Sys + "Taskmgr.exe")]
        [InlineData(Sys + @"wbem\wmiprvse.exe")]
        [InlineData(Sys + "svchost.exe")]
        [InlineData(Sys + "csrss.exe")]
        [InlineData(Sys + "wininit.exe")]
        [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.2011.6-0\MsMpEng.exe")]
        [InlineData(@"C:\Program Files\Antivirus\av.exe")]
        [InlineData(@"C:\Program Files (x86)\Backup\agent.exe")]
        public void Honest_readers_in_the_system_folders_are_not_alerted(string source) =>
            Assert.Null(EventRules.Judge(ProcessOpened(source, Lsass, "0x1010")));

        [Fact]
        public void Process_explorer_from_downloads_is_at_most_medium_and_says_the_honest_cause()
        {
            var hit = EventRules.Judge(ProcessOpened(@"C:\Users\admin\Downloads\procexp64.exe", Lsass, "0x1fffff"))!;
            Assert.Equal("Medium", hit.Severity);
            Assert.Contains("Process Explorer", hit.Explanation);
        }

        [Fact]
        public void An_access_without_the_memory_right_is_not_alerted() =>
            Assert.Null(EventRules.Judge(ProcessOpened(@"C:\t\m.exe", Lsass, "0x1000", Unknown)));
    }
}
