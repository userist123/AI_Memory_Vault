using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Edition;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// „Salt rapid” (Ctrl+K): the pages THIS module and licence offer (the role's main pages and the „Avansat” menu), filtered by what is typed;
    /// Enter opens the first match through <see cref="OpenTab"/> (licence and module checks). Lab VM 2026-11-06: the palette was a fixed list of
    /// seven old pages with hard-coded tab numbers, shared its text with the event search and could not reach Active Directory.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>The text typed in the palette (its own, not the event search).</summary>
        [ObservableProperty] private string _paletteQuery = string.Empty;

        /// <summary>At most this many pages are listed.</summary>
        public const int PaletteMaxMatches = 12;

        /// <summary>The pages that match the typed text, in menu order; those that are off now come last, with the reason.</summary>
        public IReadOnlyList<NavigationEntry> PaletteMatches => PaletteFilter(PaletteEntries(), PaletteQuery);

        partial void OnPaletteQueryChanged(string value) { OnPropertyChanged(nameof(PaletteMatches)); OnPropertyChanged(nameof(PaletteMoreLine)); }

        /// <summary>How many matching pages the list has no room for; "" = all are shown.</summary>
        public string PaletteMoreLine => MoreLine(MatchingPages(PaletteEntries(), PaletteQuery).Count);

        internal static string MoreLine(int matching) => matching <= PaletteMaxMatches ? ""
            : $"și încă {LogAnalyzer.Dfir.Language.RoText.CountFem(matching - PaletteMaxMatches, "pagină", "pagini")}: scrieți o parte din nume.";

        partial void OnIsCommandPaletteVisibleChanged(bool value)
        {
            if (value) { PaletteQuery = string.Empty; OnPropertyChanged(nameof(PaletteMatches)); OnPropertyChanged(nameof(PaletteMoreLine)); }
        }

        /// <summary>Every page the sidebar can open: „Acasă” (its fixed first entry), the role's enabled main pages, then the „Avansat” pages, one entry per tab.</summary>
        private IEnumerable<NavigationEntry> PalettePages() =>
            new[] { new NavigationEntry("Acasă", HomeViewModel.HomeTabIndex, true, "") }
                .Concat(RoleNavigation.Where(n => n.Enabled))
                .Concat(AdvancedMenu.SelectMany(s => s.Pages).Select(p => new NavigationEntry(p.Title, p.Tab, true, "")))
                .GroupBy(n => n.Tab).Select(g => g.First());

        /// <summary>
        /// What the quick jump looks in: the pages that open, then the pages of this edition that are off now. T11-4: such a page was „not in this edition”, although only its network
        /// functions were off, and nothing said who turns them on.
        /// </summary>
        private IEnumerable<NavigationEntry> PaletteEntries() => WithOffPages(PalettePages(), StationPostureContext.Current,
            LogAnalyzer.Core.Services.Connectivity.AppModeContext.IsAirGapped ? LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped : LogAnalyzer.Core.Services.Connectivity.AppMode.Network, HasRight);

        internal static IReadOnlyList<NavigationEntry> WithOffPages(IEnumerable<NavigationEntry> open, StationPosture module, LogAnalyzer.Core.Services.Connectivity.AppMode mode, Func<string, bool> has)
        {
            var pages = open.ToList();
            return pages.Concat(ModuleCatalog.OffPages(module, mode, has).Where(o => pages.All(p => p.Tab != o.Page.Tab))
                .Select(o => new NavigationEntry(o.Page.Title, o.Page.Tab, false, o.Reason))).ToList();
        }

        /// <summary>Why the network functions are off and who turns them on, for the pages that show something of theirs.</summary>
        public string NetworkOffReason => ModuleCatalog.NetworkOffReason(StationPostureContext.Current);

        /// <summary>The tooltip of the mode badge: what the mode means and who can change it, then what decided it at start (a refused policy says why there).</summary>
        public string ModeExplanation => $"{ModuleCatalog.ModeExplanation(StationPostureContext.Current, IsAirGappedMode)}{Environment.NewLine}Decizia de la pornire: {ModeReasonText}";

        /// <summary>
        /// Case- and diacritic-insensitive: „active”, „investigatie”, „Investigație” all match; every word typed must appear in the title, or else begin a word of what the page is for or
        /// of the words people use for it (<see cref="ModuleCatalog.FoundByWords"/>). The pages with the words in their title come first; the pages that are off come after those that open.
        /// </summary>
        public static IReadOnlyList<NavigationEntry> PaletteFilter(IEnumerable<NavigationEntry> pages, string query) => MatchingPages(pages, query).Take(PaletteMaxMatches).ToList();

        /// <summary>Every page that matches, not only as many as the quick jump has room for.</summary>
        internal static IReadOnlyList<NavigationEntry> MatchingPages(IEnumerable<NavigationEntry> pages, string query)
        {
            var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return pages.Select(p => (Page: p, Rank: InTitle(p) ? 0 : InWords(p) ? 1 : 2)).Where(p => p.Rank < 2).OrderBy(p => p.Page.Enabled ? 0 : 1).ThenBy(p => p.Rank).Select(p => p.Page).ToList();

            bool InTitle(NavigationEntry p) => words.All(w => Fold(p.Title).Contains(w, StringComparison.Ordinal));
            bool InWords(NavigationEntry p)
            {
                var (about, others) = ModuleCatalog.FoundByWords(p.Tab, p.Title);
                var known = string.Concat(Fold($" {p.Title} {about} {others}").Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : ' '));
                return words.All(w => known.Contains(" " + w, StringComparison.Ordinal));
            }
        }

        private static string Fold(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in (s ?? "").Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        /// <summary>Opens a page from the palette and closes it.</summary>
        [RelayCommand]
        private void PaletteOpen(int tab)
        {
            IsCommandPaletteVisible = false;
            OpenWherever(tab);
        }

        /// <summary>
        /// Opens a page found by its name or by what is on it; an „Avansat” page switches the menu to Expert so the sidebar shows where it is. „Setări” does not: its button is
        /// in the header at both levels.
        /// </summary>
        private bool OpenWherever(int tab)
        {
            // the level changes only for a page that will open (review round 2: a refused page left Expert switched on and saved)
            if (tab is not (HomeViewModel.HomeTabIndex or RoleProfiles.TabSettings) && RoleProfile is not null && CanOpenTab(tab) && !RoleNavigation.Any(n => n.Tab == tab)) { IsExpertLevel = true; AdvancedPagesOpen = true; }
            return OpenTab(tab);
        }

        /// <summary>Enter in the palette: the first match, when there is one that opens (a page that is off stays in the list, with its reason).</summary>
        [RelayCommand]
        private void PaletteOpenFirst()
        {
            if (PaletteMatches.FirstOrDefault() is { Enabled: true } first) PaletteOpen(first.Tab);
        }
    }
}
