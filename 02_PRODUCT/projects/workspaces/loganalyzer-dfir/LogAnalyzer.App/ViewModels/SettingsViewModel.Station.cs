using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Setări”, the cards about this station: the data and its place, the lists of detection, the licence and the version.</summary>
    public sealed partial class SettingsViewModel
    {
        // ───────────── Date ─────────────

        public ObservableCollection<SettingLine> DataLines { get; } = new();
        /// <summary>"" = the sizes below are complete.</summary>
        [ObservableProperty] private string _dataNote = "";
        [ObservableProperty] private string _dataStatus = "";
        private int _dataRead;

        private async Task ReadDataAsync()
        {
            var mine = ++_dataRead;
            DataNote = "Se calculează mărimea cazurilor…";
            var lines = await Task.Run(() => StationData.Read(_sources.DataDirectory, _sources.CommonDirectory));
            if (mine != _dataRead) return;
            Fill(DataLines, lines);
            DataNote = "";
        }

        [RelayCommand]
        private void OpenDataFolder() => DataStatus = OpenFolder(_sources.DataDirectory);

        private string OpenFolder(string path) =>
            Directory.Exists(path) ? _sources.OpenFolder(path) ?? "" : "Folderul nu există încă pe această stație: " + path;

        [RelayCommand]
        private async Task EmptyWorkingDatabaseAsync()
        {
            DataStatus = await Shell.EmptyWorkingDatabaseAsync();
            await ReadDataAsync();
        }

        // ───────────── Liste de detecție ─────────────

        /// <summary>How many rules look at the evidence of a case and at the events loaded on the pages.</summary>
        [ObservableProperty] private string _rulesLine = "";
        private int _rulesRead;

        /// <summary>A pack of lists is accepted only when it is signed with a key compiled into this program; without one the button would refuse every pack.</summary>
        public bool AcceptsDataPacks => DataPack.TrustedKeys.Count > 0;
        public bool RefusesDataPacks => !AcceptsDataPacks;

        private async Task ReadRulesAsync()
        {
            var mine = ++_rulesRead;
            RulesLine = "Se numără regulile…";
            var catalog = await Task.Run(() => RuleCatalogCoverage.Read([Path.Combine(_sources.BaseDirectory, "Rules")], []));
            if (mine != _rulesRead) return;
            RulesLine = RulesText(catalog, Shell.EventRules);
        }

        internal static string RulesText(RuleCatalog? catalog, int eventRules) => (catalog is null
                ? "Regulile din folderul „Rules” al programului nu au putut fi citite: investigația completă nu are regulile Sigma și YARA."
                : $"Reguli Sigma și YARA livrate cu programul: {RoText.Number(catalog.Rules)}."
                  + (catalog.FailedFiles > 0 ? $" {RoText.Count(catalog.FailedFiles, "fișier de reguli nu a putut fi citit întreg", "fișiere de reguli nu au putut fi citite întregi")}." : ""))
            + $" Reguli pe evenimentele Windows: {RoText.Number(eventRules)}.";

        // ───────────── Licență și versiune ─────────────

        public ObservableCollection<SettingLine> LicenceLines { get; } = new();
        /// <summary>The licence ends soon or has ended; "" = nothing to say.</summary>
        [ObservableProperty] private string _licenceWarning = "";
        [ObservableProperty] private string _installedStatus = "";
        public ObservableCollection<string> InstalledDetails { get; } = new();

        private void ReadLicence()
        {
            var about = _sources.About();
            LicenceWarning = about?.Warning ?? "";
            Fill(LicenceLines, about is null ? [new("Licența", "nu poate fi citită în această sesiune")] : LicenceText(about, ReleaseFacts.VersionDate(_sources.BaseDirectory)));
        }

        internal static IReadOnlyList<SettingLine> LicenceText(AboutViewModel about, string? versionDate)
        {
            var lines = new List<SettingLine> { new("Programul", about.ProductName), new("Versiunea", about.Version) };
            if (versionDate is not null) lines.Add(new("Data versiunii", versionDate));
            lines.Add(new("Modulul licenței", about.Module));
            lines.Add(new("Valabilă până la", about.Expiry));
            lines.Add(new("Starea licenței", about.LicenseState));
            lines.Add(new("Semnătura programului", about.SignatureState));
            lines.Add(new("Suport și corecții de securitate", "până la data scrisă în Anexa de comandă a contractului (clauza 11 din LICENTA.html)"));
            if (about.SupportContact is { } contact) lines.Add(new("Contact de suport", contact));
            return lines;
        }

        /// <summary>„Verifică fișierele instalate”: on demand, off the interface thread.</summary>
        [RelayCommand]
        private async Task CheckInstalledFilesAsync()
        {
            InstalledDetails.Clear();
            InstalledStatus = "Se verifică fișierele programului…";
            var check = await Task.Run(() => InstalledFiles.Check(_sources.BaseDirectory));
            InstalledStatus = check.Sentence;
            foreach (var d in check.Details) InstalledDetails.Add(d);
        }
    }
}
