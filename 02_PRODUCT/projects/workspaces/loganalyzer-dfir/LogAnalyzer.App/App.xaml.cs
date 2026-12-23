using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Parsers;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.Views;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI
{
    public partial class App : Application
    {
        /// <summary>Runs before WPF creates the application object, i.e. before any of the application's own native libraries is loaded.</summary>
        static App()
        {
            LogAnalyzer.Dfir.RegexDefaults.Apply();     // security audit #11: before the first regex of the process is built
            VerifyReleaseSignatureOrExit();             // before any native library of the application is loaded and before any window
            // 2026-10-22 walkthrough: the dates of the pickers show as dd.MM.yyyy (ro-RO). This sets only the WPF language of the elements (what
            // DatePicker formats with); the thread culture is NOT changed, so evidence parsing and export keep their current formatting.
            FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage("ro-RO")));
            VerifyNativeLibrariesOrExit();
        }

        /// <summary>
        /// Release signature self-check: when the build carries the thumbprints of the expected signers (LaExpectedSignerThumbprints), the
        /// running executable must have an EMBEDDED Authenticode signature by one of them over exactly this file (checked by the application itself
        /// and by WinVerifyTrust, which may object only to a certificate chain not installed on the station or to the validity period), otherwise
        /// the application does not start.
        /// Limit: whoever can patch the executable can also patch this check out. It raises the bar and gives the installer, Windows and the
        /// operator a signal that can be verified from outside; it is not DRM. No network: see Authenticode.VerifyOwnExecutable and EmbeddedSignature.
        /// </summary>
        private static void VerifyReleaseSignatureOrExit()
        {
            var expected = LogAnalyzer.Dfir.Integrity.ReleaseSignature.ExpectedFrom(typeof(App).Assembly);
#pragma warning disable IL3000 // Location is empty exactly when running as a single-file bundle.
            // The signature of the executable covers the application code only when that code is inside it (single-file publish).
            bool codeInsideExecutable = string.IsNullOrEmpty(typeof(App).Assembly.Location);
#pragma warning restore IL3000
            var signature = LogAnalyzer.Dfir.Integrity.ReleaseSignature.Evaluate(expected, Environment.ProcessPath,
                path =>
                {
                    var windows = LogAnalyzer.Dfir.Windows.Native.Authenticode.VerifyOwnExecutable(path);
                    // Own check of the signature, independent of the certificate chain of the station (needed only when a signer is pinned).
                    return string.IsNullOrEmpty(expected) ? windows : windows with
                    {
                        Embedded = LogAnalyzer.Dfir.Integrity.EmbeddedSignature.Check(path, LogAnalyzer.UI.Services.AuthenticodeCmsVerifier.Instance),
                    };
                }, codeInsideExecutable);
            LogAnalyzer.Dfir.Integrity.ReleaseSignature.Current = signature;
            if (signature.Verdict != LogAnalyzer.Dfir.Integrity.ReleaseSignatureVerdict.Refused) return;
            // --self-test reports the refusal as a CHECK line and exits non-zero (OnStartup); every other start stops here.
            bool headless = LogAnalyzer.Dfir.Windows.Investigation.SelfTest.IsRequested(Environment.GetCommandLineArgs());
            var refusal = new LogAnalyzer.Dfir.IO.NativeStartupDecision(LogAnalyzer.Dfir.IO.NativeStartupVerdict.Refuse, signature.Message,
                LogAnalyzer.Dfir.Integrity.ReleaseSignature.ExitCode, "LogAnalyzer – semnătura programului", "release-signature");
            var (exit, _) = LogAnalyzer.Dfir.IO.StartupGate.Apply(refusal, headless, new MessageBoxNotifier());
            if (!headless) Environment.Exit(exit);
        }

        /// <summary>
        /// Security audit #5 + independent review #3: the executable (always elevated, requireAdministrator) loads SQLCipher / WPF / QuestPDF native libraries
        /// from its own folder; they must match the SHA-256 manifest EMBEDDED in this assembly at publish (eng/NativeLibraryManifest.targets), and
        /// no other DLL may be there. The embedded manifest is checked whenever it is present, single-file or not; only a Debug build falls back to
        /// the text file next to the exe; a non-Debug build without the embedded manifest never starts elevated (review of the remediations #4).
        /// An elevated process always has its install folder checked (writable only by Administrators / SYSTEM, otherwise refused); a standard
        /// start warns. A Debug build run from bin (no manifest, not elevated) is not checked. The DLL search order is restricted earlier still,
        /// by the module initializer in DllSearchOrder.cs.
        /// </summary>
        private static void VerifyNativeLibrariesOrExit()
        {
            string? embedded = null;
            using (var s = typeof(App).Assembly.GetManifestResourceStream(LogAnalyzer.Dfir.IO.NativeLibraryManifest.ResourceName))
                if (s is not null) using (var r = new System.IO.StreamReader(s)) embedded = r.ReadToEnd();
#pragma warning disable IL3000 // Location is empty exactly when running as a single-file bundle.
            bool singleFile = string.IsNullOrEmpty(typeof(App).Assembly.Location);
            // Framework-dependent publish: this assembly carries the manifest and is the one DLL it cannot list (eng/NativeLibraryManifest.targets).
            var selfFile = singleFile ? null : System.IO.Path.GetFileName(typeof(App).Assembly.Location);
#pragma warning restore IL3000
#if DEBUG
            const bool debugBuild = true;
#else
            const bool debugBuild = false;
#endif
            bool elevated;
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                elevated = new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            var dir = AppContext.BaseDirectory;
            // Review of the remediations #4: one decision for libraries and folder; an elevated process always has its install folder checked,
            // and a non-Debug build without the embedded manifest never starts elevated.
            var decision = LogAnalyzer.Dfir.IO.NativeLibraryManifest.DecideStartup(dir, embedded, debugBuild, singleFile, elevated,
                () => LogAnalyzer.Dfir.Auth.AuthStoreProtection.CheckDirectory(dir), singleFile ? null : selfFile);
            // Headless (--self-test, --self-test-out): never a modal. The checks become CHECK lines in the self-test report.
            var cmd = Environment.GetCommandLineArgs();
            bool headless = LogAnalyzer.Dfir.Windows.Investigation.SelfTest.IsRequested(cmd)
                || LogAnalyzer.Dfir.Windows.Investigation.SelfTest.OutputPath(cmd) is not null;
            var (exit, lines) = LogAnalyzer.Dfir.IO.StartupGate.Apply(decision, headless, new MessageBoxNotifier());
            if (headless) { HeadlessStartupLines = lines; HeadlessStartupExit = exit; }
            else if (exit != 0) Environment.Exit(exit);
            else if (decision.Verdict == LogAnalyzer.Dfir.IO.NativeStartupVerdict.Warn)
                StartupLog.Append(StartupLog.PathIn(StartupLog.EnsureDirectory(), "startup_debug.log"), "Startup warning: " + StartupLog.Redact(decision.Message) + "\n");
        }

        private static IReadOnlyList<string>? HeadlessStartupLines;   // no initializer: a static initializer would run before the regex default (RegexDefaultAtStartupTests)
        private static int HeadlessStartupExit;

        private sealed class MessageBoxNotifier : LogAnalyzer.Dfir.IO.IStartupNotifier
        {
            public void Refuse(LogAnalyzer.Dfir.IO.NativeStartupDecision d) => NativeMessageBox(IntPtr.Zero, d.Message, d.Caption, 0x10 /* MB_ICONERROR */);
            public void Warn(LogAnalyzer.Dfir.IO.NativeStartupDecision d)
            {
                // Release warns with a modal box (standard user, writable folder); a Debug build only logs and shows the Home banner.
#if !DEBUG
                NativeMessageBox(IntPtr.Zero, d.Message, d.Caption, 0x30 /* MB_ICONWARNING */);
#endif
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int NativeMessageBox(IntPtr owner, string text, string caption, uint type);

        private static void OnGridRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.Handled || sender is not System.Windows.Controls.DataGridRow { Item: { } item } row) return;
            if (item == System.Windows.Data.CollectionView.NewItemPlaceholder) return;
            if (System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(row) is not System.Windows.Controls.DataGrid grid) return;
            // Grids with their own double-click command, alerts (opened on selection) and the detail window's own grids are left alone.
            if (grid.InputBindings.OfType<System.Windows.Input.MouseBinding>().Any(b => b.MouseAction == System.Windows.Input.MouseAction.LeftDoubleClick)) return;
            if (item is LogAnalyzer.Core.Models.DetectedIssue || Window.GetWindow(grid) is GenericDetailWindow) return;
            // a table that can be written: the double click edits the cell, as in a spreadsheet (tester T6-11)
            if (!grid.IsReadOnly) return;
            e.Handled = true;
            // a finding of the case has its sheet on the page, under the table: the window with every field is for rows without one
            if (item is LogAnalyzer.Dfir.Model.Finding finding && InvestigationView.Around(grid) is { } page) page.ShowSheetOf(finding);
            else GenericDetailWindow.ShowFor(item);
        }

        // Composition (services, explainers, provider) lives in AppComposition so tests never touch this type and never run its static constructor.
        private static IServiceProvider? ServiceProvider { get => AppComposition.ServiceProvider; set => AppComposition.ServiceProvider = value; }

        /// <summary>
        /// First run creates the primary administrator; after an offline password recovery a new password is set; otherwise the normal sign-in. A list of
        /// accounts that is there and cannot be used stops the start: nothing is created over it.
        /// </summary>
        private static bool SignInBeforeMainWindow(string? debugLogPath)
        {
            var state = AuthApp.Service.SetupState;
            Step(debugLogPath, $"Auth setup state: {state}\n");
            if (state == LogAnalyzer.Dfir.Auth.AuthSetupState.AccountsUnreadable)
            {
                MessageBox.Show(AuthApp.AccountsUnreadableMessage(AuthApp.Service.AccountsProblem, AuthApp.Service.AccountsPath),
                    "LogAnalyzer – lista conturilor", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            var mode = state switch
            {
                LogAnalyzer.Dfir.Auth.AuthSetupState.FirstRun => SignInWindowMode.FirstRun,
                LogAnalyzer.Dfir.Auth.AuthSetupState.PasswordRecovery => SignInWindowMode.Recovery,
                _ => SignInWindowMode.SignIn,
            };
            var window = new SignInWindow(mode);
            if (window.ShowDialog() != true || window.Session is null) return false;
            AuthApp.SetSession(window.Session);
            return true;
        }

        // Startup timing (owner 2026-10-11: "the other app feels faster"): every step of startup_debug.log carries the milliseconds since start,
        // so slow steps are measured, not guessed. The sign-in and licence dialogs show as gaps that are the user's time, not the application's.
        private static readonly System.Diagnostics.Stopwatch StartupClock = System.Diagnostics.Stopwatch.StartNew();
        // Security audit #15: the log lives in %LOCALAPPDATA%\LogAnalyzer\logs and every line is redacted (StartupLog).
        private static void Step(string? path, string message) => StartupLog.Append(path, $"{StartupClock.ElapsedMilliseconds,7} ms  {message}");

        protected override void OnStartup(StartupEventArgs e)
        {
            // `--self-test`: prove the published executable runs on a bare machine, then exit without opening any window.
            if (LogAnalyzer.Dfir.Windows.Investigation.SelfTest.IsRequested(e.Args))
            {
                var signature = LogAnalyzer.Dfir.Integrity.ReleaseSignature.Current!;   // set by the static constructor
                var refused = signature.Verdict == LogAnalyzer.Dfir.Integrity.ReleaseSignatureVerdict.Refused;
                string[] lines = [LogAnalyzer.Dfir.Integrity.ReleaseSignature.CheckLine(signature), .. HeadlessStartupLines ?? []];
                Environment.Exit(LogAnalyzer.Dfir.Windows.Investigation.SelfTest.Execute(e.Args, AppContext.BaseDirectory, lines,
                    refused ? LogAnalyzer.Dfir.Integrity.ReleaseSignature.ExitCode : HeadlessStartupExit));
            }
            // A refusal recorded by a headless start (--self-test-out without --self-test) must not fall through to a normal start.
            if (HeadlessStartupExit != 0) Environment.Exit(HeadlessStartupExit);

            // One running copy for one data folder: a second start brings the first one to the front and ends here, before it touches the log, the folders or the working database.
            if (!OneCopy.Take()) Environment.Exit(0);

            // Security audit #15: per-user log folder, never the (shared) folder of the executable; null when it cannot be created (no log).
            var logDir = StartupLog.EnsureDirectory();
            string? debugLogPath = StartupLog.PathIn(logDir, "startup_debug.log");
            string? crashLogPath = StartupLog.PathIn(logDir, "startup_crash.log");

            SplashWindow? splash = null;
            try
            {
                StartupLog.Append(debugLogPath, "OnStartup starting...\n", reset: true);
                base.OnStartup(e);
                if (!LogAnalyzer.UI.Services.RomanianMessageBox.Install())                             // Da / Nu / Anulare on an English Windows
                    Step(debugLogPath, "Message box hook not installed: confirmation buttons stay in the language of Windows.\n");

                // Security audit #15: known, recoverable failures are reported and the application continues; anything else is logged and
                // the application closes (fail closed) instead of running on in an unknown state.
                this.DispatcherUnhandledException += (sender, args) =>
                {
                    var decision = StartupLog.Classify(args.Exception);
                    Step(debugLogPath, $"Dispatcher unhandled exception ({decision}): {args.Exception}\n");
                    args.Handled = true;
                    if (decision == UnhandledDecision.ContinueWithMessage)
                    {
                        MessageBox.Show($"Operația nu a putut fi finalizată:\n{StartupLog.Redact(ErrorText.Of(args.Exception))}\n\nAplicația continuă; repetați operația după ce cauza este înlăturată.",
                            "LogAnalyzer", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    try { MessageBox.Show(StartupLog.CloseMessage, "LogAnalyzer – eroare internă", MessageBoxButton.OK, MessageBoxImage.Error); }
                    finally { Shutdown(2); }
                };

                // 1a. Before ANYTHING is read from or written under %ProgramData%\LogAnalyzer (the signed policy, the data packs, the sealed audit, …): content planted by a standard user
                // is never used silently. What stands above this line does not touch that folder (DataRootGuardTests lists it). There is no main window yet: closing the question ends
                // nothing by itself.
                this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                if (!LogAnalyzer.UI.Services.DataRootStartup.Run())
                {
                    Step(debugLogPath, "Data folder not accepted; shutting down.\n");
                    this.Shutdown();
                    return;
                }

                LogAnalyzer.UI.Services.LiveCase.ScopePrompt = LogAnalyzer.UI.Views.ScopeDialog.Ask;   // owner decision 28
                LogAnalyzer.UI.Services.DataPackTrust.Apply();                                         // keys for offline detection data packs
                if (LogAnalyzer.UI.Services.StartupNotices.Initialize() is { Length: > 0 } runtimeNotice) Step(debugLogPath, runtimeNotice + "\n");   // B10: non-blocking banner in the main window

                // Operating mode: decided by the edition. The unclassified edition takes it only from the signed policy
                // (fail closed to AirGapped); --mode= and LogAnalyzer.mode are ignored. The classified edition is always AirGapped.
                // Posture of this executable: fixed at compile time by the edition, before anything else reads it.
                LogAnalyzer.Core.Services.Edition.StationPostureContext.Initialize(EditionComposition.Posture);
                var startup = EditionComposition.DecideStartup(e.Args, AppDomain.CurrentDomain.BaseDirectory);
                var decision = startup.Mode;
                AppModeContext.Initialize(decision);
                // Station role (WP18): from the same signed policy; CONTROL unless the policy says CSIRT. Never from the operator.
                LogAnalyzer.Core.Services.Edition.StationRoleContext.Initialize(startup.Role);
                Step(debugLogPath,
                    $"Mode: {decision.Mode} (override: {decision.IsOverride}) — {decision.Reason}\n" +
                    $"Connectivity: {decision.Snapshot.State} via {decision.Snapshot.Source}: {string.Join("; ", decision.Snapshot.Details)}\n" +
                    $"Station role: {startup.Role.EffectiveRole} — {startup.Role.Summary}\n");

                // Double-click on a row of ANY grid opens the full detail of that item (event, artifact, incident…); not in a table that can be written.
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.DataGridRow), System.Windows.Controls.Control.MouseDoubleClickEvent,
                    new System.Windows.Input.MouseButtonEventHandler(OnGridRowDoubleClick));
                // Lab 2026-11-10: a row whose item has no text of its own was announced as its class name ("System.Data.DataRowView").
                LogAnalyzer.UI.Services.GridRowNames.Register();
                // Evaluation 2026-11-05: the calendar button of every date field was announced in English ("Show Calendar", the WPF default).
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.DatePicker), FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((s, _) => LogAnalyzer.UI.Services.DatePickerNames.Apply((System.Windows.Controls.DatePicker)s)));
                AppComposition.RegisterMeaningExplainers();

                var services = AppComposition.BuildServices();

                Step(debugLogPath, "Building ServiceProvider...\n");
                ServiceProvider = services.BuildServiceProvider();
                Step(debugLogPath, "ServiceProvider built. Initializing Database...\n");

                var auditLog = ServiceProvider.GetRequiredService<AuditLogService>();
                auditLog.LogAction("station.role", LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.Summary);
                if (!StartupDatabase.Open(ServiceProvider.GetRequiredService<IDatabaseService>(), StartupDatabase.Ask, reason => auditLog.LogAction("database.set_aside", reason)))
                {
                    Step(debugLogPath, "Working database unreadable and not replaced; shutting down.\n");
                    this.Shutdown();
                    return;
                }
                Step(debugLogPath, "Database initialized.\n");

                this.ShutdownMode = ShutdownMode.OnMainWindowClose;

                Step(debugLogPath, "Showing SplashWindow...\n");
                splash = new SplashWindow();
                splash.Show();
                Step(debugLogPath, "SplashWindow shown.\n");

                // 1b. Review of PR #290: the first start is recorded in the application's audit chain BEFORE licence activation, so the runs of a normal
                // deployment (start, read the Hardware ID, wait for the licence, configure) are inside the chain and never read as "history lost".
                try { if (LogAnalyzer.Dfir.Case.AppInstallDate.RecordFirstStart()) Step(debugLogPath, "First start recorded in the application audit chain.\n"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Step(debugLogPath, $"First start not recorded: {ex.GetType().Name}\n"); }

                // 2. Verificăm licența
                var licenseService = ServiceProvider.GetRequiredService<LogAnalyzer.Core.Services.LicenseService>();
                // The expiry is measured against max(clock, the time recorded for this licence in the sealed auth audit), read here BEFORE the licence check (read-only: no
                // write, no AuthApp needed), so a clock set back past the expiry still gets the read-only start, the banner and the audit line.
                var licenseTime = new LogAnalyzer.UI.Services.LicenseTimeMemory(System.IO.Path.Combine(LogAnalyzer.Dfir.Auth.AuthService.DefaultDir, LogAnalyzer.Dfir.Auth.AuthService.AuditFileName));
                licenseService.UseTimeMemory(licenseTime);
                Step(debugLogPath, $"Verifying license... (IsActivated: {licenseService.IsActivated()}{(licenseTime.ReadError is { } unread ? $", recorded time not read: {unread}" : "")})\n");
                // Planner #9 item 6: the licence gate of the operations reads the licence verified here (a process that never calls Configure has no licence regime).
                LogAnalyzer.Core.Services.LicenseGate.Configure(licenseService);
                // An EXPIRED licence that is otherwise valid (trusted signature, product, this PC, this module) starts the application READ-ONLY instead of closing it: cases are kept for years
                // and must stay readable. Every other failure (bad signature, wrong module / hardware, malformed, missing) still goes to the activation window and then shuts down.
                if (!licenseService.IsActivated())
                {
                    Step(debugLogPath, "License is not activated. Showing ActivationWindow...\n");
                    var activationWindow = ServiceProvider.GetRequiredService<ActivationWindow>();
                    // An expired but otherwise valid licence: the window also offers „Continuă în mod doar citire”, so renewal stays possible here.
                    if (licenseService.ExpiredClaims is { } expiredNow) activationWindow.OfferReadOnly(expiredNow.ExpiresUtcDate, licenseService.ClockBehindFloor);
                    bool? activated = activationWindow.ShowDialog();
                    var continueReadOnly = activated != true && activationWindow.ReadOnlyChosen && licenseService.ExpiredClaims is not null;
                    Step(debugLogPath, $"ActivationWindow ShowDialog returned: {activated}\n");
                    if (activated != true && !continueReadOnly)
                    {
                        Step(debugLogPath, "Shutdown called due to license failure.\n");
                        splash.Close();
                        this.Shutdown();
                        return;
                    }
                }

                // 2b. Autentificare (decizia 33): card + PIN pentru utilizatori; cont + parolă numai pentru administratorul principal.
                splash.Hide();
                AuthApp.Initialize();
                LogAnalyzer.UI.Services.DataRootStartup.RecordAudit();
                // The audit is open: what the station remembers about the licence is written before the licence is used.
                try { licenseTime.Open(AuthApp.Record, licenseService.VerifiedClaims?.LicenseId); }
                catch (InvalidOperationException ex)
                {
                    Step(debugLogPath, "Licence activation not recorded in the auth audit; shutting down.\n");
                    MessageBox.Show(ErrorText.Of(ex) + " Aplicația se închide.", "LogAnalyzer – licență", MessageBoxButton.OK, MessageBoxImage.Error);
                    splash.Close();
                    this.Shutdown();
                    return;
                }
                // Independent review #5: the audit head was sealed but the record of it could not be appended (shown again at sign-in).
                if (AuthApp.Service.SealNotRecorded is { } sealIssue) Step(debugLogPath, $"Auth audit seal not recorded: {sealIssue}\n");
                // Planner #9 item 3: the anti-rollback witness folder was not protected and was moved aside (audited, shown again at sign-in).
                if (AuthApp.Service.WitnessMovedAside is { } moved)
                    Step(debugLogPath, $"Anti-rollback witness folder moved aside: {moved}" + (AuthApp.Service.WitnessMoveNotRecorded is { } wm ? $" (not audited: {wm})" : "") + "\n");
                // Planner #9 item 6: every refusal of the licence gate and the read-only start are facts of the sealed audit (ids and dates only).
                LogAnalyzer.Core.Services.LicenseGate.Refusal = (capability, reason) => AuthApp.Record("licence.refused", $"capability={capability}; reason={reason}");
                if (licenseService.ExpiredClaims is { } readOnly)
                {
                    Step(debugLogPath, $"License expired {readOnly.ExpiresUtcDate:yyyy-MM-dd}: starting READ-ONLY.\n");
                    AuthApp.Record("licence.read_only_start", $"expired={readOnly.ExpiresUtcDate:yyyy-MM-dd}; licence_id={readOnly.LicenseId}; module={readOnly.Module}");
                }
                // Security audit #18: the accepted signed policy's version goes into the hash-chained auth audit (anti-rollback mark).
                if (startup.PolicyVersion > 0)
                {
                    try { if (AuthApp.Service.RecordEditionPolicyVersion(startup.PolicyVersion)) Step(debugLogPath, $"Edition policy version {startup.PolicyVersion} recorded in the auth audit.\n"); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Step(debugLogPath, $"Edition policy version not recorded in the auth audit: {ex.GetType().Name}\n"); }
                }
                // The application's own time memory: compare the clock with the last recorded time BEFORE sign-in writes its own entries,
                // then record "clock.seen" in the chained auth audit.
                if (!LogAnalyzer.Core.Services.LicenseGate.IsConfigured) throw new InvalidOperationException("LicenseGate is not configured at start-up.");   // fail closed: never run the operations without the licence regime
                try
                {
                    var clock = LogAnalyzer.Dfir.Case.ClockMemory.Startup(AuthApp.Service.AuditPath, DateTimeOffset.UtcNow, LogAnalyzer.Dfir.Windows.Audit.StationFactCollector.ReadInstallDate());
                    Step(debugLogPath, $"Clock memory: {clock.State} — {clock.Message}\n");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Step(debugLogPath, $"Clock memory unavailable: {ex.Message}\n"); }
                var signedIn = SignInBeforeMainWindow(debugLogPath);
                if (!signedIn)
                {
                    Step(debugLogPath, "Sign-in cancelled; shutting down.\n");
                    splash.Close();
                    this.Shutdown();
                    return;
                }
                splash.Show();
                // The auth audit records on which station role this session was opened (WP18).
                if (AuthApp.Session is { } openedSession)
                    AuthApp.Service.AuditSessionContext(openedSession, LogAnalyzer.Core.Services.Edition.StationRoleContext.Current.Summary);

                // 3. Afișăm fereastra principală
                Step(debugLogPath, "Resolving MainWindow...\n");
                var mainWindow = ServiceProvider.GetRequiredService<MainWindow>();
                this.MainWindow = mainWindow;
                Step(debugLogPath, "Showing MainWindow...\n");
                mainWindow.ContentRendered += (_, _) => Step(debugLogPath, "MainWindow first frame rendered.\n");
                mainWindow.Show();
                new SessionGuard().Start();                // lock on inactivity / card removal (card sessions only)

                // --tab=<n> opens a given tab at startup (e.g. 13 = "Izolare procese suspecte").
                var tabArg = Array.Find(e.Args, a => a.StartsWith("--tab=", StringComparison.OrdinalIgnoreCase));
                if (tabArg is not null && int.TryParse(tabArg[6..], out var tab) && mainWindow.DataContext is MainViewModel mvm)
                    mvm.OpenTab(tab);   // review of R2b: the start argument goes through the same licence / module gate as every navigation
                Step(debugLogPath, "MainWindow shown. Closing SplashWindow...\n");
                splash.Close();
                Step(debugLogPath, "Startup complete.\n");
            }
            catch (Exception ex)
            {
                StartupLog.Append(crashLogPath, $"CRASH: {ex}", reset: true);
                MessageBox.Show($"Eroare critică la pornire:\n\n{StartupLog.Redact(ErrorText.Of(ex))}\n\nDetaliile tehnice sunt în %LOCALAPPDATA%\\LogAnalyzer\\logs\\startup_crash.log.",
                    "Eroare LogAnalyzer", MessageBoxButton.OK, MessageBoxImage.Error);
                try { splash?.Close(); } catch {}
                this.Shutdown();
            }
        }
    }
}
