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
                var account = EventFacts.ActorName(ev);
                var program = start.Image.Length > 0 ? start.Image : start.Command.Program;
                var what = $"a pornit programul „{EventFacts.Shown(program, 160)}”";
                var line = start.Command.Text.Length > 0 ? $"Linia de comandă: {EventFacts.Shown(start.Command.Text, 300)}" : "Linia de comandă nu este în eveniment.";
                var who = account is null ? "Cineva (evenimentul nu arată contul)" : PlainStory.Who(account, null, ev.MachineName ?? "");
                return $"{char.ToUpperInvariant(who[0])}{who[1..]} {what}. {line}";
            }
            var said = new List<string>();
            EventMeaning.Explain(ev.EventId, ev.ProviderName ?? "", Fields(ev.XmlData), said);
            return said.Count > 0
                ? EventFacts.Shown(string.Join(" ", said.Take(3).Select(s => s.TrimEnd('.') + ".")), 400)
                : $"Evenimentul {ev.EventId} al sursei „{ev.ProviderName}” nu are o explicație în aplicație; mesajul Windows este dedesubt.";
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
