using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// One live event in plain Romanian, shown above the message Windows wrote (which stays in English on an English Windows). It states only what the
    /// event carries: a started program says who, which program and the command line; a field the event does not have is said to be missing, never guessed.
    /// </summary>
    internal static class LiveEventLine
    {
        public static string Plain(ParsedEvent ev)
        {
            if (EventFacts.Process(ev) is { } start)
            {
                var program = start.Image.Length > 0 ? start.Image : start.Command.Program;
                var what = $"a pornit programul „{EventFacts.Shown(program, 160)}”";
                var line = start.Command.Text.Length > 0 ? $"Linia de comandă: {EventFacts.Shown(start.Command.Text, 300)}" : "Linia de comandă nu este în eveniment.";
                var who = Account(ev) ?? "cineva (evenimentul nu arată contul)";
                return $"{char.ToUpperInvariant(who[0])}{who[1..]} {what}. {line}";
            }
            var said = new List<string>();
            EventMeaning.Explain(ev.EventId, ev.ProviderName ?? "", Fields(ev.XmlData), said);
            // a script block carries no account name, only the identifier of the account PowerShell ran under
            if (ev.EventId == 4104 && said.Count > 0 && Account(ev) is { } ran) said.Insert(0, $"Scriptul a rulat sub: {PlainStory.Alone(ran)}");
            return said.Count > 0
                ? EventFacts.Shown(string.Join(" ", said.Take(3).Select(s => s.TrimEnd('.') + ".")), 400)
                : $"Evenimentul {ev.EventId} al sursei „{ev.ProviderName}” nu are o explicație în aplicație; mesajul Windows este dedesubt.";
        }

        /// <summary>Who the event names, by account or, failing that, by identifier; null when it shows neither.</summary>
        private static string? Account(ParsedEvent ev)
        {
            var (name, sid) = (EventFacts.ActorName(ev), EventFacts.ActorSid(ev));
            if (name is not null) return PlainStory.Who(name, null, ev.MachineName ?? "");
            if (sid is null or "S-1-0-0") return null;
            return EventFacts.IsSystemAccount(sid, null) ? "Windows (un cont al sistemului, nu o persoană)" : $"contul cu identificatorul {EventFacts.Shown(sid, 80)}";
        }

        private static Dictionary<string, string> Fields(string? xml)
        {
            var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(xml)) return data;
            try
            {
                using var reader = XmlReader.Create(new System.IO.StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                foreach (var d in XDocument.Load(reader).Descendants().Where(e => !e.HasElements))
                    if (d.Attribute("Name")?.Value is { } name) data[name] = d.Value;
            }
            catch (XmlException) { data.Clear(); }   // a damaged record keeps its sentence by event id alone; the raw message stays below
            return data;
        }
    }
}
