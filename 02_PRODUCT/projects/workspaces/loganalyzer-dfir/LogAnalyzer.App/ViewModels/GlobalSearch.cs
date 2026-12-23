using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Infrastructure.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Where a line of the search results opens.</summary>
    public enum SearchPlace { Event, AllEvents, Finding, Alert, Registry, AllRegistry, Stick, Account, Page, Rule, Timeline }

    /// <summary>One line of the results; <paramref name="Target"/> is what it opens, <paramref name="Found"/> says where the text stands when the line does not show it.</summary>
    public sealed record SearchHit(SearchPlace Place, string Title, string Detail, object? Target, string Found = "")
    {
        public override string ToString() => string.Join(". ", new[] { Title, Detail, Found }.Where(t => t.Length > 0));
    }

    public sealed record SearchGroup(string Title, IReadOnlyList<SearchHit> Hits);

    /// <summary>What a search found and where it looked, in the words of the screen.</summary>
    public sealed record SearchAnswer(string Title, IReadOnlyList<SearchGroup> Groups, string Note);

    /// <summary>What is searched besides the working database: copies made on the window's thread, read away from it.</summary>
    /// <param name="RowsFrom">What the events, the alerts and the registry come from when it is not the open case („din fișierele încărcate, nu din caz”); "" = there is nothing to mix up.</param>
    internal sealed record SearchSource(string Text, InvestigationResult? Case, IReadOnlyList<DetectedIssue> Alerts, IReadOnlyList<NavigationEntry> Pages, Func<IReadOnlyList<WorkbenchRule>> Rules, string RowsFrom = "");

    /// <summary>
    /// The search box of the window („Caută în evenimente, reguli și artefacte”): one answer from everything the application holds, group by group. No WPF here and nothing of the window
    /// is touched, so it runs on a background thread.
    /// </summary>
    internal static class GlobalSearch
    {
        /// <summary>At most this many lines of a group; the title of the group always says how many there are.</summary>
        internal const int Most = 20;

        /// <summary>At most this many rows of the timeline of the case are looked through; the note says when there are more.</summary>
        internal const int TimelineRows = 500_000;

        // the ten words a client uses: what he may type, and what the same thing is called in findings and records
        private static readonly (string[] Typed, string[] Searched)[] Words =
        [
            (["șters", "șterse", "ștergere", "delete", "deleted", "eliminat", "eliminare"], ["șters", "șterg", "delet", "elimina"]),
            (["copiat", "copiate", "copiere", "copy"], ["copia", "copie", "copy"]),
            (["stick", "usb"], ["stick", "usb"]),
            (["parolă", "parole", "password"], ["parol", "password"]),
            (["conectare", "conectat", "autentificare", "logon", "login"], ["conect", "autentific", "logon"]),
            (["golit", "golire", "cleared"], ["golit", "golire", "cleared"]),
            (["oprit", "oprire", "shutdown"], ["oprit", "oprire", "shutdown", "stopped"]),
            (["instalat", "instalare", "install"], ["instal"]),
            (["descărcat", "descărcare", "download"], ["descărc", "download"]),
            (["tipărit", "tipărire", "printat", "imprimat", "print"], ["tipări", "print", "imprim"]),
        ];

        /// <summary>The text itself, and for one of the words above the other names of the same thing.</summary>
        internal static IReadOnlyList<string> Forms(string text)
        {
            var group = Words.FirstOrDefault(g => g.Typed.Any(w => CultureInfo.InvariantCulture.CompareInfo.Compare(w, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) == 0));
            return group.Searched is null ? [text] : [text, .. group.Searched.Where(w => !Has(text, w) || !Has(w, text))];
        }

        public static SearchAnswer Find(SearchSource source, IDatabaseService database, CancellationToken stop)
        {
            var text = source.Text;
            var forms = Forms(text);
            bool Any(params string?[] texts) => forms.Any(f => Has(f, texts));
            var groups = new List<SearchGroup>();
            void Add(string what, int count, IEnumerable<SearchHit> first, SearchHit? all = null)
            {
                if (count == 0) return;
                var hits = first.Take(Most).ToList();
                var title = $"{what}: {RoText.Number(count)}" + (count > hits.Count ? $" (mai jos primele {hits.Count})" : "");
                if (all is not null) hits.Add(all);
                groups.Add(new SearchGroup(title, hits));
            }
            void AddAll<T>(string what, IEnumerable<T> found, Func<T, SearchHit> line)
            {
                var list = new List<T>();
                foreach (var item in found) { stop.ThrowIfCancellationRequested(); list.Add(item); }
                Add(what, list.Count, list.Take(Most).Select(line));
            }

            var from = source.RowsFrom.Length == 0 ? "" : ", " + source.RowsFrom;

            // what the open case holds comes first: beside it the events may be those of other files
            var findings = source.Case?.Findings.ToList() ?? [];
            if (findings.Count > 0)
                AddAll("Constatările cazului deschis", findings.Where(f => Any(f.FindingId, f.Title) || Any([.. Places(f).Select(p => p.Text)])),
                    f => Line(SearchPlace.Finding, forms, $"{f.FindingId} · {f.Title}", Short(new[] { f.PlainWhat, f.HumanSummary, f.Description }.First(t => t.Length > 0 || t == f.Description)), f, Places(f)));
            if (source.Case is { } open)
            {
                AddAll("Stick-uri și discuri USB din caz", Sticks(open.Timeline, text, stop), s => Line(SearchPlace.Stick, forms, s.Name, $"seria {s.Serial}", s.Serial, [("înregistrarea din caz", s.Record)]));
                AddAll("Conturi din caz", (open.Identity?.Identities ?? []).Where(i => Any(i.DisplayName, i.NameHistory, i.Sid, i.Key)),
                    i => Line(SearchPlace.Account, forms, i.DisplayName, Short(i.Hosts.Count == 0 ? "" : "pe " + string.Join(", ", i.Hosts)), i, [("numele avute de cont", i.NameHistory), ("identificatorul contului (SID)", i.Sid), ("cheia contului", i.Key)]));
            }

            var events = database.GetEventsCount(text, null!, [], stop);
            Add("Evenimente din jurnalele Windows" + from, events, events == 0 ? [] : database.GetEvents(Most, 0, text, null!, [], stop).Select(e => Line(SearchPlace.Event, [text], EventSummary.Of(e),
                    string.Join(" · ", new[] { CaseClock.At(e.TimeCreated.Ticks == 0 ? null : new DateTimeOffset(StoredTime.ToUtc(e.TimeCreated), TimeSpan.Zero)), $"EID {e.EventId}", e.MachineName ?? "" }.Where(t => t.Length > 0)), e, Places(e), "Găsit în textul sau în câmpurile evenimentului.")),
                new SearchHit(SearchPlace.AllEvents, events == 1 ? "Arată evenimentul în „Jurnale Windows (EVTX)”" : $"Arată toate cele {RoText.Count(events, "eveniment", "evenimente")} în „Jurnale Windows (EVTX)”", "", null));

            // with a case open the alerts of the advanced pages are its findings, already listed
            var ids = findings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
            AddAll("Alerte" + from, source.Alerts.Where(a => !ids.Contains(a.Title.Split(" · ")[0]) && Any( a.Title, a.Plain, a.Explanation, a.MitreTechniqueId, a.MitreTacticName, a.ComplianceTag)),
                a => Line(SearchPlace.Alert, forms, a.Title, Short(a.Plain.Length > 0 ? a.Plain : a.Explanation), a,
                    [("textul alertei", a.Plain), ("explicația alertei", a.Explanation), ("tehnica MITRE", a.MitreTechniqueId), ("tactica MITRE", a.MitreTacticName), ("cerința de care ține", a.ComplianceTag)]));

            var values = database.GetRegistryArtifactsCount(text, stop);
            Add("Artefacte de registru" + from, values, values == 0 ? [] : database.GetRegistryArtifacts(Most, 0, text, stop).Select(r => Line(SearchPlace.Registry, [text],
                    Short(string.Join(" · ", new[] { r.Category, r.ValueName }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } name ? name : r.KeyPath), Short(r.KeyPath), r,
                    [("datele valorii", r.ValueData), ("calea cheii", r.KeyPath), ("numele valorii", r.ValueName)])),
                new SearchHit(SearchPlace.AllRegistry, values == 1 ? "Arată artefactul în „Analiza registrului Windows”" : $"Arată toate cele {RoText.Count(values, "artefact", "artefacte")} în „Analiza registrului Windows”", "", null));

            AddAll("Paginile aplicației", MainViewModel.MatchingPages(source.Pages, text), p =>
            {
                var (about, words) = ModuleCatalog.FoundByWords(p.Tab, p.Title);
                var typed = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => !Has(w, p.Title, about));
                var by = typed is null ? null : words.Split(", ").FirstOrDefault(w => Has(typed, w));
                return new SearchHit(SearchPlace.Page, p.Title, about, p.Tab, by is null ? "" : $"Găsit după cuvântul „{by}”.");
            });
            AddAll("Reguli de detecție", source.Rules().Where(r => Any(r.RuleName, r.FileStem, r.Text)), r => Line(SearchPlace.Rule, forms, r.RuleName, "", r, [("numele fișierului regulii", r.FileStem), ("textul regulii", r.Text)]));

            // last: it is the longest list, and the findings above say what it means
            var timeline = source.Case?.Timeline;
            if (timeline is not null)
            {
                var count = 0;
                var first = new List<SearchHit>();
                for (var i = 0; i < timeline.Count && i < TimelineRows; i++)
                {
                    if (i % 4096 == 0) stop.ThrowIfCancellationRequested();
                    var e = timeline[i];
                    if (!Any(e.Summary, e.Path, e.RemoteIp)) continue;
                    count++;
                    if (first.Count >= Most) continue;
                    // the filter of the timeline gets the text as the row writes it
                    var shown = new[] { e.Summary, e.Path, e.RemoteIp }.SelectMany(t => forms.Select(f => (Text: t ?? "", Form: f))).First(p => p.Text.Length > 0 && At(p.Text, p.Form) >= 0);
                    var at = At(shown.Text, shown.Form);
                    first.Add(new SearchHit(SearchPlace.Timeline, Short(e.Summary is { Length: > 0 } s ? s : e.Path),
                        string.Join(" · ", new[] { CaseClock.At(e.Time.Utc), e.Host ?? "" }.Where(t => t.Length > 0)), shown.Text.Substring(at, Math.Min(shown.Form.Length, shown.Text.Length - at))));
                }
                Add("Cronologia cazului deschis", count, first);
            }

            return Answer(source, groups, forms);
        }

        private static SearchAnswer Answer(SearchSource source, List<SearchGroup> groups, IReadOnlyList<string> forms)
        {
            var also = forms.Count == 1 ? "" : $"S-au căutat și formele „{string.Join("”, „", forms.Skip(1))}”, în afară de evenimente și registru (acolo numai cuvântul scris). ";
            var quoted = $"„{Short(source.Text, 80)}”";
            var identities = source.Case is null || source.Case.Identity is not null;
            var where = "evenimentele din jurnalele Windows (textul, numărul, sursa, stația și câmpurile lor), alerte, artefacte de registru"
                + (source.RowsFrom.Length == 0 ? "" : $" (toate {source.RowsFrom})")
                + (source.Case is null ? "" : identities ? "; constatările, stick-urile și conturile cazului deschis" : "; constatările și stick-urile cazului deschis") + "; pagini și reguli";
            var not = source.Case is null
                ? "Nu este deschis niciun caz, deci nu s-a căutat în constatări, stick-uri și conturi."
                : (identities ? "" : "Conturile acestui caz nu au fost reconstituite (analizat cu o versiune mai veche), deci nu s-a căutat în ele. ")
                  + (source.Case.Timeline.Count > TimelineRows ? $"În cronologia cazului s-a căutat numai în primele {RoText.Number(TimelineRows)} de rânduri. " : "")
                  + "În cronologia cazului s-a căutat în descrierea, calea și adresa rândurilor, nu în conținutul fișierelor.";
            return groups.Count == 0
                ? new SearchAnswer($"Nimic găsit pentru {quoted} în {where}.", [], also + not)
                : new SearchAnswer($"Rezultate pentru {quoted}", groups, $"S-a căutat în {where}. {also}{not}");
        }

        /// <summary>The devices of the case whose records hold the text, each once, by serial number. The summary of a record („USB nume (serie): …”) says both, also after the case is reopened.</summary>
        internal static IEnumerable<(string Serial, string Name, string Record)> Sticks(IReadOnlyList<TimelineEvent> timeline, string text, CancellationToken stop)
        {
            var found = new Dictionary<string, (string Name, string Record)>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < timeline.Count; i++)
            {
                if (i % 4096 == 0) stop.ThrowIfCancellationRequested();
                var e = timeline[i];
                if (e.Source != "USB" || UsbSummary.Match(e.Summary) is not { Success: true } m || found.ContainsKey(m.Groups[2].Value)) continue;
                if ((Has(text, e.Summary) ? e.Summary : e.Fields.Values.FirstOrDefault(v => Has(text, v))) is { } record)
                    found.Add(m.Groups[2].Value, (m.Groups[1].Value.Trim() is { Length: > 0 } name ? name : "Dispozitiv USB fără nume", record));
            }
            return found.Select(f => (f.Key, f.Value.Name, f.Value.Record));
        }

        private static readonly Regex UsbSummary = new(@"^USB (.*?) ?\(([^()]+)\):", RegexOptions.CultureInvariant);

        // ---- where a text was found, when the line does not show it

        private static IEnumerable<(string Place, string? Text)> Places(Finding f)
        {
            foreach (var text in new[] { f.PlainWhat, f.HumanSummary, f.Description, f.Plain, f.TechnicalSummary }) yield return ("textul constatării", text);
            yield return ("fișierul constatării", f.File);
            yield return ("contul constatării", f.User);
            yield return ("stația constatării", f.Host);
            yield return ("programul constatării", f.Process);
            yield return ("adresa constatării", f.Ip);
            yield return ("domeniul constatării", f.Domain);
            yield return ("regula constatării", f.RuleId);
            yield return ("tehnica MITRE", f.MitreTechniqueId);
            foreach (var s in f.SupportingEvidence)
                foreach (var text in new[] { s.Description, s.Quote, s.Locator }) yield return ($"dovada {s.EvidenceId}", text);
        }

        private static IEnumerable<(string Place, string? Text)> Places(ParsedEvent logged)
        {
            var xml = logged.XmlData ?? "";
            var end = xml.IndexOf("</System>", StringComparison.Ordinal);
            foreach (Match field in Field.Matches(end < 0 ? xml : xml[end..]))
            {
                string name = WebUtility.HtmlDecode(field.Groups[1].Value + field.Groups[3].Value), value = WebUtility.HtmlDecode(field.Groups[2].Value + field.Groups[4].Value);
                yield return ($"câmpul „{Short(name, 80)}”", value);
                yield return ("numele unui câmp", name);
            }
            yield return ("textul evenimentului", logged.Message);
            yield return ("sursa evenimentului", logged.ProviderName);
            if (end > 0) yield return ("contul care a scris evenimentul (SID)", Writer.Match(xml, 0, end).Groups[1].Value);
        }

        // a field of the event data by its name, or an element of the user data and of the rows made from a table; a tag ends before the next „<”, so a text full of them is read once
        private static readonly Regex Field = new(@"<Data Name=['""]([^'""<]{1,300})['""][^<>]*>([^<]*)|<([A-Za-z_][\w.:-]*)(?: [^<>]*)?>([^<]+)", RegexOptions.CultureInvariant);
        private static readonly Regex Writer = new(@"<Security UserID=['""]([^'""]+)['""]", RegexOptions.CultureInvariant);

        private static SearchHit Line(SearchPlace place, IReadOnlyList<string> forms, string title, string detail, object? target, IEnumerable<(string Place, string? Text)> places, string otherwise = "")
        {
            if (forms.Any(f => Has(f, title, detail))) return new SearchHit(place, title, detail, target);
            foreach (var (where, whole) in places)
                if (!string.IsNullOrEmpty(whole) && forms.Select(f => At(whole, f)).FirstOrDefault(i => i >= 0, -1) is var at and >= 0)
                {
                    var from = Math.Max(0, at - 60);
                    if (from > 0 && char.IsLowSurrogate(whole[from])) from--;
                    return new SearchHit(place, title, detail, target, $"Găsit în {where}: {(from > 0 ? "…" : "")}{EventFacts.ShownFrom(whole, from, 160)}");
                }
            return new SearchHit(place, title, detail, target, otherwise);
        }

        private static int At(string whole, string text) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(whole, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

        /// <summary>One of the texts holds the searched one; capitals and diacritics do not matter („stefan” finds „Ștefan”).</summary>
        internal static bool Has(string text, params string?[] texts) => texts.Any(t => !string.IsNullOrEmpty(t) && At(t, text) >= 0);

        private static string Short(string? text, int max = 200) => EventFacts.Shown(text, max);
    }
}
