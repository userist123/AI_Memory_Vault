using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Core.Services.Network;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Wave 10: a flood of small alerts does not push a grave one out of the live list.</summary>
    public class Wave10LiveListTests
    {
        private static DetectedIssue Alert(string severity, string title = "") => new() { Severity = severity, Title = title };

        [Fact]
        public void The_grave_alert_stays_and_what_left_is_counted_by_severity()
        {
            var list = new LiveAlertList(5);
            var shown = new List<DetectedIssue> { Alert("Critical", "grav") };
            for (int i = 0; i < 20; i++) { shown.Insert(0, Alert(i % 2 == 0 ? "Low" : "Info", $"mic {i}")); list.Trim(shown); }
            Assert.Equal(5, shown.Count);
            Assert.Contains(shown, a => a.Title == "grav");
            Assert.Equal(16, list.Removed);
            Assert.All(shown.Where(a => a.Title != "grav"), a => Assert.Equal("Low", a.Severity));   // the informational ones left first
            Assert.Equal(new[] { "mic 18", "mic 16", "mic 14", "mic 12" }, shown.Take(4).Select(a => a.Title));
            Assert.Contains("16 alerte", list.Note);
            Assert.Contains($"{ExportText.Severity("Low")}: 6, {ExportText.Severity("Info")}: 10", list.Note);
            list.Reset();
            Assert.Equal("", list.Note);
        }

        [Fact]
        public void With_only_grave_alerts_the_oldest_leaves()
        {
            var list = new LiveAlertList(2);
            var shown = new List<DetectedIssue> { Alert("High", "c"), Alert("High", "b"), Alert("High", "a") };
            list.Trim(shown);
            Assert.Equal(new[] { "c", "b" }, shown.Select(a => a.Title));
        }

        [Fact]
        public void The_isolated_station_is_named_by_its_module()
        {
            var decision = StationRoleResolver.Decide(EditionKind.Classified, null, new ModeDecision(AppMode.AirGapped, false, "", null!), System.DateTimeOffset.UnixEpoch);
            Assert.Contains(decision.Reasons, r => r.StartsWith("Modulul Insula "));
        }
    }
}
