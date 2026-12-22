using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.Input;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Încarcă jurnale Windows” and „Încarcă un folder de probe”: the button that stops the import, and what the pages and the reports say about an import that did not read everything.</summary>
    public partial class MainViewModel
    {
        /// <summary>The import that can still be stopped; null once the files are read (the analysis of what was read is short and has no half-way).</summary>
        private ImportRun? _import;
        /// <summary>What the search for files in the chosen folder could not do; told with the problems of the import that follows.</summary>
        private string _folderProblem = "";

        public bool CanStopImport => _import is { StopAsked: false };

        [RelayCommand(CanExecute = nameof(CanStopImport))]
        private void StopImport()
        {
            _import?.Stop();
            LoadingSubDetail = "Se oprește importul; ce s-a citit până acum se păstrează.";
            ImportCanBeStopped(_import);
        }

        private void ImportCanBeStopped(ImportRun? import)
        {
            _import = import;
            OnPropertyChanged(nameof(CanStopImport));
            StopImportCommand.NotifyCanExecuteChanged();
        }

        /// <summary>The source of the pages after an import: the loaded files, and what is missing of them. It stays there, and in the reports, until other data is loaded.</summary>
        internal static string ImportSourceLine(string missing) => missing.Length == 0 ? NoCaseSourceLine : NoCaseSourceLine + " " + missing;

        /// <summary>What <see cref="ImportSourceLine"/> added; null when the pages show a case.</summary>
        internal static string? MissingFromImport(string sourceLine) =>
            sourceLine.StartsWith(NoCaseSourceLine, StringComparison.Ordinal) ? sourceLine[NoCaseSourceLine.Length..].Trim() : null;

        /// <summary>An import that broke off (the working database could not be emptied or read): the window is free again and says it, and the pages show what the database holds.</summary>
        private void ImportFailed(Exception ex)
        {
            IsLoading = false;
            var why = $"Importul nu s-a terminat: {ex.Message.TrimEnd('.')}. Paginile pot fi goale sau incomplete.";
            WorkspaceSourceLine = ImportSourceLine(why);
            ReloadEvtxFromDb(); ReloadRegistryFromDb(); ReloadTimelineFromDb(); ReloadDashboardStats();
            StatusMessage = why;
            _auditService.LogAction("IMPORT_ERRORS", ex.GetType().Name + ": " + ex.Message);
            MessageBox.Show(why, "Import incomplet", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>The files of a folder and of the folders in it. When the folders in it cannot be gone through, only its own files, and <paramref name="problem"/> says so.</summary>
        internal static string[] FilesOf(string folder, out string problem)
        {
            problem = "";
            try
            {
                var files = new DirectoryInfo(folder).EnumerateFiles("*.*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }).Select(f => f.FullName).ToArray();
                if (files.Length > 0) return files;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"{folder}: subfolderele nu au putut fi parcurse ({ex.Message.TrimEnd('.')}); s-au luat numai fișierele aflate direct în el.";
            }
            return Directory.GetFiles(folder);
        }
    }
}
