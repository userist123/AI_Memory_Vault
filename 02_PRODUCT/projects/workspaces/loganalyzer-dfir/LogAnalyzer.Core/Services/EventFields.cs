using System;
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
            if (xmlName != null && Usable(Network.LiveSecurityMonitoringEngine.Field(e.XmlData, xmlName)) is { } fromXml) return fromXml;
            foreach (var label in labels)
            {
                var m = Regex.Match(e.Message ?? string.Empty, Regex.Escape(label) + @":[ \t]*([^\r\n\t,;]+)", RegexOptions.IgnoreCase);
                if (m.Success && Usable(m.Groups[1].Value) is { } value) return value;
            }
            return null;
        }

        public static string Get(ParsedEvent e, string? xmlName, params string[] labels) => Find(e, xmlName, labels) ?? Unknown;

        private static string? Usable(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() == "-" ? null : value.Trim();
    }
}
