using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Registers;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// „Registrul de transferuri” (owner 2026-10-11): one form, almost everything filled in. The medium connected now is chosen, with its type, serial and
    /// media-register number; the files' SHA-256 are computed; the number is automatic; source = this station; person = the signed-in operator; the
    /// classification defaults to the medium's. The operator types only the destination and the witness. Append-only; the register prints as PDF.
    /// </summary>
    public partial class TransferViewModel : ObservableObject
    {
        private readonly MediaCenterViewModel _media;
        /// <summary>The header of the unit, read every time: one saved on „Profil de proceduri” appears on the next report.</summary>
        private static LogAnalyzer.Dfir.Reporting.ReportHeaderProfile Header() => LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(null, out _);
        private TransferRegister _register = new();

        public TransferViewModel(MediaCenterViewModel media, string? registerPath = null)
        {
            _media = media;
            _path = registerPath ?? TransferStore.DefaultPath;
            _media.ConnectedNow.CollectionChanged += (_, _) => RefreshMedia();
            _media.DevicesRefreshed += RefreshUnregistered;
            System.ComponentModel.PropertyChangedEventManager.AddHandler(LogAnalyzer.UI.Services.LanguageLevelState.Instance, OnLevelChanged, nameof(LogAnalyzer.UI.Services.LanguageLevelState.IsSimple));
            Reload();
            RefreshMedia();
        }

        public ObservableCollection<TransferRow> Transfers { get; } = new();
        public ObservableCollection<DeviceAssessment> Media { get; } = new();
        public ObservableCollection<HashedFile> Files { get; } = new();
        public ObservableCollection<string> Problems { get; } = new();
        public IReadOnlyList<string> Levels { get; } = new[] { "nemarcat" }.Concat(SecrecyLevels.All.Select(l => l.Name)).ToList();
        public IReadOnlyList<string> Directions { get; } = ["ieșire", "intrare"];
        public ObservableCollection<string> KnownDestinations { get; } = new();
        public ObservableCollection<string> KnownWitnesses { get; } = new();

        /// <summary>USB/card connections in the last <see cref="ReconcileDays"/> days with no transfer on that medium (same day or +-1 day).</summary>
        public ObservableCollection<UnregisteredConnection> UnregisteredConnections { get; } = new();
        public const int ReconcileDays = 30;
        public const string UsbMediumLabel = "Mediu de stocare USB";

        /// <summary>One line for a non-IT controller: which stick, when, and what is missing.</summary>
        public sealed record UnregisteredConnection(UsbSessionCheck Check)
        {
            public string Text => $"{Check.Device.DisplayName} · S/N {Check.Device.Serial} · conectat {LogAnalyzer.Dfir.Language.StationClock.Shown(Check.Connected, "dd.MM.yyyy HH:mm")} · {Check.Message}";
        }

        [ObservableProperty] private string _unregisteredSummary = "";
        /// <summary>The sentence above an empty register table ("" when it has rows).</summary>
        [ObservableProperty] private string _transfersEmptyText = "";
        /// <summary>Date of the transfer being recorded; empty = now. Pre-filled from an unregistered connection.</summary>
        [ObservableProperty] private DateTime? _transferDate;
        /// <summary>Hour of the transfer (HH:mm); empty = now, and needed when the date is in the past.</summary>
        [ObservableProperty] private string _transferTime = "";
        /// <summary>Why the last press of „Înregistrează transferul” recorded nothing (shown beside the button).</summary>
        [ObservableProperty] private string _registerRefusal = "";

        /// <summary>The transfer just recorded, said beside the button too: <see cref="Status"/> is at the top of the form, out of sight (T15-3).</summary>
        [ObservableProperty] private string _registerDone = "";

        private void Refuse(string why) { RegisterDone = ""; Status = RegisterRefusal = why; }

        /// <summary>One clock and one calendar for the transfers: Romania's (F3), never the clock of the computer.</summary>
        internal static DateTime RomaniaTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, LogAnalyzer.Dfir.Language.StationClock.Romania).DateTime;

        /// <summary>The date and hour written in the register. A future one is refused; a past day without its hour too (an invented hour would be false).</summary>
        internal static string? When(DateTime? date, string time, DateTime now, out string written, DateTimeOffset? instant = null)
        {
            var zone = LogAnalyzer.Dfir.Language.StationClock.Romania;
            written = "";
            var day = (date ?? now).Date;
            if (day > now.Date) return "data transferului este în viitor";
            var at = now.TimeOfDay;
            if (time.Trim().Length > 0)
            {
                if (!TimeSpan.TryParseExact(time.Trim(), [@"h\:mm", @"hh\:mm"], System.Globalization.CultureInfo.InvariantCulture, out at))
                    return "ora transferului nu este în forma OO:MM (de exemplu 14:30)";
                var typed = day + at;
                if (zone.IsInvalidTime(typed)) return "ora scrisă nu există în ziua aceea (ceasul a fost dat înainte cu o oră)";
                // the hour made twice in the autumn: the earlier of the two moments is the one that must already have passed
                var future = instant is { } i
                    ? typed - (zone.IsAmbiguousTime(typed) ? zone.GetAmbiguousTimeOffsets(typed).Max() : zone.GetUtcOffset(typed)) > i.UtcDateTime
                    : typed > now;
                if (future) return "ora transferului este în viitor";
            }
            else if (day < now.Date) return "lipsește ora transferului: pentru o dată trecută scrieți ora (câmpul „Ora”)";
            written = (day + at).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            return null;
        }

        // ---- marking of the printed register -------------------------------------------------------------------------------------------

        /// <summary>The marking printed on every page: proposed by the application, changed or emptied by the person.</summary>
        [ObservableProperty] private string _marking = "";
        [ObservableProperty] private string _markingNote = "";
        private string _proposedMarking = "";

        private void ProposeMarking()
        {
            var next = LogAnalyzer.UI.Services.ReportMarking.Proposed;
            if (Marking == _proposedMarking) Marking = next;
            _proposedMarking = next;
            NoteMarking();
        }

        partial void OnMarkingChanged(string value) => NoteMarking();
        partial void OnReportFromChanged(DateTime? value) => NoteMarking();
        partial void OnReportToChanged(DateTime? value) => NoteMarking();

        private void NoteMarking() => MarkingNote = MarkingProblem(Marking, _register.Rows.Where(r =>
            !TransferRegister.TryDateTime(r.DateTime, out var d) || ((ReportFrom is null || d >= ReportFrom) && (ReportTo is null || d < ReportTo.Value.Date.AddDays(1)))));

        /// <summary>What must be said before the file is written: no marking, or a printed row with a higher level than the marking.</summary>
        internal static string MarkingProblem(string marking, IEnumerable<TransferRow> printed)
        {
            var top = printed.Where(r => r.Level is not null).OrderByDescending(r => r.Level!.Rank).FirstOrDefault();
            var row = top is null ? "" : $" Transferul {top.RegistrationNumber} are nivelul {top.Level!.Name}.";
            if (marking.Trim().Length == 0) return "Marcajul este gol: pe fiecare pagină va scrie „Fără marcaj introdus”." + row;
            if (top is null) return "";
            if (!SecrecyLevels.TryParse(marking, out var level)) return $"Marcajul „{marking.Trim()}” nu este un nivel cunoscut, deci nu se poate compara cu nivelurile din rânduri." + row;
            return top.Level!.Rank > level.Rank ? $"Marcajul „{marking.Trim()}” este sub nivelul unui rând din registru." + row : "";
        }

        public sealed record HashedFile(string Name, string Sha256, long Bytes)
        {
            public string SizeText => DeviceText.Bytes(Bytes);
        }

        [ObservableProperty] private string _direction = "ieșire";
        [ObservableProperty] private DeviceAssessment? _selectedMedium;
        [ObservableProperty] private string _mediumType = "";
        [ObservableProperty] private string _mediumSerial = "";
        [ObservableProperty] private string _mediumRegistration = "";
        [ObservableProperty] private string _classification = "nemarcat";
        [ObservableProperty] private string _source = "";
        [ObservableProperty] private string _sourceStation = Environment.MachineName;
        [ObservableProperty] private string _destination = "";
        [ObservableProperty] private string _destinationStation = "";
        [ObservableProperty] private string _person = DefaultPerson();
        [ObservableProperty] private string _personFunction = "";
        [ObservableProperty] private string _witness = "";
        [ObservableProperty] private string _approver = "";
        [ObservableProperty] private string _notes = "";
        /// <summary>How many copies / exits the transfer covers ("" = 1): at a control each covered exit uses one.</summary>
        [ObservableProperty] private string _copies = "";
        [ObservableProperty] private string _status = "Alegeți fișierele; restul este completat. Scrieți destinația și martorul, apoi „Înregistrează transferul”.";
        [ObservableProperty] private string _nextNumber = "";
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private DateTime? _reportFrom;
        [ObservableProperty] private DateTime? _reportTo;

        /// <summary>The person's name, not the account's, when the users register or the application's accounts know it (T6-30).</summary>
        internal static string DefaultPerson(LogAnalyzer.Dfir.Registers.UsersRegister? users = null)
        {
            var account = LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified;
            users ??= RegisterStore.Load<UsersRegister>(RegisterStore.DefaultPath<UsersRegister>()).Register;
            if (users?.PersonOf(account) is { } named) return named;
            var session = LogAnalyzer.Dfir.Auth.OperatorIdentity.Current;
            return session is { Locked: false, Ended: false } && session.Person.Trim().Length > 0 ? session.Person.Trim() : account;
        }

        /// <summary>Four eyes: the signed-in account written as witness is the person who makes the transfer under another name.</summary>
        private static bool IsOwnAccount(string witness, string person) =>
            witness.Trim().Equals(LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified, StringComparison.OrdinalIgnoreCase) && person.Trim() == DefaultPerson();

        private string Prefix => LogAnalyzer.Dfir.Registers.StationName.Parse(Environment.MachineName).UnitCode is { Length: > 0 } u ? u : "TR";

        /// <summary>Classified files that leave: the form asks for the approval of the head of the structure, at both levels, exactly when the register will ask for it.</summary>
        public bool ApprovalNeeded => TransferRegister.NeedsApproval(Classification, Direction);
        partial void OnClassificationChanged(string value) { OnPropertyChanged(nameof(ApprovalNeeded)); OnPropertyChanged(nameof(AlsoWritten)); }

        partial void OnDirectionChanged(string value)
        {
            OnPropertyChanged(nameof(ApprovalNeeded));
            OnPropertyChanged(nameof(AlsoWritten));
            // for an outgoing transfer the source is this station; for an incoming one the destination is
            if (value == "intrare") { DestinationStation = Environment.MachineName; if (SourceStation == Environment.MachineName) SourceStation = ""; }
            else { SourceStation = Environment.MachineName; if (DestinationStation == Environment.MachineName) DestinationStation = ""; }
        }

        partial void OnSelectedMediumChanged(DeviceAssessment? value)
        {
            if (value is null) return;
            var d = value.Device;
            MediumType = d.Kind switch { DeviceKind.UsbStorage => UsbMediumLabel, DeviceKind.MemoryCard => "Card de memorie", DeviceKind.Optical => "CD/DVD", DeviceKind.PortableDevice => "Dispozitiv portabil", _ => d.KindText };
            MediumSerial = d.Serial;
            MediumRegistration = value.RegistrationNumber;
            var row = _media.Register.Snapshot().Rows.FirstOrDefault(r => r.RegistrationNumber == value.RegistrationNumber);
            if (row?.Level is { } l) Classification = l.Name;
            _mediumStatus = MediumStatus(value, LogAnalyzer.UI.Services.LanguageLevelState.Instance.IsSimple, RegisterInUse);
            Status = _mediumStatus;
            OnPropertyChanged(nameof(StatusIsWarning));
        }

        /// <summary>True while <see cref="Status"/> is the warning about the chosen medium (the page colours it).</summary>
        public bool StatusIsWarning => RegisterInUse && SelectedMedium is { Match: not RegisterMatch.Registered } && Status == _mediumStatus;

        /// <summary>Whether the signed media register is used (<see cref="LogAnalyzer.Dfir.Registers.MediaRegisterFeature"/>).</summary>
        public bool RegisterInUse { get; init; } = LogAnalyzer.Dfir.Registers.MediaRegisterFeature.Enabled;

        /// <summary>Empty when the medium has no number: no label of an empty field (and no register that is switched off).</summary>
        public string MediumRegistrationText => MediumRegistration.Length > 0 ? " · nr. de evidență " + MediumRegistration : "";
        partial void OnMediumRegistrationChanged(string value) => OnPropertyChanged(nameof(MediumRegistrationText));
        partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(StatusIsWarning));
        private string _mediumStatus = "";
        private void OnLevelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // the medium's status text follows the level; any other status message is left alone
            if (SelectedMedium is null || Status != _mediumStatus) return;
            _mediumStatus = MediumStatus(SelectedMedium, LogAnalyzer.UI.Services.LanguageLevelState.Instance.IsSimple, RegisterInUse);
            Status = _mediumStatus;
        }

        /// <summary>The line under the form about the chosen medium. Simplu: sentence case ("Atenție: mediul nu este în registru. …"); Expert: as before.</summary>
        internal static string MediumStatus(DeviceAssessment value, bool simple, bool? registerInUse = null)
        {
            if (!(registerInUse ?? LogAnalyzer.Dfir.Registers.MediaRegisterFeature.Enabled))
                return value.Device.Serial.Length > 0
                    ? $"Mediu ales, seria {value.Device.Serial}. Comparați seria cu evidența suporturilor ținută de unitate."
                    : "Mediul ales nu are serie: identificați-l după eticheta din evidența unității.";
            if (value.Match == RegisterMatch.Registered) return $"Mediu din registru: {value.RegistrationNumber}.";
            if (!simple) return $"ATENȚIE: {value.MatchText}. {value.WhatToDo}";
            var what = value.Match switch
            {
                RegisterMatch.NotRegistered => "mediul nu este în registru",
                RegisterMatch.Withdrawn => "mediul este retras / distrus în registru",
                RegisterMatch.Expired => "mediul este în registru, dar valabilitatea a expirat",
                _ => "mediul nu se ține în registru",
            };
            return $"Atenție: {what}. {value.WhatToDo}";
        }

        private void RefreshMedia()
        {
            var keep = SelectedMedium?.Device.InstanceId;
            Media.Clear();
            foreach (var a in _media.ConnectedNow.Where(a => a.Device.Kind is DeviceKind.UsbStorage or DeviceKind.MemoryCard or DeviceKind.Optical or DeviceKind.PortableDevice or DeviceKind.ExternalDisk))
                Media.Add(a);
            SelectedMedium = Media.FirstOrDefault(m => m.Device.InstanceId == keep) ?? Media.FirstOrDefault();
            if (Media.Count == 0) Status = "Niciun mediu de stocare conectat acum (stick USB, card, disc extern sau CD). Conectați mediul sau completați seria de mână.";
        }

        /// <summary>Set while the register file is there but cannot be read: the sentence the page shows instead of anything computed from it.</summary>
        private string _unreadable = "";

        /// <summary>The register's file; settable so tests do not touch the real one.</summary>
        private readonly string _path;

        /// <summary>Set when the register file does not match the audit of the registers ("" = it does).</summary>
        [ObservableProperty] private string _integrityWarning = "";
        private TransferIntegrity _integrity = new(true, "", "");

        private void Reload()
        {
            _integrity = TransferIntegrity.Check(_path);
            IntegrityWarning = _integrity.Confirmed ? "" : _integrity.Text;
            var read = RegisterStore.Load<TransferRegister>(_path);
            var issues = read.Issues;
            _register = read.Register ?? new TransferRegister();
            _unreadable = read.Register is null && issues.Count > 0
                ? $"Registrul de transferuri din {_path} există, dar nu poate fi citit; nimic nu s-a înlocuit."
                : "";
            Problems.Clear();
            foreach (var i in issues) Problems.Add(i.ToString());
            Transfers.Clear();
            foreach (var t in _register.Rows.OrderByDescending(r => r.DateTime, StringComparer.Ordinal)) { t.State = _register.StateOf(t); Transfers.Add(t); }
            KnownDestinations.Clear();
            foreach (var d in _register.Rows.Select(r => r.Destination).Concat(_register.Rows.Select(r => r.Source)).Where(s => s.Length > 0).Distinct().Take(30)) KnownDestinations.Add(d);
            KnownWitnesses.Clear();
            foreach (var w in _register.Rows.Select(r => r.Witness).Where(s => s.Length > 0).Distinct().Take(30)) KnownWitnesses.Add(w);
            var header = Header();
            Source = Source.Length > 0 ? Source : header.Unit;
            PersonFunction = PersonFunction.Length > 0 ? PersonFunction : header.InspectorFunction;
            NextNumber = _unreadable.Length > 0 ? "necunoscut" : _register.NextNumber(Prefix, RomaniaTime(DateTimeOffset.UtcNow).Year);
            // a register that could not be read is not an empty register
            TransfersEmptyText = _unreadable.Length > 0 ? _unreadable + " Motivul este lângă formular."
                : Transfers.Count > 0 ? ""
                : issues.Count > 0 ? "Registrul de transferuri are probleme; vedeți-le lângă formular."
                : "Niciun transfer înregistrat încă. Completați formularul și apăsați „Înregistrează transferul”.";
            foreach (var f in TransferChecks.Check(_register, TransferChecks.CheckedAgainst(_media.Register.Snapshot()))) Problems.Add($"{f.RegistrationNumber}: {f.Message}");
            RefreshUnregistered();
            ProposeMarking();
        }

        private void RefreshUnregistered()
        {
            UnregisteredConnections.Clear();
            if (_unreadable.Length > 0) { UnregisteredSummary = "Registrul de transferuri nu a putut fi citit: nu se poate spune care conectări nu au transfer înregistrat."; return; }
            var today = DateOnly.FromDateTime(RomaniaTime(DateTimeOffset.UtcNow));
            var all = _media.AllDevices;
            var regOf = all.ToDictionary(a => a.Device.InstanceId, a => a.RegistrationNumber, StringComparer.OrdinalIgnoreCase);
            var checks = TransferReconciliation.CheckUsbSessions(all.Select(a => a.Device), _register.Effective, today.AddDays(-ReconcileDays), today,
                d => regOf.TryGetValue(d.InstanceId, out var n) ? n : "");
            foreach (var c in checks.Where(c => c.Status == UsbSessionStatus.ToVerify).OrderByDescending(c => c.Connected)) UnregisteredConnections.Add(new UnregisteredConnection(c));
            UnregisteredSummary = all.Count == 0 ? "Mediile stației nu au fost citite încă (deschideți pagina „Monitor dispozitive”)."
                : UnregisteredConnections.Count == 0 ? $"Toate conectările din ultimele {ReconcileDays} de zile au un transfer înregistrat."
                : $"{UnregisteredConnections.Count} conectări din ultimele {ReconcileDays} de zile nu au un transfer înregistrat.";
        }

        [RelayCommand]
        private void RegisterTransferFor(UnregisteredConnection? item)
        {
            if (item is null) return;
            RegisterDone = "";
            var d = item.Check.Device;
            SelectedMedium = Media.FirstOrDefault(m => m.Device.InstanceId == d.InstanceId);
            MediumType = d.Kind == DeviceKind.MemoryCard ? "Card de memorie" : UsbMediumLabel;
            MediumSerial = d.Serial;
            MediumRegistration = _media.AllDevices.FirstOrDefault(a => a.Device.InstanceId == d.InstanceId)?.RegistrationNumber ?? "";
            TransferDate = TimeZoneInfo.ConvertTime(item.Check.Connected, LogAnalyzer.Dfir.Language.StationClock.Romania).Date;
            TransferTime = "";
            Status = $"Formularul este pregătit pentru mediul {d.DisplayName}, data {TransferDate:dd.MM.yyyy}. Alegeți fișierele, scrieți destinația și martorul (pentru o zi trecută, și ora).";
        }

        [RelayCommand]
        private async Task ChooseFiles()
        {
            var dlg = new OpenFileDialog { Title = "Fișierele transferate", Multiselect = true, InitialDirectory = SelectedMedium?.Device.DriveLetters.Split(' ').FirstOrDefault() is { Length: 2 } l ? l + "\\" : "" };
            if (dlg.ShowDialog() != true) return;
            await Hash(dlg.FileNames);
        }

        [RelayCommand]
        private async Task WholeMedium()
        {
            var letter = SelectedMedium?.Device.DriveLetters.Split(' ').FirstOrDefault(l => l.Length == 2);
            if (letter is null) { Status = "Mediul ales nu are o literă de unitate (de exemplu un telefon): alegeți fișierele cu „Alege fișierele…”."; return; }
            await Hash([letter + "\\"]);
        }

        private async Task Hash(IReadOnlyList<string> paths)
        {
            IsBusy = true;
            RegisterDone = "";   // the next transfer is being prepared
            Status = "Se calculează amprentele SHA-256…";
            try
            {
                var list = await Task.Run(() => TransferReportPdf.HashFiles(paths));
                Files.Clear();
                foreach (var (n, h, b) in list) Files.Add(new HashedFile(n, h, b));
                Status = $"{LogAnalyzer.Dfir.Language.RoText.Count(Files.Count, "fișier", "fișiere")}, {DeviceText.Bytes(Files.Sum(f => f.Bytes))}. Scrieți destinația și martorul, apoi „Înregistrează transferul”.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "Un fișier nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void Register()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.Registers, out var licenseRefusal)) { Refuse(licenseRefusal); return; }
            RegisterRefusal = RegisterDone = "";
            if (_unreadable.Length > 0) Reload();   // the lock may have been released since
            if (_unreadable.Length > 0) { Refuse("Transferul NU a fost înregistrat. " + _unreadable); return; }
            if (Files.Count == 0) { Refuse("Ca să înregistrați transferul, alegeți întâi fișierele (amprentele lor intră în registru)."); return; }
            var instant = DateTimeOffset.UtcNow;
            if (When(TransferDate, TransferTime, RomaniaTime(instant), out var when, instant) is { } wrong) { Refuse("Transferul NU a fost înregistrat: " + wrong + "."); return; }
            if (Notes.TrimStart().StartsWith(TransferRegister.CancelPrefix, StringComparison.Ordinal))
            { Refuse("Transferul NU a fost înregistrat: o anulare se face numai cu butonul „Anulează transferul ales”."); return; }
            if (IsOwnAccount(Witness, Person)) { Refuse("Transferul NU a fost înregistrat: martorul nu poate fi aceeași persoană care face transferul (regula celor patru ochi)."); return; }
            var row = new TransferRow
            {
                RegistrationNumber = NextNumber,
                DateTime = when,
                Classification = Classification == "nemarcat" ? "" : Classification,
                Direction = Direction,
                Source = Source, SourceStation = SourceStation, Destination = Destination, DestinationStation = DestinationStation,
                Person = Person, PersonFunction = PersonFunction,
                MediumType = MediumType, MediumSerial = MediumSerial, MediumRegistration = MediumRegistration,
                Content = string.Join("; ", Files.Select(f => f.Name)),
                Sha256 = string.Join(" ", Files.Select(f => f.Sha256)),
                Witness = Witness, Approver = Approver, Notes = Notes, Copies = Copies.Trim(),
            };
            // T11-14: everything the register would refuse is said now, not after the person confirmed a writing that cannot be undone
            if (Refused(TransferStore.Check(row, _path)) is { } refusal) { Refuse(refusal); return; }
            // Control research P2: only the channels approved in the procedure profile (zone to zone, medium). A transfer outside them is stopped
            // once with a plain message; pressing again records it, with the deviation written in the notes for the controller.
            var profileProblem = ProfileUnreadable();
            var channel = profileProblem is null ? TransferChannelCheck.Check(row, CurrentProfile())
                : new TransferChannelResult(false, false, $"Profilul de proceduri există, dar nu poate fi citit ({profileProblem}), deci canalul acestui transfer NU a fost verificat.");
            if (profileProblem is not null) row.Notes = (row.Notes.Length > 0 ? row.Notes + " " : "") + "[Canalul nu a fost verificat: profilul de proceduri nu a putut fi citit.]";
            var signature = $"{row.Source}|{row.SourceStation}|{row.Destination}|{row.DestinationStation}|{row.MediumType}";
            if (channel.NeedsConfirmation && _confirmedChannelDeviation != signature)
            {
                _confirmedChannelDeviation = signature;
                Refuse("Transferul NU a fost încă înregistrat. " + channel.Message +
                       " Dacă transferul are o aprobare specială, apăsați din nou „Înregistrează transferul”: abaterea va fi trecută la observații.");
                return;
            }
            if (channel.NeedsConfirmation)
                row.Notes = (row.Notes.Length > 0 ? row.Notes + " " : "") + "[Canal neaprobat în profilul de proceduri: " + channel.Message + "]";
            if (!Confirm(Confirmation(row))) { Refuse("Transferul NU a fost înregistrat: nu ați confirmat."); return; }
            _confirmedChannelDeviation = null;
            var issues = TransferStore.Append(row, _path, out _);
            if (Refused(issues) is { } refusedNow) { Refuse(refusedNow); return; }
            TransferDate = null;
            TransferTime = "";
            // T6-1: what belongs to one act never passes silently to the next one
            Approver = Witness = Copies = PersonFunction = "";
            Classification = MediumLevel();
            // a serial typed by hand belongs to this transfer only
            if (SelectedMedium is null) MediumType = MediumSerial = MediumRegistration = "";
            Reload();
            Files.Clear();
            Destination = ""; DestinationStation = Direction == "intrare" ? Environment.MachineName : ""; Notes = "";
            SourceStation = Direction == "intrare" ? "" : Environment.MachineName;
            // only what concerns this transfer (the last row of the register that was written), not what is missing in older ones
            var ofThis = issues.Where(i => i.Line == _register.Rows.FindIndex(r => r.RegistrationNumber == row.RegistrationNumber) + 1).Select(i => i.Message).ToList();
            Status = $"Transferul {row.RegistrationNumber} a fost înregistrat. {channel.Message}" + (ofThis.Count > 0 ? " Atenție: " + string.Join("; ", ofThis) + "." : "");
            RegisterDone = Status;
        }

        /// <summary>The sentence of a transfer the register does not take; null when it takes it (warnings only).</summary>
        internal static string? Refused(IEnumerable<RegisterIssue> issues) =>
            issues.Where(i => i.IsError).Select(i => i.Message).Distinct().ToList() is { Count: > 0 } errors ? "Transferul NU a fost înregistrat: " + string.Join("; ", errors) + "." : null;

        /// <summary>The level of the chosen medium in the media register, else „nemarcat” (what a fresh form shows).</summary>
        private string MediumLevel() =>
            SelectedMedium is { } m && _media.Register.Snapshot().Rows.FirstOrDefault(r => r.RegistrationNumber == m.RegistrationNumber)?.Level is { } l ? l.Name : "nemarcat";

        internal Func<string, bool> Confirm { get; set; } = UnsavedEdits.Ask;

        /// <summary>Every field that will be written, before it is written: the register only grows.</summary>
        internal static string Confirmation(TransferRow r)
        {
            var fields = new (string Name, string Value)[]
            {
                ("Număr", r.RegistrationNumber), ("Data și ora", r.DateTime), ("Direcție", r.Direction), ("Clasificare", r.Classification.Length > 0 ? r.Classification : "nemarcat"),
                ("Sursă", r.Source), ("Stația sursă", r.SourceStation), ("Destinație", r.Destination), ("Stația destinație", r.DestinationStation),
                ("Persoana", r.Person), ("Funcția", r.PersonFunction), ("Martor", r.Witness), ("Aprobat de", r.Approver),
                ("Tipul mediului", r.MediumType), ("Seria mediului", r.MediumSerial), ("Număr de evidență", r.MediumRegistration),
                ("Număr de copii", r.Copies.Length > 0 ? r.Copies : "1"), ("Fișiere", Shortened(r.Content)), ("Observații", Cut(r.Notes.Trim(), 120)),
            };
            var warning = TransferRegister.NeedsApproval(r.Classification, r.Direction) && r.Approver.Trim().Length == 0 ? "\n\nAtenție: " + TransferRegister.ApprovalMissing + "." : "";
            return "Se scrie în registru (o înregistrare nu se mai poate șterge):\n\n" +
                   string.Join("\n", fields.Select(f => $"{f.Name}: {(f.Value.Trim().Length > 0 ? f.Value.Trim() : "—")}")) + warning + "\n\nÎnregistrați transferul?";
        }

        private static string Shortened(string content)
        {
            var names = content.Split("; ", StringSplitOptions.RemoveEmptyEntries);
            var shown = string.Join("; ", names.Take(3).Select(n => Cut(n, 60)));
            return names.Length <= 3 ? shown : $"{shown} și încă {LogAnalyzer.Dfir.Language.RoText.Count(names.Length - 3, "fișier", "fișiere")}";
        }

        /// <summary>The question must stay on a screen of 708 pixels with „Da” and „Nu” (T15-2); the register gets the whole text.</summary>
        private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)].TrimEnd() + "…";

        /// <summary>Said beside the button while „Mai multe detalii” is closed: the details that will be written without being seen.</summary>
        public string AlsoWritten => Hidden(ApprovalNeeded ? "" : Approver, Copies, PersonFunction, SourceStation, DestinationStation, Notes);

        internal static string Hidden(string approver, string copies, string function, string sourceStation, string destinationStation, string notes)
        {
            var parts = new List<string>();
            void Add(string value, string label) { if (value.Trim().Length > 0) parts.Add(label + value.Trim()); }
            Add(approver, "aprobat de ");
            Add(copies, "număr de copii: ");
            Add(function, "funcția ");
            Add(sourceStation, "stația sursă ");
            Add(destinationStation, "stația destinație ");
            Add(notes, "observații: ");
            return parts.Count == 0 ? "" : "Se scriu și: " + string.Join(", ", parts) + ".";
        }

        partial void OnApproverChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));
        partial void OnCopiesChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));
        partial void OnPersonFunctionChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));
        partial void OnSourceStationChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));
        partial void OnDestinationStationChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));
        partial void OnNotesChanged(string value) => OnPropertyChanged(nameof(AlsoWritten));

        /// <summary>The route of a transfer the operator was warned about (outside the approved channels); a second press with the same route records it.</summary>
        private string? _confirmedChannelDeviation;

        /// <summary>Why a procedure profile that is there cannot be read (null = read, or none): said as such, not as „nedefinit”.</summary>
        internal Func<string?> ProfileUnreadable { get; set; } = () => LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.Unreadable;

        /// <summary>The procedure profile in force; null when there is none or it cannot be read (the channel check then says it is not defined).</summary>
        internal Func<LogAnalyzer.Dfir.Profile.ProcedureProfile?> CurrentProfile { get; set; } = () =>
        {
            try { return LogAnalyzer.Dfir.Profile.ProfileProvider.Shared.Current; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        };

        // ---- cancelling a transfer entered by mistake -------------------------------------------------------------------------------

        [ObservableProperty] private string _cancelReason = "";
        [ObservableProperty] private string _cancelWitness = "";
        [ObservableProperty] private string _cancelStatus = "";

        [RelayCommand]
        private void Cancel()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.Registers, out var licenseRefusal)) { CancelStatus = licenseRefusal; return; }
            var number = SelectedTransfer?.RegistrationNumber;
            Reload();
            if (_unreadable.Length > 0) { CancelStatus = "Nimic nu s-a anulat. " + _unreadable; return; }
            var original = _register.Rows.FirstOrDefault(r => r.RegistrationNumber == number);
            if (original is null) { CancelStatus = "Alegeți întâi în tabel transferul de anulat."; return; }
            SelectedTransfer = original;
            if (_register.IsVoid(original)) { CancelStatus = $"Transferul {original.RegistrationNumber} este deja anulat (sau este el însuși o anulare)."; return; }
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(CancelReason)) missing.Add("motivul anulării");
            if (string.IsNullOrWhiteSpace(CancelWitness)) missing.Add("martorul anulării");
            if (missing.Count > 0) { CancelStatus = "Nimic nu s-a anulat. Scrieți " + string.Join(" și ", missing) + "."; return; }
            if (IsOwnAccount(CancelWitness, DefaultPerson())) { CancelStatus = "Nimic nu s-a anulat: martorul nu poate fi aceeași persoană care face anularea (regula celor patru ochi)."; return; }
            var row = TransferRegister.CancellationOf(original, NextNumber, RomaniaTime(DateTimeOffset.UtcNow), DefaultPerson(), CancelWitness, CancelReason);
            var errors = TransferStore.Append(row, _path, out _).Where(i => i.IsError).ToList();
            if (errors.Count > 0) { CancelStatus = "Nimic nu s-a anulat: " + string.Join("; ", errors.Select(problem => problem.Message).Distinct()) + "."; return; }
            CancelReason = ""; CancelWitness = "";
            Reload();
            CancelStatus = $"Transferul {original.RegistrationNumber} a fost anulat prin înregistrarea {row.RegistrationNumber}. Ambele rămân în registru.";
        }

        // ---- verification by content (research 2026-10-12, item 1) ------------------------------------------------------------------

        /// <summary>The transfer chosen in the list; empty = every transfer is compared.</summary>
        [ObservableProperty] private TransferRow? _selectedTransfer;
        [ObservableProperty] private bool _reportUnlisted = true;
        [ObservableProperty] private bool _isVerifying;
        [ObservableProperty] private string _verifySummary = "Verificarea după conținut compară amprentele din registru cu un folder sau cu mediul conectat. Suportul este citit doar pentru citire.";
        [ObservableProperty] private string _verifyProgress = "";
        public ObservableCollection<DeclaredFileResult> VerifyResults { get; } = new();
        public ObservableCollection<UnlistedFile> VerifyUnlisted { get; } = new();
        private TransferVerification? _lastVerification;
        private CancellationTokenSource? _verifyCts;

        [RelayCommand]
        private async Task VerifyFolder()
        {
            var dlg = new OpenFolderDialog { Title = "Folderul sau mediul de verificat (se citește, nu se modifică)" };
            if (dlg.ShowDialog() != true) return;
            await VerifyAt(dlg.FolderName);
        }

        [RelayCommand]
        private async Task VerifyMedium()
        {
            var letter = SelectedMedium?.Device.DriveLetters.Split(' ').FirstOrDefault(l => l.Length == 2);
            if (letter is null) { VerifySummary = "Mediul ales nu are o literă de unitate: alegeți un folder cu „Verifică un folder…”."; return; }
            await VerifyAt(letter + "\\");
        }

        [RelayCommand]
        private void CancelVerify() => _verifyCts?.Cancel();

        private async Task VerifyAt(string root)
        {
            if (IsVerifying) return;
            if (_unreadable.Length > 0) Reload();
            if (_unreadable.Length > 0) { VerifySummary = "Verificarea nu s-a făcut. " + _unreadable; return; }
            if (_register.Rows.Count == 0) { VerifySummary = "Registrul nu are niciun transfer de verificat."; return; }
            if (SelectedTransfer is { } chosen && _register.IsVoid(chosen)) { VerifySummary = $"Transferul {chosen.RegistrationNumber} este anulat (sau este o anulare): nu are ce să fie verificat."; return; }
            var all = _register.Effective.ToList();
            var scope = SelectedTransfer is { } t ? new List<TransferRow> { t } : all;
            var opts = new TransferVerifyOptions { ReportUnlisted = ReportUnlisted };
            IsVerifying = true;
            VerifyResults.Clear(); VerifyUnlisted.Clear();
            VerifySummary = "Se citește suportul și se calculează amprentele…";
            using var cts = _verifyCts = new CancellationTokenSource();
            var progress = new Progress<TransferVerifyProgress>(p => VerifyProgress = p.Current.Length == 0 ? "" : $"{p.FilesDone}/{p.FilesTotal}: {p.Current}");
            try
            {
                var v = await Task.Run(() => TransferVerifier.Verify(scope, all, root, opts, progress, cts.Token));
                _lastVerification = v;
                foreach (var d in v.Declared) VerifyResults.Add(d);
                foreach (var u in v.Unlisted) VerifyUnlisted.Add(u);
                var logged = TransferVerifier.WriteAudit(v);
                VerifySummary = v.SummaryText + (logged ? " Verificarea a fost înscrisă în jurnalul de audit." : " NU a fost înscrisă în audit: autentificați-vă în aplicație.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                VerifySummary = "Suportul nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            }
            finally { IsVerifying = false; VerifyProgress = ""; _verifyCts = null; }
        }

        /// <summary>Planner #10 item 1: what stands in the field „Marcaj (nivel)”; empty prints "fără marcaj introdus".</summary>
        private string CurrentMarking() => Marking.Trim();

        [RelayCommand]
        private void Report()
        {
            if (!LogAnalyzer.Core.Services.LicenseGate.Require(LogAnalyzer.Core.Services.LicenseFeatures.ReportPv, out var licenseRefusal)) { Status = licenseRefusal; return; }
            var shown = Marking;
            Reload();   // the report prints the register as it is on disk now; a proposal that changed is shown first
            if (_unreadable.Length > 0) { Status = "Raportul nu s-a făcut: un registru necitit nu se tipărește ca registru gol. " + _unreadable; return; }
            if (Marking != shown) { Status = $"Marcajul propus s-a schimbat în „{Marking}”. Verificați câmpul „Marcaj (nivel)” și apăsați din nou."; return; }
            var dlg = new SaveFileDialog { FileName = $"Registru_transferuri_{RomaniaTime(DateTimeOffset.UtcNow):yyyyMMdd}.pdf", Filter = "PDF (*.pdf)|*.pdf", Title = "Raportul registrului de transferuri" };
            if (dlg.ShowDialog() != true) return;
            var findings = TransferChecks.Check(_register, TransferChecks.CheckedAgainst(_media.Register.Snapshot()));
            // F2: the declared SHA-256 are re-verified on the medium just before the report; F3: then the PDF is signed when a key is configured.
            var pre = LogAnalyzer.Dfir.Case.PreReportCheck.ForTransfer(_lastVerification, _register.Rows);
            if (LogAnalyzer.UI.Services.ExportAudit.Run(LogAnalyzer.UI.Services.ExportAudit.LiveCaseId, "pdf-transfers", _register.Rows.Count, dlg.FileName,
                    () => TransferReportPdf.Write(dlg.FileName, _register, findings, Header(), CurrentMarking(), AppModeContext.IsAirGapped, ReportFrom, ReportTo?.Date.AddDays(1).AddTicks(-1), _lastVerification, pre, _integrity, TransferReportPdf.StationKind(LogAnalyzer.Core.Services.Edition.StationPostureContext.Current))) is { } refused)
            { Status = refused; return; }
            var signLine = LogAnalyzer.Dfir.Reporting.ReportSigningSettings.Load().SignIfConfigured(dlg.FileName);
            Status = $"Raportul a fost salvat: {dlg.FileName}. {(_integrity.Confirmed ? "" : _integrity.Text + " ")}{(MarkingNote.Length > 0 ? MarkingNote + " " : "")}{TransferReportLine.Of(pre, _lastVerification)} {signLine}";
            if (LogAnalyzer.UI.Services.ShellOpen.OpenDocument(dlg.FileName, /* UNC: just chosen in the dialog */ allowUnc: true) is { } notOpened) Status += " " + notOpened;
        }
    }
}
