using System;
using System.IO;
using System.Windows;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Licence activation (security audit #3): accepts only a licence signed with the offline licence key; says plainly why one is refused.</summary>
    public partial class ActivationWindow : Window
    {
        private readonly LicenseService _licenseService;
        private readonly AuditLogService? _audit;

        public ActivationWindow(LicenseService licenseService, AuditLogService? audit = null)
        {
            InitializeComponent();
            _licenseService = licenseService;
            _audit = audit;
            Closed += (_, _) => _answered = true;
            var posture = LogAnalyzer.Core.Services.Edition.StationPostureContext.Current;
            ModuleText.Text = LogAnalyzer.Core.Services.Edition.ModuleCatalog.DisplayName(posture);
            ModulePurposeText.Text = LogAnalyzer.Core.Services.Edition.ModuleCatalog.Purpose(posture);

            try
            {
                TxtHardwareId.Text = _licenseService.GetHardwareId();
                if (_licenseService.HardwareIdUsesSmbiosUuid)
                {
                    TxtHardwareIdNotice.Text = LicenseService.HardwareIdChangedNotice;
                    TxtHardwareIdNotice.Visibility = Visibility.Visible;
                }
            }
            catch (LogAnalyzer.Core.Services.HardwareIdUnavailableException ex)
            {
                // Independent review #6 + review of the remediations #5: no placeholder id; activation is refused with the exact reason
                // (WMI unreadable, or only empty / placeholder processor and base-board values).
                TxtHardwareId.Text = "";
                ShowError(string.IsNullOrWhiteSpace(ex.Message) ? LicenseService.Explain(LicenseCheck.HardwareIdUnavailable) : ex.Message);
                return;
            }
            if (!_licenseService.HasTrustedKey)
                ShowError(LicenseService.Explain(LicenseCheck.NoTrustedKey));
            else if (_licenseService.ExplainSaved() is { } refusal)
                ShowError(refusal);
        }

        private bool _fromApplication;

        /// <summary>Opened from the running application (renewal): „Ieșire” becomes „Închide” and only closes this window, never the application.</summary>
        public void OpenedFromApplication()
        {
            _fromApplication = true;
            BtnExit.Content = "Închide";
            BtnExit.IsCancel = true;
        }

        /// <summary>True when the window was closed with „Continuă în mod doar citire” (only offered for an expired, otherwise valid licence).</summary>
        public bool ReadOnlyChosen { get; private set; }

        /// <summary>Planner #9 item 6: the licence expired but is otherwise valid; the window still renews it and also offers the read-only start.</summary>
        public void OfferReadOnly(DateTime expired, bool clockBehind = false)
        {
            BtnReadOnly.Visibility = Visibility.Visible;
            var reason = _licenseService.FloorExplanation(_licenseService.ExpiredClaims)
                ?? $"Licența a expirat la {expired:yyyy-MM-dd}" + (clockBehind ? " (ceasul stației este în urmă față de ultima oră înregistrată; expirarea se măsoară față de aceasta)" : "") + ".";
            ShowError(reason + " Activați o licență nouă sau continuați în mod doar citire (cazurile, rapoartele și registrele se pot citi; nu se colectează și nu se scrie nimic).");
        }

        private void ReadOnly_Click(object sender, RoutedEventArgs e)
        {
            if (_answered) return;
            ReadOnlyChosen = true;
            CloseWith(false);
        }

        // The window has given its answer, or is gone. WPF refuses a second DialogResult with an exception, and at the first start that exception ended the application (T6-10).
        private bool _answered;

        private void CloseWith(bool result)
        {
            if (_answered) return;
            _answered = true;
            DialogResult = result;
        }

        /// <summary>The message belongs to this window, which is always on top: without an owner it opened behind it, and the button was pressed again. Until it is answered nothing here can be pressed.</summary>
        private void Tell(string text, string title)
        {
            var page = (UIElement)Content;
            page.IsEnabled = false;
            try { MessageBox.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Information); }
            finally { page.IsEnabled = true; }
        }

        private void CopyHwid_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtHardwareId.Text))
            {
                Clipboard.SetText(TxtHardwareId.Text);
                TxtStatus.Text = "Hardware ID-ul a fost copiat.";
                TxtStatus.Foreground = Application.Current.TryFindResource("SuccessBrush") as System.Windows.Media.Brush;
            }
        }

        /// <summary>Nothing was written yet, so nothing is „not a licence”: what to do is said instead (T10-22).</summary>
        internal const string EmptyBox = "Caseta „Licența” este goală: lipiți în ea licența primită sau folosiți „Importă fișierul de licență…”.";

        private void Activate_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtLicenseKey.Text)) { ShowError(EmptyBox); return; }
            TryActivate(TxtLicenseKey.Text);
        }

        /// <summary>Offline activation, step 1: writes the request file (product, module, hw, UTC date; nothing else). Nothing is sent anywhere.</summary>
        private void SaveRequest_Click(object sender, RoutedEventArgs e)
        {
            var hw = TxtHardwareId.Text;
            if (!LicenseService.IsHardwareId(hw)) { ShowError(LicenseService.Explain(LicenseCheck.HardwareIdUnavailable)); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = LicenseRequest.FileName(hw),
                Filter = "Cerere de licență (*.json)|*.json",
                Title = "Salvează cererea de licență",
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                // review of R2: the hardware fingerprint leaves the station with this file, so it is recorded BEFORE it is written (application log;
                // the sealed chain is opened by the sign-in service only after the licence, so it is not written from here)
                _audit?.LogAction("license.request_saved", $"modul {_licenseService.CompiledModule}, hw {hw}, fișier {dlg.FileName}");
                File.WriteAllText(dlg.FileName, LicenseRequest.Build(hw, _licenseService.CompiledModule, DateTime.UtcNow));
                TxtStatus.Text = "Cererea a fost salvată în " + dlg.FileName + ". Duceți fișierul celui care emite licența.";
                TxtStatus.Foreground = Application.Current.TryFindResource("SuccessBrush") as System.Windows.Media.Brush;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Cererea nu a putut fi scrisă: " + ErrorText.Of(ex)); }
        }

        /// <summary>Offline activation, step 2: reads a .lic / .txt file and validates it exactly as a pasted licence.</summary>
        private void ImportLicense_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Licență (*.lic;*.txt)|*.lic;*.txt", Title = "Importă fișierul de licență" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                if (new FileInfo(dlg.FileName).Length > 32 * 1024) { ShowError(LicenseService.Explain(LicenseCheck.Malformed)); return; }
                var text = File.ReadAllText(dlg.FileName).Trim();
                TxtLicenseKey.Text = text;
                TryActivate(text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Fișierul nu a putut fi citit: " + ErrorText.Of(ex)); }
        }

        private void TryActivate(string input)
        {
            if (_answered || Content is UIElement { IsEnabled: false }) return;   // an activation is already being told, or the window is closing
            if (_licenseService.ValidateAndSaveKey(input, out var result))
            {
                TxtStatus.Text = "";   // the refusal of the attempt before this one is no longer true (T10-22)
                Tell("Licența a fost verificată și activată pentru această stație.", "Activare reușită");
                CloseWith(true);
            }
            else
            {
                ShowError(_licenseService.ExplainRefusal(result));
            }
        }

        private void ShowError(string text)
        {
            TxtStatus.Text = text;
            TxtStatus.Foreground = Application.Current.TryFindResource("CriticalBrush") as System.Windows.Media.Brush;
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            if (_fromApplication) Close();
            else Application.Current.Shutdown();
        }
    }
}
