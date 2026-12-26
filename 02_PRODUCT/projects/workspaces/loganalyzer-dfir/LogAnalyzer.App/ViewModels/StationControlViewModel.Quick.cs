using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Flow;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// What the Home page needs to run a station control in one click and to offer the three follow-ups in the same panel (usability 2026-10-16).
    /// Implemented by <see cref="StationControlViewModel"/>; tests give a fake.
    /// </summary>
    public interface IStationQuickControl : INotifyPropertyChanged
    {
        bool IsBusy { get; }
        string Status { get; }
        /// <summary>The status line the home page shows: the wizard's step hints name the wizard's buttons („Înainte”), which the home page does not have.</summary>
        string HomeStatus => Status;
        string Summary { get; }
        bool HasResult { get; }
        string AnchorLine { get; }
        /// <summary>The period the one-click control will check, in words, shown before it runs (review of PR #298).</summary>
        string PlannedPeriod { get; }
        /// <summary>The results of the last control as chips (CONFORM 12, NECONFORM 2…): each word has its explanation as tooltip.</summary>
        System.Collections.Generic.IReadOnlyList<StatusCount> ResultCounts { get; }
        /// <summary>The anchor code typed from the previous proces-verbal (empty at the first control).</summary>
        string PreviousAnchorCode { get; set; }
        /// <summary>Runs the control with the defaults: since the last anchored control, or the last 90 days when there is none.</summary>
        Task RunQuickAsync();
        /// <summary>Saves the report in the case (once) and opens it.</summary>
        void OpenReport();
        /// <summary>The officer signs the report with the card (the PIN is asked by Windows).</summary>
        void SignAsOfficer();
        /// <summary>Report and log copy for the CD-R in one folder (the folder used last time, confirmed every time).</summary>
        void ExportForOfficer();
        /// <summary>The media history, signed with the officer's card (#297): the only way it goes to the officer.</summary>
        void ExportSignedMediaHistory();
        /// <summary>A non-conformity still lacks its measure, responsible or deadline (the report cannot be made yet).</summary>
        bool HasMissingMeasures => false;
        /// <summary>Brings the table of measures into view on the control page.</summary>
        void ShowMissingMeasures() { }
    }

    /// <summary>One result chip: the result word as printed (CONFORM, DE VERIFICAT…) and how many checks have it.</summary>
    public sealed record StatusCount(string Label, int Count, string Tone = "Muted")
    {
        /// <summary>Colour tone of a result word, matching the PDF tiles: NECONFORM red, DE VERIFICAT orange, CONFORM green, the rest muted.</summary>
        public static string ToneOf(ControlStatus s) => s switch
        {
            ControlStatus.Neconform => "Critical",
            ControlStatus.DeVerificat => "Warning",
            ControlStatus.Conform => "Success",
            _ => "Muted",
        };
    }

    public partial class StationControlViewModel : IStationQuickControl
    {
        /// <summary>The home page's own hint, in place of a wizard hint (2026-10-22 round 2: the home page said „Apăsați „Înainte”” and has no such button).</summary>
        public const string HomeHint = "Apăsați „Pornește controlul” ca să verificați stația. Controlul doar citește; nu modifică stația.";

        /// <inheritdoc cref="IStationQuickControl.HomeStatus"/>
        public string HomeStatus => Array.IndexOf(FlowHints, Status) >= 0 || Status.Contains("„Înainte”", StringComparison.Ordinal) ? ""   // the sentence under the main button already says what happens (2026-10-23 round 4)
            : (SaidBesideButton && Status != _saidToHome ? FinishedLine : Status).Replace(DoubleClickHint, "", StringComparison.Ordinal);   // Home has no rows to click (2026-10-22 PC walkthrough)

        /// <summary>The hint appended to the result line; only the Control stație page has the grid it refers to.</summary>
        public const string DoubleClickHint = " Un clic pe un rând îi arată detaliile.";

        /// <summary>What the finished control said about itself: it stays under the title of the result whatever the buttons answer afterwards (T10-30). Empty without a control.</summary>
        [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _finishedLine = "";

        /// <summary>The last message, under the sentence of the control; empty while it is that sentence, or is said beside the button that gave it.</summary>
        public string ResultMessage => Status == FinishedLine || SaidBesideButton ? "" : Status;

        private bool SaidBesideButton => Status.Length > 0 && (Status == ReportAnswer || Status == OfficerAnswer);

        /// <summary>The answer to a button pressed on Acasă, said there too; what a button of the control page answered is said only beside it.</summary>
        private string _saidToHome = "";

        private void AskedFromHome(Action work)
        {
            work();
            _saidToHome = Status;
            OnPropertyChanged(nameof(HomeStatus));
        }

        private void HookMessages() => PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(Status) or nameof(FinishedLine) or nameof(ReportAnswer) or nameof(OfficerAnswer))) return;
            OnPropertyChanged(nameof(HomeStatus));
            OnPropertyChanged(nameof(ResultMessage));
        };

        /// <summary>The automatic checks by result, worst first; „NU SE APLICĂ” only when there is one.</summary>
        private static System.Collections.Generic.List<StatusCount> AutomaticCounts(ControlReport report) =>
            new[] { ControlStatus.Neconform, ControlStatus.DeVerificat, ControlStatus.Nedeterminat, ControlStatus.Conform, ControlStatus.NuSeAplica }
                .Select(st => new StatusCount(ControlReportPdf.StatusText(st), report.Count(st), StatusCount.ToneOf(st))).Where(c => c.Count > 0 || c.Label != ControlReportPdf.StatusText(ControlStatus.NuSeAplica)).ToList();

        /// <summary>
        /// The result chips of the last control, worst first; empty before the first control. The answers „NU” of the person are in the title of the result and in the report beside
        /// the automatic checks, so they are counted here too, apart (R18B-10: „ATENȚIE” in the title, 0 NECONFORM on Acasă).
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<StatusCount> ResultCounts
        {
            get
            {
                if (_report is null) return [];
                var counts = AutomaticCounts(_report);
                if (SaidExpired) counts.Insert(1, new StatusCount("Acreditare expirată, după declarația dumneavoastră", 1, "Critical"));
                if (SaidNo > 0) counts.Insert(1, new StatusCount("Răspunsuri „NU” ale dumneavoastră", SaidNo, "Critical"));
                return counts;
            }
        }

        /// <summary>The questions the person who controls answered „NU”.</summary>
        private int SaidNo => ManualItems.Count(m => m.Answer == ManualAnswer.No);
        /// <summary>The accreditation answered „Da” had expired on the day of the control: a problem like a „NU”, told as what it is.</summary>
        private bool SaidExpired => AccreditationDate.ExpiredIn(ManualItems.Select(m => m.ToResult()), ControlDay) is not null;
        private static string AutomaticChecks(ControlReport report) => RoText.CountFem(report.Checks.Count, "verificare automată", "verificări automate");

        /// <summary>The same numbers in one line, above the list of checks: „95 de verificări automate: NECONFORM 2 · …; 1 răspuns „NU” al dumneavoastră”.</summary>
        private string SummaryText() => _report is null ? ""
            : $"{AutomaticChecks(_report)}: " + string.Join(" · ", AutomaticCounts(_report).Select(c => $"{c.Label} {c.Count}")) + (SaidNo > 0 ? "; " + RoText.Count(SaidNo, "răspuns „NU” al dumneavoastră", "răspunsuri „NU” ale dumneavoastră") : "")
              + (SaidExpired ? "; acreditarea declarată de dumneavoastră a expirat" : "");

        partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(ResultCounts));

        /// <summary>
        /// „Pornește controlul” (Home): the guided flow with its defaults, without the three „Înainte” clicks. The case scope is still asked when it is missing
        /// (it is the authorisation of the control), the period is „de la ultimul control” (90 days when there is none) and the procedures are the profile's.
        /// </summary>
        public async Task RunQuickAsync()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ControlStation, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (IsBusy) return;
            _flow.Restart(); DiscardControl();
            if (!LiveCase.EnsureScopeAtStart() && LiveCase.ScopePrompt is not null) Status = ScopeNotCompleted;
            ScopeAsked();   // one click skips step 4, where the marking field is: the report carries the proposal, said on the page
            if (PeriodChoice == ControlPeriodChoice.Custom && CustomDays <= 0) PeriodChoice = ControlPeriodChoice.SinceLastControl;
            // the confirmed scope (the order) says the period, unless one was chosen by hand
            if ((_scopeFirstDay is not null || PeriodChoice == ControlPeriodChoice.SinceLastControl) && LiveCase.ScopeConfirmedThisSession) OfferScopePeriod(LiveCase.CurrentScope, DateTimeOffset.UtcNow);
            LoadProfileSections();
            // step through the flow with its validations (the period is computed by ValidatePeriod), stopping at the first refusal
            while (!_flow.Completed)
                if (!_flow.Next()) { RaiseFlow(); Status = "Controlul nu a pornit: " + _flow.LastError; return; }
            RaiseFlow();
            // review of PR #298: „de la ultimul control” is taken from the paper anchor code or the sealed audit, never from the case folder
            if (PeriodChoice == ControlPeriodChoice.SinceLastControl)
            {
                var plan = QuickPlan();
                PeriodDays = plan.Days; PeriodNote = plan.Basis;
            }
            await Run();
            BuildResult();
            RaiseFlow();
            OnPropertyChanged(nameof(AnchorLine));
        }

        partial void OnCustomDaysChanged(int value) { _scopeFirstDay = null; OnPropertyChanged(nameof(PlannedPeriod)); }

        private ControlPeriodPlan QuickPlan() => ControlPeriodStart.From(AuditLogPath(), PreviousAnchorCode, DateTimeOffset.UtcNow);

        /// <summary>
        /// „Perioada controlului: …” — what „Pornește controlul” will check, recomputed when the paper code or the chosen period changes. The marking of the report is said in the same
        /// place, before and after the control: one click passes over the step where its field is.
        /// </summary>
        public string PlannedPeriod
        {
            get
            {
                if (!_onlyMarkingChanged || _periodText.Length == 0)
                    _periodText = (_scopeFirstDay ?? (PeriodChoice == ControlPeriodChoice.SinceLastControl ? ConfirmedScopeFirstDay() : null)) is { } first
                        ? "Perioada controlului: " + ScopePeriodText(first)["Perioada din scopul cazului: ".Length..] + " (din scopul cazului)."
                        : PeriodChoice == ControlPeriodChoice.SinceLastControl
                        ? "Perioada controlului: " + QuickPlan().Basis + "."
                        : $"Perioada controlului: {ControlPeriods.Label(PeriodChoice)}" + (PeriodChoice == ControlPeriodChoice.Custom ? $" ({CustomDays} zile)" : "") + ", aleasă pe pagina „Control stație”.";
                return _periodText + EndedOrderNote(LiveCase.ScopeConfirmedThisSession ? LiveCase.CurrentScope : null, DateTimeOffset.UtcNow) + " " + ReportMarkingLine;
            }
        }
        private string _periodText = "";

        /// <summary>An order whose period ended before today is said, never used or dropped silently: a control reads until now.</summary>
        internal static string EndedOrderNote(LogAnalyzer.Dfir.Model.CaseScope? scope, DateTimeOffset nowUtc)
        {
            if (scope?.PeriodToUtc is not { } to) return "";
            var last = DateOnly.FromDateTime(to.UtcDateTime);
            return last >= LogAnalyzer.Dfir.Language.StationClock.Day(nowUtc) ? "" : $" Atenție: perioada ordinului s-a încheiat la {last.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)}; controlul nu se oprește la acea zi, ci citește până azi. Dacă ordinul a fost prelungit sau înlocuit, apăsați „Schimbă scopul…”.";
        }

        /// <summary>The first day „Pornește controlul” will read from when the confirmed scope has a period that covers today; null otherwise.</summary>
        private static DateOnly? ConfirmedScopeFirstDay()
        {
            if (!LiveCase.ScopeConfirmedThisSession || LiveCase.CurrentScope is not { PeriodFromUtc: { } from, PeriodToUtc: { } to }) return null;
            DateOnly first = DateOnly.FromDateTime(from.UtcDateTime), today = LogAnalyzer.Dfir.Language.StationClock.Day(DateTimeOffset.UtcNow);
            return first <= today && DateOnly.FromDateTime(to.UtcDateTime) >= today ? first : null;
        }
        /// <summary>True while a letter of the marking is being told to the page: the period did not change, and working it out reads the whole audit.</summary>
        private bool _onlyMarkingChanged;

        void IStationQuickControl.OpenReport() => AskedFromHome(OpenReport);
        void IStationQuickControl.SignAsOfficer() => AskedFromHome(SignAsOfficer);
        void IStationQuickControl.ExportForOfficer() => AskedFromHome(ExportForOfficer);
        void IStationQuickControl.ExportSignedMediaHistory() => AskedFromHome(ExportMediaHistory);

        /// <summary>„Raportul controlului (PDF)” on Acasă: the report of this control, saved in the case the first time, then opened (no dialog).</summary>
        private void OpenReport()
        {
            if (_report is null) { Status = "Rulați întâi controlul."; return; }
            var pdf = SavedReport();
            if (pdf is not null) OpenFile(pdf);
        }

        /// <summary>The signed copies of this version of the report only („…_2_semnat….pdf” belongs to version 2, not to the first).</summary>
        internal static System.Collections.Generic.List<string> SignedReportsOf(string pdf)
        {
            var stem = Path.GetFileNameWithoutExtension(pdf);
            var own = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(stem) + @"(?!_\d+(_|\.|-| )).*semnat.*\.pdf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return Directory.EnumerateFiles(Path.GetDirectoryName(pdf)!, stem + "*semnat*.pdf").Where(f => own.IsMatch(Path.GetFileName(f))).ToList();
        }

        /// <summary>The answer to the destination confirmation of „Exportă pentru ofițer”.</summary>
        public enum ExportDestinationAnswer { Export, ChooseAnother, Cancel }

        /// <summary>
        /// Shows the destination folder and the files that will be written and asks once (review of PR #298: Ctrl+E must not write classified-related data
        /// without one look at where it goes). Replaceable by tests.
        /// </summary>
        internal static Func<string, System.Collections.Generic.IReadOnlyList<string>, ExportDestinationAnswer> ConfirmExportDestination { get; set; } = (folder, files) =>
            System.Windows.MessageBox.Show(
                $"Exportul pentru ofițerul de securitate se scrie în:{Environment.NewLine}{folder}{Environment.NewLine}{Environment.NewLine}Fișierele:{Environment.NewLine}" +
                string.Join(Environment.NewLine, files.Select(f => "• " + f)) + Environment.NewLine + Environment.NewLine +
                "Da = Exportă aici · Nu = alege alt folder · Anulare = renunță",
                "Exportă pentru ofițer", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question) switch
            {
                System.Windows.MessageBoxResult.Yes => ExportDestinationAnswer.Export,
                System.Windows.MessageBoxResult.No => ExportDestinationAnswer.ChooseAnother,
                _ => ExportDestinationAnswer.Cancel,
            };

        /// <summary>
        /// „Exportă pentru ofițer”: the report (and the signed report), the copy of the application's log for the CD-R and the station's media history in a new
        /// folder under the folder used last time. Review of PR #298: the destination and the file list are confirmed once every time (also on Ctrl+E), and the
        /// whole bundle goes through <see cref="ExportAudit.RunBundle"/> — the intent lists every file before anything is written (refused as a whole when it
        /// cannot be written) and every written file is recorded with its SHA-256.
        /// </summary>
        [RelayCommand]
        private void ExportForOfficer() => AnswerBeside(officer: false, ExportForOfficerNow);

        private void ExportForOfficerNow()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (_report is null) { Status = "Rulați întâi controlul."; return; }
            var root = OfficerExportRoot(false);
            if (root is null) return;
            var pdf = SavedReport();
            if (pdf is null) return;
            var now = DateTimeOffset.UtcNow;
            var log = AuditLogPath();
            var signedReports = SignedReportsOf(pdf);
            var planned = new System.Collections.Generic.List<string> { Path.GetFileName(pdf) + " — raportul de control" + (signedReports.Count == 0 ? ", încă nesemnat de ofițer" : "") };
            if (File.Exists(LogAnalyzer.Dfir.Reporting.ReportSignature.SigPath(pdf))) planned.Add(Path.GetFileName(LogAnalyzer.Dfir.Reporting.ReportSignature.SigPath(pdf)) + " — semnătura fișierului de mai sus, făcută cu cheia de semnare configurată în aplicație");
            planned.AddRange(signedReports.Select(f => Path.GetFileName(f) + " — raportul semnat de ofițer"));
            var stigFile = StigChecklist.FileName(_report.Facts.Host, now);
            planned.Add(stigFile + " — lista de verificare STIG (Windows 11 V2R3) pentru STIG Viewer");
            if (log is not null) planned.Add(AuditAnchor.ExportFolderName(now) + " — copia jurnalului aplicației, pentru CD-R");
            planned.Add(OfficerExport.ReadmeFile + " — ce conține folderul");
            while (true)
            {
                var answer = ConfirmExportDestination(Path.Combine(root, OfficerExport.FolderName(_report.Facts.Host, now)), planned);
                if (answer == ExportDestinationAnswer.Cancel) { Status = "Exportul pentru ofițer a fost anulat; nu s-a scris nimic."; return; }
                if (answer == ExportDestinationAnswer.Export) break;
                root = OfficerExportRoot(true);
                if (root is null) { Status = "Exportul pentru ofițer a fost anulat; nu s-a scris nimic."; return; }
            }
            var dest = Path.Combine(root, OfficerExport.FolderName(_report.Facts.Host, now));
            var report = _report;
            var facts = _report.Facts;
            string anchorLine = AnchorLine;
            AnchorExport? anchorCopy = null;
            try
            {
                var refused = ExportAudit.RunBundle(ExportAudit.LiveCaseId, "pentru-ofiter", dest, planned, () =>
                {
                    Directory.CreateDirectory(dest);
                    CopyWithSignature(pdf, Path.Combine(dest, Path.GetFileName(pdf)));
                    foreach (var signed in signedReports) File.Copy(signed, Path.Combine(dest, Path.GetFileName(signed)), overwrite: true);
                    File.WriteAllText(Path.Combine(dest, stigFile), StigChecklist.Build(report, now), new System.Text.UTF8Encoding(false));
                    if (log is not null) { anchorCopy = AuditAnchor.Export(log, dest, Environment.MachineName, now); anchorLine = anchorCopy.Anchor.Line; }
                    File.WriteAllText(Path.Combine(dest, OfficerExport.ReadmeFile), OfficerExport.Readme(facts.Host, now, planned, anchorLine), new System.Text.UTF8Encoding(false));
                    return Directory.GetFiles(dest, "*", SearchOption.AllDirectories);   // a new folder: everything in it is this export
                });
                if (refused is not null) { Status = "Pentru ofițer nu s-a scris nimic. " + refused; return; }
                if (anchorCopy is { } x) AuthApp.Record(OperationAudit.AnchorExported, OperationAudit.AnchorExportedDetail(x.Anchor.Seq, x.Anchor.Code, x.LogSha256, x.Folder));
                OfficerInfo = $"Exportul pentru ofițer este în {dest}:{Environment.NewLine}" + string.Join(Environment.NewLine, planned.Select(f => "• " + f));
                Status = $"Export pentru ofițer făcut în {dest} (trecut în jurnalul de audit, cu amprenta fiecărui fișier).";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Status = "Exportul pentru ofițer s-a oprit: " + ErrorText.Of(ex)
                    + (Directory.Exists(dest) ? $" Folderul {dest} este incomplet: nu îl predați ofițerului; ștergeți-l și repetați exportul." : " Nu s-a scris nimic.");
            }
        }

        /// <summary>The folder the export goes under: the one used last time, or (none yet, or another one asked for) a new choice; null = given up. Replaceable by tests.</summary>
        internal Func<bool, string?> OfficerExportRoot { get; set; } = another =>
            (another ? null : FolderMemory.Shared.Get(FolderMemory.OfficerExport))
            ?? PickFolder("Alegeți unde se pune exportul pentru ofițerul de securitate (de exemplu stick-ul înrolat sau folderul de ars pe CD-R)", FolderMemory.OfficerExport);

        /// <summary>„Alege alt folder”: forgets the folder of the officer export and asks for a new one now.</summary>
        [RelayCommand]
        private void ChooseOfficerExportFolder()
        {
            var picked = PickFolder("Alegeți unde se pune exportul pentru ofițerul de securitate", FolderMemory.OfficerExport);
            Status = picked is null ? "Folderul exportului nu s-a schimbat." : $"Exporturile pentru ofițer se vor face în {picked}.";
        }

        /// <summary>A folder dialog that starts in the folder used last time for <paramref name="kind"/> and remembers the new choice.</summary>
        internal static string? PickFolder(string title, string kind)
        {
            var dlg = new OpenFolderDialog { Title = title };
            if (FolderMemory.Shared.Get(kind) is { } last) dlg.InitialDirectory = last;
            if (dlg.ShowDialog() != true) return null;
            FolderMemory.Shared.Remember(kind, dlg.FolderName);
            return dlg.FolderName;
        }
    }
}
