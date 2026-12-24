using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LogAnalyzer.Core.Services.Details
{
    using SecretMask = LogAnalyzer.Dfir.Privacy.SecretMask;

    /// <summary>
    /// The detail window, its copy and its PDF show „•••” in the place of a password: one written in a command, and one told by the name beside it (the registry value „DefaultPassword”, a
    /// field „Password”), also in the raw form. The item itself keeps the original.
    /// </summary>
    internal static class DetailSheetPasswords
    {
        // the event that writes a registry value, and the registry artifact, tell the name of the value and what it holds in two fields
        private static readonly HashSet<string> NameFields = new(StringComparer.OrdinalIgnoreCase) { "ValueName", "ObjectValueName", "TargetObject", "Nume" };
        private static readonly HashSet<string> ContentFields = new(StringComparer.OrdinalIgnoreCase) { "ValueData", "NewValue", "OldValue", "Details", "Date" };
        private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "da", "nu", "true", "false", "0", "1", "-" };
        private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public static DetailSheet Hide(DetailSheet sheet)
        {
            var named = new List<string>();            // the names of values that hold a password
            var secrets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in sheet.Fields.GroupBy(f => f.Section))
            {
                var names = section.Where(f => NameFields.Contains(f.Name) && SecretMask.IsSecretName(f.Value)).Select(f => f.Value).ToList();
                named.AddRange(names);
                foreach (var f in section)
                    if (names.Count > 0 && ContentFields.Contains(f.Name) || SecretMask.IsSecretName(f.Name) && !Flags.Contains(f.Value)) secrets.Add(f.Value);
            }
            // a short one („1234” is the shortest searched) is hidden in its own field, not wherever the same digits stand
            var searched = secrets.Where(x => x.Length >= 4).OrderByDescending(x => x.Length).ToList();

            string Shown(string text)
            {
                text = text.TrimStart().StartsWith('<') ? BetweenTags(text) : SecretMask.Apply(text);
                foreach (var x in searched) text = text.Replace(x, SecretMask.Hidden, StringComparison.Ordinal);
                return text;
            }
            string Value(string name, string value) =>
                secrets.Contains(value) && (value.Length >= 4 || ContentFields.Contains(name)) || SecretMask.IsSecretName(name) && value.Length > 0 && !Flags.Contains(value) ? SecretMask.Hidden : Shown(value);
            // „Valoarea „DefaultPassword”: text: …” is the same value in words
            string Meaning(string line) => named.Select(n => $"„{n}”: ").FirstOrDefault(line.Contains) is { } said ? line[..(line.IndexOf(said, StringComparison.Ordinal) + said.Length)] + SecretMask.Hidden : Shown(line);

            var shown = new DetailSheet { Title = Shown(sheet.Title), Kind = sheet.Kind, TimeUtc = sheet.TimeUtc, Source = sheet.Source, RelatedScope = sheet.RelatedScope, Raw = Raw(sheet.Raw, Value) };
            shown.Fields.AddRange(sheet.Fields.Select(f => f with { Value = Value(f.Name, f.Value) }));
            shown.Meaning.AddRange(sheet.Meaning.Select(Meaning));
            shown.Related.AddRange(sheet.Related.Select(r => r with { Summary = Shown(r.Summary), Link = Shown(r.Link) }));
            if (SecretMask.AnyHidden(shown.Fields.Select(f => f.Value).Concat(shown.Meaning).Concat(shown.Related.Select(r => r.Summary)).Append(shown.Title).Append(shown.Raw))) shown.Meaning.Add(SecretMask.Notice);
            return shown;
        }

        private static readonly Regex Tag = new("(<[^<>]*>)", RegexOptions.CultureInvariant);

        /// <summary>XML that cannot be read (cut, damaged) is a text: a command in it begins right after a sign of the markup, where none is looked for.</summary>
        private static string BetweenTags(string xml) => string.Concat(Tag.Split(xml).Select(piece =>
        {
            if (piece.StartsWith('<') && piece.EndsWith('>')) return piece;
            var text = System.Net.WebUtility.HtmlDecode(piece);
            return SecretMask.Apply(text) is var shown && shown != text ? System.Security.SecurityElement.Escape(shown) : piece;
        }));

        /// <summary>The raw form is read again, so a password is found also where XML or JSON writes its quotation marks otherwise. The same text when nothing in it is hidden.</summary>
        private static string Raw(string raw, Func<string, string, string> value)
        {
            var text = raw.TrimStart();
            try
            {
                if (text.StartsWith('<'))
                {
                    var doc = LogAnalyzer.Dfir.IO.SafeXml.Parse(raw);
                    bool changed = false;
                    foreach (var e in doc.Descendants())
                    {
                        foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration))
                            if (value(a.Name.LocalName, a.Value) is var x && x != a.Value) { a.Value = x; changed = true; }
                        foreach (var t in e.Nodes().OfType<XText>())
                            if (value((string?)e.Attribute("Name") ?? e.Name.LocalName, t.Value) is var x && x != t.Value) { t.Value = x; changed = true; }
                    }
                    return changed ? doc.ToString() : raw;
                }
                if (text.StartsWith('{') || text.StartsWith('['))
                {
                    var node = JsonNode.Parse(raw);
                    return node is not null && HideIn(node, value) ? node.ToJsonString(Readable) : raw;
                }
            }
            catch (Exception ex) when (ex is JsonException or System.Xml.XmlException or ArgumentException) { }   // not what it looked like: a text
            return value("", raw);
        }

        private static bool HideIn(JsonNode node, Func<string, string, string> value)
        {
            bool changed = false;
            void One(string name, JsonNode? child, Action<string> put)
            {
                if (child is JsonValue v) { if (v.TryGetValue<string>(out var was) && value(name, was) is var x && x != was) { put(x); changed = true; } }
                else if (child is not null) changed |= HideIn(child, value);
            }
            if (node is JsonObject o) foreach (var (name, child) in o.ToList()) One(name, child, x => o[name] = x);
            if (node is JsonArray list) for (int i = 0; i < list.Count; i++) { int at = i; One("", list[i], x => list[at] = x); }
            return changed;
        }
    }
}
