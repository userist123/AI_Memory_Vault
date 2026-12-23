using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Threading;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("LogAnalyzer.App.Tests")]

namespace LogAnalyzer.Infrastructure.Services
{
    [SupportedOSPlatform("windows")]
    public partial class DatabaseService : IDatabaseService
    {
        private readonly string _dbPath;
        private readonly string _keyPath;
        private readonly string _connectionString;
        private readonly BlockTable _events, _timeline;

        public DatabaseService()
            : this(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogAnalyzer"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LogAnalyzer.db"))
        {
        }

        public DatabaseService(string databaseDirectory, string? legacyDatabasePath = null)
        {
            if (string.IsNullOrWhiteSpace(databaseDirectory)) throw new ArgumentException("A database directory is required.", nameof(databaseDirectory));

            Batteries_V2.Init();
            Directory.CreateDirectory(databaseDirectory);
            _dbPath = Path.Combine(databaseDirectory, "LogAnalyzer.db");
            _keyPath = Path.Combine(databaseDirectory, "LogAnalyzer.key");
            _connectionString = CreateConnectionString(_dbPath);
            _events = new BlockTable(EventColumns, OpenConnection, Writing);
            _timeline = new BlockTable(TimelineColumns, OpenConnection, Writing);

            if (!File.Exists(_dbPath) && !string.IsNullOrWhiteSpace(legacyDatabasePath) && File.Exists(legacyDatabasePath))
            {
                MigrateLegacyDatabase(legacyDatabasePath);
            }
        }

        /// <summary>Test seam: the database key is given, not read through DPAPI, so the queries can be exercised outside Windows.</summary>
        internal DatabaseService(string databaseDirectory, byte[] key) : this(databaseDirectory) => _givenKey = key;

        /// <summary>Test seam: sees every connection once it is open (a disk that is full, a read that is stopped at a known moment).</summary>
        internal Action<SqliteConnection>? Opened { get; init; }

        // The events and the timeline lie in blocks of rows (BlockTable). Their names here are those of version 1.0.0, which kept a row per event.
        internal static readonly BlockColumns EventColumns = new("Events", "TimeCreated", "EventId", ["ProviderName", "Level", "MachineName"], "Message",
            ["XmlData", "OfficialDescription", "TacticalExample", "ReferenceUrl", "PotentialCriticality"], Severity: "Level", Searched: ["ProviderName", "MachineName"], Xml: 0);
        internal static readonly BlockColumns TimelineColumns = new("Timeline", "Timestamp", null, ["Source", "Category", "Severity", "MitreTags", "UserOrHost"], "Description", [],
            Severity: "Severity", Searched: ["Category", "UserOrHost"]);

        /// <summary>The layout of the tables this version writes, kept in the file. Version 1.0.0 wrote no number (0).</summary>
        private const int Layout = 2;

        /// <summary>
        /// Opens the database: its key and its version are checked, and a new one gets its tables. Nothing is counted, sorted or converted here, because the start of the
        /// application waits for it; the rows of an older version are taken over in the background, by the first read that needs them.
        /// </summary>
        public void InitializeDatabase()
        {
            try
            {
                using var connection = OpenEncryptedConnection(_dbPath);
                _ = LayoutOf(connection);
                if (Number(connection, "SELECT count(*) FROM sqlite_master") == 0) MakeTables(connection, whole: false);
                Volatile.Write(ref _origin, StoredOrigin(connection));
            }
            catch (SqliteException ex) when (DiskIsFull(ex, FreeOnDisk)) { throw new IOException(DiskFull, ex); }
        }

        /// <summary>The layout of the tables in the file. The database of a newer version is refused: this one would not see what it holds.</summary>
        private static long LayoutOf(SqliteConnection connection)
        {
            var layout = Number(connection, "PRAGMA user_version");
            if (layout > Layout) throw new DatabaseNewerException($"a fost scrisă de o versiune mai nouă a aplicației (formatul {layout}; această versiune citește formatele până la {Layout})");
            return layout;
        }

        /// <summary>
        /// True when the tables are those of this version and no older one used the file since. That one makes its indexes at every start and compacts the file (which counts schema_version up) when
        /// it empties its tables. Without one of these signs, rows that came to its tables belong to the import whose first part was taken over already, unless the blocks hold a whole
        /// set (OlderTables): then they are those of another one.
        /// </summary>
        internal static bool IsCurrent(SqliteConnection connection) => LayoutOf(connection) == Layout && KnowsWhole(connection)
            && Number(connection, $"SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE name = 'idx_events_eid') OR SchemaVersion <> {SchemaVersionNow} OR (Whole AND State <> {LeftInOlderTables}) FROM OlderTables") == 0;

        private static bool Exists(SqliteConnection connection, string name) => Number(connection, $"SELECT count(*) FROM sqlite_master WHERE name = '{name}'") > 0;

        // An older version that is started on this account works in the same file and sees only its own tables, which are still there. What this version left in them (the numbers they gave to
        // their rows, which are never given twice, and the last row of each) is kept in OlderTables with every change it makes there itself: the same again = nothing was stored since.
        // Whole = the blocks hold a set to which nothing is added there: what this version stored, or an import of the older one that was over when it was started again or emptied its tables
        // (every import and every case of it begins so, and the files are hashed before the first rows come). Whatever it stores after that takes the place of that set.
        private static readonly string LeftInOlderTables = string.Join(" || ' ' || ", new[] { "Events", "Timeline", "RegistryArtifacts" }.Select(table =>
            $"ifnull((SELECT seq FROM sqlite_sequence WHERE name = '{table}'), 0) || ' ' || ifnull((SELECT max(Id) FROM {table}), 0)"));

