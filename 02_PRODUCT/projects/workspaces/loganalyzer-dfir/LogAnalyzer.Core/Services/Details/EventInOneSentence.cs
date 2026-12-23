using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>
    /// What an event number means at one program, in one sentence, for a table that counts events. The texts are those of <see cref="EventMeaning"/>; a number that this program gives another
    /// meaning than the known one gets no text: a table without an explanation is better than a false one.
    /// </summary>
    public static class EventInOneSentence
    {
        private static readonly Dictionary<string, string> NoFields = new();
        private static readonly Regex FirstSentence = new(@"^.+?[.!?](?=\s+\p{Lu}|$)", RegexOptions.CultureInvariant | RegexOptions.Singleline);

        /// <summary>The whole text of the meaning; empty when there is none.</summary>
        public static string Whole(string channel, string provider, string eventId)
        {
            if (!int.TryParse(eventId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return "";
            var ofSecurity = channel.Equals("Security", StringComparison.OrdinalIgnoreCase) || provider.Contains("Security-Auditing", StringComparison.OrdinalIgnoreCase);
            if (First(id, provider) is not { } text) return "";
            // EventMeaning explains a number of the Security log also when an imported row does not say who wrote it; here the program that wrote it is known
            if (!ofSecurity && id >= 4600 && text == First(id, "Microsoft-Windows-Security-Auditing")) return "";
            if (text.StartsWith("Sysmon", StringComparison.Ordinal) && !provider.Contains("Sysmon", StringComparison.OrdinalIgnoreCase)) return "";
            return text.Contains(": ;", StringComparison.Ordinal) ? "" : text;   // a sentence about the fields of one event, which a number does not have
        }

        /// <summary>The first sentence of <see cref="Whole"/>.</summary>
        public static string Of(string channel, string provider, string eventId) => Whole(channel, provider, eventId) is { Length: > 0 } text ? FirstSentence.Match(text) is { Success: true } m ? m.Value : text : "";

        private static string? First(int id, string provider)
        {
            var said = new List<string>();
            EventMeaning.Explain(id, provider, NoFields, said);
            return said.Count > 0 ? said[0] : null;
        }
    }
}
