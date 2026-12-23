using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Interactive sessions from the imported security events. This is personal data about a person: a duration is given only when both ends are
    /// real events (logon 4624 with logoff 4634/4647 of the same logon session, or unlock 4801 with lock 4800). Anything else is „necunoscut”
    /// with the missing event ids; an open session stays open. Nothing is estimated and no end time is made up.
    /// </summary>
    public class EmployeeActivityAuditEngine
    {
        private const int Logon = 4624, Logoff = 4634, UserLogoff = 4647, Lock = 4800, Unlock = 4801;

        private sealed record Ev(int Id, DateTime Time, string User, string Machine, string LogonId, string LinkedId, int? Type);

        private sealed class Span
        {
            public required Ev Start;
            public Ev? End;
        }

        public List<EmployeeSessionActivity> AnalyzeWorkHours(IEnumerable<ParsedEvent> events)
        {
            var rows = new List<EmployeeSessionActivity>();
            if (events == null) return rows;

            // an event without a time cannot bound an interval
            var all = OneLogon.Once(events).Where(e => e.EventId is 4624 or 4634 or 4647 or 4800 or 4801 && e.TimeCreated != default)
                .Select(Read).Where(e => IsPerson(e.User)).OrderBy(e => e.Time).ThenBy(e => e.Id == Logon ? 0 : 1).ToList();

            foreach (var group in all.GroupBy(e => (User: e.User.ToUpperInvariant(), Machine: e.Machine.ToUpperInvariant())))
                rows.AddRange(ForUser(group.ToList()));

            return rows.OrderBy(r => r.Username, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.LogonTime ?? r.LogoffTime).ToList();
        }

        private static IEnumerable<EmployeeSessionActivity> ForUser(List<Ev> list)
        {
            var spans = new List<Span>();
            var open = new List<Span>();
            var closedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var otherIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // network / service logons: not work sessions
            var orphans = new List<Ev>();

            foreach (var e in list)
            {
                if (e.Id == Logon)
                {
                    if (!IsInteractive(e.Type)) { if (e.LogonId.Length > 0) otherIds.Add(e.LogonId); continue; }
                    var span = new Span { Start = e };
                    spans.Add(span);
                    open.Add(span);
                    closedIds.Remove(e.LogonId);
                }
                else if (e.Id is Logoff or UserLogoff)
                {
                    if (!IsInteractive(e.Type) || otherIds.Contains(e.LogonId)) continue;
                    // the latest logon of the same logon session; after a restart an id can repeat, the older logon then stays without an end
                    var match = open.LastOrDefault(s => s.Start.LogonId.Equals(e.LogonId, StringComparison.OrdinalIgnoreCase));
                    if (match is not null)
                    {
                        match.End = e;
                        open.Remove(match);
                        if (e.LogonId.Length > 0) closedIds.Add(e.LogonId);
                    }
                    else if (e.LogonId.Length == 0 || closedIds.Add(e.LogonId)) orphans.Add(e);   // 4647 + 4634 of one session count once
                }
            }

            // an elevated logon (UAC) writes two 4624 for one sign-in, linked to each other: the twin of a closed one is not a second open session
            var closed = spans.Where(s => s.End is not null).OrderBy(s => s.Start.Time).ToList();
            var stillOpen = spans.Where(s => s.End is null && !closed.Any(c => Linked(c.Start, s.Start))).ToList();
            stillOpen = stillOpen.Where((s, i) => !stillOpen.Take(i).Any(o => Linked(o.Start, s.Start))).ToList();

            // overlapping closed sessions of one person on one computer are the same time, counted once
            var merged = new List<(Ev Start, Ev End)>();
            foreach (var s in closed)
            {
                if (merged.Count > 0 && s.Start.Time <= merged[^1].End.Time)
                {
                    if (s.End!.Time > merged[^1].End.Time) merged[^1] = (merged[^1].Start, s.End);
                }
                else merged.Add((s.Start, s.End!));
            }

            var result = new List<EmployeeSessionActivity>();
            foreach (var (start, end) in merged)
                result.Add(Row(start, list, start.Time, end.Time, "Închisă",
                    $"din autentificare (4624{TypeText(start.Type)}) până la deconectare ({end.Id})"));
            foreach (var s in stillOpen)
                result.Add(Row(s.Start, list, s.Start.Time, null, "Fără delogare",
                    $"lipsește deconectarea (4634/4647) pentru autentificarea (4624{TypeText(s.Start.Type)}); durata nu se poate calcula"));
            foreach (var o in orphans)
                result.Add(Row(o, list, null, o.Time, "Necunoscută",
                    $"lipsește autentificarea (4624) pentru deconectarea ({o.Id}); durata nu se poate calcula"));

            if (result.Count > 0) return result;

            // no logon or logoff at all: only unlock → lock pairs bound a real interval
            Ev? unlocked = null;
            foreach (var e in list.Where(x => x.Id is Lock or Unlock))
            {
                if (e.Id == Unlock) unlocked = e;
                else if (unlocked is not null)
                {
                    result.Add(Row(unlocked, list, unlocked.Time, e.Time, "Închisă",
                        "din deblocare (4801) până la blocare (4800); lipsesc 4624 și 4634/4647"));
                    unlocked = null;
                }
            }
            if (result.Count == 0 && list.FirstOrDefault(x => x.Id is Lock or Unlock) is { } any)
                result.Add(Row(any, list, null, null, "Necunoscută",
                    "există doar blocări sau deblocări fără pereche (4800/4801) și lipsesc 4624 și 4634/4647; durata nu se poate calcula"));
            return result;
        }

        private static EmployeeSessionActivity Row(Ev first, List<Ev> list, DateTime? from, DateTime? to, string status, string note)
        {
            var inside = list.Where(e => e.Id is Lock or Unlock && from is not null && to is not null && e.Time >= from && e.Time <= to).ToList();
            double? locked = null;
            string lockedReason = "nu există evenimente de blocare/deblocare (4800/4801)";
            if (inside.Count > 0)
            {
                double sum = 0;
                DateTime? since = null;
                bool unpaired = false;
                foreach (var e in inside)
                {
                    if (e.Id == Lock) { unpaired |= since is not null; since = e.Time; }
                    else if (since is not null) { sum += (e.Time - since.Value).TotalHours; since = null; }
                    else if (e.Time != from) unpaired = true;
                }
                unpaired |= since is not null && since.Value != to;
                if (unpaired) lockedReason = "blocare sau deblocare fără pereche (4800/4801)";
                else locked = Math.Round(sum, 2);
            }

            return new EmployeeSessionActivity
            {
                Username = first.User,
                Workstation = first.Machine.Length > 0 ? first.Machine : "necunoscută",
                LogonTime = from,
                LogoffTime = to,
                ActiveHours = from is null || to is null ? null : Math.Round((to.Value - from.Value).TotalHours, 2),
                LockedHours = locked,
                LockCount = inside.Count(e => e.Id == Lock),
                UnlockCount = inside.Count(e => e.Id == Unlock),
                SessionStatus = status,
                SourceNote = locked is null && from is not null && to is not null ? $"{note}; timp blocat necunoscut: {lockedReason}" : note,
            };
        }

        private static bool Linked(Ev a, Ev b) =>
            (a.LinkedId.Length > 0 && a.LinkedId.Equals(b.LogonId, StringComparison.OrdinalIgnoreCase))
            || (b.LinkedId.Length > 0 && b.LinkedId.Equals(a.LogonId, StringComparison.OrdinalIgnoreCase));

        // 2 interactive, 10 remote interactive, 11 cached, 12/13 cached remote / cached unlock. A missing type is kept and said.
        private static bool IsInteractive(int? type) => type is null or 2 or 10 or 11 or 12 or 13;

        private static string TypeText(int? type) => type is null ? ", tip de autentificare necunoscut" : $", tip {type}";

        private static bool IsPerson(string user) =>
            user.Length > 0 && user != "-" && !user.EndsWith('$')
            && !new[] { "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "ANONYMOUS LOGON" }.Contains(user, StringComparer.OrdinalIgnoreCase)
            && !user.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase) && !user.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase);

        /// <summary>Named fields of the event XML first (rendered messages are localized); the message text only when there is no XML.</summary>
        private static Ev Read(ParsedEvent e)
        {
            var data = XmlFields(e.XmlData);
            // in a rendered 4624 the first „Account Name” is the caller; the account that signed in comes last
            string Field(string name, params string[] labels) =>
                data.TryGetValue(name, out var v) ? v.Trim() : labels.Select(l => LastInMessage(e.Message, l)).FirstOrDefault(x => x.Length > 0) ?? "";
            var linked = Field("TargetLinkedLogonId", "Linked Logon ID:");
            return new Ev(e.EventId, e.TimeCreated, Field("TargetUserName", "TargetUserName:", "Account Name:"), e.MachineName ?? "",
                Field("TargetLogonId", "TargetLogonId:", "Logon ID:"), linked is "0x0" or "-" ? "" : linked,
                int.TryParse(Field("LogonType", "Logon Type:", "LogonType:"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? t : null);
        }

        private static Dictionary<string, string> XmlFields(string? xml)
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(xml)) return fields;
            try
            {
                using var reader = XmlReader.Create(new System.IO.StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                foreach (var d in XDocument.Load(reader).Descendants().Where(x => x.Name.LocalName == "Data"))
                    if ((string?)d.Attribute("Name") is { Length: > 0 } name) fields[name] = d.Value;
            }
            catch (XmlException) { }   // damaged XML: the message fallback applies
            return fields;
        }

        private static string LastInMessage(string? message, string label)
        {
            var found = "";
            foreach (var line in (message ?? "").Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith(label, StringComparison.OrdinalIgnoreCase) && t[label.Length..].Trim() is { Length: > 0 } v && v != "-") found = v;
            }
            return found;
        }
    }
}
