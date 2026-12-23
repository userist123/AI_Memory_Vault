using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Windows.Investigation;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>The three states of the page: before (the form), during (progress), after (the summary card, the form collapsed).</summary>
    public partial class InvestigationViewModel
    {
        /// <summary>The operator opened the collapsed form again (or asked for a new investigation) while a result is shown.</summary>
        [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFormShown)), NotifyPropertyChangedFor(nameof(ShowSummary))] private bool _formOpen;
        public bool IsFormShown => !IsBusy && (!HasResult || FormOpen);
        public bool ShowSummary => !IsBusy && HasResult && !FormOpen;
        public bool HasRunNotice => RunNotice.Length > 0;

        /// <summary>The step the running analysis reported last, in words. There is no percentage: the pipeline does not measure one.</summary>
        [ObservableProperty] private string _progressStep = "";
        [ObservableProperty] private string _elapsedText = "";
        /// <summary>How the last run ended when it did not finish: what was kept and what to do. "" = nothing to say.</summary>
        [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRunNotice))] private string _runNotice = "";

        [ObservableProperty] private string _cardTitle = "";
        [ObservableProperty] private string _cardCounts = "";
        [ObservableProperty] private string _cardMore = "";
        [ObservableProperty] private string _cardDetections = "";
        [ObservableProperty] private string _cardGaps = "";
        [ObservableProperty] private string _collectionLine = "";
        public ObservableCollection<string> CardGravest { get; } = new();

        [ObservableProperty] private string _rulesIntro = NoCaseText;
        public ObservableCollection<MatchedRule> MatchedRules { get; } = new();

        // the empty states: "" = there is something to show; without a case they say so
        [ObservableProperty] private string _findingsEmpty = NoCaseText;
        [ObservableProperty] private string _peopleEmpty = NoCaseText;
        [ObservableProperty] private string _antiForensicsEmpty = NoCaseText;
        [ObservableProperty] private string _timelineEmpty = NoCaseText;

        [ObservableProperty] private bool _isFindingsSelected;
        /// <summary>„Simplu” lists the result group and „Colectări”; this shows every other section, so none is out of reach.</summary>
        [ObservableProperty] private bool _showAllSections;

        public const string NoCaseText = "Niciun caz deschis: porniți o analiză sau deschideți un caz.";

        private Timer? _clock;
        private readonly Stopwatch _runWatch = new();

        partial void OnIsBusyChanged(bool value)
        {
            _clock?.Dispose();
            _clock = null;
            if (value)
            {
                RunNotice = "";
                ProgressStep = "Se pregătește cazul";
                _runWatch.Restart();
                ElapsedText = InvestigationCasePage.Elapsed(TimeSpan.Zero);
                _clock = new Timer(_ => ElapsedText = InvestigationCasePage.Elapsed(_runWatch.Elapsed), null, 1000, 1000);
            }
            else _runWatch.Stop();
            OnPropertyChanged(nameof(IsFormShown));
            OnPropertyChanged(nameof(ShowSummary));
        }

        partial void OnHasResultChanged(bool value)
        {
            OnPropertyChanged(nameof(IsFormShown));
            OnPropertyChanged(nameof(ShowSummary));
        }

        /// <summary>
        /// The form for this source, from the buttons of „Acasă”: with the result of another case on the page a new investigation starts (that case stays open until a new run produces its
        /// result), instead of the old result being shown as if it were the answer.
        /// </summary>
        public void StartFrom(bool thisStation)
        {
            if (IsBusy) return;
            if (HasResult && !FormOpen) NewInvestigation();
            else if (IntakeFromThisStation != thisStation) IntakeRestart();
            CollectFromThisStation = thisStation;
            IntakeFromThisStation = thisStation;
            FormOpen = true;
        }

        /// <summary>Step 1 with a folder chosen on another page („Încarcă un folder de probe”): this folder, never this station or what was chosen here before (T14-2).</summary>
        public void StartFromFolder(string folder)
        {
            StartFrom(thisStation: false);
            IntakeFromFolder = true;
            CollectFromThisStation = false;
            ClearFiles();
            IntakeFolder = folder;
        }

        [RelayCommand] private void ShowForm() => FormOpen = true;
        [RelayCommand] private void BackToResult() => FormOpen = false;

        /// <summary>
        /// A new investigation: the assistant starts again with no files chosen; the case shown stays open until a new run produces its result. The purpose, the act, the marking, the notes and the
        /// systems belong to the investigation before: they are emptied, so the next report never carries them unseen (lab T3, 22.12.2026).
        /// </summary>
        [RelayCommand]
        private void NewInvestigation()
        {
            if (IsBusy) return;
            IntakeRestart();
            CollectFromThisStation = IntakeFromThisStation;
            ClearFiles();
            ForgetScope();
            ScopePurpose = "";   // tester T8-20: the reason written for the client before is not the reason of this investigation
            CaseName = "";
            ProposeCaseName();
            Log = "";
            RunNotice = "";
            FormOpen = true;
        }

        /// <summary>„Colectare de pe altă stație” brings the evidence of another station; „Insula” is the module of one station alone.</summary>
        public bool HasRemoteCollection => RemoteCollectionIn(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current);
        internal static bool RemoteCollectionIn(LogAnalyzer.Core.Services.Edition.StationPosture posture) => posture != LogAnalyzer.Core.Services.Edition.StationPosture.Standalone;

        // off and on again: the section may already have been left by the list, the property must still select it
        [RelayCommand]
        private void ShowFindings() { IsFindingsSelected = false; IsFindingsSelected = true; }

        /// <summary>„Constatări” with this finding chosen: its sheet is under the table. A finding of another table („Secvențe”, „Integritate air-gap”) is one of the same case.</summary>
        internal void ShowSheetOf(LogAnalyzer.Dfir.Model.Finding finding)
        {
            SelectedFinding = finding;
            if (!IsFindingsSelected) ShowFindings();
        }

        private string _cardCaseId = "";

        private void FillResultCard(InvestigationResult r)
        {
            FormOpen = false;
            RunNotice = "";
            // the closing text and the last export line are about one case: never shown under another one
            if (_cardCaseId != r.Case.Info.CaseId) { ClosureText = ""; ReportStatus = ""; _cardCaseId = r.Case.Info.CaseId; }
            CardTitle = $"Rezultatul cazului „{r.Case.Info.Name}”";
            CardCounts = InvestigationCasePage.SeverityLine(r.Findings, r.Gaps);
            CardGravest.Clear();
            foreach (var s in InvestigationCasePage.Gravest(r)) CardGravest.Add(s);
            CardMore = InvestigationCasePage.MoreLine(r.Findings.Count);
            CardDetections = InvestigationCasePage.DetectionsLine(r);
            CardGaps = InvestigationCasePage.CouldNotReadLine(r.Gaps);
            int evidence;
            try { evidence = r.Case.LoadEvidence().Count; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { evidence = -1; }
            CollectionLine = InvestigationCasePage.CollectionLine(r, evidence);
            RulesIntro = InvestigationCasePage.RulesIntro(r);
            MatchedRules.Clear();
            foreach (var m in InvestigationCasePage.MatchedRules(r)) MatchedRules.Add(m);
            FindingsEmpty = r.Findings.Count > 0 ? "" : "Nicio constatare în acest caz. " + CardGaps + " Lipsa constatărilor nu dovedește că nu s-a întâmplat nimic.";
            PeopleEmpty = PeopleStories.Count > 0 ? "" : "Nicio persoană de arătat în acest caz: nu există constatări din care să reiasă cine.";
        }
    }
}