        private static string WatchOlderTables(string schemaVersion, bool whole) =>
            $"DROP TABLE IF EXISTS OlderTables; CREATE TABLE OlderTables (State TEXT NOT NULL, SchemaVersion INTEGER NOT NULL, Whole INTEGER NOT NULL); INSERT INTO OlderTables SELECT {LeftInOlderTables}, {schemaVersion}, {(whole ? 1 : 0)}; ";

        /// <summary>False when the tables are not watched, or by a build that did not write yet whether the blocks hold a whole set.</summary>
        private static bool KnowsWhole(SqliteConnection connection) => Number(connection, "SELECT count(*) FROM pragma_table_info('OlderTables') WHERE name = 'Whole'") > 0;

        private const string SchemaVersionNow = "(SELECT schema_version FROM pragma_schema_version)";

        /// <summary>To be called in the transaction in which this version changes a table of the older one.</summary>
        internal static void KeepOlderTables(SqliteConnection connection) => Execute(connection, "UPDATE OlderTables SET State = " + LeftInOlderTables);

        /// <summary>To be called in the transaction in which this version stores rows of its own.</summary>
        internal static void KeepAsWhole(SqliteConnection connection) => Execute(connection, "UPDATE OlderTables SET Whole = 1");

        /// <summary>Stores rows of this version; anew, on a database that is opened anew, when an older one stored rows of its own after it was opened (<see cref="DataReplacedException"/>).</summary>
        internal static void StoreUndisturbed(Action store)
        {
            while (true)
                try { store(); return; }
                catch (DataReplacedException) { }
        }

        /// <summary>
        /// True when an older version that used the file emptied or filled its tables for data of its own: the blocks are not what the database holds any more. A build of this version that did
        /// not watch the tables yet left them empty, with the registry values numbered from 1.
        /// </summary>
        private static bool OlderVersionStored(SqliteConnection connection) => Number(connection, Exists(connection, "OlderTables")
            ? $"SELECT State <> {LeftInOlderTables} FROM OlderTables"
            : "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE name = 'idx_events_eid') AND (EXISTS (SELECT 1 FROM Events) OR EXISTS (SELECT 1 FROM Timeline) OR ifnull((SELECT min(Id) FROM RegistryArtifacts), 1) <> 1)") != 0;

        private int _olderVersionReplaced;

        /// <inheritdoc/>
        public bool OlderVersionReplacedTheData() => Interlocked.Exchange(ref _olderVersionReplaced, 0) == 1;

        /// <summary>
        /// Makes the tables of this version in the database of version 1.0.0. Its rows stay in its tables until they are taken over; its indexes would only slow that down. Those of a
        /// large log take a second each to drop, so an import can come in between.
        /// </summary>
        private void Update(SqliteConnection connection)
        {
            Execute(connection, "PRAGMA secure_delete = OFF");   // what the indexes hold stays in the rows
            foreach (var index in new[] { "idx_events_time", "idx_events_machine", "idx_timeline_time", "idx_reg_key" })
                Writing.WriteInBetween(() => Execute(connection, "DROP INDEX IF EXISTS " + index));
            Writing.WriteInBetween(() => MakeTables(connection, whole: false));
        }

        /// <summary>
        /// The tables of this version, the blocks empty, unless they are there. SQLite tells by schema_version alone that the tables another connection knows are gone. An emptied file
        /// begins that number anew, so the same one would come back and a page that is being read or converted would go on in the places of the old tables: each time a new one is drawn.
        /// </summary>
        /// <param name="whole">An import or a case of this version begins with them: nothing an older version stores belongs to it.</param>
        private void MakeTables(SqliteConnection connection, bool whole)
        {
            var replaced = false;
            InTransaction(connection, () => replaced = MakeTablesUnlessCurrent(connection, whole));
            if (!replaced) return;
            lock (_totalsLock) _totals = null;                   // they are not those of the database any more
            Volatile.Write(ref _origin, null);                   // that of the rows that are gone
            Interlocked.Exchange(ref _olderVersionReplaced, 1);
        }

