using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>A rule of the loaded catalog that can be copied into the editor.</summary>
    public sealed record WorkbenchRule(string RuleName, int KindIndex, string FileStem, string Text)
    {
        public override string ToString() => RuleName;
    }

    internal sealed record WorkbenchResult(string Status, string Details, bool Problem);

    /// <summary>The rule page's test: the case's Rule Lab engine, with the limits for an untrusted rule text.</summary>
    internal static class RuleWorkbench
    {
        public const int MaxRuleChars = 64 * 1024;
        public const int MaxEvents = 50_000;
        private const int MaxShown = 300;

        /// <summary>Why the text is not even parsed: too large, or nested so deep that a parser could overflow the stack.</summary>
        public static string? Refuse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "regula este goală";
            if (text.Length > MaxRuleChars) return $"regula are peste {MaxRuleChars / 1024} KB";
            int depth = 0;
            foreach (var c in text)
            {
                if (c is '[' or '{' && ++depth > 40) return "regula are prea multe paranteze una în alta";
                if (c is ']' or '}' && depth > 0) depth--;
            }
            foreach (var line in text.Split('\n'))
            {
                var lead = line.TakeWhile(c => c is ' ' or '\t' or '-' or '?').ToList();
                if (lead.Count > 200 || lead.Count(c => c is '-' or '?') > 20 && line.TrimStart().StartsWith("- -", StringComparison.Ordinal)) return "regula are o imbricare prea adâncă";
            }
            return null;
        }

        /// <summary>The imported event rows as the timeline the engine reads: Source „EventLog:&lt;canal&gt;” and the EventData / UserData fields by name.</summary>
        public static List<TimelineEvent> ToTimeline(IEnumerable<ParsedEvent> events) => events.Select((e, index) =>
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var channel = "";
            if (!string.IsNullOrWhiteSpace(e.XmlData))
            {
                try
                {
                    var doc = LogAnalyzer.Dfir.IO.SafeXml.Parse(e.XmlData);
                    XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
                    channel = doc.Root?.Element(ns + "System")?.Element(ns + "Channel")?.Value ?? "";
                    int i = 0;
                    foreach (var d in doc.Root?.Element(ns + "EventData")?.Elements() ?? [])
                        fields[(string?)d.Attribute("Name") ?? $"Data{i++}"] = d.Value;
                    foreach (var leaf in doc.Root?.Element(ns + "UserData")?.Descendants().Where(x => !x.HasElements) ?? [])
                        fields[leaf.Name.LocalName] = leaf.Value;
                }
                catch (XmlException) { }   // no channel: the event is counted as one no Sigma rule can read
            }
            if (!string.IsNullOrEmpty(e.Message)) fields["_message"] = e.Message;
            string First(params string[] names) => names.Select(n => fields.GetValueOrDefault(n, "")).FirstOrDefault(v => v.Length > 0) ?? "";
            var path = First("Path", "NewProcessName", "ApplicationPath", "Application", "ImagePath", "Image", "TargetFilename", "ProcessName");
            return new TimelineEvent
            {
                Time = e.TimeCreated == default ? Timestamp.Unknown() : Timestamp.FromUtc(e.TimeCreated.ToUniversalTime(), e.TimeCreated.ToString("o"), "event import"),
                Source = channel.Length > 0 ? "EventLog:" + channel : "Import",
                EvidenceId = "SESIUNE",
                EventId = e.EventId.ToString(),
                Provider = e.ProviderName ?? "",
                Host = e.MachineName ?? "",
                User = First("TargetUserName", "SubjectUserName", "User"),
                Path = path,
                Process = path.Length > 0 ? path[(path.LastIndexOf('\\') + 1)..] : "",
                Summary = $"{e.ProviderName} {e.EventId}",
                Locator = $"rândul {index + 1}",
                Fields = fields,
            };
        }).ToList();

        /// <param name="corpus">Which data was tested, said first on the page.</param>
        /// <param name="fromCase">False: rows of the session, without evidence files (YARA needs a case).</param>
        public static WorkbenchResult Run(RuleLabKind kind, string name, string text, IReadOnlyList<TimelineEvent> timeline, IReadOnlyList<EvidenceItem> files,
            Func<EvidenceItem, byte[]> read, string corpus, bool fromCase, CancellationToken ct = default)
        {
            if (Refuse(text) is { } why) return new("Refuzat: " + why + ".", "", true);
            if (!fromCase && kind == RuleLabKind.Yara) return new("YARA se testează pe fișierele probă: deschideți un caz.", "", true);
            if (timeline.Count == 0 && (kind != RuleLabKind.Yara || files.Count == 0)) return new("Nu există evenimente de testat: deschideți un caz sau importați jurnale.", "", true);
            RuleLabRun run;
            try { run = RuleLab.Test(kind, name, text, timeline, files, read, ct); }
            // the text is untrusted: the parser can fail in ways the engine does not turn into a load error
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { return new($"Refuzat: regula nu a putut fi citită ({ErrorText.Of(ex).TrimEnd('.')}).", corpus, true); }
            if (!run.Valid) return new("Refuzat: " + run.Summary + ".", corpus, true);

            var status = "Test: " + run.Summary + ".";
            // the engine's note on missing fields is written for a case
            if (!fromCase) status = status.Replace("(lipsește din caz)", "(lipsește din datele testate)").Replace("niciun eveniment al cazului", "niciun eveniment testat").Split("; un caz redeschis")[0];
            var details = new StringBuilder(corpus);
            foreach (var m in run.Matches.Take(MaxShown)) details.Append('\n').Append(m.TimeUtc is { } t ? $"{t.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC" : "fără oră").Append("  ").Append(m.EvidenceId).Append("  ").Append(m.Locator).Append("  ").Append(m.Match);
            if (run.Matches.Count > MaxShown) details.Append($"\n… încă {run.Matches.Count - MaxShown} potriviri, neafișate");
            return new(status, details.ToString(), false);
        }

        /// <summary>The rule files under the given Rules folders (sigma, yara); a file that cannot be read or is too large is left out of the picker.</summary>
        public static List<WorkbenchRule> Catalog(IEnumerable<string> roots)
        {
            var rules = new List<WorkbenchRule>();
            foreach (var root in roots)
                foreach (var (folder, pattern, kind) in new[] { ("sigma", "*.yml", 0), ("yara", "*.yar", 1) })
                {
                    var dir = Path.Combine(root, folder);
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.GetFiles(dir, pattern).Order(StringComparer.Ordinal))
                    {
                        try
                        {
                            if (new FileInfo(file).Length > MaxRuleChars) continue;
                            var text = File.ReadAllText(file);
                            var title = Regex.Match(text, kind == 0 ? @"^title:[ \t]*(.+?)\r?$" : @"^\s*(?:private\s+|global\s+)*rule\s+(\w+)", RegexOptions.Multiline, TimeSpan.FromSeconds(1));
                            var stem = Path.GetFileNameWithoutExtension(file);
                            rules.Add(new WorkbenchRule(title.Success ? title.Groups[1].Value.Trim() : stem, kind, stem, text));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            return rules;
        }
    }
}
