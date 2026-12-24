using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// One row of the real-time device monitor: the device as the journal knows it, a status circle (green while connected, red after) and the editable
    /// „Nr. de înregistrare”. Editing the number goes through <see cref="DeviceMonitorViewModel.SetRegistrationNumber"/> (sealed audit first, then the journal).
    /// There are no driver columns: „Nu funcționează (fără driver)” is only a status word.
    /// </summary>
    public sealed partial class DeviceMonitorRow : ObservableObject
    {
        private readonly DeviceMonitorViewModel _owner;
        private string _registrationNumber;

        public DeviceMonitorRow(DeviceJournalEntry e, DeviceMonitorViewModel owner)
        {
            _owner = owner;
            Identity = e.Identity;
            _registrationNumber = e.RegistrationNumber;
            Update(e);
        }

        public string Identity { get; }
        [ObservableProperty] private bool _present;
        [ObservableProperty] private DeviceClass _class;
        [ObservableProperty] private DeviceStatus _status;
        [ObservableProperty] private string _statusTip = "";
        [ObservableProperty] private string _name = "";
        [ObservableProperty] private string _manufacturer = "";
        /// <summary>Tooltip of the „Producător” cell when the driver provider is hidden (Bluetooth rows).</summary>
        public const string BluetoothMakerTip = "Producătorul nu este raportat prin Bluetooth";
        /// <summary>
        /// What the „Producător” column shows (display only; the journal and the CSV keep the raw value). A Bluetooth row whose manufacturer is „Microsoft” with no VID is the
        /// Windows driver provider, not the device maker: „—”.
        /// </summary>
        public static string ManufacturerDisplay(DeviceClass cls, string manufacturer, string vidPid) =>
            cls is DeviceClass.Bluetooth or DeviceClass.BluetoothAdapter
            && string.Equals((manufacturer ?? "").Trim(), "Microsoft", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(DeviceMonitorRules.SplitVidPid(vidPid ?? "").Vid)
                ? "—" : manufacturer ?? "";
        public string ManufacturerText => ManufacturerDisplay(Class, Manufacturer, VidPid);
        public string ManufacturerCellTip => ManufacturerText == "—" && Manufacturer.Length > 0 ? BluetoothMakerTip : ManufacturerText;
        [ObservableProperty] private string _model = "";
        [ObservableProperty] private string _vidPid = "";
        [ObservableProperty] private string _vid = "";
        [ObservableProperty] private string _pid = "";
        [ObservableProperty] private string _serial = "";
        [ObservableProperty] private string _capacityText = "";
        [ObservableProperty] private string _letter = "";
        [ObservableProperty] private string _label = "";
        [ObservableProperty] private string _connectedUser = "";
        [ObservableProperty] private string _instanceId = "";
        [ObservableProperty] private string _firstSeenText = "";
        [ObservableProperty] private string _lastConnectedText = "";
        [ObservableProperty] private string _lastDisconnectedText = "";
        /// <summary>The raw values the columns sort by (the text of a date is dd.MM.yyyy, which does not sort as a date).</summary>
        [ObservableProperty] private long _capacityBytes;
        [ObservableProperty] private DateTimeOffset _firstSeenUtc;
        [ObservableProperty] private DateTimeOffset? _lastConnectedUtc;
        [ObservableProperty] private DateTimeOffset? _lastDisconnectedUtc;
        [ObservableProperty] private string _alertText = "";
        [ObservableProperty] private bool _alertIsCritical;

        public string ClassText => DeviceMonitorRules.ClassText(Class);
        public string StatusText => DeviceMonitorRules.StatusText(Status);
        public bool IsStorageMedium => DeviceMonitorRules.IsStorageMedium(Class);
        /// <summary>„Registru”, from the SEALED audit (never from the journal alone): „Înregistrat”, „Neînregistrat” or „Neconfirmat (nesigilat)”.</summary>
        public RegistryState Registry => _mediumMismatch ? RegistryState.NotRegistered : _owner.RegistryStateOf(Identity, _registrationNumber);
        private bool _mediumMismatch;
        public string RegistryText => DeviceMonitorReport.RegistryTextOf(Registry);
        /// <summary>Row 12: the registry state only means something for storage media; a mouse, keyboard or Bluetooth device shows "—" (tooltip: not required).</summary>
        public static string RegistryCellTextFor(bool isStorage, string registryText) => isStorage ? registryText : "—";
        public string RegistryCellText => RegistryCellTextFor(IsStorageMedium, RegistryText);
        public string RegistrationCellTip => IsStorageMedium ? "" : "Nu se cere: numărul de înregistrare este doar pentru medii de stocare.";
        /// <summary>A storage medium whose registration the sealed audit does not confirm (no number, a different one, or one still pending): the row is shown in red.</summary>
        public bool NeedsRegistration => IsStorageMedium && Registry != RegistryState.Registered;
        /// <summary>A storage medium with no registration number at all (the filter and the summary count these).</summary>
        public bool HasNoNumber => IsStorageMedium && (_registrationNumber.Trim().Length == 0 || _mediumMismatch);

        /// <summary>„Nr. de înregistrare”: editable for every device. A change the sealed audit refuses is undone and the reason shown on the page.</summary>
        public string RegistrationNumber
        {
            get => _registrationNumber;
            set
            {
                var v = (value ?? "").Trim();
                if (v == _registrationNumber) return;
                if (_owner.SetRegistrationNumber(this, _registrationNumber, v)) _registrationNumber = v;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NeedsRegistration));
                OnPropertyChanged(nameof(RegistryText)); OnPropertyChanged(nameof(RegistryCellText));
                _owner.Refresh(this);
            }
        }

        partial void OnStatusChanged(DeviceStatus value) => OnPropertyChanged(nameof(StatusText));
        partial void OnClassChanged(DeviceClass value) { OnPropertyChanged(nameof(ClassText)); OnPropertyChanged(nameof(IsStorageMedium)); OnPropertyChanged(nameof(NeedsRegistration)); OnPropertyChanged(nameof(RegistryCellText)); OnPropertyChanged(nameof(RegistrationCellTip)); }

        public void Update(DeviceJournalEntry e, string alertText = "", bool alertCritical = false)
        {
            Present = e.Present; Class = DeviceMonitorRules.DisplayClass(e); Status = e.Status;
            StatusTip = StatusText + (e.Present && e.ConfigManagerErrorCode > 0 ? $" (cod {e.ConfigManagerErrorCode}: {DeviceMonitorRules.ProblemText(e.ConfigManagerErrorCode)})" : "") + (DeviceMonitorRules.DisplayDetail(e) is { Length: > 0 } dd ? " – " + dd : "");
            // a row an older version named after the drive letter („F:\”) shows the model or the manufacturer instead
            var name = DeviceMonitorRules.FriendlyName([e.Name], e.Model.Length > 0 ? e.Model : LogAnalyzer.Dfir.Devices.DeviceJournalMerge.KnownManufacturer(e.Manufacturer).Length > 0 ? e.Manufacturer.Trim() : "");
            Name = name.Length > 0 ? name : "(fără nume)"; Manufacturer = e.Manufacturer; Model = e.Model; VidPid = e.VidPid;
            Serial = DeviceMonitorRules.SerialText(e.Serial, e.NoUniqueSerial, e.GenericSerial);
            (Vid, Pid) = DeviceMonitorRules.SplitVidPid(e.VidPid);
            // capacity, letter and label belong to storage media only
            bool storage = DeviceMonitorRules.IsStorageMedium(e.Class);
            CapacityBytes = storage ? e.CapacityBytes : 0;
            CapacityText = storage ? DeviceText.CapacityRo(e.CapacityBytes) : "";
            Letter = storage ? e.VolumeLetters : ""; Label = storage ? e.VolumeLabel : "";
            ConnectedUser = e.ConnectedUser.Length > 0 ? e.ConnectedUser : "—";
            InstanceId = e.InstanceId;
            FirstSeenUtc = e.FirstSeenUtc; LastConnectedUtc = e.LastConnectedUtc; LastDisconnectedUtc = e.LastDisconnectedUtc;
            FirstSeenText = DeviceMonitorViewModel.When(e.FirstSeenUtc);
            LastConnectedText = DeviceMonitorViewModel.When(e.LastConnectedUtc);
            LastDisconnectedText = DeviceMonitorViewModel.When(e.LastDisconnectedUtc);
            AlertText = alertText; AlertIsCritical = alertCritical;
            if (e.RegistrationMediumMismatch != _mediumMismatch) { _mediumMismatch = e.RegistrationMediumMismatch; OnPropertyChanged(nameof(NeedsRegistration)); }
            if (e.RegistrationNumber != _registrationNumber) { _registrationNumber = e.RegistrationNumber; OnPropertyChanged(nameof(RegistrationNumber)); OnPropertyChanged(nameof(NeedsRegistration)); }
            OnPropertyChanged(nameof(RegistryText));
            OnPropertyChanged(nameof(ManufacturerText)); OnPropertyChanged(nameof(ManufacturerCellTip));
        }

        /// <summary>The cells of the CSV row, in the order of <see cref="DeviceCsv.Headers"/>.</summary>
        public IReadOnlyList<string> CsvCells() =>
        [
            StatusText, Name, ClassText, Manufacturer, Model, Vid, Pid, Serial, CapacityText, Letter, Label, ConnectedUser,
            FirstSeenText, LastConnectedText, LastDisconnectedText, RegistrationNumber, RegistryText, AlertText,
        ];
    }

    /// <summary>
    /// Real-time device monitor (owner decision 2026-10-16, modelled on Endpoint Protector's device control view; observe and alert only): storage media and
    /// externally connected devices (<see cref="DeviceScope"/>) appear as soon as they are connected and turn red when they are disconnected, without any button.
    /// The device list is read through SetupAPI and diffed by Plug and Play id; a change is noticed from the WMI device events of
    /// <see cref="LogAnalyzer.Dfir.Windows.Devices.DeviceWatcher"/>, or by reading the list every 2 seconds when the events are not available. Rows are kept in a
    /// JSON journal under ProgramData, so they survive a restart. The monitor's own running windows (start, heartbeat every 15 minutes, stop), lost intervals,
    /// alerts and registration numbers go to the sealed audit: the control computes coverage only from those records.
    /// </summary>
    public partial class DeviceMonitorViewModel : ObservableObject, IDisposable
    {
        public static readonly TimeSpan PollWithoutEvents = TimeSpan.FromSeconds(2), PollWithEvents = TimeSpan.FromSeconds(30);

        /// <summary>A gap between two readings longer than this (the station slept, the application was frozen) is recorded as a lost interval.</summary>
        public static readonly TimeSpan LostIntervalThreshold = TimeSpan.FromMinutes(3);

        private readonly Func<IReadOnlyList<PnpSnapshotEntry>> _snapshot;
        private readonly Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, MediumInfo>> _media;
        private readonly Func<string, string, AuditRefusal?> _audit;
        private readonly Func<DeviceAuditReading?>? _auditReader;
        private readonly Func<DeviceJournal, string?> _save;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<string> _consoleUser;
        private readonly bool _isolated;
        private bool _owner;
        /// <summary>monitor.lock was held when the application started: the attempt to take the monitor over (null journal = still held), its timer and since when.</summary>
        private readonly Func<(DeviceJournal? Journal, string Problem)>? _takeOwnership;
        private Timer? _lockTimer;
        private DateTimeOffset _lockHeldSince;
        private bool _eventsAvailable, _eventsTurnedOff;
        public static readonly TimeSpan LockRetry = TimeSpan.FromSeconds(30);
        /// <summary>The reason of the gap sealed for a time in which monitor.lock kept this copy of the application from watching.</summary>
        public const string LockHeldGap = "fișierul monitor.lock era ținut de alt program sau de altă copie a aplicației, iar această copie nu a urmărit dispozitivele";
        private readonly DeviceJournal _journal;
        private readonly Dictionary<string, DeviceMonitorRow> _rows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MediumInfo> _mediaCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly AlertRateLimiter _limiter = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly string _runId = Guid.NewGuid().ToString("N");
        private List<PnpSnapshotEntry> _last = [];
        private string _mediaSignature = "";
        private DateTimeOffset? _lastReadUtc;
        private (DateTimeOffset From, string Reason)? _pendingLoss;
        /// <summary>Whether the readings of the device list fail now, since when and why: one sealed record when they stop, one when they are back.</summary>
        private readonly DeviceReadings _readings = new(LostIntervalThreshold);
        /// <summary>A reading that lasts longer than this did not answer; the start of the one that runs now.</summary>
        public static readonly TimeSpan StuckReading = TimeSpan.FromMinutes(1);
        private DateTimeOffset? _readingSince;
        private DateTimeOffset? _resumeFrom;
        private bool _started, _stopped;
        private Timer? _timer, _beat;
        private CancellationTokenSource? _debounce;
        /// <summary>
        /// The dispatcher of the thread that created the monitor (the window's thread in the application; none in tests). Timer work is posted there and
        /// never to whatever <see cref="System.Windows.Application.Current"/> happens to be: a process-wide application can belong to another thread.
        /// </summary>
        private readonly System.Windows.Threading.Dispatcher? _dispatcher = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
        /// <summary>First-seen records whose audit write was refused: retried at every reading (without its sealed record a row is a tampering finding in D05).</summary>
        private readonly List<PendingSeal> _unsealed = [];
        private readonly PendingSealStore? _pendingStore;
        private readonly Func<IReadOnlyCollection<string>, IReadOnlySet<string>?>? _alreadySealed;
        private string _storedPending = "";
        /// <summary>The sentence about the pending file that is on the page now ("" = none): replaced when it changes, taken away when it is no longer true.</summary>
        private string _pendingNote = "";
        /// <summary>The sentence about a journal that could not be read ("" = it was read), the reader that tries again and the time from which it is kept in memory only.</summary>
        private string _unreadNote = "";
        private readonly Func<(DeviceJournal? Disk, string Problem)>? _readAgain;
        private DateTimeOffset _unreadSince;
        /// <summary>The sentence about media whose number could not be checked when they were connected ("" = none).</summary>
        private string _unprovenNote = "";
        /// <summary>The sentence about the capacity, letter and label of the connected media while they cannot be read ("" = they were read).</summary>
        private string _mediaNote = "";
        /// <summary>The sentence about the start of this run while the sealed audit does not have it ("" = it has it).</summary>
        private string _startNote = "";
        internal const string StartNotSealedYet = "Pornirea monitorului nu a putut fi trecută încă în jurnalul de audit (se reîncearcă); fără ea, controlul nu poate dovedi că monitorul a rulat.";
        /// <summary>Identities this process itself saw present: their disconnection may be sealed without asking the sealed audit.</summary>
        private readonly HashSet<string> _seenLive = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The problem code and active state last sealed for each present device (a change, a first sight or a reconnection is sealed).</summary>
        private readonly Dictionary<string, (int Code, bool Active)> _sealedStates = new(StringComparer.OrdinalIgnoreCase);
        private bool _pendingDirty, _inPlaceNoted;
        private long _inPlaceSeen;

        /// <param name="snapshot">Reads the present devices (SetupAPI).</param>
        /// <param name="media">Reads the medium of each drive (capacity, volume serial, letters, label) for the drive ids asked.</param>
        /// <param name="audit">Writes one entry to the sealed operation audit: (event, detail) → null when written, otherwise the reason.</param>
        /// <param name="save">Writes the journal: null when written, otherwise the reason.</param>
        /// <param name="isolated">The station posture is isolated (Standalone or isolated LAN): forbidden classes raise a critical alert.</param>
        /// <param name="consoleUser">The account of the active console session ("" = nobody logged on).</param>
        /// <param name="owner">This process runs the monitor; false = another instance does (or the monitor could not start) and this one only shows the journal.</param>
        public DeviceMonitorViewModel(Func<IReadOnlyList<PnpSnapshotEntry>> snapshot, Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, MediumInfo>> media,
            Func<string, string, AuditRefusal?> audit, DeviceJournal journal, Func<DeviceJournal, string?> save, bool isolated, Func<DateTimeOffset>? clock = null,
            string loadProblem = "", Func<string>? consoleUser = null, bool owner = true, string notRunning = "", Func<DeviceAuditReading?>? auditReader = null,
            PendingSealStore? pendingStore = null, Func<IReadOnlyCollection<string>, IReadOnlySet<string>?>? alreadySealed = null,
            Func<(DeviceJournal? Disk, string Problem)>? readAgain = null, Func<(DeviceJournal? Journal, string Problem)>? takeOwnership = null)
        {
            _takeOwnership = takeOwnership;
            _snapshot = snapshot; _media = media; _auditReader = auditReader;
            // every write to the sealed audit goes through here: a refusal because the sealing key cannot be read (not started as administrator) is noted
            _audit = (ev, detail) => { var refused = audit(ev, detail); NoteSealResult(refused); return refused; }; _journal = journal; _save = save; _isolated = isolated; _clock = clock ?? (() => DateTimeOffset.UtcNow);
            _consoleUser = consoleUser ?? (() => ""); _owner = owner;
            foreach (var e in _journal.Devices.Where(DeviceScope.IsShown)) _rows[e.Identity] = new DeviceMonitorRow(DeviceJournalMerge.ShownView(_journal, e), this);
            _pendingStore = pendingStore; _alreadySealed = alreadySealed;
            _journal.PendingSeals ??= [];
            if (owner) LoadPendingSeals(ref loadProblem);
            _inPlaceSeen = DeviceJournalStore.InPlaceSaves;
            if (loadProblem.Length > 0) Problem = loadProblem;
            _readAgain = readAgain;
            _unreadSince = _clock();
            _readings.Started(_unreadSince);
            if (_journal.UnreadReason.Length > 0) Note(ref _unreadNote, _journal.UnreadReason);
            if (!owner) { Mode = notRunning.Length > 0 ? notRunning : "Monitor nepornit în această instanță."; }
            ApplyFilter();
        }

        /// <summary>The records that wait to be sealed, taken over by the process that runs the monitor.</summary>
        private void LoadPendingSeals(ref string loadProblem)
        {
            // records a previous run could not seal are read from the protected pending file only. What the journal calls pending is never sealed (every account may
            // modify it): the sealed audit gets their number, none of their text
            int ignored = _journal.PendingSeals.Count;
            if (_pendingStore is not null)
            {
                var (entries, pendingProblem) = _pendingStore.Load(setAsideDamaged: true);
                _unsealed.AddRange(entries);
                _storedPending = PendingKey();
                if (pendingProblem.Length > 0) loadProblem = (loadProblem + " " + pendingProblem).Trim();
                if (!_pendingStore.Loaded) _pendingNote = pendingProblem;
            }
            if (ignored > 0)
            {
                _unsealed.Add(new PendingSeal { Id = Guid.NewGuid().ToString("N"), Event = PendingSealStore.JournalIgnoredEvent, Detail = PendingSealStore.JournalIgnoredDetail(ignored) });
                loadProblem = (loadProblem + $" Jurnalul monitorului conținea {ignored} înregistrări „în așteptare”: nu au fost trecute în jurnalul de audit (fișierul nu este sigilat: îl pot modifica Administratorii și SYSTEM, iar înainte de actualizare îl putea modifica orice cont).").Trim();
                _pendingDirty = true;
            }
            _journal.PendingSeals = _unsealed.Select(Mirror).ToList();
        }

        /// <summary>
        /// One more attempt to own monitor.lock. Once it works the journal is read again as at a start, the monitor starts, and the time in which nobody watched
        /// (from the first attempt, or from the last sealed sign of the copy that did) is sealed as a gap.
        /// </summary>
        internal async Task TryTakeOverAsync()
        {
            if (_owner || _stopped || _takeOwnership is null) return;
            if (!await _gate.WaitAsync(0)) return;
            string problem;
            try
            {
                var got = await Task.Run(_takeOwnership);
                if (got.Journal is not { } disk || _stopped) return;
                _lockTimer?.Dispose(); _lockTimer = null;
                problem = got.Problem;
                lock (_journal)
                {
                    _journal.Version = disk.Version; _journal.Devices = disk.Devices; _journal.Alerts = disk.Alerts; _journal.Runs = disk.Runs;
                    _journal.Radios = disk.Radios; _journal.SealingRefused = disk.SealingRefused; _journal.PendingSeals = disk.PendingSeals ?? [];
                    _journal.UnreadReason = disk.UnreadReason;
                }
                _owner = true;
                _sealedRead = null;
                _rows.Clear();
                if (disk.UnreadReason.Length > 0 && problem == disk.UnreadReason) problem = "";
                LoadPendingSeals(ref problem);
            }
            finally { _gate.Release(); }
            _unreadNote = ""; _pendingNote = "";
            Problem = problem;
            _unreadSince = _clock();
            if (_journal.UnreadReason.Length > 0) Note(ref _unreadNote, _journal.UnreadReason);
            _started = false;
            await StartAsync(_eventsAvailable);
            var from = _resumeFrom is { } seen && seen > _lockHeldSince ? seen : _lockHeldSince;
            Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, from, _lastReadUtc ?? _clock(), LockHeldGap));
        }

        /// <summary>A copy that never got the lock closes: when no sealed run shows that another one is watching, the time is sealed as a gap.</summary>
        private void SealNeverOwned()
        {
            if (SealedAudit() is not { ChainValid: true } a) return;
            var now = _clock();
            var alive = DeviceJournalMerge.HeartbeatInterval + DeviceMonitorCoverage.CrossCheckTolerance;
            var seen = a.Runs.Select(r => r.EndUtc ?? r.LastBeatUtc + alive).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            if (seen >= now) return;
            var last = a.Runs.Select(r => r.EndUtc ?? r.LastBeatUtc).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            _audit(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, last > _lockHeldSince ? last : _lockHeldSince, now, LockHeldGap));
        }

        /// <summary>Set when the application's monitor could not be created: nothing is watched, so no count of devices is shown.</summary>
        private string _failedToStart = "";
        public const string NotWatchedSummary = "Dispozitivele conectate nu sunt urmărite, deci numărul lor nu este cunoscut.";

        /// <summary>
        /// The monitor of <paramref name="create"/>; when that fails, a monitor that only says it did not start, and the gap goes to the sealed audit
        /// (<paramref name="audit"/>) as for the other failed starts.
        /// </summary>
        public static DeviceMonitorViewModel CreateOrNotStarted(Func<DeviceMonitorViewModel> create, Func<string, string, AuditRefusal?> audit)
        {
            try { return create(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor not started: " + ex);
                var cause = LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.');
                var why = "Monitor nepornit: " + cause + ". Dispozitivele conectate nu sunt urmărite; reporniți aplicația.";
                var now = DateTimeOffset.UtcNow;
                var refused = audit(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail("", now, now, "monitorul nu a putut porni: " + cause));
                var stopped = new DeviceMonitorViewModel(() => [], _ => new Dictionary<string, MediumInfo>(), audit, new DeviceJournal(), _ => null, isolated: false, owner: false, notRunning: why);
                stopped._failedToStart = why;
                stopped.Problem = why + (refused is null ? "" : " Întreruperea nu a putut fi trecută în jurnalul de audit: " + refused + ".");
                stopped.Summary = NotWatchedSummary;
                return stopped;
            }
        }

        /// <summary>The application's monitor: the station's SetupAPI list, the media reader, the sealed audit and the machine-wide journal.</summary>
        public static DeviceMonitorViewModel CreateForStation()
        {
            var path = DeviceJournalStore.DefaultPath;
            var own = DeviceJournalStore.TryOwnMonitor();
            var folder = DeviceJournalStore.EnsureSecure(path, create: own.State == MonitorOwnership.Owner);
            var problems = new List<string>();
            if (folder.Warning.Length > 0) problems.Add(folder.Warning);
            const string held = "fișierul monitor.lock este ținut deschis de o altă instanță a aplicației (care rulează atunci monitorul) sau de un alt program (antivirus, copie de siguranță)";
            string notRunning = own.State switch
            {
                MonitorOwnership.OtherInstance => "Monitor nepornit în această instanță: " + held + ". Se reîncearcă; aici se vede jurnalul existent.",
                MonitorOwnership.Failed => "Monitor nepornit: nu s-a putut stabili dacă monitorul rulează (" + own.Reason + "). Dispozitivele conectate nu sunt urmărite; se reîncearcă.",
                _ => "",
            };
            if (own.State == MonitorOwnership.Failed)
            {
                System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor not started: " + own.Reason);
                var now = DateTimeOffset.UtcNow;
                LogAnalyzer.UI.Services.AuthApp.TryRecord(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail("", now, now, "monitorul nu a putut porni: " + own.Reason));
            }
            var loadProblem = "";
            DeviceJournal journal;
            if (own.State == MonitorOwnership.Owner) journal = LoadAsOwner(path, out loadProblem);
            else journal = DeviceJournalStore.Load(path, out loadProblem);
            // an unread journal says its own sentence (taken away once it is read)
            if (loadProblem.Length > 0 && journal.UnreadReason.Length == 0) problems.Add(loadProblem);
            var auditPath = LogAnalyzer.UI.Services.AuthApp.IsReady ? LogAnalyzer.UI.Services.AuthApp.Service.AuditPath : null;
            return new DeviceMonitorViewModel(
                LogAnalyzer.Dfir.Windows.Devices.PnpEnumerator.Snapshot,
                LogAnalyzer.Dfir.Windows.Devices.MediumReader.For,
                LogAnalyzer.UI.Services.AuthApp.TryRecordTyped,
                journal,
                j => DeviceJournalStore.Save(path, j),
                LogAnalyzer.Core.Services.Edition.StationPostureContext.Current != LogAnalyzer.Core.Services.Edition.StationPosture.Internet,
                loadProblem: string.Join(" ", problems),
                consoleUser: LogAnalyzer.Dfir.Windows.Devices.ConsoleUser.Current,
                owner: own.State == MonitorOwnership.Owner, notRunning: notRunning, auditReader: LogAnalyzer.UI.Services.AuthApp.ReadDeviceAudit,
                pendingStore: PendingSealStore.ForStation(), alreadySealed: ids => SealedPendingIds(auditPath, ids),
                readAgain: () => (DeviceJournalStore.ReadAgain(path, LogAnalyzer.UI.Services.AuthApp.TryRecord, LogAnalyzer.UI.Services.AuthApp.ReadDeviceAudit, out var again), again),
                takeOwnership: own.State == MonitorOwnership.Owner ? null : () =>
                {
                    if (DeviceJournalStore.TryOwnMonitor().State != MonitorOwnership.Owner) return (null, "");
                    var secured = DeviceJournalStore.EnsureSecure(path);
                    var late = LoadAsOwner(path, out var lateProblem);
                    return (late, (secured.Warning + " " + lateProblem).Trim());
                });
        }

        /// <summary>The journal as the process that runs the monitor reads it (the old per-user journal is moved first); <paramref name="problem"/> says what went wrong.</summary>
        private static DeviceJournal LoadAsOwner(string path, out string problem)
        {
            var migration = DeviceJournalStore.MigrateLegacy(DeviceJournalStore.LegacyPath, path, LogAnalyzer.UI.Services.AuthApp.TryRecord);
            var journal = DeviceJournalStore.LoadForMonitor(path, LogAnalyzer.UI.Services.AuthApp.TryRecord, out var loaded, LogAnalyzer.UI.Services.AuthApp.ReadDeviceAudit);
            problem = journal.UnreadReason.Length > 0 && migration is null ? loaded : (migration + " " + loaded).Trim();
            return journal;
        }

        /// <summary>Which of the ids already are in the sealed audit file; null when it cannot be read (the records then wait, so none is sealed twice).</summary>
        internal static IReadOnlySet<string>? SealedPendingIds(string? auditPath, IReadOnlyCollection<string> ids)
        {
            if (auditPath is null) return null;
            try
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                if (!File.Exists(auditPath)) return found;
                using var fs = new FileStream(auditPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs);
                while (reader.ReadLine() is { } line)
                    foreach (var id in ids)
                        if (line.Contains("pending_id=" + id, StringComparison.Ordinal)) found.Add(id);
                return found;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        private static PendingSeal Mirror(PendingSeal p) => new() { Event = p.Event, Detail = p.Detail, Id = p.Id };
        private string PendingKey() => string.Join(",", _unsealed.Select(u => u.Id));

        /// <summary>Raised for every connection seen after the first reading whose pop-up is not suppressed (information or critical).</summary>
        public event Action<DeviceAlertRecord>? Alert;

        public ObservableCollection<DeviceMonitorRow> Rows { get; } = new();

        public string[] Filters { get; } = { FilterAll, FilterConnected, FilterStorage, FilterNoNumber, FilterAlert };
        public const string FilterAll = "Toate dispozitivele", FilterConnected = "Conectate acum", FilterStorage = "Medii de stocare",
                            FilterNoNumber = "Medii fără număr de înregistrare", FilterAlert = "Cu alertă";
        /// <summary>Owner decision 2026-10-22 (supersedes „connected only”): the list opens on the devices that were plugged into the station as external devices, connected or disconnected, one row per physical device.</summary>
        [ObservableProperty] private string _filter = FilterAll;
        partial void OnFilterChanged(string value) => ApplyFilter();

        [ObservableProperty] private string _summary = "Monitorul pornește singur la deschiderea aplicației.";
        [ObservableProperty] private string _mode = "";
        [ObservableProperty] private string _problem = "";
        // the sentence about an unread journal stays on the page, whatever else is said, until the journal is read
        partial void OnProblemChanged(string value)
        {
            if (_unreadNote is { Length: > 0 } note && !value.Contains(note, StringComparison.Ordinal)) Problem = (note + " " + value).Trim();
        }
        /// <summary>
        /// Persistent red banner while the sealed audit refuses the monitor's records because its sealing key cannot be read (the application was not started as
        /// administrator); empty otherwise. The manifest and the elevation are not touched: the operator restarts the application as administrator.
        /// </summary>
        [ObservableProperty] private string _sealingBanner = "";
        partial void OnSealingBannerChanged(string value) { OnPropertyChanged(nameof(SealingBlocked)); OnPropertyChanged(nameof(RecordingText)); }
        public bool SealingBlocked => SealingBanner.Length > 0;
        /// <summary>Red banner while the device list cannot be read: since when, why, and that a device connected now is not recorded; empty while it is read.</summary>
        [ObservableProperty] private string _readingBanner = "";
        partial void OnReadingBannerChanged(string value) => OnPropertyChanged(nameof(ReadingsFail));
        public bool ReadingsFail => ReadingBanner.Length > 0;
        /// <summary>The result of the last "Export CSV" (where it went is not recorded: the sealed note has the hash, not the path).</summary>
        [ObservableProperty] private string _exportNote = "";

        private void NoteSealResult(AuditRefusal? refused)
        {
            if (refused is null) { if (SealingBanner.Length > 0) SealingBanner = ""; return; }
            if (!refused.KeyUnavailable) return;
            SealingBanner = SealingHealth.Banner;
            bool changed;
            lock (_journal) changed = SealingHealth.Note(_journal, _clock());
            if (changed) _pendingDirty = true;
        }

        /// <summary>Radios the monitor cannot see through (Bluetooth off or absent, Wi-Fi disabled): never presented as „no devices”.</summary>
        [ObservableProperty] private string _radioNotice = "";
        /// <summary>„N alerte suprimate”: pop-ups held back by the rate limit (the records are all written).</summary>
        [ObservableProperty] private string _suppressedText = "";

        /// <summary>Pop-ups held back by the rate limit since the start.</summary>
        public int SuppressedAlerts => _limiter.Suppressed;

        /// <summary>The journal as it is now (a copy, for the control report and the tests).</summary>
        public DeviceJournal JournalCopy() { lock (_journal) return _journal.Copy(); }

        /// <summary>Local time, dd.MM.yyyy HH:mm:ss; empty when unknown.</summary>
        public static string When(DateTimeOffset? t) => DeviceText.LocalTime(t);

        /// <summary>
        /// The monitor starts: its start is sealed (and written in the journal), then the first reading (no alerts: what is connected was there when the monitor
        /// started), then the change source: events when <paramref name="eventsAvailable"/>, otherwise the list every 2 seconds. A safety reading every 30 seconds
        /// catches an event that was missed, and a heartbeat every 15 minutes is sealed.
        /// </summary>
        public async Task StartAsync(bool eventsAvailable)
        {
            if (_started) return;
            _started = true;
            _eventsAvailable = eventsAvailable;
            if (!_owner)
            {
                if (_takeOwnership is not null && _lockTimer is null)
                {
                    _lockHeldSince = _clock();
                    _lockTimer = new Timer(_ => Post(() => _ = TryTakeOverAsync()), null, LockRetry, LockRetry);
                }
                UpdateSummary();
                return;
            }
            var now = _clock();
            _readings.Started(now);
            // „from” of what is observed on resume goes into the sealed audit: it comes from the sealed runs, not from the journal (a plain file, not sealed)
            var audit = _auditReader is not null && SealedAudit() is { ChainValid: true } sealedRuns ? sealedRuns : null;
            _resumeFrom = _auditReader is null ? DeviceMonitorCoverage.LastWatched(_journal.Runs, []) : audit is null ? null : DeviceMonitorCoverage.LastWatched([.. audit.Runs], audit.Gaps);
            // kept and retried like every other record: a run without its start is not in the sealed audit until its first heartbeat
            try
            {
                Seal(OperationAudit.DeviceMonitorStarted, OperationAudit.DeviceMonitorRunDetail(_runId, "pornit"));
                // sealed at once: should the application be killed before the journal is read, check D05 knows why the journal has nothing of this time. The time is that of
                // the start, so the record also belongs to this run where its id is not read
                if (_journal.UnreadReason.Length > 0)
                {
                    _unreadSince = now;
                    Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, _unreadSince, _unreadSince, DeviceJournalStore.UnreadSince));
                }
            }
            // whatever goes wrong here, the readings below begin: a record that was not sealed waits in the list and is tried again with them
            catch (Exception ex) when (ex is not OutOfMemoryException) { System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor start not sealed: " + ex); }
            DeviceJournalMerge.StartRun(_journal, _runId, now);
            _lastReadUtc = now;
            // before the first reading: should it fail or never end, the next ticks read again and say so
            StartTimer();
            // the heartbeat runs on the window's thread like every reading (the journal and the rows are touched there)
            _beat = new Timer(_ => Post(Beat), null, DeviceJournalMerge.HeartbeatInterval, DeviceJournalMerge.HeartbeatInterval);
            await RefreshAsync(initial: true);
            ShowReadings();
        }

        /// <summary>The heartbeat: sealed in the audit and written in the journal (the control computes the coverage from the sealed one).</summary>
        public void Beat()
        {
            if (!_owner || !_started || _stopped) return;
            // an error nobody expected must not get out of here: on the window's thread it closes the application, and the readings with it
            try
            {
                if (_audit(OperationAudit.DeviceMonitorHeartbeat, OperationAudit.DeviceMonitorRunDetail(_runId, "puls")) is { } refused)
                    Problem = "Pulsul monitorului nu a putut fi trecut în jurnalul de audit: " + refused;
                lock (_journal) DeviceJournalMerge.Heartbeat(_journal, _clock());
                Save();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor heartbeat failed: " + ex);
                Problem = "Pulsul monitorului nu a putut fi înregistrat (se reîncearcă): " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
        }

        /// <summary>The monitor stops cleanly: the stop is sealed and the journal closes its running window.</summary>
        public void Stop(string reason = "oprire normală")
        {
            if (!_owner && _takeOwnership is not null && _started && !_stopped)
            {
                _stopped = true;
                _lockTimer?.Dispose(); _lockTimer = null;
                SealNeverOwned();
                return;
            }
            if (!_owner || !_started || _stopped) return;
            _stopped = true;
            // a loss reported but not yet rescanned (the posted reading did not run before the stop) is still sealed as a gap, up to the stop
            (DateTimeOffset From, string Reason)? loss;
            lock (_journal) { loss = _pendingLoss; _pendingLoss = null; }
            if (loss is { } l) Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, l.From, _clock(), l.Reason));
            if (_readings.Closed(_clock()) is { } unread) SealGap(unread);
            // the last chance of what the audit refused: sealed by a later run, the start of this one would be worth nothing (PendingSealStore)
            RetryUnsealed();
            // the last chance to write what was kept in memory; without it the sealed audit says that the journal never got it
            if (_journal.UnreadReason.Length > 0 && _readAgain is not null) TakeJournal(_readAgain());
            if (_journal.UnreadReason.Length > 0)
                Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, _unreadSince, _clock(), DeviceJournalStore.UnreadNeverWritten));
            _audit(OperationAudit.DeviceMonitorStopped, OperationAudit.DeviceMonitorRunDetail(_runId, reason));
            lock (_journal) DeviceJournalMerge.StopRun(_journal, _clock());
            Save();
        }

        /// <summary>Events available: a safety reading every 30 s; not available: the list is read every 2 s and compared.</summary>
        /// <param name="turnedOff">„Oprește supravegherea” was pressed: the events are not missing, and the monitor records as before.</param>
        public void SetEventsAvailable(bool available, bool turnedOff = false)
        {
            _eventsAvailable = available;
            _eventsTurnedOff = turnedOff && !available;
            if (!_started || !_owner) return;
            StartTimer();
            ShowReadings();
        }

        private void StartTimer()
        {
            var period = _eventsAvailable ? PollWithEvents : PollWithoutEvents;
            _timer?.Dispose();
            _timer = new Timer(_ => Post(() => _ = RefreshAsync(initial: false)), null, period, period);
        }

        /// <summary>What the page says about the readings: how the list is read, or, while it cannot be read, that nobody watches, since when and why (never both).</summary>
        private void ShowReadings()
        {
            ReadingBanner = _readings.Banner(t => ClockText(t, _clock()), _eventsAvailable ? "la 30 de secunde" : "la 2 secunde");
            if (_started)
                Mode = _readings.Failing ? ""
                    : _eventsAvailable ? "Monitorul este pornit: conectările și deconectările apar singure, în câteva secunde (evenimente Windows)."
                    : _eventsTurnedOff ? "Monitorul este pornit și fără supravegherea pe loc: lista dispozitivelor se citește la 2 secunde și se compară."
                    : "Monitorul este pornit: evenimentele Windows nu sunt disponibile, așa că lista dispozitivelor se citește la 2 secunde și se compară.";
            UpdateSummary();
            OnPropertyChanged(nameof(RecordingText));
        }

        /// <summary>One sentence for the top of the page: whether a device connected now is recorded. It depends on the monitor alone, never on „Oprește supravegherea”.</summary>
        public string RecordingText =>
            !_owner || _failedToStart.Length > 0 ? "O conectare făcută acum nu se înregistrează de această fereastră: monitorul nu rulează aici."
            : _stopped ? "O conectare făcută acum nu se înregistrează: monitorul este oprit."
            : !_started ? "Monitorul de dispozitive pornește acum."
            : _readings.Failing ? "O conectare făcută acum nu se înregistrează: lista dispozitivelor nu poate fi citită."
            : SealingBlocked ? "O conectare făcută acum se vede aici, dar nu intră în jurnalul sigilat: monitorul nu îl poate scrie."
            : "O conectare făcută acum se înregistrează: monitorul merge" + (_eventsAvailable ? "." : " și citește lista dispozitivelor la 2 secunde.");

        /// <summary>A moment inside a sentence of the page: in the clock of the tables, which is named, with the date only when it is not today's.</summary>
        internal static string ClockText(DateTimeOffset t, DateTimeOffset now)
        {
            var clock = LogAnalyzer.UI.Services.TableClock.Instance;
            bool today = clock.Format(t, "yyyyMMdd")[..8] == clock.Format(now, "yyyyMMdd")[..8];
            return clock.Format(t, today ? "HH:mm:ss" : "dd.MM.yyyy HH:mm:ss") + (clock.Choice == LogAnalyzer.UI.Services.ClockChoice.Utc ? " UTC" : ", ora României");
        }

        private void SealGap(SealedGap g) => Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, g.FromUtc, g.ToUtc, g.Reason));

        /// <summary>
        /// A reading that began at <paramref name="began"/> failed, whatever the reason: the page says so at once, the sealed audit gets one record at the first failure in a row, and the
        /// next tick reads again. Nothing that goes wrong here may get out: it would end the readings, or the program.
        /// </summary>
        private void ReadingFailed(Exception ex, DateTimeOffset began)
        {
            if (_stopped) return;
            try
            {
                var why = LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.');
                if (!_readings.Failing || _readings.Why != why) System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor reading failed: " + ex);
                var records = _readings.Failed(began, _clock(), why);
                ShowReadings();
                foreach (var r in records) SealGap(r);
                if (records.Count == 0) RetryUnsealed();
            }
            catch (Exception second) when (second is not OutOfMemoryException) { System.Diagnostics.Trace.TraceError("LogAnalyzer device monitor failure not recorded: " + second); }
        }

        /// <summary>
        /// The change source failed or lost events (watcher error, overflow, WMI service stop): the lost interval is sealed as a „device monitor gap” at the next
        /// reading, which is a full rescan compared with the last known state („observat la reluare”); until events are back the list is read every 2 seconds.
        /// </summary>
        public void ReportLoss(string reason)
        {
            if (!_owner || !_started || _stopped) return;
            lock (_journal) _pendingLoss ??= (_lastReadUtc ?? _clock(), reason);
            SetEventsAvailable(false);
            Post(() => _ = RefreshAsync(initial: false));
        }

        /// <summary>A Plug and Play device arrived or left (WMI event): one reading shortly after, for the whole burst of events of one device.</summary>
        public async void OnPnpEvent()
        {
            if (!_owner) return;
            _debounce?.Cancel();
            var cts = _debounce = new CancellationTokenSource();
            try { await Task.Delay(700, cts.Token); } catch (TaskCanceledException) { return; }
            await RefreshAsync(initial: false);
        }

        /// <summary>Runs on the thread that created the monitor when it has a dispatcher (timer callbacks), directly otherwise (tests).</summary>
        private void Post(Action a)
        {
            // a dispatcher whose thread is gone or shutting down never runs what is queued: the work is done directly then (it is serialised by the gate)
            var d = _dispatcher;
            if (d is null || d.HasShutdownStarted || !d.Thread.IsAlive) a(); else d.BeginInvoke(a);
        }

        /// <summary>
        /// Reads the devices, merges them into the journal, updates the rows, raises the alerts and saves the journal when something changed. A reading after a lost
        /// interval is a rescan: what appeared or disappeared meanwhile is sealed as „observat la reluare”.
        /// </summary>
        public async Task RefreshAsync(bool initial)
        {
            if (!_owner) return;
            if (!await _gate.WaitAsync(0))
            {
                // a reading is running: the next event or tick reads again. One that does not end (a driver or the WMI service that never answers) is a reading that failed
                if (_readingSince is { } since && _clock() - since > StuckReading) ReadingFailed(new TimeoutException(), since);
                return;
            }
            var began = _clock();
            _readingSince = began;
            try
            {
                // the first good reading of a run whose first readings failed: what it finds was there before anybody looked, it did not connect now
                initial |= _readings is { Failing: true, LastGoodUtc: null };
                var now = (await Task.Run(() => _snapshot())).ToList();
                var when = _clock();
                // a lost interval: reported by the change source, or a silence between two readings (the station slept, the application was frozen)
                (DateTimeOffset From, string Reason)? loss = null;
                lock (_journal)
                {
                    if (_pendingLoss is { } p) { loss = p; _pendingLoss = null; }
                    // the time in which the readings failed has its own record and its own reason (at the end of this reading)
                    else if (!initial && !_readings.Failing && _lastReadUtc is { } lr && when - lr > LostIntervalThreshold) loss = (lr, DeviceReadings.PauseReason);
                }
                // like every device record: a refused write is kept and retried, after the older ones
                if (loss is { } l) Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, l.From, when, l.Reason));
                bool resume = loss is not null || _readings.Failing;
                RetryUnsealed();
                bool readLate = false;
                if (_journal.UnreadReason.Length > 0 && _readAgain is { } again)
                {
                    var found = await Task.Run(again);
                    readLate = TakeJournal(found);
                }
                var diff = DeviceMonitorRules.Diff(_last, now);
                _last = now;
                var media = await ReadMediaAsync(now);
                var user = _consoleUser();
                if (user.Length == 0) user = "—";
                List<DeviceJournalChange> changes;
                var alerts = new List<(DeviceAlertRecord Record, bool Show)>();
                var rekeys = new List<MediumRekey>();
                var reclassified = new List<DeviceReclassification>();
                IReadOnlyList<RadioChange> radios;
                List<DeviceJournalEntry> firstSeen;
                int before;
                lock (_journal)
                {
                    before = _journal.Devices.Count;
                    var known = new HashSet<string>(_journal.Devices.Select(d => d.Identity), StringComparer.OrdinalIgnoreCase);
                    changes = DeviceJournalMerge.Apply(_journal, now, media, user, when, initial, rekeys, reclassified, ReadSealedKinds).ToList();
                    radios = DeviceJournalMerge.NoteRadios(_journal, DeviceMonitorRules.BlindRadios(now), when);
                    _lastReadUtc = when;
                    foreach (var d in _journal.Devices.Where(d => d.Present)) _seenLive.Add(d.Identity);
                    DeviceJournalMerge.Heartbeat(_journal, when);
                    // a new row (not a card row that only got its real identity: that link is sealed as a re-key)
                    firstSeen = _journal.Devices.Where(d => !known.Contains(d.Identity) && DeviceScope.IsInScope(d)
                                                            && !rekeys.Any(r => !r.Merged && r.NewIdentity.Equals(d.Identity, StringComparison.OrdinalIgnoreCase))).ToList();
                }
                // review finding B1: every device is sealed on first sight (identity, class, serial, first-seen), a re-keyed card links its two identities, and a
                // radio state change is sealed, so D05 compares the plain journal with the sealed audit both ways
                foreach (var r in rekeys.Where(r => Vouched(r.OldIdentity)))
                    Seal(OperationAudit.DeviceMediumRekeyed, OperationAudit.DeviceMediumRekeyedDetail(r.OldIdentity, r.NewIdentity, r.Device.Class.ToString(), r.Device.Name));
                foreach (var e in firstSeen)
                    Seal(OperationAudit.DeviceFirstSeen, OperationAudit.DeviceFirstSeenDetail(e.Identity, e.Class.ToString(), e.Name, e.Serial, e.FirstSeenUtc, user: e.ConnectedUser, classifier: DeviceScope.ClassifierVersion));
                // the kind of a known device changed because the classifier changed (not the device): one sealed note, informational for check D05
                foreach (var c in reclassified)
                    Seal(OperationAudit.DeviceReclassified, OperationAudit.DeviceReclassifiedDetail(c.Identity, c.OldClass.ToString(), c.NewClass.ToString(), c.OldVersion, c.NewVersion, c.Device.Name));
                foreach (var r in radios)
                    _audit(OperationAudit.DeviceRadioState, OperationAudit.DeviceRadioStateDetail(r.Kind, r.Blind, r.Text, user));
                // review round 2: every disconnection (who was logged on) and the set of devices present at each run start are sealed, so a row that claims
                // absence, or dates outside the period, for a device the sealed audit saw is a finding; the problem code and the active state are sealed when they change
                int unvouched = 0;
                foreach (var c in changes.Where(c => !c.Arrived))
                {
                    if (!Vouched(c.Device.Identity)) { unvouched++; continue; }
                    Seal(OperationAudit.DeviceDisconnected, OperationAudit.DeviceDisconnectedDetail(c.Device.Identity, c.Device.Class.ToString(), c.Device.Name, user));
                    _sealedStates.Remove(c.Device.Identity);
                }
                if (initial)
                {
                    List<DeviceJournalEntry> presentNow;
                    lock (_journal) presentNow = _journal.Devices.Where(d => d.Present && DeviceScope.IsInScope(d)).ToList();
                    foreach (var d in presentNow)
                        Seal(OperationAudit.DevicePresent, OperationAudit.DevicePresentDetail(_runId, d.Identity, d.Class.ToString(), d.Name, user));
                }
                SealStates();
                var gapFrom = loss?.From ?? (initial ? _resumeFrom : null);
                // after readings that failed: at some time since the last good one
                if (_readings.Failing && (_readings.LastGoodUtc ?? _readings.StartedUtc) is var seen && (gapFrom is null || seen < gapFrom)) gapFrom = seen;
                var unproven = new List<(string Device, string Why)>();
                foreach (var c in changes)
                {
                    if (gapFrom is { } gf && (resume || initial) && (c.Arrived || Vouched(c.Device.Identity)))
                        Seal(OperationAudit.DeviceObservedOnResume, OperationAudit.DeviceObservedOnResumeDetail(c.Device.Identity, c.Device.Class.ToString(), c.Device.Name, c.Arrived, gf, when));
                    if (!c.Arrived) continue;
                    DeviceAlertDecision decision;
                    if (c.CloneText is not null) decision = new DeviceAlertDecision(DeviceAlertSeverity.Critical, c.CloneText);
                    else
                    {
                        var (number, why) = DeviceMonitorRules.IsStorageMedium(c.Device.Class) ? ProvenNumber(c.Device) : ("", "");
                        decision = DeviceMonitorRules.Decide(c.Device.Class, c.Device.InstanceId, number, _isolated, c.Device.ConfigManagerErrorCode);
                        if (why.Length > 0)
                        {
                            decision = decision with { Reason = decision.Reason + " dovedit (" + why + ")" };
                            unproven.Add((c.Device.Name.Length > 0 ? c.Device.Name : c.Device.Identity, why));
                        }
                    }
                    var text = gapFrom is not null && (resume || initial) ? "observat la reluare: " + decision.Reason : decision.Reason;
                    alerts.Add(RaiseAlert(c.Device, decision.Severity, text, when));
                    // the same device back with another volume (reformatted, or a clone of its serial): its own sealed record, never a silent take-over
                    if (c.InfoText is { } info) alerts.Add(RaiseAlert(c.Device, DeviceAlertSeverity.Info, info, when));
                }
                if (initial && gapFrom is { } g0)
                    foreach (var e in _journal.Devices.Where(e => e.FirstSeenUtc == when && DeviceScope.IsInScope(e) && changes.All(c => c.Device != e)))
                        Seal(OperationAudit.DeviceObservedOnResume, OperationAudit.DeviceObservedOnResumeDetail(e.Identity, e.Class.ToString(), e.Name, true, g0, when));
                bool structural = initial || changes.Count > 0 || _journal.Devices.Count != before || resume || readLate;
                RefreshRows();
                if (structural || !diff.IsEmpty) ApplyFilter();
                if (structural || !diff.IsEmpty || _pendingDirty) Save();
                UpdateSummary();
                foreach (var (record, show) in alerts) if (show) Alert?.Invoke(record);
                if (unvouched > 0)
                    Problem = $"{unvouched} dispozitive marcate „conectat” în jurnalul monitorului nu au nicio înregistrare în jurnalul sigilat: deconectarea lor nu a fost trecută în jurnalul de audit.";
                if (unproven.Count > 0)
                    Note(ref _unprovenNote, $"La conectare, numărul de înregistrare din jurnalul monitorului nu a putut fi verificat pentru {string.Join(", ", unproven.Take(3).Select(u => "„" + u.Device + "”"))}" +
                        (unproven.Count > 3 ? $" și încă {unproven.Count - 3}" : "") + $": {unproven[0].Why}. Alerta s-a dat ca pentru un mediu fără număr de înregistrare dovedit.");
                RadioNotice = string.Join(" · ", _journal.Radios.Where(r => r.BlindNow).Select(r => r.Text));
                // only here, with everything done: a step that fails at every reading must not close and open the interval every 2 seconds
                if (_readings.Failing) _lastReadUtc = when = _clock();   // the time a reading was stuck belongs to the interval that ends, it is not a pause of the station
                if (_readings.Good(when) is { } ended) { SealGap(ended); ShowReadings(); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ReadingFailed(ex, began); }
            finally { _readingSince = null; _gate.Release(); }
        }

        /// <summary>
        /// A journal read late is taken into the one in memory; the time it was not readable is sealed as a gap. False = it still cannot be read.
        /// </summary>
        private bool TakeJournal((DeviceJournal? Disk, string Problem) read)
        {
            if (read.Disk is not { } disk || _journal.UnreadReason.Length == 0) return false;
            int ignored = disk.PendingSeals?.Count ?? 0;
            lock (_journal) DeviceJournalRebuild.Absorb(_journal, disk, _unreadSince);
            Note(ref _unreadNote, "");
            if (read.Problem.Length > 0) Problem = (Problem + " " + read.Problem).Trim();
            Seal(OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail(_runId, _unreadSince, _clock(),
                DeviceJournalStore.UnreadRead + " (ce s-a văzut a fost ținut în memorie și adăugat după citire)"));
            if (ignored > 0) Seal(PendingSealStore.JournalIgnoredEvent, PendingSealStore.JournalIgnoredDetail(ignored));
            _pendingDirty = true;
            return true;
        }

        /// <summary>Writes a record that D05 needs for every row; a refused write is kept and retried at the next reading (first the older ones).</summary>
        private void Seal(string ev, string detail)
        {
            _unsealed.Add(new PendingSeal { Id = Guid.NewGuid().ToString("N"), Event = ev, Detail = detail });
            RetryUnsealed();
        }

        private void RetryUnsealed()
        {
            IReadOnlySet<string>? done = null;
            var restored = _unsealed.Where(u => u.Restored).Select(u => u.Id).ToList();
            if (restored.Count > 0 && _alreadySealed is not null)
            {
                done = _alreadySealed(restored);
                if (done is null)
                {
                    Problem = $"{_unsealed.Count} înregistrări ale dispozitivelor așteaptă: jurnalul de audit nu poate fi citit pentru a vedea dacă au fost deja trecute (se reîncearcă).";
                    SyncPending();
                    return;
                }
                // sealed before a crash, the pending file not yet updated
                _unsealed.RemoveAll(u => u.Restored && done.Contains(u.Id));
            }
            while (_unsealed.Count > 0)
            {
                var p = _unsealed[0];
                if (_audit(p.Event, p.Persisted ? p.Detail + "; pending_id=" + p.Id : p.Detail) is { } refused)
                {
                    Problem = $"{_unsealed.Count} înregistrări ale dispozitivelor nu au putut fi trecute în jurnalul de audit (se reîncearcă): " + refused;
                    break;
                }
                _unsealed.RemoveAt(0);
            }
            SyncPending();
        }

        /// <summary>The records not sealed yet go to the protected pending file, so they survive a restart (check D05 says DE VERIFICAT meanwhile); the journal in memory mirrors them for the page and the report.</summary>
        private void SyncPending()
        {
            var start = _unsealed.Any(u => u is { Event: OperationAudit.DeviceMonitorStarted, Restored: false }) ? StartNotSealedYet : "";
            if (start != _startNote || start.Length > 0 && !Problem.Contains(start, StringComparison.Ordinal)) Note(ref _startNote, start);
            StorePending();
            lock (_journal)
            {
                var cur = _journal.PendingSeals;
                if (!cur.Select(p => (p.Event, p.Detail)).SequenceEqual(_unsealed.Select(u => (u.Event, u.Detail))))
                {
                    _journal.PendingSeals = _unsealed.Select(Mirror).ToList();
                    _pendingDirty = true;
                }
            }
        }

        /// <summary>
        /// Writes the pending file when it differs from the records in memory. A file that could not be read when the monitor started is read here first (at every reading,
        /// until it can be): the store puts what it holds in front of <see cref="_unsealed"/> and never writes over a file nobody has read.
        /// </summary>
        private void StorePending()
        {
            if (_pendingStore is null || _pendingStore.Loaded && PendingKey() == _storedPending) return;
            bool unread = !_pendingStore.Loaded;
            var (problem, kept) = _pendingStore.Save(_unsealed);
            foreach (var u in _unsealed.Take(kept)) u.Persisted = true;
            if (problem is null) _storedPending = PendingKey();
            Note(ref _pendingNote, problem is null ? ""
                : _unsealed.Count > 0 ? "Înregistrările în așteptare nu au putut fi păstrate pe disc (" + problem + "): dacă închideți aplicația, cele nepăstrate se pierd."
                : _pendingStore.Loaded ? "Fișierul înregistrărilor în așteptare nu a putut fi golit (" + problem + "); înregistrările din el sunt deja în jurnalul de audit."
                : _pendingStore.LoadProblem);
            // read late: what that reading had to say (a damaged file set aside, entries ignored) is said once
            if (unread && _pendingStore.Loaded && _pendingStore.LoadProblem.Length > 0) Problem = (Problem + " " + _pendingStore.LoadProblem).Trim();
        }

        /// <summary>Puts one sentence on the page in place of the one it replaces ("" = takes that one away), so a problem that repeats at every reading is said once.</summary>
        private void Note(ref string current, string note)
        {
            var text = current.Length > 0 ? Problem.Replace(current, "", StringComparison.Ordinal).Replace("  ", " ", StringComparison.Ordinal) : Problem;
            current = note;
            Problem = (text.Trim() + " " + note).Trim();
        }

        /// <summary>Whether a record about a device the journal claims may be sealed: this process saw it present, or the sealed audit (or a waiting record) knows it.</summary>
        private bool Vouched(string identity)
        {
            if (_auditReader is null || _seenLive.Contains(identity)) return true;
            var key = OperationAudit.DeviceField(identity);
            if (_unsealed.Any(u => u.Event == OperationAudit.DeviceFirstSeen && u.Detail.StartsWith("identity=" + key + ";", StringComparison.OrdinalIgnoreCase))) return true;
            return SealedAudit() is { ChainValid: true } a
                && a.Devices.Any(d => d.Identity.Equals(key, StringComparison.OrdinalIgnoreCase) || a.Follow(d.Identity).Equals(key, StringComparison.OrdinalIgnoreCase));
        }

        private (string Number, string Why) ProvenNumber(DeviceJournalEntry e)
        {
            var number = DeviceMonitorRules.EffectiveNumber(e);
            return number.Trim().Length == 0 || _auditReader is null ? (number, "") : ProvenNumber(number, e.Identity, SealedAudit());
        }

        /// <summary>
        /// The registration number an alert may rely on: the journal's only when the sealed audit holds the same one (a number written into the file does not silence the
        /// alert). An audit that cannot be read or does not verify proves nothing: the number is "" and <c>Why</c> says so ("" = the audit was read).
        /// </summary>
        internal static (string Number, string Why) ProvenNumber(string journalNumber, string identity, DeviceAuditReading? audit) =>
            audit is null ? ("", "jurnalul de audit sigilat nu a putut fi citit")
            : !audit.ChainValid ? ("", "jurnalul de audit sigilat nu trece verificarea")
            : (audit.LastRegistration.TryGetValue(OperationAudit.DeviceField(identity), out var sealedNumber)
               && sealedNumber.Equals(OperationAudit.DeviceField(journalNumber), StringComparison.Ordinal) ? journalNumber : "", "");

        /// <summary>Seals the problem code and the active state of every present in-scope device that is new, reconnected or changed since it was last sealed.</summary>
        private void SealStates()
        {
            List<DeviceJournalEntry> present;
            lock (_journal) present = _journal.Devices.Where(d => d.Present && DeviceScope.IsInScope(d)).ToList();
            foreach (var d in present)
            {
                var state = (d.ConfigManagerErrorCode, Active: !DeviceMonitorRules.IsDisabledRadio(d.Class, d.ConfigManagerErrorCode));
                if (_sealedStates.TryGetValue(d.Identity, out var last) && last == state) continue;
                _sealedStates[d.Identity] = state;
                Seal(OperationAudit.DeviceStateChanged, OperationAudit.DeviceStateChangedDetail(d.Identity, d.Class.ToString(), state.ConfigManagerErrorCode, state.Active));
            }
        }

        /// <summary>
        /// Records one alert: the journal and the sealed audit always get it (critical ones included), whether or not the pop-up is shown; the rate limiter only
        /// decides the pop-up (per device and kind every 10 minutes, 20 per minute overall) and counts what it holds back. Returns the record and whether its
        /// pop-up is shown (<see cref="Alert"/> is raised by the caller only then).
        /// </summary>
        private (DeviceAlertRecord Record, bool Show) RaiseAlert(DeviceJournalEntry device, DeviceAlertSeverity severity, string text, DateTimeOffset when)
        {
            var record = new DeviceAlertRecord(when, device.Identity, device.Name, device.Class, severity, text);
            var gate = _limiter.Check(device.Identity, severity + "|" + text, when);
            lock (_journal) DeviceJournalMerge.AddAlert(_journal, record);
            var detail = OperationAudit.DeviceAlertCriticalDetail(device.Identity, device.Class.ToString(), device.Name, text) + (device.ConnectedUser.Length > 0 ? "; user=" + OperationAudit.DeviceField(device.ConnectedUser) : "") + "; popup=" + (gate == AlertGate.Show ? "afișat" : "suprimat");
            // a refused write (any alert, critical or not) is kept and retried like a first-seen record, and saved in the journal as pending
            Seal(severity == DeviceAlertSeverity.Critical ? OperationAudit.DeviceAlertCritical : OperationAudit.DeviceAlertInfo, detail);
            SuppressedText = _limiter.Suppressed > 0 ? $"{_limiter.Suppressed} alerte suprimate" : "";
            OnPropertyChanged(nameof(SuppressedAlerts));
            return (record, gate == AlertGate.Show);
        }

        /// <summary>Reads the medium of each drive when the set of volumes changed (or a drive is not known yet); a failed read leaves the insertion as a row of its own.</summary>
        private async Task<IReadOnlyDictionary<string, MediumInfo>> ReadMediaAsync(List<PnpSnapshotEntry> now)
        {
            var signature = string.Join("|", now.Where(e => e.SetupClass.Equals("Volume", StringComparison.OrdinalIgnoreCase) || e.SetupClass.Equals("DiskDrive", StringComparison.OrdinalIgnoreCase)
                                                            || e.InstanceId.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase)).Select(e => e.InstanceId.ToUpperInvariant()).OrderBy(x => x, StringComparer.Ordinal));
            var drives = DeviceScope.Classify(now, _mediaCache).Where(d => d.IsMedium && d.Kind != DeviceClass.Optical).Select(d => d.Drive!.InstanceId).ToList();
            if (signature != _mediaSignature || drives.Any(id => !_mediaCache.ContainsKey(id)))
            {
                _mediaSignature = signature;
                if (drives.Count > 0)
                {
                    IReadOnlyDictionary<string, MediumInfo> fresh;
                    try { fresh = await Task.Run(() => _media(drives)); Note(ref _mediaNote, ""); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // the device list was read: the device is recorded without what its medium says, and the medium is asked again at the next reading
                        fresh = new Dictionary<string, MediumInfo>();
                        Note(ref _mediaNote, "Capacitatea, litera și eticheta mediilor conectate nu au putut fi citite (se reîncearcă); conectările se înregistrează fără ele. Cauza: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex));
                    }
                    _mediaCache.Clear();
                    foreach (var kv in fresh) _mediaCache[kv.Key] = kv.Value;
                }
                else { _mediaCache.Clear(); Note(ref _mediaNote, ""); }
            }
            return new Dictionary<string, MediumInfo>(_mediaCache, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Sets the registration number of a device: the sealed audit gets the old and the new value FIRST; when it cannot be written the change is refused (the
        /// row keeps the old value) and the reason is shown. Then the journal is saved. Returns whether the number was changed.
        /// </summary>
        /// <remarks>After the licence has expired the monitor watches and records as before (it protects the station), but a number is a change like any other.</remarks>
        public bool SetRegistrationNumber(DeviceMonitorRow row, string oldValue, string newValue)
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.RequireWritable(out var licenseRefusal)) { Problem = "Numărul de înregistrare nu s-a schimbat. " + licenseRefusal; return false; }
            if (!_owner)
            {
                Problem = "Numărul de înregistrare nu s-a schimbat: monitorul nu rulează în această instanță. Dacă rulează în altă instanță a aplicației, scrieți numărul acolo.";
                return false;
            }
            if (_journal.UnreadReason.Length > 0)
            {
                Problem = (_unreadNote + " Numărul de înregistrare nu s-a schimbat: scrieți-l după ce jurnalul a fost citit.").Trim();
                return false;
            }
            DeviceJournalEntry? e;
            lock (_journal) e = _journal.Find(row.Identity);
            if (e is null) return false;
            // the old value goes into the sealed audit: it is the sealed one, never what the journal file says
            var previous = oldValue;
            if (_auditReader is not null)
                previous = SealedAudit() is { ChainValid: true } a
                    ? a.LastRegistration.TryGetValue(OperationAudit.DeviceField(row.Identity), out var was) ? was : ""
                    : "(neverificat)";
            var detail = OperationAudit.DeviceRegistrationChangedDetail(row.Identity, e.Class.ToString(), e.Name, previous, newValue);
            if (_audit(OperationAudit.DeviceRegistrationChanged, detail) is { } refused)
            {
                Problem = "Numărul de înregistrare nu s-a schimbat: jurnalul de audit nu poate fi scris — " + refused;
                return false;
            }
            lock (_journal) DeviceJournalMerge.SetRegistrationNumber(_journal, row.Identity, newValue);
            lock (_sealedGate) { _sealedByMe[OperationAudit.DeviceField(row.Identity)] = OperationAudit.DeviceField(newValue); _sealedRead = null; }
            Problem = "";
            Save();
            UpdateSummary();
            return true;
        }

        private readonly object _sealedGate = new();
        private readonly Dictionary<string, string> _sealedByMe = new(StringComparer.OrdinalIgnoreCase);
        private (DeviceAuditReading? Audit, DateTimeOffset At)? _sealedRead;
        private static readonly TimeSpan SealedReadEvery = TimeSpan.FromSeconds(30);

        /// <summary>The sealed audit as the page relies on it: the reader's reading (verified chain, kept 30 s and dropped after a change of a number); without a reader, only what this instance sealed itself.</summary>
        private DeviceAuditReading? SealedAudit()
        {
            lock (_sealedGate)
            {
                if (_auditReader is null) return new DeviceAuditReading(true, new Dictionary<string, string>(_sealedByMe, StringComparer.OrdinalIgnoreCase), [], 0);
                var now = _clock();
                if (_sealedRead is { } c && now - c.At < SealedReadEvery && now >= c.At) return c.Audit;
                DeviceAuditReading? a = null;
                try { a = _auditReader(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { a = null; }   // whatever went wrong, it was not read: every caller then trusts nothing
                _sealedRead = (a, now);
                return a;
            }
        }

        /// <summary>
        /// The kind and classifier version of every device as the SEALED audit holds them, read fresh (the reclassification must be sealed at the very reading that
        /// sees the change); null when there is no reader or the chain does not verify: then nothing is a reclassification and check D05 keeps its finding.
        /// </summary>
        private IReadOnlyDictionary<string, SealedKind>? ReadSealedKinds()
        {
            try { return _auditReader?.Invoke() is { ChainValid: true } a ? DeviceMonitorAuditCheck.SealedKinds(a) : null; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }

        /// <summary>„Registru” of a row: the number in the journal against the number the sealed audit holds (and a change still waiting to be sealed).</summary>
        internal RegistryState RegistryStateOf(string identity, string journalNumber)
        {
            List<PendingSeal> pending;
            lock (_journal) pending = (_journal.PendingSeals ?? []).ToList();
            return DeviceMonitorReport.RegistryStateOf(identity, journalNumber, SealedAudit(), pending);
        }

        /// <summary>
        /// „Istoric”: the events of one device from the SEALED audit (read now, verified chain), with the records still waiting to be sealed marked as such.
        /// <c>Notice</c> says when the sealed audit could not be read or does not verify.
        /// </summary>
        public (IReadOnlyList<DeviceHistoryEvent> Events, string Notice) HistoryFor(DeviceMonitorRow row)
        {
            DeviceAuditReading? audit = null;
            try { audit = _auditReader?.Invoke(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { audit = null; }
            List<PendingSeal> pending;
            IReadOnlyList<string> identities;
            lock (_journal)
            {
                pending = _journal.PendingSeals.Select(p => new PendingSeal { Event = p.Event, Detail = p.Detail }).ToList();
                identities = DeviceJournalMerge.FoldedIdentities(_journal, row.Identity);   // the history of every row folded into this one
            }
            return (DeviceHistory.Build(identities.ToList(), audit, pending), DeviceHistory.Notice(audit));
        }

        /// <summary>The CSV of the rows in view: the bytes of the file (UTF-8 with a byte-order mark), the number of rows and the SHA-256 of the bytes.</summary>
        public sealed record CsvExport(byte[] Bytes, int Rows, string Sha256);

        /// <summary>Why „Export CSV” writes nothing ("" = there are rows). A file with a header alone would look like a proof that nothing was connected.</summary>
        public string NothingToExport(int rows) =>
            rows > 0 ? ""
            : _failedToStart.Length > 0 ? "Nu s-a scris niciun fișier: monitorul nu a pornit, deci nu există o listă de exportat."
            : "Nu s-a scris niciun fișier: lista afișată este goală." + (Filter != FilterAll && _rows.Count > 0 ? $" Alegeți „{FilterAll}” ca să exportați tot ce a văzut monitorul." : "");

        /// <summary>The period of the list: from the first thing the journal knows (a run or a device) to now; to the last good reading when nobody reads the list now.</summary>
        public (DateTimeOffset FromUtc, DateTimeOffset ToUtc) ListPeriod()
        {
            var to = _owner && _started && !_stopped && !_readings.Failing ? _clock() : _readings.LastGoodUtc ?? _readings.StartedUtc;
            lock (_journal)
                return (_journal.Runs.Select(r => r.StartUtc).Concat(_journal.Devices.Select(d => d.FirstSeenUtc)).Where(t => t > DateTimeOffset.MinValue && t < to).DefaultIfEmpty(to).Min(), to);
        }

        /// <summary>The line under the rows of the file: the period, the list and what is known to be missing from it.</summary>
        public string CsvNote(int rows)
        {
            var (from, to) = ListPeriod();
            return DeviceCsv.Note(from, to, rows, Filter, string.Join(" ", new[] { _unreadNote, _readings.Failing ? "La ora exportului lista dispozitivelor nu putea fi citită: " + _readings.Why.TrimEnd('.') + "." : "" }.Where(t => t.Length > 0)));
        }

        /// <summary>„Export CSV”, step 1: the file as it would be written, for the rows in view in the order the operator sorted them.</summary>
        public static CsvExport PrepareCsv(IEnumerable<DeviceMonitorRow> rows, string note = "")
        {
            var list = rows.ToList();
            var bytes = DeviceCsv.ToBytes(list.Select(r => r.CsvCells()), note);
            return new CsvExport(bytes, list.Count, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        }

        /// <summary>
        /// „Export CSV”, step 2: seals "device.export_csv" (operator, number of rows, SHA-256 of the file, never its path) BEFORE the file is written; returns null
        /// when sealed, otherwise the reason (the caller then writes nothing). The caller wraps both in the application's audit-first export (<c>ExportAudit.Run</c>).
        /// </summary>
        public AuditRefusal? SealCsvExport(CsvExport export) =>
            _failedToStart.Length > 0 ? new AuditRefusal("monitorul nu a pornit, deci nu există o listă de exportat") :
            export.Rows == 0 ? new AuditRefusal("lista este goală, deci nu există nimic de exportat") :
            _audit(OperationAudit.DeviceExportCsv, OperationAudit.DeviceExportCsvDetail(OperatorIdentity.Who, export.Rows, export.Sha256));

        private void Save()
        {
            string? error;
            // a journal that was never read is not written over: the page already says so
            if (_journal.UnreadReason.Length > 0) return;
            lock (_journal) error = _save(_journal);
            if (error is not null) Problem = "Jurnalul monitorului nu a putut fi salvat: " + error;
            _pendingDirty = false;
            // accepted residual: an account that cannot create the temporary file rewrites the journal in place; noted once per run in the sealed audit
            if (!_inPlaceNoted && DeviceJournalStore.InPlaceSaves != _inPlaceSeen)
            {
                _inPlaceNoted = true;
                _inPlaceSeen = DeviceJournalStore.InPlaceSaves;
                Seal(OperationAudit.DeviceJournalInPlaceSave, "journal=device_monitor.json; save=in-place (the account cannot create the temporary file in the folder)");
            }
        }

        private (string Text, bool Critical) RowAlert(DeviceJournalEntry e)
        {
            var parts = new List<string>();
            bool critical = false;
            if (e.DuplicateSerial) { parts.Add(DeviceMonitorRules.DuplicateSerialMark); critical = true; }
            if (e.Present || e.LastConnectedUtc is not null)
            {
                var d = DeviceMonitorRules.Decide(DeviceMonitorRules.DisplayClass(e), e.InstanceId, DeviceMonitorRules.EffectiveNumber(e), _isolated, e.ConfigManagerErrorCode);
                if (d.Severity == DeviceAlertSeverity.Critical) { parts.Add(d.Reason); critical = true; }
            }
            return (string.Join("; ", parts), critical);
        }

        internal void Refresh(DeviceMonitorRow row)
        {
            DeviceJournalEntry? e;
            lock (_journal) e = _journal.Find(row.Identity);
            if (e is null) return;
            var (text, critical) = RowAlert(e);
            lock (_journal) e = DeviceJournalMerge.ShownView(_journal, e);
            row.Update(e, text, critical);
        }

        private void RefreshRows()
        {
            lock (_journal)
            {
                // one physical device is one row: rows folded into another one (interfaces, the bridge of a disk, an old clone mark) are not listed while absent
                foreach (var e in _journal.Devices.Where(DeviceScope.IsShown))
                {
                    var (text, critical) = RowAlert(e);
                    var v = DeviceJournalMerge.ShownView(_journal, e);
                    if (_rows.TryGetValue(e.Identity, out var row)) row.Update(v, text, critical);
                    else { _rows[e.Identity] = row = new DeviceMonitorRow(v, this); row.Update(v, text, critical); }
                }
                // a card row re-keyed once its medium became readable: the row of the old identity goes (the journal no longer has it)
                var ids = new HashSet<string>(_journal.Devices.Where(DeviceScope.IsShown).Select(e => e.Identity), StringComparer.OrdinalIgnoreCase);
                foreach (var stale in _rows.Keys.Where(k => !ids.Contains(k)).ToList()) _rows.Remove(stale);
            }
        }

        private void UpdateSummary()
        {
            if (_failedToStart.Length > 0) { Summary = NotWatchedSummary; return; }
            var all = _rows.Values.ToList();
            int connected = all.Count(r => r.Present), noNumber = all.Count(r => r.HasNoNumber);
            Summary = (_readings.Failing ? "Ce este conectat acum nu se știe" : $"Conectate acum (stocare și externe): {connected}") + $" · văzute de monitor (inclusiv deconectate): {all.Count}" +
                      (noNumber > 0 ? $" · {noNumber} {(noNumber == 1 ? "mediu de stocare" : "medii de stocare")} {DeviceMonitorReport.NoRegistration}" : "") + ".";
        }

        private bool Matches(DeviceMonitorRow r) => Filter switch
        {
            FilterConnected => r.Present,
            FilterStorage => r.IsStorageMedium,
            FilterNoNumber => r.HasNoNumber,
            FilterAlert => r.AlertText.Length > 0,
            _ => true,
        };

        /// <summary>The rows in view: connected first, the most recently connected on top.</summary>
        private void ApplyFilter()
        {
            List<DeviceMonitorRow> rows;
            lock (_journal)
                rows = _rows.Values.Where(Matches).OrderByDescending(r => r.Present)
                    .ThenByDescending(r => _journal.Find(r.Identity)?.LastConnectedUtc ?? DateTimeOffset.MinValue).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Rows.Clear();
            foreach (var r in rows) Rows.Add(r);
        }

        public void Dispose()
        {
            Stop();
            _lockTimer?.Dispose();
            _lockTimer = null;
            _timer?.Dispose();
            _timer = null;
            _beat?.Dispose();
            _beat = null;
            _debounce?.Cancel();
        }
    }
}
