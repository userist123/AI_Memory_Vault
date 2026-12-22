using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// The one way a database that comes from a station is opened: it may have been made to attack this program. Always on a working copy (never the stored
/// evidence). The file is opened for writing only so that SQLite can apply its -wal / -journal; SQL statements cannot change it (query_only).
/// </summary>
internal static class EvidenceSqlite
{
    /// <summary>Largest text, blob or row read; a longer one stops the read with an error.</summary>
    internal const int MaxValueBytes = 32 * 1024 * 1024;

    /// <summary>Time one connection may live before its statements are interrupted.</summary>
    internal static readonly TimeSpan MaxTime = TimeSpan.FromMinutes(10);

    public static SqliteConnection Open(string copy, TimeSpan? maxTime = null)
    {
        Batteries_V2.Init();
        var c = new SqliteConnection(SearchSqliteCopy.ConnectionString(copy));
        try
        {
            c.Open();
            c.EnableExtensions(false);
            raw.sqlite3_limit(c.Handle, raw.SQLITE_LIMIT_LENGTH, MaxValueBytes);
            var watch = Stopwatch.StartNew();
            var limit = maxTime ?? MaxTime;
            raw.sqlite3_progress_handler(c.Handle, 1000, _ => watch.Elapsed > limit ? 1 : 0, null);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA cell_size_check=ON; PRAGMA mmap_size=0; PRAGMA query_only=ON;";
            cmd.ExecuteNonQuery();
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Why the object with this name may not be read, or null when it is an ordinary table (or is absent). A view, a virtual table or a generated column
    /// would let the file decide which SQL runs, or what a read returns, under an expected name.
    /// </summary>
    public static string? Refusal(SqliteConnection c, string name)
    {
        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$n", name);
        cmd.CommandText = "SELECT type, substr(sql, 1, 64), rootpage FROM sqlite_master WHERE type IN ('table', 'view') AND name = $n COLLATE NOCASE";
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            if (r.GetString(0) == "view") return $"„{name}” este o vedere (VIEW), nu o tabelă reală";
            // SQLite writes "CREATE TABLE" itself for an ordinary table; anything else (virtual table, rewritten schema) is refused
            if (r.IsDBNull(1) || !r.GetString(1).StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) || r.IsDBNull(2) || r.GetInt64(2) <= 0)
                return $"„{name}” este o tabelă virtuală, nu o tabelă reală";
        }
        cmd.CommandText = "SELECT count(*) FROM pragma_table_xinfo($n) WHERE hidden IN (2, 3)";
        return cmd.ExecuteScalar() is long n && n > 0 ? $"tabela „{name}” are coloane calculate, pe care un istoric sau un index real nu le are" : null;
    }

    /// <summary>The Romanian sentence for a read stopped by one of the limits set here; null for any other SQLite error.</summary>
    public static string? LimitReached(SqliteException ex) => ex.SqliteErrorCode switch
    {
        raw.SQLITE_INTERRUPT => $"citirea a depășit limita de {MaxTime.TotalMinutes:0} minute și a fost oprită",
        raw.SQLITE_TOOBIG => $"baza conține o valoare mai mare de {MaxValueBytes / (1024 * 1024)} MB, care nu se citește",
        _ => null,
    };
}
