using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Infrastructure
{
    /// <summary>
    /// The text of the events of one file: the one Windows gives or, when it has none, the values the event carries. Shared by the readers of the file. What Windows has no text for is asked
    /// once: a question that fails costs as much as reading a hundred records, and a log brought from a station with other programs is made of them.
    /// </summary>
    internal sealed class EventDescriptions
    {
        public const string NotInstalled = "Descrierea acestui eveniment nu este instalată pe această stație.";
        /// <summary>For an answer that says nothing about what is installed: an empty text, or a question that failed.</summary>
        public const string NotGiven = "Windows nu a dat descrierea acestui eveniment.";

        // Windows finds a text by the provider, the id with its qualifiers (older logs) and the version (newer ones); the values of the event have no part in it
        private readonly ConcurrentDictionary<(string Provider, int Id, int Version, int Qualifiers), byte> _without = new();
        private readonly ConcurrentDictionary<string, bool> _providers = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="ask">Asks Windows: its text, or that the text is not installed. No text and not „not installed” = this answer is about this record only and is not kept.</param>
        /// <param name="providerIsHere">Whether Windows can open the texts of the provider at all; asked once, at the first event it has no text for.</param>
        public string For(string? provider, int id, int? version, int? qualifiers, string xml, Func<(string? Text, bool NotInstalled)> ask, Func<bool> providerIsHere)
        {
            var name = provider ?? "";
            var key = (name, id, version ?? -1, qualifiers ?? -1);
            if ((_providers.TryGetValue(name, out var here) && !here) || _without.ContainsKey(key)) return WithValues(NotInstalled, id, xml);
            var (text, notInstalled) = ask();
            if (!string.IsNullOrWhiteSpace(text)) return text;
            if (!notInstalled) return WithValues(NotGiven, id, xml);
            _without.TryAdd(key, 0);
            if (!_providers.ContainsKey(name)) _providers.TryAdd(name, providerIsHere());
            return WithValues(NotInstalled, id, xml);
        }

        private static string WithValues(string sentence, int id, string xml) => EventValues.Of(xml) is { Length: > 0 } values ? $"{sentence} Date: {values}" : $"Event ID {id}";
    }

    /// <summary>The values of an event in one line, „Nume=valoare; Nume=valoare”, from the EventData or UserData of its XML.</summary>
    internal static class EventValues
    {
        /// <summary>At most this many characters; „…” at the end says that there is more in the XML.</summary>
        public const int Most = 600;
        private const string More = " …";

        private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };

        public static string Of(string? xml)
        {
            if (string.IsNullOrEmpty(xml)) return "";
            var said = new StringBuilder();
            try { Read(xml, said); }
            catch (XmlException)
            {
                // Windows writes the values as they are; a character XML does not allow would hide all of them
                said.Clear();
                try { Read(Allowed(xml), said); }
                catch (XmlException) { if (said.Length > 0 && !Ends(said)) said.Append(More); }
            }
            return said.ToString();
        }

        private static bool Ends(StringBuilder said) => said.Length >= More.Length && said[^1] == '…';

        private static void Read(string xml, StringBuilder said)
        {
            using var reader = XmlReader.Create(new StringReader(xml), Settings);
            bool inside = false;
            string? name = null;            // of the element whose text is being read: "" = it has none
            var text = new StringBuilder();
            while (reader.Read())
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when !inside:
                        inside = reader.Depth == 1 && !reader.IsEmptyElement && reader.LocalName is "EventData" or "UserData";
                        break;
                    case XmlNodeType.Element:
                        name = reader.IsEmptyElement ? null : reader.GetAttribute("Name") ?? (reader.LocalName == "Data" ? "" : reader.LocalName);
                        text.Clear();
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace when name is not null:
                        text.Append(reader.Value);
                        break;
                    case XmlNodeType.EndElement when inside:
                        if (reader.Depth == 1) return;      // only one of the two is in an event, and what follows it is not said by the event
                        if (name is null) break;            // the end of an element that holds others
                        // the raw bytes some older events carry are no text, and 16 or 32 of them would look like the hash of a file: only their number is said
                        bool bytes = reader.LocalName == "Binary";
                        if (!Add(said, bytes ? "" : name, !bytes ? Flat(text) : text.Length == 0 ? "" : "date binare, " + RoText.Count(text.Length / 2, "octet", "octeți"))) return;
                        name = null;
                        break;
                }
        }

        /// <summary>Adds a value; false when it did not fit whole, so nothing more is read. „-” is how Windows writes that there is none.</summary>
        private static bool Add(StringBuilder said, string name, string value)
        {
            if (value.Length == 0 || value == "-") return true;
            var head = (said.Length > 0 ? "; " : "") + (name.Length > 0 ? name + "=" : "");
            if (said.Length + head.Length + value.Length <= Most) { said.Append(head).Append(value); return true; }
            int room = Most - More.Length - said.Length - head.Length;
            if (room > 0)
            {
                // cut only where a word ends: a part of an address or of a hash is another address, another hash
                int end = value.LastIndexOf(' ', Math.Min(room, value.Length - 1));
                said.Append(head);
                if (end > 0) said.Append(value, 0, end);
            }
            else while (said.Length > Most - More.Length) said.Length = Math.Max(0, said.ToString().LastIndexOf(' '));
            said.Append(More);
            return false;
        }

        /// <summary>On one line: each run of spaces, line ends and control characters is one space.</summary>
        private static string Flat(StringBuilder text)
        {
            var flat = new StringBuilder(Math.Min(text.Length, 2 * Most));
            foreach (var chunk in text.GetChunks())
                foreach (var c in chunk.Span)
                {
                    if (!char.IsWhiteSpace(c) && !char.IsControl(c)) flat.Append(c);
                    else if (flat.Length > 0 && flat[^1] != ' ') flat.Append(' ');
                    if (flat.Length > 2 * Most) return flat.ToString();     // far more than is shown, so that it is cut there and not here
                }
            return flat.ToString().TrimEnd();
        }

        private static string Allowed(string xml) => string.Create(xml.Length, xml, static (to, from) =>
        {
            for (int i = 0; i < from.Length; i++)
            {
                bool pair = i + 1 < from.Length && char.IsSurrogatePair(from[i], from[i + 1]);
                to[i] = pair || XmlConvert.IsXmlChar(from[i]) ? from[i] : ' ';
                if (pair) { to[i + 1] = from[i + 1]; i++; }
            }
        });
    }
}
