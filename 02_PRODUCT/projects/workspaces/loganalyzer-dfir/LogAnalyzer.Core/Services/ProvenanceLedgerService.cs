using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    public class ProvenanceLedgerEntry
    {
        public int SequenceNumber { get; set; }
        public DateTime TimestampUtc { get; set; }
        public string ActionType { get; set; } = string.Empty; // ex: "FILE_INGESTED", "PARSER_EXECUTED", "THREAT_DETECTED", "EVIDENCE_EXPORTED"
        public string EvidenceReference { get; set; } = string.Empty;
        public string SourceSha256 { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public string PreviousEntryHash { get; set; } = "GENESIS_BLOCK_0000000000000000000000000000000000000000000000000000000000000000";
        public string EntryHash { get; set; } = string.Empty;
    }

    public class ProvenanceLedgerService
    {
        private readonly List<ProvenanceLedgerEntry> _entries = new();
        private string _ledgerFilePath;
        private readonly object _lock = new();
        private readonly bool _makesFolder;

        /// <summary>The ledger of the application, in its protected data folder (<see cref="ProtectedRecords"/>): it names evidence files and cases.</summary>
        public ProvenanceLedgerService() : this(Path.Combine(ProtectedRecords.Folder, ProtectedRecords.LedgerFileName), AppDomain.CurrentDomain.BaseDirectory) { }

        /// <param name="path">The file of the ledger.</param>
        /// <param name="program">The folder of the program, where the versions before wrote it: it is moved first and its chain continues. Null = there is no such place.</param>
        public ProvenanceLedgerService(string path, string? program = null)
        {
            _ledgerFilePath = path;
            if (program is not null)
            {
                _makesFolder = true;
                ProtectedRecords.TakeOver(program, Path.GetDirectoryName(path)!);
                var old = Path.Combine(program, ProtectedRecords.LedgerFileName);
                if (File.Exists(old) && !File.Exists(path))
                {
                    WriteApart($"Registrul existent {old} nu a putut fi mutat în folderul protejat al aplicației; a fost păstrat neatins, iar mutarea se încearcă din nou la următoarea pornire.");
                    return;
                }
            }
            LoadLedger();
        }

        public ProvenanceLedgerEntry AppendEntry(string actionType, string evidenceRef, string sourceSha256, string details)
        {
            lock (_lock)
            {
                string prevHash = _entries.Count > 0 
                    ? _entries[^1].EntryHash 
                    : "GENESIS_BLOCK_0000000000000000000000000000000000000000000000000000000000000000";

                var entry = new ProvenanceLedgerEntry
                {
                    SequenceNumber = _entries.Count + 1,
                    TimestampUtc = DateTime.UtcNow,
                    ActionType = actionType,
                    EvidenceReference = evidenceRef,
                    SourceSha256 = sourceSha256,
                    Details = details,
                    PreviousEntryHash = prevHash
                };

                entry.EntryHash = ComputeEntryHash(entry);
                _entries.Add(entry);
                SaveLedger();
                return entry;
            }
        }

        public (bool IsValid, string Message, int FailedAtSequence) ValidateLedgerIntegrity()
        {
            lock (_lock)
            {
                if (LoadError != null) return (false, LoadError + $" Intrările noi sunt în {_ledgerFilePath}.", 0);
                if (LastSaveError != null) return (false, $"Registrul nu a fost salvat pe disc: {LastSaveError}", 0);
                if (_entries.Count == 0) return (true, "Jurnalul de proveniență este curat (0 intrări).", 0);

                string expectedPrev = "GENESIS_BLOCK_0000000000000000000000000000000000000000000000000000000000000000";

                for (int i = 0; i < _entries.Count; i++)
                {
                    var entry = _entries[i];

                    if (entry.PreviousEntryHash != expectedPrev)
                    {
                        return (false, $"Rupere a lanțului criptografic la înregistrarea #{entry.SequenceNumber}! Hash-ul anterior nu corespunde.", entry.SequenceNumber);
                    }

                    string actualHash = ComputeEntryHash(entry);
                    if (entry.EntryHash != actualHash)
                    {
                        return (false, $"Alterare detectată la înregistrarea #{entry.SequenceNumber}! Hash-ul calculat nu corespunde conținutului.", entry.SequenceNumber);
                    }

                    expectedPrev = entry.EntryHash;
                }

                return (true, $"Integritatea întregului lanț probatoriu ({_entries.Count} intrări) a fost verificată cu succes criptografic!", 0);
            }
        }

        public IReadOnlyList<ProvenanceLedgerEntry> GetEntries()
        {
            lock (_lock) { return _entries.AsReadOnly(); }
        }

        private string ComputeEntryHash(ProvenanceLedgerEntry e)
        {
            string raw = $"{e.SequenceNumber}|{e.TimestampUtc:O}|{e.ActionType}|{e.EvidenceReference}|{e.SourceSha256}|{e.Details}|{e.PreviousEntryHash}";
            using var sha = SHA256.Create();
            byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        /// <summary>Why the existing ledger could not be read; it is then left untouched and new entries go to a separate file.</summary>
        public string? LoadError { get; private set; }

        /// <summary>Last failure to persist the ledger; validation reports it until a save succeeds.</summary>
        public string? LastSaveError { get; private set; }

        /// <summary>File the entries are written to (differs from the requested path after a load failure).</summary>
        public string LedgerFilePath => _ledgerFilePath;

        private void SaveLedger()
        {
            try
            {
                if (_makesFolder) Directory.CreateDirectory(Path.GetDirectoryName(_ledgerFilePath)!);
                string json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true });
                string tmp = _ledgerFilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, _ledgerFilePath, overwrite: true);
                LastSaveError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastSaveError = $"{ErrorText.Of(ex)}";
            }
        }

        private void LoadLedger()
        {
            if (!File.Exists(_ledgerFilePath)) return;
            try
            {
                string json = File.ReadAllText(_ledgerFilePath);
                var loaded = JsonSerializer.Deserialize<List<ProvenanceLedgerEntry>>(json)
                    ?? throw new JsonException("conținut null");
                _entries.Clear();
                _entries.AddRange(loaded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                WriteApart($"Registrul existent {_ledgerFilePath} nu a putut fi citit ({ErrorText.Of(ex).TrimEnd('.')}); a fost păstrat neatins.");
            }
        }

        /// <summary>Never start a fresh chain over, or in the place of, a ledger that cannot be used now: that would overwrite the only copy of the history. The new entries go to a file of their own.</summary>
        private void WriteApart(string error)
        {
            LoadError = error;
            _ledgerFilePath = Path.Combine(Path.GetDirectoryName(_ledgerFilePath) ?? ".",
                $"{Path.GetFileNameWithoutExtension(_ledgerFilePath)}.after-load-failure-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.json");
        }
    }
}
