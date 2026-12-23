using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Infrastructure.Parsers;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What an import does not read: every such file is named, with the page that reads it, and a folder made mostly of them is offered to the case first.</summary>
    public partial class MainViewModel
    {
        private const int LeftOutNamed = 40;

        /// <summary>The files this import does not read, by name, with the page that reads them; "" = none. Said in the pages, the reports and the window after the import; the audit has every name.</summary>
        internal static string LeftOutFiles(IReadOnlyList<string> skipped, int most = LeftOutNamed)
        {
            if (skipped.Count == 0) return "";
            string Named(List<string> files)
            {
                var names = files.Take(most).Select(f => Path.GetFileName(f));
                return string.Join("; ", names) + (files.Count > most ? $"; și încă {RoText.Count(files.Count - most, "fișier", "fișiere")} (toate numele sunt în jurnalul de audit)" : "");
            }
            var forCase = skipped.Where(f => CsvImportReport.PageThatReads(f) is not null).ToList();
            var others = skipped.Except(forCase).ToList();
            var said = new List<string>();
            if (forCase.Count > 0) said.Add($"Necitite de acest import, dar citite de „Investigație completă (caz)”: {Named(forCase)}.");
            if (others.Count > 0) said.Add($"Necitite, fiindcă acest import citește numai .evtx, .reg, .dat (registru) și .csv: {Named(others)}.");
            return string.Join(" ", said);
        }

        /// <summary>A file of a kind this import does not read and the case page is for: a registry hive or another file without extension, Prefetch, a shortcut, a history, a capture.</summary>
        private static bool IsForTheCase(string file) =>
            ImportRun.KindOf(file) == ImportRun.Kind.None && (Path.GetExtension(file).Length == 0 || CsvImportReport.PageThatReads(file) is not null);

        /// <summary>Asked before a folder replaces what is loaded. True = the person chose the case: its page has the folder chosen and nothing was loaded or emptied here.</summary>
        internal bool TakesTheFolderToTheCase(string folder, IReadOnlyList<string> files)
        {
            int forCase = files.Count(IsForTheCase);
            if (forCase * 2 <= files.Count) return false;
            if (!Ask($"Din {RoText.Count(files.Count, "fișier", "fișiere")} ale folderului, {forCase} sunt de felul pe care acest import nu îl citește (registru fără extensie, Prefetch, scurtături, istoric de navigare). "
                    + "Pentru asemenea probe este „Investigație completă (caz)”.\n\nDeschideți „Investigație completă (caz)” cu acest folder ales?\n\n"
                    + "Dacă răspundeți „Nu”, se încarcă în pagini numai ce poate citi acest import.", "Folder de probe")) return false;
            _folderProblem = "";
            Investigation.IntakeFromFolder = true;
            Investigation.IntakeFolder = folder;
            if (OpenWherever(RoleProfiles.TabInvestigation))
                StatusMessage = "Folderul este ales în „Investigație completă (caz)”, la „Primește probe de la o stație”: apăsați „Înainte”. Aici nu s-a încărcat nimic.";
            return true;
        }

        /// <summary>The last line about a case or a control; the problems of an import are never added to it.</summary>
        private string _activityLine = "";

        /// <summary>The status line after the analysis of the loaded files: what was said about the import follows it, under its own name; a sentence about a case stays as it is.</summary>
        internal static string SayAfterAnalysis(string status, string activityLine, string warning) =>
            warning.Length == 0 || status == activityLine && activityLine.Length > 0 || status.Contains(warning, StringComparison.Ordinal) ? status : $"{status} {warning}";

        /// <summary>The application holds something: events, registry values, alerts or an open case. The „no data yet” panel asks this, not the events alone.</summary>
        public bool HasLoadedData => TotalEventsCount > 0 || TotalRegistryCount > 0 || DetectedIssues.Count > 0 || OpenCaseId.Length > 0;

        private void RaiseHasLoadedData() => OnPropertyChanged(nameof(HasLoadedData));
        partial void OnTotalEventsCountChanged(int value) => RaiseHasLoadedData();
        partial void OnTotalRegistryCountChanged(int value) => RaiseHasLoadedData();

        internal const string AboutTheImport = "Despre fișierele încărcate: ";
    }
}
