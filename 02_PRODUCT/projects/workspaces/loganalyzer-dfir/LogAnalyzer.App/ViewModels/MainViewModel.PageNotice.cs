using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>Short true sentences the window shows about a page: a page this edition does not have, and which filters the timeline follows.</summary>
    public partial class MainViewModel
    {
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPageNotice))]
        private string _pageNotice = "";

        public bool HasPageNotice => PageNotice.Length > 0;

        /// <summary>What Home says when a page that no edition of this posture has was asked for; null for a page it has (the licence is judged separately).</summary>
        internal static string? HiddenPageNotice(int tab, StationPosture posture) =>
            ModuleCatalog.Pages.FirstOrDefault(p => p.Tab == tab) is { } page && !ModuleCatalog.TabExists(tab, posture)
                ? $"Pagina „{page.Title}” nu există în ediția acestei stații; s-a deschis „Acasă”."
                : null;

        /// <summary>
        /// The timeline follows the search text, the severities and the period chosen on „Jurnale Windows”, never an event ID filter or the profile
        /// (<c>DatabaseService.TimelineWhere</c>).
        /// </summary>
        internal static string TimelineNote(string search, IReadOnlyList<string>? severities, string? period, bool eventIdFilters)
        {
            var applied = new List<string>();
            if (!string.IsNullOrWhiteSpace(search)) applied.Add($"căutare „{search}”");
            if (severities is not null) applied.Add("severități " + (severities.Count > 0 ? string.Join(", ", severities) : "niciuna"));
            if (period is not null) applied.Add("perioada: " + period);
            var note = applied.Count == 0 ? "" : "Filtre de pe pagina „Jurnale Windows” aplicate cronologiei: " + string.Join("; ", applied) + ".";
            if (!eventIdFilters) return note;
            const string ids = "Filtrele după ID de eveniment (și „Autentificări eșuate”, „Modificări de conturi”, profilul ales) nu se aplică cronologiei.";
            return note.Length == 0 ? ids : note + " " + ids;
        }

        private string TimelineNoteNow()
        {
            var chosen = new[] { (FilterCritical, "Critic"), (FilterHigh, "Ridicat"), (FilterMedium, "Mediu"), (FilterInfo, "Informativ") };
            return TimelineNote(SearchEventsText,
                chosen.All(l => l.Item1) ? null : chosen.Where(l => l.Item1).Select(l => l.Item2).ToList(),
                FilterTimeframePreset is "Ultima zi" or "Ultimele 7 zile" ? FilterTimeframePreset.ToLowerInvariant() : null,
                !string.IsNullOrWhiteSpace(FilterEventId) || FilterFailedLogins || FilterPrivEsc || SelectedProfile?.TargetEventIds is { Count: > 0 });
        }
    }
}
