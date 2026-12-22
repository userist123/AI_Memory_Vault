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
    public class DatabaseService : IDatabaseService
    {
        private readonly string _dbPath;
        private readonly string _keyPath;
        private readonly string _connectionString;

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

            if (!File.Exists(_dbPath) && !string.IsNullOrWhiteSpace(legacyDatabasePath) && File.Exists(legacyDatabasePath))
            {
                MigrateLegacyDatabase(legacyDatabasePath);
            }
        }

        /// <summary>Test seam: the database key is given, not read through DPAPI, so the queries can be exercised outside Windows.</summary>
        internal DatabaseService(string databaseDirectory, byte[] key) : this(databaseDirectory) => _givenKey = key;

        public void InitializeDatabase()
        {
            using var connection = OpenConnection();
            
            var command = connection.CreateCommand();
            command.CommandText = @"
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
                CREATE INDEX IF NOT EXISTS idx_events_eid ON Events(EventId);
                CREATE INDEX IF NOT EXISTS idx_events_time ON Events(TimeCreated);
                CREATE INDEX IF NOT EXISTS idx_reg_key ON RegistryArtifacts(KeyPath);
                CREATE INDEX IF NOT EXISTS idx_timeline_time ON Timeline(Timestamp);
                CREATE INDEX IF NOT EXISTS idx_events_machine ON Events(MachineName);
            ";
            command.ExecuteNonQuery();
            NormalizeStoredTimes(connection, "Events", "TimeCreated");
            NormalizeStoredTimes(connection, "Timeline", "Timestamp");
        }

        /// <summary>
        /// Rewrites times stored by an older version (local time with an offset) as UTC, so ordering and time filters compare instants. The instant of
        /// each row is unchanged; a value that is not a date is left as it is. Table and column names are the two constants above, never input.
        /// </summary>
        private static void NormalizeStoredTimes(SqliteConnection connection, string table, string column)
        {
            using var transaction = connection.BeginTransaction();
            var changes = new List<(long Id, string Value)>();
            long lastId = 0;
            while (true)
            {
                changes.Clear();
                var read = 0;
                using (var select = connection.CreateCommand())
                {
                    select.Transaction = transaction;
                    select.CommandText = $"SELECT Id, {column} FROM {table} WHERE Id > $last AND {column} NOT LIKE '%Z' ORDER BY Id LIMIT 5000";
                    select.Parameters.AddWithValue("$last", lastId);
                    using var reader = select.ExecuteReader();
                    while (reader.Read())
                    {
                        read++;
                        lastId = reader.GetInt64(0);
                        if (reader.IsDBNull(1)) continue;
                        var stored = reader.GetString(1);
                        var time = StoredTime.Read(stored);
                        if (time != default || stored.StartsWith("0001-01-01", StringComparison.Ordinal)) changes.Add((lastId, StoredTime.Write(time)));
                    }
                }
                if (read == 0) break;
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = $"UPDATE {table} SET {column} = $value WHERE Id = $id";
                var pValue = update.Parameters.Add("$value", SqliteType.Text);
                var pId = update.Parameters.Add("$id", SqliteType.Integer);
                foreach (var (id, value) in changes)
                {
                    pValue.Value = value;
                    pId.Value = id;
                    update.ExecuteNonQuery();
                }
            }
            transaction.Commit();
        }

        /// <inheritdoc/>
        public string? WhyUnreadable(Exception error) => error switch
        {
            DatabaseKeyUnreadableException => error.Message,
            SqliteException { SqliteErrorCode: SqliteNotADatabase } => "fișierul bazei de lucru este deteriorat sau a fost scris cu altă cheie",
            SqliteException { SqliteErrorCode: SqliteCorrupt } => "fișierul bazei de lucru este deteriorat",
            _ => null,
        };

        /// <inheritdoc/>
        public void SetAsideUnreadable()
        {
            lock (_keyLock) _cachedKey = null;
            var suffix = ".necitibil-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
            // The database first: a step that fails leaves files that are asked about again at the next start, never a new database next to an old key.
            foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm", _keyPath })
                if (File.Exists(path)) File.Move(path, path + suffix);
        }

        // sqlite3.h: SQLITE_INTERRUPT, SQLITE_CORRUPT, SQLITE_NOTADB (what SQLCipher answers to a wrong key).
        private const int SqliteInterrupt = 9, SqliteCorrupt = 11, SqliteNotADatabase = 26;

        public void ClearDatabase()
        {
            using var connection = OpenConnection();
            var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Events; DELETE FROM RegistryArtifacts; DELETE FROM Timeline;";
            command.ExecuteNonQuery();
            // give the freed pages back to the disk (senior review 2026-10-11: a cleared database stayed ~990 MB, 98.5 % empty pages)
            command.CommandText = "VACUUM;";
            command.ExecuteNonQuery();
            lock (_totalsLock) _totals = new Totals(0, 0, []);
        }

        /// <summary>
        /// Compacts the database when more than half of it is empty pages and it is larger than 64 MB. Meant to run in the background after start-up;
        /// returns the bytes given back to the disk (0 when nothing was done).
        /// </summary>
        public long CompactIfWasteful()
        {
            using var connection = OpenConnection();
            long Pragma(string name) { using var c = connection.CreateCommand(); c.CommandText = "PRAGMA " + name + ";"; return Convert.ToInt64(c.ExecuteScalar()); }
            long pages = Pragma("page_count"), free = Pragma("freelist_count"), size = Pragma("page_size");
            if (pages == 0 || free * 2 < pages || pages * size < 64L * 1024 * 1024) return 0;
            using (var v = connection.CreateCommand()) { v.CommandText = "VACUUM;"; v.ExecuteNonQuery(); }
            return free * size;
        }

        public void SaveEvents(IEnumerable<ParsedEvent> events)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = @"
                INSERT INTO Events (
                    EventId, TimeCreated, ProviderName, Level, MachineName, Message, XmlData,
                    OfficialDescription, TacticalExample, ReferenceUrl, PotentialCriticality
                ) VALUES (
                    $EventId, $TimeCreated, $ProviderName, $Level, $MachineName, $Message, $XmlData,
                    $OfficialDescription, $TacticalExample, $ReferenceUrl, $PotentialCriticality
                )
            ";
            
            var pEventId = command.Parameters.Add("$EventId", SqliteType.Integer);
            var pTimeCreated = command.Parameters.Add("$TimeCreated", SqliteType.Text);
            var pProviderName = command.Parameters.Add("$ProviderName", SqliteType.Text);
            var pLevel = command.Parameters.Add("$Level", SqliteType.Text);
            var pMachineName = command.Parameters.Add("$MachineName", SqliteType.Text);
            var pMessage = command.Parameters.Add("$Message", SqliteType.Text);
            var pXmlData = command.Parameters.Add("$XmlData", SqliteType.Text);
            var pOfficialDescription = command.Parameters.Add("$OfficialDescription", SqliteType.Text);
            var pTacticalExample = command.Parameters.Add("$TacticalExample", SqliteType.Text);
            var pReferenceUrl = command.Parameters.Add("$ReferenceUrl", SqliteType.Text);
            var pPotentialCriticality = command.Parameters.Add("$PotentialCriticality", SqliteType.Text);
            
            var saved = 0;
            var hosts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ev in events)
            {
                saved++;
                if (ev.MachineName is { } host) hosts.Add(host);
                pEventId.Value = ev.EventId;
                pTimeCreated.Value = StoredTime.Write(ev.TimeCreated);
                pProviderName.Value = ev.ProviderName ?? (object)DBNull.Value;
                pLevel.Value = ev.Level ?? (object)DBNull.Value;
                pMachineName.Value = ev.MachineName ?? (object)DBNull.Value;
                pMessage.Value = ev.Message ?? (object)DBNull.Value;
                pXmlData.Value = ev.XmlData ?? (object)DBNull.Value;
                pOfficialDescription.Value = ev.OfficialDescription ?? (object)DBNull.Value;
                pTacticalExample.Value = ev.TacticalExample ?? (object)DBNull.Value;
                pReferenceUrl.Value = ev.ReferenceUrl ?? (object)DBNull.Value;
                pPotentialCriticality.Value = ev.PotentialCriticality ?? (object)DBNull.Value;
                
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            AddToTotals(saved, 0, hosts);
        }

        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            
            var command = connection.CreateCommand();
            command.Transaction = transaction;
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
            transaction.Commit();
            AddToTotals(0, saved, []);
        }

        // What the database holds, as far as this process knows it without reading: from a clear on, or from the first count. Null = not known.
        private sealed record Totals(int Events, int RegistryValues, HashSet<string> Hosts);
        private readonly object _totalsLock = new();
        private Totals? _totals;

        /// <inheritdoc/>
        public DatabaseTotals? KnownTotals
        {
            get { lock (_totalsLock) return _totals is { } t ? new DatabaseTotals(t.Events, t.RegistryValues, t.Hosts.Count) : null; }
        }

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
        /// Runs a read that stops inside SQLite as soon as it is not wanted any more: asked every thousand steps of the statement, so also one that has not begun when the
        /// request was replaced (sqlite3_interrupt reaches only a statement that runs).
        /// </summary>
        private T Read<T>(CancellationToken stop, Func<SqliteConnection, T> read)
        {
            stop.ThrowIfCancellationRequested();
            using var connection = OpenConnection();
            if (stop.CanBeCanceled) raw.sqlite3_progress_handler(connection.Handle, 1000, _ => stop.IsCancellationRequested ? 1 : 0, null);
            try { return read(connection); }
            catch (SqliteException ex) when (ex.SqliteErrorCode == SqliteInterrupt && stop.IsCancellationRequested) { throw new OperationCanceledException(ex.Message, ex, stop); }
        }

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) =>
            GetEvents(limit, offset, search, profileName, targetEventIds, CancellationToken.None);

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds, CancellationToken stop) => Read(stop, connection =>
        {
            var list = new List<ParsedEvent>();
            var command = connection.CreateCommand();
            var where = EventsWhere(command, search, targetEventIds);
            command.CommandText = "SELECT * FROM Events" + where + " ORDER BY TimeCreated DESC, Id DESC LIMIT $limit OFFSET $offset";
            AddPage(command, limit, offset);
            
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var time = StoredTime.Read(reader.GetString(reader.GetOrdinal("TimeCreated")));
                list.Add(new ParsedEvent
                {
                    EventId = reader.GetInt32(reader.GetOrdinal("EventId")),
                    TimeCreated = time,
                    ProviderName = reader.IsDBNull(reader.GetOrdinal("ProviderName")) ? null : reader.GetString(reader.GetOrdinal("ProviderName")),
                    Level = reader.IsDBNull(reader.GetOrdinal("Level")) ? null : reader.GetString(reader.GetOrdinal("Level")),
                    MachineName = reader.IsDBNull(reader.GetOrdinal("MachineName")) ? null : reader.GetString(reader.GetOrdinal("MachineName")),
                    Message = reader.IsDBNull(reader.GetOrdinal("Message")) ? null : reader.GetString(reader.GetOrdinal("Message")),
                    XmlData = reader.IsDBNull(reader.GetOrdinal("XmlData")) ? null : reader.GetString(reader.GetOrdinal("XmlData")),
                    OfficialDescription = reader.IsDBNull(reader.GetOrdinal("OfficialDescription")) ? null : reader.GetString(reader.GetOrdinal("OfficialDescription")),
                    TacticalExample = reader.IsDBNull(reader.GetOrdinal("TacticalExample")) ? null : reader.GetString(reader.GetOrdinal("TacticalExample")),
                    ReferenceUrl = reader.IsDBNull(reader.GetOrdinal("ReferenceUrl")) ? null : reader.GetString(reader.GetOrdinal("ReferenceUrl")),
                    PotentialCriticality = reader.IsDBNull(reader.GetOrdinal("PotentialCriticality")) ? null : reader.GetString(reader.GetOrdinal("PotentialCriticality"))
                });
            }
            return list;
        });

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => GetEventsCount(search, profileName, targetEventIds, CancellationToken.None);

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds, CancellationToken stop) => Read(stop, connection =>
        {
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Events" + EventsWhere(command, search, targetEventIds);
            return Convert.ToInt32(command.ExecuteScalar());
        });

        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => GetRegistryArtifacts(limit, offset, search, CancellationToken.None);

        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search, CancellationToken stop) => Read(stop, connection =>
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

        public int GetRegistryArtifactsCount(string search, CancellationToken stop) => Read(stop, connection =>
        {
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM RegistryArtifacts" + RegistryWhere(command, search);
            return Convert.ToInt32(command.ExecuteScalar());
        });

        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => GetTimeline(limit, offset, search, CancellationToken.None);

        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search, CancellationToken stop) => Read(stop, connection =>
        {
            var list = new List<TimelineItem>();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM Timeline" + TimelineWhere(command, search) + " ORDER BY Timestamp DESC, Id DESC LIMIT $limit OFFSET $offset";
            AddPage(command, limit, offset);
            
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var time = StoredTime.Read(reader.GetString(reader.GetOrdinal("Timestamp")));
                list.Add(new TimelineItem
                {
                    Timestamp = time,
                    Source = reader.GetString(reader.GetOrdinal("Source")),
                    Category = reader.GetString(reader.GetOrdinal("Category")),
                    Severity = reader.IsDBNull(reader.GetOrdinal("Severity")) ? null : reader.GetString(reader.GetOrdinal("Severity")),
                    MitreTags = reader.IsDBNull(reader.GetOrdinal("MitreTags")) ? null : reader.GetString(reader.GetOrdinal("MitreTags")),
                    UserOrHost = reader.GetString(reader.GetOrdinal("UserOrHost")),
                    Description = reader.GetString(reader.GetOrdinal("Description"))
                });
            }
            return list;
        });

        public int GetTimelineCount(string search) => GetTimelineCount(search, CancellationToken.None);

        public int GetTimelineCount(string search, CancellationToken stop) => Read(stop, connection =>
        {
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Timeline" + TimelineWhere(command, search);
            return Convert.ToInt32(command.ExecuteScalar());
        });

        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems)
        {
            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = @"
                INSERT INTO Timeline (
                    Timestamp, Source, Category, Severity, MitreTags, UserOrHost, Description
                ) VALUES (
                    $Timestamp, $Source, $Category, $Severity, $MitreTags, $UserOrHost, $Description
                )
            ";
            
            var pTimestamp = command.Parameters.Add("$Timestamp", SqliteType.Text);
            var pSource = command.Parameters.Add("$Source", SqliteType.Text);
            var pCategory = command.Parameters.Add("$Category", SqliteType.Text);
            var pSeverity = command.Parameters.Add("$Severity", SqliteType.Text);
            var pMitreTags = command.Parameters.Add("$MitreTags", SqliteType.Text);
            var pUserOrHost = command.Parameters.Add("$UserOrHost", SqliteType.Text);
            var pDescription = command.Parameters.Add("$Description", SqliteType.Text);
            
            foreach (var item in timelineItems)
            {
                pTimestamp.Value = StoredTime.Write(item.Timestamp);
                pSource.Value = item.Source;
                pCategory.Value = item.Category;
                pSeverity.Value = item.Severity ?? (object)DBNull.Value;
                pMitreTags.Value = item.MitreTags ?? (object)DBNull.Value;
                pUserOrHost.Value = item.UserOrHost;
                pDescription.Value = item.Description;
                
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }

        public int GetUniqueHostsCount() => GetUniqueHostsCount(CancellationToken.None);

        public int GetUniqueHostsCount(CancellationToken stop) => Read(stop, connection =>
        {
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(DISTINCT MachineName) FROM Events";
            return Convert.ToInt32(command.ExecuteScalar());
        });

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

        /// <summary>" AND column IN (...)" for the chosen severities; no severity chosen means no row, never all of them.</summary>
        private static string SeverityClause(SqliteCommand command, string column, List<string>? levels, Dictionary<string, string[]> names)
        {
            if (levels is null) return "";
            var parameters = new List<string>();
            foreach (var value in levels.SelectMany(l => names.TryGetValue(l, out var n) ? n : []))
            {
                var name = "$level" + parameters.Count;
                command.Parameters.AddWithValue(name, value);
                parameters.Add(name);
            }
            return parameters.Count == 0 ? " AND 0" : $" AND {column} IN ({string.Join(",", parameters)})";
        }

        private static string EventsWhere(SqliteCommand command, string? search, List<int>? targetEventIds)
        {
            var filter = EventFilter.Parse(search);
            var where = " WHERE 1=1";
            if (!string.IsNullOrWhiteSpace(filter.Text))
            {
                where += " AND (EventId LIKE $search OR Message LIKE $search OR ProviderName LIKE $search OR MachineName LIKE $search)";
                command.Parameters.AddWithValue("$search", $"%{filter.Text}%");
            }
            var ids = (targetEventIds ?? []).Concat(filter.EventIds).ToList();
            if (ids.Count > 0) where += $" AND EventId IN ({string.Join(",", ids)})";   // integers only
            where += SeverityClause(command, "Level", filter.Levels, EventLevelNames);
            if (filter.MinUtc is { } min)
            {
                where += " AND TimeCreated >= $minTime";
                command.Parameters.AddWithValue("$minTime", StoredTime.Write(min));
            }
            return where;
        }

        private static string TimelineWhere(SqliteCommand command, string? search)
        {
            var filter = EventFilter.Parse(search);
            var where = " WHERE 1=1";
            if (!string.IsNullOrWhiteSpace(filter.Text))
            {
                where += " AND (Category LIKE $search OR Description LIKE $search OR UserOrHost LIKE $search)";
                command.Parameters.AddWithValue("$search", $"%{filter.Text}%");
            }
            where += SeverityClause(command, "Severity", filter.Levels, TimelineSeverityNames);
            if (filter.MinUtc is { } min)
            {
                where += " AND Timestamp >= $minTime";
                command.Parameters.AddWithValue("$minTime", StoredTime.Write(min));
            }
            return where;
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
                where += " AND (KeyPath LIKE $search OR ValueName LIKE $search OR ValueData LIKE $search OR Category LIKE $search)";
                command.Parameters.AddWithValue("$search", $"%{text}%");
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
            return OpenEncryptedConnection(_dbPath);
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

        private void ApplyKey(SqliteConnection connection)
        {
            var key = GetOrCreateKey();
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = $@"
                    PRAGMA key = ""x'{Convert.ToHexString(key).ToLowerInvariant()}'"";
                    PRAGMA journal_mode = WAL;
                    PRAGMA synchronous = NORMAL;
                    PRAGMA temp_store = MEMORY;
                    PRAGMA cache_size = -64000;
                    PRAGMA busy_timeout = 5000;
                    SELECT count(*) FROM sqlite_master;
                ";
                command.ExecuteScalar();
            }
            finally
            {
                // We do not zero memory if cached for session lifetime
            }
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

        /// <summary>The key of this Windows account. A short or empty key is refused: SQLCipher would take the text itself as the password.</summary>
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
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "ATTACH DATABASE $legacyPath AS legacy KEY '';";
                    command.Parameters.AddWithValue("$legacyPath", Path.GetFullPath(legacyDatabasePath));
                    command.ExecuteNonQuery();
                    command.Parameters.Clear();
                    command.CommandText = "SELECT sqlcipher_export('main', 'legacy');";
                    command.ExecuteNonQuery();
                    command.CommandText = "DETACH DATABASE legacy;";
                    command.ExecuteNonQuery();
                    command.CommandText = "SELECT count(*) FROM sqlite_master;";
                    command.ExecuteScalar();
                }

                File.Move(temporaryPath, _dbPath);
            }
            catch (Exception ex)
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                throw new InvalidOperationException("The existing database could not be migrated. The original database was left unchanged.", ex);
            }
        }

        private SqliteConnection OpenEncryptedConnection(string path)
        {
            var connection = new SqliteConnection(CreateConnectionString(path));
            connection.Open();
            try
            {
                ApplyKey(connection);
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
}
