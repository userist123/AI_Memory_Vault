using System;
using System.Globalization;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;

namespace LogAnalyzer.Core.Services
{
    /// <summary>How the exports write the severity and the event times of an alert, the same in PDF, CSV, STIX and MISP.</summary>
    public static class ExportText
    {
        /// <summary>The Romanian word of a severity written by the engines in English; anything else is returned as it is.</summary>
        public static string Severity(string? value)
        {
            var v = (value ?? "").Trim();
            if (v.StartsWith("Info", StringComparison.OrdinalIgnoreCase)) v = "Info";
            return Enum.TryParse<Severity>(v, true, out var s) && Enum.IsDefined(s) && !int.TryParse(v, out _) ? SeverityLabels.Romanian(s) : v;
        }

        /// <summary>
        /// The first and the last event of an alert, in UTC; null when the alert has no dated event (never the time of the export). The attached
        /// events of a capped alert always include its first and its last one; an alert made from a finding of a case has no attached events and
        /// says itself when it was last seen (<see cref="DetectedIssue.LastSeenUtc"/>).
        /// </summary>
        public static (DateTime First, DateTime Last)? Times(DetectedIssue issue)
        {
            if (issue.CreatedAt == default) return null;
            var first = EventTimeText.ToUtc(issue.CreatedAt);
            var last = (issue.RelatedEvents ?? []).Select(e => e.TimeCreated).Append(issue.LastSeenUtc ?? default)
                .Where(t => t != default).Select(EventTimeText.ToUtc).Append(first).Max();
            return (first, last);
        }

        /// <summary>ISO 8601 in UTC, as STIX and MISP want a time.</summary>
        public static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        /// <summary>One sentence with the severity and the event times of an alert.</summary>
        public static string Facts(DetectedIssue issue) =>
            $"Severitate: {Severity(issue.Severity)}. " + (Times(issue) is not { } t ? "Ora evenimentului: necunoscută."
                : t.First == t.Last ? $"Ora evenimentului (UTC): {Iso(t.First)}."
                : $"Primul eveniment (UTC): {Iso(t.First)}; ultimul: {Iso(t.Last)}.");
    }
}
