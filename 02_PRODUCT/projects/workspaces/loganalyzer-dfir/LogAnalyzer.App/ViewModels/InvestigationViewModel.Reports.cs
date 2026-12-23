using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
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

        /// <summary>The report that <see cref="ReportStatus"/> speaks of, for „Deschide raportul” and „Deschide folderul”; "" when the sentence is about something else.</summary>
        [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSavedReport))] private string _savedReportPath = "";
        public bool HasSavedReport => SavedReportPath.Length > 0;

        /// <summary>The two buttons belong to the sentence on the screen: another answer, or another case, takes them away with it.</summary>
        partial void OnReportStatusChanged(string value)
        {
            if (HasSavedReport && !value.Contains(SavedReportPath, StringComparison.Ordinal)) SavedReportPath = "";
        }

        /// <summary>Where a file just written is, in words; a file is named by its full path, as the package for the support is.</summary>
        internal static string SavedIn(string what, string path) => $"{what} în „{path}”.";

        [RelayCommand]
        private void OpenSavedReport() => ShowSaved(ShellOpen.OpenDocument);

        /// <summary>The folder of the report, with the report selected in it.</summary>
        [RelayCommand]
        private void OpenSavedReportFolder() => ShowSaved(ShellOpen.RevealFile);

        private void ShowSaved(Func<string, bool, string?> open)
        {
            if (HasSavedReport && open(SavedReportPath, /* UNC: chosen in the save dialog */ true) is { } notOpened) ReportStatus += " " + notOpened;
        }

        // ---- F3: signing settings (per Windows user, %APPDATA%\LogAnalyzer\report_signing.json; the private key file stays where the operator keeps it) ----
        [ObservableProperty] private string _signingKeyPath = SavedSigning().PrivateKeyPath;
        [ObservableProperty] private string _signerName = SavedSigning().Signer;
        /// <summary>Trusted public keys (base64 SubjectPublicKeyInfo), one per line.</summary>
        [ObservableProperty] private string _trustedKeysText = string.Join(Environment.NewLine, SavedSigning().TrustedPublicKeys);

        /// <summary>The manifest SHA-256 the operator copies from the custody register to authenticate an archive being imported.</summary>
        [ObservableProperty] private string _expectedArchiveSha256 = "";

        /// <summary>For the tests only; one value for each test, because the classes that set it run side by side.</summary>
        internal static string? SigningSettingsPathOverride { get => _signingSettingsPath.Value; set => _signingSettingsPath.Value = value; }
        private static readonly System.Threading.AsyncLocal<string?> _signingSettingsPath = new();

        private readonly SaveGuard _signingGuard = SigningGuard();

        /// <summary>This view model is made once, with the main window: from then on every place that signs asks for the password of a protected key.</summary>
        private static SaveGuard SigningGuard()
        {
            ReportSignature.AskToOpen ??= (key, file) => Views.SigningPasswordWindow.Ask(key, file);
            return new SaveGuard();
        }

        private static string SigningSettingsPath => SigningSettingsPathOverride ?? ReportSigningSettings.DefaultPath;
        private static string? SigningFileProblem() => SaveGuard.Problem(SigningSettingsPath, json =>
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<ReportSigningSettings>(json) is not null; }
            catch (System.Text.Json.JsonException) { return false; }
        });

        /// <summary>True while the fields do not say what the settings file holds, because it could not be read when the page was made.</summary>
        private bool _signingUnread;

        /// <summary>
        /// A settings file that could not be read when the page was made is asked again before a save is refused: this page has no „Reîncarcă”. The first „Salvează” after that only
        /// shows what the file says (the fields left empty and the trusted keys are filled from it), so nothing the operator did not see is written over. Null = nothing to show.
        /// </summary>
        private string? ReadSigningSettingsAgain()
        {
            if (!_signingUnread) return null;
            var inFile = ReportSigningSettings.Load(SigningSettingsPath);
            if (SigningFileProblem() is not null) return null;   // still locked or damaged: the refusal says so
            _signingUnread = false;
            _signingGuard.Loaded(SigningSettingsPath, true);
            if (!File.Exists(SigningSettingsPath)) return null;
            var typed = TypedSigning();
            if (typed.PrivateKeyPath.Length == 0) SigningKeyPath = inFile.PrivateKeyPath;
            if (typed.Signer.Length == 0) SignerName = inFile.Signer;
            TrustedKeysText = string.Join(Environment.NewLine, inFile.TrustedPublicKeys.Concat(typed.TrustedPublicKeys).Distinct(StringComparer.Ordinal));
            var replaced = new System.Collections.Generic.List<string>();
            if (inFile.PrivateKeyPath.Length > 0 && SigningKeyPath.Trim() != inFile.PrivateKeyPath) replaced.Add($"fișierul cheii este „{inFile.PrivateKeyPath}”");
            if (inFile.Signer.Length > 0 && SignerName.Trim() != inFile.Signer) replaced.Add($"semnatarul este „{inFile.Signer}”");
            return "Nu s-a salvat încă nimic: setările semnăturii nu au putut fi citite la deschiderea paginii și au fost citite acum. Câmpurile lăsate goale și cheile de încredere au fost completate din fișier."
                + (replaced.Count > 0 ? $" În fișier {string.Join(" și ", replaced)}; la salvare rămâne ce ați scris dumneavoastră." : "")
                + " Verificați câmpurile, apoi apăsați din nou „Salvează setările semnăturii”.";
        }

        /// <summary>The fields show again what is saved: what was typed and not saved is dropped, as for the parameters of the authentication.</summary>
        internal void ReloadSigningSettings()
        {
            _signingUnread = SigningFileProblem() is not null;
            _signingGuard.Loaded(SigningSettingsPath, !_signingUnread);
            var saved = SavedSigning();
            SigningKeyPath = saved.PrivateKeyPath;
            SignerName = saved.Signer;
            TrustedKeysText = string.Join(Environment.NewLine, saved.TrustedPublicKeys);
        }

        /// <summary>
        /// The settings in force: those of the file, never what is typed in „Setări” and not saved. The keys decide which reports are trusted, and a change of them counts only
        /// after the sealed audit has it (review R12C, F7).
        /// </summary>
        private static ReportSigningSettings SavedSigning() => ReportSigningSettings.Load(SigningSettingsPathOverride);

        /// <summary>What is typed in the fields; only „Salvează setările semnăturii” uses it.</summary>
        private ReportSigningSettings TypedSigning() => new()
        {
            PrivateKeyPath = SigningKeyPath.Trim(), Signer = SignerName.Trim(),
            TrustedPublicKeys = TrustedKeysText.Split(new[] { '\r', '\n', ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };

        [RelayCommand]
        private void SaveSigningSettings()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Log = licenseRefusal; return; }
            if (ReadSigningSettingsAgain() is { } readNow) { ReportStatus = readNow; return; }
            var s = TypedSigning();
            if (_signingGuard.Refusal(SigningSettingsPath, SigningFileProblem(), out var kept, "apăsați din nou „Salvează setările semnăturii”", "Salvează setările semnăturii") is { } refused)
            {
                ReportStatus = refused;
                return;
            }
            s.Save(SigningSettingsPathOverride);
            ReportStatus = kept.TrimStart() + (kept.Length > 0 ? " " : "") + $"Setările semnăturii au fost salvate: {KeyInWords(s, out var bare)}; {RoText.Count(s.TrustedPublicKeys.Count, "cheie de încredere", "chei de încredere")}.";
            // Security audit #20: a legacy bare key is accepted but never silently; the warning names the re-protection command.
            if (bare) ReportStatus += " " + ReportKeyProtection.LegacyBareKeyWarning;
        }

        /// <summary>What the chosen key file will do at the next report. The public key is beside the private one, so the wrong file is easily chosen: said here, not at the first report.</summary>
        private static string KeyInWords(ReportSigningSettings s, out bool bare)
        {
            bare = false;
            const string NotSigned = "rapoartele nu vor fi semnate";
            if (s.PrivateKeyPath.Length == 0) return $"fără cheie de semnare ({NotSigned})";
            if (!s.CanSign) return $"fără cheie de semnare accesibilă ({NotSigned}): fișierul „{s.PrivateKeyPath}” nu există sau mediul lui nu este conectat";
            try
            {
                var text = s.ReadKeyFile();
                if (ReportKeyProtection.NeedsPassphrase(text)) return "la fiecare semnare vi se cere parola cheii";
                using (ReportSignature.LoadPrivateKey(text)) { }
                bare = ReportKeyProtection.IsLegacyBareKey(text);
                return "cheia de semnare este accesibilă";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"fișierul cheii nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')}), deci {NotSigned}"; }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException)
            {
                return $"fișierul ales nu este o cheie privată care se poate folosi aici, deci {NotSigned}; alegeți fișierul cheii private, nu pe cel al cheii publice";
            }
        }

        [RelayCommand]
        private void BrowseSigningKey()
        {
            var dlg = new OpenFileDialog { Title = "Fișierul cheii private de semnare (cheie-privata-….key)", Filter = "Toate fișierele|*.*" };
            if (dlg.ShowDialog() == true) SigningKeyPath = dlg.FileName;
        }

        /// <summary>Signs a report just written, audits it in the case and returns the lines to show: where the report is and whether it is signed.</summary>
        public string SignReport(string pdf, CaseWorkspace? ws, string? signerOverride = null)
        {
            var line = SavedSigning().SignIfConfigured(pdf, signerOverride);
            ws?.Audit("report.signature", $"{Path.GetFileName(pdf)}: {line}");
            SavedReportPath = pdf;
            return SavedIn("Raportul a fost salvat", pdf) + " " + line;
        }

        /// <summary>The verdict of the last „Verifică un raport…”, shown under the button on both pages that have it; "" = nothing was verified yet.</summary>
        [ObservableProperty] private string _verifyStatus = "";
        /// <summary>Its colour: „Good”, „Bad”, „Warn” (nothing is proven).</summary>
        [ObservableProperty] private string _verifyTone = "";

        /// <summary>„Verifică un raport”: against the trusted keys saved in „Setări”.</summary>
        [RelayCommand]
        private void VerifyReport()
        {
            var dlg = new OpenFileDialog { Title = "Raportul de verificat (fișierul .sig trebuie să fie alături)", Filter = "PDF (*.pdf)|*.pdf|Toate fișierele|*.*" };
            if (dlg.ShowDialog() != true) return;
            var (text, tone) = VerdictOf(dlg.FileName);
            VerifyTone = tone;
            VerifyStatus = $"{text} Fișierul verificat: {Path.GetFileName(dlg.FileName)}.";
        }

        public string VerifyReportFile(string pdf) => VerdictOf(pdf).Text;

        internal static (string Text, string Tone) VerdictOf(string pdf)
        {
            var saved = SavedSigning();
            if (saved.Problem is { } unread)
                return ($"Raportul nu a fost verificat: setările semnăturii, cu cheile de încredere, există, dar nu pot fi citite ({unread.TrimEnd('.')}). Deschideți „Setări”, secțiunea „Rapoarte”.", "Warn");
            var r = ReportSignature.Verify(pdf, saved.TrustedPublicKeys);
            var tone = r.NotChecked ? "Warn" : r.Status switch { ReportSignatureStatus.Valid => "Good", ReportSignatureStatus.Modified or ReportSignatureStatus.Invalid => "Bad", _ => "Warn" };
            return (r.Verdict + r.Status switch
            {
                ReportSignatureStatus.Valid => " " + ReportSignature.Meaning,
                ReportSignatureStatus.UnknownKey when saved.TrustedPublicKeys.Count == 0 => " Nu este salvată nicio cheie de încredere: cereți cheia publică celui care a semnat, pe altă cale decât raportul, și puneți-o în „Setări”, secțiunea „Rapoarte”.",
                _ => "",
            }, tone);
        }

        // ---- F10: export with personal data masked ----

        /// <summary>The account that makes the export, without its domain, as a masked report names the investigator.</summary>
        private static string OperatorAccount => LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified.Split('\\').Last();

        /// <summary>
        /// The masker of every masked output of this page. The report, the timeline and the preview each make their own, but all are taught the same things in the same order
        /// (<see cref="InvestigationMasking.MaskerFor"/>), so one analysis has one set of pseudonyms, whichever file is made first.
        /// </summary>
        private static Task<PiiMasker> MaskerOf(InvestigationResult result, RedactionPolicy policy)
        {
            var runs = result.AcquisitionRuns.ToList();   // „Reverifică” can fill the list again meanwhile
            return Task.Run(() => policy.Apply(InvestigationMasking.MaskerFor(result, OperatorAccount, runs)));
        }

        /// <summary>What can go wrong while a masked file is made: a file of the case that cannot be read, or the output that cannot be written.</summary>
        private static bool IsFileProblem(Exception ex) => ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException;

        /// <summary>The case a finished file is of, said when another case was opened while the file was made: a line of one case never reads as one of the case on the page.</summary>
        private string CaseBeside(InvestigationResult result) => ReferenceEquals(result, _result) ? "" : $"Cazul {result.Case.Info.CaseId}: ";

        /// <summary>What may be said about the pseudonyms of two files: the same only while the analysis is the same.</summary>
        internal const string SamePseudonyms =
            "același pseudonim pentru aceeași valoare în raportul și în cronologia mascată ale aceleiași analize; după o analiză nouă, probe noi sau schimbări în registrul de utilizatori numerotarea poate fi alta";

        /// <summary>The names to hide are learned from the whole case before the file is named: the name of the file is masked too.</summary>
        private const string PreparingMask = "Se citește cazul ca să se știe ce nume se ascund…";

        [RelayCommand]
        private async Task ExportMaskedPdf()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            if (_result.Case.IsReadOnly && RedactionReversible) { ReportStatus = "Cazul este doar pentru citire: tabela unei pseudonimizări reversibile nu se poate păstra în el. Alegeți mascarea ireversibilă."; return; }
            var result = _result;   // another case can be opened while this file is made
            var policy = CurrentRedactionPolicy();
            ReportStatus = PreparingMask;
            PiiMasker masker;
            try { masker = await MaskerOf(result, policy); }
            catch (Exception ex) when (IsFileProblem(ex)) { ReportStatus = CaseBeside(result) + "Raportul mascat nu a putut fi făcut: " + ErrorText.Of(ex); return; }
            var audience = (LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex, 0, ReportAudienceLabels.Length - 1);
            var dlg = new SaveFileDialog { FileName = InvestigationMasking.FileName(masker, result.Case.Info, "Raport_", LogAnalyzer.Dfir.Reporting.ReportAudiences.FileSuffix(audience) + $"_{DateTime.Now:yyyyMMdd_HHmm}_mascat.pdf"), Filter = "PDF (*.pdf)|*.pdf", Title = "Raport cu date personale mascate (pentru partajare)" };
            if (dlg.ShowDialog() != true) { ReportStatus = ""; return; }
            var file = dlg.FileName;
            ReportStatus = "Se face raportul mascat…";
            try { InvestigationReportPdf.Write(result, file, masker.User(OperatorAccount), audience: audience, masker: masker); }
            catch (Exception ex) when (IsFileProblem(ex)) { ReportStatus = CaseBeside(result) + "Raportul mascat nu a putut fi făcut: " + ErrorText.Of(ex); return; }
            result.Case.Audit("report.pdf_masked", $"{Path.GetFileName(file)} pseudonime={masker.Mapping.Count}");
            var signed = SignReport(file, result.Case, MaskedSigner(masker));
            ReportStatus = CaseBeside(result) + $"Raport cu date personale mascate ({policy.Describe()}; {RoText.Count(masker.Counts.Values.Sum(), "valoare înlocuită cu un pseudonim", "valori înlocuite cu pseudonime")}; {SamePseudonyms}). " + signed + " " + RecordRedaction(result, policy, masker, "raport PDF", file);
        }

        /// <summary>The signer written into the .sig of a masked export: the configured signer label passed through the masker, else the operator's pseudonym. Never the raw Windows user name.</summary>
        public string MaskedSigner(PiiMasker masker)
        {
            var label = SavedSigning().Signer.Trim();
            var op = OperatorAccount;
            masker.KnownUser(op);
            return label.Length > 0 ? masker.MaskSignerLabel(label) : masker.User(op);   // a person's display name becomes a pseudonym; an organisation label stays
        }

        [RelayCommand]
        private async Task ExportMaskedTimeline()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.CaseLocal, out var licenseRefusal)) { ReportStatus = licenseRefusal; return; }
            if (_result is null) { ReportStatus = "Rulați întâi o investigație sau deschideți un caz."; return; }
            if (_result.Case.IsReadOnly && RedactionReversible) { ReportStatus = "Cazul este doar pentru citire: tabela unei pseudonimizări reversibile nu se poate păstra în el. Alegeți mascarea ireversibilă."; return; }
            var result = _result;   // another case can be opened while this file is made
            var policy = CurrentRedactionPolicy();
            ReportStatus = PreparingMask;
            PiiMasker masker;
            try { masker = await MaskerOf(result, policy); }
            catch (Exception ex) when (IsFileProblem(ex)) { ReportStatus = CaseBeside(result) + "Cronologia mascată nu a putut fi făcută: " + ErrorText.Of(ex); return; }
            var dlg = new SaveFileDialog { FileName = InvestigationMasking.FileName(masker, result.Case.Info, "Cronologie_", "_mascata.csv"), Filter = "CSV (*.csv)|*.csv", Title = "Cronologie cu date personale mascate" };
            if (dlg.ShowDialog() != true) { ReportStatus = ""; return; }
            var file = dlg.FileName;
            ReportStatus = "Se face cronologia mascată…";
            try { await Task.Run(() => LogAnalyzer.Dfir.IO.TimelineCsv.Write(file, result.Timeline.Select(masker.Mask).ToList())); }
            catch (Exception ex) when (IsFileProblem(ex)) { ReportStatus = CaseBeside(result) + "Cronologia mascată nu a putut fi făcută: " + ErrorText.Of(ex); return; }
            result.Case.Audit("timeline.export_masked", $"{Path.GetFileName(file)} rows={result.Timeline.Count} pseudonime={masker.Mapping.Count}");
            ReportStatus = CaseBeside(result) + SavedIn("Cronologia mascată a fost salvată", file) + $" {RoText.Count(result.Timeline.Count, "rând", "rânduri")}, {policy.Describe()}, {RoText.Count(masker.Counts.Values.Sum(), "valoare înlocuită", "valori înlocuite")} ({SamePseudonyms}). "
                + RecordRedaction(result, policy, masker, "cronologie CSV", file);
        }

        // ---- master plan 6.15: redaction policy, preview, record and reveal ----

        [ObservableProperty] private bool _redactionReversible;
        [ObservableProperty] private bool _maskUsers = true;
        [ObservableProperty] private bool _maskHosts = true;
        [ObservableProperty] private bool _maskAddresses = true;
        [ObservableProperty] private bool _maskEmails = true;
        [ObservableProperty] private bool _maskSids = true;
        [ObservableProperty] private bool _maskSerials = true;
        /// <summary>The line under the boxes: what the mask does not reach, for the report and for the timeline alike; an empty line (another case on the page) is that sentence again.</summary>
        [ObservableProperty] private string _redactionPreviewLine = RedactionPolicy.NotSeen;
        partial void OnRedactionPreviewLineChanged(string value) { if (value.Length == 0) RedactionPreviewLine = RedactionPolicy.NotSeen; }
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
        private string RecordRedaction(InvestigationResult result, RedactionPolicy policy, PiiMasker masker, string kind, string output)
        {
            try
            {
                var rec = Redactions.Record(result.Case, policy, masker, kind, output, LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified);
                FillRedactionRecords();
                return $"Înregistrarea {rec.Id} păstrează politica și amprenta exportului" + (rec.MappingFile.Length > 0 ? "; tabela pseudonimelor este criptată pentru contul dumneavoastră." : "; nu există tabelă: exportul nu se poate inversa.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
            {
                return "ATENȚIE: exportul a fost salvat, dar înregistrarea redactării nu a putut fi scrisă: " + ErrorText.Of(ex);
            }
        }

        internal void FillRedactionRecords()
        {
            RedactionRecords.Clear();
            if (_result is null) return;
            foreach (var r in Redactions.List(_result.Case))
                RedactionRecords.Add($"{r.Id} · {LogAnalyzer.Dfir.Language.CaseClock.AtText(r.Utc)} · {r.Kind} {r.OutputName} · {(r.Mode == RedactionMode.Reversible ? "reversibilă" : "ireversibilă")} · "
                    + string.Join(", ", r.Masked.Select(RedactionPolicy.Name)) + $" · {RoText.Count(r.Counts.Values.Sum(), "valoare", "valori")} · de {r.Operator}");
        }

        [RelayCommand]
        private async Task PreviewRedaction()
        {
            RedactionPreviewRows.Clear();
            if (_result is not { } result) { RedactionPreviewLine = "Rulați întâi o investigație sau deschideți un caz."; return; }
            var policy = CurrentRedactionPolicy();
            RedactionPreviewLine = "Se face previzualizarea…";
            System.Collections.Generic.List<RedactionPreviewRow> rows;
            try
            {
                var masker = await MaskerOf(result, policy);
                rows = await Task.Run(() => Redactions.Preview(result.Timeline, result.Findings, masker));
            }
            catch (Exception ex) when (IsFileProblem(ex)) { RedactionPreviewLine = "Previzualizarea nu a putut fi făcută: " + ErrorText.Of(ex); return; }
            if (!ReferenceEquals(result, _result)) return;   // another case is on the page now
            foreach (var row in rows) RedactionPreviewRows.Add(row);
            RedactionPreviewLine = RedactionPreviewRows.Count == 0
                ? $"Previzualizare ({policy.Describe()}): nimic de înlocuit în primele rânduri. {RedactionPolicy.NotSeen}"
                : $"Previzualizare ({policy.Describe()}): {(RedactionPreviewRows.Count == 1 ? "un rând care se schimbă" : $"primele {RoText.Count(RedactionPreviewRows.Count, "rând", "rânduri")} care se schimbă")}. Probele și analiza cazului nu se modifică; se schimbă doar fișierul exportat. {RedactionPolicy.NotSeen}";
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
                var signing = SavedSigning();
                var caseData = _result.Case;
                CaseArchiveResult? exported = null;
                if (LogAnalyzer.UI.Services.ExportAudit.Run(caseData.Info.CaseId, "zip-case", _result.Findings.Count, dlg.FileName,
                        () => exported = CaseArchive.Export(caseData, dlg.FileName, signing: signing)) is { } refused) { ReportStatus = refused; return; }
                var a = exported!;
                var check = CaseArchive.Verify(a.ZipPath, a.ManifestSha256, signing.TrustedPublicKeys);
                var unsigned = signing.Problem is { } unread ? $"setările semnăturii există, dar nu pot fi citite ({unread.TrimEnd('.')})" : a.SignNote;
                ReportStatus = SavedIn("Arhiva a fost salvată", a.ZipPath) + (check.Ok ? " Este verificată: " : " VERIFICAREA EI A EȘUAT: ") +
                               $"{RoText.Count(a.FileCount, "fișier", "fișiere")}; SHA-256 manifest {a.ManifestSha256}; SHA-256 arhivă {a.ZipSha256} (și în {Path.GetFileName(CaseArchive.SidecarPath(a.ZipPath))}). " +
                               (a.Signed ? "Manifestul este semnat digital (manifest.json.sig). " : "Arhiva NU este semnată (" + unsigned + "): la import va trebui autentificată cu SHA-256 al manifestului. ") +
                               "README.txt din arhivă arată cum se verifică fără LogAnalyzer (Get-FileHash, certutil). Treceți SHA-256 al manifestului în registrul de custodie.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { ReportStatus = "Arhiva nu a putut fi creată: " + ErrorText.Of(ex); }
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
                var trusted = SavedSigning().TrustedPublicKeys;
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { ReportStatus = "Arhiva nu a putut fi importată: " + ErrorText.Of(ex); }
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
            if (IntakeFromThisStation) IntakeFolder = "";   // a folder chosen before this station does not come back with the copy (T14-2)
            CollectFromThisStation = false;
            ShadowStatus = files.Count == 0
                ? $"Copia {copy.Label} nu conține jurnale sau hive-uri citibile."
                : $"Copia {copy.Label} este ținta analizei: {(files.Count == 1 ? "un fișier (jurnal, hive sau Prefetch) adăugat" : RoText.Count(files.Count, "fișier", "fișiere") + " (jurnale, hive-uri, Prefetch) adăugate")} la probe. La „Pornește analiza” se copiază în caz, cu originea în custodie.";
        }

        // ---- E1: historical sources in a folder (archived logs, Windows.old) ----

        [RelayCommand]
        private void AddHistoricalFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Folder cu o copie a discului sau cu Windows.old (se caută jurnale arhivate, jurnale și hive-uri vechi)" };
            if (dlg.ShowDialog() != true) return;
            var found = HistoricalSources.Discover(dlg.FolderName);
            AddBrought(found.Select(s => s.Path));
            Log += $"Surse istorice găsite: {found.Count} (jurnale arhivate: {found.Count(s => s.Origin.Contains("arhivat"))}, din Windows.old: {found.Count(s => s.Origin.Contains("Windows.old"))}).{Environment.NewLine}";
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
            ImportFiles.Clear();      // files chosen earlier for another folder are not evidence of this station
            CollectAllState.Instance.IsRunning = true;
            CollectAllState.Instance.Status = "Colectează tot: " + plan.Description;
            try { await Run(); }
            finally { CollectAllState.Instance.IsRunning = false; }
            if (_result is null) CollectAllState.Instance.Status = "Colectarea nu a produs date: " + OperationStatus;
        }
    }
}
