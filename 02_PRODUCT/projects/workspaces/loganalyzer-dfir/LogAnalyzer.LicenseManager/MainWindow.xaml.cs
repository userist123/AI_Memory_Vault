using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.Core.Services;
using Microsoft.Win32;

namespace LogAnalyzer.LicenseManager;

public partial class MainWindow : Window
{
    // The application shows a 16-hex-digit Hardware ID (LicenseService.GetHardwareId); accept exactly that.
    private static readonly Regex HwidFormat = new("^[0-9A-F]{16}$", RegexOptions.Compiled);

    private readonly LicenseService _license = new(); // hardware id of this PC only; signing uses the chosen offline key
    private readonly LicenseLedger _ledger = new();
    private IssuedLicense? _current;

    public MainWindow()
    {
        InitializeComponent();
        DpCustom.SelectedDate = DateTime.Today.AddYears(1);
        foreach (var box in FeatureBoxes) box.Content = LicenseFeatures.DisplayName((string)box.Tag);
        ApplyModuleDefaults();
        RefreshLedger();
        // B10: a runtime older than .NET 10.0.13 is shown in the status line; the window opens and works either way
        if (LogAnalyzer.Dfir.Reporting.RuntimeGuard.Warning(Environment.Version) is { } runtimeWarning) ShowStatus("Atenție .NET: " + runtimeWarning + ".", ok: false);
    }

