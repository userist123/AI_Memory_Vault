using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What stands behind a set of alerts: their attached events and their times. Nothing is searched by text.</summary>
    internal static class DetectionPivot
    {
        public static List<ParsedEvent> Events(IEnumerable<DetectedIssue> issues) =>
            issues.SelectMany(i => i.RelatedEvents ?? new()).Distinct().OrderByDescending(e => e.TimeCreated).ToList();

        /// <summary>UTC interval of an alert: its events together with the case finding it came from (a finding can begin before the first attached event); unknown stays unknown.</summary>
        public static (DateTime? First, DateTime? Last) Times(DetectedIssue issue, IReadOnlyList<Finding>? findings)
        {
            var t = Events([issue]).Where(e => e.TimeCreated != default).Select(e => e.TimeCreated.ToUniversalTime()).ToList();
            // IssuesFromFindings titles the alert „<FindingId> · <title>”
            var f = findings?.FirstOrDefault(x => issue.Title.StartsWith(x.FindingId + " · ", StringComparison.Ordinal));
            foreach (var seen in new[] { f?.FirstSeenUtc, f?.LastSeenUtc }) if (seen is { } at) t.Add(at.UtcDateTime);
            return t.Count > 0 ? (t.Min(), t.Max()) : (null, null);
        }

        public static string Note(int alerts, int events, string what) => events > 0
            ? $"Se arată cele {events} evenimente atașate celor {alerts} alerte pentru {what}."
            : $"Cele {alerts} alerte pentru {what} nu au evenimente atașate, deci lista de evenimente nu poate fi filtrată. Vedeți alertele pe pagina „Amenințări și detecții”.";
    }
}
