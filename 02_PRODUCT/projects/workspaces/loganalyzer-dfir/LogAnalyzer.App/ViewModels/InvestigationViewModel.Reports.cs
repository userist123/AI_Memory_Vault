using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.Services;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Report signing and verification (F3), verifiable case archive (F4), PII-masked export (F10), shadow copies as a target (E10), historical sources
    /// (E1) and „Colectează tot” (G3) on the investigation page.
    /// </summary>
    public partial class InvestigationViewModel
    {
        /// <summary>Last line about a report or archive operation (signed / verified / archived / masked).</summary>
        [ObservableProperty] private string _reportStatus = "";

        // ---- F3: signing settings (per Windows user, %APPDATA%\LogAnalyzer\report_signing.json; the private key file stays where the operator keeps it) ----
        [ObservableProperty] private string _signingKeyPath = ReportSigningSettings.Load().PrivateKeyPath;
        [ObservableProperty] private string _signerName = ReportSigningSettings.Load().Signer;
        /// <summary>Trusted public keys (base64 SubjectPublicKeyInfo), one per line.</summary>
        [ObservableProperty] private string _trustedKeysText = string.Join(Environment.NewLine, ReportSigningSettings.Load().TrustedPublicKeys);

        /// <summary>The manifest SHA-256 the operator copies from the custody register to authenticate an archive being imported.</summary>
        [ObservableProperty] private string _expectedArchiveSha256 = "";

        internal static string? SigningSettingsPathOverride { get; set; }

        private readonly SaveGuard _signingGuard = new();
        private static string SigningSettingsPath => SigningSettingsPathOverride ?? ReportSigningSettings.DefaultPath;
        private static string? SigningFileProblem() => SaveGuard.Problem(SigningSettingsPath, json =>
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<ReportSigningSettings>(json) is not null; }
            catch (System.Text.Json.JsonException) { return false; }
        });

        private ReportSigningSettings CurrentSigning() => new()
        {
            PrivateKeyPath = SigningKeyPath.Trim(), Signer = SignerName.Trim(),
            TrustedPublicKeys = TrustedKeysText.Split(new[] { '\r', '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };

        [RelayCommand]
        private void SaveSigningSettings()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Log = licenseRefusal; return; }
            var s = CurrentSigning();
            if (_signingGuard.Refusal(SigningSettingsPath, SigningFileProblem(), out var kept) is { } refused) { ReportStatus = refused; return; }
            s.Save(SigningSettingsPathOverride);
            ReportStatus = kept.TrimStart() + (kept.Length > 0 ? " " : "") + $"Setările semnăturii au fost salvate: {(s.CanSign ? "cheia de semnare este accesibilă" : "fără cheie de semnare accesibilă (rapoartele nu vor fi semnate)")}, {s.TrustedPublicKeys.Count} chei de încredere.";
            // Security audit #20: a legacy bare key is accepted but never silently; the warning names the re-protection command.
            try { if (s.CanSign && ReportKeyProtection.IsLegacyBareKey(File.ReadAllText(s.PrivateKeyPath))) ReportStatus += " " + ReportKeyProtection.LegacyBareKeyWarning; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        [RelayCommand]
        private void BrowseSigningKey()
        {
            var dlg = new OpenFileDialog { Title = "Fișierul cheii private de semnare (creat cu LogAnalyzer.KeyGen report-keygen)", Filter = "Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) SigningKeyPath = dlg.FileName;
        }

        /// <summary>Signs a report just written, audits it in the case and returns the line to show.</summary>
        public string SignReport(string pdf, CaseWorkspace? ws, string? signerOverride = null)
        {
            var line = CurrentSigning().SignIfConfigured(pdf, signerOverride);
            ws?.Audit("report.signature", $"{Path.GetFileName(pdf)}: {line}");
            return line;
        }

        /// <summary>„Verifică un raport”: VALID / MODIFIED / UNKNOWN KEY against the trusted keys configured here.</summary>
        [RelayCommand]
        private void VerifyReport()
        {
            var dlg = new OpenFileDialog { Title = "Raportul de verificat (fișierul .sig trebuie să fie alături)", Filter = "PDF (*.pdf)|*.pdf|Toate fișierele|*.*" };
            if (dlg.ShowDialog() != true) return;
            ReportStatus = VerifyReportFile(dlg.FileName);
        }

        public string VerifyReportFile(string pdf)
        {
            var r = ReportSignature.Verify(pdf, CurrentSigning().TrustedPublicKeys);
            return $"{r.Word}: {r.Message}";
        }

        // ---- F10: export with personal data masked ----

        [RelayCommand]
        private void ExportMaskedPdf()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            if (_result.Case.IsReadOnly && RedactionReversible) { ReportStatus = "Cazul este doar pentru citire: tabela unei pseudonimizări reversibile nu se poate păstra în el. Alegeți mascarea ireversibilă."; return; }
            var dlg = new SaveFileDialog { FileName = $"Raport_{_result.Case.Info.CaseId}_mascat.pdf", Filter = "PDF (*.pdf)|*.pdf", Title = "Raport cu date personale mascate (pentru partajare)" };
            if (dlg.ShowDialog() != true) return;
            var policy = CurrentRedactionPolicy();
            var masker = policy.Apply(PiiMasker.FromTimeline(_result.Timeline, _result.Case.Info.Host, _result.Case.Info.User));
            var audience = (LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex, 0, ReportAudienceLabels.Length - 1);
            InvestigationReportPdf.Write(_result, dlg.FileName, masker.User(LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified.Split('\\').Last()), audience: audience, masker: masker);
            _result.Case.Audit("report.pdf_masked", $"{Path.GetFileName(dlg.FileName)} pseudonime={masker.Mapping.Count}");
            var signed = SignReport(dlg.FileName, _result.Case, MaskedSigner(masker));
            ReportStatus = $"Raport cu date personale mascate salvat ({policy.Describe()}; {masker.Counts.Values.Sum()} valori înlocuite cu pseudonime consecvente). " + RecordRedaction(policy, masker, "raport PDF", dlg.FileName) + " " + signed;
        }

        /// <summary>The signer written into the .sig of a masked export: the configured signer label passed through the masker, else the operator's pseudonym. Never the raw Windows user name.</summary>
        public string MaskedSigner(PiiMasker masker)
        {
            var label = SignerName.Trim();
            var op = LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified.Split('\\').Last();
            masker.KnownUser(op);
            return label.Length > 0 ? masker.MaskSignerLabel(label) : masker.User(op);   // a person's display name becomes a pseudonym; an organisation label stays
        }

        [RelayCommand]
        private void ExportMaskedTimeline()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            if (_result.Case.IsReadOnly && RedactionReversible) { ReportStatus = "Cazul este doar pentru citire: tabela unei pseudonimizări reversibile nu se poate păstra în el. Alegeți mascarea ireversibilă."; return; }
            var dlg = new SaveFileDialog { FileName = $"Cronologie_{_result.Case.Info.CaseId}_mascata.csv", Filter = "CSV (*.csv)|*.csv", Title = "Cronologie cu date personale mascate" };
            if (dlg.ShowDialog() != true) return;
            var policy = CurrentRedactionPolicy();
            var masker = policy.Apply(PiiMasker.FromTimeline(_result.Timeline, _result.Case.Info.Host, _result.Case.Info.User));
            LogAnalyzer.Dfir.IO.TimelineCsv.Write(dlg.FileName, _result.Timeline.Select(masker.Mask).ToList());
            _result.Case.Audit("timeline.export_masked", $"{Path.GetFileName(dlg.FileName)} rows={_result.Timeline.Count} pseudonime={masker.Mapping.Count}");
            ReportStatus = $"Cronologie mascată salvată: {_result.Timeline.Count.ToString("N0", Ro)} rânduri, {policy.Describe()}, {masker.Counts.Values.Sum()} valori înlocuite (același pseudonim pentru aceeași valoare, ca în raportul mascat). "
                + RecordRedaction(policy, masker, "cronologie CSV", dlg.FileName);
        }

        // ---- master plan 6.15: redaction policy, preview, record and reveal ----

        [ObservableProperty] private bool _redactionReversible;
        [ObservableProperty] private bool _maskUsers = true;
        [ObservableProperty] private bool _maskHosts = true;
        [ObservableProperty] private bool _maskAddresses = true;
        [ObservableProperty] private bool _maskEmails = true;
        [ObservableProperty] private bool _maskSids = true;
        [ObservableProperty] private bool _maskSerials = true;
        [ObservableProperty] private string _redactionPreviewLine = "";
        [ObservableProperty] private string _revealRecordId = "";
        [ObservableProperty] private string _revealPseudonym = "";
        [ObservableProperty] private string _revealReason = "";
        public ObservableCollection<RedactionPreviewRow> RedactionPreviewRows { get; } = new();
        public ObservableCollection<string> RedactionRecords { get; } = new();

        public RedactionPolicy CurrentRedactionPolicy()
        {
            var masked = new System.Collections.Generic.List<PiiCategory>();
            if (MaskUsers) masked.Add(PiiCategory.Users);
            if (MaskHosts) masked.Add(PiiCategory.Hosts);
            if (MaskAddresses) masked.Add(PiiCategory.Addresses);
            if (MaskEmails) masked.Add(PiiCategory.Emails);
            if (MaskSids) masked.Add(PiiCategory.Sids);
            if (MaskSerials) masked.Add(PiiCategory.Serials);
            return new RedactionPolicy(RedactionReversible ? RedactionMode.Reversible : RedactionMode.Irreversible, masked);
        }

        /// <summary>Writes the redaction record of a finished export; the export itself is already on disk, so a failure here is said, not hidden.</summary>
        private string RecordRedaction(RedactionPolicy policy, PiiMasker masker, string kind, string output)
        {
            if (_result is null) return "";
            try
            {
                var rec = Redactions.Record(_result.Case, policy, masker, kind, output, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified);
                FillRedactionRecords();
                return $"Înregistrarea {rec.Id} păstrează politica și amprenta exportului" + (rec.MappingFile.Length > 0 ? "; tabela pseudonimelor este criptată pentru contul dumneavoastră." : "; nu există tabelă: exportul nu se poate inversa.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
            {
                return "ATENȚIE: exportul a fost salvat, dar înregistrarea redactării nu a putut fi scrisă: " + ex.Message;
            }
        }

        internal void FillRedactionRecords()
        {
            RedactionRecords.Clear();
            if (_result is null) return;
            foreach (var r in Redactions.List(_result.Case))
                RedactionRecords.Add($"{r.Id} · {r.Utc[..19].Replace('T', ' ')} UTC · {r.Kind} {r.OutputName} · {(r.Mode == RedactionMode.Reversible ? "reversibilă" : "ireversibilă")} · "
                    + string.Join(", ", r.Masked.Select(RedactionPolicy.Name)) + $" · {r.Counts.Values.Sum()} valori · de {r.Operator}");
        }

        [RelayCommand]
        private void PreviewRedaction()
        {
            RedactionPreviewRows.Clear();
            if (_result is null) { RedactionPreviewLine = "Rulați întâi o investigație sau deschideți un caz."; return; }
            var policy = CurrentRedactionPolicy();
            var masker = policy.Apply(PiiMasker.FromTimeline(_result.Timeline, _result.Case.Info.Host, _result.Case.Info.User));
            foreach (var row in Redactions.Preview(_result.Timeline, _result.Findings, masker)) RedactionPreviewRows.Add(row);
            RedactionPreviewLine = RedactionPreviewRows.Count == 0
                ? $"Previzualizare ({policy.Describe()}): nimic de înlocuit în primele rânduri."
                : $"Previzualizare ({policy.Describe()}): primele {RedactionPreviewRows.Count} rânduri care se schimbă. Probele și analiza cazului nu se modifică; se schimbă doar fișierul exportat.";
            FillRedactionRecords();
        }

        [RelayCommand]
        private void RevealPseudonymValue()
        {
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            var (_, msg) = Redactions.Reveal(_result.Case, RevealRecordId.Trim(), RevealPseudonym, RevealReason, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified);
            ReportStatus = msg;
        }
        // ---- F4: verifiable case archive ----

        [RelayCommand]
        private void ExportCaseArchive()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            var dlg = new SaveFileDialog { FileName = $"{_result.Case.Info.CaseId}.zip", Filter = "Arhivă ZIP (*.zip)|*.zip", Title = "Arhivă verificabilă a cazului" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var signing = CurrentSigning();
                var caseData = _result.Case;
                CaseArchiveResult? exported = null;
                if (LogAnalyzer.UI.Services.ExportAudit.Run(caseData.Info.CaseId, "zip-case", _result.Findings.Count, dlg.FileName,
                        () => exported = CaseArchive.Export(caseData, dlg.FileName, signing: signing)) is { } refused) { ReportStatus = refused; return; }
                var a = exported!;
                var check = CaseArchive.Verify(a.ZipPath, a.ManifestSha256, signing.TrustedPublicKeys);
                ReportStatus = (check.Ok ? "Arhivă creată și verificată: " : "Arhivă creată, dar VERIFICAREA A EȘUAT: ") +
                               $"{a.FileCount} fișiere; SHA-256 manifest {a.ManifestSha256}; SHA-256 arhivă {a.ZipSha256} (și în {Path.GetFileName(CaseArchive.SidecarPath(a.ZipPath))}). " +
                               (a.Signed ? "Manifestul este semnat digital (manifest.json.sig). " : "Arhiva NU este semnată (" + a.SignNote + "): la import va trebui autentificată cu SHA-256 al manifestului. ") +
                               "README.txt din arhivă arată cum se verifică fără LogAnalyzer (Get-FileHash, certutil). Treceți SHA-256 al manifestului în registrul de custodie.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ReportStatus = "Arhiva nu a putut fi creată: " + ex.Message; }
        }

        [RelayCommand]
        private async Task ImportCaseArchive()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { Log += licenseRefusal + Environment.NewLine; return; }   // planner #9 item 6 review r2: read-only mode
            if (CaseOpenRefusal is { } busy) { ReportStatus = busy; return; }
            var dlg = new OpenFileDialog { Title = "Arhivă de caz (ZIP cu manifest.json)", Filter = "Arhivă ZIP (*.zip)|*.zip" };
            if (dlg.ShowDialog() != true) return;
            var casesRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer", "Cases");
            try
            {
                var trusted = CurrentSigning().TrustedPublicKeys;
                var expected = ExpectedArchiveSha256.Trim();
                var (ws, check) = await Task.Run(() => CaseArchive.Import(dlg.FileName, casesRoot, expected.Length > 0 ? expected : null, trusted));
                if (ws is null && check.Problems.Contains("arhivă neverificabilă"))
                {
                    var choice = System.Windows.MessageBox.Show(check.Summary + Environment.NewLine + Environment.NewLine + "Importați totuși ca neverificată? Alegerea se înregistrează în custodie.", "Arhivă neverificabilă",
                        System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);
                    if (choice == System.Windows.MessageBoxResult.Yes)
                        (ws, check) = await Task.Run(() => CaseArchive.Import(dlg.FileName, casesRoot, expected.Length > 0 ? expected : null, trusted, importAsUnverified: true));
                }
                if (ws is null) { ReportStatus = "Arhiva NU a fost importată: " + check.Summary + " " + string.Join("; ", check.Problems.Take(10)); return; }
                var res = await CaseLoader.OpenAsync(ws.Root, new LogAnalyzer.Dfir.Case.RecentCases(LogAnalyzer.Dfir.Case.RecentCases.DefaultFile()));
                // an analysis may have been started while the archive was being checked: the case is imported, not shown over it
                bool notShown = res.Opened && !ShowLoaded(res.Case!);
                ReportStatus = (check.Authenticated ? "Arhivă verificată și importată: " : "Arhivă importată ca NEVERIFICATĂ (înregistrat în custodie): ") + check.Summary
                    + (notShown ? $" Cazul nu a fost deschis: {CaseOpenWhileBusy} Folderul lui: {ws.Root}" : "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { ReportStatus = "Arhiva nu a putut fi importată: " + ex.Message; }
        }

        // ---- E10: shadow copies as an analysis target ----

        public ObservableCollection<ShadowCopyInfo> ShadowCopyList { get; } = new();
        [ObservableProperty] private ShadowCopyInfo? _selectedShadowCopy;
        [ObservableProperty] private string _shadowStatus = "Copiile de umbră (VSS) se listează doar pentru citire; se cer drepturi de administrator.";

        [RelayCommand]
        private async Task ListShadowCopies()
        {
            ShadowStatus = "Se citesc copiile de umbră (WMI Win32_ShadowCopy)…";
            var r = await Task.Run(() => ShadowCopies.List());
            ShadowCopyList.Clear();
            foreach (var s in r.Items) ShadowCopyList.Add(s);
            SelectedShadowCopy = ShadowCopyList.FirstOrDefault();
            ShadowStatus = r.Message;
        }

        /// <summary>Adds the logs and hives of the chosen copy to the evidence list; at „Pornește analiza” they are copied into the case with the copy recorded in custody.</summary>
        [RelayCommand]
        private async Task ImportFromShadowCopy()
        {
            if (SelectedShadowCopy is not { } copy) { ShadowStatus = "Alegeți întâi o copie de umbră din listă."; return; }
            if (!ShadowCopies.IsAdministrator()) { ShadowStatus = "Nedeterminat: citirea unei copii de umbră cere drepturi de administrator."; return; }
            var files = await Task.Run(() => ShadowCopies.ArtifactPaths(copy));
            foreach (var f in files) if (!ImportFiles.Contains(f)) ImportFiles.Add(f);
            CollectFromThisStation = false;
            ShadowStatus = files.Count == 0
                ? $"Copia {copy.Label} nu conține jurnale sau hive-uri citibile."
                : $"Copia {copy.Label} este ținta analizei: {files.Count} fișiere (jurnale, hive-uri, Prefetch) adăugate la probe. La „Pornește analiza” se copiază în caz, cu originea în custodie.";
        }

        // ---- E1: historical sources in a folder (archived logs, Windows.old) ----

        [RelayCommand]
        private void AddHistoricalFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Folder cu o copie a discului sau cu Windows.old (se caută jurnale arhivate, jurnale și hive-uri vechi)" };
            if (dlg.ShowDialog() != true) return;
            var found = HistoricalSources.Discover(dlg.FolderName);
            foreach (var s in found) if (!ImportFiles.Contains(s.Path)) ImportFiles.Add(s.Path);
            Log += $"Surse istorice găsite: {found.Count} ({found.Count(s => s.Origin.Contains("arhivat"))} jurnale arhivate, {found.Count(s => s.Origin.Contains("Windows.old"))} din Windows.old).{Environment.NewLine}";
        }

        // ---- G3: „Colectează tot” ----

        /// <summary>Runs the complete collection and analysis for the station's role; the result is published once and reused by every page.</summary>
        [RelayCommand]
        private async Task CollectAll()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { CollectAllState.Instance.Status = licenseRefusal; Log += licenseRefusal + Environment.NewLine; return; }
            var plan = CollectAllState.Plan(LogAnalyzer.Core.Services.Edition.StationRoleContext.Role);
            CollectFromThisStation = true;
            // lab 2026-11-10: after "Colectează tot" the assistant still showed "Un folder adus de la stația afectată" (its default) with an empty folder,
            // although the probes had just been collected from this station; the assistant now shows the source that was used
            IntakeFromThisStation = true;
            ProfileIndex = plan.ProfileIndex;
            CollectAllState.Instance.IsRunning = true;
            CollectAllState.Instance.Status = "Colectează tot: " + plan.Description;
            try { await Run(); }
            finally { CollectAllState.Instance.IsRunning = false; }
            if (_result is null) CollectAllState.Instance.Status = "Colectarea nu a produs date: " + OperationStatus;
        }
    }
}
