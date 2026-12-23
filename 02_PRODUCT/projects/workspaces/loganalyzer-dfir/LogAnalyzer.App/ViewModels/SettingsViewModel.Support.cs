using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.UI.Services;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Setări”, the last two cards: the package for the support and the shortcuts.</summary>
    public sealed partial class SettingsViewModel
    {
        // ───────────── Asistență ─────────────

        /// <summary>The whole content of the package that „Salvează” writes; empty until it is prepared.</summary>
        public ObservableCollection<SupportFile> SupportFiles { get; } = new();
        [ObservableProperty] private string _supportStatus = "";
        [ObservableProperty] private bool _hasSupport;
        private SupportPackage? _support;

        private void ForgetSupport()
        {
            _support = null; HasSupport = false;
            SupportFiles.Clear();
        }

        /// <summary>Step one: the content is made and shown. Nothing is written.</summary>
        [RelayCommand]
        private async Task PrepareSupportAsync()
        {
            ForgetSupport();
            SupportStatus = "Aplicația se verifică pe ea însăși; durează câteva secunde…";
            var (display, expert) = (_store.Current, Shell.IsExpertLevel);
            var package = await Task.Run(() => SupportPackage.Build(_sources.SupportFacts() with
            {
                Display = display, ExpertLevel = expert, VersionDate = ReleaseFacts.VersionDate(_sources.BaseDirectory),
                Checks = _sources.SelfChecks(_sources.BaseDirectory), Files = InstalledFiles.Check(_sources.BaseDirectory),
            }, _sources.LogDirectory, DateTimeOffset.UtcNow));
            _support = package;
            foreach (var f in package.Files) SupportFiles.Add(f);
            HasSupport = true;
            SupportStatus = "Mai jos este tot ce conține pachetul. Citiți, apoi salvați-l; aplicația nu îl trimite nicăieri.";
        }

        /// <summary>Step two: exactly what is shown is written, and the export is in the audit.</summary>
        [RelayCommand]
        private void SaveSupport() => SupportStatus = SaveSupportTo(null) ?? SupportStatus;

        /// <param name="path">A test gives the place; null asks the person.</param>
        /// <returns>The sentence for the page; null = the person closed the dialog.</returns>
        internal string? SaveSupportTo(string? path)
        {
            if (_support is not { } package) return "Pregătiți întâi conținutul pachetului.";
            if (path is null)
            {
                var dlg = new SaveFileDialog { FileName = package.SuggestedName, Filter = "Arhivă ZIP (*.zip)|*.zip", Title = "Unde se salvează pachetul pentru asistență" };
                if (dlg.ShowDialog() != true) return null;
                path = dlg.FileName;
            }
            try
            {
                return ExportAudit.Run("(fără caz)", "pachet pentru asistență (.zip)", package.Files.Count, path, () => File.WriteAllBytes(path, package.ToZip()))
                       ?? $"Pachetul a fost salvat: {path}. Îl puteți trimite la asistență.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Pachetul nu a putut fi salvat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }

        [RelayCommand]
        private void OpenLogFolder() => SupportStatus = OpenFolder(_sources.LogDirectory);

        // ───────────── Scurtături de la tastatură ─────────────

        public IReadOnlyList<SettingLine> Shortcuts { get; } = [.. KeyboardShortcuts.All.Select(s => new SettingLine(s.Keys, s.Does))];
        public string ShortcutsNote => KeyboardShortcuts.ControlNote;
    }
}