        /// <summary>True when what the database held gave way to what an older version imported: rows, or an import or a case that had none.</summary>
        private bool MakeTablesUnlessCurrent(SqliteConnection connection, bool whole)
        {
            if (IsCurrent(connection)) return false;             // asked here, where nobody else writes: made a second time (the application may be open twice) they would lose their rows
            var ofThisVersion = LayoutOf(connection) == Layout;
            if (ofThisVersion && !OlderVersionStored(connection))
            {
                Execute(connection, "DROP INDEX IF EXISTS idx_events_eid; " + WatchOlderTables(SchemaVersionNow, whole: true));   // it was only started, or emptied its tables and stored nothing yet
                return false;
            }
            var replaced = ofThisVersion && (Number(connection, $"SELECT {_events.HoldsRowsSql} OR {_timeline.HoldsRowsSql}") != 0
                || (KnowsWhole(connection) && Number(connection, "SELECT Whole FROM OlderTables") != 0));
            var schemaVersion = RandomNumberGenerator.GetInt32(10_000_000, int.MaxValue / 2);
            Execute(connection, @"
                CREATE TABLE IF NOT EXISTS Events (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EventId INTEGER,
                    TimeCreated TEXT,
                    ProviderName TEXT,
                    Level TEXT,
                    MachineName TEXT,
                    Message TEXT,
                    XmlData TEXT,
                    OfficialDescription TEXT,
                    TacticalExample TEXT,
                    ReferenceUrl TEXT,
                    PotentialCriticality TEXT
                );
                CREATE TABLE IF NOT EXISTS RegistryArtifacts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    HiveType TEXT,
                    Category TEXT,
                    KeyPath TEXT,
                    ValueName TEXT,
                    ValueData TEXT,
                    SuspicionLevel TEXT
                );
                CREATE TABLE IF NOT EXISTS Timeline (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp TEXT,
                    Source TEXT,
                    Category TEXT,
                    Severity TEXT,
                    MitreTags TEXT,
                    UserOrHost TEXT,
                    Description TEXT
                );
                DROP INDEX IF EXISTS idx_events_eid;   -- the mark of version 1.0.0 (IsCurrent): it goes when the blocks are made anew, not before
                " + _events.CreateSql + _timeline.CreateSql + WatchOlderTables(schemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), whole) + $@"
                DROP TABLE IF EXISTS DataOrigin;
                " + MakeOrigin + $@"
                DROP TABLE IF EXISTS DataSet;
                CREATE TABLE DataSet (Id INTEGER NOT NULL);
                INSERT INTO DataSet VALUES ({BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8))});
                PRAGMA user_version = {Layout};
                PRAGMA schema_version = {schemaVersion};");
            return replaced;
        }

        // ───────────── where the rows come from ─────────────

        private const string MakeOrigin = "CREATE TABLE DataOrigin (CaseId TEXT NOT NULL, Missing TEXT NOT NULL);";
        private DataOrigin? _origin;

        /// <inheritdoc/>
        public DataOrigin? Origin => Volatile.Read(ref _origin);

        /// <inheritdoc/>
        public void KeepOrigin(DataOrigin origin) => Write(() =>
        {
            using var connection = OpenConnection();
            InTransaction(connection, () =>
            {
                // made by a build of this layout that did not keep the origin yet: one table more counts schema_version up, as an older version does (IsCurrent)
                if (!Exists(connection, "DataOrigin")) Execute(connection, MakeOrigin + " UPDATE OlderTables SET SchemaVersion = " + SchemaVersionNow);
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM DataOrigin; INSERT INTO DataOrigin VALUES ($case, $missing)";
                command.Parameters.AddWithValue("$case", origin.CaseId);
                command.Parameters.AddWithValue("$missing", origin.Missing);
                command.ExecuteNonQuery();
            });
            Volatile.Write(ref _origin, origin);
        });

        private static DataOrigin? StoredOrigin(SqliteConnection connection)
        {
            if (!Exists(connection, "DataOrigin")) return null;
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT CaseId, Missing FROM DataOrigin";
            using var reader = command.ExecuteReader();
            return reader.Read() ? new DataOrigin(reader.GetString(0), reader.GetString(1)) : null;
        }

        /// <summary>
        /// One change of the database: all of it or nothing. When the disk is full SQLite may have ended the transaction itself; ended once more, as SqliteTransaction does, its
        /// complaint about that would take the place of the reason.
        /// </summary>
        internal static void InTransaction(SqliteConnection connection, Action change)
        {
            Execute(connection, "BEGIN IMMEDIATE");
            try
            {
                change();
                Execute(connection, "COMMIT");
            }
            catch
            {
                if (raw.sqlite3_get_autocommit(connection.Handle) == 0) Execute(connection, "ROLLBACK");
                throw;
            }
        }

        private static long Number(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToInt64(command.ExecuteScalar());
        }

        internal static void Execute(SqliteConnection connection, string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <inheritdoc/>
        public string? WhyUnreadable(Exception error) => error switch
        {
            DatabaseKeyUnreadableException or DatabaseNewerException or DatabaseDamagedException => error.Message,
            InvalidDataException => error.Message,               // a block that cannot be unpacked, or a row that did not come out of it as it went in
            SqliteException { SqliteErrorCode: SqliteNotADatabase } => "fișierul bazei de lucru este deteriorat sau a fost scris cu altă cheie",
            SqliteException { SqliteErrorCode: SqliteCorrupt } or SqliteException { SqliteExtendedErrorCode: SqliteShortRead } => "fișierul bazei de lucru este deteriorat",
            _ => null,
        };

        /// <inheritdoc/>
        public void SetAsideUnreadable()
        {
            _files.EnterWriteLock();                             // nobody opens the old file, or begins a new one with the old key, between two steps
            try
            {
                lock (_keyLock) _cachedKey = null;
                var suffix = ".necitibil-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
                // The database first: a step that fails leaves files that are asked about again at the next start, never a new database next to an old key.
                foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm", _keyPath })
                    if (File.Exists(path)) MoveWhenFree(path, path + suffix);
                lock (_totalsLock) _totals = null;
            }
            finally { _files.ExitWriteLock(); }
        }

        private readonly ReaderWriterLockSlim _files = new();

        /// <summary>A read that is just ending still holds the file, and Windows does not rename it before that.</summary>
        private static void MoveWhenFree(string path, string to)
        {
            for (var tries = 0; ; tries++)
                try { File.Move(path, to); return; }
                catch (IOException) when (tries < 50 && File.Exists(path)) { Thread.Sleep(100); }
        }

        // sqlite3.h: SQLITE_ERROR (a table that is not there), SQLITE_BUSY, SQLITE_INTERRUPT, SQLITE_IOERR, SQLITE_CORRUPT, SQLITE_FULL, SQLITE_CANTOPEN, SQLITE_NOTADB (the answer to a wrong key), SQLITE_IOERR_SHORT_READ (a file that ends before its salt).
        private const int SqliteError = 1, SqliteBusy = 5, SqliteInterrupt = 9, SqliteIoError = 10, SqliteCorrupt = 11, SqliteFull = 13, SqliteCannotOpen = 14, SqliteNotADatabase = 26, SqliteShortRead = 522;

        internal WriteTurn Writing { get; } = new();
        private int _emptied;   // goes up when the database begins to be emptied and when that is done: odd = a reader may find no tables

        private void Write(Action write)
        {
            try { Writing.Write(write); }
            catch (SqliteException ex) when (DiskIsFull(ex, FreeOnDisk)) { throw new IOException(DiskFull, ex); }
            catch (Exception ex) when (IsDamage(ex)) { throw new DatabaseDamagedException(WhyUnreadable(ex)!, ex); }
        }

        /// <summary>What was read shows that the database itself is damaged. Every place that tells why something failed then has the Romanian sentence, not that of SQLite.</summary>
        private bool IsDamage(Exception error) => error is SqliteException or InvalidDataException && WhyUnreadable(error) is not null;

        private const string DiskFull = "nu mai este loc pe discul pe care se află baza de lucru; eliberați spațiu și încercați din nou";

        /// <summary>SQLite names a full disk when it cannot write a page. When it cannot make its small files beside the database it speaks only of an error, so the free space decides.</summary>
        internal static bool DiskIsFull(SqliteException error, Func<long?> free) => error.SqliteErrorCode == SqliteFull || (error.SqliteErrorCode is SqliteIoError or SqliteCannotOpen && free() < 1024 * 1024);

        /// <summary>The free bytes on the disk of the database; null when that cannot be read.</summary>
        private long? FreeOnDisk()
        {
            try { return new DriveInfo(Path.GetFullPath(_dbPath)).AvailableFreeSpace; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        public void ClearDatabase() => Write(() =>
        {
            using var connection = OpenEncryptedConnection(_dbPath);
            _ = LayoutOf(connection);                            // no more than that is read: a damaged database can be emptied
            Interlocked.Increment(ref _emptied);
            try
            {
                // The file becomes an empty database in one step, and small. Deleting its rows reads and writes every page: 25 s for a log of 150,000 events in the older layout.
                raw.sqlite3_db_config(connection.Handle, raw.SQLITE_DBCONFIG_RESET_DATABASE, 1, out _);
                try { Execute(connection, "VACUUM"); }
                finally { raw.sqlite3_db_config(connection.Handle, raw.SQLITE_DBCONFIG_RESET_DATABASE, 0, out _); }
                Volatile.Write(ref _origin, null);
                MakeTables(connection, whole: true);
            }
            finally { Interlocked.Increment(ref _emptied); }
            Interlocked.Exchange(ref _olderVersionReplaced, 0);
            lock (_totalsLock) _totals = new Totals(0, 0, []);
        });

        /// <summary>
        /// Compacts the database when more than half of it is empty pages and it is larger than 64 MB, which is so once: after the rows of an older version were all taken over. Meant for
        /// the background, after the pages have what they show. They can be read meanwhile, and an import or a case that wants to write ends it (the next start tries again).
        /// Returns the bytes given back to the disk; 0 when none were.
        /// </summary>
        public long CompactIfWasteful()
        {
            using var connection = OpenConnection();
            long pages = Number(connection, "PRAGMA page_count"), free = Number(connection, "PRAGMA freelist_count"), size = Number(connection, "PRAGMA page_size");
            if (pages == 0 || free * 2 < pages || pages * size < 64L * 1024 * 1024 || _events.OlderRowsLeft(connection) + _timeline.OlderRowsLeft(connection) > 0) return 0;
            Execute(connection, "PRAGMA busy_timeout = 0");   // another window writes: not now, instead of keeping the turn while it does
            raw.sqlite3_progress_handler(connection.Handle, 20, _ => Writing.Wanted ? 1 : 0, null);   // a few steps move a whole block of rows
            using var compact = connection.CreateCommand();
            (compact.CommandText, compact.CommandTimeout) = ("VACUUM", 1);
            long given = 0;
            Writing.WriteInBetween(() =>
            {
                try
                {
                    var before = Number(connection, "PRAGMA schema_version");
                    compact.ExecuteNonQuery();
                    // compacting counts it up, as an older version does (OlderVersionStored); that one may be in the middle of an import whose first part was taken over
                    Execute(connection, $"PRAGMA busy_timeout = 5000; UPDATE OlderTables SET SchemaVersion = {SchemaVersionNow} WHERE SchemaVersion = {before}");
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteInterrupt or SqliteBusy) { return; }
                // what was being read when it ended still uses the file as it was: the file gets smaller when that is over
                bool smaller;
                for (var tries = 0; !(smaller = WrittenBack(connection)) && tries < 200 && !Writing.Wanted; tries++) Thread.Sleep(50);
                if (smaller) given = (pages - Number(connection, "PRAGMA page_count")) * size;
            });
            return given;
        }

        /// <summary>Brings what SQLite wrote first beside the file (-wal) into the file, as far as nobody reads what it replaces; true when that was everything.</summary>
        private static bool WrittenBack(SqliteConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(PASSIVE)";
            using var reader = command.ExecuteReader();
            return reader.Read() && reader.GetInt64(0) == 0 && reader.GetInt64(1) == reader.GetInt64(2);   // busy, pages beside the file, pages of them in the file
        }

        public void SaveEvents(IEnumerable<ParsedEvent> events)
        {
            var saved = 0;
            var hosts = new HashSet<string>(StringComparer.Ordinal);
            Write(() => _events.Save(events.Select(ev =>
            {
                saved++;
                if (RowBlocks.ShortName(ev.MachineName) is { } host) hosts.Add(host);
                return new BlockRow(StoredTime.ToUtc(ev.TimeCreated).Ticks, ev.EventId, [ev.ProviderName, ev.Level, ev.MachineName], ev.Message,
                    [ev.XmlData, ev.OfficialDescription, ev.TacticalExample, ev.ReferenceUrl, ev.PotentialCriticality]);
            })));
            AddToTotals(saved, 0, hosts);
        }

        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts) => Write(() => StoreUndisturbed(() =>
        {
            using var connection = OpenConnection();
            
            var command = connection.CreateCommand();
            command.CommandText = @"
                INSERT INTO RegistryArtifacts (
                    HiveType, Category, KeyPath, ValueName, ValueData, SuspicionLevel
                ) VALUES (
                    $HiveType, $Category, $KeyPath, $ValueName, $ValueData, $SuspicionLevel
                )
            ";
            
            var pHiveType = command.Parameters.Add("$HiveType", SqliteType.Text);
            var pCategory = command.Parameters.Add("$Category", SqliteType.Text);
            var pKeyPath = command.Parameters.Add("$KeyPath", SqliteType.Text);
            var pValueName = command.Parameters.Add("$ValueName", SqliteType.Text);
            var pValueData = command.Parameters.Add("$ValueData", SqliteType.Text);
            var pSuspicionLevel = command.Parameters.Add("$SuspicionLevel", SqliteType.Text);
            
            var saved = 0;
            InTransaction(connection, () =>
            {
                if (!IsCurrent(connection)) throw new DataReplacedException();   // KeepOlderTables would take the rows that came meanwhile for its own
                foreach (var art in artifacts)
                {
                    saved++;
                    pHiveType.Value = art.HiveType ?? (object)DBNull.Value;
                    pCategory.Value = art.Category ?? (object)DBNull.Value;
                    pKeyPath.Value = art.KeyPath ?? (object)DBNull.Value;
                    pValueName.Value = art.ValueName ?? (object)DBNull.Value;
                    pValueData.Value = art.ValueData ?? (object)DBNull.Value;
                    pSuspicionLevel.Value = art.SuspicionLevel ?? (object)DBNull.Value;

                    command.ExecuteNonQuery();
                }
                KeepOlderTables(connection);
                KeepAsWhole(connection);
            });
            AddToTotals(0, saved, []);
        }));

        // What the database holds, as far as this process knows it without reading: from a clear on. Null = not known.
        private sealed record Totals(int Events, int RegistryValues, HashSet<string> Hosts);
        private readonly object _totalsLock = new();
        private Totals? _totals;

        /// <inheritdoc/>
        public DatabaseTotals? KnownTotals
        {
            get { lock (_totalsLock) return _totals is { } t ? new DatabaseTotals(t.Events, t.RegistryValues, t.Hosts.Count(BlockTable.Named)) : null; }
        }

        /// <inheritdoc/>
        public (long Events, long Timeline) RowsToTakeOver => (_events.Older, _timeline.Older);

        private void AddToTotals(int events, int registryValues, HashSet<string> hosts)
        {
            lock (_totalsLock)
            {
                if (_totals is not { } t) return;
                t.Hosts.UnionWith(hosts);
                _totals = t with { Events = t.Events + events, RegistryValues = t.RegistryValues + registryValues };
            }
        }

        /// <summary>
        /// A read that meets an emptied database (an import or a case that is opened while it runs, here or in another window of the application) starts again and gives what is there
        /// then, never an error or a mix.
        /// </summary>
        private T Read<T>(CancellationToken stop, Func<T> read)
        {
            for (var noTables = 0; ;)
            {
                stop.ThrowIfCancellationRequested();
                var emptied = Volatile.Read(ref _emptied);
                try { return read(); }
                catch (Exception ex) when (ex is DataReplacedException || (ex is not OperationCanceledException && ((emptied & 1) == 1 || Volatile.Read(ref _emptied) != emptied))) { }
                catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteError && ++noTables <= 5) { }   // emptied by another window, which makes the tables in its next step
                catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteInterrupt && stop.IsCancellationRequested) { throw new OperationCanceledException(ex.Message, ex, stop); }
                catch (SqliteException ex) when (DiskIsFull(ex, FreeOnDisk)) { throw new IOException(DiskFull, ex); }
                catch (Exception ex) when (IsDamage(ex)) { throw new DatabaseDamagedException(WhyUnreadable(ex)!, ex); }
            }
        }

        /// <summary>
        /// Runs a statement that stops inside SQLite as soon as it is not wanted any more: asked every thousand steps, so also one that has not begun when the request was
        /// replaced (sqlite3_interrupt reaches only a statement that runs).
        /// </summary>
        private T ReadSql<T>(CancellationToken stop, Func<SqliteConnection, T> read) => Read(stop, () =>
        {
            using var connection = OpenConnection();
            if (stop.CanBeCanceled) raw.sqlite3_progress_handler(connection.Handle, 1000, _ => stop.IsCancellationRequested ? 1 : 0, null);
            return read(connection);
        });

        /// <summary>The stored instant as the application's model carries it (local time); a time that was missing stays missing.</summary>
        private static DateTime Time(long utcTicks) => new DateTime(utcTicks, DateTimeKind.Utc) is { Year: > 1 } time ? time.ToLocalTime() : default;

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) =>
            GetEvents(limit, offset, search, profileName, targetEventIds, CancellationToken.None);

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds, CancellationToken stop) =>
            Read(stop, () => _events.Page(EventsFilter(search, targetEventIds), limit, offset, stop)).Select(row => new ParsedEvent
            {
                EventId = row.Number,
                TimeCreated = Time(row.Ticks),
                ProviderName = row.Few[0],
                Level = row.Few[1],
                MachineName = row.Few[2],
                Message = row.Text,
                XmlData = row.Shown[0],
                OfficialDescription = row.Shown[1],
                TacticalExample = row.Shown[2],
                ReferenceUrl = row.Shown[3],
                PotentialCriticality = row.Shown[4],
            }).ToList();

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => GetEventsCount(search, profileName, targetEventIds, CancellationToken.None);

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds, CancellationToken stop) =>
            Read(stop, () => _events.Count(EventsFilter(search, targetEventIds), stop));

        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => GetRegistryArtifacts(limit, offset, search, CancellationToken.None);

        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search, CancellationToken stop) => ReadSql(stop, connection =>
        {
            var list = new List<RegistryArtifact>();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM RegistryArtifacts" + RegistryWhere(command, search) + " ORDER BY Id LIMIT $limit OFFSET $offset";
            AddPage(command, limit, offset);
            
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new RegistryArtifact
                {
                    HiveType = reader.IsDBNull(reader.GetOrdinal("HiveType")) ? null : reader.GetString(reader.GetOrdinal("HiveType")),
                    Category = reader.IsDBNull(reader.GetOrdinal("Category")) ? null : reader.GetString(reader.GetOrdinal("Category")),
                    KeyPath = reader.IsDBNull(reader.GetOrdinal("KeyPath")) ? null : reader.GetString(reader.GetOrdinal("KeyPath")),
                    ValueName = reader.IsDBNull(reader.GetOrdinal("ValueName")) ? null : reader.GetString(reader.GetOrdinal("ValueName")),
                    ValueData = reader.IsDBNull(reader.GetOrdinal("ValueData")) ? null : reader.GetString(reader.GetOrdinal("ValueData")),
                    SuspicionLevel = reader.IsDBNull(reader.GetOrdinal("SuspicionLevel")) ? null : reader.GetString(reader.GetOrdinal("SuspicionLevel"))
                });
            }
            return list;
        });

        public int GetRegistryArtifactsCount(string search) => GetRegistryArtifactsCount(search, CancellationToken.None);

        public int GetRegistryArtifactsCount(string search, CancellationToken stop) => ReadSql(stop, connection =>
        {
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM RegistryArtifacts" + RegistryWhere(command, search);
            return Convert.ToInt32(command.ExecuteScalar());
        });

        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => GetTimeline(limit, offset, search, CancellationToken.None);

        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search, CancellationToken stop) =>
            Read(stop, () => _timeline.Page(TimelineFilter(search), limit, offset, stop)).Select(row => new TimelineItem
            {
                Timestamp = Time(row.Ticks),
                Source = row.Few[0] ?? string.Empty,
                Category = row.Few[1] ?? string.Empty,
                Severity = row.Few[2],
                MitreTags = row.Few[3],
                UserOrHost = row.Few[4] ?? string.Empty,
                Description = row.Text ?? string.Empty,
            }).ToList();

        public int GetTimelineCount(string search) => GetTimelineCount(search, CancellationToken.None);

        public int GetTimelineCount(string search, CancellationToken stop) => Read(stop, () => _timeline.Count(TimelineFilter(search), stop));

        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems) => Write(() => _timeline.Save(timelineItems.Select(item =>
            new BlockRow(StoredTime.ToUtc(item.Timestamp).Ticks, 0, [item.Source, item.Category, item.Severity, item.MitreTags, item.UserOrHost], item.Description, []))));

        public int GetUniqueHostsCount() => GetUniqueHostsCount(CancellationToken.None);

        public int GetUniqueHostsCount(CancellationToken stop) => Read(stop, () => _events.Different("MachineName", stop));

        // A negative LIMIT means "no limit" in SQLite: a page is never that.
        private static void AddPage(SqliteCommand command, int limit, int offset)
        {
            command.Parameters.AddWithValue("$limit", Math.Max(0, limit));
            command.Parameters.AddWithValue("$offset", Math.Max(0, offset));
        }

        /// <summary>The "[FILTER:LEVELS:..;EVENTIDS:..;TIMEFRAME:..]text" search of the event filters.</summary>
        private sealed record EventFilter(string Text, List<string>? Levels, List<int> EventIds, DateTime? MinUtc)
        {
            public static EventFilter Parse(string? search)
            {
                var text = search ?? string.Empty;
                List<string>? levels = null;
                var ids = new List<int>();
                DateTime? min = null;
                var end = text.StartsWith("[FILTER:", StringComparison.Ordinal) ? text.IndexOf(']') : -1;
                if (end > 8)
                {
                    foreach (var part in text.Substring(8, end - 8).Split(';'))
                    {
                        var kv = part.Split(':');
                        if (kv.Length != 2) continue;
                        var key = kv[0].ToUpperInvariant();
                        if (key == "LEVELS") levels = kv[1].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
                        else if (key == "EVENTIDS")
                            foreach (var id in kv[1].Split(','))
                            {
                                if (int.TryParse(id, out var parsed)) ids.Add(parsed);
                            }
                        else if (key == "TIMEFRAME")
                            min = kv[1] == "24H" ? DateTime.UtcNow.AddDays(-1) : kv[1] == "7D" ? DateTime.UtcNow.AddDays(-7) : null;
                    }
                    text = text.Substring(end + 1).Trim();
                }
                return new EventFilter(text, levels, ids, min);
            }
        }

        // the names one severity filter stands for: Windows level names in Events, the application's severity words in Timeline
        private static readonly Dictionary<string, string[]> EventLevelNames = new(StringComparer.OrdinalIgnoreCase)
        {
            // rows written before the invariant level (EventLevels) hold the name Windows showed, in English or Romanian
            ["Critical"] = ["Critical", "Critic"], ["High"] = ["Error", "Eroare", "High"], ["Medium"] = ["Warning", "Avertisment", "Avertizare"],
            ["Info"] = ["Information", "Info", "Informații", "Informaţii", "Informativ", "Informational"],
        };

        private static readonly Dictionary<string, string[]> TimelineSeverityNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Critical"] = ["Critical", "Critic"], ["High"] = ["High", "Error"], ["Medium"] = ["Medium", "Warning", "Avertizare"],
            ["Info"] = ["Info", "Information", "Informativ"],
        };

        /// <summary>The names the chosen severities stand for in a column; no severity chosen means no row, never all of them.</summary>
        private static List<string>? Severities(List<string>? levels, Dictionary<string, string[]> names) => levels?.SelectMany(l => names.TryGetValue(l, out var n) ? n : []).ToList();

        private static BlockFilter EventsFilter(string? search, List<int>? targetEventIds)
        {
            var filter = EventFilter.Parse(search);
            return new BlockFilter(string.IsNullOrWhiteSpace(filter.Text) ? null : filter.Text, Severities(filter.Levels, EventLevelNames), [.. targetEventIds ?? [], .. filter.EventIds],
                filter.MinUtc?.Ticks ?? 0);
        }

        private static BlockFilter TimelineFilter(string? search)
        {
            var filter = EventFilter.Parse(search);
            return new BlockFilter(string.IsNullOrWhiteSpace(filter.Text) ? null : filter.Text, Severities(filter.Levels, TimelineSeverityNames), [], filter.MinUtc?.Ticks ?? 0);
        }

        private static string RegistryWhere(SqliteCommand command, string? search)
        {
            string? category = null;
            var text = search;
            if (!string.IsNullOrWhiteSpace(search) && search.StartsWith("[CAT:", StringComparison.Ordinal))
            {
                var end = search.IndexOf(']');
                if (end > 5)
                {
                    category = search.Substring(5, end - 5);
                    text = search.Substring(end + 1).Trim();
                }
            }
            var where = " WHERE 1=1";
            if (!string.IsNullOrWhiteSpace(text))
            {
                // not LIKE: it knows only the capitals of A-Z, and _ and % would be wildcards there
                var typed = new LikePattern(text);
                command.Connection!.CreateFunction("holds", (string? path, string? name, string? data, string? category) => typed.Matches(path) || typed.Matches(name) || typed.Matches(data) || typed.Matches(category), isDeterministic: true);
                where += " AND holds(KeyPath, ValueName, ValueData, Category)";
            }
            if (!string.IsNullOrWhiteSpace(category))
            {
                where += " AND Category LIKE $category";
                command.Parameters.AddWithValue("$category", $"%{category}%");
            }
            return where;
        }

        private SqliteConnection OpenConnection()
        {
            var connection = OpenEncryptedConnection(_dbPath);
            try
            {
                bool current;
                using (connection.BeginTransaction(deferred: true)) current = IsCurrent(connection);   // all its questions about one state of the database
                if (!current) Update(connection);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The library reads the salt from the file when it is given the key. While the file is still empty every connection makes one of its own and the first that writes decides: to the others,
        /// opened at the same moment, the new database looks damaged (NOTADB), or half of its salt is there (short read). A connection opened after that reads the salt whole.
        /// </summary>
        private static SqliteConnection OpenWithKey(string path, byte[] key)
        {
            for (var tries = 1; ; tries++)
            {
                var connection = new SqliteConnection(CreateConnectionString(path));
                try
                {
                    connection.Open();
                    SetKey(connection, key);
                    _ = Number(connection, "SELECT count(*) FROM sqlite_master");
                    return connection;
                }
                catch (Exception ex)
                {
                    connection.Dispose();
                    if (tries == 3 || ex is not (SqliteException { SqliteErrorCode: SqliteNotADatabase } or SqliteException { SqliteExtendedErrorCode: SqliteShortRead })) throw;
                }
            }
        }

        private static string CreateConnectionString(string path) => new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        private readonly byte[]? _givenKey;
        private byte[]? _cachedKey;
        private readonly object _keyLock = new();

        /// <summary>The statements that give a connection its key. The database is written in the format of SQLCipher 4, so that one made before the change of library opens.</summary>
        internal static string KeyOf(byte[] key) => $"PRAGMA cipher = 'sqlcipher'; PRAGMA legacy = 4; PRAGMA key = \"x'{Convert.ToHexString(key).ToLowerInvariant()}'\";";

        private static void SetKey(SqliteConnection connection, byte[] key)
        {
            using var command = connection.CreateCommand();
            command.CommandText = KeyOf(key);
            using (var answers = command.ExecuteReader())
            {
                // the first answer is the name of the cipher; a library that cannot encrypt passes over the statement without an error and would write the database for anyone to read
                if (!answers.Read() || answers.GetValue(0) as string != "sqlcipher") throw new InvalidOperationException("biblioteca bazei de date din acest pachet nu poate cifra baza de lucru; instalați din nou aplicația");
                while (answers.NextResult()) { }       // a key that was not taken is told only here: closed before the last answer, the reader hides the error
            }
            command.CommandText = @"
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA temp_store = MEMORY;
                PRAGMA cache_size = -64000;
                PRAGMA busy_timeout = 5000;
            ";
            command.ExecuteNonQuery();
        }

        private byte[] GetOrCreateKey()
        {
            lock (_keyLock)
            {
                if (_givenKey != null) return _givenKey;
                if (_cachedKey != null) return _cachedKey;

                if (File.Exists(_keyPath)) return _cachedKey = ReadKey();

                var key = RandomNumberGenerator.GetBytes(KeyBytes);
                try
                {
                    var temporaryPath = _keyPath + ".tmp";
                    File.WriteAllText(temporaryPath, DpapiEncryptionService.Encrypt(Convert.ToBase64String(key)));
                    File.Move(temporaryPath, _keyPath, true);
                    _cachedKey = key;
                    return _cachedKey;
                }
                catch
                {
                    CryptographicOperations.ZeroMemory(key);
                    throw;
                }
            }
        }

        private const int KeyBytes = 32;

        /// <summary>The key of this Windows account. A short or empty key is refused: the library would take the text itself as the password.</summary>
        private byte[] ReadKey()
        {
            try
            {
                var key = Convert.FromBase64String(DpapiEncryptionService.Decrypt(File.ReadAllText(_keyPath)));
                if (key.Length == KeyBytes) return key;
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                throw new DatabaseKeyUnreadableException("cheia bazei de lucru nu poate fi citită cu acest cont Windows (parola contului a fost resetată de un administrator, profilul a fost mutat sau fișierul este deteriorat)", ex);
            }
            throw new DatabaseKeyUnreadableException("fișierul cu cheia bazei de lucru este gol sau deteriorat", null);
        }

        private void MigrateLegacyDatabase(string legacyDatabasePath)
        {
            var temporaryPath = _dbPath + ".migrating-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var connection = OpenEncryptedConnection(temporaryPath))
                {
                    CopyPlain(connection, legacyDatabasePath);
                    _ = Number(connection, "SELECT count(*) FROM sqlite_master");
                }

                File.Move(temporaryPath, _dbPath);
            }
            catch (Exception ex)
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                throw new InvalidOperationException("baza de lucru a versiunii vechi, fără cifrare, nu a putut fi copiată în cea cifrată și a rămas neatinsă: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.'), ex);
            }
        }

        /// <summary>Writes into this empty database what a database without a key holds: its tables with their rows, then its indexes, views and triggers.</summary>
        internal static void CopyPlain(SqliteConnection connection, string path)
        {
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "ATTACH DATABASE $path AS legacy KEY ''";
                command.Parameters.AddWithValue("$path", Path.GetFullPath(path));
                command.ExecuteNonQuery();
            }
            InTransaction(connection, () =>
            {
                var objects = new List<(string Type, string Name, string Sql)>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT type, name, sql FROM legacy.sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite~_%' ESCAPE '~' ORDER BY rowid";
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) objects.Add((reader.GetString(0), reader.GetString(1).Replace("\"", "\"\""), reader.GetString(2)));
                }
                foreach (var table in objects.Where(o => o.Type == "table")) Execute(connection, $"{table.Sql}; INSERT INTO main.\"{table.Name}\" SELECT * FROM legacy.\"{table.Name}\"");
                foreach (var other in objects.Where(o => o.Type != "table")) Execute(connection, other.Sql);
            });
            Execute(connection, "DETACH DATABASE legacy");
        }

        private SqliteConnection OpenEncryptedConnection(string path)
        {
            SqliteConnection connection;
            _files.EnterReadLock();
            try { connection = OpenWithKey(path, GetOrCreateKey()); }
            finally { _files.ExitReadLock(); }
            try
            {
                Opened?.Invoke(connection);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
    }

    /// <summary>The key of the working database exists but cannot be used by this account.</summary>
    public sealed class DatabaseKeyUnreadableException(string message, Exception? inner) : Exception(message, inner);

    /// <summary>A part of the working database can no longer be read. An IOException, as for a full disk: the callers that can go on without the database know that one.</summary>
    public sealed class DatabaseDamagedException(string message, Exception inner) : IOException(message, inner);

    /// <summary>The working database was written by a newer version of the application.</summary>
    public sealed class DatabaseNewerException(string message) : Exception(message);
}
