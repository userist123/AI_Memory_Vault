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
        private readonly object _sync = new();
        private readonly string _auditPath;
        private readonly List<(string Event, string Detail)> _waiting = [];
        private LicenseTimeRecord? _record;            // null = the audit could not be read
        private Func<string, string, bool>? _write;    // null = the audit is not open yet

        public LicenseTimeMemory(string auditPath) { _auditPath = auditPath; TryRead(); }

        /// <summary>Why the audit could not be read (exception type only, for the start-up log); null when it was read.</summary>
        public string? ReadError { get; private set; }

        private void TryRead()
        {
            try { _record = LicenseTimeRecord.Read(_auditPath); ReadError = null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ReadError = ex.GetType().Name; }
        }

        /// <summary>Unread audit: no recorded time, as on a station without records.</summary>
        public DateTime FloorFor(string licenseId) { lock (_sync) return _record?.FloorFor(licenseId) ?? DateTime.MinValue; }

        /// <summary>Unread audit: true, so no licence gets an own time from a memory nobody could read.</summary>
        public bool HasSeen(string licenseId) { lock (_sync) return _record?.HasSeen(licenseId) ?? true; }

        public void Remember(string licenseId, DateTime? ownTimeFrom)
        {
            lock (_sync)
            {
                // an id that cannot be written down never gets an own time (LicenseService asks the same question), so there is nothing to remember
                if (_record is null || _record.HasSeen(licenseId) || !LicenseTimeRecord.IsRecordableId(licenseId)) return;
                var entry = ownTimeFrom is { } from
                    ? (LicenseTimeRecord.OwnTimeEvent, LicenseTimeRecord.OwnTimeDetail(licenseId, from, _record.FloorFor(licenseId)))
                    : (LicenseTimeRecord.SeenEvent, LicenseTimeRecord.SeenDetail(licenseId));
                if (_write is null) _waiting.Add(entry); else Write(entry);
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
                if (_record is null) TryRead();
                _write = write;
                foreach (var entry in _waiting) Write(entry);
                _waiting.Clear();
            }
            if (licenseInUse is not null) Remember(licenseInUse, null);
        }

        /// <summary>A "seen" entry that cannot be written has already raised the audit warning and is tried again at the next start; an own time must not be lost.</summary>
        private void Write((string Event, string Detail) entry)
        {
            if (!_write!(entry.Event, entry.Detail) && entry.Event == LicenseTimeRecord.OwnTimeEvent)
                throw new InvalidOperationException("Licența este validă, dar activarea ei nu a putut fi înregistrată în jurnalul sigilat al aplicației, deci nu poate fi folosită.");
        }
    }
}
