using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Windows.Audit;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// "Control stație": collects facts from this station (read-only), evaluates them into control checks, per-user
    /// activity and a timeline of notable actions, and saves the report (JSON + PDF) in the station's case.
    /// </summary>
    public partial class StationControlViewModel : ObservableObject
    {
        private ControlReport? _report;

        public ObservableCollection<ControlCheck> Checks { get; } = new();
        public ObservableCollection<UserActivity> Users { get; } = new();
        public ObservableCollection<ActionEntry> Actions { get; } = new();

        [ObservableProperty] private int _periodDays = 90;
        /// <summary>Fixed at compile time by the edition (never chosen by the operator).</summary>
        public LogAnalyzer.Core.Services.Edition.StationPosture Posture { get; } = LogAnalyzer.Core.Services.Edition.StationPostureContext.Current;
        public string PostureLine => "Modulul " + LogAnalyzer.Core.Services.Edition.ModuleCatalog.ModuleName(Posture) + ": se verifică regulile pentru " + Posture switch
        {
            LogAnalyzer.Core.Services.Edition.StationPosture.Standalone => "o stație izolată.",
            LogAnalyzer.Core.Services.Edition.StationPosture.IsolatedNetwork => "o stație dintr-o rețea izolată.",
            _ => "o stație conectată la internet.",
        };
        /// <summary>Simplu: the same fact in plain words (display only; Expert keeps <see cref="PostureLine"/>).</summary>
        public string PostureLineSimple => PlainPostureLine(Posture);
        public static string PlainPostureLine(LogAnalyzer.Core.Services.Edition.StationPosture p) => p switch
        {
            LogAnalyzer.Core.Services.Edition.StationPosture.Standalone => "Ediția: Insula (stație izolată, fără rețea).",
            LogAnalyzer.Core.Services.Edition.StationPosture.IsolatedNetwork => "Ediția: Arhipelag (rețea închisă, fără internet).",
            _ => "Ediția: Continent (stație conectată la internet).",
        };
        /// <summary>The application's naming format the station name is compared with, said once for the tooltip.</summary>
        public const string NamingRuleHelp = "Formatul de denumire cunoscut de aplicație: stație izolată = cod de unitate (cifre) + compartiment (litere) + număr de înregistrare (cifre) + clasificare (1–3 litere), de exemplu 1234DOC5143SV; stație în rețea = prefixul rețelei + WS + număr, de exemplu NETWS01. Doar informativ: nu schimbă controlul.";
        public static string PlainStationDescription(LogAnalyzer.Dfir.Registers.StationName n) =>
            n.Kind == LogAnalyzer.Dfir.Registers.StationNameKind.Unknown ? "" : n.Describe();
        /// <summary>Expert: the same. A name outside the application's format is not mentioned: no unit ever defined a naming rule.</summary>
        public static string ExpertStationDescription(LogAnalyzer.Dfir.Registers.StationName n) => PlainStationDescription(n);
        // T11-13: this is known before anything is read from the station, so it says only the state of the application; what the station is comes from the control
        private static string StationText(string description) =>
            Environment.MachineName + (description.Length == 0 ? "" : " · " + description) + " · funcțiile de rețea ale aplicației: " + (AppModeContext.IsAirGapped ? "oprite" : "pornite");
        [ObservableProperty] private string _inspector = LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoNamed;
        [ObservableProperty] private string _notes = "";
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private string _status = FlowHints[0];
        [ObservableProperty] private string _summary = "";
        [ObservableProperty] private string _statusFilter = "Toate";
        [ObservableProperty] private string _gapsText = "";
        [ObservableProperty] private string _savedReportInfo = "";

        // Checks only the controller can do (docs/dfir/RESEARCH_2026-10-11_CONTROL_STATII_CLASIFICATE.md §3), answered here and printed in the report.
        public ObservableCollection<ManualCheckItem> ManualItems { get; } = new(LogAnalyzer.Dfir.Flow.ManualChecks.All.Select(c => new ManualCheckItem(c)));
        [ObservableProperty] private string _manualSummary = LogAnalyzer.Dfir.Flow.ManualChecks.Summary([]);
        /// <summary>The day the date of the accreditation is judged on: of the control on the page, or today before it.</summary>
        private DateOnly ControlDay => LogAnalyzer.Dfir.Flow.AccreditationDate.DayOf(_report?.Facts.CollectedUtc ?? DateTimeOffset.UtcNow);
        private void HookManual()
        {
            foreach (var m in ManualItems)
                m.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(ManualCheckItem.Answer) or nameof(ManualCheckItem.Note) or nameof(ManualCheckItem.ValidUntil)) TypedChanged();   // all are printed
                    if (e.PropertyName == nameof(ManualCheckItem.Answer)) {
                        ManualSummary = LogAnalyzer.Dfir.Flow.ManualChecks.Summary(ManualItems.Select(x => x.ToResult()).ToList(), ControlDay);
                        // an answer that has become „NU” (or an accreditation that had expired) also undoes the officer's closing kept for the control that is repeated (R19C-1)
                        var nowNo = LogAnalyzer.Dfir.Flow.ManualChecks.Counted(m.ToResult(), ControlDay) == LogAnalyzer.Dfir.Flow.ManualAnswer.No ? m.Check.Id : null;
                        if (nowNo is not null && _unsavedMeasures.TryGetValue(nowNo, out var kept)) ReopenForNewNo(kept);
                        // a „NU” of the controller asks for its measure like a NECONFORM check (T7-2, T7-3)
                        if (_report is not null) { SyncManualMeasures(_report.Facts.CollectedUtc, nowNo); RefreshCorrectiveActionsMissing(); BuildResult(); Summary = SummaryText(); }
                    }
                };
        }
        partial void OnSavedReportInfoChanged(string value) { OnPropertyChanged(nameof(HasSavedReport)); FillNextSteps(); }
        public bool HasSavedReport => SavedReportInfo.Length > 0;

        public string[] StatusFilters { get; } = { "Toate", "NECONFORM", "DE VERIFICAT", "NEDETERMINAT", "CONFORM", "NU SE APLICĂ" };

        public bool HasGaps => GapsText.Length > 0;
        partial void OnGapsTextChanged(string value) => OnPropertyChanged(nameof(HasGaps));

        partial void OnStatusFilterChanged(string value) => FillChecks();

        // Owner 2026-10-11: every code explained on screen (what, why, how, when) for controllers without IT training: list on the left, explanation on the right.
        [ObservableProperty] private ControlCheck? _selectedCheck;
        [ObservableProperty] private CheckExplanation? _selectedExplanation;
        partial void OnSelectedCheckChanged(ControlCheck? value) => SelectedExplanation = value is null ? null : CheckGuides.Explain(value);
        partial void OnSelectedExplanationChanged(CheckExplanation? value) => OnPropertyChanged(nameof(HasSelectedCheck));
        public bool HasSelectedCheck => SelectedExplanation is not null;

        [ObservableProperty] private ActionEntry? _selectedAction;
        public ObservableCollection<CodeExplanation> SelectedActionCodes { get; } = new();
        partial void OnSelectedActionChanged(ActionEntry? value)
        {
            SelectedActionCodes.Clear();
            if (value is null) return;
            foreach (var c in CodeExplainer.FindIn($"{value.Source} {value.Detail}")) SelectedActionCodes.Add(c);
            if (SelectedActionCodes.Count == 0)
                SelectedActionCodes.Add(new CodeExplanation(value.Source, "sursă", "Această sursă nu are încă o explicație în aplicație.", "Arătați înregistrarea unui specialist IT dacă este nevoie.", ""));
        }

        [RelayCommand]
        private void CopyExplanation()
        {
            if (SelectedExplanation is null) { Status = "Alegeți întâi o verificare din listă."; return; }
            try
            {
                if (LogAnalyzer.UI.Services.ExportAudit.Clipboard(LogAnalyzer.UI.Services.ExportAudit.LiveCaseId, "check_explanation", SelectedExplanation.ToPlainText()) is { } refused) { Status = refused; return; }
                Status = "Explicația a fost copiată; o puteți lipi în procesul-verbal.";
            }
            catch (System.Runtime.InteropServices.COMException) { Status = "Clipboard-ul este ocupat de alt program; încercați din nou."; }
        }

        // ───────── WP18 S4: the guided control, "Verifică această stație", in three steps ─────────

        public sealed record PeriodOption(ControlPeriodChoice Choice, string Label);

        private readonly GuidedFlow _flow;

        /// <summary>The line under the wizard for each step (2026-10-22 walkthrough: the first step's hint stayed on steps 2 and 3).</summary>
        private static readonly string[] FlowHints =
        [
            "Apăsați „Înainte” ca să continuați, apoi alegeți perioada. Controlul doar citește; nu modifică stația.",
            "Lăsați gol dacă nu aveți procesul-verbal, apoi apăsați „Înainte”.",
            "Alegeți perioada de verificare, apoi apăsați „Înainte” ca să alegeți procedurile.",
            "Apăsați „Pornește controlul” ca să rulați verificarea. Controlul doar citește; nu modifică stația.",
        ];

        private void SetFlowHint()
        {
            if (_flow.StepIndex >= 0 && _flow.StepIndex < FlowHints.Length) Status = FlowHints[_flow.StepIndex];
        }

        public StationControlViewModel()
        {
            HookManual();
            HookMeasures();
            HookMessages();
            ComparisonChanges.CollectionChanged += (_, _) => RaiseComparison();
            _flow = new GuidedFlow("Verifică această stație",
            [
                new FlowStep("station", "Ce stație?", "Controlul se face pe acest calculator. Aplicația doar citește: nu modifică setările și jurnalele lui."),
                new FlowStep("anchor", "Procesul-verbal anterior (opțional)", "Aveți procesul-verbal al controlului anterior?"),
                new FlowStep("period", "Ce perioadă?", "Alegeți perioada pe care o verificați.", ValidatePeriod),
                new FlowStep("procedures", "Ce proceduri?", "Acestea sunt procedurile după care se judecă stația. O secțiune nedefinită nu poate da CONFORM."),
            ]);
            PeriodOptions = new(Enum.GetValues<ControlPeriodChoice>().Select(c => new PeriodOption(c, ControlPeriods.Label(c))));
            StationLine = StationText(ExpertStationDescription(LogAnalyzer.Dfir.Registers.StationName.Parse(Environment.MachineName)));
            StationLineSimple = StationText(PlainStationDescription(LogAnalyzer.Dfir.Registers.StationName.Parse(Environment.MachineName)));
            LoadPreviousControls();
            InspectorFunction = _headerFunctionDefault = LoadHeaderProfile(out _).InspectorFunction;
            ProposeMarking();
            RaiseFlow();
            // the page lives as long as the application: another account may sign in after this view model was made
            LogAnalyzer.UI.Services.AuthApp.SessionChanged += RefreshTrustRight;
        }

        public ObservableCollection<PeriodOption> PeriodOptions { get; }

        /// <summary>„De la ultimul control” is offered by that name only when there was one; otherwise the option says what it really checks (T1-18).</summary>
        internal static string SinceLastLabel(bool hadControl) => hadControl ? ControlPeriods.Label(ControlPeriodChoice.SinceLastControl)
            : $"Ultimele {ControlPeriods.DefaultDays} de zile (nu există un control anterior)";

        private void RefreshPeriodOptions(bool hadControl)
        {
            var label = SinceLastLabel(hadControl);
            if (PeriodOptions is null || PeriodOptions[0].Label == label) return;
            PeriodOptions[0] = new(ControlPeriodChoice.SinceLastControl, label);
            OnPropertyChanged(nameof(PeriodChoice));   // the replaced row is selected again
        }

        /// <summary>One sentence under the optional anchor question: why the code matters, and that it may stay empty.</summary>
        public const string AnchorWhy = "Scrieți codul de ancorare de pe el: așa se verifică dacă jurnalul stației a rămas același. Puteți lăsa gol, de exemplu la primul control.";
        public string AnchorWhyText => AnchorWhy;

        /// <summary>
        /// The line about earlier controls. „Ultimul control” means one thing on every page: the last control FINISHED, taken from the sealed audit (<see cref="ControlPeriodStart.LastFinished"/>),
        /// in the format Home uses. The newest saved report folder is named separately, only when it is a different moment (a report is saved shortly around the end of its control).
        /// </summary>
        public static string PreviousNoteText(int savedCount, DateTimeOffset? lastFinished, DateTimeOffset? newestSaved, int unreadable)
        {
            string problems = unreadable > 0 ? $" Foldere necitite: {unreadable}." : "";
            if (savedCount == 0 && lastFinished is null) return "Niciun control anterior salvat pe această stație." + problems;
            var parts = new System.Collections.Generic.List<string>();
            if (lastFinished is { } done) parts.Add($"ultimul control terminat: {ControlPeriodStart.Describe(done)}");
            bool sameMoment = lastFinished is { } f && newestSaved is { } s && (f - s).Duration() <= TimeSpan.FromMinutes(30);
            if (newestSaved is { } saved && !sameMoment) parts.Add($"ultimul raport salvat: {ControlPeriodStart.Describe(saved)}");
            var head = savedCount == 0 ? "Niciun raport de control salvat" : RoText.Count(savedCount, "control anterior", "controale anterioare");
            var line = head + (parts.Count > 0 ? "; " + string.Join("; ", parts) : "") + ".";
            if (lastFinished is null) line += " Jurnalul sigilat nu are un control terminat verificabil.";
            return line + problems;
        }
        [ObservableProperty] private ControlPeriodChoice _periodChoice = ControlPeriodChoice.SinceLastControl;
        [ObservableProperty] private int _customDays = 30;
        [ObservableProperty] private string _periodNote = "";
        [ObservableProperty] private string _stationLine = "";
        /// <summary>Simplu wording of <see cref="StationLine"/> (plain words; display only).</summary>
        public string StationLineSimple { get; private set; } = "";
        [ObservableProperty] private string _profileLine = "";
        [ObservableProperty] private string _flowError = "";
        [ObservableProperty] private ControlResultScreen? _result;
        [ObservableProperty] private ControlComparison? _comparison;
        [ObservableProperty] private PreviousControl? _selectedPrevious;
        [ObservableProperty] private string _previousNote = "";
        /// <summary>The non-conformities of this control with their measure, responsible and deadline (matrix HG 585 row 38); the inspector fills them in before the proces-verbal.</summary>
        public ObservableCollection<CorrectiveAction> CorrectiveActionItems { get; } = new();
        [ObservableProperty] private string _correctiveActionsMissing = "";

        /// <summary>The plan of this control: the open actions of the previous control plus one new action per NECONFORM check.</summary>
        internal static System.Collections.Generic.List<CorrectiveAction> BuildCorrectiveActions(ControlReport report, PreviousControl? previous) =>
            CorrectiveActions.Plan(report.Checks, report.Facts.CollectedUtc, previous);

        /// <summary>The "Status" sentence that stops the proces-verbal while an open action lacks its measure, responsible or deadline; null = complete.</summary>
        internal static string? CorrectiveActionsGate(System.Collections.Generic.IEnumerable<CorrectiveAction> items) => CorrectiveActions.Refusal(items.ToList());

        /// <summary>
        /// The control this run is compared with, fixed when the run starts: saving this run's own report never makes it its own "previous control".
        /// </summary>
        private PreviousControl? _previousAtRun;

        private void RebuildCorrectiveActions()
        {
            CorrectiveActionItems.Clear();
            if (_report is not null) foreach (var a in BuildCorrectiveActions(_report, _previousAtRun)) CorrectiveActionItems.Add(a);
            if (_report is not null) CorrectiveActions.SyncManual(CorrectiveActionItems, ManualItems.Select(x => x.ToResult()).ToList(), _report.Facts.CollectedUtc);
            RestoreUnsavedMeasures();
            RefreshCorrectiveActionsMissing();
            foreach (var m in ManualItems) m.ControlDay = _report is null ? null : ControlDay;
            ManualSummary = LogAnalyzer.Dfir.Flow.ManualChecks.Summary(ManualItems.Select(x => x.ToResult()).ToList(), ControlDay);
            foreach (var m in ManualItems)
                m.Previous = _previousAtRun is { } p ? LogAnalyzer.Dfir.Flow.ManualChecks.Recall(ReportClock.Day(p.CollectedUtc), p.Manual?.FirstOrDefault(x => x.Id == m.Check.Id)) : "";
        }

        /// <summary>The comparison printed in the proces-verbal: against the most recent saved control (the one the measures come from), or null when there is none.</summary>
        internal static ControlComparison? ReportComparison(ControlReport report, PreviousControl? previous) =>
            previous is null ? null : ControlComparison.Compare(previous, report.Checks);

        /// <summary>The one sentence under the table, recomputed after every change of a measure.</summary>
        public void RefreshCorrectiveActionsMissing()
        {
            CorrectiveActionsMissing = CorrectiveActions.Refusal(CorrectiveActionItems.ToList()) ?? "";
            RaiseMeasures();
        }

        private void ClearCorrectiveActions() { CorrectiveActionItems.Clear(); CorrectiveActionsMissing = ""; MeasuresStatus = ""; }
        // WP18 S5: the "proces-verbal" fields (decision D3) and the manual marking (decision D4).
        /// <summary>Tests: another header file than the station's.</summary>
        internal static string? ReportHeaderPath { get; set; }
        /// <summary>The unit's header, read every time: one saved on the „Proceduri” page appears on the next report.</summary>
        private static LogAnalyzer.Dfir.Reporting.ReportHeaderProfile LoadHeaderProfile(out string? problem) =>
            LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(ReportHeaderPath, out problem);
        /// <summary>The inspector's function as the header last gave it: while the field still holds it, a new header replaces it.</summary>
        private string _headerFunctionDefault = "";
        /// <summary>The function saved in the header, unless another one was typed; the header may have been saved after the page was made (T10-30). One that cannot be read proposes nothing.</summary>
        private void ProposeInspectorFunction(LogAnalyzer.Dfir.Reporting.ReportHeaderProfile header, string? problem)
        {
            if (problem is not null) return;
            if (InspectorFunction == _headerFunctionDefault) InspectorFunction = header.InspectorFunction;
            _headerFunctionDefault = header.InspectorFunction;
        }
        [ObservableProperty] private string _inspectorFunction = "";
        [ObservableProperty] private string _registrationNumber = "";
        [ObservableProperty] private string _markingLevel = "";
        public string MarkingNote => "Marcajul este propus din scopul confirmat sau din nivelul stației; îl puteți schimba sau șterge. Este tipărit pe fiecare pagină ca „" + ControlReportHeader.MarkingNote + "”.";
        private static string HardwareIdOrUnknown()
        {
            try { return new LogAnalyzer.Core.Services.LicenseService().GetHardwareId(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or System.Management.ManagementException or UnauthorizedAccessException) { return "necunoscut (" + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.') + ")"; }
        }
        private ControlReportHeader BuildHeader(ControlReport r, LogAnalyzer.Dfir.Reporting.ReportHeaderProfile profile) =>
            ControlReportHeader.From(profile, r.Facts, HardwareIdOrUnknown(), Inspector, InspectorFunction, LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.HumanRole, RegistrationNumber, MarkingLevel);
        public ObservableCollection<SectionStatus> ProfileSections { get; } = new();
        public ObservableCollection<PreviousControl> PreviousControls { get; } = new();
        public ObservableCollection<CheckChange> ComparisonChanges { get; } = new();
        public ObservableCollection<string> ResultNextSteps { get; } = new();

        public string FlowTitle => _flow.Title;
        public string FlowProgress => _flow.ProgressText;
        public int FlowStepIndex => _flow.StepIndex;
        public string FlowStepTitle => _flow.Current.Title;
        public string FlowQuestion => _flow.Current.Question;
        public bool FlowCanGoBack => _flow.CanGoBack;
        public bool FlowIsLastStep => _flow.IsLastStep;
        public bool FlowStopped => _flow.Stopped;
        public bool FlowCompleted => _flow.Completed;
        public bool IsCustomPeriod => PeriodChoice == ControlPeriodChoice.Custom;
        public bool HasResult => Result is not null;
        /// <summary>The least height of the tabs with the checks (PageFill); 0 while they are hidden, so the page is only as tall as what it shows.</summary>
        public double ResultAreaMinHeight => HasResult ? 440 : 0;
        public string FlowNextText => _flow.IsLastStep ? "Pornește controlul" : "Înainte";

        partial void OnPeriodChoiceChanged(ControlPeriodChoice value) { _scopeFirstDay = null; OnPropertyChanged(nameof(IsCustomPeriod)); OnPropertyChanged(nameof(PlannedPeriod)); }
        partial void OnResultChanged(ControlResultScreen? value)
        {
            InvalidateSavedReport();   // the result screen (with the comparison) is printed
            RaiseComparison();
            OnPropertyChanged(nameof(HasResult)); OnPropertyChanged(nameof(ResultAreaMinHeight));
            FillNextSteps();
        }

        /// <summary>„Ce urmează?”: the step „Salvați raportul…” is not asked while the saved report matches what is on the screen (T13).</summary>
        private void FillNextSteps()
        {
            ResultNextSteps.Clear();
            if (Result is { } shown)
                foreach (var st in shown.NextSteps)
                    if (_lastReportPdf is null || st != ControlResultScreen.SaveStep) ResultNextSteps.Add(st);
        }

        private void RaiseFlow()
        {
            foreach (var n in new[] { nameof(FlowProgress), nameof(FlowStepIndex), nameof(FlowStepTitle), nameof(FlowQuestion), nameof(FlowCanGoBack), nameof(FlowIsLastStep), nameof(FlowStopped), nameof(FlowCompleted), nameof(FlowNextText) })
                OnPropertyChanged(n);
            FlowError = _flow.LastError;
        }

        private string? ValidatePeriod()
        {
            var days = ControlPeriods.Days(PeriodChoice, PreviousControls.FirstOrDefault(), CustomDays, DateTimeOffset.UtcNow, out var note);
            if (days <= 0) return note;
            PeriodDays = days; PeriodNote = (_scopeFirstDay is { } first ? ScopePeriodText(first) + "." : note)
                + EndedOrderNote(LogAnalyzer.UI.Services.LiveCase.ScopeConfirmedThisSession ? LogAnalyzer.UI.Services.LiveCase.CurrentScope : null, DateTimeOffset.UtcNow);
            return null;
        }

        private void LoadPreviousControls()
        {
            PreviousControls.Clear();
            try
            {
                var list = ControlArchive.List(LogAnalyzer.UI.Services.LiveCase.Root, out var problems, out var olderUsed);
                foreach (var p in list) PreviousControls.Add(p);
                LogAnalyzer.UI.Services.CollectAllState.Instance.HasEarlierControls = list.Count > 0;   // the empty-page offer is hidden by the same list
                var lastFinished = ControlPeriodStart.LastFinished(AuditLogPath(), DateTimeOffset.UtcNow);
                RefreshPeriodOptions(list.Count > 0 || lastFinished is not null);
                PreviousNote = PreviousNoteText(list.Count, lastFinished, list.Count > 0 ? list[0].CollectedUtc : null, problems.Count)
                    + (olderUsed.Count > 0 ? " " + string.Join(" ", olderUsed) : "");
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { PreviousNote = "Controalele anterioare nu au putut fi citite: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }

        /// <summary>
        /// What the control reads from the organisation's own data: the classified folders of the procedure profile (their audit rules are checked),
        /// the register of offline updates (compared with the installed updates) and the transfer register. Missing data gives empty lists, which the checks
        /// report as "not filled in", never as compliant. A file that is there but cannot be read is listed in <c>Unread</c>, never taken as empty.
        /// </summary>
        internal static (System.Collections.Generic.List<string> Folders, System.Collections.Generic.List<LogAnalyzer.Dfir.Registers.UpdateRow> Updates, LogAnalyzer.Dfir.Registers.TransferRegister? Transfers,
                         System.Collections.Generic.List<UnreadInput> Unread, ProcedureProfile? Profile) ControlInputs(ProfileProvider? provider = null, string? updatesPath = null, string? transfersPath = null)
        {
            var unread = new System.Collections.Generic.List<UnreadInput>();
            // one read of the profile for the whole control: every value taken from it below belongs to the same state of the file
            var snapshot = (provider ?? ProfileProvider.Shared).Snapshot();
            var p = snapshot.Profile;
            if (snapshot.Unreadable is { } why) unread.Add(new UnreadInput(UnreadControlInputs.Profile, why));
            var folders = p?.ClassifiedFolders.Select(x => x.Path.Trim()).Where(x => x.Length > 0).ToList() ?? [];
            var updates = ReadRegister<LogAnalyzer.Dfir.Registers.UpdateRegister>(updatesPath, UnreadControlInputs.Updates, unread)?.Rows ?? [];
            // the transfer register: the classified exits (A15) are compared with it; an unreadable register is "unread", never "nothing approved"
            var transfers = ReadRegister<LogAnalyzer.Dfir.Registers.TransferRegister>(transfersPath, UnreadControlInputs.Transfers, unread);
            return (folders, updates, transfers, unread, p);
        }

        private static T? ReadRegister<T>(string? path, string name, System.Collections.Generic.List<UnreadInput> unread) where T : class, LogAnalyzer.Dfir.Registers.IRegisterData, new()
        {
            try
            {
                var r = LogAnalyzer.Dfir.Registers.RegisterStore.Load<T>(path);
                if (r.Register is null && r.HasErrors) unread.Add(new UnreadInput(name, UnreadWhy(r.Issues.First(i => i.IsError).Message)));
                return r.Register;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { unread.Add(new UnreadInput(name, ReadFailure.Reason(ex))); return null; }
        }

        private static string UnreadWhy(string problem) => problem.TrimEnd('.', ' ');

        /// <summary>The media of the profile's approved transfer channels; null when there is no profile or it defines none (check P14).</summary>
        internal static List<string>? TransferMedia(ProcedureProfile? p) =>
            p?.TransferChannels is { Count: > 0 } ch ? ch.Select(c => $"{c.Name} {c.Medium}".Trim()).ToList() : null;

        /// <summary>
        /// The register of hardware / software interventions for check S08. A missing file is "not in use" (null, no problem), an unreadable or invalid one is reported as a problem
        /// (null + text); both make S08 NEDETERMINAT. Never treated as an empty register.
        /// </summary>
        internal static (System.Collections.Generic.List<LogAnalyzer.Dfir.Registers.InterventionRow>? Rows, string Problem) CurrentInterventions(string? path = null)
        {
            try
            {
                var r = LogAnalyzer.Dfir.Registers.RegisterStore.Load<LogAnalyzer.Dfir.Registers.InterventionRegister>(path);
                if (r.Register is null) return (null, string.Join("; ", r.Issues.Where(i => i.IsError).Select(i => i.Message)));
                return (r.Register.Rows, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return (null, LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')); }
        }

        /// <summary>
        /// The register of backup copies for check S09. A missing file is "not in use" (null, no problem), an unreadable or invalid one is reported as a problem
        /// (null + text); both make S09 NEDETERMINAT. Never treated as an empty register.
        /// </summary>
        internal static (System.Collections.Generic.List<LogAnalyzer.Dfir.Registers.BackupRow>? Rows, string Problem) CurrentBackups(string? path = null)
        {
            try
            {
                var r = LogAnalyzer.Dfir.Registers.RegisterStore.Load<LogAnalyzer.Dfir.Registers.BackupRegister>(path);
                if (r.Register is null) return (null, string.Join("; ", r.Issues.Where(i => i.IsError).Select(i => i.Message)));
                return (r.Register.Rows, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return (null, LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')); }
        }

        /// <summary>
        /// The users register for check U07. A missing file is "not in use" (null, no problem), an unreadable or invalid one is reported as a problem (null + text); both make U07
        /// NEDETERMINAT. Never treated as an empty register.
        /// </summary>
        internal static (LogAnalyzer.Dfir.Registers.UsersRegister? Register, string Problem) CurrentUsers(string? path = null)
        {
            try
            {
                var r = LogAnalyzer.Dfir.Registers.RegisterStore.Load<LogAnalyzer.Dfir.Registers.UsersRegister>(path);
                if (r.Register is null) return (null, string.Join("; ", r.Issues.Where(i => i.IsError).Select(i => i.Message)));
                return (r.Register, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return (null, LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')); }
        }

        private BackupRegisterViewModel? _backupRegister;
        /// <summary>"Registrul copiilor de siguranță" (planner #10 item 3), edited on the control page; compared by check S09.</summary>
        public BackupRegisterViewModel BackupRegister => _backupRegister ??= new BackupRegisterViewModel();

        private InterventionRegisterViewModel? _interventionRegister;
        /// <summary>"Registrul intervențiilor hardware și software" (planner #9 item 7), edited on the control page; compared by check S08.</summary>
        public InterventionRegisterViewModel InterventionRegister => _interventionRegister ??= new InterventionRegisterViewModel();

        private UpdateRegisterViewModel? _updateRegister;
        /// <summary>"Registrul actualizărilor offline" (control research P5), edited on the control page; created when the page first shows it.</summary>
        public UpdateRegisterViewModel UpdateRegister => _updateRegister ??= new UpdateRegisterViewModel();

        private void LoadProfileSections()
        {
            ProfileSections.Clear();
            var loaded = ProfileProvider.Shared.Snapshot();
            if (loaded.Unreadable is { } why)
            {
                // nothing is known about the sections: none is listed as "undefined"
                ProfileLine = UnreadControlInputs.Sentence(UnreadControlInputs.Profile, why);
                return;
            }
            foreach (var sct in ProfileSummary.Sections(loaded.Profile)) ProfileSections.Add(sct);
            ProfileLine = ProfileSummary.Line(ProfileSections.ToList());
        }

        [RelayCommand]
        private async Task FlowNext()
        {
            if (_flow.Completed) { if (StartNewControl()) RaiseFlow(); return; }
            bool wasLast = _flow.IsLastStep;
            // The case scope (why, period, systems, approver, act) is asked once, at the start; the report step does not ask again when it is complete.
            if (_flow.StepIndex == 0)
            {
                bool asked = !LogAnalyzer.UI.Services.LiveCase.ScopeConfirmedThisSession;
                if (LogAnalyzer.UI.Services.LiveCase.EnsureScopeAtStart() && (asked || _scopeFirstDay is not null || PeriodChoice == ControlPeriodChoice.SinceLastControl)) OfferScopePeriod(LogAnalyzer.UI.Services.LiveCase.CurrentScope, DateTimeOffset.UtcNow);
                ScopeAsked();
            }
            if (!_flow.Next()) { RaiseFlow(); return; }
            SetFlowHint();
            if (_flow.StepIndex == 3) { LoadProfileSections(); ProposeMarking(); ProposeInspectorFunction(LoadHeaderProfile(out var unread), unread); }   // read again before the run: a passing lock may be gone, the level of the station or the header of the unit may have been written since
            RaiseFlow();
            if (wasLast && _flow.Completed)
            {
                await Run();
                BuildResult();
                if (_report is null) ReopenAfterFailure();
                RaiseFlow();
            }
        }

        /// <summary>The period of the scope (the one of the order) is offered at step 3 instead of being asked again: from its first day, Romania's calendar. A period that
        /// ended before today cannot end where the order ends (the control reads until now) and is not carried over; neither is one that has not begun.</summary>
        internal void OfferScopePeriod(LogAnalyzer.Dfir.Model.CaseScope? scope, DateTimeOffset nowUtc)
        {
            // the days taken from the order before this one leave with it, also when the new one has none that can be used
            if (_scopeFirstDay is not null) { PeriodChoice = ControlPeriodChoice.SinceLastControl; PeriodNote = ""; }
            if (scope?.PeriodFromUtc is not { } from || scope.PeriodToUtc is not { } to) return;
            // the scope holds the days the person chose, as dates
            DateOnly first = DateOnly.FromDateTime(from.UtcDateTime), last = DateOnly.FromDateTime(to.UtcDateTime), today = LogAnalyzer.Dfir.Language.StationClock.Day(nowUtc);
            if (first > today || last < today) return;
            var days = Math.Max(1, today.DayNumber - first.DayNumber);
            if (days > ControlPeriods.MaxDays) return;
            CustomDays = days;
            PeriodChoice = ControlPeriodChoice.Custom;
            PeriodDays = days;
            _scopeFirstDay = first;   // after the two setters above, which forget it
            PeriodNote = ScopePeriodText(first) + ".";
            OnPropertyChanged(nameof(PlannedPeriod));
        }

        /// <summary>The first day of the scope's period, while the choice offered from it stands; null once the person chooses another period.</summary>
        private DateOnly? _scopeFirstDay;

        private static string ScopePeriodText(DateOnly first) =>
            $"Perioada din scopul cazului: de la {first.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)}, ora 00:00 (ora României), până în momentul controlului";

        /// <summary>Where the control starts to read: the first moment of the scope's first day, or so many days back from now.</summary>
        internal DateTimeOffset PeriodStart(DateTimeOffset nowUtc)
        {
            if (_scopeFirstDay is not { } first || PeriodDays != CustomDays) return nowUtc.AddDays(-PeriodDays);
            var midnight = first.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(midnight, LogAnalyzer.Dfir.Language.StationClock.Romania.GetUtcOffset(midnight)).ToUniversalTime();
        }

        [RelayCommand] private void FlowBack() { _flow.Back(); SetFlowHint(); RaiseFlow(); }
        [RelayCommand]
        private void FlowStop()
        {
            // a running collection cannot be interrupted, and a finished control has nothing to stop: neither is said as "stopped"
            if (IsBusy) { Status = "Colectarea în curs nu poate fi oprită; așteptați să se termine."; return; }
            if (_flow.Completed) { Status = "Controlul s-a încheiat; nu este nimic de oprit."; return; }
            _flow.Stop(); RaiseFlow();
            Status = $"Controlul a fost oprit. Ce ați ales rămâne; apăsați „{FlowNextText}” ca să continuați.";
        }

        /// <summary>A run that failed is not "Gata": the flow goes back to its last step, where „Pornește controlul” starts it again.</summary>
        private void ReopenAfterFailure()
        {
            if (!_flow.Completed) return;
            _flow.Restart();
            while (!_flow.IsLastStep && _flow.Next()) { }
            RaiseFlow();
        }
        [RelayCommand] private void FlowRestart() { if (!StartNewControl()) return; SetFlowHint(); RaiseFlow(); }

        /// <summary>"Compară cu controlul anterior": a difference against the selected (or the most recent) saved control.</summary>
        [RelayCommand]
        private void CompareWithPrevious() => AnswerBeside(officer: false, CompareNow);

        private void CompareNow()
        {
            if (_report is null) { Status = "Rulați întâi controlul."; return; }
            if (ToCompareWith is not { } prev) { Status = "Nu există un control anterior cu care să compar."; return; }
            Comparison = ControlComparison.Compare(prev, _report.Checks);
            ComparisonChanges.Clear();
            foreach (var ch in Comparison.Worse.Concat(Comparison.Better).Concat(Comparison.New).Concat(Comparison.Removed).Concat(Comparison.ApplicabilityChanged)) ComparisonChanges.Add(ch);
            BuildResult();
            Status = Comparison.Summary;
            // T7-19: the worsened check is named, its sheet is selected and the list of the differences is opened
            if (Comparison.Worse.Count > 0)
            {
                var worst = Comparison.Worse[0];
                Status += $" Înrăutățită: {worst.Id} {worst.Title}.";
                SelectedCheck = System.Linq.Enumerable.FirstOrDefault(Checks, c => c.Id == worst.Id) ?? SelectedCheck;
            }
            ComparisonOpen = true;
            ComparisonShownRequest++;
        }

        /// <summary>The earlier control „Compară cu controlul anterior” uses: the chosen one or the last before this run, never this run against itself.</summary>
        private PreviousControl? ToCompareWith => SelectedPrevious is { } chosen && chosen.CollectedUtc != _report?.Facts.CollectedUtc ? chosen : _previousAtRun;

        public bool HasComparisonChanges => ComparisonChanges.Count > 0;
        /// <summary>Why there is no list of differences (T10-27: an empty table with no sentence); empty while there is one.</summary>
        public string ComparisonEmptyText => HasComparisonChanges ? ""
            : Comparison is { } c ? $"Nicio diferență față de controlul din {ReportClock.Day(c.PreviousUtc)}: verificările automate au aceleași rezultate."
            : ToCompareWith is null ? "Nu există un control anterior salvat cu care să se compare."
            : "Controlul nu este încă comparat: apăsați „Compară cu controlul anterior”.";
        private void RaiseComparison() { OnPropertyChanged(nameof(HasComparisonChanges)); OnPropertyChanged(nameof(ComparisonEmptyText)); }

        [ObservableProperty] private bool _comparisonOpen;
        [ObservableProperty] private int _comparisonShownRequest;

        private void BuildResult()
        {
            if (_report is null) return;
            // what was unread at the run stays said, even if the file can be read by now
            if (UnreadControlInputs.Reason(_report.Facts, UnreadControlInputs.Profile) is not null) ProfileSections.Clear();
            else if (ProfileSections.Count == 0) LoadProfileSections();
            if (Comparison is null && _previousAtRun is { } previous && PeriodChoice == ControlPeriodChoice.SinceLastControl)
            {
                Comparison = ControlComparison.Compare(previous, _report.Checks);
                ComparisonChanges.Clear();
                foreach (var ch in Comparison.Worse.Concat(Comparison.Better).Concat(Comparison.New).Concat(Comparison.Removed).Concat(Comparison.ApplicabilityChanged)) ComparisonChanges.Add(ch);
            }
            var screen = ControlResultScreen.Build(_report, ProfileSections.ToList(), Comparison, ManualItems.Select(x => x.ToResult()).ToList());
            var unreadLines = UnreadControlInputs.Sentences(_report.Facts).Select(x => x + " Reparați sau eliberați fișierul și repetați controlul.").ToList();
            screen = NamedOnce(screen, _report);
            Result = unreadLines.Count == 0 ? screen : screen with { NextSteps = [.. unreadLines, .. screen.NextSteps] };
        }

        /// <summary>T9-36: the sources that could not be read are named once, in the list under the checks; the summary gives their number.
        /// Only when that list really names every one of them.</summary>
        internal static ControlResultScreen NamedOnce(ControlResultScreen screen, ControlReport report)
        {
            var unread = report.Facts.Coverage.Where(c => !c.Readable).Select(c => c.Channel).ToList();
            if (unread.Count < 2 || !unread.All(u => report.Facts.Gaps.Any(g => g.Artifact.Contains(u, StringComparison.OrdinalIgnoreCase)))) return screen;
            var names = string.Join(", ", unread);
            var count = $"{RoText.Count(unread.Count, "sursă", "surse")} (numite în lista de sub verificări)";
            return screen with
            {
                CoverageLine = screen.CoverageLine.Replace("necitite: " + names, "necitite: " + count, StringComparison.Ordinal),
                Trust = screen.Trust.Replace("surse necitite: " + names, "surse necitite: " + count, StringComparison.Ordinal),
            };
        }

        /// <summary>Why the clock is confirmed as corrected (written to the chained audit with the confirmation).</summary>
        [ObservableProperty] private string _clockAckReason = "";

        [RelayCommand]
        private void ConfirmClockCorrected()
        {
            Status = LogAnalyzer.UI.Services.AuthApp.ConfirmClockCorrected(ClockAckReason);
            if (LogAnalyzer.Dfir.Case.ClockMemory.StartupWarning.Length == 0) ClockAckReason = "";
        }

        [RelayCommand]
        private async Task Run()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ControlStation, out var licenseRefusal)) { Status = licenseRefusal; return; }   // planner #9 item 6: the right is checked here too, not only at navigation
            if (PeriodDays is < 1 or > 3650) { Status = "Perioada trebuie să fie între 1 și 3650 de zile."; return; }
            if (IsBusy) return;
            // from here on the previous control is gone, also when this run fails or stops: no button may act on it
            DiscardControl();
            IsBusy = true;
            Status = "Se colectează datele stației (conturi, politici, jurnale, USB, rețele)…";
            try
            {
                RunStarting?.Invoke();
                LoadPreviousControls();
                _previousAtRun = PreviousControls.FirstOrDefault();
                var start = PeriodStart(DateTimeOffset.UtcNow);
                var posture = Posture;
                var (folders, updates, transfers, unread, profile) = ControlInputs();
                // one id per control run: the start, the hashing window and the end carry it, so a hashing window is accepted only inside its own control
                var runId = Guid.NewGuid().ToString("N");
                var previousAnchor = PreviousAnchorCode;
                var previousFromStation = PreviousCodeIsStationHint();
                bool auditedStart = LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ControlStarted,
                    LogAnalyzer.Dfir.Auth.OperationAudit.ControlStartedDetail(LogAnalyzer.Core.Services.Edition.ModuleCatalog.ModuleName(posture), posture.ToString(),
                        new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator), PeriodDays, folders.Count, runId, LogAnalyzer.Dfir.Windows.Audit.ClassifiedFactCollector.AppSha256()));
                // the programs the application starts during this control carry its id ("collector.exec"): only those are recognised later as its own
                LogAnalyzer.Dfir.Auth.CollectorExec.CurrentRunId = runId;
                _report = await Task.Run(() =>
                {
                    // N13: only the Network edition registers the active probe (LogAnalyzer.Connectors); the other editions have none.
                    var dcProbe = global::LogAnalyzer.UI.AppComposition.ServiceProvider?.GetService(typeof(IDomainControllerProbe)) as IDomainControllerProbe;
                    string? auditPath = null;
                    try { auditPath = LogAnalyzer.UI.Services.AuthApp.Service.AuditPath; } catch (InvalidOperationException) { }
                    // D05 reads the device monitor's records from the sealed audit (registration numbers, alerts, the monitor's running windows); only a chain that verifies
                    // counts, and the records are read from the very bytes the chain was verified on (the file is read once)
                    bool deviceChainValid = false;
                    byte[]? deviceAuditBytes = null;
                    if (auditPath is not null)
                    {
                        try { deviceChainValid = LogAnalyzer.UI.Services.AuthApp.Service.VerifyAuditSnapshot(out var bytes).Status == LogAnalyzer.Dfir.Case.ChainStatus.Valid; deviceAuditBytes = bytes; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { deviceChainValid = false; }
                    }
                    var interventions = CurrentInterventions();
                    var backups = CurrentBackups();
                    var facts = StationFactCollector.Collect(start, posture, classifiedFolders: folders, offlineUpdates: updates, dcProbe: dcProbe, transfers: transfers,
                                                             auditPath: auditPath, auditChainValid: deviceChainValid, auditBytes: deviceAuditBytes,
                                                             // an unread profile gives no approved list (S07 NEDETERMINAT), no level and no channels
                                                             approvedSoftware: unread.Any(u => u.Name == UnreadControlInputs.Profile) ? null : profile?.ApprovedSoftware ?? [], interventions: interventions.Rows, interventionsProblem: interventions.Problem,
                                                             backups: backups.Rows, backupsProblem: backups.Problem);
                    (facts.BackupMaxAgeDays, facts.BackupRestoreTestMaxAgeDays) = (profile?.BackupMaxAgeDays ?? 0, profile?.BackupRestoreTestMaxAgeDays ?? 0);
                    (facts.UsersRegister, facts.UsersRegisterProblem) = CurrentUsers();
                    facts.TrainingMaxAgeDays = profile?.TrainingMaxAgeDays ?? 0;
                    // the station's level comes only from the procedure profile; without it the level-dependent checks (A18, N14) stay NEDETERMINAT
                    facts.StationLevel = profile?.StationLevel ?? "";
                    facts.ApprovedTransferMedia = TransferMedia(profile);
                    if (interventions.Problem.Length > 0) unread.Add(new UnreadInput(UnreadControlInputs.Interventions, UnreadWhy(interventions.Problem)));
                    if (backups.Problem.Length > 0) unread.Add(new UnreadInput(UnreadControlInputs.Backups, UnreadWhy(backups.Problem)));
                    if (facts.UsersRegisterProblem.Length > 0) unread.Add(new UnreadInput(UnreadControlInputs.Users, UnreadWhy(facts.UsersRegisterProblem)));
                    UnreadControlInputs.Record(facts, unread);
                    // Time memory (S05): the latest time the application recorded, read BEFORE this report adds its own "clock.seen" entry.
                    // D04 and the transfer register: the officer-signed media register in force (re-verified; compared with the last install in the sealed audit)
                    // owner decision 2026-10-16: with the register switched off (MediaRegisterFeature) it is not read; D04 is "Nu se aplică" and the transfer
                    // register does not require it (as for a case without a signed register)
                    StationFactCollector.Try(facts, "Registrul semnat al mediilor de stocare", () => facts.SignedMedia = LogAnalyzer.Dfir.Registers.MediaRegisterFeature.Enabled
                        ? LogAnalyzer.UI.Services.MediaRegisterFlows.Active(LogAnalyzer.Dfir.Registers.SignedMediaRegisterStore.Shared, auditPath)
                        : null);
                    StationFactCollector.Try(facts, "Setarea de potrivire a mediilor", () =>
                    {
                        (facts.MediaCapacityTolerance, var toleranceWarning) = LogAnalyzer.Dfir.Registers.MediaMatchSettings.Load();   // B7: station setting, default 0.02, 0..0.10
                        facts.MediaCapacityToleranceWarning = toleranceWarning ?? "";
                    });
                    if (auditPath is not null) StationFactCollector.Try(facts, "Jurnalul de audit al aplicației (ancoră, ceas, activitatea proprie)", () =>
                    {
                        // A11: the previous anchor code, checked before this control appends anything (an append never changes earlier entries anyway).
                        PrepareAnchorFacts(facts, auditPath, previousAnchor, previousFromStation);
                        try
                        {
                            var cb = LogAnalyzer.Dfir.Case.ClockMemory.ReadBaseline(auditPath);
                            facts.LatestAppRecordUtc = cb.Baseline; facts.ClockSuspectNote = cb.SuspectNote; facts.ClockAckText = cb.AckText;
                            // the application's own reads of the classified files at earlier controls (hashing): listed apart, never as someone's access
                            // accepted only from a chain that verifies and only inside their own control; the refused ones are reported by A15
                            bool chainValid;
                            try { chainValid = LogAnalyzer.UI.Services.AuthApp.Service.VerifyAudit().Status == LogAnalyzer.Dfir.Case.ChainStatus.Valid; }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { chainValid = false; }
                            var windows = LogAnalyzer.Dfir.Auth.OperationAudit.ReadControlHashing(auditPath, chainValid);
                            facts.SelfWindows.AddRange(windows.Valid);
                            facts.InvalidSelfWindows.AddRange(windows.Regressions);
                            facts.InvalidSelfWindows.AddRange(windows.Invalid);
                            // the programs the application started at earlier controls: their events are its own only on an exact match (A17)
                            facts.CollectorExecs = LogAnalyzer.Dfir.Auth.OperationAudit.ReadCollectorExecs(auditPath, chainValid);
                            // a window is the application's only if it names this executable and the file there has this executable's fingerprint
                            facts.AppImagePath = Environment.ProcessPath ?? "";
                            facts.AppImageSha256 = Sha256OrEmpty(facts.AppImagePath);
                            foreach (var img in windows.Valid.Select(w => w.ImagePath).Append(facts.AppImagePath).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                                facts.ImageSha256[img] = Sha256OrEmpty(img);
                        }
                        // what could not be read is a gap under this source's name: the checks that need it are not green
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { facts.Gaps.Add(OwnAuditGap(ex)); }
                        try { LogAnalyzer.Dfir.Case.ClockMemory.RecordSeen(auditPath, facts.CollectedUtc, "raport de control stație"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                        // The warning (and with it the confidence of timed findings) follows the chain at every report, not only the start.
                        try { LogAnalyzer.Dfir.Case.ClockMemory.Reevaluate(auditPath, facts.CollectedUtc, StationFactCollector.ReadInstallDate()); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    });
                    var report = ControlEvaluator.Evaluate(facts);
                    UnreadControlInputs.Apply(report);
                    return report;
                });
                // the hashing window of this control goes to the sealed audit: the next controls recognise its records in the folders' audit
                bool auditedHashing = _report.Facts.SelfWindow is not { } own
                    || LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ControlHashing, LogAnalyzer.Dfir.Auth.OperationAudit.ControlHashingDetail(own with { RunId = runId }));
                bool auditedFinish = LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ControlFinished,
                    LogAnalyzer.Dfir.Auth.OperationAudit.ControlFinishedDetail(_report.Facts.Host, _report.Facts.IsAdministrator, _report.Checks.Count,
                        _report.Count(ControlStatus.Neconform), _report.Count(ControlStatus.DeVerificat), _report.Count(ControlStatus.Nedeterminat), runId));
                _controlFinishAudited = auditedFinish;
                string? anchorProblem;
                // the control is already judged: a failure of the anchor must not throw its results away
                try { anchorProblem = AfterControlAnchor(); }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { anchorProblem = "codul de ancorare nu a fost emis: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
                FillChecks();
                Users.Clear();
                foreach (var u in _report.Users) Users.Add(u);
                Actions.Clear();
                foreach (var a in _report.Actions.OrderByDescending(a => a.TimeUtc)) Actions.Add(a);
                UsersEmptyText = Users.Count > 0 ? "" : EmptyListText(_report.Facts.Coverage.Where(x => x.Channel == "Security"), "Niciun utilizator de afișat");
                ActionsEmptyText = Actions.Count > 0 ? "" : EmptyListText(_report.Facts.Coverage, "Nicio acțiune de afișat");
                FillClassified();
                RebuildCorrectiveActions();
                Summary = SummaryText();
                GapsText = _report.Facts.Gaps.Count == 0 ? "" :
                    "Surse lipsă sau incomplete: " + string.Join("; ", _report.Facts.Gaps.Select(g => $"{g.Artifact} ({g.Reason})"));
                Status = _report.Facts.IsAdministrator
                    ? $"Control finalizat: {AutomaticChecks(_report)}, {RoText.CountFem(_report.Actions.Count, "acțiune", "acțiuni")} în cronologie.{DoubleClickHint}"
                    : "Control finalizat FĂRĂ drepturi de administrator: jurnalul Security și o parte din setări nu au putut fi citite (verificările respective sunt NEDETERMINATE). Reporniți aplicația ca administrator.";
                if (!auditedStart || !auditedFinish || !auditedHashing) Status += " ATENȚIE: controlul nu a putut fi trecut în jurnalul de audit (vezi avertismentul de sus).";
                if (_answersDropped) { Status += AnswersDroppedNote; _answersDropped = false; }
                if (_answersKept) { Status += AnswersKeptNote; _answersKept = false; }
                if (anchorProblem is not null) Status += " ATENȚIE: " + anchorProblem;
                FinishedLine = Status;
                // 2026-10-22 PC walkthrough: the empty-data banner and the status bar must follow a finished control
                LogAnalyzer.UI.Services.CollectAllState.Instance.RecordControl("Control stație finalizat, " + Summary + ".");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                DiscardControl();
                var audited = LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ControlFailed, $"error={ex.GetType().Name}; message={LogAnalyzer.Dfir.Language.ErrorText.Of(ex).Replace("; ", ", ")}");
                Status = FailedRunMessage(ex, audited);
            }
            catch (Exception ex)
            {
                // an unexpected error must not take the application down: it is written to the trace and to the sealed audit and shown to the operator
                System.Diagnostics.Trace.TraceError($"Controlul stației a eșuat: {ex}");
                DiscardControl();
                var audited = LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ControlFailed, $"error={ex.GetType().Name}; message={LogAnalyzer.Dfir.Language.ErrorText.Of(ex).Replace("; ", ", ")}");
                Status = FailedRunMessage(ex, audited);
            }
            finally { IsBusy = false; LogAnalyzer.Dfir.Auth.CollectorExec.CurrentRunId = ""; }
        }

        internal static LogAnalyzer.Dfir.Model.EvidenceGap OwnAuditGap(Exception ex) =>
            new("Jurnalul de audit al aplicației (ancoră, ceas, activitatea proprie)", LogAnalyzer.Dfir.Model.EvidenceStatus.Failed, LogAnalyzer.Dfir.Language.ErrorText.Of(ex),
                "Verificările care depind de această sursă sunt NEDETERMINATE", "Rulare ca administrator", "Posibil");

        /// <summary>Which signature counts for the official report (T7-21). Without a key file nothing is missing from the official report, so it is not said as a lack;
        /// a key that is there and did not sign, or an old signature left beside the file, stays said as before.</summary>
        internal static string SignatureSentence(string signLine, LogAnalyzer.Dfir.Reporting.ReportSigningSettings settings, string pdf)
        {
            const string Official = "Pentru procesul-verbal contează semnătura ofițerului de securitate, făcută cu cardul. Semnătura cu fișierul-cheie arată doar că o ciornă nu a fost modificată";
            bool noKey = settings.Problem is null && settings.PrivateKeyPath.Length == 0 && !File.Exists(LogAnalyzer.Dfir.Reporting.ReportSignature.SigPath(pdf));
            return noKey ? Official + "; nu este aleasă o cheie, iar raportul oficial nu are nevoie de ea." : signLine + Environment.NewLine + Official + ".";
        }

        [ObservableProperty] private string _usersEmptyText = "";
        [ObservableProperty] private string _actionsEmptyText = "";

        /// <summary>Why a list of the result is empty (T7-22): a log that could not be read is never said as „nothing happened”.</summary>
        internal static string EmptyListText(System.Collections.Generic.IEnumerable<ChannelCoverage> logs, string nothing)
        {
            var all = logs.ToList();
            if (all.Count == 0) return nothing + ": nu se știe dacă jurnalele Windows au putut fi citite. Vedeți „Surse lipsă sau incomplete”, sub file.";
            var unread = all.Where(x => !x.Readable).Select(x => x.Channel).ToList();
            return unread.Count == 0 ? nothing + ": în jurnalele citite nu s-a găsit nimic pentru perioada controlului."
                : $"{nothing}. Aceste jurnale nu au putut fi citite: {string.Join(", ", unread)}. Lista goală nu înseamnă că nu s-a întâmplat nimic.";
        }

        /// <summary>What a failed run says: Romanian, and only the button that is on the screen then.</summary>
        internal static string FailedRunMessage(Exception ex, bool audited) =>
            $"Controlul nu s-a încheiat: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')}. Apăsați „Pornește controlul” ca să îl repetați." +
            (audited ? " Eroarea a fost trecută în jurnalul de audit." : " ATENȚIE: eroarea NU a putut fi trecută în jurnalul de audit (vezi avertismentul de sus).");

        /// <summary>„Informații clasificate”: one row per classified file, unjustified exits first (owner request 2026-10-15: one tab, sorted by severity).</summary>
        public ObservableCollection<LogAnalyzer.Dfir.Analysis.ClassifiedFileReport> ClassifiedFiles { get; } = new();
        [ObservableProperty] private LogAnalyzer.Dfir.Analysis.ClassifiedFileReport? _selectedClassifiedFile;
        [ObservableProperty] private string _classifiedSummary = "";
        /// <summary>The exits and accesses of the selected file, as plain lines (the detail under the table).</summary>
        public ObservableCollection<string> SelectedClassifiedLines { get; } = new();

        partial void OnSelectedClassifiedFileChanged(LogAnalyzer.Dfir.Analysis.ClassifiedFileReport? value)
        {
            SelectedClassifiedLines.Clear();
            if (value is null) return;
            foreach (var x in value.Exits.OrderBy(x => x.Verdict))
            {
                SelectedClassifiedLines.Add($"Ieșire {x.VerdictText}: {x.ChannelText} → {x.Target}. {x.Detail}");
                foreach (var step in x.Chain) SelectedClassifiedLines.Add("    – " + step);
            }
            foreach (var a in value.Accesses.OrderByDescending(a => a.TimeUtc).Take(200))
                SelectedClassifiedLines.Add($"Acces {(a.TimeUtc is { } t ? ReportClock.Seconds(t) : "ora necunoscută")} · {a.Who} · {a.Process} · {a.Access}{(a.Weak ? " (dovadă mai slabă)" : "")}");
        }

        /// <summary>Fills the „Informații clasificate” tab from a control report (internal for the tests).</summary>
        internal void FillClassified(ControlReport? report = null)
        {
            report ??= _report;
            ClassifiedFiles.Clear();
            var c = report?.Classified;
            if (c is null)
            {
                ClassifiedSummary = report is not null && UnreadControlInputs.Reason(report.Facts, UnreadControlInputs.Profile) is { } why
                    ? UnreadControlInputs.Sentence(UnreadControlInputs.Profile, why) + " Nu se știe ce foldere sunt clasificate, deci accesele și ieșirile nu au fost urmărite."
                    : report?.Facts is { FolderAudits: not { Count: 0 } } facts ? ControlEvaluator.WhyNotFollowed(facts) + "."
                    : "Profilul de proceduri nu definește foldere clasificate: completați tabelul «Foldere clasificate» ca să vedeți cine a accesat documentele și dacă au ieșit de pe stație.";
                SelectedClassifiedFile = null;
                return;
            }
            foreach (var f in c.Ordered) ClassifiedFiles.Add(f);
            ClassifiedSummary = $"Ieșiri nejustificate: {c.Unjustified} · de verificat: {c.ToVerify} · aprobate: {c.Approved} · fișiere șterse: {c.Deleted} · " +
                                $"schimbări de reguli de audit sau permisiuni: {c.SecurityChanges.Count}." + (c.Notes.Count > 0 ? " " + string.Join(" ", c.Notes) : "");
            SelectedClassifiedFile = ClassifiedFiles.FirstOrDefault();
        }

        private static string Sha256OrEmpty(string path)
        {
            try { return File.Exists(path) ? LogAnalyzer.Dfir.IO.Hashing.Sha256File(path) : ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
        }

        private void FillChecks()
        {
            Checks.Clear();
            if (_report is null) return;
            var order = new[] { ControlStatus.Neconform, ControlStatus.DeVerificat, ControlStatus.Nedeterminat, ControlStatus.Conform, ControlStatus.NuSeAplica };
            foreach (var c in _report.Checks.OrderBy(c => Array.IndexOf(order, c.Status)).ThenBy(c => c.Id))
                if (StatusFilter == "Toate" || ControlReportPdf.StatusText(c.Status) == StatusFilter)
                    Checks.Add(c);
            SelectedCheck = Checks.FirstOrDefault();   // the explanation panel is never empty after a control
        }

        /// <summary>
        /// „Raportul controlului (PDF)”: writes the report into the case and opens it. Usability 2026-10-16: no "save a copy" dialog any more on this
        /// path (the original always stays in the case); a copy elsewhere is the separate „Salvează o copie…”.
        /// </summary>
        [RelayCommand]
        private void SaveReport() => AnswerBeside(officer: false, SaveReportNow);

        private void SaveReportNow()
        {
            var pdf = GenerateReport();
            if (pdf is not null) OpenFile(pdf);
        }

        /// <summary>„Salvează o copie…”: a copy of the report (and of its signature file) outside the case, audited; the dialog starts in the folder used last time.</summary>
        [RelayCommand]
        private void SaveReportCopy()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            var pdf = SavedReport();
            if (pdf is null) return;
            if (PickReportCopy(pdf) is not { } copy) return;
            if (string.Equals(copy, pdf, StringComparison.OrdinalIgnoreCase)) { Status = "Copia nu a fost salvată: locul ales este chiar raportul din caz. Alegeți alt folder sau alt nume."; return; }
            if (!TryCase("Copia nu a fost salvată: cazul stației nu poate fi folosit. ", out var ws)) return;
            if (ws is null) { Status = LogAnalyzer.UI.Services.LiveCase.ScopeRequiredMessage; return; }
            try
            {
                // the copy leaves the case unmasked: audited first, refused when the audit cannot be written (the original stays in the case)
                var refused = LogAnalyzer.UI.Services.ExportAudit.Run(Path.GetFileName(ws.Root.TrimEnd('\\', '/')), "pdf-control", _report?.Checks.Count ?? 0, copy, () => CopyWithSignature(pdf, copy));
                if (refused is not null) { Status = "Copia nu a fost salvată: " + refused; return; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = $"Copia nu a fost salvată: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)} Raportul din caz a rămas neschimbat."; return; }
            Status = $"Copia raportului a fost salvată: {copy}.";
            OpenFile(copy, chosenInDialog: true);   // UNC allowed: just chosen in the dialog
        }

        /// <summary>The report of this control as it is on the screen: the saved one while nothing printed changed and the file is still there, otherwise a new one.</summary>
        private string? SavedReport() => _lastReportPdf is { } p && File.Exists(p) ? p : GenerateReport();

        /// <summary>Where a copy of the report goes: the save dialog, started in the folder used last time (null = given up). Replaceable by tests.</summary>
        internal Func<string, string?> PickReportCopy { get; set; } = pdf =>
        {
            var dlg = new SaveFileDialog { FileName = Path.GetFileName(pdf), Filter = "PDF (*.pdf)|*.pdf", Title = "Salvați o copie a raportului (originalul rămâne în caz)" };
            if (LogAnalyzer.Dfir.Language.FolderMemory.Shared.Get(LogAnalyzer.Dfir.Language.FolderMemory.ReportCopy) is { } last) dlg.InitialDirectory = last;
            if (dlg.ShowDialog() != true) return null;
            LogAnalyzer.Dfir.Language.FolderMemory.Shared.Remember(LogAnalyzer.Dfir.Language.FolderMemory.ReportCopy, dlg.FileName);
            return dlg.FileName;
        };

        private static void CopyWithSignature(string pdf, string destination)
        {
            File.Copy(pdf, destination, overwrite: true);
            var sig = LogAnalyzer.Dfir.Reporting.ReportSignature.SigPath(pdf);
            if (File.Exists(sig)) File.Copy(sig, LogAnalyzer.Dfir.Reporting.ReportSignature.SigPath(destination), overwrite: true);
        }

        /// <summary>Opens a document through <see cref="LogAnalyzer.UI.Services.ShellOpen"/>; a failure is said in Status, never thrown.</summary>
        private void OpenFile(string path, bool chosenInDialog = false)
        {
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(path, allowUnc: chosenInDialog) is { } notOpened) Status = $"Fișierul a fost salvat ({path}). {notOpened}";
        }

        /// <summary>
        /// Writes the report into the case, records its SHA-256 in the sealed audit ("report.generated": a signed report is accepted only if its original part is
        /// one of these), and remembers it as the report "Semnează ca ofițer de securitate" signs. Returns the PDF path, or null with the reason in Status.
        /// </summary>
        /// <remarks>Usability 2026-10-16: it never opens a dialog; a copy elsewhere is <see cref="SaveReportCopy"/>.</remarks>
        /// <summary>The control and its anchor are "saved" only when the anchor code was issued and the end of the control reached the sealed audit.</summary>
        internal static string ReportScopeMessage(bool anchorIssued, bool finishAudited) => LogAnalyzer.UI.Services.LiveCase.ReportScopeMessage(anchorIssued && finishAudited);

        private bool _controlFinishAudited;

        /// <summary>Writes the report into the case; replaceable by tests (the PDF library does not load everywhere).</summary>
        internal Func<ControlReport, LogAnalyzer.Dfir.Case.CaseWorkspace, string, string, ControlReportHeader?, ControlResultScreen?, IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>?,
                      IReadOnlyList<CorrectiveAction>?, ControlComparison?, (string Json, string Pdf)> SaveReportFiles { get; set; } = ControlReportPdf.SaveToCase;

        /// <summary>The case the report is saved in; replaceable by tests.</summary>
        internal Func<LogAnalyzer.Dfir.Case.CaseWorkspace?> ReportCase { get; set; } = LogAnalyzer.UI.Services.LiveCase.GetConfirmed;

        private string? GenerateReport()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return null; }   // "Raport pentru proces-verbal": report.pv
            if (_report is null) { Status = "Rulați întâi controlul."; return null; }
            // refused on its own when the list lost the measure of a NECONFORM check, whatever emptied it
            if (MissingMeasureRefusal(_report, CorrectiveActionItems) is { } lost) { Status = lost; return null; }
            if (!TryCase("Raportul NU a fost salvat: cazul stației nu poate fi folosit. ", out var ws)) return null;
            ScopeAsked();   // the window may have come only now: its marking is proposed before the report is made
            if (ws is null) { Status = ReportScopeMessage(_report.Anchor is not null, _controlFinishAudited); return null; }
            var gate = CorrectiveActionsGate(CorrectiveActionItems);
            RefreshCorrectiveActionsMissing();
            if (gate is not null) { Status = gate; return null; }
            var headerProfile = LoadHeaderProfile(out var headerProblem);
            if (headerProblem is not null) { Status = $"Raportul nu s-a generat: antetul unității există, dar nu poate fi citit ({headerProblem}). Reparați-l sau salvați-l din nou pe pagina cu procedurile, apoi repetați."; return null; }
            ProposeInspectorFunction(headerProfile, headerProblem);
            if (Result is null) BuildResult();
            // section 3e is always against the same previous control the measures (3d) were carried from, whatever period was chosen
            var comparison = ReportComparison(_report, _previousAtRun);
            string json, pdf, sha;
            try
            {
                (json, pdf) = SaveReportFiles(_report, ws, Inspector, Notes, BuildHeader(_report, headerProfile), Result, ManualItems.Select(m => m.ToResult()).ToList(), CorrectiveActionItems.ToList(), comparison);
                using var fs = File.OpenRead(pdf);
                sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
            }
            catch (ControlReportNotRegisteredException ex)
            {
                Status = $"Raportul a fost salvat ({ex.Pdf}), dar NU a fost înregistrat în caz: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex.InnerException!).TrimEnd('.')}. " +
                         "Nu îl folosiți; închideți programul care ține fișierele cazului și apăsați din nou „Raportul controlului (PDF)”.";
                LoadPreviousControls();
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Status = "Raportul NU a fost salvat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return null; }
            LogAnalyzer.UI.Services.AuthApp.Record(LogAnalyzer.Dfir.Auth.OperationAudit.ReportGenerated, LogAnalyzer.Dfir.Auth.OperationAudit.ReportGeneratedDetail(Path.GetFileName(pdf), sha));
            _lastReportPdf = pdf;
            _typedUnsaved = false;   // every answer, note and number on the screen is in this report
            // F3: the report in the case is signed when the operator configured a signing key; a copy carries a copy of the same signature.
            var signLine = LogAnalyzer.Dfir.Reporting.ReportSigningSettings.Load().SignIfConfigured(pdf);
            ws.Audit("report.signature", $"{Path.GetFileName(pdf)}: {signLine}");
            // confirmation page in words (UX research R19): where it is, its fingerprint as the reference for the official report, what comes next
            // the file names say the version; every earlier one stays as it was, registered and verifiable
            var version = System.Text.RegularExpressions.Regex.Match(Path.GetFileNameWithoutExtension(pdf), @"_\d{8}_(\d+)$") is { Success: true } m ? m.Groups[1].Value : "";
            SavedReportInfo = (version.Length == 0 ? "Raportul a fost salvat." : $"Raportul a fost salvat din nou (versiunea {version}). Acesta este ultimul; fișierele anterioare rămân neschimbate în caz.") + Environment.NewLine +
                              $"Unde: {pdf}{Environment.NewLine}" +
                              $"Datele controlului: {json}{Environment.NewLine}" +
                              $"Amprenta fișierului (SHA-256): {sha}{Environment.NewLine}" +
                              $"{SignatureSentence(signLine, LogAnalyzer.Dfir.Reporting.ReportSigningSettings.Load(), pdf)}{Environment.NewLine}" +
                              "Ce urmează: ofițerul de securitate semnează raportul cu certificatul calificat de pe card („Semnează ca ofițer de securitate”); tipăriți raportul, treceți amprenta și codul de ancorare în procesul-verbal. Dacă cineva modifică fișierul, amprenta nu se mai potrivește. " +
                              "Originalul rămâne în cazul stației; orice copie se verifică prin aceeași amprentă.";
            // a new file: no signature of an earlier version is shown beside it
            OfficerStatus = UnsignedOfficerStatus;
            OfficerInfo = "";
            Status = $"Raportul a fost salvat în caz: {pdf}";
            LoadPreviousControls();
            return pdf;
        }

        [RelayCommand]
        private void OpenSavedReport()
        {
            if (_lastReportPdf is { } pdf) { OpenFile(pdf); return; }
            Status = "Raportul afișat nu mai corespunde cu ce este pe ecran: apăsați „Raportul controlului (PDF)” ca să îl salvați din nou.";
        }

        [RelayCommand]
        private void OpenCaseFolder()
        {
            var dir = Path.Combine(LogAnalyzer.UI.Services.LiveCase.Root, "Control");   // only looking: no case is made for it and no scope is asked
            if (!Directory.Exists(dir)) { Status = "Nu există încă niciun raport salvat pe această stație: folderul se face la primul raport."; return; }
            if (LogAnalyzer.UI.Services.ShellOpen.OpenFolder(dir) is { } notOpened) Status = notOpened;
        }
    }
}
