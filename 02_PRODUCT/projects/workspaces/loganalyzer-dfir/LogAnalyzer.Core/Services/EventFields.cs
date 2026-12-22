using System;
using System.Net;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// One named field of an event: from the event's XML (language independent), otherwise from the English label in its message.
    /// Nothing is substituted for a field the event does not carry.
    /// </summary>
    public static class EventFields
    {
        public const string Unknown = "necunoscut";

        public static string? Find(ParsedEvent e, string? xmlName, params string[] labels)
        {
            if (xmlName != null && Xml(e.XmlData, xmlName) is { } fromXml) return fromXml;
            foreach (var label in labels)
            {
                var m = Regex.Match(e.Message ?? string.Empty, Regex.Escape(label) + @":[ \t]*([^\r\n\t,;]+)", RegexOptions.IgnoreCase);
                if (m.Success && Usable(m.Groups[1].Value) is { } value) return value;
            }
            return null;
        }

        public static string Get(ParsedEvent e, string? xmlName, params string[] labels) => Find(e, xmlName, labels) ?? Unknown;

        /// <summary>
        /// A field of the event's XML, decoded and trimmed; null when it is missing, empty or „-”. Read are <c>&lt;Data Name='X'&gt;</c> of EventData (EventRecord.ToXml
        /// writes apostrophes, exports often quotation marks), the element <c>&lt;X&gt;</c> of UserData (1102, 104 and the UserPnp events keep their fields there) and the
        /// elements of the rows this application builds from a triage CSV. The System part is never read: its Channel or Computer is not a field of the event.
        /// </summary>
        public static string? Xml(string? xml, string name)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            // plain ordinal searches: tens of thousands of events are read field by field, and a search has no match timeout
            var raw = Between(xml, 0, $"<Data Name='{name}'>", "<") ?? Between(xml, 0, $"<Data Name=\"{name}\">", "<");
            if (raw is null)
            {
                int user = xml.IndexOf("<UserData", StringComparison.Ordinal);
                if (user >= 0) raw = Between(xml, user, $"<{name}>", "<");
                else if (!IsEvent(xml)) return Usable(Between(xml, 0, $"<{name}>", $"</{name}>"));   // a triage row holds its text as it was read, not escaped
            }
            return raw is null ? null : Usable(WebUtility.HtmlDecode(raw));
        }

        /// <summary>True when the event came with its XML data: then a field that is not there is missing, and the (translated) message is not searched for it.</summary>
        public static bool HasXml(ParsedEvent e) =>
            e.XmlData is { Length: > 0 } xml && (xml.Contains("<EventData", StringComparison.Ordinal) || xml.Contains("<UserData", StringComparison.Ordinal));

        /// <summary>
        /// The text after an English label that starts a line of the message, up to the end of the line („New Process Name:	C:\x.exe”); with a <paramref name="section"/>
        /// only among the indented lines under that heading („Member:”). For an event that came without its XML.
        /// </summary>
        public static string? Line(string? message, string label, string? section = null)
        {
            if (string.IsNullOrEmpty(message)) return null;
            bool inside = section is null;
            foreach (var raw in message.AsSpan().EnumerateLines())
            {
                var line = raw.Trim();
                if (line.IsEmpty) continue;
                if (section is not null && !char.IsWhiteSpace(raw[0]))
                {
                    inside = line[^1] == ':' && line[..^1].TrimEnd().Equals(section, StringComparison.OrdinalIgnoreCase);   // 4662 writes „Subject :”
                    continue;
                }
                if (inside && line.Length > label.Length && line[label.Length] == ':' && line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                    return Usable(line[(label.Length + 1)..].ToString());
            }
            return null;
        }

        /// <summary>The words after a label whose value goes on over several lines (4662 „Properties”, 4742 „Service Principal Names”), up to the next empty line. For an event that came without its XML.</summary>
        public static string? Block(string? message, string label)
        {
            if (string.IsNullOrEmpty(message)) return null;
            System.Text.StringBuilder? words = null;
            foreach (var raw in message.AsSpan().EnumerateLines())
            {
                var line = raw.Trim();
                if (words is null)
                {
                    if (line.Length > label.Length && line[label.Length] == ':' && line.StartsWith(label, StringComparison.OrdinalIgnoreCase)) words = new(line[(label.Length + 1)..].Trim().ToString());
                    continue;
                }
                if (line.IsEmpty) break;
                words.Append(' ').Append(line);
            }
            return words is null ? null : Usable(words.ToString());
        }

        private static bool IsEvent(string xml) => xml.Contains("<System>", StringComparison.Ordinal) || xml.Contains("<EventData", StringComparison.Ordinal);

        private static string? Between(string text, int from, string open, string close)
        {
            int at = text.IndexOf(open, from, StringComparison.Ordinal);
            if (at < 0) return null;
            at += open.Length;
            int end = text.IndexOf(close, at, StringComparison.Ordinal);
            return end < 0 ? null : text[at..end];
        }

        private static string? Usable(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() == "-" ? null : value.Trim();
    }
}
