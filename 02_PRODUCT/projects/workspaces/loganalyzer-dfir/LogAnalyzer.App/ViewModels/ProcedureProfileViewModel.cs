using System;
using System.Collections.ObjectModel;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Profile;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>One table of the profile as the grid shows it: the cells live in a DataTable the operator edits, pastes into and imports into.</summary>
    public sealed class ProfileTableViewModel : ObservableObject
    {
        public ProfileTableViewModel(ProfileTable table)
        {
            Table = table;
            Data = new DataTable(table.ToString());
            foreach (var c in ProfileTables.Columns(table)) Data.Columns.Add(c, typeof(string));
            // the hint is level-dependent text: it follows the Simplu / Expert switch (2026-10-23 PC walkthrough: it stayed in Expert after switching to Simplu)
            System.ComponentModel.PropertyChangedEventManager.AddHandler(LogAnalyzer.UI.Services.LanguageLevelState.Instance, OnLevelChanged, nameof(LogAnalyzer.UI.Services.LanguageLevelState.IsSimple));
        }

        // a named method, not a lambda: the weak event manager keeps only a weak reference to the handler's target
        private void OnLevelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(Hint));

        public ProfileTable Table { get; }
        public string Title => ProfileTables.Title(Table);
        /// <summary>Beside the name of the tab: how many rows it has, or that nothing was written there.</summary>
        public string State => Rows().Count is var n && n == 0 ? "nedefinit" : LogAnalyzer.Dfir.Language.RoText.Count(n, "rând", "rânduri");
        public void RowsChanged() => OnPropertyChanged(nameof(State));
        public string Section => ProfileTables.Section(Table);

        /// <summary>Simplu keeps these tabs behind „Mai multe secțiuni” (2026-10-23); display only, the tables and their checks are unchanged.</summary>
        public static bool IsRareTable(ProfileTable t) => t is ProfileTable.Holidays or ProfileTable.Shifts or ProfileTable.RotationProcedure
            or ProfileTable.TransferChannels or ProfileTable.NetworkDestinations;
        public bool IsRare => IsRareTable(Table);
        public string Columns => string.Join(" · ", ProfileTables.Columns(Table).Select(LogAnalyzer.UI.Views.ColumnLabels.For));
        public DataTable Data { get; }
        public DataView View => Data.DefaultView;

        /// <summary>Simplu: Romanian only; Expert keeps the English field names next to them.</summary>
        public string Hint => LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert ? ExpertHint : SimpleHint;

        private string SimpleHint => Table switch
        {
            ProfileTable.WorkingHours => "Ziua: de luni până duminică; începutul și sfârșitul: HH:mm. Un schimb de noapte (22:00-06:00) este acceptat.",
            ProfileTable.Holidays => "Data: aaaa-LL-zz.",
            ProfileTable.Shifts => "Numele; începutul și sfârșitul: HH:mm.",
            ProfileTable.ApprovedAccounts => "Contul: DOMENIU\\utilizator sau utilizator. Conturile care au voie să golească jurnalele.",
            ProfileTable.MaintenanceWindows => "Tipul: o singură dată, săptămânal sau lunar (lunar: numărul săptămânii 1-4 sau ultima, plus ziua), de exemplu prima zi de luni din lună, 08:00-10:00. Ora locală a stației.",
            ProfileTable.RotationProcedure => "Pașii, în ordinea procedurii: export, amprentă, arhivare, verificare, golire.",
            ProfileTable.ApprovedSoftware => "Numele; editorul; șablonul căii (ex. C:\\Program Files\\7-Zip\\*); amprenta SHA-256 (opțional, 64 de caractere hexazecimale).",
            ProfileTable.ExpectedPolicies => "Calea politicii: calea din secțiunea Politici (import GPO existent; nu se copiază aici); amprenta SHA-256 opțională.",
            ProfileTable.Zones => "Zonele organizației (ex. ROSU, PUBLIC). Fără zone, orice conectivitate pe un sistem izolat (air-gap) este „conectivitate observată, necesită explicație”.",
            ProfileTable.TransferChannels => "Din zona / în zona: zone definite mai sus; mediul: suportul sau calea de transfer aprobată.",
            ProfileTable.NetworkDestinations => "Adresa: IP, rețea CIDR sau nume; zona în care se află.",
            ProfileTable.ClassifiedFolders => "Calea completă a unui folder cu documente clasificate (ex. D:\\Clasificat). La controlul stației se verifică dacă accesul la fișierele din el este auditat.",
            _ => "",
        };

        private string ExpertHint => Table switch
        {
            ProfileTable.WorkingHours => "Ziua (Day): Luni..Duminică (sau Mon..Sun); începutul și sfârșitul (Start/End): HH:mm. Un schimb de noapte (22:00-06:00) este acceptat.",
            ProfileTable.Holidays => "Data (Date): aaaa-LL-zz.",
            ProfileTable.Shifts => "Numele (Name); începutul și sfârșitul (Start/End): HH:mm.",
            ProfileTable.ApprovedAccounts => "Contul (Account): DOMENIU\\utilizator sau utilizator. Conturile care au voie să golească jurnalele.",
            ProfileTable.MaintenanceWindows => "Tipul (Kind): once (o singură dată, Date), weekly (săptămânal, Day) sau monthly (lunar, Ordinal 1-4/last + Day), de exemplu prima zi de luni din lună = monthly, Mon, 1, 08:00-10:00. Ora locală a stației.",
            ProfileTable.RotationProcedure => "Pașii, în ordinea procedurii: EXPORT → HASH → ARCHIVE → VERIFY → CLEAR.",
            ProfileTable.ApprovedSoftware => "Numele (Name); editorul (Publisher); șablonul căii (PathPattern, ex. C:\\Program Files\\7-Zip\\*); Sha256 (opțional, 64 de caractere hexazecimale).",
            ProfileTable.ExpectedPolicies => "Calea politicii (PolicyPath): calea din secțiunea Politici (import GPO existent; nu se copiază aici); Sha256 opțional.",
            ProfileTable.Zones => "Zonele organizației (ex. ROSU, PUBLIC). Fără zone, orice conectivitate pe un sistem air-gapped este „conectivitate observată, necesită explicație”.",
            ProfileTable.TransferChannels => "FromZone/ToZone: zone definite mai sus; Medium: suport sau cale de transfer aprobată.",
            ProfileTable.NetworkDestinations => "Address: IP, rețea CIDR sau nume; Zone: zona în care se află.",
            ProfileTable.ClassifiedFolders => "Path: calea completă a unui folder cu documente clasificate (ex. D:\\Clasificat). La controlul stației se verifică dacă accesul la fișierele din el este auditat.",
            _ => "",
        };

        public void Load(ProcedureProfile p)
        {
            Data.Clear();
            foreach (var row in ProfileTables.Cells(p, Table)) Data.Rows.Add(row.Cast<object>().ToArray());
            RowsChanged();
        }

        /// <summary>Rows of the grid, without the completely empty ones.</summary>
        public System.Collections.Generic.List<string[]> Rows() =>
            Data.Rows.Cast<DataRow>().Select(r => r.ItemArray.Select(v => v?.ToString() ?? "").ToArray()).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
    }

    /// <summary>One entry of the „Nivelul stației” list: <see cref="Name"/> is what the profile stores ("" = nedefinit), <see cref="Display"/> what is shown.</summary>
    public sealed record StationLevelChoice(string Name, string Display);

    /// <summary>
    /// "Profil de proceduri" (owner decisions 18 and 19): working hours, log maintenance, approved software, expected GPO policy, zones and transfers,
    /// entered by hand, pasted or imported. It is data only: nothing here is applied to Windows. A section left empty is "nedefinit", never "conform".
    /// </summary>
    public partial class ProcedureProfileViewModel : ObservableObject, IUnsavedEdits, IRowDeletion
    {
        private ProcedureProfile _profile = new();
        private readonly SaveGuard _guard = new();
        private readonly SaveGuard _headerGuard = new();
        /// <summary>True when the profile file is there but could not be read and nothing on the page came from it.</summary>
        private bool _contentUnknown;
        private readonly ProfileProvider _provider;
        private string _savedProfile = "", _savedHeader = "";
        private bool _filling, _profileDirty, _headerDirty;

        /// <summary>The question before something typed is thrown away or a row is deleted; tests answer it themselves.</summary>
        internal Func<string, bool> Confirm { get; set; } = UnsavedEdits.Ask;

        public string UnsavedNotice => _profileDirty ? "Modificări nesalvate în profil: apăsați „Salvează” ca să le păstrați." : "";
        public string HeaderUnsavedNotice => _headerDirty ? "Antetul unității are modificări nesalvate." : "";
        public string? UnsavedName => (_profileDirty, _headerDirty) switch
        {
            (true, true) => "Profil de proceduri și antetul unității",
            (true, false) => "Profil de proceduri",
            (false, true) => "antetul unității (pagina „Profil de proceduri”)",
            _ => null,
        };

        private string ProfileKey() => string.Join("\u001d", new[] { StationLevel, SignInNotice, BackupMaxAgeDaysText, BackupRestoreTestMaxAgeDaysText, TrainingMaxAgeDaysText }
            .Concat(Tables.Select(t => string.Join("\u001e", t.Rows().Select(r => string.Join("\u001f", r))))));
        private string HeaderKey() => string.Join("\u001f", HeaderUnit, HeaderStructure, HeaderInspectorFunction, HeaderSignatureLeft, HeaderSignatureRight);

        private void ProfileEdited()
        {
            if (_filling) return;
            bool was = _profileDirty;
            _profileDirty = ProfileKey() != _savedProfile;
            if (_profileDirty && !was) Status = "";   // „Profil salvat…” is no longer true of what is on the page
            OnPropertyChanged(nameof(UnsavedNotice));
        }

        private void HeaderEdited()
        {
            if (_filling) return;
            bool was = _headerDirty;
            _headerDirty = HeaderKey() != _savedHeader;
            if (_headerDirty && !was) HeaderStatus = "";
            OnPropertyChanged(nameof(HeaderUnsavedNotice));
        }

        private void ProfileStored() { _savedProfile = ProfileKey(); ProfileEdited(); }
        private void HeaderStored() { _savedHeader = HeaderKey(); HeaderEdited(); }

        protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.PropertyName is nameof(StationLevel) or nameof(SignInNotice) or nameof(BackupMaxAgeDaysText) or nameof(BackupRestoreTestMaxAgeDaysText) or nameof(TrainingMaxAgeDaysText)) ProfileEdited();
            else if (e.PropertyName is nameof(HeaderUnit) or nameof(HeaderStructure) or nameof(HeaderInspectorFunction) or nameof(HeaderSignatureLeft) or nameof(HeaderSignatureRight)) HeaderEdited();
        }

        private bool MayDiscard(bool dirty, string what) => !dirty || Confirm($"{what} are modificări nesalvate. Dacă încărcați din nou, ele se pierd.\n\nContinuați?");

        private bool MayReplaceRows() => !_profileDirty || Confirm("Profilul are modificări nesalvate. Importul le înlocuiește și se pierd.\n\nImportați?");

        /// <summary>„Șterge rândul” and the Delete key on the selected table: asks first, and names the row.</summary>
        [RelayCommand]
        private void DeleteRow(object? item)
        {
            if (!CanEdit) { Status = LogAnalyzer.Dfir.Auth.OperatorIdentity.AdministratorOnlyMessage; return; }
            if (item is not DataRowView view || view.Row.RowState == DataRowState.Detached) { Status = "Alegeți întâi rândul (dați clic într-o celulă a lui)."; return; }
            var data = view.Row.Table;
            int line = data.Rows.IndexOf(view.Row) + 1;
            var name = view.Row.ItemArray.Select(v => v?.ToString() ?? "").FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (!Confirm($"Ștergeți rândul {line}{(name is null ? "" : $" („{name}”)")}?\n\nRândul dispare din fișier abia după „Salvează”.")) return;
            data.Rows.Remove(view.Row);
            ProfileEdited();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsEmptyAtLoad));
        }

        /// <summary>R7a: the library of known-good / known-bad fingerprint sets, shown under the tables.</summary>
        public HashSetsViewModel HashSets { get; } = new();
        public ObservableCollection<ProfileTableViewModel> Tables { get; } = new();
        public ObservableCollection<string> Issues { get; } = new();
        public ObservableCollection<string> SectionLines { get; } = new();

        [ObservableProperty] private ProfileTableViewModel? _selectedTable;
        /// <summary>The „Mai multe secțiuni” toggle of Simplu; Expert always shows every tab.</summary>
        [ObservableProperty] private bool _showMoreSections;
        partial void OnShowMoreSectionsChanged(bool value) => EnsureSelectedTabVisible();
        /// <summary>When Simplu hides the selected tab (toggle turned off, or the level switched), the first tab takes over.</summary>
        public void EnsureSelectedTabVisible()
        {
            if (!LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert && !ShowMoreSections && SelectedTable is { IsRare: true } && Tables.Count > 0) SelectedTable = Tables[0];
        }
        [ObservableProperty] private string _profilePath;
        [ObservableProperty] private string _status = "Introduceți datele în tabele (sau lipiți / importați), apoi apăsați „Salvează”. Secțiunile goale rămân „nedefinit”. Nimic din profil nu se aplică pe Windows.";
        [ObservableProperty] private bool _replaceOnImport;
        [ObservableProperty] private string _sha256 = "";

        /// <summary>The station's classification level as the profile stores it: the level's Name, or "" = nedefinit. Rules that depend on it (A18 log retention, N14 internet) read it.</summary>
        [ObservableProperty] private string _stationLevel = "";
        public const string StationLevelHelp = "Nivelul de secretizare al stației. Regulile care depind de nivel (cât timp se păstrează jurnalele de acces, A18, și dacă stația poate avea internet, N14) folosesc această valoare; fără ea rezultă NEDETERMINAT.";
        /// <summary>„Simplu”: the same, without the codes of the checks.</summary>
        public const string StationLevelHelpSimple = "Nivelul de secretizare al stației. Regulile care depind de nivel (cât timp se păstrează jurnalele de acces, și dacă stația poate avea internet) folosesc această valoare; fără ea rezultă NEDETERMINAT.";
        /// <summary>„nedefinit”, then the national levels, then NATO / UE, in the order of <see cref="LogAnalyzer.Dfir.Model.SecrecyLevels.All"/>.</summary>
        public static System.Collections.Generic.IReadOnlyList<StationLevelChoice> StationLevelChoices { get; } = BuildStationLevelChoices();
        private static System.Collections.Generic.List<StationLevelChoice> BuildStationLevelChoices()
        {
            var all = LogAnalyzer.Dfir.Model.SecrecyLevels.All;
            var l = new System.Collections.Generic.List<StationLevelChoice> { new("", "nedefinit") };
            l.AddRange(all.Where(x => x.Scheme == LogAnalyzer.Dfir.Model.SecrecyScheme.National).Select(x => new StationLevelChoice(x.Name, x.Name)));
            l.AddRange(all.Where(x => x.Scheme != LogAnalyzer.Dfir.Model.SecrecyScheme.National).Select(x => new StationLevelChoice(x.Name, x.Name)));
            return l;
        }

        /// <summary>HG 585 ID-03: the system-use notice shown (and accepted) at sign-in; empty = the module default text.</summary>
        [ObservableProperty] private string _signInNotice = "";
        public const string SignInNoticeHelp = "Textul notificării de utilizare afișat la autentificare, aprobat de ofițerul de securitate (cel mult 2000 de caractere). Dacă rămâne gol, se folosește textul implicit al aplicației. Fiecare acceptare se înregistrează în jurnalul sigilat împreună cu amprenta textului.";
        /// <summary>Planner #10 item 3 (check S09): the oldest the newest backup copy may be, in days; empty = the default (30). Text, so that a wrong entry reaches the validation instead of being dropped.</summary>
        [ObservableProperty] private string _backupMaxAgeDaysText = "";
        /// <summary>The oldest the newest restore test may be, in days; empty = the default (180).</summary>
        [ObservableProperty] private string _backupRestoreTestMaxAgeDaysText = "";
        public const string BackupLimitsHelp = "Controlul copiilor de siguranță (S09) arată Neconform dacă ultima copie din Registrul copiilor de siguranță este mai veche decât prima valoare (implicit 30 de zile) și De verificat dacă ultimul test de restaurare este mai vechi decât a doua (implicit 180 de zile) sau lipsește. Valori între 1 și 3650; gol = implicit.";
        /// <summary>„Simplu”: the same, without the codes of the checks.</summary>
        public const string BackupLimitsHelpSimple = "Controlul copiilor de siguranță arată Neconform dacă ultima copie din Registrul copiilor de siguranță este mai veche decât prima valoare (implicit 30 de zile) și De verificat dacă ultimul test de restaurare este mai vechi decât a doua (implicit 180 de zile) sau lipsește. Valori între 1 și 3650; gol = implicit.";
        /// <summary>Planner #10 item 4 (check U07): the oldest the last training of a person may be, in days; empty = the default (365). Text, like the backup limits.</summary>
        [ObservableProperty] private string _trainingMaxAgeDaysText = "";
        public const string TrainingLimitHelp = "Controlul persoanelor din Registrul utilizatori (U07) arată De verificat dacă data ultimei instruiri a unui utilizator este mai veche decât această valoare (implicit 365 de zile) sau lipsește. Valori între 1 și 3650; gol = implicit.";
        /// <summary>„Simplu”: the same, without the codes of the checks.</summary>
        public const string TrainingLimitHelpSimple = "Controlul persoanelor din Registrul utilizatori arată De verificat dacă data ultimei instruiri a unui utilizator este mai veche decât această valoare (implicit 365 de zile) sau lipsește. Valori între 1 și 3650; gol = implicit.";
        private static int ParseDays(string? text) => string.IsNullOrWhiteSpace(text) ? 0 : int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1;
        public const int SignInNoticeMaxLength = LogAnalyzer.Dfir.Profile.SignInNoticeResolver.MaxLength;

        // WP18 S5 (decision D3): the unit's report header, next to the procedure profile; only the administrator saves it.
        public string HeaderPath { get; }
        [ObservableProperty] private string _headerUnit = "";
        [ObservableProperty] private string _headerStructure = "";
        [ObservableProperty] private string _headerInspectorFunction = "";
        [ObservableProperty] private string _headerSignatureLeft = "";
        [ObservableProperty] private string _headerSignatureRight = "";
        [ObservableProperty] private string _headerStatus = "";

        private void LoadHeader()
        {
            var h = LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(HeaderPath, out var problem);
            var unread = HeaderFileProblem() ?? problem;
            _headerGuard.Loaded(HeaderPath, unread is null);
            if (unread is not null) { HeaderStatus = $"Antetul unității există, dar nu poate fi citit ({unread}). Câmpurile de pe ecran nu provin din fișier; nu s-a înlocuit nimic."; return; }
            _filling = true;
            HeaderUnit = h.Unit; HeaderStructure = h.Structure; HeaderInspectorFunction = h.InspectorFunction; HeaderSignatureLeft = h.SignatureLeft; HeaderSignatureRight = h.SignatureRight;
            _filling = false;
            HeaderStored();
            HeaderStatus = System.IO.File.Exists(HeaderPath) ? "Antetul unității este încărcat." : "Antetul unității nu este încă definit; câmpurile goale apar pe raportul controlului ca linii de completat de mână.";
        }

        private string? HeaderFileProblem() => SaveGuard.Problem(HeaderPath, json =>
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<LogAnalyzer.Dfir.Reporting.ReportHeaderProfile>(json) is not null; }
            catch (System.Text.Json.JsonException) { return false; }
        });

        [RelayCommand]
        private void SaveHeader()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { HeaderStatus = licenseRefusal; return; }
            if (!CanEdit) { HeaderStatus = LogAnalyzer.Dfir.Auth.OperatorIdentity.AdministratorOnlyMessage; return; }
            if (_headerGuard.Refusal(HeaderPath, HeaderFileProblem(), out var kept, "apăsați „Reîncarcă antetul”", "Salvează antetul") is { } refused) { HeaderStatus = refused; return; }
            try
            {
                LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Save(new LogAnalyzer.Dfir.Reporting.ReportHeaderProfile
                {
                    Unit = HeaderUnit.Trim(), Structure = HeaderStructure.Trim(), InspectorFunction = HeaderInspectorFunction.Trim(),
                    SignatureLeft = HeaderSignatureLeft.Trim(), SignatureRight = HeaderSignatureRight.Trim(),
                }, HeaderPath);
                HeaderStored();
                HeaderStatus = "Antetul unității a fost salvat; apare pe următoarele rapoarte de control și pe registrele tipărite." + kept;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { HeaderStatus = "Antetul nu a putut fi salvat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }

        [RelayCommand] private void ReloadHeader() { if (MayDiscard(_headerDirty, "Antetul unității")) LoadHeader(); }

        public ProcedureProfileViewModel(ProfileProvider? provider = null, string? headerPath = null)
        {
            _provider = provider ?? ProfileProvider.Shared; HeaderPath = headerPath ?? LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.DefaultPath;
            _profilePath = _provider.Path;
            foreach (var t in ProfileTables.All)
            {
                var tvm = new ProfileTableViewModel(t);
                tvm.Data.RowChanged += (_, _) => { tvm.RowsChanged(); OnPropertyChanged(nameof(IsEmpty)); ProfileEdited(); };
                tvm.Data.RowDeleted += (_, _) => { tvm.RowsChanged(); OnPropertyChanged(nameof(IsEmpty)); ProfileEdited(); };
                tvm.Data.ColumnChanged += (_, _) => ProfileEdited();
                Tables.Add(tvm);
            }
            SelectedTable = Tables[0];
            LoadFrom(_profilePath, startup: true);
            LoadHeader();
            Services.AuthApp.SessionChanged += () => { OnPropertyChanged(nameof(AccessNotice)); OnPropertyChanged(nameof(CanEdit)); };
        }

        /// <summary>Shown when the signed-in user may read but not change the profile (only the global administrator edits; decision 33).</summary>
        public string AccessNotice => LogAnalyzer.Dfir.Auth.OperatorIdentity.MayEditAdministration ? "" : LogAnalyzer.Dfir.Auth.OperatorIdentity.AdministratorOnlyMessage + ". Puteți citi profilul, nu îl puteți modifica.";
        /// <summary>True while no table of the profile holds a row: the page then shows the "Ce este / de ce contează / primul pas" panel (rows 16-17).</summary>
        public bool IsEmpty => !_contentUnknown && Tables.All(t => t.Rows().Count == 0);
        public bool CanEdit => LogAnalyzer.Dfir.Auth.OperatorIdentity.MayEditAdministration;
        /// <summary>The same as <see cref="IsEmpty"/>, but announced only when a profile is read or saved: the panel keeps its place while the person types.</summary>
        public bool IsEmptyAtLoad => IsEmpty;

        private void Pull()
        {
            foreach (var t in Tables) ProfileTables.SetCells(_profile, t.Table, t.Rows());
            _profile.StationLevel = StationLevel ?? "";
            _profile.SignInNotice = LogAnalyzer.Dfir.Profile.SignInNoticeResolver.Normalize(SignInNotice);
            _profile.BackupMaxAgeDays = ParseDays(BackupMaxAgeDaysText);                       // an entry that is not a whole number becomes -1: the validation refuses it
            _profile.BackupRestoreTestMaxAgeDays = ParseDays(BackupRestoreTestMaxAgeDaysText);
            _profile.TrainingMaxAgeDays = ParseDays(TrainingMaxAgeDaysText);
        }

        private void Push()
        {
            _filling = true;
            foreach (var t in Tables) t.Load(_profile);
            // an imported or hand-written marking ("SSID", "secret") is shown as the level's name, so the picker finds it and never clears it
            StationLevel = LogAnalyzer.Dfir.Profile.StationLevelRules.Resolve(_profile.StationLevel)?.Name ?? _profile.StationLevel ?? "";
            SignInNotice = _profile.SignInNotice ?? "";
            BackupMaxAgeDaysText = _profile.BackupMaxAgeDays == 0 ? "" : _profile.BackupMaxAgeDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
            BackupRestoreTestMaxAgeDaysText = _profile.BackupRestoreTestMaxAgeDays == 0 ? "" : _profile.BackupRestoreTestMaxAgeDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
            TrainingMaxAgeDaysText = _profile.TrainingMaxAgeDays == 0 ? "" : _profile.TrainingMaxAgeDays.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _filling = false;
            ProfileEdited();
            Refresh();
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsEmptyAtLoad));
        }

        private void Refresh()
        {
            SectionLines.Clear();
            foreach (var s in ProfileOps.Status(_profile)) SectionLines.Add(s.ToString());
        }

        private void ShowIssues(System.Collections.Generic.IEnumerable<ProfileIssue> issues)
        {
            Issues.Clear();
            foreach (var i in issues) Issues.Add(i.ToString());
        }

        private void LoadFrom(string path, bool startup = false)
        {
            var r = ProfileStore.Load(path);
            _guard.Loaded(path, r.Unreadable is null);
            if (r.Unreadable is not null)
            {
                // the tables stay as they were: a profile that cannot be read is never shown (or saved) as an empty one
                ShowIssues(r.Issues);
                if (startup)
                {
                    _contentUnknown = true;
                    SectionLines.Clear();
                    SectionLines.Add("Starea secțiunilor este necunoscută: fișierul profilului nu a putut fi citit.");
                    OnPropertyChanged(nameof(IsEmpty));
                    OnPropertyChanged(nameof(IsEmptyAtLoad));
                }
                Status = $"Profilul din {path} există, dar nu poate fi citit ({r.Unreadable}). Nu s-a înlocuit nimic; ce este în tabele nu provine din el.";
                return;
            }
            _contentUnknown = false;
            if (r.Profile is null)
            {
                _profile = new ProcedureProfile();
                Push();
                if (path == ProfilePath) ProfileStored();
                ShowIssues(r.Issues);
                Status = startup ? "Nu există un profil salvat: toate secțiunile sunt nedefinite." : "Fișierul nu există.";
                return;
            }
            _profile = r.Profile;
            Push();
            if (path == ProfilePath) ProfileStored();
            ShowIssues(r.Issues);
            Status = $"Profil încărcat din {path}." + (r.HasErrors ? " Unele rânduri sunt invalide (vezi lista); ele nu sunt folosite la analiză." : "");
        }

        [RelayCommand]
        private void Reload() { if (MayDiscard(_profileDirty, "Profilul")) LoadFrom(ProfilePath); }

        [RelayCommand]
        private void OpenFile()
        {
            if (!MayDiscard(_profileDirty, "Profilul")) return;
            var dlg = new OpenFileDialog { Filter = "Profil de proceduri (*.json)|*.json|Toate fișierele|*.*", Title = "Deschideți un profil de proceduri" };
            if (dlg.ShowDialog() == true) LoadFrom(dlg.FileName);
        }

        [RelayCommand]
        private void Validate()
        {
            Pull();
            var issues = ProfileOps.Validate(_profile);
            ShowIssues(issues);
            Refresh();
            Status = issues.Any(i => i.IsError) ? $"{LogAnalyzer.Dfir.Language.RoText.Count(issues.Count(i => i.IsError), "eroare", "erori")}; corectați rândurile indicate înainte de salvare." : "Profilul este valid.";
        }

        [RelayCommand]
        private void Save()
        {
            // the header of the unit is on the same page: „Salvează” keeps it too
            bool header = _headerDirty;
            if (header) SaveHeader();
            SaveTo(ProfilePath);
            if (header) Status += " Antetul unității: " + HeaderStatus;
        }

        [RelayCommand]
        private void SaveAs()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            var dlg = new SaveFileDialog { FileName = ProfileStore.FileName, Filter = "Profil de proceduri (*.json)|*.json", Title = "Salvați o copie a profilului" };
            if (dlg.ShowDialog() == true) SaveTo(dlg.FileName);
        }

        private void SaveTo(string path)
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Status = licenseRefusal; return; }
            Pull();
            if (_guard.Refusal(path, ProfileStore.Load(path).Unreadable, out var kept) is { } refused) { Status = refused; return; }
            try
            {
                var before = ProfileStore.Load(path).Profile;
                var issues = ProfileStore.Save(_profile, path, out var sha);
                ShowIssues(issues);
                Refresh();
                if (issues.Any(i => i.IsError)) { Status = $"Nu s-a salvat nimic: {LogAnalyzer.Dfir.Language.RoText.Count(issues.Count(i => i.IsError), "eroare", "erori")} (vezi lista, pe linii)."; return; }
                Sha256 = sha;
                Push();   // the stored form of what was typed (dates, spaces)
                if (path == ProfilePath) ProfileStored();
                _contentUnknown = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(IsEmptyAtLoad));
                // the profile is written at this point: a failure of the audit below is reported as such, never as a failed save (review 2026-10-15)
                string? auditError = null;
                if (LogAnalyzer.UI.Services.AuthApp.IsReady)
                {
                    try { LogAnalyzer.Dfir.Auth.OperationAudit.AuditProfileSave(LogAnalyzer.UI.Services.AuthApp.Service, LogAnalyzer.UI.Services.AuthApp.Session, before, _profile, Path.GetFileName(path)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        auditError = LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.');
                        LogAnalyzer.UI.Services.AuditHealth.Instance.Report(LogAnalyzer.Dfir.Auth.OperationAudit.ProfileEdited, auditError);
                    }
                }
                if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_provider.Path), StringComparison.OrdinalIgnoreCase)) _provider.Replace(_profile);
                Status = $"Profil salvat în {path} (SHA-256 {sha}). Se folosește la următoarea analiză; fiecare caz își păstrează o copie și amprenta ei în custodie." +
                         (auditError is null ? "" : $" ATENȚIE: modificarea nu a putut fi trecută în jurnalul de audit: {auditError}") + kept;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status = "Profilul nu a putut fi scris: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
        }

        [RelayCommand]
        private void ImportJson()
        {
            var dlg = new OpenFileDialog { Filter = "Profil JSON (*.json)|*.json|Toate fișierele|*.*", Title = "Importați un profil (format propriu)" };
            if (dlg.ShowDialog() != true) return;
            ImportJsonText(File.ReadAllText(dlg.FileName), dlg.FileName);
        }

        public void ImportJsonText(string json, string source)
        {
            var r = ProfileImport.FromJson(json);
            ShowIssues(r.Issues);
            // the officer list is never imported with a profile; that someone tried is itself recorded (check A13)
            if (r.Issues.Any(i => i.Message == ProfileImport.OfficerEntriesIgnored) && LogAnalyzer.UI.Services.AuthApp.IsReady)
                StationControlViewModel.RecordOfficerEvent(LogAnalyzer.Dfir.Auth.OperationAudit.OfficerImportIgnored, "source=" + Path.GetFileName(source));
            if (r.Profile is null) { Status = $"Importul din {source} a eșuat; nimic nu s-a schimbat."; return; }
            if (!MayReplaceRows()) { Status = "Nu s-a importat nimic: modificările nesalvate au rămas pe pagină."; return; }
            _profile = r.Profile;
            Push();
            Status = $"Importat din {source}: {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsAccepted, "rând valid", "rânduri valide")}, {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsRejected, "rând cu erori", "rânduri cu erori")} (rămân în tabel, marcate în listă; nu se salvează până nu sunt corectate).";
        }

        [RelayCommand]
        private void ImportCsv()
        {
            if (SelectedTable is null) { Status = "Ca să importați un CSV, alegeți întâi tabelul în care intră datele (dați clic pe el în listă)."; return; }
            var dlg = new OpenFileDialog { Filter = "CSV / text (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt|Toate fișierele|*.*", Title = $"Importați CSV în „{SelectedTable.Title}”" };
            if (dlg.ShowDialog() == true) ImportCsvFile(dlg.FileName);
        }

        /// <summary>A CSV file as Excel or a text editor saved it; the status says in which encoding it was read.</summary>
        internal void ImportCsvFile(string path)
        {
            string text, encoding;
            try { text = LogAnalyzer.Dfir.Registers.RegisterText.ReadFile(path, out encoding); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "Fișierul nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return; }
            ImportText(text, $"{path} (citit ca {encoding})");
        }

        [RelayCommand]
        private void Paste()
        {
            if (SelectedTable is null) { Status = "Ca să lipiți date, alegeți întâi tabelul în care intră (dați clic pe el în listă)."; return; }
            string text;
            try { text = Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.COMException) { Status = "Clipboard-ul nu este disponibil."; return; }
            if (string.IsNullOrWhiteSpace(text)) { Status = "Clipboard-ul este gol."; return; }
            ImportText(text, "clipboard");
        }

        /// <summary>CSV / tab-separated text into the selected table; the invalid lines are listed with their line numbers and are not added.</summary>
        public void ImportText(string text, string source)
        {
            if (SelectedTable is null) return;
            if (ReplaceOnImport && !MayReplaceRows()) { Status = "Nu s-a importat nimic: modificările nesalvate au rămas pe pagină."; return; }
            Pull();
            var r = ProfileImport.Text(_profile, SelectedTable.Table, text, ReplaceOnImport, LogAnalyzer.UI.Views.ColumnLabels.For);
            Push();
            ShowIssues(r.Issues);
            Status = $"{SelectedTable.Title} din {source}: {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsAccepted, "rând adăugat", "rânduri adăugate")}, {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsRejected, "rând respins", "rânduri respinse")}" + (r.RowsRejected > 0 ? " (vezi lista, pe linii). Coloanele așteptate: " + SelectedTable.Columns + "." : ".");
        }
    }
}
