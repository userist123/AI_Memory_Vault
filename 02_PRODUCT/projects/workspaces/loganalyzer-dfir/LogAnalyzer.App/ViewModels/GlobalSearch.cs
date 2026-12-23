using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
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

        // the words a client uses: how what he types begins (without diacritics; a space at the end = the whole word), what the same thing is called where a person reads it, and what
        // Windows writes for it
        private static readonly (string[] Typed, string[] Forms, string[] Recorded)[] Names =
        [
            (["sters", "stears", "sterg", "delete", "elimin"], ["șters", "ștears", "șterg", "delet", "elimin"], []),
            (["copia", "copie", "copy "], ["copia", "copie", "copy"], []),
            (["stick", "usb "], ["stick", "usb"], []),
            (["parol", "password "], ["parol", "password"], [WrongPassword]),
            (["conect", "autentific", "logare", "logon ", "login "], ["conect", "autentific", "logon", "login", "log on", "logged on", "authenticat"], [WrongPassword]),
            (["golit", "golir", "goli ", "cleared "], ["golit", "golire", "cleared"], []),
            (["oprit", "oprir", "shutdown "], ["oprit", "oprire", "shutdown", "stopped"], []),
            (["instal"], ["instal"], []),
            (["descarc", "download"], ["descărc", "download"], []),
            (["tipari", "printat", "print ", "imprim"], ["tipări", "print", "imprim"], []),
            (["esua", "esuea", "esec", "nereusi", "refuz", "failed ", "failure "], ["eșua", "eșec", "nereuși", "nu a reușit", "refuz", "fail"], [WrongPassword]),
            (["gresi", "incorect", "wrong "], ["greși", "incorect", "wrong", "eșua", "eșec", "nereuși", "refuz"], [WrongPassword, "bad password"]),
            (["jurnal", "log ", "eventlog "], ["jurnal", "event log", "eventlog", "audit log", "log file"], []),
            // „cine a intrat” asks who got in: the refused attempts are not the answer
            (["intrat", "intrare", "intrari"], ["intrat", "intrare", "conectare reușită", "conectare cu drepturi", "successfully logged on"], []),
            (["deconect"], ["deconectare", "deconectat", "logoff"], []),
            // the words the sentences of the event tables are made of, so that the plural and the other forms find them
            (["fisier"], ["fișier"], []),
            (["program"], ["program"], []),
            (["porni"], ["pornit", "pornire"], []),
            (["creat", "crear"], ["creat", "creare"], []),
            (["modific"], ["modificat", "modificare"], []),
            (["adaug"], ["adăugat", "adăugare"], []),
            (["scos", "scoas"], ["scos", "scoas"], []),
            (["activat"], ["activat"], []),
            (["dezactiv"], ["dezactivat", "dezactivare"], []),
            (["reusi"], ["reușit"], []),
            (["activit"], ["activitate", "activități"], []),
            (["planific"], ["planificat", "planificare"], []),
            (["servici"], ["serviciu", "servicii", "service"], []),
            (["driver"], ["driver"], []),
            (["script"], ["script"], []),
            (["blocat", "bloca ", "blocar"], ["blocat", "blocare", "locked out"], []),
            (["administrator"], ["administrator"], []),
            (["grup"], ["grup", "group"], []),
            (["audit"], ["audit"], []),
            (["politic"], ["politic", "policy"], []),
            (["schimb"], ["schimbat", "schimbare"], []),
            (["reset"], ["resetare", "resetat", "reset"], []),
            (["cerut", "cerer"], ["cerut", "cerere"], []),
            (["acces"], ["acces"], []),
            (["drept"], ["drept"], []),
            (["folosi"], ["folosit", "folosire"], []),
            (["scris", "scrier"], ["scris", "scriere"], []),
            (["citit", "citir"], ["citit", "citire"], []),
            (["deschid", "deschis"], ["deschidere", "deschis"], []),
            (["obiect"], ["obiect"], []),
            (["special"], ["special"], []),
            (["folder", "dosar"], ["folder", "dosar"], []),
            (["suport", "dispozitiv"], ["suport", "dispozitiv", "stick", "usb"], []),
            (["firewall", "paravan"], ["firewall", "paravan"], []),
        ];

        /// <summary>The status with which Windows records that the password of an existing account was wrong.</summary>
        private const string WrongPassword = "0xc000006a";

        // left out when another word stands beside them: every sentence has them. The note under the results names the words that were looked for
        private static readonly HashSet<string> Between = ["de", "la", "in", "pe", "cu", "si", "sau", "a", "al", "ai", "ale", "un", "o", "alt", "alte", "asupra", "eveniment", "evenimente", "evenimentele", "statie", "statia", "statiei", "calculator", "calculatorul", "din", "prin", "pentru", "care", "ce", "cine", "cand", "unde", "au", "fost", "este", "sunt", "s-a", "s-au"];

        // what stands between quotes is one word, looked for as it is written
        private static readonly Regex Typed = new("[„“”\"«]([^„“”\"«»]+)[“”\"»]|\\S+", RegexOptions.CultureInvariant);

        /// <summary>The typed words in their order; <c>Whole</c> = it stood between quotes.</summary>
        private static List<(string Text, bool Whole)> Split(string text) =>
            Typed.Matches(text).Select(m => m.Groups[1].Success ? (Text: m.Groups[1].Value.Trim(), Whole: true) : (Text: m.Value.TrimStart('(', '„', '"').TrimEnd(')', ',', ';', '!', '?', '.', '”', '"') is { Length: > 0 } w ? w : m.Value, Whole: false))
                .Where(w => w.Text.Length > 0).ToList();

        /// <summary>The words of a typed text, each with the other names of the same thing. All of them have to be in what is found.</summary>
        internal static SearchWords WordsOf(string text)
        {
            var typed = Split(text).DistinctBy(w => Folded(w.Text)).ToList();
            var own = typed.Where(w => w.Whole || !Between.Contains(Folded(w.Text))).ToList();
            if (own.Count == 0) own = typed;
            return new SearchWords(own.Count == 0 ? [new SearchWord(text, [], [])] : [.. own.Select(w => w.Whole ? new SearchWord(w.Text, [], []) : Word(w.Text))], EventSummary.Of);
        }

        /// <summary>
        /// What the rows (events, registry, timeline) are searched for: an account and what happened to it, said side by side („conturi șterse”), are one expression, the one the line of the
        /// event says. Apart, „cont” and „șters” stand in every line about a deleted file („de contul …”).
        /// </summary>
        internal static SearchWords RowWordsOf(string text)
        {
            var found = WordsOf(text);
            if (Expression(text) is not { } said) return found;
            var words = found.Words.ToList();
            var account = words.FindIndex(w => w.Typed == Account);
            if (account < 0) return found;      // it was typed between quotes too: looked for as it is written
            words[account] = new SearchWord(said.Phrase, said.Forms, []);
            words.RemoveAt(words.FindIndex(w => Folded(w.Typed) == said.Action));
            return found with { Words = words };
        }

        /// <summary>
        /// The account and what happened to it, when they stand side by side and the account is what was changed; null in „fișier șters de contul ana” or „ce a șters contul ana”, where it is the
        /// one that did it: together the two would then be looked for in vain, and the answer would say that no event is about it.
        /// </summary>
        private static (string Phrase, string[] Forms, string Action)? Expression(string text)
        {
            var typed = Split(text);
            string At(int i) => i < 0 || i >= typed.Count || typed[i].Whole ? "" : Folded(typed[i].Text);
            for (var i = 0; i < typed.Count; i++)
            {
                if (!AccountWords.Contains(At(i)) || BeforeWhoDidIt.Contains(At(i - 1))) continue;
                // „cont șters”, „contul a fost șters”
                var after = At(i + 1) is "a" or "au" && At(i + 2) == "fost" ? i + 3 : At(i + 1) is "este" or "sunt" or "s-a" or "s-au" ? i + 2 : i + 1;
                // „ștergerea contului”, „cine a șters contul”, „când a fost șters contul”; after any other word it is said of that one („fișier șters contul ana”)
                var before = i == 1 || (At(i - 2) == "fost" || At(i - 2) is "a" or "au" && At(i - 3) == "cine") && Enumerable.Range(0, i - 1).All(k => Between.Contains(At(k))) ? i - 1 : -1;
                foreach (var action in new[] { At(after), At(before) })
                    if (AccountActions.FirstOrDefault(a => a.Typed.Any(t => (action + " ").StartsWith(t, StringComparison.Ordinal))) is { Phrase: { } phrase } known) return (phrase, known.Forms, action);
            }
            return null;
        }

        private static readonly HashSet<string> AccountWords = ["cont", "contul", "conturi", "conturile", "contului", "conturilor"];
        private static readonly HashSet<string> BeforeWhoDidIt = ["de", "din", "pe", "la", "in", "cu", "prin", "pentru", "asupra", "sub"];
        private const string Account = "cont ";

        // how the word begins; a space at the end = the whole word („noi” is not „noiembrie”)
        private static readonly (string[] Typed, string Phrase, string[] Forms)[] AccountActions =
        [
            (["creat", "crear", "nou ", "noi ", "noua ", "noul ", "noile "], "cont creat", ["cont de utilizator nou", "cont nou", "account was created"]),
            (["sters", "stears", "sterg"], "cont șters", ["cont de utilizator șters", "account was deleted"]),
            (["modificat", "modificar"], "cont modificat", ["account was changed"]),
            (["blocat", "blocar"], "cont blocat", ["cont de utilizator blocat", "locked out"]),
            (["adaugat", "adaugar"], "cont adăugat", ["account was added", "member was added"]),
            (["dezactiv"], "cont dezactivat", ["account was disabled"]),
            (["activat"], "cont activat", ["account was enabled"]),
        ];

        private static bool IsExpression(SearchWord word) => AccountActions.Any(a => a.Phrase == word.Typed);

        private static SearchWord Word(string typed)
        {
            var folded = Folded(typed);
            // „cont” is looked for as a word: „contract” and „control” are something else
            if (AccountWords.Contains(folded)) return new SearchWord(Account, ["contul", "conturi", "contului", "account", "cont.", "cont,", "cont:", "cont)"], []);
            // a name, a path or a number has no other forms
            var names = folded.All(c => char.IsLetter(c) || c == '-') ? Names.Where(n => n.Typed.Any(t => (folded + " ").StartsWith(t, StringComparison.Ordinal))).ToList() : [];
            return new SearchWord(typed, [.. names.SelectMany(n => n.Forms).Where(f => Folded(f) != folded)], [.. names.SelectMany(n => n.Recorded)]);
        }

        /// <summary>How a searched text is looked for in the rows of a page when it is not simply „holds this text”; said after the text in quotes.</summary>
        internal static string Manner(string text)
        {
            var words = RowWordsOf(text).Words;
            if (words.FirstOrDefault(w => w.Forms.Count > 0 && IsExpression(w)) is { } said) return $" (expresia „{said.Typed}” {(words.Count > 1 ? "și celelalte cuvinte, în orice ordine" : "sau o altă formă a ei")})";
            return words.Count > 1 ? " (toate cuvintele, în orice ordine)" : words[0].All.Count > 1 ? " sau o altă formă a cuvântului" : "";
        }

        public static SearchAnswer Find(SearchSource source, IDatabaseService database, CancellationToken stop)
        {
            var text = source.Text;
            var words = WordsOf(text).Words;
            string[][] folded = [.. words.Select(w => w.All.Select(Folded).ToArray())];
            bool Any(params string?[] texts) => HoldsAll(folded, texts);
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
            var findings = source.Case?.Findings.ToList() ?? [];

            // the alerts come first and the most serious of them on top, so that a mild finding with a calming sentence is never read as the answer while an alert says something else;
            // with a case open the alerts of the advanced pages are its findings too, and those are listed as findings
            var ids = findings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
            AddAll("Alerte" + from, source.Alerts.Where(a => !ids.Contains(a.Title.Split(" · ")[0]) && Any(a.Title, a.Plain, a.Explanation, a.MitreTechniqueId, a.MitreTacticName, a.ComplianceTag)).OrderByDescending(a => a.SeverityRank),
                a => Line(SearchPlace.Alert, words, a.Title, Short(a.Plain.Length > 0 ? a.Plain : a.Explanation), a,
                    [("textul alertei", a.Plain), ("explicația alertei", a.Explanation), ("tehnica MITRE", a.MitreTechniqueId), ("tactica MITRE", a.MitreTacticName), ("cerința de care ține", a.ComplianceTag)]));

            // then what the open case holds: beside it the events may be those of other files
            if (findings.Count > 0)
                AddAll("Constatările cazului deschis", findings.Where(f => Any([f.FindingId, f.Title, .. Places(f).Select(p => p.Text)])).OrderByDescending(f => f.Severity),
                    f => Line(SearchPlace.Finding, words, $"{f.FindingId} · {f.Title}", Short(new[] { f.PlainWhat, f.HumanSummary, f.Description }.First(t => t.Length > 0 || t == f.Description)), f, Places(f)));
            if (source.Case is { } open)
            {
                AddAll("Stick-uri și discuri USB din caz", Sticks(open.Timeline, folded, stop), s => Line(SearchPlace.Stick, words, s.Name, $"seria {s.Serial}", s.Serial, [("înregistrarea din caz", s.Record)]));
                AddAll("Conturi din caz", (open.Identity?.Identities ?? []).Where(i => Any(i.DisplayName, i.NameHistory, i.Sid, i.Key)),
                    i => Line(SearchPlace.Account, words, i.DisplayName, Short(i.Hosts.Count == 0 ? "" : "pe " + string.Join(", ", i.Hosts)), i, [("numele avute de cont", i.NameHistory), ("identificatorul contului (SID)", i.Sid), ("cheia contului", i.Key)]));
            }

            var search = RowWordsOf(text);
            if (search.Words.Count > 1) search = search with { Each = new int[search.Words.Count] };
            var (rows, filter) = SearchedRows.Of(database, search, text);
            var events = rows.GetEventsCount(filter, null!, [], stop);
            Add("Evenimente din jurnalele Windows" + from, events, events == 0 ? [] : rows.GetEvents(Most, 0, filter, null!, [], stop).Select(e => Line(SearchPlace.Event, words, EventSummary.Of(e),
                    string.Join(" · ", new[] { CaseClock.At(e.TimeCreated.Ticks == 0 ? null : new DateTimeOffset(StoredTime.ToUtc(e.TimeCreated), TimeSpan.Zero)), $"EID {e.EventId}", e.MachineName ?? "" }.Where(t => t.Length > 0)), e, Places(e), "Găsit în textul sau în câmpurile evenimentului.")),
                new SearchHit(SearchPlace.AllEvents, events == 1 ? "Arată evenimentul în „Jurnale Windows (EVTX)”" : $"Arată toate cele {RoText.Count(events, "eveniment", "evenimente")} în „Jurnale Windows (EVTX)”", "", null));

            var values = rows.GetRegistryArtifactsCount(filter, stop);
            Add("Artefacte de registru" + from, values, values == 0 ? [] : rows.GetRegistryArtifacts(Most, 0, filter, stop).Select(r => Line(SearchPlace.Registry, words,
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
            AddAll("Reguli de detecție", source.Rules().Where(r => Any(r.RuleName, r.FileStem, r.Text)), r => Line(SearchPlace.Rule, words, r.RuleName, "", r, [("numele fișierului regulii", r.FileStem), ("textul regulii", r.Text)]));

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
                    // the filter of the timeline gets one text, as the row writes it: the longest of those found
                    var shown = new[] { e.Summary, e.Path, e.RemoteIp }.Where(t => !string.IsNullOrEmpty(t))
                        .SelectMany(t => words.SelectMany(w => w.All).Select(f => (Text: t!, Form: f, At: At(t!, f)))).Where(p => p.At >= 0).MaxBy(p => p.Form.Length);
                    first.Add(new SearchHit(SearchPlace.Timeline, Short(e.Summary is { Length: > 0 } s ? s : e.Path),
                        string.Join(" · ", new[] { CaseClock.At(e.Time.Utc), e.Host ?? "" }.Where(t => t.Length > 0)), shown.Text is null ? text : shown.Text.Substring(shown.At, Math.Min(shown.Form.Length, shown.Text.Length - shown.At))));
                }
                Add("Cronologia cazului deschis", count, first);
            }

            var rowWords = search.Words.ToList();
            var expression = rows is SearchedRows ? rowWords.FindIndex(IsExpression) : -1;
            // „cont creat ieri”: the events that say „cont creat” are counted, not those that hold the other words too
            var none = expression >= 0 && (search.Each is { } each ? each[expression] : events) == 0;
            var said = none ? $"Niciun eveniment din jurnalele Windows în care s-a căutat nu spune „{rowWords[expression].Typed}”. " : "";
            if (groups.Count == 0 && rowWords.Count > 1) said += Alone(search, source, database, findings, stop);
            var answer = Answer(source, groups, words);
            if (expression >= 0 && !none) said += $"La evenimente și la registru s-a căutat expresia „{rowWords[expression].Typed}”. ";
            return answer with { Note = said + answer.Note };
        }

        /// <summary>No row holds all the words: how many hold each of them; "" = none does. The events were counted by the search itself.</summary>
        private static string Alone(SearchWords search, SearchSource source, IDatabaseService database, List<Finding> findings, CancellationToken stop)
        {
            var alone = new List<string>();
            for (var w = 0; w < search.Words.Count; w++)
            {
                stop.ThrowIfCancellationRequested();
                var word = search.Words[w];
                string[][] one = [word.All.Select(Folded).ToArray()];
                var (rows, filter) = SearchedRows.Of(database, new SearchWords([word], EventSummary.Of), word.Typed);
                var count = search.Each![w] + rows.GetRegistryArtifactsCount(filter, stop)
                    + source.Alerts.Count(a => HoldsAll(one, a.Title, a.Plain, a.Explanation, a.MitreTechniqueId, a.MitreTacticName, a.ComplianceTag))
                    + findings.Count(f => HoldsAll(one, [f.FindingId, f.Title, .. Places(f).Select(p => p.Text)]));
                if (count > 0 && word.Typed.Length > 2) alone.Add($"„{Short(word.Typed.TrimEnd(), 80)}” singur: {RoText.Number(count)}");
            }
            return alone.Count == 0 ? "" : $"Nu există rânduri cu toate cuvintele; {string.Join(", ", alone)}. ";
        }

        private static SearchAnswer Answer(SearchSource source, List<SearchGroup> groups, IReadOnlyList<SearchWord> words)
        {
            var forms = words.SelectMany(w => w.Forms).Distinct(StringComparer.Ordinal).ToList();
            var code = words.Any(w => w.Recorded.Count > 0) ? " și codul cu care Windows notează o parolă greșită" : "";
            var also = (words.Count == 1 ? "" : $"S-a căutat ce are toate cuvintele: „{string.Join("”, „", words.Select(w => Short(w.Typed.TrimEnd(), 80)))}”. ")
                + (forms.Count == 0 ? "" : $"S-au căutat și formele „{string.Join("”, „", forms)}” (la evenimente, în descrierea pe care o arată tabelul){code}. ");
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
        internal static IEnumerable<(string Serial, string Name, string Record)> Sticks(IReadOnlyList<TimelineEvent> timeline, string[][] words, CancellationToken stop)
        {
            var found = new Dictionary<string, (string Name, string Record)>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < timeline.Count; i++)
            {
                if (i % 4096 == 0) stop.ThrowIfCancellationRequested();
                var e = timeline[i];
                if (e.Source != "USB" || UsbSummary.Match(e.Summary) is not { Success: true } m || found.ContainsKey(m.Groups[2].Value)) continue;
                if ((HoldsAll(words, e.Summary) ? e.Summary : e.Fields.Values.FirstOrDefault(v => HoldsAll(words, v)) ?? (HoldsAll(words, [e.Summary, .. e.Fields.Values]) ? e.Summary : null)) is { } record)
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

        private static SearchHit Line(SearchPlace place, IReadOnlyList<SearchWord> words, string title, string detail, object? target, IEnumerable<(string Place, string? Text)> places, string otherwise = "")
        {
            // the first word the line does not show
            if (words.FirstOrDefault(w => !w.All.Any(f => Has(f, title, detail)))?.All is not { } forms) return new SearchHit(place, title, detail, target);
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

        /// <summary>Each word stands, in one of its forms, in one of the texts; the words are folded.</summary>
        private static bool HoldsAll(string[][] words, params string?[] texts)
        {
            string[] folded = [.. texts.Where(t => !string.IsNullOrEmpty(t)).Select(t => Folded(t!))];
            return folded.Length > 0 && Array.TrueForAll(words, forms => Array.Exists(forms, f => Array.Exists(folded, t => t.Contains(f, StringComparison.Ordinal))));
        }

        private static readonly ConcurrentDictionary<char, string> Letters = new();

        /// <summary>Small letters without their marks, as the working database compares them: a long timeline is folded once, not compared again for every form.</summary>
        internal static string Folded(string text)
        {
            if (Ascii.IsValid(text)) return text.ToLowerInvariant();
            var folded = new StringBuilder(text.Length);
            foreach (var c in text)
                if (c < 128) folded.Append(char.ToLowerInvariant(c)); else folded.Append(Letters.GetOrAdd(c, Letter));
            return folded.ToString();
        }

        private static string Letter(char c)
        {
            if (char.IsSurrogate(c)) return c.ToString();
            string whole;
            try { whole = c.ToString().Normalize(NormalizationForm.FormD); }
            catch (ArgumentException) { return c.ToString(); }      // no character of Unicode
            return string.Concat(whole.Where(p => CharUnicodeInfo.GetUnicodeCategory(p) != UnicodeCategory.NonSpacingMark).Select(char.ToLowerInvariant));
        }

        private static string Short(string? text, int max = 200) => EventFacts.Shown(text, max);
    }
}
