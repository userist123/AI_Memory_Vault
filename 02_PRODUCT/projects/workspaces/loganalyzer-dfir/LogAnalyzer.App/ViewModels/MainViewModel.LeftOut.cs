using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using LogAnalyzer.Infrastructure.Parsers;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What an import does not read: every such file is named, with the page that reads it, and a folder that has files only the case reads is offered to the case first.</summary>
    public partial class MainViewModel
    {
        private const int LeftOutNamed = 40;

        /// <summary>The files this import does not read, by name, with the page that reads them; "" = none. Said in the pages, the reports and the window after the import; the audit has every name.</summary>
        /// <param name="ofTheCase"><see cref="OnlyForTheCase"/> of the files, when it is known already.</param>
        internal static string LeftOutFiles(IReadOnlyList<string> skipped, int most = LeftOutNamed, List<string>? ofTheCase = null)
        {
            if (skipped.Count == 0) return "";
            string Named(List<string> files)
            {
                var names = files.Take(most).Select(f => Path.GetFileName(f));
                return string.Join("; ", names) + (files.Count > most ? $"; și încă {RoText.Count(files.Count - most, "fișier", "fișiere")} (toate numele sunt în jurnalul de audit)" : "");
            }
            var forCase = ofTheCase ?? OnlyForTheCase(skipped);
            var others = skipped.Except(forCase).ToList();
            var said = new List<string>();
            if (forCase.Count > 0) said.Add($"Necitite de acest import, dar citite de „Investigație completă (caz)”: {Named(forCase)}.");
            if (others.Count > 0) said.Add($"Necitite, fiindcă acest import citește numai .evtx, .reg, .dat (registru) și .csv: {Named(others)}.");
            return string.Join(" ", said);
        }

        // the kinds of file the case knows by what is in them: a scheduled task, a transcript, the lists written by the collector. A whole disk has hundreds of thousands of files
        private static readonly string[] KnownByContent = ["", ".xml", ".txt", ".log", ".json", ".bin", ".hiv", ".hive", ".trace"];
        private const int OpenedAtMost = 5_000;

        /// <summary>
        /// The files that this import does not read and a parser of „Investigație completă (caz)” takes, by the rule of the case itself: the name and, for the first
        /// <see cref="OpenedAtMost"/> whose name does not say, the content. They are opened for it: not on the window's thread.
        /// </summary>
        internal static List<string> OnlyForTheCase(IEnumerable<string> files)
        {
            var opened = 0;
            return [.. files.Where(f => ImportRun.KindOf(f) switch
            {
                ImportRun.Kind.None => Taken(f, "file") || Taken(f, TypeOf(f)),
                ImportRun.Kind.Csv => CsvImportReport.PageThatReads(f) is not null,
                _ => false,
            })];

            static bool Taken(string file, string type) =>
                WindowsParsers.Registry.Candidates(new EvidenceItem { EvidenceId = "", CaseId = "", Source = "", SourceType = type, StoredPath = file }).Count > 0;
            string TypeOf(string file)
            {
                var name = Path.GetFileName(file);
                if (KnownByContent.Contains(Path.GetExtension(name).ToLowerInvariant()) || name.StartsWith("$I", StringComparison.OrdinalIgnoreCase))      // $I…: a record of the Recycle Bin
                    try { if (++opened <= OpenedAtMost) return InvestigationPipeline.ImportType(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { }      // by its name alone
                return name.Equals("hosts", StringComparison.OrdinalIgnoreCase) ? LogAnalyzer.Dfir.Network.HostsFileParser.SourceTypeName
                    : LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.IsHistoryFileName(name) ? LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.SourceTypeName : "file";
            }
        }

        /// <summary>Asked before a folder replaces what is loaded, when it has something only the case reads. True = the person chose the case: its page has the folder chosen and nothing was
        /// loaded or emptied here.</summary>
        /// <param name="forCase"><see cref="OnlyForTheCase"/> of the files.</param>
        internal bool TakesTheFolderToTheCase(string folder, IReadOnlyList<string> files, IReadOnlyList<string> forCase)
        {
            if (forCase.Count == 0) return false;
            const int named = 8;
            var names = string.Join("; ", forCase.Take(named).Select(f => Path.GetFileName(f))) + (forCase.Count > named ? $" și încă {forCase.Count - named}" : "");
            if (!Ask($"Din {RoText.Count(files.Count, "fișier", "fișiere")} ale folderului, acest import nu citește "
                    + (forCase.Count == 1 ? "unul, pe care îl" : $"{RoText.Number(forCase.Count)}, pe care le") + $" citește „Investigație completă (caz)”: {names}.\n\n"
                    + "Deschideți „Investigație completă (caz)” cu acest folder ales?\n\n"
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
