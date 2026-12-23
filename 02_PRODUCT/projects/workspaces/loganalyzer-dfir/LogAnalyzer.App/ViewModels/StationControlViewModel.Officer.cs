using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.Services;
using Microsoft.Win32;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// Owner decisions 2026-10-16 on the control page: the anchor code of the application's audit log (shown, copied, exported for a CD-R, the previous one
    /// typed from the paper and checked as A11), the security officer's qualified signature of the report (smart card, in the application or in Adobe), its
    /// verification against the fingerprint on the proces-verbal, the officer list (by certificate) and the import of qualified CA certificates and CRLs.
    /// </summary>
    public partial class StationControlViewModel
    {
        /// <summary>The anchor code from the signed proces-verbal of the previous control, typed by the officer. Empty by default on purpose.</summary>
        [ObservableProperty] private string _previousAnchorCode = "";
        /// <summary>The code the station proposes (last "audit.anchor" in its own log): shown only after an explicit click, labelled unsafe.</summary>
        [ObservableProperty] private string _stationAnchorHint = "";
        [ObservableProperty] private string _officerStatus = ControlReportPdf.OfficialLabel + ".";
        [ObservableProperty] private string _officerInfo = "";
        [ObservableProperty] private string _verifyFingerprint = "";
        [ObservableProperty] private string _verifyResult = "";

        private const string UnsignedOfficerStatus = ControlReportPdf.OfficialLabel + ". Ofițerul de securitate semnează cu cardul: „Semnează ca ofițer de securitate”.";

        /// <summary>Trust anchors, revocation lists and the officer list are changed only by an administrator (checked again in the core methods).</summary>
        public bool MayChangeTrust => OperatorIdentity.MayEditAdministration;
        public string TrustRightNotice => MayChangeTrust ? ""
            : "Ofițerii de securitate, certificatele autorității de certificare și listele de revocare pot fi schimbate doar de un administrator autentificat în aplicație.";

        internal void RefreshTrustRight() { OnPropertyChanged(nameof(MayChangeTrust)); OnPropertyChanged(nameof(TrustRightNotice)); }

        /// <summary>The report generated last in this session (the one "Semnează ca ofițer de securitate" signs).</summary>
        private string? _lastReportPdf;

        public string AnchorLine => _report?.Anchor?.Line ?? "";
        public bool HasAnchor => _report?.Anchor is not null;

        public string PreviousAnchorHelp =>
            "Scrieți codul de ancorare de pe procesul-verbal semnat al controlului anterior (4 grupe de 5 caractere). Aplicația verifică dacă jurnalul ei a rămas același de atunci (verificarea A11). " +
            "Lăsați gol la primul control.";

        private static string? AuditLogPath()
        {
            try { return AuthApp.Service.AuditPath; }
            catch (InvalidOperationException) { return null; }
        }

        private static QualifiedSignatureTrust Trust() => QualifiedSignatureTrust.FromDirectory();

        /// <summary>Officer, trust and anchor events carry the state of the officer store and the trust folder, so A13 sees files changed outside the application.</summary>
        internal static void RecordOfficerEvent(string ev, string detail) => AuthApp.Record(ev, detail + "; " + OfficerState.Current().Detail);

        /// <summary>Set only by "Folosește codul propus de stație (nesigur)"; any edit of the field by the officer clears it. A11 and A13 read this, never a value comparison.</summary>
        private bool _codeFromStation;
        private bool _applyingStationCode;
        internal bool PreviousCodeFromStation => _codeFromStation;

        partial void OnPreviousAnchorCodeChanged(string value)
        {
            // what was said about the station's proposal is not true of a code written by hand
            if (!_applyingStationCode) { _codeFromStation = false; StationAnchorHint = ""; }
            OnPropertyChanged(nameof(PlannedPeriod));   // the paper code moves the start of the one-click control's period
        }

        /// <summary>Puts the station's own suggestion in the field, marked as coming from the station (unsafe).</summary>
        internal void ApplyStationCode(string code)
        {
            _applyingStationCode = true;
            try { PreviousAnchorCode = code; _codeFromStation = code.Length > 0; }
            finally { _applyingStationCode = false; }
        }

        [RelayCommand]
        private void UseStationAnchorCode()
        {
            var log = AuditLogPath();
            var code = log is null ? "" : AuditAnchor.LastRecorded(log);
            if (code.Length == 0) { StationAnchorHint = NoStationCode(PreviousControls.Count); return; }
            ApplyStationCode(code);
            StationAnchorHint = $"S-a completat codul propus de stație (nesigur): {code}. Rezultatul A11 va spune că nu a fost tastat de pe procesul-verbal, iar A13 nu se poate stabili. Ca să fie sigur, scrieți codul de pe hârtie.";
        }

        internal static string NoStationCode(int savedControls) => savedControls == 0
            ? "Stația nu are un cod propus (niciun control anterior înregistrat)."
            : "Jurnalul aplicației nu are un cod de ancorare de propus. Scrieți codul de pe procesul-verbal anterior.";

        /// <summary>True when the code to check came from the station's suggestion (explicit button), false when the officer typed it.</summary>
        private bool PreviousCodeIsStationHint() => _codeFromStation;

        /// <summary>Before the facts are evaluated: A11 (previous code, typed or proposed) and A13 (officer list changes since that anchor, or in the period).</summary>
        private void PrepareAnchorFacts(StationFacts facts, string auditPath, string previousCode, bool fromStation)
        {
            facts.PreviousAnchor = AuditAnchor.Verify(auditPath, previousCode);
            facts.PreviousAnchorFromStation = fromStation;
            // A13: the baseline is the anchor TYPED from the paper (never the code the station proposes)
            // a code typed from paper that the log no longer contains is said as such (see A11), never as "no code typed"
            var noBaseline = AnchoredInstallDate.NoBaselineReason(facts.PreviousAnchor, fromStation);
            long? paperSeq = noBaseline is null ? facts.PreviousAnchor.MatchedSeq : null;
            try { facts.OfficerAssessment = OfficerState.Assess(auditPath, paperSeq, OfficerState.Current().Detail, noBaseline); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { facts.OfficerAssessment = null; }
            try { facts.InstallAtPaperAnchor = AnchoredInstallDate.For(auditPath, facts.PreviousAnchor, fromStation); facts.CurrentChain = AuditAnchor.ChainIdentityOf(auditPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { facts.InstallAtPaperAnchor = null; }
        }

        /// <summary>After the control: the anchor of the head of the audit log, recorded in the log itself ("audit.anchor"), and the trusted officers to print. Returns why no code was issued.</summary>
        private string? AfterControlAnchor()
        {
            if (_report is null) return null;
            var w = RecordAnchor("control");
            _report.Anchor = w?.Anchor;
            if (w?.Anchor is not null && !_codeFromStation) StationAnchorHint = "";   // „stația nu are un cod” stopped being true
            _report.AnchoredState = w?.Stored;
            var officers = OfficerStore.Shared.TryLoad(out var officersProblem);
            if (officersProblem is not null) UnreadControlInputs.Record(_report.Facts, [new UnreadInput(UnreadControlInputs.Officers, officersProblem)]);
            _report.RegisteredOfficers = OfficerFlows.Trusted(officers);
            OfficerStatus = UnsignedOfficerStatus;
            OnPropertyChanged(nameof(AnchorLine)); OnPropertyChanged(nameof(HasAnchor));
            return w?.Error;
        }

        /// <summary>Takes the anchor of the log head now and records it as "audit.anchor" (the event comes after the anchored entry, so the code stays valid).</summary>
        private static AnchorWriteResult? RecordAnchor(string reason)
        {
            var log = AuditLogPath();
            if (log is null) return null;
            try
            {
                // the anchored state (install date, chain identity, officer state) goes in first, so it is the anchored entry and the paper code covers it;
                // if it cannot be written, no anchor code is issued
                var install = LogAnalyzer.Dfir.Windows.Acquisition.AppInstallTraces.ReadInstall();
                return AnchorWriter.Write(log, AuthApp.Record, install.Utc, install.Basis, OfficerState.Current().Detail, reason);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new AnchorWriteResult(null, null, "Codul de ancorare nu a fost emis: " + ErrorText.Of(ex)); }
        }

        [RelayCommand]
        private void CopyAnchorCode()
        {
            if (_report?.Anchor is not { } a) { Status = "Rulați întâi controlul: codul de ancorare apare la sfârșitul lui."; return; }
            try { PutOnClipboard(a.Code); Status = $"Codul de ancorare {a.Code} a fost copiat; treceți-l pe procesul-verbal."; }
            catch (System.Runtime.InteropServices.COMException) { Status = "Clipboard-ul este ocupat de alt program; încercați din nou."; }
        }

        // apart: the refusal above must not need the clipboard's assembly (not loadable in the Linux tests)
        private static void PutOnClipboard(string text) => Clipboard.SetText(text);

        [RelayCommand]
        private void ExportAnchor()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            var log = AuditLogPath();
            if (log is null) { Status = "Jurnalul aplicației nu este disponibil (autentificarea nu este pornită)."; return; }
            // usability 2026-10-16: the dialog starts in the folder used last time
            var folder = PickFolder("Alegeți unde se copiază jurnalul aplicației (apoi ardeți folderul pe un CD-R)", LogAnalyzer.Dfir.Language.FolderMemory.AnchorExport);
            if (folder is null) return;
            try
            {
                // review of PR #298: the copy of the log leaves the station audited first (every file listed), refused when the audit cannot be written
                var now = DateTimeOffset.UtcNow;
                AnchorExport? exported = null;
                var dest = Path.Combine(folder, AuditAnchor.ExportFolderName(now));
                if (ExportAudit.RunBundle(ExportAudit.LiveCaseId, "jurnal-cd-r", dest, [Path.GetFileName(log), Path.GetFileName(HashChain.HeadPath(log)) + " (dacă există)", Path.GetFileName(HashChain.IntentPath(log)) + " (dacă există)", "ancorare.txt"],
                        () => { exported = AuditAnchor.Export(log, folder, Environment.MachineName, now); return Directory.GetFiles(exported.Folder); }) is { } refused)
                { Status = "Copierea jurnalului nu s-a făcut: " + refused; return; }
                var x = exported!;
                AuthApp.Record(OperationAudit.AnchorExported, OperationAudit.AnchorExportedDetail(x.Anchor.Seq, x.Anchor.Code, x.LogSha256, x.Folder));
                OfficerInfo = $"Jurnalul aplicației a fost copiat în {x.Folder}.{Environment.NewLine}{x.Anchor.Line}. SHA-256 al copiei: {x.LogSha256}.{Environment.NewLine}" +
                              "Ardeți folderul pe un CD-R (se scrie o singură dată), notați pe disc data și stația și predați-l ofițerului de securitate.";
                Status = "Jurnalul aplicației a fost copiat pentru CD-R.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Status = "Copierea jurnalului nu s-a putut face: " + ErrorText.Of(ex); }
        }

        internal const string NoCard = "Nu am găsit niciun card. Introduceți cardul în cititor și apăsați din nou.";

        /// <summary>The qualified signing certificate on the inserted card, picked when there are several; null with the reason in Status.</summary>
        private X509Certificate2? PickCardCertificate(string heading)
        {
            System.Collections.Generic.List<X509Certificate2> certs;
            try { certs = OfficerFlows.CardSigningCertificates(AuthApp.Cards, DateTimeOffset.UtcNow); }
            catch (CardException ex) { Status = $"{NoCard} (Cauza tehnică: {ErrorText.Of(ex).TrimEnd('.')}.)"; return null; }
            if (certs.Count == 0)
            {
                Status = NoCard + " (Dacă este introdus, pe el nu s-a găsit un certificat de semnătură calificată, cu utilizarea „nerepudiere”.)";
                return null;
            }
            return LogAnalyzer.UI.Views.CertificatePickerWindow.Pick(heading, certs);
        }

        [RelayCommand]
        private void SignAsOfficer() => AnswerBeside(officer: true, SignAsOfficerNow);

        private void SignAsOfficerNow()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (_report is null) { Status = "Rulați întâi controlul."; return; }
            var pdf = SavedReport();
            if (pdf is null) return;
            string signedPath;
            OfficialVerification? v = null;
            var notDone = new System.Collections.Generic.List<string>();
            try
            {
                if ((SignReportFile ?? SignWithCard)(pdf) is not var (path, verdict)) return;
                (signedPath, v) = (path, verdict);
            }
            catch (SignedButNotVerifiedException ex)
            {
                signedPath = ex.SignedPath;
                notDone.Add("verificarea semnăturii nu s-a putut face: " + ErrorText.Of(ex));
                notDone.Add("semnarea nu a fost trecută în jurnalul de audit (se trece după verificare: „Verifică raport semnat…”)");
            }
            catch (Exception ex) when (SigningFailure(ex)) { Status = "Raportul NU a fost semnat: " + ErrorText.Of(ex); return; }

            // the signed file is on disk: what fails from here on is named apart and never takes the signature back
            _anchorAfterSigning = "";
            if (v is not null) notDone.AddRange(AfterVerification(Path.GetFileName(signedPath), v));
            OfficerStatus = v is null ? "Raport semnat de ofițerul de securitate; semnătura NU a fost încă verificată."
                : $"Raport semnat de ofițerul de securitate {v.SignerName}. Verificare: {v.VerdictWord} — {v.Headline}.";
            OfficerInfo = string.Join(Environment.NewLine, new[]
            {
                $"Raportul semnat: {signedPath}", v?.ToPlainText() ?? "", AnchorAfterSigningText(),
                notDone.Count == 0 ? "" : "Semnătura rămâne pe raport, dar după semnare nu s-au putut face: " + string.Join("; ", notDone) + ".",
            }.Where(l => l.Length > 0));
            Status = (v?.Verdict == OfficialVerdict.Invalid ? $"Raportul a fost semnat, dar verificarea spune că semnătura NU este valabilă: {v.Headline}." : "Raportul a fost semnat cu certificatul calificat de pe card.")
                + (notDone.Count == 0 ? "" : $" ATENȚIE, după semnare nu s-au putut face: {string.Join("; ", notDone)}. Raportul semnat este în {signedPath}.");
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(signedPath) is { } notOpened) Status += " " + notOpened;
        }

        private static bool SigningFailure(Exception ex) =>
            ex is CryptographicException or InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException;

        /// <summary>Replaces the card in tests: signs the given PDF, or returns null with the reason in Status.</summary>
        internal Func<string, (string SignedPath, OfficialVerification Verdict)?>? SignReportFile { get; set; }

        private (string SignedPath, OfficialVerification Verdict)? SignWithCard(string pdf)
        {
            var cert = PickCardCertificate("Semnează ca ofițer de securitate");
            if (cert is null) return null;
            var officers = OfficerList.TryLoad(out var officersProblem);
            if (officersProblem is not null) { Status = "Raportul NU a fost semnat. " + UnreadControlInputs.Sentence(UnreadControlInputs.Officers, officersProblem); return null; }
            return OfficerFlows.SignReport(pdf, cert, OfficerFlows.Trusted(officers), OfficerFlows.GeneratedReportHashes(AuditLogPath()), Trust(), Environment.MachineName, DateTimeOffset.UtcNow);
        }

        private string _anchorAfterSigning = "";
        private string AnchorAfterSigningText() => _anchorAfterSigning.Length == 0 ? "" : "Cod de ancorare după semnare (treceți-l pe procesul-verbal): " + _anchorAfterSigning;

        /// <summary>
        /// A signed report that is not INVALID is recorded in the sealed audit, then the log is anchored again so the code covers the signature event. Returns what of
        /// this could not be done, in words: never thrown over the signature, never written where the anchor code is expected.
        /// </summary>
        private System.Collections.Generic.List<string> AfterVerification(string file, OfficialVerification v)
        {
            var notDone = new System.Collections.Generic.List<string>();
            _anchorAfterSigning = "";
            if (v.Verdict == OfficialVerdict.Invalid) return notDone;
            const string NotAudited = "semnarea nu a putut fi trecută în jurnalul de audit al aplicației";
            try
            {
                if (!RecordSigned(OperationAudit.ReportOfficerSigned, OperationAudit.OfficerSignedDetail(file, v.OriginalSha256, v.SignedSha256, v.SignerFingerprint, v.SignerName, v.VerdictWord)))
                    notDone.Add(NotAudited);
            }
            catch (Exception ex) when (SigningFailure(ex)) { notDone.Add($"{NotAudited} ({ErrorText.Of(ex).TrimEnd('.')})"); }
            AnchorWriteResult? w;
            try { w = RecordAnchor("report.officer_signed"); }
            catch (Exception ex) when (SigningFailure(ex)) { w = new AnchorWriteResult(null, null, ErrorText.Of(ex)); }
            if (w?.Anchor is not { } a) { notDone.Add("codul de ancorare de după semnare nu a fost emis" + (w?.Error is { } why ? $" ({why.TrimEnd('.')})" : " (jurnalul aplicației nu este disponibil)")); return notDone; }
            _anchorAfterSigning = a.Line;
            if (_report is not null) { _report.Anchor = a; _report.AnchoredState = w.Stored; OnPropertyChanged(nameof(AnchorLine)); OnPropertyChanged(nameof(HasAnchor)); }
            return notDone;
        }

        /// <summary>Writes the signing in the sealed audit; replaceable by tests (false = not written, an exception = the audit itself failed).</summary>
        internal Func<string, string, bool> RecordSigned { get; set; } = AuthApp.Record;

        [RelayCommand]
        private void VerifySignedReport()
        {
            var dlg = new OpenFileDialog { Title = "Alegeți raportul semnat de ofițerul de securitate (PDF)", Filter = "PDF (*.pdf)|*.pdf" };
            if (LogAnalyzer.Dfir.Language.FolderMemory.Shared.Get(LogAnalyzer.Dfir.Language.FolderMemory.SignedReport) is { } last) dlg.InitialDirectory = last;
            if (dlg.ShowDialog() != true) return;
            LogAnalyzer.Dfir.Language.FolderMemory.Shared.Remember(LogAnalyzer.Dfir.Language.FolderMemory.SignedReport, dlg.FileName);
            if (VerifyFingerprint.Trim().Length > 0 && OfficerFingerprint.Normalize(VerifyFingerprint).Length == 0)
            { VerifyResult = "Amprenta scrisă nu are forma corectă: 64 de caractere 0-9 și A-F (de regulă 16 grupe de 4), exact ca pe procesul-verbal."; return; }
            var officers = OfficerStore.Shared.TryLoad(out var officersProblem);
            if (officersProblem is not null) { VerifyResult = UnreadControlInputs.Sentence(UnreadControlInputs.Officers, officersProblem) + " Verificarea nu s-a făcut."; return; }
            try
            {
                var v = OfficialReportVerifier.Verify(File.ReadAllBytes(dlg.FileName), SignedCmsVerifier.Instance, OfficerFlows.GeneratedReportHashes(AuditLogPath()),
                                                      OfficerFlows.Trusted(officers), VerifyFingerprint, Trust());
                var notDone = AfterVerification(Path.GetFileName(dlg.FileName), v);
                VerifyResult = v.ToPlainText() + (AnchorAfterSigningText() is { Length: > 0 } t ? Environment.NewLine + t : "")
                    + (notDone.Count == 0 ? "" : Environment.NewLine + "Verificarea de mai sus rămâne valabilă, dar nu s-au putut face: " + string.Join("; ", notDone) + ".");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { VerifyResult = "Fișierul nu poate fi citit: " + ErrorText.Of(ex); }
            catch (InvalidOperationException ex) { VerifyResult = "Verificarea nu s-a făcut: " + ErrorText.Of(ex); }
        }

        [RelayCommand]
        private void ImportOfficerTrust()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (!MayChangeTrust) { Status = TrustRightNotice; return; }
            var dlg = new OpenFileDialog { Title = "Certificatele autorității de certificare calificate (CA) și listele de revocare (CRL)", Multiselect = true,
                                           Filter = "Certificate și CRL (*.cer;*.crt;*.der;*.pem;*.crl)|*.cer;*.crt;*.der;*.pem;*.crl|Toate fișierele|*.*" };
            if (dlg.ShowDialog() != true) return;
            var done = new System.Collections.Generic.List<string>();
            foreach (var f in dlg.FileNames)
            {
                try
                {
                    var kind = QualifiedSignatureTrust.Import(f);
                    done.Add($"{Path.GetFileName(f)}: {kind}");
                    RecordOfficerEvent(OperationAudit.OfficerTrustImported, $"file={Path.GetFileName(f)}; kind={kind}; sha256={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}");
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) { done.Add($"{Path.GetFileName(f)}: NU — {ErrorText.Of(ex)}"); }
            }
            OfficerInfo = "Import pentru verificarea semnăturii calificate:" + Environment.NewLine + string.Join(Environment.NewLine, done);
            Status = "Importul certificatelor CA / listelor de revocare s-a încheiat.";
        }

        /// <summary>
        /// "Ofițeri de securitate…": registers the certificate from the inserted card or from a file (.cer, or a PDF the officer signed); with no officer yet it is the
        /// first one (fingerprint on the proces-verbal), otherwise a request is generated and signed right away by a registered officer's card. Choosing a request
        /// PDF that was signed elsewhere (Adobe) completes it.
        /// </summary>
        [RelayCommand]
        private void ManageOfficers() => AnswerBeside(officer: true, ManageOfficersNow);

        private void ManageOfficersNow()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (!MayChangeTrust) { Status = TrustRightNotice; return; }
            var store = OfficerStore.Shared;
            var data = store.TryLoad(out var storeProblem);   // always re-read before changing
            if (storeProblem is not null) { Status = UnreadControlInputs.Sentence(UnreadControlInputs.Officers, storeProblem) + " Nu s-a schimbat nimic."; return; }
            try
            {
                X509Certificate2? cert = null;
                System.Collections.Generic.List<X509Certificate2> card = [];
                var cardProblem = "";
                try { card = OfficerFlows.CardSigningCertificates(AuthApp.Cards, DateTimeOffset.UtcNow); } catch (CardException ex) { cardProblem = ErrorText.Of(ex).TrimEnd('.'); }
                // the officers the station knows are shown first: this is what most people open the button for
                if (card.Count == 0) OfficerInfo = OfficersKnown(data, cardProblem);
                if (card.Count > 0 && MessageBox.Show($"Înregistrați certificatul de semnătură de pe cardul introdus ({OfficerFingerprint.CommonName(card[0])})?\nNu = alegeți un fișier (certificat sau PDF semnat).",
                                                      "Ofițeri de securitate", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    cert = LogAnalyzer.UI.Views.CertificatePickerWindow.Pick("Certificatul ofițerului care se înregistrează", card);
                else
                {
                    if (!AskOfficerFile(OfficersKnown(data, cardProblem) + Environment.NewLine + Environment.NewLine + OfficerFileExplained))
                    { Status = "Nu s-a înregistrat niciun ofițer; nu s-a schimbat nimic."; return; }
                    var dlg = new OpenFileDialog { Title = "Certificatul ofițerului (.cer) sau un PDF semnat de el; o cerere semnată se finalizează tot de aici",
                                                   Filter = "Certificat sau PDF semnat (*.cer;*.crt;*.der;*.pem;*.pdf)|*.cer;*.crt;*.der;*.pem;*.pdf|Toate fișierele|*.*" };
                    if (dlg.ShowDialog() != true) return;
                    var bytes = File.ReadAllBytes(dlg.FileName);
                    if (bytes.AsSpan().StartsWith("%PDF-"u8) && data.Pending.Count > 0 && PdfSignatureCheck.Check(bytes, SignedCmsVerifier.Instance) is { Problem: null } check
                        && data.Pending.Any(p => check.OriginalLengthFor(p.RequestSha256) is not null))
                    {
                        Complete(store, data, bytes);
                        return;
                    }
                    cert = OfficerFlows.CertificateFromFile(dlg.FileName);
                }
                if (cert is null) return;
                var identity = OfficerRegistry.Identity(cert);
                if (data.Officers.Count == 0)
                {
                    var row = OfficerRegistry.RegisterFirst(data, identity, DateTimeOffset.UtcNow);
                    store.Save(data);
                    RecordOfficerEvent(OperationAudit.OfficerRegistered, OperationAudit.OfficerRegisteredDetail(row.Fingerprint, row.Name, row.Basis, ""));
                    OfficerInfo = $"Primul ofițer de securitate: {row.Name}{Environment.NewLine}AMPRENTA CERTIFICATULUI: {row.Fingerprint}{Environment.NewLine}" +
                                  "Treceți amprenta pe procesul-verbal și semnați lângă ea. La verificare, semnătura se compară cu amprenta de pe hârtie.";
                    MessageBox.Show($"Amprenta certificatului ofițerului {row.Name}:\n\n{row.Fingerprint}\n\nTreceți-o pe procesul-verbal și semnați lângă ea.", "Primul ofițer de securitate", MessageBoxButton.OK, MessageBoxImage.Information);
                    Status = "Primul ofițer de securitate a fost înregistrat.";
                    return;
                }
                Directory.CreateDirectory(store.RequestsDir);
                var requestPath = Path.Combine(store.RequestsDir, $"Cerere_ofiter_{OfficerFingerprint.Normalize(identity.Fingerprint)[..16]}_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}.pdf");
                OfficerRequestPdf.Write(requestPath, identity, Environment.MachineName, DateTimeOffset.UtcNow, MarkingLevel);
                var pending = OfficerRegistry.AddRequest(data, identity, requestPath, DateTimeOffset.UtcNow);
                store.Save(data);
                RecordOfficerEvent(OperationAudit.OfficerRequested, $"cert_fingerprint={pending.Fingerprint}; name={OperationAudit.Value(pending.Name)}; request_sha256={pending.RequestSha256}");
                OfficerInfo = $"Cererea de înregistrare pentru {identity.Name} (amprenta {identity.Fingerprint}) este în {requestPath}. Un ofițer deja înregistrat trebuie să o semneze cu cardul lui.";
                if (MessageBox.Show("Cererea trebuie semnată de un ofițer de securitate deja înregistrat.\nEste prezent acum, cu cardul în cititor?\nNu = cererea se semnează mai târziu (aici sau în Adobe) și se alege apoi din acest buton.",
                                    "Aprobarea unui ofițer înregistrat", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                { Status = "Cererea de înregistrare a fost generată și așteaptă semnătura unui ofițer înregistrat."; return; }
                var approver = PickCardCertificate("Ofițerul care aprobă");
                if (approver is null) return;
                var signed = OfficerFlows.Sign(File.ReadAllBytes(requestPath), approver, Environment.MachineName, "Aprobarea inregistrarii unui ofiter de securitate", DateTimeOffset.UtcNow);
                File.WriteAllBytes(Path.ChangeExtension(requestPath, null) + "_semnata.pdf", signed);
                Complete(store, data, signed);
            }
            catch (Exception ex) when (ex is CryptographicException or InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException or FormatException)
            {
                Status = "Ofițerul NU a fost înregistrat: " + ErrorText.Of(ex);
            }
        }

        internal const string OfficerFileExplained =
            "Ca să înregistrați un ofițer fără card, se cere un fișier: certificatul lui de semnătură (.cer) sau un PDF semnat de el. O cerere de înregistrare deja semnată se finalizează tot așa.";

        internal static string OfficersKnown(OfficerStoreData data, string cardProblem)
        {
            var head = cardProblem.Length == 0 ? "Nu am găsit niciun card cu certificat de semnătură." : $"Cardul nu a putut fi citit ({cardProblem}).";
            var list = data.Officers.Count == 0 ? "Stația nu cunoaște încă niciun ofițer de securitate."
                : "Ofițeri de securitate cunoscuți de această stație:" + Environment.NewLine + string.Join(Environment.NewLine, data.Officers.Select(o => $"• {o.Name} · amprenta {o.Fingerprint}"));
            return head + Environment.NewLine + list;
        }

        /// <summary>Said before the window that asks for a file; false = the person gave up. Replaceable by tests.</summary>
        internal static Func<string, bool> AskOfficerFile { get; set; } = text =>
            MessageBox.Show(text + Environment.NewLine + Environment.NewLine + "Alegeți acum un fișier?", "Ofițeri de securitate", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes;

        private void Complete(OfficerStore store, OfficerStoreData data, byte[] signedRequest)
        {
            var row = OfficerRegistry.CompleteRequest(data, signedRequest, SignedCmsVerifier.Instance, DateTimeOffset.UtcNow);
            store.Save(data);
            RecordOfficerEvent(OperationAudit.OfficerRegistered, OperationAudit.OfficerRegisteredDetail(row.Fingerprint, row.Name, row.Basis, row.ApprovedBy));
            OfficerInfo = $"Ofițer de securitate înregistrat: {row.Name}{Environment.NewLine}Amprenta certificatului: {row.Fingerprint}{Environment.NewLine}Aprobat de ofițerul cu amprenta {row.ApprovedBy}.";
            Status = "Ofițerul de securitate a fost înregistrat.";
        }
    }
}
