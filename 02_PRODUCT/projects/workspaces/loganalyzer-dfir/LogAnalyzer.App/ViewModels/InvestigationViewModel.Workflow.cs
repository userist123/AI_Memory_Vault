using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One finding that the closure checklist asks a decision for, with the latest decision.</summary>
    public sealed record WorkflowReviewRow(string FindingId, string SeverityText, string Title, string DecisionText, string Reviewer, bool Pending);

    public sealed record WorkflowHistoryRow(string WhenLocal, string Actor, string What);

    /// <summary>One role of one participant; <see cref="MayBeTakenOut"/>: the workflow would let whoever works now take this person out of the case.</summary>
    public sealed record WorkflowParticipantRow(string Account, CaseRole Role, string Text, bool MayBeTakenOut);

    /// <summary>
    /// Master plan 6.1, „Flux de lucru” tab: the stage of the open case, the people and their roles, the task queue, the decision on each
    /// important finding and the closure checklist. Every action goes to <see cref="CaseWorkflow"/>, which checks the role and writes the chained log;
    /// the page only shows what it answered.
    /// </summary>
    public partial class InvestigationViewModel
    {
        private static readonly IReadOnlyList<string> RoleNames = Enum.GetValues<CaseRole>().Select(CaseWorkflow.Label).ToList();
        private static readonly IReadOnlyList<string> DecisionNames = Enum.GetValues<FindingDecision>().Select(CaseWorkflow.Label).ToList();
        public IReadOnlyList<string> WorkflowRoleNames => RoleNames;          // instance properties: a WPF binding path does not reach static ones
        public IReadOnlyList<string> WorkflowDecisionNames => DecisionNames;

        public ObservableCollection<WorkflowParticipantRow> WorkflowParticipants { get; } = new();
        /// <summary>The accounts of this station that can sign in, as they are offered for a role: „Maria Ionescu (aprobator.demo)”.</summary>
        public ObservableCollection<string> WorkflowAccounts { get; } = new();
        public ObservableCollection<CaseTaskItem> WorkflowTasks { get; } = new();
        public ObservableCollection<WorkflowReviewRow> WorkflowReviews { get; } = new();
        public ObservableCollection<ChecklistItem> WorkflowChecklist { get; } = new();
        public ObservableCollection<WorkflowHistoryRow> WorkflowHistory { get; } = new();
        public ObservableCollection<string> WorkflowNextStages { get; } = new();

        [ObservableProperty] private string _workflowStageText = "Niciun caz deschis.";
        [ObservableProperty] private string _workflowStatus = "";
        [ObservableProperty] private bool _workflowProblem;
        [ObservableProperty] private string _workflowMe = "";
        [ObservableProperty] private string _workflowChecklistLine = "";

        [ObservableProperty] private string _newParticipantAccount = "";
        [ObservableProperty] private int _newParticipantRole;
        /// <summary>What must be answered before the typed text is added as a participant; empty when nothing is asked (tester T10-3).</summary>
        [ObservableProperty] private string _participantQuestion = "";
        /// <summary>The participant who is being taken out of the case: the reason is asked first.</summary>
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(TakeOutText), nameof(IsTakingOut))] private WorkflowParticipantRow? _takingOut;
        [ObservableProperty] private string _takeOutReason = "";
        [ObservableProperty] private string _newTaskTitle = "";
        [ObservableProperty] private string _newTaskAssignee = "";
        [ObservableProperty] private string _workflowReason = "";
        [ObservableProperty] private string? _selectedNextStage;
        [ObservableProperty] private CaseTaskItem? _selectedWorkflowTask;
        [ObservableProperty] private WorkflowReviewRow? _selectedWorkflowReview;
        /// <summary>-1 until the reviewer chooses: a list that started on „confirmată” recorded a decision nobody had taken.</summary>
        [ObservableProperty] private int _selectedDecision = -1;

        // a closed case (tester T10-8): the way back is a step of its own, asked with its reason
        [ObservableProperty] private bool _isWorkflowSelected;
        [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsWorkflowOpen))] private bool _isWorkflowClosed;
        public bool IsWorkflowOpen => !IsWorkflowClosed;
        /// <summary>Why „Redeschide cazul…” is off for whoever works now; empty when it can be used.</summary>
        [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(WorkflowReopenCommand))] private string _reopenNote = "";
        [ObservableProperty] private bool _isReopenAsked;
        [ObservableProperty] private string _reopenReason = "";

        /// <summary>The part of the tab whose button was pressed last: its answer stands there too, because the tab is longer than the screen (tester T10-9).</summary>
        private enum WorkflowPart { Stage, Decisions, People, Tasks }
        private WorkflowPart _answeredIn;
        public string DecisionAnswer => _answeredIn == WorkflowPart.Decisions ? WorkflowStatus : "";
        public string ParticipantAnswer => _answeredIn == WorkflowPart.People ? WorkflowStatus : "";
        public string TaskAnswer => _answeredIn == WorkflowPart.Tasks ? WorkflowStatus : "";

        private void Answer(WorkflowPart part, string text)
        {
            _answeredIn = part;
            WorkflowStatus = text;
            OnPropertyChanged(nameof(DecisionAnswer)); OnPropertyChanged(nameof(ParticipantAnswer)); OnPropertyChanged(nameof(TaskAnswer));
        }

        private CaseWorkflow? Workflow => _result?.Case is { } ws ? new CaseWorkflow(ws) : null;
        /// <summary>The stage as the tab shows it.</summary>
        private CaseStage WorkflowStage { get; set; }
        private static string Me => OperatorIdentity.Who;
        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>The accounts of this station; null when they cannot be read: then nobody can say here who exists. Tests give their own list.</summary>
        internal Func<IReadOnlyList<AuthAccount>?> StationAccounts { get; set; } = static () =>
            AuthApp.IsReady && AuthApp.Service.AccountsProblem is null && AuthApp.Service.Accounts() is { Count: > 0 } all ? all : null;

        internal static string AccountLabel(AuthAccount a) => string.IsNullOrWhiteSpace(a.Person) ? a.Account : $"{a.Person.Trim()} ({a.Account})";

        /// <summary>The account meant by the text: its name, its line in the list, or the name of a person who has a single account.</summary>
        internal static AuthAccount? AccountOf(string text, IReadOnlyList<AuthAccount>? accounts) =>
            accounts?.FirstOrDefault(a => Same(a.Account, text)) ?? accounts?.FirstOrDefault(a => Same(AccountLabel(a), text))
            ?? (accounts?.Where(a => Same(a.Person.Trim(), text)).ToList() is [var only] ? only : null);

        /// <summary>Whether this station has the account; null when it cannot tell. Whoever works now certainly has one.</summary>
        private static bool? KnownHere(string account, IReadOnlyList<AuthAccount>? accounts) => Same(account, Me) ? true : accounts?.Any(a => Same(a.Account, account));

        /// <summary>Reads the workflow log of the open case again and fills the tab. A log that cannot be read is shown, never guessed.</summary>
        internal void RefreshWorkflow()
        {
            WorkflowParticipants.Clear(); WorkflowTasks.Clear(); WorkflowReviews.Clear(); WorkflowChecklist.Clear(); WorkflowHistory.Clear(); WorkflowNextStages.Clear();
            WorkflowMe = "Lucrați ca: " + Me;
            IsWorkflowClosed = false; ReopenNote = "";
            if (Workflow is not { } wf || _result is null) { WorkflowStageText = "Niciun caz deschis."; WorkflowChecklistLine = ""; return; }
            try { FillWorkflow(wf); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                WorkflowStageText = "Jurnalul fluxului de lucru nu a putut fi citit: " + ErrorText.Of(ex); WorkflowProblem = true;
            }
        }

        private void FillWorkflow(CaseWorkflow wf)
        {
            var s = wf.Load();
            WorkflowStage = s.Stage;
            bool broken = s.Chain is { Status: ChainStatus.Broken };
            WorkflowProblem = broken;
            WorkflowStageText = $"Etapa: {CaseWorkflow.Label(s.Stage)}" + (s.Reopened > 0 ? " · redeschis " + (s.Reopened == 1 ? "" : "de ") + RoText.Times(s.Reopened) : "") +
                                (broken ? " · Jurnalul fluxului este compromis: " + s.Chain!.Reason : s.Chain is null ? " · flux nepornit (adăugați primul participant)" : " · jurnal înlănțuit, intact");
            FillReopening(wf, s);
            var accounts = StationAccounts();
            FillAccounts(accounts);
            foreach (var p in s.Participants)
            {
                var known = KnownHere(p.Account, accounts);
                WorkflowParticipants.Add(new WorkflowParticipantRow(p.Account, p.Role,
                    $"{(accounts?.FirstOrDefault(a => Same(a.Account, p.Account)) is { } here ? AccountLabel(here) : p.Account)}: {CaseWorkflow.Label(p.Role)}" + (known == false ? " · cont inexistent pe această stație" : ""),
                    wf.MayRemove(s, Me, p.Account, p.Role, known).Ok));
            }
            foreach (var t in s.Tasks.Values.OrderBy(t => t.Status).ThenBy(t => t.TaskId, StringComparer.Ordinal)) WorkflowTasks.Add(t);
            foreach (var st in CaseWorkflow.NextStages(s.Stage)) WorkflowNextStages.Add(CaseWorkflow.Label(st));
            SelectedNextStage = WorkflowNextStages.FirstOrDefault();

            foreach (var f in _result.Findings.Where(f => f.Severity >= wf.Policy.ReviewFrom || f.Verification?.State is StandardState.Contradicted or StandardState.Rejected)
                                              .OrderByDescending(f => f.Verification?.State is StandardState.Contradicted or StandardState.Rejected).ThenByDescending(f => f.Severity))
            {
                var r = s.ReviewOf(f);   // only one that counts: not one given for another finding (R18B-5) or for other evidence (R21B-1)
                WorkflowReviews.Add(new WorkflowReviewRow(f.FindingId, LogAnalyzer.Dfir.Presentation.SeverityLabels.Icon(f.Severity) + " " + LogAnalyzer.Dfir.Presentation.SeverityLabels.Romanian(f.Severity),
                    (f.Verification?.State is StandardState.Contradicted ? "[CONTRAZISĂ de verificare] " : f.Verification?.State is StandardState.Rejected ? "[RESPINSĂ de verificare] " : "") + f.Title,
                    r is null ? "fără decizie" + (s.OtherDecision(f) is { } other ? ": " + other : "") : CaseWorkflow.Label(r.Decision) + (r.Reason.Length > 0 ? ": " + r.Reason : ""), r?.Reviewer ?? "",
                    r is null || r.Decision == FindingDecision.NeedsMoreEvidence));
            }
            var list = wf.Checklist(_result.Findings, s, s.Holds(Me, CaseRole.Approver) ? Me : null);
            foreach (var i in list.Items) WorkflowChecklist.Add(i);
            WorkflowChecklistLine = s.Stage == CaseStage.Closed ? "Cazul este închis."
                : list.CanClose ? "Lista de închidere este îndeplinită: aprobatorul poate închide cazul."
                : $"Închiderea este blocată de {RoText.CountFem(list.Blocking.Count(), "condiție", "condiții")}.";
            foreach (var e in s.History.AsEnumerable().Reverse().Take(200))
                WorkflowHistory.Add(new WorkflowHistoryRow(StationClock.Shown(e.TimestampUtc), e.Actor, Describe(e)));
        }

        /// <summary>The way back from a closed case: who may take it, or why nobody can, before the button is pressed.</summary>
        private void FillReopening(CaseWorkflow wf, CaseWorkflowState s)
        {
            IsWorkflowClosed = s.Stage == CaseStage.Closed;
            if (!IsWorkflowClosed) { IsReopenAsked = false; return; }
            ReopenNote = wf.Reopening is { Ok: false } no ? $"Cazul nu se poate redeschide: {no.Reason}."
                : s.Holds(Me, CaseRole.Approver) ? "" : $"Cazul îl redeschide numai aprobatorul lui: {string.Join(", ", s.Holders(CaseRole.Approver))}.";
        }

        private void FillAccounts(IReadOnlyList<AuthAccount>? accounts)
        {
            var labels = (accounts ?? []).Where(a => !a.Disabled).Select(AccountLabel).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            if (labels.SequenceEqual(WorkflowAccounts)) return;   // clearing the list of an editable box also empties what is written in it
            WorkflowAccounts.Clear();
            foreach (var l in labels) WorkflowAccounts.Add(l);
        }

        // an account made while the case was open is offered as soon as the tab is shown
        partial void OnIsWorkflowSelectedChanged(bool value) { if (value && _result is not null) FillAccounts(StationAccounts()); }

        private static string Describe(WorkflowEvent e) => e.Kind switch
        {
            "participant.add" => $"a adăugat pe {e.Subject} ca {RoleWord(e.Value)}" + (e.AccountKnown == false ? " (contul nu exista pe stația de lucru)" : ""),
            "participant.remove" => $"a retras pe {e.Subject} din rolul de {RoleWord(e.Value)}: {e.Reason}",
            "stage" => $"etapa {e.Subject} → {(Enum.TryParse<CaseStage>(e.Value, out var st) ? CaseWorkflow.Label(st) : e.Value)}" + (e.Reason.Length > 0 ? $" ({e.Reason})" : ""),
            "task.create" => $"sarcina {e.Subject} creată" + (e.Value.Length > 0 ? $", atribuită lui {e.Value}" : ""),
            "task.assign" => $"sarcina {e.Subject} reatribuită lui {e.Value}",
            "task.status" => $"sarcina {e.Subject}: {(e.Value == nameof(CaseTaskStatus.Done) ? "făcută" : "anulată")}" + (e.Reason.Length > 0 ? $" ({e.Reason})" : ""),
            "finding.review" => $"constatarea {e.Subject}{(e.Title is { Length: > 0 } t ? $" („{t}”)" : "")}: {(Enum.TryParse<FindingDecision>(e.Value, out var d) ? CaseWorkflow.Label(d) : e.Value)} — {e.Reason}",
            "note" => "notă: " + e.Reason,
            _ => e.Kind,
        };

        private static string RoleWord(string v) => Enum.TryParse<CaseRole>(v, out var r) ? CaseWorkflow.Label(r) : v;

        /// <param name="usesReason">The step writes „Motiv, justificare sau notă” in the log: only then is the field emptied (tester T10-9: adding a participant erased it).</param>
        private bool Report(WorkflowPart part, Func<StateResult> act, string ok, bool usesReason = false)
        {
            StateResult r;
            try { r = act(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                r = StateResult.Refuse("jurnalul cazului nu a putut fi scris: " + ErrorText.Of(ex));   // e.g. the lock file of another station, a full disk
            }
            Answer(part, r.Ok ? (r.Reason.Length > 0 ? ok + " " + r.Reason : ok) : "Refuzat: " + r.Reason);
            if (r.Ok && usesReason) WorkflowReason = "";
            // another program closed the case after it was opened here: the page says so, as when the case is opened again (R18B-6)
            if (!IsReadOnlyCase && _result is { Case.IsReadOnlyBecauseClosed: true }) ShowLifecycle(CaseLifecycle.Sealed);
            RefreshWorkflow();
            return r.Ok;
        }

        private bool NoCase(WorkflowPart part)
        {
            if (Workflow is not null) return false;
            Answer(part, "Deschideți sau creați întâi un caz.");
            return true;
        }

        [RelayCommand]
        private void WorkflowAddParticipant()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.People, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.People)) return;
            AddParticipant(anyway: false);
        }

        /// <summary>„Adaugă totuși”: the answer to <see cref="ParticipantQuestion"/>.</summary>
        [RelayCommand]
        private void WorkflowAddAnyway()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.People, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.People) || ParticipantQuestion.Length == 0) return;
            AddParticipant(anyway: true);
        }

        [RelayCommand]
        private void WorkflowAddCancel() => ParticipantQuestion = "";

        partial void OnNewParticipantAccountChanged(string value) => ParticipantQuestion = "";
        partial void OnNewParticipantRoleChanged(int value) => ParticipantQuestion = "";

        private void AddParticipant(bool anyway)
        {
            var typed = NewParticipantAccount.Trim();
            var role = Enum.GetValues<CaseRole>()[Math.Clamp(NewParticipantRole, 0, 3)];
            var accounts = StationAccounts();
            var found = AccountOf(typed, accounts);
            var account = typed.Length == 0 ? Me : found?.Account ?? typed;
            if (!anyway && !Same(account, Me) && found is not { Disabled: false })
            {
                Answer(WorkflowPart.People, "");
                ParticipantQuestion = (accounts is null ? $"Lista conturilor acestei stații nu poate fi citită acum, așa că nu se știe dacă „{typed}” este un cont."
                                       : found is null ? $"„{typed}” nu este un cont al acestei stații: aici nu se poate autentifica nimeni cu el."
                                       : $"Contul {AccountLabel(found)} este dezactivat: cu el nu se poate autentifica nimeni.") +
                    (role == CaseRole.Approver ? " Un caz cu aprobator este condus numai de el: nimeni altcineva nu mai adaugă participanți și nu închide cazul." : " Cazul va avea încă o persoană, iar un caz cu mai multe persoane nu poate fi închis de cel care l-a investigat.") +
                    " Alegeți contul din listă. Apăsați „Adaugă totuși” numai dacă persoana lucrează la acest caz pe altă stație, cu exact acest cont.";
                return;
            }
            ParticipantQuestion = "";
            if (Report(WorkflowPart.People, () => Workflow!.AddParticipant(Me, account, role, KnownHere(account, accounts)), $"{account} are acum rolul de {CaseWorkflow.Label(role)}.")) NewParticipantAccount = "";
        }

        // ---- taking a participant out: the way back from a name written by mistake (tester T10-3) ----

        public bool IsTakingOut => TakingOut is not null;
        public string TakeOutText => TakingOut is { } p ? $"Scoateți din caz pe {p.Text}? Scrieți motivul: rămâne în jurnalul fluxului și în auditul cazului." : "";

        [RelayCommand]
        private void WorkflowTakeOut(WorkflowParticipantRow? row) { TakeOutReason = ""; TakingOut = row; }

        [RelayCommand]
        private void WorkflowTakeOutCancel() => TakingOut = null;

        [RelayCommand]
        private void WorkflowTakeOutConfirm()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.People, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.People) || TakingOut is not { } p) return;
            if (Report(WorkflowPart.People, () => Workflow!.RemoveParticipant(Me, p.Account, p.Role, TakeOutReason, KnownHere(p.Account, StationAccounts())), $"{p.Account} nu mai are rolul de {CaseWorkflow.Label(p.Role)}.")) TakingOut = null;
        }

        // ---- stage ----

        [RelayCommand]
        private void WorkflowMove()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Stage, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Stage)) return;
            var to = Enum.GetValues<CaseStage>().FirstOrDefault(s => CaseWorkflow.Label(s) == SelectedNextStage);
            if (SelectedNextStage is null) { Answer(WorkflowPart.Stage, "Nu există o etapă următoare."); return; }
            if (to == CaseStage.Closed) { WorkflowClose(); return; }
            MoveCase(to, WorkflowReason, usesReason: true);
        }

        private bool MoveCase(CaseStage to, string reason, bool usesReason)
        {
            bool wasClosed = WorkflowStage == CaseStage.Closed;
            bool moved = Report(WorkflowPart.Stage, () => Workflow!.Move(Me, to, reason),
                                wasClosed ? $"Cazul este redeschis, în etapa {CaseWorkflow.Label(to)}." : $"Cazul a trecut în etapa {CaseWorkflow.Label(to)}.", usesReason);
            if (moved && wasClosed) ShowLifecycle(CaseLifecycle.Active);
            return moved;
        }

        /// <summary>The button beside the notice of a closed case: this tab is closed in „Simplu” until every section is shown.</summary>
        [RelayCommand]
        private void OpenWorkflow() { ShowAllSections = true; IsWorkflowSelected = true; }

        [RelayCommand(CanExecute = nameof(CanReopen))]
        private void WorkflowReopen() { ReopenReason = ""; IsReopenAsked = true; }
        private bool CanReopen => ReopenNote.Length == 0;

        [RelayCommand]
        private void WorkflowReopenCancel() => IsReopenAsked = false;

        [RelayCommand]
        private void WorkflowReopenConfirm()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Stage, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Stage)) return;
            MoveCase(CaseStage.Investigation, ReopenReason, usesReason: false);
        }

        [RelayCommand]
        private void WorkflowClose()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Stage, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Stage)) return;
            CaseClosure? closure = null;
            bool closed = Report(WorkflowPart.Stage, () => { var c = Workflow!.Close(Me, _result!.Findings); closure = c.Closure; return c.Result; }, "Cazul este închis.");
            if (closed)
            {
                _result!.Case.MarkReadOnly(CaseWorkflow.ClosedReason, closedOnly: true);   // as when it is opened again
                ShowLifecycle(CaseLifecycle.Sealed);
            }
            if (closure is not null)
            {
                Answer(WorkflowPart.Stage, "Cazul este închis. Înscrieți în registrul de custodie: " + closure.RegisterText.ReplaceLineEndings(" · "));
                ClosureText = closure.RegisterText;   // stays in the card of the result after „Reîncarcă” (T13-3)
            }
        }

        // ---- tasks ----

        [RelayCommand]
        private void WorkflowAddTask()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Tasks, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Tasks)) return;
            if (Report(WorkflowPart.Tasks, () => Workflow!.AddTask(Me, NewTaskTitle, NewTaskAssignee, SelectedWorkflowReview?.FindingId), "Sarcina a fost adăugată.")) { NewTaskTitle = ""; NewTaskAssignee = ""; }
        }

        [RelayCommand]
        private void WorkflowTaskDone()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Tasks, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Tasks)) return;
            if (SelectedWorkflowTask is not { } t) { Answer(WorkflowPart.Tasks, "Alegeți o sarcină din listă."); return; }
            Report(WorkflowPart.Tasks, () => Workflow!.SetTaskStatus(Me, t.TaskId, CaseTaskStatus.Done, WorkflowReason), $"Sarcina {t.TaskId} este făcută.", usesReason: true);
        }

        [RelayCommand]
        private void WorkflowTaskCancel()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Tasks, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Tasks)) return;
            if (SelectedWorkflowTask is not { } t) { Answer(WorkflowPart.Tasks, "Alegeți o sarcină din listă."); return; }
            Report(WorkflowPart.Tasks, () => Workflow!.SetTaskStatus(Me, t.TaskId, CaseTaskStatus.Cancelled, WorkflowReason), $"Sarcina {t.TaskId} este anulată.", usesReason: true);
        }

        // ---- decisions ----

        private IReadOnlyList<WorkflowReviewRow> _reviewRows = [];

        /// <summary>„Înregistrează decizia”: the same decision, with the same reason, for every row chosen in the table (tester T10-9).</summary>
        [RelayCommand]
        private void WorkflowReviewChosen(System.Collections.IList? rows)
        {
            _reviewRows = rows?.OfType<WorkflowReviewRow>().ToList() ?? [];
            WorkflowReview();
        }

        private void WorkflowReview()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Decisions, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Decisions)) return;
            if (_reviewRows.Count == 0) { Answer(WorkflowPart.Decisions, "Alegeți în tabelul de mai jos una sau mai multe constatări."); return; }
            if (!Enum.IsDefined((FindingDecision)SelectedDecision)) { Answer(WorkflowPart.Decisions, "Alegeți întâi decizia din lista „Decizia”: nu s-a înregistrat nimic."); return; }
            var d = (FindingDecision)SelectedDecision;
            var done = new List<string>();
            Report(WorkflowPart.Decisions, () =>
            {
                foreach (var row in _reviewRows)
                {
                    var r = _result!.Findings.FirstOrDefault(f => f.FindingId == row.FindingId) is { } finding ? Workflow!.ReviewFinding(Me, finding, d, WorkflowReason) : StateResult.Refuse($"constatarea {row.FindingId} nu mai este în caz");
                    if (!r.Ok) return done.Count == 0 ? r : StateResult.Refuse($"{r.Reason}. Decizia a fost înregistrată doar pentru: {string.Join(", ", done)}");
                    done.Add(row.FindingId);
                }
                return StateResult.Success;
            }, $"Decizia pentru {string.Join(", ", _reviewRows.Select(r => r.FindingId))}: {CaseWorkflow.Label(d)}.", usesReason: true);
            if (done.Count == 0) return;
            TellGrave(_result!, again: true);   // the result says the decision at once, and so do the pages that show the case (T17-2)
            RefreshPeopleStories();
            Decided?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void WorkflowAddNote()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Answer(WorkflowPart.Stage, licenseRefusal); return; }   // planner #9 item 6 review r2: read-only mode
            if (NoCase(WorkflowPart.Stage)) return;
            Report(WorkflowPart.Stage, () => Workflow!.AddNote(Me, WorkflowReason), "Nota a fost adăugată în jurnalul cazului.", usesReason: true);
        }

        [RelayCommand]
        private void WorkflowRefresh() { Answer(WorkflowPart.Stage, ""); RefreshWorkflow(); }
    }
}
