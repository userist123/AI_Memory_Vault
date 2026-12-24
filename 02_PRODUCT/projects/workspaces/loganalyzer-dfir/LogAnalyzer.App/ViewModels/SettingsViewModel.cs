using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>What „Setări” needs from the main window; the page is tested without one.</summary>
    public interface ISettingsShell : INotifyPropertyChanged
    {
        bool IsSimpleLevel { get; set; }
        bool IsExpertLevel { get; set; }
        /// <summary>The page exists here, is in the licence and stays open at this language level.</summary>
        bool CanStartOn(int tab);
        bool OpenPage(int tab);
        /// <summary>The rules on Windows events that are compiled into the application.</summary>
        int EventRules { get; }
        /// <summary>Empties the working database (never a case); returns the sentence for the page.</summary>
        Task<string> EmptyWorkingDatabaseAsync();
    }

    /// <summary>One page the application may open on.</summary>
    public sealed record StartPageChoice(StartPage Page, string Title)
    {
        public override string ToString() => Title;
    }

    /// <summary>
    /// „Setări”: every option of the application in one place. The options that protect the station (lock, attempts, revocation list, lists of detection) keep
    /// their own view model, right and audit (<see cref="AuthViewModel"/>); this page shows them read-only, with the reason, to whoever may not change them.
    /// </summary>
    public sealed partial class SettingsViewModel : ObservableObject
    {
        private readonly UiSettingsStore _store;
        private readonly SettingsSources _sources;

        public SettingsViewModel(ISettingsShell shell, UiSettingsStore store, AuthViewModel auth, InvestigationViewModel investigation, SettingsSources? sources = null)
        {
            Shell = shell;
            _store = store;
            Auth = auth;
            Investigation = investigation;
            _sources = sources ?? new SettingsSources();
            _store.Changed += RaiseDisplay;
            AuthApp.SessionChanged += RaiseRights;
            // the pages the application may start on depend on the language level
            shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ISettingsShell.IsExpertLevel)) RaiseDisplay(); };
            investigation.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InvestigationViewModel.TrustedKeysText)) OnPropertyChanged(nameof(TrustedKeysLine)); };
        }

        public ISettingsShell Shell { get; }
        public AuthViewModel Auth { get; }
        public InvestigationViewModel Investigation { get; }

        /// <summary>Opens another page of the application (the parameter is its tab).</summary>
        [RelayCommand]
        private void OpenPage(string tab)
        {
            if (int.TryParse(tab, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var t)) Shell.OpenPage(t);
        }

        /// <summary>Reads again what the page shows; called each time the page is opened. What takes time is read off the interface thread.</summary>
        public Task RefreshAsync()
        {
            Auth.ReloadPolicy();
            Investigation.ReloadSigningSettings();
            SigningStatus = NewKeyText = DataStatus = DisplayStatus = InstalledStatus = "";   // the answers of an earlier visit
            InstalledDetails.Clear();
            ForgetSupport(); SupportStatus = "";
            RaiseDisplay();
            RaiseRights();
            ReadHeader();
            OnPropertyChanged(nameof(MaskedExportsLine));
            ReadLicence();
            return Task.WhenAll(ReadDataAsync(), ReadRulesAsync(), ReadAuditAsync());
        }

        // ───────────── Afișare ─────────────

        public IReadOnlyList<string> TextScaleNames { get; } = [.. UiSettings.Scales.Select(s => s == UiSettings.NormalScale ? "Obișnuit (100 %)" : $"{(s == 115 ? "Mare" : "Foarte mare")} ({s} %)")];

        public int TextScaleIndex
        {
            get => Math.Max(0, UiSettings.Scales.ToList().IndexOf(_store.Current.TextScale));
            set
            {
                if (value < 0 || value >= UiSettings.Scales.Count || UiSettings.Scales[value] == _store.Current.TextScale) return;
                _store.Update(s => s with { TextScale = UiSettings.Scales[value] });
            }
        }

        public IReadOnlyList<string> ClockNames { get; } = ["ora României", "UTC"];

        public int ClockIndex
        {
            get => _store.Current.Clock == ClockChoice.Utc ? 1 : 0;
            set
            {
                var clock = value == 1 ? ClockChoice.Utc : ClockChoice.Romania;
                if (value is 0 or 1 && clock != _store.Current.Clock) _store.Update(s => s with { Clock = clock });
            }
        }

        public IReadOnlyList<StartPageChoice> StartPageChoices =>
        [
            .. new StartPageChoice[]
            {
                new(StartPage.Home, "Acasă"), new(StartPage.StationControl, "Control stație"), new(StartPage.Investigation, "Investigație completă (caz)"),
                new(StartPage.LastUsed, "Ultima pagină folosită"),
            }.Where(c => StartPages.IsOffered(c.Page, Shell.CanStartOn)),
        ];

        /// <summary>The page that will really open: „Acasă” is shown as chosen when the page kept in the file cannot be opened here.</summary>
        public StartPageChoice? SelectedStartPage
        {
            get => StartPageChoices.FirstOrDefault(c => c.Page == _store.Current.StartPage) ?? StartPageChoices[0];
            set
            {
                if (value is null || value.Page == _store.Current.StartPage) return;
                _store.Update(s => s with { StartPage = value.Page, LastTab = null });
            }
        }

        public string StartPageNote => StartPages.Note(_store.Current, Shell.CanStartOn);
        public bool HasStartPageNote => StartPageNote.Length > 0;

        [ObservableProperty] private string _displayStatus = "";

        /// <summary>The file with these choices could not be read or written: said, and never written over on its own.</summary>
        public string DisplayFileNote => _store.Problem.Length == 0 ? ""
            : $"Alegerile de afișare nu se pot păstra: {_store.Problem}. Ce alegeți aici se aplică până la închiderea aplicației. Fișierul: {_store.FilePath}";
        public bool HasDisplayFileNote => _store.Problem.Length > 0;
        public bool CanReplaceDisplayFile => _store.IsDamaged;

        [RelayCommand]
        private void ReplaceDisplayFile() => DisplayStatus = _store.ReplaceDamaged();

        private void RaiseDisplay()
        {
            foreach (var p in new[] { nameof(TextScaleIndex), nameof(ClockIndex), nameof(StartPageChoices), nameof(SelectedStartPage), nameof(StartPageNote), nameof(HasStartPageNote), nameof(DisplayFileNote), nameof(HasDisplayFileNote), nameof(CanReplaceDisplayFile) })
                OnPropertyChanged(p);
        }

        // ───────────── Rapoarte ─────────────

        public ObservableCollection<SettingLine> HeaderLines { get; } = new();
        [ObservableProperty] private string _headerNote = "";

        private void ReadHeader()
        {
            var h = _sources.ReportHeader(out var problem);
            Fill(HeaderLines, HeaderPreview(h));
            HeaderNote = problem is null ? "" : $"Fișierul antetului există, dar nu poate fi citit ({problem}): rapoartele se tipăresc cu liniile goale de mai jos.";
        }

        internal const string HeaderBlank = "necompletat (pe raportul controlului rămâne o linie de completat de mână)";

        /// <summary>What the header of the reports takes from the unit's own file, in print order; the rest of the header (station, period) comes from the control itself.</summary>
        internal static IReadOnlyList<SettingLine> HeaderPreview(ReportHeaderProfile h)
        {
            static string V(string? s) => string.IsNullOrWhiteSpace(s) ? HeaderBlank : s.Trim();
            var lines = new List<SettingLine> { new("Unitatea", V(h.Unit)), new("Structura", V(h.Structure)) };
            if (!string.IsNullOrWhiteSpace(h.InspectorFunction)) lines.Add(new("Funcția celui care controlează", h.InspectorFunction.Trim()));
            lines.AddRange(h.ExtraFields.Where(f => !string.IsNullOrWhiteSpace(f.Label)).Select(f => new SettingLine(f.Label.Trim(), V(f.Value))));
            if (!string.IsNullOrWhiteSpace(h.SignatureLeft)) lines.Add(new("Semnătura din stânga", h.SignatureLeft.Trim()));
            if (!string.IsNullOrWhiteSpace(h.SignatureRight)) lines.Add(new("Semnătura din dreapta", h.SignatureRight.Trim()));
            return lines;
        }

        [ObservableProperty] private string _signingStatus = "";

        /// <summary>The keys decide which reports this account trusts, so the change goes to the sealed audit first; without it nothing is saved.</summary>
        [RelayCommand]
        private void SaveSigning()
        {
            if (!LicenseGate.RequireWritable(out var refusal)) { SigningStatus = refusal; return; }
            var keys = Investigation.TrustedKeysText.Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
            // the name written beside a signature is free text: the audit says which account chose it
            if (AuthApp.TryRecord("report.signing_settings", $"cheie de semnare={(Investigation.SigningKeyPath.Trim().Length > 0 ? "da" : "nu")}; chei de încredere={keys}; semnatar=„{OperationAudit.Value(Investigation.SignerName)}”") is { } error)
            {
                SigningStatus = "Nu s-a salvat nimic: jurnalul de audit nu poate fi scris (" + error + ").";
                return;
            }
            SigningStatus = Run(Investigation.SaveSigningSettingsCommand);
        }

        /// <summary>The investigation page answers in its own line; the answer of this click is shown here and that line is left as it was.</summary>
        private string Run(IRelayCommand command)
        {
            var before = (Investigation.ReportStatus, Investigation.SavedReportPath);
            Investigation.ReportStatus = "";
            try { command.Execute(null); return Investigation.ReportStatus; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Nu s-a putut face: " + ErrorText.Of(ex); }
            finally { (Investigation.ReportStatus, Investigation.SavedReportPath) = before; }
        }

        /// <summary>What an export „cu date personale mascate” hides now; it is chosen on the investigation page, for each export.</summary>
        public string MaskedExportsLine => MaskedText(Investigation.CurrentRedactionPolicy());

        internal static string MaskedText(RedactionPolicy policy) => policy.Masked.Count == 0
            ? "Acum nu este aleasă nicio categorie de ascuns: exportul „cu date personale mascate” ar arăta totul."
            : "Exportul „cu date personale mascate” înlocuiește acum cu pseudonime: " + string.Join(", ", RedactionPolicy.All.Where(policy.Masked.Contains).Select(RedactionPolicy.Name))
              + (policy.Mode == RedactionMode.Reversible ? "; înlocuirea se poate inversa cu tabela păstrată în caz." : "; înlocuirea nu se poate inversa.");

        // ───────────── Securitate ─────────────

        /// <summary>Why the person may not change the security options; "" = may.</summary>
        public string SecurityNote => SettingsRights.SecurityRefusal() ?? "";
        public bool HasSecurityNote => SecurityNote.Length > 0;
        public bool MayChangeSecurity => SecurityNote.Length == 0;
        /// <summary>The audit names accounts and persons: only the administrator reads it here, as on „Autentificare și conturi”.</summary>
        public bool ShowAudit => OperatorIdentity.MayEditAdministration;

        /// <summary>The parameters of the authentication that apply now, in words, for whoever may not change them.</summary>
        public IReadOnlyList<SettingLine> SecurityLines => PolicyLines(AuthApp.Service.Policy);

        internal static IReadOnlyList<SettingLine> PolicyLines(AuthPolicy p) =>
        [
            new("Blocare după inactivitate", "după " + RoText.Count(p.IdleLockMinutes, "minut", "minute") + " fără mouse și tastatură"),
            new("Blocare temporară la parolă greșită", "după " + RoText.CountFem(p.LockoutThreshold, "încercare", "încercări")),
            new("Lista cardurilor retrase (CRL)", p.MissingCrl == MissingCrlPolicy.Refuse ? "dacă lipsește sau nu este la zi, autentificarea cu cardul se refuză" : "dacă lipsește sau nu este la zi, aplicația doar avertizează"),
        ];

        private void RaiseRights()
        {
            foreach (var p in new[] { nameof(SecurityNote), nameof(HasSecurityNote), nameof(MayChangeSecurity), nameof(SecurityLines), nameof(ShowAudit) }) OnPropertyChanged(p);
        }

        [ObservableProperty] private string _auditState = "";
        public ObservableCollection<SettingLine> AuditSignatures { get; } = new();
        [ObservableProperty] private string _auditSignaturesNote = "";

        private int _auditRead;

        private async Task ReadAuditAsync()
        {
            var mine = ++_auditRead;
            AuditSignatures.Clear();
            AuditSignaturesNote = "";
            if (!ShowAudit) { AuditState = ""; return; }
            AuditState = "Se verifică jurnalul de audit…";
            var read = await Task.Run(_sources.Audit);
            if (mine != _auditRead) return;   // the page was opened again meanwhile
            AuditState = read.State;
            Fill(AuditSignatures, read.Signatures);
            AuditSignaturesNote = read.Readable && read.Signatures.Count == 0 ? "Jurnalul nu are încă niciun cod de ancorare și niciun raport semnat de ofițer." : "";
        }

        private static void Fill(ObservableCollection<SettingLine> list, IEnumerable<SettingLine> lines)
        {
            list.Clear();
            foreach (var l in lines) list.Add(l);
        }
    }
}
