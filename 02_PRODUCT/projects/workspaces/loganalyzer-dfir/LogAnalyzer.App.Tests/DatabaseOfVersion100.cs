using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Microsoft.Data.Sqlite;

namespace LogAnalyzer.App.Tests
{
    /// <summary>
    /// The working database as version 1.0.0 wrote and read it: the members below are copied unchanged from DatabaseService at commit 6c3472d8d. The tests take from here what a
    /// search found then (one row per event, "LIKE" in SQLite) and databases to convert. Not to be edited: a change here would change what the new code is compared with.
    /// Only <paramref name="opened"/> was added: a test that asks for today's meaning of "holds the text" gives SQLite its own LIKE there.
    /// </summary>
    internal sealed class DatabaseOfVersion100(string directory, byte[] key, Action<SqliteConnection>? opened = null)
    {
        private SqliteConnection OpenConnection()
        {
            SQLitePCL.Batteries_V2.Init();
            Directory.CreateDirectory(directory);
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "LogAnalyzer.db"), Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
            connection.Open();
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
            opened?.Invoke(connection);
            return connection;
        }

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
            
            foreach (var ev in events)
            {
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
        }

        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds)
        {
            var list = new List<ParsedEvent>();
            using var connection = OpenConnection();
            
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
        }

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds)
        {
            using var connection = OpenConnection();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Events" + EventsWhere(command, search, targetEventIds);
            return Convert.ToInt32(command.ExecuteScalar());
        }

        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search)
        {
            var list = new List<TimelineItem>();
            using var connection = OpenConnection();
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
        }

        public int GetTimelineCount(string search)
        {
            using var connection = OpenConnection();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Timeline" + TimelineWhere(command, search);
            return Convert.ToInt32(command.ExecuteScalar());
        }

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

        public int GetUniqueHostsCount()
        {
            using var connection = OpenConnection();
            var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(DISTINCT MachineName) FROM Events";
            return Convert.ToInt32(command.ExecuteScalar());
        }

        private static void AddPage(SqliteCommand command, int limit, int offset)
        {
            command.Parameters.AddWithValue("$limit", Math.Max(0, limit));
            command.Parameters.AddWithValue("$offset", Math.Max(0, offset));
        }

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
    }
}
