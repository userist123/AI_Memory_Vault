using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Core.Services;
using LicenseService = LogAnalyzer.Core.Services.LicenseService;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The signature key of the reports is made on „Setări”, without a command line (tester T1, finding 13), and only what is saved there signs and verifies (review R12C, F7).
/// Test passwords and keys only.
/// </summary>
[Collection("Global authentication state")]
public sealed class SigningKeyInSettingsTests : IDisposable
{
    private const string Pw = "o parola de proba 2026";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-signkey-" + Guid.NewGuid().ToString("N"));
    private readonly bool _required = OperatorIdentity.AuthenticationRequired;
    private readonly LogAnalyzer.Dfir.Policy.IPolicyApprovalLedger? _ledger = LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger;
    private readonly Func<string, string, ECDsa?>? _ask = ReportSignature.AskToOpen;
    private readonly Func<string, OperationAudit.ExportMedium>? _medium;
    private readonly SessionListeners _listeners = new();

    public SigningKeyInSettingsTests()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ExportAudit).TypeHandle);
        _medium = OperationAudit.MediumOf;
        if (!OperatingSystem.IsWindows()) OperationAudit.MediumOf = null;   // which disk a file is on is asked from Windows
        Directory.CreateDirectory(_dir);
        AuthApp.Initialize(Path.Combine(_dir, "auth"));
    }

    public void Dispose()
    {
        try { SetSession(null); }
        finally { PutBack(); }
    }

    private void PutBack()
    {
        _listeners.Dispose();
        ReportSignature.AskToOpen = _ask;
        OperationAudit.MediumOf = _medium;
        LicenseGate.Configure(null);
        InvestigationViewModel.SigningSettingsPathOverride = null;
        OperatorIdentity.AuthenticationRequired = _required;
        LogAnalyzer.Dfir.Policy.PolicyApprovals.Ledger = _ledger;
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SetSession(AuthSession? session)
    {
        try { AuthApp.SetSession(session); }
        catch (TypeInitializationException) when (!OperatingSystem.IsWindows()) { }   // without WPF only the telling fails
    }

    private sealed class Shell : ISettingsShell
    {
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
        public bool IsSimpleLevel { get; set; } = true;
        public bool IsExpertLevel { get; set; }
        public bool CanStartOn(int tab) => true;
        public bool OpenPage(int tab) => true;
        public int EventRules => 14;
        public Task<string> EmptyWorkingDatabaseAsync() => Task.FromResult("");
    }

    private string SettingsFile => Path.Combine(_dir, "roaming", "report_signing.json");
    private string Mine => Path.Combine(_dir, "ale mele");
    private readonly List<string> _opened = [];

    /// <summary>The page as an ordinary operator (not an administrator) sees it.</summary>
    private SettingsViewModel Page()
    {
        InvestigationViewModel.SigningSettingsPathOverride = SettingsFile;
        SetSession(new("STATIE\\operator", "Operator", AuthRole.Operator, false, SignInMode.Card, new string('a', 64), "cititor", DateTimeOffset.UtcNow));
        var sources = new SettingsSources
        {
            ReportHeader = (out string? problem) => { problem = null; return new ReportHeaderProfile(); },
            Audit = () => new("în ordine", true, []),
            BaseDirectory = Path.Combine(_dir, "program"), DataDirectory = Path.Combine(_dir, "date"), CommonDirectory = Path.Combine(_dir, "comune"),
            OpenFolder = f => { _opened.Add(f); return null; }, About = () => null,
        };
        return new(new Shell(), new UiSettingsStore(Path.Combine(_dir, "display.settings")), new AuthViewModel(), new InvestigationViewModel(), sources) { PersonalFolders = ["", Mine] };
    }

    private string Pdf(string name = "raport.pdf", string body = "test report body")
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, Encoding.ASCII.GetBytes($"%PDF-1.7\n% {body}\n%%EOF\n"));
        return p;
    }

    private static string AuditText()
    {
        AuthApp.Service.VerifyAuditSnapshot(out var content);
        return Encoding.UTF8.GetString(content);
    }

    private IEnumerable<string> FilesOf(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task A_key_made_on_the_page_signs_the_next_report_and_who_has_the_public_key_verifies_it()
    {
        var page = Page();
        page.Investigation.SignerName = "Laborator A";
        var folder = page.OfferedKeyFolder();
        Assert.Equal(Mine, Path.GetDirectoryName(folder));
        Assert.Null(await page.MakeSigningKeyAsync(folder, Pw, Pw));

        // the two files, the two fields, the saved settings
        var saved = ReportSigningSettings.Load(SettingsFile);
        var publicKey = Assert.Single(saved.TrustedPublicKeys);
        var id = ReportSignature.KeyId(publicKey);
        Assert.Equal([$"cheie-privata-{id}.key", $"cheie-publica-{id}.txt"], FilesOf(folder).Select(Path.GetFileName).Order());
        Assert.Equal((saved.PrivateKeyPath, "Laborator A"), (Path.Combine(folder, $"cheie-privata-{id}.key"), saved.Signer));
        Assert.Equal((saved.PrivateKeyPath, publicKey), (page.Investigation.SigningKeyPath, page.Investigation.TrustedKeysText));
        Assert.Equal(publicKey, File.ReadAllText(Path.Combine(folder, $"cheie-publica-{id}.txt")));
        foreach (var said in new[] { id, saved.PrivateKeyPath, $"cheie-publica-{id}.txt", "pe altă cale decât raportul" }) Assert.Contains(said, page.NewKeyText);
        Assert.DoesNotContain("Semnatar", page.NewKeyText);
        Assert.Contains("la fiecare semnare vi se cere parola cheii; 1 cheie de încredere", page.SigningStatus);
        Assert.Contains(id, page.TrustedKeysLine);

        // the next report asks for the password, once, by the name of the file
        var asked = new List<string>();
        ReportSignature.AskToOpen = (text, file) => { asked.Add(file); return ReportSignature.LoadPrivateKey(text, Pw); };
        var pdf = Pdf();
        var line = page.Investigation.SignReport(pdf, null);
        Assert.Equal(["raport.pdf"], asked);
        Assert.Contains(pdf, line);
        Assert.Contains($"Raport semnat digital (Laborator A, cheia {id})", line);
        Assert.Contains("nu este o semnătură electronică calificată", line);

        // the receiver, on another station, has only the public key
        InvestigationViewModel.SigningSettingsPathOverride = Path.Combine(_dir, "alta statie", "report_signing.json");
        var receiver = new InvestigationViewModel();
        Assert.StartsWith("CHEIE NECUNOSCUTĂ: ", receiver.VerifyReportFile(pdf));
        receiver.TrustedKeysText = publicKey;
        receiver.SaveSigningSettingsCommand.Execute(null);
        var verdict = receiver.VerifyReportFile(pdf);
        Assert.StartsWith("VALID", verdict);
        Assert.Contains("Nu dovedește cine a semnat și nici când", verdict);
        File.AppendAllText(pdf, "x");
        Assert.StartsWith("MODIFICAT: ", receiver.VerifyReportFile(pdf));
    }

    [Fact]
    public async Task Neither_the_password_nor_the_key_is_in_clear_in_any_file_and_the_audit_has_the_two_files_before_the_disk_and_after_it()
    {
        var page = Page();
        page.Investigation.SignerName = "Alt Nume";
        Assert.Null(await page.MakeSigningKeyAsync(Mine, Pw, Pw));
        var keyFile = page.Investigation.SigningKeyPath;
        var stored = File.ReadAllText(keyFile);
        Assert.StartsWith(ReportKeyProtection.PassphrasePrefix, stored);
        var clear = ReportKeyProtection.Unprotect(stored, Pw);
        foreach (var f in FilesOf(_dir))
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(f));
            Assert.False(text.Contains(Pw, StringComparison.Ordinal) || text.Contains(clear, StringComparison.Ordinal) || text.Contains(clear[..40], StringComparison.Ordinal), f);
        }
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyFile));
        else Assert.DoesNotContain("îl apără numai parola", page.NewKeyText);   // rights only for the owner, read back from the file (NTFS)

        var audit = AuditText();
        var id = ReportSignature.KeyId(File.ReadAllText(Directory.GetFiles(Mine, "cheie-publica-*.txt").Single()));
        foreach (var ev in new[] { "report.signing_key_new", "report.signing_settings", "amprenta=" + id, "Alt Nume", "operator" }) Assert.Contains(ev, audit);
        foreach (var never in new[] { Pw, "LAPK1", stored[20..60], page.Investigation.TrustedKeysText }) Assert.DoesNotContain(never, audit);
        // written as every file given to a person is: the intent, with both names, then each file with its SHA-256
        var export = LogAnalyzer.Dfir.IO.Json.ReadLines<AuthAuditEntry>(AuthApp.Service.AuditPath).Where(e => e.Event == OperationAudit.ExportUnmasked).Select(e => e.Detail).ToList();
        Assert.Equal(3, export.Count);
        Assert.StartsWith($"case=(fără caz); format=cheie-semnare-rapoarte; items=2; folder={Mine}; files=cheie-privata-{id}.key | cheie-publica-{id}.txt; phase=intent", export[0]);
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(keyFile))), export[1]);
        Assert.All(export.Skip(1), e => Assert.EndsWith("phase=written", e));
    }

    [Fact]
    public async Task What_is_refused_says_why_and_writes_nothing()
    {
        var page = Page();
        var caseFolder = Path.Combine(_dir, "caz", "Reports");
        Directory.CreateDirectory(caseFolder);
        File.WriteAllText(Path.Combine(_dir, "caz", "case.json"), "{}");
        foreach (var (folder, first, second, why) in new[]
        {
            (Mine, "scurta", "scurta", "cel puțin 14 caractere"),
            (Mine, "parolaparolaparola", "parolaparolaparola", "prea comună"),
            (Mine, "", "", "cel puțin 14 caractere"),
            (Mine, Pw, Pw + "x", "nu sunt la fel"),
            ("", Pw, Pw, "Alegeți folderul"),
            ("chei", Pw, Pw, "nu este completă"),
            (@"\\server\comun\chei", Pw, Pw, "în rețea"),
            (caseFolder, Pw, Pw, "al unui caz"),
            (Path.Combine(_dir, "program", "chei"), Pw, Pw, "al programului"),
            (Path.Combine(_dir, "date"), Pw, Pw, "al programului"),
        })
        {
            var refused = await page.MakeSigningKeyAsync(folder, first, second);
            Assert.True(refused is not null && refused.Contains(why, StringComparison.Ordinal), $"„{folder}”: {refused}");
        }
        Assert.Empty(FilesOf(_dir).Where(f => Path.GetFileName(f).StartsWith("cheie-", StringComparison.Ordinal)));
        Assert.False(File.Exists(SettingsFile));
        Assert.Equal(("", ""), (page.NewKeyText, page.Investigation.SigningKeyPath));
        Assert.DoesNotContain("signing_key", AuditText());
        Assert.DoesNotContain("cheie-semnare", AuditText());
    }

    [Fact]
    public async Task A_folder_in_which_nothing_can_be_written_is_said_and_the_audit_has_the_failure()
    {
        var page = Page();
        File.WriteAllText(Mine, "a file, not a folder");
        var refused = await page.MakeSigningKeyAsync(Mine, Pw, Pw);
        Assert.StartsWith("Nu s-a creat nicio cheie: ", refused);
        Assert.EndsWith(" Alegeți alt folder sau încercați din nou.", refused);
        Assert.Equal("a file, not a folder", File.ReadAllText(Mine));
        Assert.False(File.Exists(SettingsFile));
        Assert.Contains("phase=failed", AuditText());
    }

    [Fact]
    public async Task Without_the_sealed_audit_no_key_is_written()
    {
        var page = Page();
        if (File.Exists(AuthApp.Service.AuditPath)) File.Delete(AuthApp.Service.AuditPath);
        Directory.CreateDirectory(AuthApp.Service.AuditPath);   // the journal cannot be written any more
        var refused = await page.MakeSigningKeyAsync(Mine, Pw, Pw);
        Assert.StartsWith("Nu s-a creat nicio cheie: jurnalul de audit nu poate fi scris (", refused);
        Assert.EndsWith("). Anunțați administratorul, apoi încercați din nou.", refused);
        Assert.Empty(FilesOf(Mine));
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public void An_expired_licence_refuses_the_button_and_the_operation()
    {
        using var issuer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.Combine(_dir, "license.lic");
        const string Hwid = "ABCD1234EFAB5678";
        File.WriteAllText(file, LicenseService.SignV2(issuer, Hwid, new DateTime(2020, 1, 1), LicenseFeatures.ModuleId(StationPosture.Standalone), "Unitatea X", LicenseFeatures.DefaultFor(StationPosture.Standalone), "LIC-SK"));
        var service = new LicenseService([Convert.ToBase64String(issuer.ExportSubjectPublicKeyInfo())], file, () => Hwid, StationPosture.Standalone);
        service.CheckSaved();
        LicenseGate.Configure(service);
        Assert.False(LicenseGate.RequireWritable(out var refusal));
        var page = Page();
        var shown = 0;
        page.AskForNewKey = _ => shown++;
        page.CreateSigningKeyCommand.Execute(null);
        Assert.Equal((0, refusal), (shown, page.SigningStatus));
        Assert.Equal(refusal, page.MakeSigningKeyAsync(Mine, Pw, Pw).GetAwaiter().GetResult());
        Assert.Empty(FilesOf(Mine));
        LicenseGate.Configure(null);
        page.CreateSigningKeyCommand.Execute(null);
        Assert.Equal(1, shown);
    }

    [Fact]
    public void A_file_that_is_there_is_never_written_over_and_half_a_pair_is_never_left()
    {
        var key = ReportSignatureKeyFiles.Prepare(Mine, Pw);
        Assert.False(Directory.Exists(Mine));   // nothing on the disk before the audit
        Directory.CreateDirectory(Mine);
        File.WriteAllText(key.PublicPath, "altceva");
        Assert.ThrowsAny<IOException>(() => key.Write(Pw));
        Assert.Equal([key.PublicPath], FilesOf(Mine));   // the private key written before it was taken back
        Assert.Equal("altceva", File.ReadAllText(key.PublicPath));
        File.Delete(key.PublicPath);
        File.WriteAllText(key.PrivatePath, "alta cheie");
        Assert.ThrowsAny<IOException>(() => key.Write(Pw));
        Assert.Equal("alta cheie", File.ReadAllText(Assert.Single(FilesOf(Mine))));
        File.Delete(key.PrivatePath);
        key.Write(Pw);
        Assert.Equal(2, FilesOf(Mine).Count());
        Assert.ThrowsAny<CryptographicException>(() => ReportSignature.LoadPrivateKey(File.ReadAllText(key.PrivatePath), Pw + "x"));
    }

    [Fact]
    public void A_folder_in_the_network_or_copied_to_the_internet_is_not_offered_nor_accepted()
    {
        string own = Path.Combine(_dir, "Documents"), profile = Path.Combine(_dir, "profil");
        Assert.Contains("în rețea", ReportSignatureKeyFiles.FolderProblem(own, [], _ => DriveType.Network, []));
        Assert.Null(ReportSignatureKeyFiles.FolderProblem(own, [], _ => DriveType.Removable, []));   // a registered stick is a good place; what it does not protect is said after
        Assert.Contains("OneDrive", ReportSignatureKeyFiles.FolderProblem(Path.Combine(own, "chei"), [], _ => DriveType.Fixed, [own]));
        Assert.Null(ReportSignatureKeyFiles.FolderProblem(own + "2", [own], _ => DriveType.Fixed, [own]));   // a name that only begins the same
        string? Problem(string f) => ReportSignatureKeyFiles.FolderProblem(f, [], _ => DriveType.Fixed, [own]);
        Assert.Equal(profile, Path.GetDirectoryName(ReportSignatureKeyFiles.OfferedFolder([own, profile], Problem)));
        Assert.Equal("", ReportSignatureKeyFiles.OfferedFolder([own], Problem));
    }

    [Fact]
    public async Task Only_what_is_saved_signs_and_verifies_and_the_page_opened_again_shows_what_is_saved()
    {
        var page = Page();
        Assert.Null(await page.MakeSigningKeyAsync(Mine, Pw, Pw));
        ReportSignature.AskToOpen = (text, _) => ReportSignature.LoadPrivateKey(text, Pw);
        var vm = page.Investigation;
        var (savedKey, savedTrust) = (vm.SigningKeyPath, vm.TrustedKeysText);
        var (stranger, strangerPublic) = ReportSignature.GenerateKey();
        var foreign = Pdf("strain.pdf");
        using (var k = ReportSignature.LoadPrivateKey(stranger)) ReportSignature.Sign(foreign, k, "Altcineva");

        vm.TrustedKeysText = strangerPublic; vm.SigningKeyPath = Path.Combine(_dir, "alta.key"); vm.SignerName = "Altcineva";
        Assert.StartsWith("CHEIE NECUNOSCUTĂ: ", vm.VerifyReportFile(foreign));   // typed, not saved
        var own = Pdf("propriu.pdf");
        Assert.Contains("Raport semnat digital", vm.SignReport(own, null));
        Assert.DoesNotContain("Altcineva", File.ReadAllText(own + ".sig"));
        Assert.StartsWith("VALID", vm.VerifyReportFile(own));

        await page.RefreshAsync();
        Assert.Equal((savedKey, savedTrust, ""), (vm.SigningKeyPath, vm.TrustedKeysText, vm.SignerName));
        Assert.Equal(("", ""), (page.NewKeyText, page.SigningStatus));   // the answers of the earlier visit
        page.OpenKeyFolderCommand.Execute(null);
        Assert.Equal(Mine, Assert.Single(_opened));
    }

    [Fact]
    public async Task A_report_whose_password_was_not_given_stays_unsigned_and_a_signature_left_from_an_older_one_is_named()
    {
        var page = Page();
        Assert.Null(await page.MakeSigningKeyAsync(Mine, Pw, Pw));
        var pdf = Pdf();
        ReportSignature.AskToOpen = (text, _) => ReportSignature.LoadPrivateKey(text, Pw);
        Assert.Contains("Raport semnat digital", page.Investigation.SignReport(pdf, null));
        Pdf(body: "saved again over the first");
        ReportSignature.AskToOpen = (_, _) => null;   // „Nu semna”
        var line = page.Investigation.SignReport(pdf, null);
        Assert.Contains("NU este semnat digital: nu ați dat parola cheii de semnare. Ca să fie semnat, salvați-l din nou.", line);
        Assert.Contains("a rămas raport.pdf.sig", line);
        Assert.DoesNotContain("a rămas", page.Investigation.SignReport(Pdf("altul.pdf"), null));
    }

    [Fact]
    public void Settings_that_cannot_be_read_are_not_told_as_no_key_and_no_trusted_key()
    {
        var page = Page();
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, "{ stricat");
        var pdf = Pdf();
        Assert.Contains("setările semnăturii există, dar nu pot fi citite", page.Investigation.SignReport(pdf, null));
        Assert.StartsWith("Raportul nu a fost verificat", page.Investigation.VerifyReportFile(pdf));
    }

    [Fact]
    public async Task The_wrong_file_chosen_as_the_private_key_is_said_when_the_settings_are_saved()
    {
        var page = Page();
        Assert.Null(await page.MakeSigningKeyAsync(Mine, Pw, Pw));
        page.Investigation.SigningKeyPath = Directory.GetFiles(Mine, "cheie-publica-*.txt").Single();
        page.SaveSigningCommand.Execute(null);
        Assert.Contains("nu este o cheie privată", page.SigningStatus);
        Assert.DoesNotContain("NECRIPTAT", page.SigningStatus);
    }

    [Fact]
    public void The_keys_in_the_list_are_shown_by_their_fingerprints_and_what_is_not_a_public_key_is_named()
    {
        var (privateKey, publicKey) = ReportSignature.GenerateKey();
        Assert.Equal("", SettingsViewModel.KeysInWords(" \r\n"));
        Assert.Equal($"Amprenta cheii: {ReportSignature.KeyId(publicKey)}. Comparați cu amprenta spusă de proprietarul cheii.", SettingsViewModel.KeysInWords(publicKey));
        var mixed = SettingsViewModel.KeysInWords(string.Join("\n", publicKey, privateKey, ReportKeyProtection.ProtectWithPassphrase(privateKey, Pw), publicKey[..40]));
        Assert.Contains("Cheile 2, 3, 4 din listă nu sunt chei publice", mixed);
    }

    [Fact]
    public void The_sentence_about_a_saved_report_names_its_full_path_and_the_buttons_go_away_with_it()
    {
        var vm = Page().Investigation;
        var pdf = Pdf();
        vm.ReportStatus = vm.SignReport(pdf, null);
        Assert.StartsWith($"Raportul a fost salvat în „{pdf}”.", vm.ReportStatus);
        Assert.Contains("NU este semnat digital: nu este aleasă o cheie de semnare. O creați în „Setări”", vm.ReportStatus);
        Assert.Equal((true, pdf), (vm.HasSavedReport, vm.SavedReportPath));
        File.Delete(pdf);
        vm.OpenSavedReportCommand.Execute(null);   // deleted meanwhile: said, not thrown, and nothing is started
        Assert.StartsWith($"Raportul a fost salvat în „{pdf}”.", vm.ReportStatus);
        Assert.EndsWith(OperatingSystem.IsWindows() ? $"Fișierul nu există: {pdf}." : "folderul Windows nu a fost determinat.", vm.ReportStatus);
        Assert.True(vm.HasSavedReport);
        vm.ReportStatus = "Arhiva nu a putut fi creată.";
        Assert.False(vm.HasSavedReport);
    }

    [Fact]
    public async Task Saving_the_settings_leaves_the_report_of_the_investigation_page_and_its_buttons_as_they_were()
    {
        var page = Page();
        var pdf = Pdf();
        page.Investigation.ReportStatus = page.Investigation.SignReport(pdf, null);
        var before = page.Investigation.ReportStatus;
        Assert.Null(await page.MakeSigningKeyAsync(Mine, Pw, Pw));
        Assert.Equal((before, pdf), (page.Investigation.ReportStatus, page.Investigation.SavedReportPath));
        Assert.Contains("Câmpul „Semnatar” este gol", page.NewKeyText);
    }

    [Fact]
    public void The_page_sends_nobody_to_a_program_the_customer_does_not_have()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, "LogAnalyzer.App", "Views", "SettingsView.xaml") is var file && File.Exists(file))
            {
                var xaml = File.ReadAllText(file);
                Assert.DoesNotContain("KeyGen", xaml);
                foreach (var bound in new[] { "CreateSigningKeyCommand}", "OpenKeyFolderCommand}", "{Binding NewKeyText,", "{Binding TrustedKeysLine," }) Assert.Contains(bound, xaml);
                return;
            }
        Assert.Fail("SettingsView.xaml nu a fost găsit");
    }
}
