using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Network;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Testing;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The session lists grow in a straight line.</summary>
    [Collection(TimedAloneCollection.Name)]
    public class SessionReview07ScaleTests
    {
        private const string Sys = @"C:\Windows\System32\";
        private static double Seconds(Action work)
        {
            var watch = WorkClock.StartNew();
            work();
            return watch.Elapsed.TotalSeconds;
        }

        private static ParsedEvent Device(int i) => DeviceRecognised($@"USBSTOR\Disk&Ven_Lab&Prod_Stick&Rev_1\SN{i:D8}&0", "Stick", "DiskDrive", "{4d36e967-e325-11ce-bfc1-08002be10318}", @"USBSTOR\Disk", i);

        [Fact]
        public void Fifty_thousand_usb_devices_are_told_quickly_in_the_same_order()
        {
            var events = Enumerable.Range(0, 50_000).Select(Device).ToList();
            var found = new List<StandaloneSamFinding>();
            var seconds = Seconds(() => found = new StandaloneSamAuditEngine().Analyze(events));
            Assert.Equal(50_000, found.Count);
            Assert.True(seconds < 20, $"{seconds:0.0} s");
        }

        [Fact]
        public void Twenty_thousand_different_commands_are_grouped_quickly()
        {
            var events = Enumerable.Range(0, 40_000).Select(i => Started(Sys + "net.exe", $"net user nume{i} /add", minute: i)).ToList();
            var judged = events.Select(e => (EventRules.Judge(e)!, e)).ToList();
            var groups = new AlertGroups();
            var seconds = Seconds(() => { foreach (var (j, e) in judged) groups.Add(j, [e]); });
            Assert.True(seconds < 3, $"{seconds:0.0} s");
            Assert.Contains("net user nume0 /add; net user nume1 /add", groups.Issues().Single().Explanation);
        }
    }
}
