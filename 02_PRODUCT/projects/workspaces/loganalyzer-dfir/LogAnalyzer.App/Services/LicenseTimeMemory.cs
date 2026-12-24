using System;
using System.Collections.Generic;
using System.IO;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Case;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// The licence memory of the application (rules and reasons: <see cref="LicenseTimeRecord"/>): read from the sealed auth audit before the licence is
    /// checked, written to it once the audit is open. What is remembered before <see cref="Open"/> (a licence activated at start) waits there: an entry
    /// appended before <see cref="AuthApp.Initialize()"/> would break the seal of the audit.
    /// </summary>
    public sealed class LicenseTimeMemory : ILicenseTimeMemory
    {
        private const string NotRecorded = "Licența este validă, dar activarea ei nu a putut fi înregistrată în jurnalul sigilat al aplicației, deci nu poate fi folosită.";

        private readonly object _sync = new();
        private readonly string _auditPath;
        private readonly List<(string Event, string Detail)> _waiting = [];   // remembered and not (yet) in the file
        private LicenseTimeRecord? _record;            // null = the audit was never read
        private (long Length, DateTime WrittenUtc) _stamp;
        private Func<string, string, bool>? _write;    // null = the audit is not open yet

        public LicenseTimeMemory(string auditPath) { _auditPath = auditPath; Refresh(); }

        /// <summary>Why the audit could not be read the last time (exception type only, for the start-up log); null when it was read.</summary>
        public string? ReadError { get; private set; }

        /// <summary>
        /// The audit grows while the application runs ("clock.seen" at start and at each report), so it is read again before each decision, when its length or
        /// last write time changed (an appended entry always changes the length). What waits is not in the file and is added again.
        /// False when the file cannot be read now; the last record read, if any, is kept.
        /// </summary>
        private bool Refresh()
        {
            try
            {
                var file = new FileInfo(_auditPath);
                var stamp = file.Exists ? (file.Length, file.LastWriteTimeUtc) : (-1L, default(DateTime));   // taken before reading: a later change is read next time
                if (_record is null || stamp != _stamp)
                {
                    var record = LicenseTimeRecord.Read(_auditPath);
                    foreach (var (ev, detail) in _waiting) record.Add(ev, detail);
                    _record = record;
                    _stamp = stamp;
                }
                ReadError = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReadError = ex.GetType().Name; return false; }
        }

        /// <summary>Audit never read: no recorded time, as on a station without records. Unreadable for a moment: what was read last still counts.</summary>
        public DateTime FloorFor(string licenseId) { lock (_sync) { Refresh(); return _record?.FloorFor(licenseId) ?? DateTime.MinValue; } }

        /// <summary>Unread audit: true, so no licence gets an own time from a memory nobody could read.</summary>
        public bool HasSeen(string licenseId) { lock (_sync) return !Refresh() || _record!.HasSeen(licenseId); }

        public void Remember(string licenseId, DateTime? ownTimeFrom)
        {
            lock (_sync)
            {
                // an id that cannot be written down never gets an own time (LicenseService asks the same question), so there is nothing to remember
                if (!LicenseTimeRecord.IsRecordableId(licenseId)) return;
                if (!Refresh())
                {
                    // without the record an own time cannot be written, and a licence used without it would be refused at the next start
                    if (ownTimeFrom is not null) throw new InvalidOperationException(NotRecorded);
                    return;
                }
                if (_record!.HasSeen(licenseId)) return;
                var entry = ownTimeFrom is { } from
                    ? (LicenseTimeRecord.OwnTimeEvent, LicenseTimeRecord.OwnTimeDetail(licenseId, from, _record.FloorFor(licenseId)))
                    : (LicenseTimeRecord.SeenEvent, LicenseTimeRecord.SeenDetail(licenseId));
                if (_write is null || !Write(entry)) _waiting.Add(entry);
                _record.Add(entry.Item1, entry.Item2);
            }
        }

        /// <summary>
        /// The audit is open: writes what waited, in order, and remembers the licence in use (one saved by an earlier version was never recorded).
        /// <paramref name="write"/> is <see cref="AuthApp.Record"/>. Throws <see cref="InvalidOperationException"/> when the own time of a licence
        /// cannot be written: the application must then close.
        /// </summary>
        public void Open(Func<string, string, bool> write, string? licenseInUse)
        {
            lock (_sync)
            {
                _write = write;
                foreach (var entry in _waiting.ToArray())
                    if (Write(entry)) _waiting.Remove(entry);
            }
            if (licenseInUse is not null) Remember(licenseInUse, null);
        }

        /// <summary>
        /// A "seen" entry that cannot be written has already raised the audit warning, still counts in this run and is tried again at the next start; an own
        /// time must not be lost.
        /// </summary>
        private bool Write((string Event, string Detail) entry)
        {
            if (_write!(entry.Event, entry.Detail)) return true;
            if (entry.Event == LicenseTimeRecord.OwnTimeEvent) throw new InvalidOperationException(NotRecorded);
            return false;
        }
    }
}
