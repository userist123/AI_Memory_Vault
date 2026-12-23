using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
    public enum SearchPlace { Event, AllEvents, Finding, Alert, Registry, AllRegistry, Stick, Account, Page, Rule }

    /// <summary>One line of the results; <paramref name="Target"/> is what it opens.</summary>
    public sealed record SearchHit(SearchPlace Place, string Title, string Detail, object? Target)
    {
        public override string ToString() => Detail.Length == 0 ? Title : $"{Title}. {Detail}";
    }

    public sealed record SearchGroup(string Title, IReadOnlyList<SearchHit> Hits);

    /// <summary>What a search found and where it looked, in the words of the screen.</summary>
    public sealed record SearchAnswer(string Title, IReadOnlyList<SearchGroup> Groups, string Note);

    /// <summary>What is searched besides the working database: copies made on the window's thread, read away from it.</summary>
    internal sealed record SearchSource(string Text, InvestigationResult? Case, IReadOnlyList<DetectedIssue> Alerts, IReadOnlyList<NavigationEntry> Pages, Func<IReadOnlyList<WorkbenchRule>> Rules);

    /// <summary>
    /// The search box of the window („Caută în evenimente, reguli și artefacte”): one answer from everything the application holds, group by group. No WPF here and nothing of the window
    /// is touched, so it runs on a background thread.
    /// </summary>
    internal static class GlobalSearch
    {
        /// <summary>At most this many lines of a group; the title of the group always says how many there are.</summary>
        internal const int Most = 20;

        public static SearchAnswer Find(SearchSource source, IDatabaseService database, CancellationToken stop)
        {
            var text = source.Text;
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

            var events = database.GetEventsCount(text, null!, [], stop);
            Add("Evenimente din jurnalele Windows", events, events == 0 ? [] : database.GetEvents(Most, 0, text, null!, [], stop).Select(e => new SearchHit(SearchPlace.Event, EventSummary.Of(e),
                    string.Join(" · ", new[] { CaseClock.At(e.TimeCreated.Ticks == 0 ? null : new DateTimeOffset(StoredTime.ToUtc(e.TimeCreated), TimeSpan.Zero)), $"EID {e.EventId}", e.MachineName ?? "" }.Where(t => t.Length > 0)), e)),
                new SearchHit(SearchPlace.AllEvents, events == 1 ? "Arată evenimentul în „Jurnale Windows (EVTX)”" : $"Arată toate cele {RoText.Count(events, "eveniment", "evenimente")} în „Jurnale Windows (EVTX)”", "", null));

            var findings = source.Case?.Findings.ToList() ?? [];
            if (findings.Count > 0)
                AddAll("Constatările cazului deschis", findings.Where(f => Has(text, f.FindingId, f.Title, f.PlainWhat, f.HumanSummary, f.Description, f.File, f.User, f.Host, f.Process, f.Ip, f.Domain, f.RuleId, f.MitreTechniqueId)
                        || f.SupportingEvidence.Any(s => Has(text, s.Description, s.Locator, s.Quote))),
                    f => new SearchHit(SearchPlace.Finding, $"{f.FindingId} · {f.Title}", Short(new[] { f.PlainWhat, f.HumanSummary, f.Description }.First(t => t.Length > 0 || t == f.Description)), f));

            // with a case open the alerts of the advanced pages are its findings, already listed
            var ids = findings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
            AddAll("Alerte", source.Alerts.Where(a => !ids.Contains(a.Title.Split(" · ")[0]) && Has(text, a.Title, a.Plain, a.Explanation, a.MitreTechniqueId, a.MitreTacticName, a.ComplianceTag)),
                a => new SearchHit(SearchPlace.Alert, a.Title, Short(a.Plain.Length > 0 ? a.Plain : a.Explanation), a));

            var values = database.GetRegistryArtifactsCount(text, stop);
            Add("Artefacte de registru", values, values == 0 ? [] : database.GetRegistryArtifacts(Most, 0, text, stop).Select(r => new SearchHit(SearchPlace.Registry,
                    Short(string.Join(" · ", new[] { r.Category, r.ValueName }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } name ? name : r.KeyPath), Short(r.KeyPath), r)),
                new SearchHit(SearchPlace.AllRegistry, values == 1 ? "Arată artefactul în „Analiza registrului Windows”" : $"Arată toate cele {RoText.Count(values, "artefact", "artefacte")} în „Analiza registrului Windows”", "", null));

            if (source.Case is { } open)
            {
                AddAll("Stick-uri și discuri USB din caz", Sticks(open.Timeline, text, stop), s => new SearchHit(SearchPlace.Stick, s.Name, $"seria {s.Serial}", s.Serial));
                AddAll("Conturi din caz", (open.Identity?.Identities ?? []).Where(i => Has(text, i.DisplayName, i.NameHistory, i.Sid, i.Key)),
                    i => new SearchHit(SearchPlace.Account, i.DisplayName, Short(i.Hosts.Count == 0 ? "" : "pe " + string.Join(", ", i.Hosts)), i));
            }
            AddAll("Paginile aplicației", source.Pages.Where(p => Has(text, p.Title)), p => new SearchHit(SearchPlace.Page, p.Title, "", p.Tab));
            AddAll("Reguli de detecție", source.Rules().Where(r => Has(text, r.RuleName, r.FileStem, r.Text)), r => new SearchHit(SearchPlace.Rule, r.RuleName, "", r));

            return Answer(source, groups);
        }

        private static SearchAnswer Answer(SearchSource source, List<SearchGroup> groups)
        {
            var quoted = $"„{Short(source.Text, 80)}”";
            var identities = source.Case is null || source.Case.Identity is not null;
            var where = "evenimentele din jurnalele Windows, alerte, artefacte de registru"
                + (source.Case is null ? "" : identities ? ", constatările, stick-urile și conturile cazului deschis" : ", constatările și stick-urile cazului deschis") + ", pagini și reguli";
            var not = source.Case is null
                ? "Nu este deschis niciun caz, deci nu s-a căutat în constatări, stick-uri și conturi."
                : (identities ? "" : "Conturile acestui caz nu au fost reconstituite (analizat cu o versiune mai veche), deci nu s-a căutat în ele. ")
                  + "Nu s-a căutat în restul cronologiei cazului (fișiere, programe rulate, pagini web) și nici în conținutul fișierelor: cronologia are filtrul ei în „Investigație completă (caz)”, secțiunea „Cronologie”.";
            return groups.Count == 0
                ? new SearchAnswer($"Nimic găsit pentru {quoted} în {where}.", [], not)
                : new SearchAnswer($"Rezultate pentru {quoted}", groups, $"S-a căutat în {where}. {not}");
        }

        /// <summary>The devices of the case whose records hold the text, each once, by serial number. The summary of a record („USB nume (serie): …”) says both, also after the case is reopened.</summary>
        internal static IEnumerable<(string Serial, string Name)> Sticks(IReadOnlyList<TimelineEvent> timeline, string text, CancellationToken stop)
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < timeline.Count; i++)
            {
                if (i % 4096 == 0) stop.ThrowIfCancellationRequested();
                var e = timeline[i];
                if (e.Source != "USB" || UsbSummary.Match(e.Summary) is not { Success: true } m || found.ContainsKey(m.Groups[2].Value)) continue;
                if (Has(text, e.Summary) || e.Fields.Values.Any(v => Has(text, v))) found.Add(m.Groups[2].Value, m.Groups[1].Value.Trim() is { Length: > 0 } name ? name : "Dispozitiv USB fără nume");
            }
            return found.Select(f => (f.Key, f.Value));
        }

        private static readonly Regex UsbSummary = new(@"^USB (.*?) ?\(([^()]+)\):", RegexOptions.CultureInvariant);

        /// <summary>One of the texts holds the searched one; capitals and diacritics do not matter („stefan” finds „Ștefan”).</summary>
        internal static bool Has(string text, params string?[] texts) => texts.Any(t => !string.IsNullOrEmpty(t) && CultureInfo.InvariantCulture.CompareInfo.IndexOf(t, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

        private static string Short(string? text, int max = 200) => EventFacts.Shown(text, max);
    }
}
