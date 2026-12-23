using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Policy;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// The one line a list shows for an event: the fact (which program and who started it, who logged on and how, which file, which service), read from the event's named fields when
    /// the row is shown. An event whose meaning is not known, or whose fields do not say it, keeps its own text; nothing is guessed.
    /// </summary>
    public static class EventSummary
    {
        private const string Synthetic = "Date sintetice — ";
        private const int Longest = 400;

        public static string Of(ParsedEvent e)
        {
            var own = e.Message ?? "";
            var synthetic = own.StartsWith(Synthetic, StringComparison.Ordinal);
            if (synthetic) own = own[Synthetic.Length..];
            var fromCase = e.XmlData == AdvancedCaseData.CaseTimelineMarker;
            // a row of a case timeline repeats its source and id, which have columns of their own
            if (fromCase && $" {e.EventId}: " is var id && own.IndexOf(id, StringComparison.Ordinal) is >= 0 and < 160 and var at) own = own[(at + id.Length)..];
            var line = Fact(fromCase ? WithFields(e, own) : e, whole: !fromCase) ?? Own(e, own);
            return synthetic ? line + " (date sintetice)" : line;
        }

        /// <summary>The line under the pointer: the fact and the event's own text, which the fact replaces in the column.</summary>
        public static string Whole(ParsedEvent e)
        {
            var (line, own) = (Of(e), EventFacts.Shown(e.Message, 1500));
            return own.Length == 0 ? line : own.StartsWith(line.TrimEnd('…'), StringComparison.Ordinal) ? own : line + Environment.NewLine + Environment.NewLine + own;
        }

        private static string Own(ParsedEvent e, string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) return EventFacts.Shown(text, Longest);
            var fields = Data.Matches(e.XmlData ?? "").Where(m => m.Groups[2].Value.Trim() is { Length: > 0 } v && v != "-").Take(4)
                .Select(m => $"{WebUtility.HtmlDecode(m.Groups[1].Value)}: {WebUtility.HtmlDecode(m.Groups[2].Value)}");
            return EventFacts.Shown(string.Join("; ", fields), Longest) is { Length: > 0 } shown ? shown : "Evenimentul nu are un text al lui.";
        }

        private static readonly Regex Data = new(@"<Data Name=['""]([^'""]{1,80})['""]>([^<]{1,400})", RegexOptions.CultureInvariant);

        /// <param name="whole">The row holds the whole event; a row of a case timeline holds only its first fields, so what is not there is not said to be missing.</param>
        private static string? Fact(ParsedEvent e, bool whole)
        {
            var actor = EventFacts.Actor(e);
            var by = actor is { Length: > 0 } ? $", de contul {Value(actor)}" : "";
            // Windows writes a cleared log with the provider „Eventlog”, exports also with „Security”: it is told first, whoever wrote it
            if (EventRules.IsLogClear(e) || e.EventId == 1102 && EventFacts.From(e, "Security"))
            {
                var log = LogClearAssessment.ClearedChannel(e.EventId, e.XmlData) is { Length: > 0 } named ? named
                    : EventFacts.Field(e, "Channel") ?? (ClearedLog.Match(e.Message ?? "") is { Success: true } m ? m.Groups[1].Value : null);
                return log is null ? $"Un jurnal de evenimente a fost golit{by}" : $"Jurnalul „{Value(log)}” a fost golit{by}";
            }
            if (EventFacts.Process(e) is { } p)
            {
                var program = EventFacts.FileName(p.Image.Length > 0 ? p.Image : p.Command.Program);
                if (program.Length == 0) return null;
                var forWhom = EventFacts.StartedFor(e) is { } other ? $", pentru contul {Value(other.Account)}" : "";
                var command = p.Command.Text.Length > 0 ? $". Comanda: {EventFacts.Shown(p.Command.Text, 220)}" : p.Image.Length > 0 ? $". Fișierul: {Value(p.Image)}" : "";
                return $"Program pornit: {Value(program)}{by}{forWhom}{command}";
            }
            if (EventFacts.Service(e) is { } s && s.Name.Length + s.File.Length > 0)
                return $"{(s.IsDriver ? "Driver instalat" : "Serviciu instalat")}: {(s.Name.Length > 0 ? Value(s.Name) : "fără nume în eveniment")}{by}{(s.File.Length > 0 ? $". Fișierul: {EventFacts.Shown(s.File, 220)}" : "")}";
            if (EventFacts.Script(e) is { } script) return $"Script PowerShell: {EventFacts.Shown(script.Text, 300)}";
            if (EventFacts.Logon(e) is { } logon)
            {
                var from = logon.Address is { Length: > 1 } address && address is not ("::1" or "127.0.0.1") ? $", de la adresa {Value(address)}" : "";
                return $"{(e.EventId == 4624 ? "Conectare reușită" : "Conectare refuzată")}: {Value(EventFacts.Target(e, e.EventId == 4624 ? "New Logon" : "Account For Which Logon Failed") ?? logon.User)}{(logon.Type is null && !whole ? "" : $" ({logon.How})")}{from}";
            }
            if (EventFacts.FileUsed(e) is { } file)
            {
                // the sentence starts with the right the event shows; 4663 alone never says that anything was deleted
                var (delete, inFolder, write, read) = Rights(e, file.Mask);
                var what = e.EventId switch
                {
                    4656 => "Acces cerut la fișierul:",
                    5145 => "Acces cerut prin rețea la:",
                    _ => inFolder ? "Drept de ștergere folosit în folderul" : delete ? "Drept de ștergere folosit asupra fișierului" : write ? "Fișier scris:" : read ? "Fișier citit:" : "Fișier folosit:",
                };
                var right = e.EventId == 4663 ? "" : delete ? ", cu drept de ștergere" : write || file.Changes ? ", cu drept de modificare" : "";
                return $"{what} {EventFacts.Shown(file.Path, 220)}{by}{With(e)}{right}";
            }
            if (e.EventId == 4659 && EventFacts.From(e, "Security") && "File".Equals(EventFacts.Field(e, "ObjectType", "Object Type"), StringComparison.OrdinalIgnoreCase)
                && EventFacts.Field(e, "ObjectName", "Object Name") is { } doomed)
                return $"Cerere de deschidere cu ștergere a fișierului {EventFacts.Shown(doomed, 220)}{by}{With(e)}";
            // 4660 has no name of its own: it confirms the deletion of what the 4663 with the same HandleId names
            if (e.EventId == 4660 && EventFacts.From(e, "Security"))
                return $"Fișier sau alt obiect auditat șters{by}{With(e)}. Numele lui este în evenimentul 4663 cu același HandleId.";
            if (EventFacts.Membership(e) is { Group: { } group } change && (change.Member ?? change.MemberSid) is { Length: > 0 } member)
                return $"{(change.Added ? "Cont adăugat în grupul" : "Cont scos din grupul")} {Value(group)}: {Value(member)}{by}";
            if (!EventFacts.From(e, "Security")) return null;
            string? About(string what, string section = "Target Account") => EventFacts.Target(e, section) is { } account ? $"{what}: {Value(account)}{by}" : null;
            string? Task(string what) => EventFacts.Field(e, "TaskName", "Task Name") is { } task ? $"{what}: {Value(task)}{by}" : null;
            return e.EventId switch
            {
                4719 => AuditChange(e, by),
                4720 => About("Cont creat", "New Account"),
                4722 => About("Cont activat"),
                4723 => About("Schimbare de parolă cerută"),
                4724 => About("Resetare de parolă cerută"),
                4725 => About("Cont dezactivat"),
                4726 => About("Cont șters"),
                4738 => About("Cont modificat"),
                4740 => EventFacts.Target(e, "Account That Was Locked Out") is { } locked ? $"Cont blocat: {Value(locked)}" : null,
                4634 or 4647 => EventFacts.Target(e, "Subject") is { } left ? $"Deconectare: {Value(left)}" : null,
                4672 => actor is { Length: > 0 } ? $"Conectare cu drepturi speciale: {Value(actor)}" : null,
                4698 => Task("Activitate planificată creată"),
                4699 => Task("Activitate planificată ștearsă"),
                4702 => Task("Activitate planificată modificată"),
                _ => null,
            };
        }

        /// <summary>Security 4719: which part of the audit policy changed and how, as far as the record says it.</summary>
        private static string AuditChange(ParsedEvent e, string by)
        {
            var changes = EventFacts.Field(e, "AuditPolicyChanges", "Changes", "Audit Policy Change") ?? "";
            var how = new[]
            {
                ("%%8448", "Success removed", "oprită notarea reușitelor"), ("%%8450", "Failure removed", "oprită notarea eșecurilor"),
                ("%%8449", "Success added", "pornită notarea reușitelor"), ("%%8451", "Failure added", "pornită notarea eșecurilor"),
            }.Where(c => changes.Contains(c.Item1, StringComparison.Ordinal) || changes.Contains(c.Item2, StringComparison.OrdinalIgnoreCase)).Select(c => c.Item3);
            var category = EventFacts.Field(e, "CategoryId")?.Trim() switch
            {
                "%%8272" => "Sistem", "%%8273" => "Conectare și deconectare", "%%8274" => "Acces la obiecte", "%%8275" => "Folosirea drepturilor", "%%8276" => "Urmărire detaliată",
                "%%8277" => "Schimbarea politicilor", "%%8278" => "Gestiunea conturilor", "%%8279" => "Acces la serviciul de directoare", "%%8280" => "Autentificarea conturilor", _ => null,
            };
            var subcategory = Guid.TryParse(EventFacts.Field(e, "SubcategoryGuid", "Subcategory GUID")?.Trim().Trim('{', '}'), out var id)
                ? AuditSubcategories.ByName.FirstOrDefault(p => p.Value == id).Key : null;
            var said = string.Join(", ", new[] { category is null ? null : $"categoria „{category}”", subcategory is null ? null : $"subcategoria „{subcategory}”" }.Concat(how).Where(t => t is not null));
            return $"Politica de audit a fost schimbată{(said.Length > 0 ? ": " + said : "")}{by}";
        }

        private static readonly Regex ClearedLog = new(@"^\s*The (.{1,120}?) log file was cleared", RegexOptions.CultureInvariant);

        private static string Value(string text) => EventFacts.Shown(text, 160);

        private static string With(ParsedEvent e) =>
            EventFacts.Field(e, "ProcessName", "Process Name") is { Length: > 1 } process ? $", cu programul {Value(EventFacts.FileName(process))}" : "";

        /// <summary>The rights, from the mask and from the list of accesses (names or their codes); an export without fields is read for the English names only, which are certain.</summary>
        private static (bool Delete, bool InFolder, bool Write, bool Read) Rights(ParsedEvent e, uint? mask)
        {
            // the list ends where the next label begins
            var list = EventFacts.Words(e, "AccessList", "Accesses").TakeWhile(w => !w.EndsWith(':')).ToHashSet(StringComparer.Ordinal);
            bool Has(uint bits, string name, string code) => (mask & bits) is > 0 || list.Contains(name) || list.Contains(code);
            bool own = Has(0x10000, "DELETE", "%%1537"), child = Has(0x40, "DeleteChild", "%%4422");
            return (own || child, child && !own, Has(0x2, "WriteData", "%%4417") | Has(0x4, "AppendData", "%%4418"), Has(0x1, "ReadData", "%%4416"));
        }

        /// <summary>
        /// The fields a row of a case timeline still has in its text („Name=value; Name=value”), as the fields of an event. A name met twice means that a value holds a text of the same
        /// form, so it is not known where one ends: no field is taken then.
        /// </summary>
        private static ParsedEvent WithFields(ParsedEvent e, string text)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            var found = Pair.Matches(text);
            for (var i = 0; i < found.Count; i++)
            {
                var from = found[i].Index + found[i].Length;
                var value = text[from..(i + 1 < found.Count ? found[i + 1].Index : text.Length)].Trim();
                if (!fields.TryAdd(found[i].Groups[1].Value, value)) return e;
            }
            if (fields.Count == 0 || found[0].Index != 0) return e;
            var xml = new StringBuilder("<EventData>");
            foreach (var (name, value) in fields) xml.Append($"<Data Name=\"{name}\">{WebUtility.HtmlEncode(value)}</Data>");
            return new ParsedEvent { EventId = e.EventId, ProviderName = e.ProviderName, MachineName = e.MachineName, TimeCreated = e.TimeCreated, Message = text, XmlData = xml.Append("</EventData>").ToString() };
        }

        private static readonly Regex Pair = new(@"(?:^|;\s)([A-Za-z][A-Za-z0-9_]{1,60})=", RegexOptions.CultureInvariant);
    }
}
