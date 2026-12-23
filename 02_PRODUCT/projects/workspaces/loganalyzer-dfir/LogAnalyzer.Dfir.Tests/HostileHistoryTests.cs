using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// A browser history or a search index prepared on the examined station against the analyst's computer: it deletes no file, does not fill the memory or the disk,
/// does not block the analysis, and what was not read is said.
/// </summary>
public sealed class HostileHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-hostile-" + Guid.NewGuid().ToString("N"));
    private readonly IDisposable _work;

    public HostileHistoryTests()
    {
        Directory.CreateDirectory(_dir);
        SQLitePCL.Batteries_V2.Init();
        _work = WorkFolders.UseUserWorkRoot(Path.Combine(_dir, "work"));
    }

    public void Dispose()
    {
        _work.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    // ---- the two browsers ----

    private const string Chromium = "History", Firefox = "places.sqlite";
    private static IEvidenceParser ParserOf(string file, int? maxRows = null) => file == Chromium
        ? maxRows is { } a ? new BrowserHistoryParser(a) : new BrowserHistoryParser()
        : maxRows is { } b ? new FirefoxHistoryParser(b) : new FirefoxHistoryParser();

    private const string ChromiumSchema = """
        CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT);
        CREATE TABLE visits(id INTEGER PRIMARY KEY, url INTEGER, visit_time INTEGER, from_visit INTEGER, transition INTEGER, visit_duration INTEGER);
        CREATE TABLE downloads(id INTEGER PRIMARY KEY, target_path TEXT, start_time INTEGER, end_time INTEGER, received_bytes INTEGER, total_bytes INTEGER, state INTEGER, tab_url TEXT, referrer TEXT);
        CREATE TABLE downloads_url_chains(id INTEGER, chain_index INTEGER, url TEXT, PRIMARY KEY(id, chain_index));
        """;
    private const string FirefoxSchema = """
        CREATE TABLE moz_places(id INTEGER PRIMARY KEY, url TEXT, title TEXT);
        CREATE TABLE moz_historyvisits(id INTEGER PRIMARY KEY, from_visit INTEGER, place_id INTEGER, visit_date INTEGER, visit_type INTEGER);
        CREATE TABLE moz_anno_attributes(id INTEGER PRIMARY KEY, name TEXT);
        CREATE TABLE moz_annos(id INTEGER PRIMARY KEY, place_id INTEGER, anno_attribute_id INTEGER, content TEXT, dateAdded INTEGER);
        INSERT INTO moz_anno_attributes VALUES (1, 'downloads/destinationFileURI'), (2, 'downloads/metaData');
        """;
    private const long Chrome2026 = 13_400_000_000_000_000, Unix2026 = 1_780_000_000_000_000;

    private static string Address(string file, string sqlText, string title = "'t'") => $"INSERT INTO {(file == Chromium ? "urls" : "moz_places")} VALUES (1, {sqlText}, {title});";
    /// <summary>Visits from..to of the address 1, one second apart.</summary>
    private static string Visits(string file, int from, int to) => file == Chromium
        ? $"WITH RECURSIVE n(i) AS (SELECT {from} UNION ALL SELECT i + 1 FROM n WHERE i < {to}) INSERT INTO visits SELECT i, 1, {Chrome2026} + i * 1000000, 0, 1, 5 FROM n;"
        : $"WITH RECURSIVE n(i) AS (SELECT {from} UNION ALL SELECT i + 1 FROM n WHERE i < {to}) INSERT INTO moz_historyvisits SELECT i, 0, 1, {Unix2026} + i * 1000000, 1 FROM n;";

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static SqliteConnection Connect(string path)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    private string Make(string file, string sql, string folder = "ev")
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName, file);
        using (var c = Connect(path)) Exec(c, (file == Chromium ? ChromiumSchema : file == Firefox ? FirefoxSchema : "") + sql);
        return path;
    }

    private static (ParseResult Result, List<TimelineEvent> Events) Parse(IEvidenceParser parser, string path)
    {
        var sink = new ListSink();
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = "s", StoredPath = path };
        return (parser.Parse(item, path, sink, default), sink.Events);
    }

    // ---- B1: the journal ----

    private static readonly byte[] Magic = [0xd9, 0xd5, 0x05, 0xf9, 0x20, 0xa1, 0x63, 0xd7];

    /// <summary>A rollback journal without old pages: the size the database had, and the name of a super-journal at its end.</summary>
    private static byte[] Journal(uint pages, string? names)
    {
        var head = new byte[512];
        Magic.CopyTo(head, 0);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(16), pages);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(20), 512);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(24), 4096);
        if (names is null) return head;
        var name = Encoding.UTF8.GetBytes(names);
        var tail = new byte[4 + name.Length + 16];
        BinaryPrimitives.WriteUInt32BigEndian(tail, 0x4000_0000 / 4096 + 1);
        name.CopyTo(tail, 4);
        BinaryPrimitives.WriteUInt32BigEndian(tail.AsSpan(4 + name.Length), (uint)name.Length);
        BinaryPrimitives.WriteUInt32BigEndian(tail.AsSpan(8 + name.Length), (uint)name.Sum(b => b));
        Magic.CopyTo(tail, 12 + name.Length);
        return [.. head, .. tail];
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void A_journal_that_names_another_file_is_not_applied_and_that_file_is_not_deleted(string file)
    {
        var victim = Path.Combine(_dir, "registru-sigilat.jsonl");
        File.WriteAllText(victim, "sigilat");
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 1));
        var journal = Journal((uint)(new FileInfo(path).Length / 4096), victim);
        File.WriteAllBytes(path + "-journal", journal);

        var (r, events) = Parse(ParserOf(file), path);

        Assert.True(File.Exists(victim), "the file named by the journal of the station was deleted");
        Assert.Equal("https://example.org/", Assert.Single(events).Fields["Url"]);
        Assert.Equal(EvidenceStatus.Partial, r.Status);
        var gap = Assert.Single(r.Gaps);
        Assert.Equal(file + "-journal", gap.Artifact);
        Assert.Contains("numele altui fișier", gap.Reason);
        Assert.Contains("scrieri neterminate pot lipsi", gap.Impact);
        Assert.Equal(journal, File.ReadAllBytes(path + "-journal"));   // it stays in the case as it was taken

        // whoever makes the copy, the opening itself refuses such a journal
        Assert.Contains("numele altui fișier", Assert.Throws<InvalidDataException>(() => EvidenceSqlite.Open(path)).Message);
        Assert.True(File.Exists(victim));
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void A_journal_that_would_grow_the_copy_past_every_disk_is_not_applied(string file)
    {
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 1));
        File.WriteAllBytes(path + "-journal", Journal(50_000_000, null));   // 512 bytes that ask for 204 GB
        var (r, events) = Parse(ParserOf(file), path);
        Assert.Single(events);
        Assert.Equal(EvidenceStatus.Partial, r.Status);
        Assert.Contains("să crească", Assert.Single(r.Gaps).Reason);
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void The_journal_of_a_real_unfinished_write_is_still_applied(string file)
    {
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 3), "live");
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "ev")).FullName, file);
        using (var c = Connect(path))
        {
            // a write that is not finished and no longer fits in the memory of the browser: its pages are already in the file, the old ones in the journal
            Exec(c, "PRAGMA journal_mode=DELETE; PRAGMA cache_size=5; BEGIN;" + Visits(file, 4, 20_000));
            foreach (var side in new[] { "", "-journal" })
            {
                using var from = new FileStream(path + side, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(copy + side);
                from.CopyTo(to);
            }
            Exec(c, "ROLLBACK");
        }
        Assert.True(new FileInfo(copy).Length > new FileInfo(copy + "-journal").Length && File.ReadAllBytes(copy + "-journal")[0] == 0xd9, "the copy must hold a journal in use");

        var (r, events) = Parse(ParserOf(file), copy);
        Assert.Equal(EvidenceStatus.Success, r.Status);
        Assert.Empty(r.Gaps);
        Assert.Equal(3, events.Count);
    }

    [Theory]
    [InlineData(Chromium, "-journal")]
    [InlineData(Chromium, "-wal")]
    [InlineData(Firefox, "-journal")]
    [InlineData(Firefox, "-wal")]
    public void A_side_file_that_cannot_be_read_is_left_out_with_a_gap(string file, string side)
    {
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 2));
        File.WriteAllBytes(path + side, new byte[600]);
        using var busy = new FileStream(path + side, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (r, events) = Parse(ParserOf(file), path);
        Assert.Equal(2, events.Count);
        Assert.Equal(EvidenceStatus.Partial, r.Status);
        var gap = Assert.Single(r.Gaps);
        Assert.Equal(file + side, gap.Artifact);
        Assert.Contains("nu a putut fi citit", gap.Reason);
    }

    [Fact]
    public void The_wal_of_a_search_index_that_cannot_be_read_is_left_out_with_a_gap()
    {
        var path = SearchIndex("");
        File.WriteAllBytes(path + "-wal", new byte[600]);
        using var busy = new FileStream(path + "-wal", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (r, events) = Parse(new WindowsSearchIndexParser(), path);
        Assert.Single(events);
        Assert.Contains("nu a putut fi citit", Assert.Single(r.Gaps, g => g.Artifact == "Windows.db-wal").Reason);
    }

    // ---- H3: the memory ----

    /// <summary>40 MB read with a limit of 10 MB: every page stays in memory when the header asks for a large cache, and a sort is made in memory.</summary>
    [Theory]
    [InlineData("PRAGMA default_cache_size=100000000;", "SELECT count(substr(x, 1, 1)) FROM t", true)]
    [InlineData("", "SELECT x FROM t ORDER BY x", true)]
    [InlineData("", "SELECT count(substr(x, 1, 1)) FROM t", false)]
    public void The_memory_SQLite_takes_for_one_file_has_a_limit(string header, string read, bool stopped)
    {
        var path = Make("h", header + "CREATE TABLE t(x BLOB); WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 5000) INSERT INTO t SELECT randomblob(8000) FROM n;");
        using var c = EvidenceSqlite.Open(path, maxMemory: 10_000_000);
        using var cmd = c.CreateCommand();
        cmd.CommandText = read;
        if (stopped) Assert.Contains("MB de memorie", EvidenceSqlite.LimitReached(Assert.Throws<SqliteException>(() => cmd.ExecuteScalar())));
        else Assert.Equal(5000L, cmd.ExecuteScalar());
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void One_address_of_many_MB_visited_many_times_is_cut_for_every_visit(string file)
    {
        const string Long = "'https://example.org/' || replace(hex(zeroblob(2500000)), '0', 'a')";
        var (r, events) = Parse(ParserOf(file), Make(file, Address(file, Long, "replace(hex(zeroblob(2500000)), '0', 't')") + Visits(file, 1, 40)));
        Assert.Equal(EvidenceStatus.Success, r.Status);
        Assert.Equal(40, events.Count);
        Assert.All(events, e =>
        {
            Assert.EndsWith("aaa… (tăiat)", e.Fields["Url"]);
            Assert.EndsWith("ttt… (tăiat)", e.Fields["Title"]);
            Assert.EndsWith("… (tăiat)", e.Summary);
            Assert.Equal("example.org", e.Dns);
            Assert.Equal(2048 + "… (tăiat)".Length, e.Fields["Url"].Length);
        });
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void A_text_of_exactly_the_limit_is_whole_and_a_cut_never_halves_a_character(string file)
    {
        var whole = "https://example.org/" + new string('b', 2048 - 20);
        var smile = "https://example.org/" + new string('b', 2047 - 20) + "😀xyz";
        var (_, a) = Parse(ParserOf(file), Make(file, Address(file, $"'{whole}'") + Visits(file, 1, 1), "a"));
        Assert.Equal(whole, Assert.Single(a).Fields["Url"]);
        var (_, b) = Parse(ParserOf(file), Make(file, Address(file, $"'{smile}'") + Visits(file, 1, 1), "b"));
        Assert.Equal(smile[..2047] + "… (tăiat)", Assert.Single(b).Fields["Url"]);
    }

    [Theory]
    [InlineData(Chromium, "visits.id=")]
    [InlineData(Firefox, "moz_historyvisits.id=")]
    public void Past_the_limit_the_last_visits_are_kept_in_order_and_the_gap_says_how_many_are_missing(string file, string locator)
    {
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 25));
        var (r, events) = Parse(ParserOf(file, 3), path);
        Assert.Equal([locator + 23, locator + 24, locator + 25], events.Select(e => e.Locator));
        Assert.Equal(EvidenceStatus.Partial, r.Status);
        Assert.Equal("fișierul are 25 de vizite, peste limita pentru un fișier; au fost citite ultimele 3 după numărul de ordine; necitite: 22", Assert.Single(r.Gaps).Reason);

        var (all, same) = Parse(ParserOf(file, 25), path);   // exactly the limit: nothing is missing, nothing is said
        Assert.Equal((EvidenceStatus.Success, 25, 0), (all.Status, same.Count, all.Gaps.Count));
        Assert.Equal(locator + 1, same[0].Locator);
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void Several_years_of_a_real_history_fit(string file)
    {
        var (r, events) = Parse(ParserOf(file), Make(file, Address(file, "'https://example.org/' || replace(hex(zeroblob(100)), '0', 'c')") + Visits(file, 1, 200_000)));
        Assert.Equal((EvidenceStatus.Success, 200_000, 0), (r.Status, events.Count, r.Gaps.Count));
    }

    [Fact]
    public void Downloads_are_cut_and_counted_too_and_a_chain_without_end_is_cut()
    {
        var rows = $"INSERT INTO downloads SELECT value, 'C:\\d\\' || value || '.zip', {Chrome2026} + value, 0, 5, 5, 1, 'https://tab.example/' || replace(hex(zeroblob(2500)), '0', 'd'), " +
                   "'https://ref.example/' FROM (SELECT 1 AS value UNION SELECT 2 UNION SELECT 3 UNION SELECT 4);";
        const string Links = "WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 999) INSERT INTO downloads_url_chains SELECT 4, i, 'https://hop.example/' || i FROM n; " +
                             "INSERT INTO downloads_url_chains VALUES (3, 1, 'https://last.example/'), (3, 0, 'https://first.example/');";
        var (r, events) = Parse(new BrowserHistoryParser(2), Make(Chromium, rows + Links));
        Assert.Equal(["downloads.id=3", "downloads.id=4"], events.Select(e => e.Locator));
        Assert.Equal("https://first.example/ -> https://last.example/", events[0].Fields["UrlChain"]);
        Assert.Equal("last.example", events[0].Dns);
        Assert.Equal("5", events[0].Fields["ReceivedBytes"]);
        Assert.EndsWith("ddd… (tăiat)", events[1].Fields["TabUrl"]);
        Assert.EndsWith("https://hop.example/49 -> … (tăiat)", events[1].Fields["UrlChain"]);
        Assert.Equal("", events[1].Dns);   // the last address of a cut chain is not known, so none is given
        Assert.Contains("4 descărcări", Assert.Single(r.Gaps).Reason);
    }

    [Fact]
    public void An_unreadable_detail_of_one_Firefox_download_hides_neither_it_nor_the_others()
    {
        var rows = $$"""
            INSERT INTO moz_places VALUES (1, 'https://a.example/', 'a'), (2, 'https://b.example/', 'b'), (3, 'https://c.example/', 'c'), (4, 'https://d.example/', 'd');
            INSERT INTO moz_annos VALUES (1, 1, 1, 'file:///C:/d/1.zip', {{Unix2026}}), (2, 2, 1, 'file:///C:/d/2.zip', {{Unix2026}}), (3, 3, 1, 'file:///C:/d/3.zip', {{Unix2026}}), (4, 4, 1, 'file:///C:/d/4.zip', {{Unix2026}});
            INSERT INTO moz_annos VALUES (5, 1, 2, '{"state":1,"endTime":{{Unix2026 / 1000 + 1000}},"fileSize":7}', 0), (6, 2, 2, '{"state":' , 0), (7, 3, 2, '{"state":1,"endTime":"x"}', 0), (8, 4, 2, '[' || replace(hex(zeroblob(3000)), '0', '1'), 0);
            """;
        var (r, events) = Parse(new FirefoxHistoryParser(), Make(Firefox, rows));
        Assert.Equal([@"C:\d\1.zip", @"C:\d\2.zip", @"C:\d\3.zip", @"C:\d\4.zip"], events.Select(e => e.Path.Replace('/', '\\').TrimStart('\\')));
        Assert.Equal(("1", "7", "2026-05-28T20:26:41.0000000Z"), (events[0].Fields["State"], events[0].Fields["ReceivedBytes"], events[0].Fields["EndTimeUtc"]));
        Assert.Equal(("1", ""), (events[2].Fields["State"], events[2].Fields["EndTimeUtc"]));
        Assert.Equal((EvidenceStatus.Partial, 2), (r.Status, r.MalformedRecords));
    }

    [Theory]
    [InlineData(Chromium)]
    [InlineData(Firefox)]
    public void A_time_past_the_calendar_is_unknown_and_hides_no_other_visit(string file)
    {
        var table = file == Chromium ? "visits" : "moz_historyvisits";
        var column = file == Chromium ? "visit_time" : "visit_date";
        var path = Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 3) + $"UPDATE {table} SET {column} = {long.MaxValue} WHERE id = 1; UPDATE {table} SET {column} = {ulong.MaxValue / 10 + 1} WHERE id = 2;");
        var (r, events) = Parse(ParserOf(file), path);
        Assert.Equal(EvidenceStatus.Success, r.Status);
        Assert.Equal([false, false, true], events.Select(e => e.Time.IsKnown));
    }

    [Fact]
    public void A_table_whose_own_row_numbering_is_hidden_is_refused()
    {
        var path = Path.Combine(_dir, "h");
        using (var c = Connect(path))
            Exec(c, "CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT); CREATE TABLE visits(id INTEGER, RowId TEXT, url INTEGER, visit_time INTEGER, from_visit INTEGER, transition INTEGER, visit_duration INTEGER);");
        var (r, _) = Parse(new BrowserHistoryParser(), path);
        Assert.Equal(EvidenceStatus.Failed, r.Status);
        Assert.Contains("numerotarea internă", Assert.Single(r.Gaps).Reason);
    }

    // ---- a parser that ends the memory ----

    private static ParserDescriptor TestDescriptor => new()
    {
        ParserId = "NoMemoryParser", Version = "t", Artifact = "test", SourceTypes = ["t"], Fingerprints = ["unknown"], SupportedOs = "any",
        FormatVersions = ["test"], Limitations = ["test only"], Status = ParserMaturity.Experimental, Validation = "none",
    };

    private static TimelineEvent Event(string locator) => new() { Time = Timestamp.Unknown(), Source = "t", EvidenceId = "EV-1", Locator = locator, Summary = locator };

    private sealed class NoMemoryParser : EvidenceParserBase
    {
        public override ParserDescriptor Descriptor { get; } = TestDescriptor;
        protected override void ParseCore(EvidenceItem item, string fullPath, IEventSink sink, ParseResult r, CancellationToken ct)
        {
            for (int i = 0; i < 5; i++) { sink.Add(Event("hostile")); r.Records++; }
            r.DerivedOutputs.Add("Derived/x");
            throw new OutOfMemoryException();
        }
    }

    private sealed class BareNoMemoryParser : IEvidenceParser
    {
        public ParserDescriptor Descriptor { get; } = TestDescriptor;
        public PreflightResult Preflight(EvidenceItem item, string fullPath) => throw new NotSupportedException();
        public ParseResult Parse(EvidenceItem item, string fullPath, IEventSink sink, CancellationToken ct) { sink.Add(Event("hostile")); throw new OutOfMemoryException(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_ends_the_memory_is_a_failed_gap_of_that_file_and_its_rows_are_let_go(bool bare)
    {
        var path = Path.Combine(_dir, "History");
        File.WriteAllText(path, "x");
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = "t", StoredPath = path };
        var sink = new ListSink();
        sink.Add(Event("alt fișier"));
        var r = InvestigationPipeline.RunParser(bare ? new BareNoMemoryParser() : new NoMemoryParser(), item, path, sink, default);
        Assert.Equal("alt fișier", Assert.Single(sink.Events).Locator);
        Assert.Equal((EvidenceStatus.Failed, 0, "NoMemoryParser"), (r.Status, r.Records, r.Parser));
        Assert.Equal(bare ? [] : ["Derived/x"], r.DerivedOutputs);
        var gap = InvestigationPipeline.UnsaidGap(r, "History");
        Assert.NotNull(gap);
        Assert.Equal((EvidenceStatus.Failed, "History"), (gap.Status, gap.Artifact));
        Assert.Contains("nu este destulă memorie", gap.Reason);
        Assert.DoesNotContain("OutOfMemory", gap.Reason);
    }

    // ---- M1: the check of a search index ----

    private string SearchIndex(string extra)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "index")).FullName, "Windows.db");
        using var c = Connect(path);
        Exec(c, """
            CREATE TABLE SystemIndex_1_PropertyStore (WorkId INTEGER, ColumnId INTEGER, Value BLOB, PRIMARY KEY (WorkId, ColumnId)) WITHOUT ROWID;
            CREATE TABLE SystemIndex_1_PropertyStore_Metadata (Id INTEGER PRIMARY KEY, UniqueKey TEXT, Name TEXT);
            INSERT INTO SystemIndex_1_PropertyStore_Metadata VALUES (1, 'k', 'System.ItemPathDisplay');
            INSERT INTO SystemIndex_1_PropertyStore VALUES (7, 1, 'C:\a\x.txt');
            PRAGMA ignore_check_constraints=ON;
            """ + extra);
        return path;
    }

    /// <summary>Two long texts that instr() can only compare place by place: the check of the review took 45 s for 3 MB, and hours for the values the limit allowed.</summary>
    private const string Slow = "INSERT INTO extra(a, b) VALUES (replace(hex(zeroblob(1500000)), '0', 'a'), replace(hex(zeroblob(750000)), '0', 'a') || 'b');";

    [Fact]
    public void A_constraint_written_in_the_index_is_not_calculated_by_the_check()
    {
        var path = SearchIndex("CREATE TABLE extra(a TEXT, b TEXT, CHECK (instr(a, b) = 0));" + Slow);
        var watch = Stopwatch.StartNew();
        var (r, events) = Parse(new WindowsSearchIndexParser(), path);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{watch.Elapsed.TotalSeconds:0} s");
        Assert.Equal(@"C:\a\x.txt", Assert.Single(events).Path);
        Assert.Empty(r.Gaps);   // the database is sound, and nothing else is said about it
    }

    [Fact]
    public void A_calculated_column_of_the_index_stops_the_check_and_it_is_said()
    {
        // the column is written into the schema afterwards: the insert itself would calculate it
        var path = SearchIndex("CREATE TABLE extra(a TEXT, b TEXT);" + Slow + "PRAGMA writable_schema=ON; " +
            "UPDATE sqlite_master SET sql = 'CREATE TABLE extra(a TEXT, b TEXT, c INTEGER NOT NULL GENERATED ALWAYS AS (instr(a, b)) VIRTUAL)' WHERE name = 'extra';");
        var watch = Stopwatch.StartNew();
        var (r, events) = Parse(new WindowsSearchIndexParser(), path);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{watch.Elapsed.TotalSeconds:0} s");
        Assert.Single(events);
        Assert.Contains("nu a fost verificată", Assert.Single(r.Gaps).Reason);
    }

    [Fact]
    public void Long_values_of_a_real_index_do_not_make_the_check_fail()
    {
        var (r, events) = Parse(new WindowsSearchIndexParser(), SearchIndex(
            "INSERT INTO SystemIndex_1_PropertyStore VALUES (8, 1, 'C:\\' || replace(hex(zeroblob(2500000)), '0', 'n')); CREATE TABLE other(a TEXT NOT NULL, z BLOB NOT NULL); INSERT INTO other VALUES (replace(hex(zeroblob(2500000)), '0', 'n'), zeroblob(5000000));"));
        Assert.Equal(2, events.Count);
        Assert.Empty(r.Gaps);
    }

    [Fact]
    public void A_cancelled_read_stops_inside_a_statement()
    {
        var path = Make(Chromium, "");
        using var stop = new CancellationTokenSource();
        using var c = EvidenceSqlite.Open(path, ct: stop.Token);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n) SELECT count(*) FROM n";
        stop.CancelAfter(200);
        Assert.Equal(9, Assert.Throws<SqliteException>(() => cmd.ExecuteScalar()).SqliteErrorCode);
    }

    // ---- L4: the name of the case folder ----

    [Theory]
    [InlineData("a;b")]
    [InlineData("Caz; Mode=x")]
    [InlineData("caz=1")]
    [InlineData("l'an 'x'")]
    [InlineData("Data Source=y;Mode='z")]
    public void A_case_folder_with_any_sign_Windows_allows_is_read(string folder)
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName, WorkFolders.CaseMarkerFile), "{}");
        foreach (var file in new[] { Chromium, Firefox })
        {
            var (r, events) = Parse(ParserOf(file), Make(file, Address(file, "'https://example.org/'") + Visits(file, 1, 2), folder));
            Assert.Equal((EvidenceStatus.Success, 2), (r.Status, events.Count));
        }
        var index = Path.Combine(_dir, folder, "Windows.db");
        File.Copy(SearchIndex(""), index);
        var (s, found) = Parse(new WindowsSearchIndexParser(), index);
        Assert.Equal((EvidenceStatus.Success, 1, 0), (s.Status, found.Count, s.Gaps.Count));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, folder, WorkFolders.CaseWorkFolder)));
    }
}
