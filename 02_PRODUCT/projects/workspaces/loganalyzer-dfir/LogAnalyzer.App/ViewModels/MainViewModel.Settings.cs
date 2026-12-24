using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.Views;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Setări” in the main window: the page, the size of the text of the pages, the page the application opens on, and the emptying of the working database.</summary>
    public partial class MainViewModel : ISettingsShell
    {
        /// <summary>The display choices of this Windows user.</summary>
        internal UiSettingsStore Display { get; } = new();

        private SettingsViewModel? _settings;
        public SettingsViewModel Settings => _settings ??= new SettingsViewModel(this, Display, Auth, Investigation);

        /// <summary>The gear button of the header and Ctrl+, : at both levels, the menu of the level stays as it is.</summary>
        [RelayCommand]
        private void OpenSettings() => OpenTab(RoleProfiles.TabSettings);

        // ───────────── size of the text ─────────────

        /// <summary>What the content of the pages is multiplied by (1, 1.15 or 1.3); the frame around it keeps its size.</summary>
        public double TextScaleFactor => Display.Current.ScaleFactor;

        // ───────────── start page ─────────────

        private bool _startPageOpened;

        /// <summary>Called once by the constructor. A page asked for at the command line is opened after the window is up, so it wins over this choice.</summary>
        private void OpenStartPage()
        {
            Display.Changed += () => OnPropertyChanged(nameof(TextScaleFactor));
            Display.Changed += () => Investigation.ChangeTableClock(Display.Current.Clock);
            Investigation.ChangeTableClock(Display.Current.Clock);
            SelectedTabIndex = StartPages.Resolve(Display.Current, CanStartOn);
            _startPageOpened = true;
        }

        /// <summary>Written only while „Ultima pagină folosită” is chosen; „Setări” itself is not a page to come back to.</summary>
        private void RememberLastPage(int tab)
        {
            if (_startPageOpened && Display.Current.StartPage == StartPage.LastUsed && tab != RoleProfiles.TabSettings && Display.Current.LastTab != tab)
                Display.Update(s => s with { LastTab = tab });
        }

        public bool CanStartOn(int tab) => HiddenPageNotice(tab, StationPostureContext.Current) is null && CanOpenTab(tab)
            && AdvancedNav.TabAfterLevelChange(RoleNavigation, tab, simple: IsSimpleLevel) == tab;

        public bool OpenPage(int tab) => OpenTab(tab);

        public int EventRules => SigmaRules.Count;

        // ───────────── the working database ─────────────

        /// <summary>Seam for tests: a question with „Da” and „Nu” („Nu” is the usual answer).</summary>
        internal Func<string, string, bool> Ask { get; set; } = (question, title) =>
            MessageBox.Show(question, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        internal const string EmptyDatabaseQuestion =
            "Se golește baza de lucru: evenimentele, cheile de registru, alertele și cronologia arătate acum în paginile avansate dispar de pe ecran și de pe disc.\n\n"
            + "Cazurile, probele, rapoartele și registrele nu se ating. Ca să vedeți din nou datele, deschideți cazul sau încărcați jurnalele.\n\nGoliți baza de lucru?";

        /// <summary>Empties what the advanced pages show, as a new import does before it reads its files. No case, evidence or register is touched.</summary>
        public async Task<string> EmptyWorkingDatabaseAsync()
        {
            if (IsLoading) return "Nu s-a golit nimic: acum se încarcă probe. Încercați din nou după ce se termină.";
            if (!Ask(EmptyDatabaseQuestion, "Golirea bazei de lucru")) return "Nu s-a golit nimic.";
            if (AuthApp.TryRecord(OperationAudit.WorkspaceEmpty, $"cerere; evenimente={TotalEventsCount}; chei de registru={TotalRegistryCount}") is { } error)
                return "Nu s-a golit nimic: jurnalul de audit nu poate fi scris (" + error + ").";
            _caseWorkspaceCts?.Cancel();
            await _workspaceGate.WaitAsync();
            try
            {
                await Task.Run(_databaseService.ClearDatabase);
                PagesShowLoadedFiles();                      // and no report names the files whose rows are gone
                AlertsAre("");
                Events.Clear(); RegistryArtifacts.Clear(); DetectedIssues.Clear(); TimelineItems.Clear();
                ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats(); UpdateDatabaseSize();
                await RunAnalysisAsync(announce: false);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                AuthApp.Record(OperationAudit.WorkspaceEmptyFailed, "eșuată: " + ex.GetType().Name);
                return "Baza de lucru nu a putut fi golită: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
            finally { _workspaceGate.Release(); }
            AuthApp.Record(OperationAudit.WorkspaceEmpty, "golită");
            return "Baza de lucru a fost golită. Cazurile și probele au rămas neatinse.";
        }
    }
}
