using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Parsers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Databases that come from a station are hostile files: only real tables are read, under limits.</summary>
public sealed class EvidenceSqliteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-evsql-" + Guid.NewGuid().ToString("N"));
    public EvidenceSqliteTests() { Directory.CreateDirectory(_dir); SQLitePCL.Batteries_V2.Init(); }
    public void Dispose() { SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    private sealed class Sink : IEventSink
    {
        public readonly List<TimelineEvent> Events = [];
        public void Add(TimelineEvent e) => Events.Add(e);
    }

    private string Db(string sql)
    {
        var p = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        using var c = new SqliteConnection($"Data Source={p};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
        return p;
    }

    private static (ParseResult Result, List<TimelineEvent> Events) Parse(IEvidenceParser parser, string path)
    {
        var sink = new Sink();
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = "s", StoredPath = path };
        return (parser.Parse(item, path, sink, default), sink.Events);
    }

    private const string Urls = "CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT);";
    private const string Visits = "CREATE TABLE visits(id INTEGER PRIMARY KEY, url INTEGER, visit_time INTEGER, from_visit INTEGER, transition INTEGER, visit_duration INTEGER);";
    private const string Rows = "INSERT INTO visits VALUES(1,1,13300000000000000,0,1,5);";

    [Theory]
    [InlineData("CREATE TABLE real_urls(id INTEGER, url TEXT, title TEXT); CREATE VIEW urls AS SELECT * FROM real_urls;", "vedere")]
    [InlineData("CREATE VIRTUAL TABLE urls USING fts5(id, url, title);", "virtuală")]
    [InlineData("CREATE TABLE urls(id INTEGER PRIMARY KEY, title TEXT, url TEXT GENERATED ALWAYS AS (hex(zeroblob(1000))) VIRTUAL);", "coloane calculate")]
    public void A_view_virtual_table_or_generated_column_under_an_expected_name_is_refused_and_said(string urls, string why)
    {
        var (r, events) = Parse(new BrowserHistoryParser(), Db(urls + Visits + Rows));
        Assert.Equal(EvidenceStatus.Failed, r.Status);
        Assert.Empty(events);
        Assert.Contains(why, Assert.Single(r.Gaps).Reason);
    }

    [Fact]
    public void An_optional_table_that_is_a_view_leaves_the_visits_and_is_a_gap()
    {
        var (r, events) = Parse(new BrowserHistoryParser(), Db(Urls + Visits + Rows + "INSERT INTO urls VALUES(1,'https://example.org/','x'); CREATE VIEW downloads AS SELECT 1 AS id;"));
        Assert.Equal("https://example.org/", Assert.Single(events).Fields["Url"]);
        Assert.Contains("vedere", Assert.Single(r.Gaps).Reason);
    }

    /// <summary>Every database read together with its -wal: SQLite leaves a damaged one out without a word, so the program says it (R30-5).</summary>
    [Fact]
    public void A_damaged_wal_is_said_for_every_database_of_a_station()
    {
        const string gather = "CREATE TABLE SystemIndex_GthrPth(Scope INTEGER, Parent INTEGER, Name TEXT); CREATE TABLE SystemIndex_Gthr(ScopeID INTEGER, DocumentID INTEGER, FileName TEXT, LastModified BLOB, SDID INTEGER);";
        foreach (var (parser, name, schema, last) in new (IEvidenceParser, string, string, string)[]
        {
            (new BrowserHistoryParser(), "History", Urls + Visits, "INSERT INTO urls VALUES(1,'https://example.org/','x');" + Rows),
            (new FirefoxHistoryParser(), "places.sqlite", "CREATE TABLE moz_places(id INTEGER PRIMARY KEY, url TEXT, title TEXT); CREATE TABLE moz_historyvisits(id INTEGER PRIMARY KEY, from_visit INTEGER, place_id INTEGER, visit_date INTEGER, visit_type INTEGER);",
                "INSERT INTO moz_places VALUES(1,'https://example.org/','x'); INSERT INTO moz_historyvisits VALUES(1,0,1,1700000000 * 1000000,1);"),
            (new WindowsSearchGatherParser(), "Windows-gather.db", gather, "INSERT INTO SystemIndex_GthrPth VALUES(1,0,'x');"),
        })
        {
            var live = Db(schema);
            using var c = new SqliteConnection($"Data Source={live};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; " + last;
            cmd.ExecuteNonQuery();
            foreach (var damaged in new[] { false, true })
            {
                var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName, name);
                foreach (var side in new[] { "", "-wal" })
                {
                    using var from = new FileStream(live + side, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var to = File.Create(copy + side);
                    from.CopyTo(to);
                }
                if (damaged) { var wal = File.ReadAllBytes(copy + "-wal"); wal[40] ^= 1; File.WriteAllBytes(copy + "-wal", wal); }
                var (r, _) = Parse(parser, copy);
                Assert.True(damaged == r.Gaps.Exists(g => g.Artifact == name + "-wal" && g.Reason.Contains("deteriorat")), $"{name}, deteriorat: {damaged}: {string.Join(" | ", r.Gaps.Select(g => g.Reason))}");
            }
        }
    }

    [Fact]
    public void Firefox_and_the_search_gather_database_refuse_a_view_too()
    {
        var (fx, _) = Parse(new FirefoxHistoryParser(), Db("CREATE TABLE moz_places(id INTEGER); CREATE VIEW moz_historyvisits AS SELECT 1 AS id;"));
        Assert.Equal(EvidenceStatus.Failed, fx.Status);
        Assert.Contains("vedere", Assert.Single(fx.Gaps).Reason);

        var (g, events) = Parse(new WindowsSearchGatherParser(), Db("CREATE TABLE SystemIndex_GthrPth(Scope INTEGER, Parent INTEGER, Name TEXT); CREATE VIEW SystemIndex_Gthr AS SELECT 1 AS ScopeID;"));
        Assert.Equal(EvidenceStatus.Failed, g.Status);
        Assert.Empty(events);
        Assert.Contains(g.Gaps, x => x.Reason.Contains("vedere"));
    }

    [Fact]
    public void The_connection_cannot_write_trusts_no_schema_and_refuses_an_unknown_function()
    {
        var p = Db("CREATE TABLE t(x INTEGER); INSERT INTO t VALUES(1);");
        using var c = EvidenceSqlite.Open(p);
        using var cmd = c.CreateCommand();
        long Pragma(string n) { cmd.CommandText = "PRAGMA " + n; return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture); }
        Assert.Equal((0L, 1L, 0L, 1L), (Pragma("trusted_schema"), Pragma("cell_size_check"), Pragma("mmap_size"), Pragma("query_only")));
        cmd.CommandText = "DELETE FROM t";
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

        // a function the program registered is not callable from the file's own schema
        bool called = false;
        var q = Db("CREATE TABLE t(x INTEGER); INSERT INTO t VALUES(1);");
        using (var w = new SqliteConnection($"Data Source={q};Pooling=False"))
        {
            w.Open();
            w.CreateFunction("spy", (long v) => v, isDeterministic: true);
            using var make = w.CreateCommand();
            make.CommandText = "ALTER TABLE t ADD COLUMN y INTEGER GENERATED ALWAYS AS (spy(x)) VIRTUAL";
            make.ExecuteNonQuery();
        }
        using var hostile = EvidenceSqlite.Open(q);
        hostile.CreateFunction("spy", (long v) => { called = true; return v; }, isDeterministic: true);
        using var read = hostile.CreateCommand();
        read.CommandText = "SELECT y FROM t";
        Assert.Throws<SqliteException>(() => read.ExecuteScalar());
        Assert.False(called);
    }

    [Fact]
    public void A_statement_past_the_time_limit_and_a_value_past_the_length_limit_stop_with_a_Romanian_reason()
    {
        var p = Db("CREATE TABLE t(x INTEGER);");
        using var slow = EvidenceSqlite.Open(p, TimeSpan.Zero);
        using var cmd = slow.CreateCommand();
        cmd.CommandText = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n) SELECT count(*) FROM n";
        Assert.Contains("minute", EvidenceSqlite.LimitReached(Assert.Throws<SqliteException>(() => cmd.ExecuteScalar()))!);

        var (r, _) = Parse(new BrowserHistoryParser(), Db(Urls + Visits + Rows + $"INSERT INTO urls VALUES(1, CAST(zeroblob({EvidenceSqlite.MaxValueBytes + 1}) AS TEXT), 'x');"));
        Assert.Equal(EvidenceStatus.Failed, r.Status);
        Assert.Contains("MB", Assert.Single(r.Gaps).Reason);
    }

    [Fact]
    public void A_damaged_file_still_fails_and_is_not_read_as_empty()
    {
        var p = Path.Combine(_dir, "bad");
        File.WriteAllBytes(p, [.. "SQLite format 3\0"u8, .. new byte[4000]]);
        foreach (IEvidenceParser parser in new IEvidenceParser[] { new BrowserHistoryParser(), new FirefoxHistoryParser(), new WindowsSearchGatherParser() })
        {
            var (r, events) = Parse(parser, p);
            Assert.Equal(EvidenceStatus.Failed, r.Status);
            Assert.Empty(events);
        }
    }
}
