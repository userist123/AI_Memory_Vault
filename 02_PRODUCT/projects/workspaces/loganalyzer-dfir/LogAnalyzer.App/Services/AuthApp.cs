using System;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Windows.Auth;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// The application's authentication state (owner decision 33): one <see cref="AuthService"/> over %PROGRAMDATA%\LogAnalyzer\auth, the Windows smart-card
    /// provider (contact card in the keyboard slot; PIN handled by Windows / SafeNet) and the signed-in session. The directory is fixed: there is no
    /// environment variable or switch that points the application at another auth store.
    /// </summary>
    public static class AuthApp
    {
#if CLASSIFIED_EDITION
        public const bool Classified = true;
#else
        public const bool Classified = false;
#endif
        private static AuthService? _service;

        public static AuthService Service => _service ?? throw new InvalidOperationException("Authentication not initialised.");
        public static bool IsReady => _service is not null;
        public static ICardProvider Cards { get; } = new WindowsSmartCardProvider();
        public static AuthSession? Session { get; private set; }
        public static event Action? SessionChanged;

        public static void Initialize() => Initialize(null);

        /// <summary>
        /// Test seam (internal, visible only to LogAnalyzer.App.Tests): <paramref name="storeDirectory"/> points the service at a temporary store so the
        /// startup test never writes the machine's %PROGRAMDATA%\LogAnalyzer\auth. Production calls only <see cref="Initialize()"/> (null: the fixed folder).
        /// </summary>
        internal static void Initialize(string? storeDirectory)
        {
            _service = new AuthService(storeDirectory, Classified, requireNoticeAcceptance: true);   // HG 585 ID-03: the service refuses a sign-in without an accepted notice
            LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger = _service;   // review #2: policy approvals are recorded in and verified against the sealed auth audit
            OperatorIdentity.AuthenticationRequired = true;     // from now on registers / profile edits fail closed without an administrator session
            // every program the application starts is written to the sealed audit before it starts ("collector.exec"); a failed write raises the audit warning
            LogAnalyzer.Dfir.Auth.CollectorExec.Sink = Record;
        }

        /// <summary>What the person reads when the application does not start because the accounts file is there and cannot be used.</summary>
        internal static string AccountsUnreadableMessage(string? problem, string path) =>
            $"Lista conturilor există, dar nu poate fi folosită: {problem ?? "fișierul nu a putut fi citit"}.\n\nFișierul: {path}\n\n"
            + "LogAnalyzer se închide și nu face o listă nouă peste ea. Dacă alt program ținea fișierul deschis, porniți din nou aplicația. Dacă fișierul este "
            + "deteriorat, urmați pașii din Ghidul de instalare și activare, secțiunea 11.";

        public static void SetSession(AuthSession? s)
        {
            Session = s;
            OperatorIdentity.Current = s;
            NotifyChanged();
        }

        /// <summary>
        /// Appends an operator operation to the sealed audit with the current session. Returns null when it was written, otherwise the reason (in Romanian).
        /// Nothing is reported here: the caller decides (an export is refused, see <see cref="ExportAudit"/>).
        /// </summary>
        public static DeviceAuditReading? ReadDeviceAudit()
        {
            if (_service is null) return null;
            var verdict = _service.VerifyAuditSnapshot(out var bytes);
            return LogAnalyzer.Dfir.Auth.OperationAudit.ReadDeviceMonitor(bytes, verdict.Status == LogAnalyzer.Dfir.Case.ChainStatus.Valid);
        }

        public static string? TryRecord(string ev, string detail) => TryRecordTyped(ev, detail)?.Reason;

        /// <summary>Like <see cref="TryRecord"/>, but says by type (not by the text) when the refusal is because the sealing key cannot be read.</summary>
        public static LogAnalyzer.Dfir.Devices.AuditRefusal? TryRecordTyped(string ev, string detail)
        {
            if (_service is null) return new("autentificarea aplicației nu este pornită");
            try { _service.AuditOperation(Session, ev, detail); return null; }
            catch (LogAnalyzer.Dfir.Case.SealingKeyUnavailableException ex) { return new(ex.Message, KeyUnavailable: true); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException) { return new(LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')); }
        }

        /// <summary>
        /// Appends an operator operation to the sealed audit. A failure is never silent: it raises the persistent warning of <see cref="AuditHealth"/>
        /// (banner in the main window and the status line) and returns false.
        /// </summary>
        public static bool Record(string ev, string detail)
        {
            if (TryRecord(ev, detail) is not { } error) return true;
            AuditHealth.Instance.Report(ev, error);
            return false;
        }

        private static (AuthSession? Session, AuthRole? Role, bool Mismatch) _told;

        private static (AuthSession? Session, AuthRole? Role, bool Mismatch) Now => (Session, Session?.Role, Session?.AccountsMismatch == true);

        /// <summary>Tells the open pages who is signed in and with which rights. On the thread of the window.</summary>
        public static void NotifyChanged()
        {
            _told = Now;
            SessionChanged?.Invoke();
        }

        /// <summary>
        /// Tells the open pages only when the session is not what they were last told: its role was changed, or its list of accounts was found edited outside (tester T2, finding 35).
        /// Asked after every check of the session and after every action on the accounts, so the pages follow at once.
        /// </summary>
        public static void NotifyIfChanged()
        {
            if (_told != Now) NotifyChanged();
        }

        /// <summary>
        /// The operator confirms that the station clock was corrected: appends "clock.ack" to the chained audit (operator, reason, previous and
        /// current time) and refreshes the clock warning. Returns the message to show.
        /// </summary>
        public static string ConfirmClockCorrected(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "Scrieți motivul (cum a fost corectat ceasul) înainte de confirmare.";
            try
            {
                var who = Session is { } s ? $"{s.Role} ({s.Account})" : "operator";
                LogAnalyzer.Dfir.Case.ClockMemory.Acknowledge(Service.AuditPath, DateTimeOffset.UtcNow, who, reason, LogAnalyzer.Dfir.Windows.Audit.StationFactCollector.ReadInstallDate());
                return "Corectarea ceasului a fost confirmată și trecută în jurnalul de audit.";
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return "Confirmarea nu a putut fi scrisă în jurnalul de audit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
        }
    }
}
