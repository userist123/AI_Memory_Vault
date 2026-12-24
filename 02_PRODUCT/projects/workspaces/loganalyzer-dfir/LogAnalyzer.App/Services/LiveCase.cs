using System;
using System.IO;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The case of this station (containment incidents, control reports): %LOCALAPPDATA%\LogAnalyzer\Cases\LIVE-&lt;host&gt;.</summary>
    public static class LiveCase
    {
        private static CaseWorkspace? _case;
        private static readonly object Gate = new();

        private static CaseScope? _configured;
        private static string _scopeNotWritten = "";

        /// <summary>Recorded in the sealed audit of the application, with the changed fields, when the scope of the station's case changes (the case records it in its own chain too).</summary>
        public const string ScopeConfirmedEvent = "case.scope_confirmed";

        /// <summary>
        /// The scope the operator confirmed in the window of THIS station's case, and only there: the scope of an investigation of evidence brought from another station stays with that
        /// investigation (lab T3, 22.12.2026: a control report carried the approver and the station of another one). A case that exists gets it at once when it holds another one, also a
        /// confirmed one; otherwise the case is created with it. A case that cannot be written is said by <see cref="ScopeNotWritten"/>, and no report is made on it until it can. A closed case
        /// is not opened for it: see <see cref="ClosedNotice"/>.
        /// </summary>
        public static void Configure(CaseScope scope)
        {
            lock (Gate)
            {
                _configured = scope;
                if (!scope.IsConfirmed || (_case is null && !File.Exists(Path.Combine(RootPath(), "case.json"))) || ClosedNotice.Length > 0) return;
                try { if (_case is { } open) WriteConfirmedScope(open); else Get(); }   // opening the case writes it
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException) { SayNotWritten(ex); }
            }
        }

        /// <summary>
        /// The case of the station was closed by an operator and not reopened (R18B-7): when and by whom, and what is done to go on. "" while it is open or does not exist. No report, evidence or
        /// scope is written into it: <see cref="GetConfirmed"/> gives no case, so the pages say this sentence instead of saving. A second case beside it would leave behind the earlier controls,
        /// the measures carried over and the media journal, all kept in its folder; the approver reopens it instead. Read from the disk each time: it may be reopened while the program runs.
        /// </summary>
        public static string ClosedNotice => CaseClosing.Of(RootPath()) is { } closing
            ? $"Cazul stației a fost {closing.Words}, iar într-un caz închis nu se mai scriu rapoarte sau probe. Ca să continuați, deschideți-l de pe „Acasă”, din „Cazuri recente”; aprobatorul cazului îl redeschide din „Flux de lucru”, cu motiv."
            : "";

        /// <summary>Why the scope confirmed in this session is not in the case of the station yet; "" when it is, or when there is no case yet.</summary>
        public static string ScopeNotWritten { get { lock (Gate) return ClosedNotice is { Length: > 0 } closed ? closed : _scopeNotWritten; } }

        private static void SayNotWritten(Exception ex) => _scopeNotWritten =
            "Scopul confirmat nu a putut fi scris în cazul stației: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.') + ". Raportul nu se face până când cazul poate fi scris; programul încearcă din nou când cereți raportul.";

        /// <summary>True when the operator confirmed the scope of this station in the window since the program started: it is asked once in a session, never taken over in silence from the last one.</summary>
        public static bool ScopeConfirmedThisSession { get { lock (Gate) return _configured is { IsConfirmed: true }; } }

        /// <summary>
        /// Writes the scope confirmed in this session into the case when the case holds another one; the same answers write nothing and record nothing. Every change is in the audit chain
        /// of the case (<see cref="CaseWorkspace.ConfirmScope"/>) and in the sealed audit of the application, with the old and the new value of each changed field.
        /// </summary>
        private static void WriteConfirmedScope(CaseWorkspace ws)
        {
            if (_configured is not { IsConfirmed: true } scope || ClosedNotice.Length > 0) return;
            var before = ws.Info.Scope;
            if (before.IsConfirmed && ScopeForm.Changes(before, scope).Count == 0) { _scopeNotWritten = ""; return; }
            ws.ConfirmScope(scope, Environment.UserName);
            _scopeNotWritten = "";
            if (AuthApp.IsReady) AuthApp.Record(ScopeConfirmedEvent, $"case={ws.Info.CaseId}; {CaseWorkspace.ScopeChangeText(before, scope)}");
        }

        /// <summary>
        /// Shows the scope dialog: (current scope, true when it opens right after an emergency containment) -> the scope the operator confirmed, or null.
        /// Set by the application at start-up; null in tests and headless use, in which case nothing can be confirmed here.
        /// </summary>
        public static Func<CaseScope?, bool, CaseScope?>? ScopePrompt { get; set; }

        /// <summary>Shown by the screens when <see cref="GetConfirmed"/> gave no case: the operator closed the scope dialog without confirming, or the case of the station is closed.</summary>
        public static string ScopeRequiredMessage => ClosedNotice is { Length: > 0 } closed ? "Nu s-a salvat nimic. " + closed :
            "Nu s-a salvat nimic: ca să lucrați pe această stație, scopul (de ce se face, perioada, ce sisteme, cine a aprobat) trebuie confirmat o dată la fiecare pornire a programului. Apăsați din nou butonul și confirmați fereastra care se deschide.";

        /// <summary>Shown when only the report needs the scope (2026-10-22 PC walkthrough). Use <see cref="ReportScopeMessage"/>: whether the control and anchor are saved depends on the real state.</summary>
        public const string ReportScopeRequiredMessage = "Raportul nu s-a generat: completați scopul cazului (de ce se face, perioada, ce sisteme, cine a aprobat) în fereastra care se deschide, apoi apăsați din nou butonul raportului (de exemplu „Raportul controlului (PDF)”).";

        /// <summary>Added only when the control was audited as finished and its anchor code was issued.</summary>
        public const string ControlAndAnchorSavedSuffix = " Controlul și codul de ancorare sunt deja salvate.";

        /// <summary>The report-scope message, or why the closed case takes no report; it claims the anchor is saved only when it really is.</summary>
        public static string ReportScopeMessage(bool controlAndAnchorSaved) =>
            (ClosedNotice is { Length: > 0 } closed ? "Raportul nu s-a generat. " + closed : ReportScopeRequiredMessage) + (controlAndAnchorSaved ? ControlAndAnchorSavedSuffix : "");

        /// <summary>Folder of the station's live case (may not exist yet). WP18: used to list previous controls without confirming a scope.</summary>
        public static string Root => RootPath();

        /// <summary>Tests: another folder than the one of the real station's case, so a scope confirmed by a test never reaches it.</summary>
        internal static string? RootForTests { get; set; }

        /// <summary>Files the application writes into the LIVE case folder even before the case exists (the device monitor's journal, MediaCenterViewModel.Log).</summary>
        internal static readonly string[] PreCaseFiles = ["media_live.jsonl"];

        private static string RootPath() => RootForTests ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer", "Cases", $"LIVE-{Environment.MachineName}");

        /// <summary>True when the LIVE case has a complete scope that the operator entered (not the placeholder).</summary>
        public static bool ScopeConfirmed
        {
            get { lock (Gate) return _case is not null ? _case.Info.Scope.IsConfirmed : _configured is { IsConfirmed: true }; }
        }

        /// <summary>
        /// Owner decision 28: the LIVE case for any use except emergency containment. Before the first LIVE use of a session the scope dialog must be confirmed:
        /// returns null (and nothing is created or changed) when the operator does not confirm a scope. A confirmed scope goes to the audit chain
        /// as <c>case.scope_confirmed</c>. The case that is returned holds the scope confirmed in this session: when it cannot be written there, the error is thrown (the callers say it), so
        /// nothing is printed with an older act or approver. A closed case is not given, and the scope is not asked for it: <see cref="ClosedNotice"/> says what to do.
        /// </summary>
        public static CaseWorkspace? GetConfirmed()
        {
            if (ClosedNotice.Length > 0 || !EnsureScopeAtStart()) return null;
            var ws = Get();
            lock (Gate) WriteConfirmedScope(ws);
            return ws.Info.Scope.IsConfirmed ? ws : null;
        }

        /// <summary>
        /// Asks for the case scope at the START of a station control or an investigation (not only when the PDF is requested). The dialog is pre-filled
        /// from the station's last case on disk (or the case in memory) and defaults; the operator can change it later with <see cref="ChangeScope"/>.
        /// Returns true when a complete scope is confirmed in this session (already, or just now); once it is, <see cref="GetConfirmed"/> does not ask again at report time.
        /// A case another page opened with the scope of an earlier session is not enough: that act and approver may no longer be the ones of today.
        /// Creates no case: the LIVE case is created later by <see cref="GetConfirmed"/>. False in headless use (no prompt set) or when the operator closes the dialog.
        /// </summary>
        public static bool EnsureScopeAtStart() => ScopeConfirmedThisSession || Ask();

        /// <summary>
        /// „Schimbă scopul…”: the window again, with the scope in force. True when the operator confirmed it (the case and every report made from now on hold it; what was printed stays as it
        /// is); false when the window was closed: the scope is the one it was.
        /// </summary>
        public static bool ChangeScope() => Ask();

        private static bool Ask()
        {
            if (ScopePrompt is null || _prompting) return false;
            _prompting = true;
            try
            {
                var scope = ScopePrompt.Invoke(KnownScope, false);
                if (scope is null || !scope.IsConfirmed) return false;
                Configure(scope);
                return true;
            }
            finally { _prompting = false; }
        }

        /// <summary>The scope in force in this session (confirmed or not), or null when none was entered or stored.</summary>
        public static CaseScope? CurrentScope { get { lock (Gate) return _configured is { IsConfirmed: true } ? _configured : _case?.Info.Scope ?? _configured; } }

        /// <summary><see cref="CurrentScope"/>, or the one the case on disk holds before anything opened it in this session.</summary>
        public static CaseScope? KnownScope { get { lock (Gate) return CurrentScope ?? ReadScopeOnDisk(); } }

        /// <summary>Forgets the scope entered in this session (the case on disk is untouched). For tests.</summary>
        public static void ResetSessionScope() { lock (Gate) { _configured = null; _case = null; _scopeNotWritten = ""; } }

        /// <summary>
        /// Emergency containment may start on the provisional scope; this is called right after it: opens the scope dialog unless the scope is
        /// already confirmed. If the operator closes it, reports and exports keep carrying "scop provizoriu, neconfirmat".
        /// </summary>
        public static bool RequestScopeConfirmation()
        {
            if (ScopeConfirmed) return true;
            if (_prompting) return false;   // a modal dialog pumps messages: a timer-driven containment must not open a second one
            _prompting = true;
            try
            {
                CaseScope? current;
                lock (Gate) current = _case?.Info.Scope;
                var scope = ScopePrompt?.Invoke(current, true);
                if (scope is null || !scope.IsConfirmed) return false;
                Configure(scope);
                return ScopeConfirmed;
            }
            finally { _prompting = false; }
        }

        private static bool _prompting;

        private static CaseScope? ReadScopeOnDisk()
        {
            try
            {
                var file = Path.Combine(RootPath(), "case.json");
                return File.Exists(file) ? LogAnalyzer.Dfir.IO.Json.Read<CaseInfo>(file).Scope : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        }

        /// <summary>
        /// Scope for a LIVE case created before the operator entered one. These values are NOT an authorization: the approver is
        /// marked unknown, the system category is the most restrictive one, the period starts now and is open for one year, and the note says it must be confirmed.
        /// Used only until the operator confirms a scope (owner decision 28: mandatory before the first LIVE use; emergency containment may run on it).
        /// </summary>
        private static CaseScope ProvisionalScope()
        {
            var now = DateTimeOffset.UtcNow;
            return new CaseScope
            {
                Purpose = "Caz LIVE al stației (control și izolare), scop implicit de confirmat",
                PeriodFromUtc = now, PeriodToUtc = now.AddYears(1),
                SystemsInScope = [Environment.MachineName],
                Approver = "necunoscut (de confirmat)",
                LegalBasis = LegalBasis.Control,
                // Unknown to the application; the most restrictive handling category is the safe placeholder.
                Network = NetworkCategory.AirGappedNetwork,
                Classification = ClassificationLevel.Classified,
                Notes = "scop provizoriu: categoria sistemului, aprobatorul și perioada trebuie confirmate de operator",
                Provisional = true,
            };
        }

        private static Task? _recheck;

        /// <summary>
        /// Verdict line of the re-check started when the LIVE case was opened (WP3b); null before the case is opened or when it was just created.
        /// The re-check runs in the background (a large case would otherwise freeze the UI on the first <see cref="Get"/>), so until it ends
        /// this says it is still running, and a failed re-check is reported, never shown as a clean result.
        /// </summary>
        public static string? IntegrityLine
        {
            get
            {
                lock (Gate)
                {
                    if (_case is null) return null;
                    if (_recheck is { IsCompleted: false }) return "Verificare de integritate în curs…";
                    if (_recheck is { IsFaulted: true } t) return "Verificarea de integritate a eșuat: " + (t.Exception is { } failed ? LogAnalyzer.Dfir.Language.ErrorText.Of(failed.GetBaseException()) : "eroare necunoscută");
                    return _case.LastRecheck?.Summary;
                }
            }
        }

        /// <summary>
        /// The case as it is, for what may not wait for a scope: the containment of an emergency and the response actions of the station, which leave their trace in it also when it was closed
        /// (the closing and what came after it are both in its audit). Everything else goes through <see cref="GetConfirmed"/>.
        /// </summary>
        public static CaseWorkspace Get()
        {
            lock (Gate)
            {
                if (_case is not null) return _case;
                var root = RootPath();
                bool existing = File.Exists(Path.Combine(root, "case.json"));
                _case = existing
                    ? CaseWorkspace.Open(root, recheck: false)
                    : CaseWorkspace.CreateKeepingPreCaseFiles(root, new CaseInfo
                    {
                        CaseId = $"LIVE-{Environment.MachineName}",
                        Name = $"Stația {Environment.MachineName}",
                        Host = Environment.MachineName,
                        User = Environment.UserName,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                        Investigator = Environment.UserName,
                        Os = Environment.OSVersion.VersionString,
                        Architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
                        Timezone = TimeZoneInfo.Local.Id,
                        CollectionMode = "live",
                        Scope = _configured ?? ProvisionalScope(),
                        StationRole = LogAnalyzer.Core.Services.Edition.StationRoles.Name(LogAnalyzer.Core.Services.Edition.StationRoleContext.Role),
                    }, PreCaseFiles);
                if (existing)
                {
                    var opened = _case;
                    // The containment of an emergency works on the case as it is, so a scope that cannot be written does not stop it here; a report is refused (GetConfirmed).
                    try { WriteConfirmedScope(opened); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { SayNotWritten(ex); }
                    _recheck = Task.Run(() => opened.Recheck());
                }
                return _case;
            }
        }
    }
}
