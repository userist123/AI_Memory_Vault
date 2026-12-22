using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// The values that look like indicators in the text of ALL alerts of a session (IPv4 addresses, MD5 and SHA-256 strings). They are only
    /// extracted: nothing here says that a value is malicious. Test alerts are not detections and are not read.
    /// </summary>
    public static class SessionIndicators
    {
        /// <summary>At most this many distinct indicators are exported; the result says how many were found.</summary>
        public const int Cap = 1000;

        public sealed record Result(IReadOnlyList<IocItem> Indicators, int IssueCount, int Found)
        {
            public string Summary =>
                $"{RoText.Count(IssueCount, "alertă", "alerte")}, {RoText.Count(Indicators.Count, "indicator extras din text (neverificat)", "indicatori extrași din text (neverificați)")}"
                + (Found > Indicators.Count ? $"; lista este trunchiată: {Indicators.Count} din {Found} indicatori găsiți" : "");
        }

        private static readonly Regex Ipv4 = new(@"\b(?:(?:25[0-5]|2[0-4][0-9]|1?[0-9]{1,2})\.){3}(?:25[0-5]|2[0-4][0-9]|1?[0-9]{1,2})\b", RegexOptions.Compiled);
        private static readonly Regex Hash = new(@"\b[A-Fa-f0-9]{32}\b|\b[A-Fa-f0-9]{64}\b", RegexOptions.Compiled);

        /// <summary>This computer itself (loopback, 0.0.0.0) or an address a card gives itself without a network (link-local): nothing to look for elsewhere.</summary>
        private static bool IsLocalOnly(string ip) =>
            ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal) || ip == "0.0.0.0";

        public static Result Collect(IEnumerable<DetectedIssue> issues)
        {
            var list = (issues ?? []).Where(i => !i.IsTestAlert).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<IocItem>();
            foreach (var issue in list)
                foreach (var text in new[] { issue.Title, issue.Explanation, issue.Plain }.Concat(issue.RelatedEvents.Select(e => e.Message)))
                {
                    if (string.IsNullOrEmpty(text)) continue;
                    foreach (Match m in Ipv4.Matches(text))
                        if (!IsLocalOnly(m.Value) && seen.Add(m.Value)) found.Add(new IocItem { Type = IocType.IPv4, Value = m.Value });
                    foreach (Match m in Hash.Matches(text))
                        if (seen.Add(m.Value)) found.Add(new IocItem { Type = IocType.Hash, Value = m.Value });
                }
            return new Result(found.Take(Cap).ToList(), list.Count, found.Count);
        }
    }
}