    private void UseLocalHwid_Click(object sender, RoutedEventArgs e)
    {
        try { TxtHwid.Text = _license.GetHardwareId(); }
        catch (HardwareIdUnavailableException ex)   // review #6: no placeholder id
        {
            TxtHwid.Text = "";
            MessageBox.Show(ex.Message, "Hardware ID indisponibil", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (string.IsNullOrWhiteSpace(TxtClient.Text)) TxtClient.Text = Environment.MachineName;
    }

    private string SelectedModule => (CmbModule.SelectedItem as ComboBoxItem)?.Content as string ?? LicenseFeatures.ModuleInsula;

    private IEnumerable<CheckBox> FeatureBoxes => PnlFeatures.Children.OfType<CheckBox>();

    /// <summary>Rights pre-filled with the default set of the module; those the module can never carry are unchecked and disabled.</summary>
    private void ApplyModuleDefaults()
    {
        if (PnlFeatures is null) return;
        var choices = LicenseIssue.Choices(SelectedModule);
        foreach (var c in FeatureBoxes)
        {
            var choice = choices.Single(x => x.Id == (string)c.Tag);
            c.IsEnabled = choice.Allowed;
            c.IsChecked = choice.ByDefault;
        }
    }

    private void Module_Changed(object sender, SelectionChangedEventArgs e) => ApplyModuleDefaults();

    /// <summary>Reads a cerere_licenta_*.json from the client and fills in the Hardware ID and the module (strict parse; nothing else is taken from the file).</summary>
    private void LoadRequest_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Cererea de licență a clientului", Filter = "Cerere de licență (*.json)|*.json|Toate fișierele|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dlg.FileName).Length > LicenseRequest.MaxBytes) { ShowStatus("Fișierul nu este o cerere de licență (prea mare).", ok: false); return; }
            if (LicenseRequest.Parse(File.ReadAllText(dlg.FileName)) is not { } req)
            {
                ShowStatus("Fișierul nu este o cerere de licență validă (produs, modul, hw, dată).", ok: false);
                return;
            }
            TxtHwid.Text = req.HardwareId;
            foreach (ComboBoxItem item in CmbModule.Items) if ((string)item.Content == req.Module) CmbModule.SelectedItem = item;
            ApplyModuleDefaults();
            ClearCustomer();   // another request: the previous customer's details and licence must not stay
            ClearIssued();
            ShowStatus($"Cerere încărcată: Hardware ID {req.HardwareId}, modulul {req.Module}. Completați titularul și generați licența.", ok: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowStatus("Fișierul nu poate fi citit: " + ex.Message, ok: false); }
    }

    private void ClearCustomer()
    {
        TxtClient.Text = TxtHolder.Text = TxtNotes.Text = "";
    }

    /// <summary>After a failed or a replaced issue the previous licence can no longer be copied or saved.</summary>
    private void ClearIssued()
    {
        _current = null;
        TxtLicense.Text = "";
        BtnCopy.IsEnabled = BtnSave.IsEnabled = false;
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        ClearIssued();
        var hwid = TxtHwid.Text.Trim().ToUpperInvariant();
        var holderText = TxtHolder.Text.Trim();
        var features = FeatureBoxes.Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        if (LicenseIssue.Problem(hwid, holderText, SelectedModule, features) is { } problem) { ShowStatus(problem, ok: false); return; }
        var preset = Rb30.IsChecked == true ? ExpiryPreset.Trial30Days : Rb2.IsChecked == true ? ExpiryPreset.TwoYears
            : RbCustom.IsChecked == true ? ExpiryPreset.Custom : ExpiryPreset.OneYear;
        if (LicenseIssue.Expiry(preset, DpCustom.SelectedDate, DateTime.UtcNow, out var expiryError) is not { } expiry) { ShowStatus(expiryError, ok: false); return; }

        if (!File.Exists(TxtKeyPath.Text.Trim()))
        {
            ShowStatus("Alege fișierul cheii private de licență (creat cu LogAnalyzer.KeyGen license-keygen).", ok: false);
            return;
        }
        string licenseString;
        var unprotectedKey = false;
        (bool Trusted, string Text) keyNotice;
        string? clockNotice = null;
        try { clockNotice = LicenseIssue.ClockNotice(_ledger.ReadAll().Select(l => l.IssuedUtc), DateTime.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { clockNotice = "Registrul nu poate fi citit, deci data calculatorului nu a fost comparată cu el: " + ex.Message; }
        try
        {
            var keyText = File.ReadAllText(TxtKeyPath.Text.Trim());
            using var key = LogAnalyzer.Dfir.Reporting.ReportSignature.LoadPrivateKey(keyText,
                LogAnalyzer.Dfir.Reporting.ReportKeyProtection.NeedsPassphrase(keyText) ? PwdKey.Password : null);
            licenseString = LicenseService.SignV2(key, hwid, expiry, SelectedModule, holderText, features);
            // Self-check with the exact verification the application performs at activation and at every start (as the module it is issued for).
            var verifier = new LicenseService([Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())], null, null, LicenseFeatures.PostureOf(SelectedModule));
            if (!verifier.VerifyLicenseString(hwid, licenseString, DateTime.UtcNow))
            {
                ShowStatus("Auto-verificarea a eșuat: licența nu ar fi acceptată de aplicație. Nu o distribui.", ok: false);
                return;
            }
            keyNotice = LicenseIssue.KeyNotice(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), LicenseService.EmbeddedPublicKeys());
            unprotectedKey = !LogAnalyzer.Dfir.Reporting.ReportKeyProtection.IsProtected(keyText);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or System.Security.Cryptography.CryptographicException or ArgumentException)
        {
            ShowStatus("Cheia privată nu poate fi folosită: " + ex.Message, ok: false);
            return;
        }

        var client = TxtClient.Text.Trim();
        _current = new IssuedLicense(DateTime.UtcNow, client.Length > 0 ? client : holderText, hwid, expiry, licenseString, TxtNotes.Text.Trim());
        TxtLicense.Text = licenseString;
        BtnCopy.IsEnabled = BtnSave.IsEnabled = true;
        var summary = LicenseIssue.Summary(SelectedModule, hwid, holderText, features, expiry);
        var keyWarning = (unprotectedKey ? " Atenție: cheia privată este stocată necriptat." : "") + " " + keyNotice.Text + (clockNotice is null ? "" : " " + clockNotice);
        try { _ledger.Append(_current); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"Licența a fost generată și verificată ({summary}), dar NU a fost trecută în registru: {ex.Message}{keyWarning}", ok: false);
            return;
        }
        ShowStatus($"Licență verificată cu aceeași logică ca aplicația și trecută în registru: {summary}.{keyWarning}", ok: !unprotectedKey && keyNotice.Trusted && clockNotice is null);
        ClearCustomer();
        RefreshLedger();
    }

    private void BrowseKey_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Cheia privată de licență (license-keygen)", Filter = "Toate fișierele|*.*" };
        if (dlg.ShowDialog(this) == true) TxtKeyPath.Text = dlg.FileName;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        Clipboard.SetText(_current.License);
        ShowStatus("Licența a fost copiată. Lipește-o în fereastra de activare a aplicației.", ok: true);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var dlg = new SaveFileDialog
        {
            FileName = "license.lic",
            Filter = "Licență LogAnalyzer (license.lic)|license.lic|Toate fișierele|*.*",
            Title = "Salvează license.lic (clientul îl importă din fereastra de activare)",
        };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, _current.License); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowStatus("Fișierul license.lic nu a putut fi scris: " + ex.Message, ok: false); return; }
        ShowStatus($"Salvat: {dlg.FileName}. Clientul îl importă din fereastra de activare („Importă fișierul de licență…”).", ok: true);
    }

    private void OpenLedger_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(LicenseLedger.Folder);
        var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        explorer.ArgumentList.Add(LicenseLedger.Folder);
        Process.Start(explorer);
    }

    private void RefreshLedger()
    {
        try { GridLedger.ItemsSource = _ledger.ReadAll().OrderByDescending(l => l.IssuedUtc).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowStatus($"Registrul nu poate fi citit: {ex.Message}", ok: false); }
    }

    private void ShowStatus(string text, bool ok)
    {
        TxtStatus.Text = text;
        TxtStatus.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "Ok" : "Bad");
    }
}
