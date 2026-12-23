using System;
using System.Collections.ObjectModel;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Dfir.Registers;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// "Registru medii" / "Registru utilizatori" (owner decisions 16 and 17): one register as an editable grid - typed in, pasted from a table or imported
    /// (CSV / JSON), validated line by line. It is data only: nothing here is applied to Windows, and every saved change goes to the hash-chained register
    /// audit. An empty register is "registru nedefinit", never "conform".
    /// </summary>
    public abstract class RegisterViewModel<T> : ObservableObject, IUnsavedEdits, IRowDeletion where T : class, IRegisterData, new()
    {
        private T _register = new();
        private string _registerPath;
        private string _status;
        private bool _replaceOnImport;
        private string _sha256 = "";
        private string _definition = "";
        private readonly SaveGuard _guard = new();
        /// <summary>True when the register file is there but could not be read and nothing on the page came from it.</summary>
        private bool _contentUnknown;
        /// <summary>The rows as they are in <see cref="RegisterPath"/> (or nothing, when there is no file).</summary>
        private string _savedRows = "";
        private bool _filling, _dirty;
        private string? _marking;   // null = the person has not touched the field

        /// <summary>The question before something typed is thrown away or a row is deleted; tests answer it themselves.</summary>
        internal Func<string, bool> Confirm { get; set; } = UnsavedEdits.Ask;

        /// <summary>„Tipărește” with unsaved rows: Yes = save first (the default), No = print what is in the table, marked as such; Cancel = nothing.</summary>
        internal Func<string, MessageBoxResult> AskBeforePrint { get; set; } = q => MessageBox.Show(q, "LogAnalyzer", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);

        /// <summary>False = do not print (the person gave up, or the save that was asked for was refused; the status says why).</summary>
        internal bool ReadyToPrint()
        {
            if (!_dirty) return true;
            var answer = AskBeforePrint($"{Title}: există rânduri nesalvate.\n\nDa: salvați întâi registrul, apoi se tipărește.\nNu: se tipărește ce este în tabel, cu mențiunea că nu este conținutul fișierului.\nRevocare: nu se tipărește nimic.");
            if (answer == MessageBoxResult.No) return true;
            if (answer != MessageBoxResult.Yes) { Status = "Nu s-a tipărit nimic."; return false; }
            Save();
            return !_dirty;
        }

        public bool HasUnsavedChanges => _dirty;
        public string UnsavedNotice => _dirty ? "Modificări nesalvate: apăsați „Salvează” ca să le păstrați." : "";
        public string? UnsavedName => _dirty ? Title : null;

        private string RowsKey() => string.Join("\u001e", Rows().Select(r => string.Join("\u001f", r)));

        private void Edited()
        {
            if (_filling) return;
            bool was = _dirty;
            _dirty = RowsKey() != _savedRows;
            if (!_contentUnknown) Definition = Rows().Count is > 0 and var n ? $"definit ({LogAnalyzer.Dfir.Language.RoText.Count(n, "rând", "rânduri")})" : "nedefinit: nu există rânduri";
            if (_dirty && !was) Status = "";   // „Registru salvat…” is no longer true of what is in the table
            OnPropertyChanged(nameof(HasUnsavedChanges));
            OnPropertyChanged(nameof(UnsavedNotice));
        }

        private bool MayDiscard() => !_dirty || Confirm($"{Title}: există modificări nesalvate. Dacă încărcați din nou, ele se pierd.\n\nContinuați?");

        private bool MayReplaceRows() => !_dirty || Confirm($"{Title}: există rânduri nesalvate. Importul le înlocuiește și se pierd.\n\nImportați?");

        /// <summary>„Șterge rândul” and the Delete key: asks first, and names the row.</summary>
        private void DeleteRow(object? item)
        {
            if (!CanEdit) { Status = AccessNotice; return; }
            if (item is not DataRowView view || view.Row.RowState == DataRowState.Detached) { Status = "Alegeți întâi rândul (dați clic într-o celulă a lui)."; return; }
            int line = Data.Rows.IndexOf(view.Row) + 1;
            var name = view.Row.ItemArray.Select(v => v?.ToString() ?? "").FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (!Confirm($"Ștergeți rândul {line}{(name is null ? "" : $" („{name}”)")}?\n\nRândul dispare din fișier abia după „Salvează”.")) return;
            Data.Rows.Remove(view.Row);
            Edited();
            OnPropertyChanged(nameof(IsEmpty));
        }

        /// <summary>The marking printed on the PDF: a proposal the person can change or empty.</summary>
        public string Marking { get => _marking ?? LogAnalyzer.UI.Services.ReportMarking.Proposed; set => SetProperty(ref _marking, value ?? ""); }
        /// <summary>The page came on screen: the proposed marking may have changed since the last time.</summary>
        public void PageShown() => OnPropertyChanged(nameof(Marking));

        /// <summary>The first line under the title in Simplu, and the empty-page panel: each register speaks about itself.</summary>
        public abstract string SimpleLead { get; }
        public abstract string EmptyWhat { get; }
        public abstract string EmptyWhy { get; }
        public abstract string EmptyStep { get; }

        /// <summary>What is valid but needs attention (terms that pass); said when the register is opened and saved.</summary>
        protected virtual System.Collections.Generic.IEnumerable<RegisterIssue> Reminders(T register) => System.Array.Empty<RegisterIssue>();

        private static string? FileProblem(string path) => SaveGuard.Problem(path, json => RegisterImport.FromJson<T>(json).Register is not null);

        protected RegisterViewModel(string? path = null)
        {
            _registerPath = path ?? RegisterStore.DefaultPath<T>();
            _status = "Introduceți rândurile în tabel (sau lipiți / importați), apoi apăsați „Salvează”. Nimic din registru nu se aplică pe Windows.";
            Data = new DataTable(_register.Kind);
            foreach (var c in _register.Columns) Data.Columns.Add(c, typeof(string));
            // the "empty page" panel goes away as soon as the first row is typed, pasted or imported; the hint follows the language level
            Data.RowChanged += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); Edited(); };
            Data.RowDeleted += (_, _) => { OnPropertyChanged(nameof(IsEmpty)); Edited(); };
            Data.ColumnChanged += (_, _) => Edited();
            DeleteRowCommand = new RelayCommand<object?>(DeleteRow);
            System.ComponentModel.PropertyChangedEventManager.AddHandler(LogAnalyzer.UI.Services.LanguageLevelState.Instance, (_, _) => OnPropertyChanged(nameof(Hint)), nameof(LogAnalyzer.UI.Services.LanguageLevelState.IsSimple));
            SaveCommand = new RelayCommand(Save);
            ReloadCommand = new RelayCommand(() => { if (MayDiscard()) LoadFrom(RegisterPath); });
            OpenFileCommand = new RelayCommand(OpenFile);
            ValidateCommand = new RelayCommand(ValidateNow);
            ImportJsonCommand = new RelayCommand(ImportJson);
            ImportCsvCommand = new RelayCommand(ImportCsv);
            PasteCommand = new RelayCommand(Paste);
            EmptyCsvCommand = new RelayCommand(EmptyCsv);
            DiscoverCommand = new AsyncRelayCommand(DiscoverAsync, () => CanEdit);
            PrintCommand = new RelayCommand(Print);
            LoadFrom(_registerPath, startup: true);
            Services.AuthApp.SessionChanged += () => { OnPropertyChanged(nameof(AccessNotice)); OnPropertyChanged(nameof(CanEdit)); DiscoverCommand.NotifyCanExecuteChanged(); };
        }

        /// <summary>True while the grid holds no row: the page then shows the "Ce este / de ce contează / primul pas" panel (rows 16-17).</summary>
        public bool IsEmpty => !_contentUnknown && !Data.Rows.Cast<DataRow>().Any(r => r.ItemArray.Any(v => !string.IsNullOrWhiteSpace(v?.ToString())));
        public string Title => _register.Title;
        public string Columns => string.Join(" · ", System.Linq.Enumerable.Select(_register.Columns, LogAnalyzer.UI.Views.ColumnLabels.For));
        /// <summary>A shown-always line under the title (for the users register: who may edit it, and that the application cannot enforce it yet).</summary>
        public virtual string Notice => "";
        /// <summary>Shown when the signed-in user may read but not change this register (only the global administrator edits; decision 33).</summary>
        public string AccessNotice => LogAnalyzer.Dfir.Auth.OperatorIdentity.MayEditAdministration ? "" : LogAnalyzer.Dfir.Auth.OperatorIdentity.AdministratorOnlyMessage + ". Puteți citi registrul, nu îl puteți modifica.";
        public bool CanEdit => LogAnalyzer.Dfir.Auth.OperatorIdentity.MayEditAdministration;
        public abstract string Hint { get; }
        public DataTable Data { get; }
        public DataView View => Data.DefaultView;
        public ObservableCollection<string> Issues { get; } = new();

        public string RegisterPath { get => _registerPath; private set => SetProperty(ref _registerPath, value); }
        public string Status { get => _status; private set => SetProperty(ref _status, value); }
        public bool ReplaceOnImport { get => _replaceOnImport; set => SetProperty(ref _replaceOnImport, value); }
        public string Sha256 { get => _sha256; private set => SetProperty(ref _sha256, value); }
        /// <summary>"definit (n rânduri)" or "nedefinit".</summary>
        public string Definition { get => _definition; private set => SetProperty(ref _definition, value); }

        public IRelayCommand SaveCommand { get; }
        public IRelayCommand<object?> DeleteRowCommand { get; }
        public IRelayCommand ReloadCommand { get; }
        public IRelayCommand OpenFileCommand { get; }
        public IRelayCommand ValidateCommand { get; }
        public IRelayCommand ImportJsonCommand { get; }
        public IRelayCommand ImportCsvCommand { get; }
        public IRelayCommand PasteCommand { get; }
        public IRelayCommand EmptyCsvCommand { get; }
        /// <summary>"Preia de pe stație": reads what exists on this station (read-only) and adds the missing rows; never changes an existing row.</summary>
        public IAsyncRelayCommand DiscoverCommand { get; }
        /// <summary>False for a register with nothing to read from the station (the "Preia de pe stație" button is then hidden).</summary>
        public virtual bool HasDiscovery => true;

        /// <summary>Planner #10 item 2: "Tipărește" - the register as a printed PDF (title, columns, rows, SHA-256, marking, signature lines). Off unless the register opts in.</summary>
        public IRelayCommand PrintCommand { get; }
        public virtual bool CanPrint => false;
        /// <summary>The title printed on the PDF (ORNISS model wording when the register has one).</summary>
        protected virtual string PrintTitle => _register.Title.ToUpperInvariant();
        /// <summary>The kind written to the export audit.</summary>
        protected virtual string PrintAuditKind => "pdf-register-" + _register.Kind;
        private void Print()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            if (!CanPrint) return;
            if (FileProblem(RegisterPath) is { } unread) { Status = $"Nu s-a tipărit nimic: registrul există, dar nu poate fi citit ({unread}). Un registru necitit nu se tipărește ca registru gol."; return; }
            if (_contentUnknown) { Status = "Nu s-a tipărit nimic: apăsați întâi „Reîncarcă”; ce este în tabel nu provine din registru."; return; }
            if (!ReadyToPrint()) return;
            var dlg = new SaveFileDialog { FileName = $"Registru_{KindInFileName(_register.Kind)}_{DateTime.Now:yyyyMMdd}.pdf", Filter = "PDF (*.pdf)|*.pdf", Title = $"Tipărește: {Title}" };
            if (dlg.ShowDialog() != true) return;
            Pull();
            var snapshot = _register;
            var header = LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(null, out _);
            var integrity = LogAnalyzer.Dfir.Windows.Registers.RegisterReportPdf.Integrity(RegisterPath, snapshot);
            if (LogAnalyzer.UI.Services.ExportAudit.Run(LogAnalyzer.UI.Services.ExportAudit.LiveCaseId, PrintAuditKind, snapshot.Cells().Count, dlg.FileName,
                    () => LogAnalyzer.Dfir.Windows.Registers.RegisterReportPdf.Write(dlg.FileName, snapshot, header, Marking.Trim(), PrintTitle, LogAnalyzer.UI.Views.ColumnLabels.For, integrity: integrity)) is { } refused)
            { Status = refused; return; }
            var signLine = LogAnalyzer.Dfir.Reporting.ReportSigningSettings.Load().SignIfConfigured(dlg.FileName);
            Status = $"Registrul a fost tipărit în {dlg.FileName}. {signLine}";
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(dlg.FileName, /* UNC: just chosen in the dialog */ allowUnc: true) is { } notOpened) Status += " " + notOpened;
        }

        /// <summary>Reads the station on a background task. Returns the observed items for <see cref="MergeObserved"/>.</summary>
        protected abstract System.Collections.Generic.IReadOnlyList<object> Discover();
        /// <summary>Adds the observed items that are not yet in the register; returns the Romanian status line.</summary>
        protected abstract string MergeObserved(T register, System.Collections.Generic.IReadOnlyList<object> observed);

        private async System.Threading.Tasks.Task DiscoverAsync()
        {
            if (!CanEdit) { Status = AccessNotice; return; }
            Status = "Se citește stația…";
            System.Collections.Generic.IReadOnlyList<object> observed;
            try { observed = await System.Threading.Tasks.Task.Run(Discover); }
            catch (Exception ex) { Status = "Stația nu a putut fi citită: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return; }
            Pull();
            var line = MergeObserved(_register, observed);
            Push();
            ShowIssues(_register.Validate());
            Status = line;
        }

        /// <summary>Rows of the grid, without the completely empty ones.</summary>
        public System.Collections.Generic.List<string[]> Rows() =>
            Data.Rows.Cast<DataRow>().Select(r => r.ItemArray.Select(v => v?.ToString() ?? "").ToArray()).Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();

        private void Pull() => _register.SetCells(Rows());

        /// <summary>The register as currently shown (including unsaved edits), for comparisons made elsewhere (e.g. the media page).</summary>
        public T Snapshot() { Pull(); return _register; }

        private void Push()
        {
            _filling = true;
            try
            {
                Data.Clear();
                foreach (var row in _register.Cells()) Data.Rows.Add(row.Cast<object>().ToArray());
            }
            finally { _filling = false; }
            Edited();
            Definition = DefinitionText();
            OnPropertyChanged(nameof(IsEmpty));
        }

        /// <summary>The kind of a register as its file name says it, without marks (the stored code is an English word).</summary>
        internal static string KindInFileName(string kind) => kind switch
        {
            "media" => "suporturi", "users" => "utilizatori", "updates" => "actualizari", "interventions" => "interventii", "backups" => "copii_de_siguranta", "transfers" => "transferuri", _ => kind,
        };

        /// <summary>"registru nedefinit" is said once on the page (in its subtitle); here only the state.</summary>
        private string DefinitionText() => _register.IsDefined ? $"definit ({LogAnalyzer.Dfir.Language.RoText.Count(_register.Cells().Count, "rând", "rânduri")})" : "nedefinit: nu există rânduri";

        /// <summary>The grid now holds what the file holds.</summary>
        private void Stored()
        {
            _savedRows = RowsKey();
            Edited();
        }

        private void ShowIssues(System.Collections.Generic.IEnumerable<RegisterIssue> issues)
        {
            Issues.Clear();
            foreach (var i in issues) Issues.Add(i.ToString());
        }

        /// <summary>The users register as the findings are told now: a person added after an analysis is named on the card and in the report (owner 2026-11-06).</summary>
        private void Announce()
        {
            if (_register is UsersRegister u) LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf = u.PersonOf;
        }

        private void LoadFrom(string path, bool startup = false)
        {
            var r = RegisterStore.Load<T>(path);
            bool unread = r.Register is null && r.Issues.Count > 0;
            _guard.Loaded(path, !unread);
            if (unread)
            {
                // the table stays as it was: a register that cannot be read is never shown (or saved) as an empty one
                ShowIssues(r.Issues);
                if (startup) { _contentUnknown = true; Definition = "necunoscut: fișierul nu a putut fi citit"; OnPropertyChanged(nameof(IsEmpty)); }
                Status = $"Registrul din {path} există, dar nu poate fi citit ({FileProblem(path) ?? "vezi lista de mai jos"}). Nu s-a înlocuit nimic; ce este în tabel nu provine din el.";
                return;
            }
            _contentUnknown = false;
            if (r.Register is null)
            {
                _register = new T();
                Push();
                if (path == RegisterPath) Stored();
                ShowIssues(r.Issues);
                Status = startup ? "Nu există un registru salvat." : "Fișierul nu există.";
                return;
            }
            _register = r.Register;
            Announce();
            Push();
            if (path == RegisterPath) Stored();   // another file opened: its rows are not in the register until „Salvează”
            var reminders = Reminders(_register).ToList();
            ShowIssues(r.Issues.Concat(reminders));
            Status = $"Registru încărcat din {path}." + (r.HasErrors ? " Unele rânduri sunt invalide (vezi lista); ele nu sunt folosite la analiză." : "") + RemindersNote(reminders.Count);
        }

        private static string RemindersNote(int count) => count == 0 ? "" : $" Atenție la termene: {LogAnalyzer.Dfir.Language.RoText.Count(count, "avertisment", "avertismente")} în lista de mai jos.";

        private void OpenFile()
        {
            if (!MayDiscard()) return;
            var dlg = new OpenFileDialog { Filter = "Registru (*.json)|*.json|Toate fișierele|*.*", Title = $"Deschideți {Title.ToLowerInvariant()}" };
            if (dlg.ShowDialog() == true) LoadFrom(dlg.FileName);
        }

        private void ValidateNow()
        {
            Pull();
            var issues = _register.Validate();
            ShowIssues(issues);
            Status = issues.Any(i => i.IsError) ? $"{LogAnalyzer.Dfir.Language.RoText.Count(issues.Count(i => i.IsError), "eroare", "erori")}; corectați rândurile indicate înainte de salvare." : "Registrul este valid.";
        }

        private void Save()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.Registers, out var licenseRefusal)) { Status = licenseRefusal; return; }
            Pull();
            if (_guard.Refusal(RegisterPath, FileProblem(RegisterPath), out var kept) is { } refused) { Status = refused; return; }
            try
            {
                var issues = RegisterStore.Save(_register, RegisterPath, out var sha, action: "save");
                ShowIssues(issues);
                if (issues.Any(i => i.IsError)) { Status = $"Nu s-a salvat nimic: {LogAnalyzer.Dfir.Language.RoText.Count(issues.Count(i => i.IsError), "eroare", "erori")} (vezi lista, pe linii)."; return; }
                Sha256 = sha;
                Push();       // the stored form of what was typed (dates, spaces)
                Stored();
                var reminders = Reminders(_register).ToList();
                ShowIssues(issues.Concat(reminders));
                Announce();
                _contentUnknown = false;
                Definition = DefinitionText();
                OnPropertyChanged(nameof(IsEmpty));
                Status = $"Registru salvat în {RegisterPath} (SHA-256 {sha}). Se folosește la următoarea analiză; fiecare caz își păstrează o copie și amprenta ei în custodie. Modificarea este în jurnalul de audit al registrelor." + kept + RemindersNote(reminders.Count);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status = "Registrul nu a putut fi scris: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
        }

        private void ImportJson()
        {
            var dlg = new OpenFileDialog { Filter = "Registru JSON (*.json)|*.json|Toate fișierele|*.*", Title = "Importați un registru (format propriu)" };
            if (dlg.ShowDialog() != true) return;
            var json = RegisterText.ReadFile(dlg.FileName, out var encoding);
            if (RegisterText.Damaged(json)) { Status = $"Nu s-a importat nimic: {dlg.FileName} are caractere care nu pot fi citite."; return; }
            ImportJsonText(json, $"{dlg.FileName} (citit ca {encoding})");
        }

        public void ImportJsonText(string json, string source)
        {
            var r = RegisterImport.FromJson<T>(json);
            ShowIssues(r.Issues);
            if (r.Register is null) { Status = $"Importul din {source} a eșuat; nimic nu s-a schimbat."; return; }
            if (!MayReplaceRows()) { Status = "Nu s-a importat nimic: rândurile nesalvate au rămas în tabel."; return; }
            _register = r.Register;
            Announce();
            Push();
            Status = $"Importat din {source}: {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsAccepted, "rând valid", "rânduri valide")}, {r.RowsRejected} cu erori (rămân în tabel, marcate în listă; nu se salvează până nu sunt corectate).";
        }

        private void ImportCsv()
        {
            var dlg = new OpenFileDialog { Filter = "CSV / text (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt|Toate fișierele|*.*", Title = $"Importați CSV în „{Title}”" };
            if (dlg.ShowDialog() == true) ImportFile(dlg.FileName);
        }

        /// <summary>A CSV file as Excel or a text editor saved it; the status says in which encoding it was read.</summary>
        internal void ImportFile(string path)
        {
            string text, encoding;
            try { text = RegisterText.ReadFile(path, out encoding); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "Fișierul nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return; }
            ImportText(text, $"{path} (citit ca {encoding})");
        }

        private void EmptyCsv()
        {
            var dlg = new SaveFileDialog { FileName = $"Registru_{KindInFileName(_register.Kind)}_gol.csv", Filter = "CSV (*.csv)|*.csv", Title = $"Salvați fișierul gol pentru „{Title}”" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                if (LogAnalyzer.UI.Services.ExportAudit.Run(LogAnalyzer.UI.Services.ExportAudit.LiveCaseId, "csv-registru-gol", 0, dlg.FileName,
                        () => File.WriteAllText(dlg.FileName, RegisterImport.EmptyCsv(_register, LogAnalyzer.UI.Views.ColumnLabels.For), new System.Text.UTF8Encoding(true))) is { } refused)
                { Status = refused; return; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "Fișierul nu a putut fi scris: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); return; }
            Status = $"Fișierul gol a fost scris în {dlg.FileName}. Completați câte un rând pentru fiecare înregistrare, apoi „Importă CSV…”; linia care începe cu „{RegisterImport.ExampleMark}” nu se importă.";
        }

        private void Paste()
        {
            string text;
            try { text = Clipboard.GetText(); }
            catch (System.Runtime.InteropServices.COMException) { Status = "Clipboard-ul nu este disponibil."; return; }
            if (string.IsNullOrWhiteSpace(text)) { Status = "Clipboard-ul este gol."; return; }
            ImportText(text, "clipboard");
        }

        /// <summary>CSV / tab-separated text into the grid; the invalid lines are listed with their line numbers and are not added.</summary>
        public void ImportText(string text, string source)
        {
            if (ReplaceOnImport && !MayReplaceRows()) { Status = "Nu s-a importat nimic: rândurile nesalvate au rămas în tabel."; return; }
            Pull();
            var r = RegisterImport.Text(_register, text, ReplaceOnImport, LogAnalyzer.UI.Views.ColumnLabels.For,
                lost => Confirm($"{Title}: nu au fost recunoscute și nu vor fi citite coloanele: {string.Join(", ", lost.Select(n => $"„{n}”"))}. Pot fi date sau autorizări care se pierd.\n\nAdăugați totuși rândurile?"));
            if (r.GivenUp) { ShowIssues(r.Issues); Status = "Nu s-a importat nimic. Redenumiți în fișier coloanele din listă (numele așteptate: " + Columns + ")."; return; }
            Push();
            ShowIssues(_register is UsersRegister users ? r.Issues.Concat(users.SharedAccounts()) : r.Issues);
            Status = $"{Title} din {source}: {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsAccepted, "rând adăugat", "rânduri adăugate")}, {LogAnalyzer.Dfir.Language.RoText.Count(r.RowsRejected, "respins", "respinse")}" + (r.RowsRejected > 0 ? " (vezi lista, pe linii). Coloanele așteptate: " + Columns + "." : ".");
        }
    }

    /// <summary>"Registru medii" (decision 16): registration number, serial, VID/PID, type, classification, assigned user, zone, validity, status.</summary>
    public sealed class MediaRegisterViewModel : RegisterViewModel<MediaRegister>
    {
        public MediaRegisterViewModel(string? path = null) : base(path) { }

        public override string SimpleLead => "Lista mediilor de stocare ale unității. Apăsați „Preia de pe stație”; completați apoi autorizarea, zona și utilizatorul.";
        public override string EmptyWhat => "Registrul de medii este lista suporturilor de stocare ale unității: serie, tip, nivel, cui îi sunt atribuite.";
        public override string EmptyWhy => "Mediile văzute pe stație se compară cu această listă. Un registru gol nu înseamnă „conform”.";
        public override string EmptyStep => "Primul pas: apăsați „Preia de pe stație” (doar citire), apoi completați fiecare rând și salvați.";

        /// <summary>
        /// Every medium the station knows (full device inventory: internal disks, USB storage, cards, portable devices; with history from the
        /// partition log), plus the earlier sources (USBSTOR, portable device labels, mounted volumes). One row per serial.
        /// </summary>
        protected override System.Collections.Generic.IReadOnlyList<object> Discover()
        {
            var observed = new System.Collections.Generic.List<LogAnalyzer.Dfir.Registers.ObservedMedium>();
            foreach (var d in LogAnalyzer.Dfir.Windows.Devices.DeviceInventory.Collect().Devices)
            {
                string? type = d.Kind switch
                {
                    LogAnalyzer.Dfir.Devices.DeviceKind.UsbStorage or LogAnalyzer.Dfir.Devices.DeviceKind.ExternalDisk => "USB",
                    LogAnalyzer.Dfir.Devices.DeviceKind.InternalDisk => d.Name.Contains("SSD", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || d.Bus.Contains("NVME", StringComparison.OrdinalIgnoreCase) || d.InstanceId.Contains("NVME", StringComparison.OrdinalIgnoreCase) ? "SSD" : "HDD",
                    LogAnalyzer.Dfir.Devices.DeviceKind.MemoryCard or LogAnalyzer.Dfir.Devices.DeviceKind.PortableDevice or LogAnalyzer.Dfir.Devices.DeviceKind.Thunderbolt => "other",
                    _ => null,   // optical drives, Bluetooth, network and virtual disks are not media of the register
                };
                if (type is null || d.Serial.Length == 0) continue;
                observed.Add(new(d.Serial, d.VidPid, $"{d.Manufacturer} {d.Model}".Trim() is { Length: > 0 } m ? m : d.Name, d.VolumeLabel, type, d.Sources, d.LastConnectedUtc ?? d.FirstConnectedUtc));
            }
            foreach (var o in LogAnalyzer.Dfir.Windows.Registers.StationDiscovery.ObservedMedia())
                if (o.Serial.Length == 0 || !observed.Any(x => LogAnalyzer.Dfir.Registers.MediaRegister.NormalizeSerial(x.Serial) == LogAnalyzer.Dfir.Registers.MediaRegister.NormalizeSerial(o.Serial)))
                    observed.Add(o);
            return observed.Cast<object>().ToList();
        }

        protected override string MergeObserved(MediaRegister register, System.Collections.Generic.IReadOnlyList<object> observed)
        {
            var unit = LogAnalyzer.Dfir.Registers.StationName.Parse(Environment.MachineName).UnitCode;
            var c = LogAnalyzer.Dfir.Registers.RegisterAutoFill.MergeMedia(register, observed.Cast<LogAnalyzer.Dfir.Registers.ObservedMedium>(), unit, DateTimeOffset.UtcNow);
            return $"Preluat de pe stație: {LogAnalyzer.Dfir.Language.RoText.Count(c.Added, "mediu nou", "medii noi")}; deja în registru: {c.AlreadyPresent}. Salvați ca să păstrați.";
        }

        public override string Hint =>
            "Rândurile vin de pe stație (mediile conectate sau văzute pe ea); persoana completează doar ce stația nu poate ști: autorizația (nivelul), zona și utilizatorul atribuit. " +
            "RegistrationNumber (unic); Serial; VidPid (0951:1666, opțional); Type: USB | HDD | SSD | CD | DVD | other; Classification: nivel NATO, UE sau național (gol = nemarcat; nu există nivel neclasificat); " +
            "AssignedUser: DOMENIU\\utilizator; Zone; ValidFrom/ValidTo: yyyy-MM-dd; Status: active | withdrawn | destroyed. Mediile observate se compară cu acest registru: AUTHORIZED / REGISTERED / UNREGISTERED / UNAUTHORIZED / UNKNOWN.";
    }

    /// <summary>
    /// "Registrul actualizărilor offline" (control research P5, manual check M05): every update brought to the isolated station on a medium. The station
    /// control compares the Windows updates installed in the control period with it (check S04).
    /// </summary>
    public sealed class UpdateRegisterViewModel : RegisterViewModel<UpdateRegister>
    {
        public UpdateRegisterViewModel(string? path = null) : base(path) { }

        public override string SimpleLead => "Lista actualizărilor aduse pe stație pe un suport. Apăsați „Preia de pe stație”; completați apoi de unde provin și cine le-a adus.";
        public override string EmptyWhat => "Registrul actualizărilor offline ține fiecare actualizare adusă pe stația izolată pe un suport.";
        public override string EmptyWhy => "Controlul stației compară actualizările instalate în perioadă cu acest registru. Un registru gol nu înseamnă „conform”.";
        public override string EmptyStep => "Primul pas: apăsați „Preia de pe stație” (doar citire) sau scrieți primul rând în tabel, apoi salvați.";

        protected override System.Collections.Generic.IReadOnlyList<object> Discover() =>
            LogAnalyzer.Dfir.Windows.Audit.StationFactCollector.ReadInstalledUpdates().Cast<object>().ToList();

        protected override string MergeObserved(UpdateRegister register, System.Collections.Generic.IReadOnlyList<object> observed)
        {
            var c = register.MergeInstalled(observed.Cast<LogAnalyzer.Dfir.Windows.Audit.InstalledUpdateFact>().Select(u => (u.HotFixId, u.InstalledOn)));
            return $"Preluat de pe stație: {LogAnalyzer.Dfir.Language.RoText.Count(c.Added, "actualizare Windows nouă", "actualizări Windows noi")}; deja în registru: {c.AlreadyPresent}. Completați proveniența și cine a adus suportul, apoi salvați.";
        }

        public override string Hint =>
            "Date: yyyy-MM-dd (ziua aplicării); Kind: windows | antivirus | aplicatie; Package: numele pachetului, iar pentru Windows numărul KB (ex. KB5031234); " +
            "Sha256: amprenta pachetului (64 hex); Origin: de unde provine pachetul; BroughtBy: cine a adus suportul; Medium: numărul suportului din " + LogAnalyzer.Dfir.Analysis.MediaWording.Pick("registrul de medii", "evidența unității") + "; Notes.";
    }

    /// <summary>
    /// "Registrul intervențiilor hardware și software" (planner #9 item 7; HG 585 art. 277 and 329 alin. 2; ORNISS model Anexa 14): every intervention on the station with its
    /// performer and witness. Entered by hand; the station control checks it (check S08). Nothing can be read from the station for it.
    /// </summary>
    public sealed class InterventionRegisterViewModel : RegisterViewModel<InterventionRegister>
    {
        public InterventionRegisterViewModel(string? path = null) : base(path) { }

        public override string SimpleLead => "Fiecare intervenție pe echipamentele sau programele stației, cu executantul și martorul. Se scrie de mână.";
        public override string EmptyWhat => "Registrul intervențiilor arată cine a intervenit pe stație, ce a făcut și cine a fost martor.";
        public override string EmptyWhy => "Controlul stației verifică acest registru. Un registru gol nu înseamnă „conform”.";
        public override string EmptyStep => "Primul pas: scrieți prima intervenție direct în tabel, apoi apăsați „Salvează”.";

        /// <summary>Interventions are written by people; nothing on the station can be read into this register.</summary>
        public override bool HasDiscovery => false;

        /// <summary>ORNISS model, Anexa 14: the intervention register has a printed form.</summary>
        public override bool CanPrint => true;
        protected override string PrintTitle => "Registrul de evidență a intervențiilor hardware și software".ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ro-RO"));
        protected override string PrintAuditKind => "pdf-register-interventii";

        protected override System.Collections.Generic.IReadOnlyList<object> Discover() => System.Array.Empty<object>();

        protected override string MergeObserved(InterventionRegister register, System.Collections.Generic.IReadOnlyList<object> observed) =>
            "Intervențiile nu se pot citi de pe stație: treceți fiecare intervenție de mână (executant și martor), apoi salvați.";

        public override string Hint =>
            "Data: aaaa-LL-zz; Ora: HH:mm (opțional); Stația; Felul: hardware | software | configurare | reparatie; Componentele sau programele afectate; Descrierea; " +
            "Executantul și Martorul: două persoane diferite (orice modificare a sistemului se face de cel puțin 2 persoane); Autorizarea: referința, dacă există; " +
            "Verificare după intervenție: data și persoana (cerută după hardware sau reparație, în 7 zile); Observații.";
    }

    /// <summary>
    /// "Registrul copiilor de siguranță" (planner #10 item 3; ORNISS model Anexa 21): every backup copy with its medium, who made it, where it is kept and the restore test.
    /// Entered by hand; the station control checks it (check S09). Nothing can be read from the station for it.
    /// </summary>
    public sealed class BackupRegisterViewModel : RegisterViewModel<BackupRegister>
    {
        public BackupRegisterViewModel(string? path = null) : base(path) { }

        public override string SimpleLead => "Fiecare copie de siguranță: când, pe ce suport, cine a făcut-o și unde se păstrează. Se scrie de mână.";
        public override string EmptyWhat => "Registrul copiilor de siguranță ține fiecare copie făcută și testul ei de restaurare.";
        public override string EmptyWhy => "Controlul stației verifică vechimea ultimei copii și a ultimului test. Un registru gol nu înseamnă „conform”.";
        public override string EmptyStep => "Primul pas: scrieți prima copie direct în tabel, apoi apăsați „Salvează”.";

        /// <summary>Backup copies are written down by people; nothing on the station can be read into this register.</summary>
        public override bool HasDiscovery => false;

        /// <summary>ORNISS model, Anexa 21: the backup register has a printed form.</summary>
        public override bool CanPrint => true;
        protected override string PrintTitle => "Registrul de evidență a copiilor de siguranță".ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ro-RO"));
        protected override string PrintAuditKind => "pdf-register-copii-siguranta";

        protected override System.Collections.Generic.IReadOnlyList<object> Discover() => System.Array.Empty<object>();

        protected override string MergeObserved(BackupRegister register, System.Collections.Generic.IReadOnlyList<object> observed) =>
            "Copiile de siguranță nu se pot citi de pe stație: treceți fiecare copie de mână (data, suportul, cine a făcut-o), apoi salvați.";

        public override string Hint =>
            "Data: aaaa-LL-zz; Stația; Ce s-a copiat: date sau sistem; Suportul și numărul lui din " + LogAnalyzer.Dfir.Analysis.MediaWording.Pick("registrul de medii", "evidența unității") + ", dacă există; Făcută de; Locul de păstrare; " +
            "Testul de restaurare: data și persoana (opțional, dar controlul îl cere cel puțin o dată la 180 de zile); Observații.";
    }

    /// <summary>"Registru utilizatori" (decision 17): persons, accounts and clearances, entered by hand by the global administrator.</summary>
    public sealed class UsersRegisterViewModel : RegisterViewModel<UsersRegister>
    {
        public UsersRegisterViewModel(string? path = null) : base(path) { }

        public override string SimpleLead => "Lista persoanelor care lucrează pe stație. Apăsați „Preia de pe stație”; o completați apoi cu autorizările.";
        public override string EmptyWhat => EmptyStates.UsersWhat;
        public override string EmptyWhy => EmptyStates.UsersWhy;
        public override string EmptyStep => EmptyStates.UsersStep;

        /// <summary>The list of persons is the first paper asked for at a control.</summary>
        public override bool CanPrint => true;
        protected override string PrintTitle => "Registrul de evidență a utilizatorilor".ToUpper(System.Globalization.CultureInfo.GetCultureInfo("ro-RO"));
        protected override string PrintAuditKind => "pdf-register-utilizatori";

        protected override System.Collections.Generic.IEnumerable<RegisterIssue> Reminders(UsersRegister register) =>
            register.Reminders(DateOnly.FromDateTime(DateTime.Now),
                LogAnalyzer.Dfir.Profile.ProcedureProfile.EffectiveTrainingMaxAgeDays(LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.Current?.TrainingMaxAgeDays ?? 0));

        protected override System.Collections.Generic.IReadOnlyList<object> Discover() =>
            LogAnalyzer.Dfir.Windows.Registers.StationDiscovery.ObservedAccounts().Cast<object>().ToList();

        protected override string MergeObserved(UsersRegister register, System.Collections.Generic.IReadOnlyList<object> observed)
        {
            var c = LogAnalyzer.Dfir.Registers.RegisterAutoFill.MergeUsers(register, observed.Cast<LogAnalyzer.Dfir.Registers.ObservedAccount>(), DateTimeOffset.UtcNow);
            return $"Preluat de pe stație: {LogAnalyzer.Dfir.Language.RoText.Count(c.Added, "cont nou", "conturi noi")}; deja în registru: {c.AlreadyPresent}. Salvați ca să păstrați.";
        }

        // the stored sentence starts in lower case (it is a pinned constant of the register); on screen it is a subtitle and starts with a capital
        public override string Notice => UsersRegister.EditNotice.Length == 0 ? "" : char.ToUpper(UsersRegister.EditNotice[0], System.Globalization.CultureInfo.GetCultureInfo("ro-RO")) + UsersRegister.EditNotice[1..];

        /// <summary>Simplu: the field names in Romanian only; Expert keeps the English column names next to them.</summary>
        public override string Hint => LogAnalyzer.Dfir.Language.LanguageLevelContext.IsExpert ? ExpertHint : SimpleHint;

        private const string SimpleHint =
            "Rândurile vin de pe stație (conturile existente sau folosite pe ea); persoana completează doar ce stația nu poate ști: autorizarea (nivelul), zonele și nevoia de a cunoaște. " +
            "Persoana; Conturi: DOMENIU\\utilizator, separate prin ; sau |; Identificatori cont (SID): opțional; Autorizație: nivel NATO, UE sau național (un rând pentru fiecare abilitare; gol = fără abilitare); " +
            "Autorizație valabilă de la; Autorizație valabilă până la: aaaa-LL-zz sau zz.ll.aaaa; Necesitatea de a cunoaște: note; Zone permise: zone separate prin ; sau |; " +
            "Ultima instruire și Angajament semnat: aaaa-LL-zz (opționale; verificarea U07 din control le cere). Abilitările se introduc manual; nu se deduc din nimic.";

        // the English words are the column names an imported CSV / JSON file must carry: said as such, never mixed into the legend
        private const string ExpertHint = SimpleHint +
            " Numele coloanelor la import (CSV / JSON): Person, Accounts, Sids, Clearance, ClearanceValidFrom, ClearanceValidTo, NeedToKnow, ZonesAllowed, LastTraining, PledgeSigned.";
    }
}
