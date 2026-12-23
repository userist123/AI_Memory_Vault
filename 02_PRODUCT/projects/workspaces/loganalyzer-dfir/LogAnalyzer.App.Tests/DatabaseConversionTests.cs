using System.IO;
using System.Text;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.Services;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The working database that version 1.0.0 left (one row per event) is brought to the layout of this version by the first read that needs its rows. The start does not wait for it, and
/// whatever interrupts it, no row is lost or doubled. The old files are written here by the code of version 1.0.0 (<see cref="DatabaseOfVersion100"/>).
/// </summary>
public sealed class DatabaseConversionTests : IDisposable
{
    private const int EventRows = 5000, TimelineRows = 4500, AtOnce = 2040;   // three transactions each,
    private const int TablesMade = 5;                                         // after four that drop an index each and the one that makes the tables
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-conversion-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseOfVersion100 _old;
    private string DbPath => Path.Combine(_dir, "LogAnalyzer.db");

    public DatabaseConversionTests()
    {
        _old = new DatabaseOfVersion100(_dir, Key);
        _old.InitializeDatabase();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>
    /// Fills the database as version 1.0.0 did and gives what that version showed of it. Which of its rows hold a typed text is today's meaning: its own search took „_” for any character and
    /// did not look in the fields of the events.
    /// </summary>
    private string Filled()
    {
        var r = new Random(3);
        var now = DateTime.UtcNow;
        _old.SaveEvents(DatabaseSearchResultsTests.Events(r, EventRows, now));
        _old.SaveTimeline(DatabaseSearchResultsTests.Items(r, TimelineRows, now));
        Run(_dir, "INSERT INTO RegistryArtifacts (KeyPath, ValueName) VALUES ('HKLM\\Software\\Exemplu', 'v')");
        IEnumerable<ParsedEvent> Of(string q) => Typed(q) ? _old.GetEvents(20_000, 0, "", null!, null!).Where(e => DatabaseSearchResultsTests.Holds(q, e)) : _old.GetEvents(20_000, 0, q, null!, null!);
        IEnumerable<TimelineItem> At(string q) => Typed(q) ? _old.GetTimeline(20_000, 0, "").Where(t => DatabaseSearchResultsTests.Holds(q, t)) : _old.GetTimeline(20_000, 0, q);
        return Shown(q => Typed(q) ? Of(q).Count() : _old.GetEventsCount(q, null!, null!), Of, q => Typed(q) ? At(q).Count() : _old.GetTimelineCount(q), At, _old.GetUniqueHostsCount);
        static bool Typed(string q) => q.Length > 0 && q[0] != '[';
    }

    private static string Shown(DatabaseService db) =>
        Shown(q => db.GetEventsCount(q, null!, null!), q => db.GetEvents(20_000, 0, q, null!, null!), db.GetTimelineCount, q => db.GetTimeline(20_000, 0, q), db.GetUniqueHostsCount);

    private static string Shown(Func<string, int> eventsCount, Func<string, IEnumerable<ParsedEvent>> events, Func<string, int> timelineCount, Func<string, IEnumerable<TimelineItem>> timeline, Func<int> hosts)
    {
        var shown = new StringBuilder().Append(hosts()).Append(" stații\n");
        foreach (var question in new[] { "", "logon", "[FILTER:LEVELS:High]", "a_b" })
        {
            shown.Append($"„{question}”: {eventsCount(question)} evenimente, {timelineCount(question)} în cronologie\n");
            foreach (var e in events(question)) shown.Append(DatabaseSearchResultsTests.Row(e)).Append('\n');
            foreach (var t in timeline(question)) shown.Append(DatabaseSearchResultsTests.Row(t)).Append('\n');
        }
        return shown.ToString();
    }

    private static SqliteConnection Open(string directory)
    {
        var connection = new SqliteConnection($"Data Source={Path.Combine(directory, "LogAnalyzer.db")};Pooling=False");
        connection.Open();
        Number(connection, $"PRAGMA key = \"x'{Convert.ToHexString(Key).ToLowerInvariant()}'\"");
        return connection;
    }

    private static long Number(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is long number ? number : 0;
    }

    private static long Run(string directory, string sql) { using var connection = Open(directory); return Number(connection, sql); }

    private static (long Layout, long Events, long Timeline) OldRows(string directory) =>
        (Run(directory, "PRAGMA user_version"), Run(directory, "SELECT count(*) FROM Events"), Run(directory, "SELECT count(*) FROM Timeline"));

    /// <summary>Calls back with every transaction that changes the database.</summary>
    private DatabaseService Watched(Action<int> committed)
    {
        var commits = 0;
        return new DatabaseService(_dir, Key) { Opened = connection => raw.sqlite3_commit_hook(connection.Handle, _ => { committed(Interlocked.Increment(ref commits)); return 0; }, null) };
    }

    [Fact]
    public void Every_page_shows_the_rows_of_version_1_0_0_and_the_start_does_not_wait_for_them()
    {
        var expected = Filled();
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        Assert.Equal((0, EventRows, TimelineRows), OldRows(_dir));   // the start left them where they were
        Assert.Equal(expected, Shown(db));
        Assert.Equal((2, 0, 0), OldRows(_dir));
        Assert.Equal(1, db.GetRegistryArtifactsCount(null!));
        Assert.Equal((0, 0), db.RowsToTakeOver);

        // the next start has nothing left to do, and what is saved from now on follows the old rows
        var next = new DatabaseService(_dir, Key);
        next.InitializeDatabase();
        Assert.Equal(expected, Shown(next));
        next.SaveEvents([new ParsedEvent { EventId = 1, TimeCreated = DateTime.UtcNow.AddDays(30), Message = "după conversie" }]);
        Assert.Equal(EventRows + 1, db.GetEventsCount(null!, null!, null!));
        Assert.Equal("după conversie", db.GetEvents(1, 0, null!, null!, null!).Single().Message);
    }

    [Fact]
    public void A_page_that_is_left_stops_the_conversion_and_the_next_one_goes_on_from_there()
    {
        var expected = Filled();
        using var stop = new CancellationTokenSource();
        long left = 0;
        DatabaseService db = null!;
        db = Watched(commit => { if (commit == TablesMade + 2) { left = db.RowsToTakeOver.Events; stop.Cancel(); } });
        Assert.ThrowsAny<OperationCanceledException>(() => db.GetEventsCount(null!, null!, null!, stop.Token));
        Assert.Equal(EventRows - AtOnce, left);                       // what the page says while the second part runs
        Assert.Equal((2, EventRows - 2 * AtOnce, TimelineRows), OldRows(_dir));
        Assert.Equal((0, 0), db.RowsToTakeOver);                      // nobody does it now
        Assert.Equal(expected, Shown(new DatabaseService(_dir, Key)));
    }

    [Fact]
    public void A_conversion_cut_off_anywhere_is_finished_at_the_next_start()
    {
        var expected = Filled();
        // while this other read lasts, everything the conversion writes stays in the file SQLite writes first (-wal); a crash or a power cut leaves that file whole or cut anywhere
        using var other = Open(_dir);
        Number(other, "BEGIN");
        Number(other, "SELECT count(*) FROM Events");
        Assert.Equal(expected, Shown(new DatabaseService(_dir, Key)));
        byte[] database = Shared(DbPath), log = Shared(DbPath + "-wal");
        var found = new HashSet<(long, long, long)>();
        var r = new Random(4);
        for (var cut = 0; cut <= 20; cut++)
        {
            var copy = Path.Combine(_dir, "copie" + cut);
            Directory.CreateDirectory(copy);
            File.WriteAllBytes(Path.Combine(copy, "LogAnalyzer.db"), database);
            File.WriteAllBytes(Path.Combine(copy, "LogAnalyzer.db-wal"), log[..(cut is 0 or 20 ? log.Length * cut / 20 : (int)((long)log.Length * cut / 20) - r.Next(500))]);
            found.Add(OldRows(copy));
            Assert.Equal(expected, Shown(new DatabaseService(copy, Key)));
        }
        Assert.Contains((0, EventRows, TimelineRows), found);
        Assert.Contains((2, 0, 0), found);
        Assert.True(found.Count >= 5, "the cuts did not reach different places: " + string.Join(", ", found));
    }

    [Fact]
    public void Pages_that_ask_at_the_same_time_convert_every_row_once()
    {
        var expected = Filled();
        int opened = 0, made = 0;
        using var together = new Barrier(5);
        DatabaseService Window() => new(_dir, Key)
        {
            Opened = connection =>
            {
                raw.sqlite3_update_hook(connection.Handle, (_, _, _, table, _) => { if (table == "DataSet") Interlocked.Increment(ref made); }, null);
                if (Interlocked.Increment(ref opened) <= 5) together.SignalAndWait();   // all five find the layout of version 1.0.0
            },
        };
        DatabaseService one = Window(), other = Window();             // the application may be open twice: only SQLite knows of both
        var answers = Enumerable.Range(0, 5).Select(i => Task.Factory.StartNew(() =>
        {
            var db = i < 3 ? one : other;
            if (i % 2 == 0) return (Events: db.GetEventsCount(null!, null!, null!), Timeline: db.GetTimelineCount(null!));
            var timeline = db.GetTimelineCount(null!);
            return (Events: db.GetEventsCount(null!, null!, null!), Timeline: timeline);
        }, TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(answers);
        Assert.Equal(1, made);                                        // tables made a second time would drop the rows taken over in between
        Assert.All(answers, a => Assert.Equal((EventRows, TimelineRows), a.Result));
        Assert.Equal(expected, Shown(one));
        Assert.Equal(expected, Shown(other));
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(TablesMade), InlineData(TablesMade + 1), InlineData(TablesMade + 2)]
    public void An_import_that_begins_during_the_conversion_leaves_only_its_own_rows(int step)
    {
        Filled();
        using var begun = new ManualResetEventSlim();
        DatabaseService db = null!;
        // the import comes in the middle of this step and waits for its turn: it is the next one, not the last (the window waits for it)
        db = Watched(commit => { if (commit == step) { begun.Set(); SpinWait.SpinUntil(() => db.Writing.Wanted, TimeSpan.FromSeconds(20)); } });
        var page = Task.Factory.StartNew(() => db.GetEvents(20_000, 0, null!, null!, null!).Select(e => e.Message).ToList(), TaskCreationOptions.LongRunning);
        Assert.True(begun.Wait(TimeSpan.FromSeconds(20)));
        db.ClearDatabase();
        db.SaveEvents(Enumerable.Range(0, 10).Select(i => new ParsedEvent { EventId = i, Message = "importul nou" }));
        Assert.All(page.Result, message => Assert.Equal("importul nou", message));   // empty when the page was read between the two
        Assert.Equal((10, 0), (db.GetEventsCount(null!, null!, null!), db.GetTimelineCount(null!)));
        Assert.Equal((2, 0, 0), OldRows(_dir));
        Assert.Equal("ok", Checked());
    }

    /// <summary>What SQLite says of the whole file.</summary>
    private string Checked()
    {
        using var connection = Open(_dir);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check";
        return (string)command.ExecuteScalar()!;
    }

    [Fact]
    public void The_tables_made_for_an_import_never_look_like_the_ones_before()
    {
        // SQLite tells by one number that the tables a connection knows are not there any more. Emptying the file begins it anew: with the same number again, a page that was
        // being read or converted would go on in the places of the old tables, and destroy the new ones
        _old.InitializeDatabase();
        var db = new DatabaseService(_dir, Key);
        var seen = new List<long> { Run(_dir, "PRAGMA schema_version") };
        db.GetEventsCount(null!, null!, null!);
        seen.Add(Run(_dir, "PRAGMA schema_version"));
        for (var import = 0; import < 5; import++)
        {
            db.ClearDatabase();
            seen.Add(Run(_dir, "PRAGMA schema_version"));
        }
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.All(seen.Skip(1), number => Assert.True(number > 1_000_000, $"near the numbers that are counted up from 1: {number}"));
    }

    [Fact]
    public void An_import_that_waits_goes_before_the_rest_of_the_work_in_between_every_time()
    {
        // the thread that lets a lock go usually gets it again at once: the window would wait for the whole conversion instead of one part of it
        var turn = new WriteTurn();
        for (var i = 0; i < 50; i++)
        {
            var order = new List<string>();
            using var inside = new ManualResetEventSlim();
            var between = new Thread(() =>
            {
                turn.WriteInBetween(() => { inside.Set(); SpinWait.SpinUntil(() => turn.Wanted, TimeSpan.FromSeconds(20)); order.Add("a part"); });
                turn.WriteInBetween(() => order.Add("the next part"));
            });
            between.Start();
            inside.Wait();
            turn.Write(() => { order.Add("import"); turn.WriteInBetween(() => order.Add("its own old rows")); });
            between.Join();
            Assert.Equal(["a part", "import", "its own old rows", "the next part"], order);
        }
    }

    [Fact]
    public void What_version_1_0_0_imports_afterwards_is_what_is_shown()
    {
        // someone goes back to the earlier version for a while: it does not see the blocks and imports into its own tables
        Filled();
        var db = new DatabaseService(_dir, Key);
        Assert.Equal(EventRows, db.GetEventsCount(null!, null!, null!));
        _old.InitializeDatabase();
        _old.SaveEvents([new ParsedEvent { EventId = 7, Message = "din versiunea 1.0.0" }]);
        Assert.Equal("din versiunea 1.0.0", Assert.Single(new DatabaseService(_dir, Key).GetEvents(100, 0, null!, null!, null!)).Message);
        Assert.Equal("din versiunea 1.0.0", Assert.Single(db.GetEvents(100, 0, null!, null!, null!)).Message);
    }

    [Fact]
    public void The_room_of_the_old_rows_is_given_back_when_all_are_taken_over_and_never_keeps_an_import_waiting()
    {
        _old.SaveEvents(Enumerable.Range(0, 2 * AtOnce - 100).Select(i => new ParsedEvent { EventId = i, TimeCreated = DateTime.UtcNow, Message = "rândul " + i, XmlData = new string('x', 20_000) }));
        var size = new FileInfo(DbPath).Length;
        Assert.True(size > 64 * 1024 * 1024, $"too small to be compacted: {size}");
        using var compacting = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var commits = 0;
        DatabaseService db = null!;
        db = new DatabaseService(_dir, Key)
        {
            Opened = connection =>
            {
                raw.sqlite3_commit_hook(connection.Handle, _ => { if (Interlocked.Increment(ref commits) == TablesMade + 1) stop.Cancel(); return 0; }, null);
                raw.sqlite3_trace(connection.Handle, (_, sql) =>
                {
                    if (sql != "VACUUM" || compacting.IsSet) return;
                    compacting.Set();
                    SpinWait.SpinUntil(() => db.Writing.Wanted, TimeSpan.FromSeconds(20));
                }, null);
            },
        };
        // more than half of the file is empty, but the rest of the old rows would be copied only to be taken over after that
        Assert.ThrowsAny<OperationCanceledException>(() => db.GetEventsCount(null!, null!, null!, stop.Token));
        Assert.Equal(0, db.CompactIfWasteful());
        Assert.False(compacting.IsSet);

        Assert.Equal(2 * AtOnce - 100, db.GetEventsCount(null!, null!, null!));
        var compaction = Task.Factory.StartNew(db.CompactIfWasteful, TaskCreationOptions.LongRunning);
        Assert.True(compacting.Wait(TimeSpan.FromSeconds(20)));
        db.SaveEvents([new ParsedEvent { EventId = -1, TimeCreated = DateTime.UtcNow, Message = "un import" }]);
        Assert.Equal(0, compaction.Result);                           // it ended for the import; the next start tries again
        Assert.Equal(size, new FileInfo(DbPath).Length, 1024 * 1024d);

        // a page that is being read when the compaction ends still uses the file as it was: the room counts as given back when the file is smaller
        using (var reading = Open(_dir))
        {
            Number(reading, "BEGIN");
            Number(reading, "SELECT count(*) FROM DataSet");
            var last = Task.Factory.StartNew(() => (Given: db.CompactIfWasteful(), new FileInfo(DbPath).Length), TaskCreationOptions.LongRunning);
            Assert.False(last.Wait(1500));
            Assert.Equal(size, new FileInfo(DbPath).Length, 1024 * 1024d);
            Number(reading, "COMMIT");
            Assert.InRange(last.Result.Given, size * 9 / 10, size);
            Assert.InRange(last.Result.Length, 1, 2_000_000);
        }
        var rows = db.GetEvents(10_000, 0, null!, null!, null!).ToDictionary(e => e.EventId);
        Assert.Equal(2 * AtOnce - 99, rows.Count);
        Assert.All(Enumerable.Range(0, 2 * AtOnce - 100), i => Assert.Equal(("rândul " + i, 20_000), (rows[i].Message, rows[i].XmlData!.Length)));
        Assert.Equal("un import", rows[-1].Message);
        Assert.Equal(0, db.CompactIfWasteful());
    }

    [Fact]
    public void The_database_of_a_newer_version_is_refused_with_the_reason_and_stays_as_it_was()
    {
        var newer = new DatabaseService(_dir, Key);
        newer.ClearDatabase();
        newer.SaveEvents([new ParsedEvent { EventId = 1, Message = "scris de o versiune viitoare" }]);
        Run(_dir, "PRAGMA user_version = 3");
        var before = File.ReadAllBytes(DbPath);
        var db = new DatabaseService(_dir, Key);
        Action[] uses =
        [
            db.InitializeDatabase, db.ClearDatabase, () => db.CompactIfWasteful(), () => db.SaveEvents([new ParsedEvent()]), () => db.SaveTimeline([new TimelineItem()]), () => db.SaveRegistryArtifacts([new RegistryArtifact()]),
            () => db.GetEvents(10, 0, null!, null!, null!), () => db.GetEventsCount("a", null!, null!), () => db.GetUniqueHostsCount(), () => db.GetTimeline(10, 0, null!), () => db.GetTimelineCount("a"),
            () => db.GetRegistryArtifacts(10, 0, null!), () => db.GetRegistryArtifactsCount("a"),
        ];
        foreach (var use in uses) Assert.Throws<DatabaseNewerException>(use);
        string? asked = null;
        Assert.False(StartupDatabase.Open(db, question => { asked = question; return false; }, _ => throw new InvalidOperationException("nothing to record")));
        Assert.Contains("Motiv: a fost scrisă de o versiune mai nouă a aplicației (formatul 3; această versiune citește formatele până la 2).", asked);
        Assert.Equal(before, File.ReadAllBytes(DbPath));
        Assert.Equal(["LogAnalyzer.db"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void A_full_disk_is_named_loses_nothing_and_the_conversion_goes_on_when_there_is_room_again()
    {
        // texts that do not get smaller, so that the new place of the rows needs room before the old one is given up
        var r = new Random(6);
        _old.SaveEvents(Enumerable.Range(0, 300).Select(i => new ParsedEvent { EventId = i, TimeCreated = DateTime.UtcNow, Message = string.Concat(Enumerable.Range(0, 2000).Select(_ => (char)r.Next(0x800, 0xD7FF))) }));
        _old.SaveTimeline([new TimelineItem { Timestamp = DateTime.UtcNow, Description = "cronologie" }]);
        var expected = _old.GetEvents(1000, 0, null!, null!, null!).Select(DatabaseSearchResultsTests.Row).ToList();
        var full = true;
        var db = new DatabaseService(_dir, Key) { Opened = connection => { if (full) Number(connection, "PRAGMA max_page_count = 1"); } };   // the file may not grow
        db.InitializeDatabase();
        const string named = "nu mai este loc pe discul pe care se află baza de lucru; eliberați spațiu și încercați din nou";
        Assert.Equal(named, Assert.Throws<IOException>(() => db.GetEventsCount(null!, null!, null!)).Message);
        Assert.Equal(300, OldRows(_dir).Events);
        Assert.Equal((0, 0), db.RowsToTakeOver);
        Assert.Equal(1, db.GetTimelineCount(null!));                  // what has room works
        Assert.Equal(named, Assert.Throws<IOException>(() => db.SaveEvents(db.GetTimeline(1, 0, null!).Select(_ => new ParsedEvent { Message = "nou" }))).Message);
        full = false;
        Assert.Equal(expected, db.GetEvents(1000, 0, null!, null!, null!).Select(DatabaseSearchResultsTests.Row));
        Assert.Equal((2, 0, 0), OldRows(_dir));
    }

    [Fact]
    public void The_reason_of_a_failure_is_not_replaced_by_the_complaint_of_a_transaction_that_sqlite_ended_itself()
    {
        // what a disk that is full at the end of a transaction does (seen on a real one): SQLite takes everything back and the driver then has nothing to take back
        using var connection = Open(_dir);
        Assert.Equal("motivul", Assert.Throws<IOException>(() => DatabaseService.InTransaction(connection, () =>
        {
            Number(connection, "INSERT INTO Timeline (Description) VALUES ('pierdut')");
            Number(connection, "ROLLBACK");
            throw new IOException("motivul");
        })).Message);
        Assert.Throws<IOException>(() => DatabaseService.InTransaction(connection, () => { Number(connection, "INSERT INTO Timeline (Description) VALUES ('pierdut')"); throw new IOException(); }));
        DatabaseService.InTransaction(connection, () => Number(connection, "INSERT INTO Timeline (Description) VALUES ('păstrat')"));
        Assert.Equal((1, 1), (Run(_dir, "SELECT count(*) FROM Timeline"), Run(_dir, "SELECT count(*) FROM Timeline WHERE Description = 'păstrat'")));
    }

    [Theory]
    [InlineData(13, null, true)]              // SQLITE_FULL
    [InlineData(10, 0L, true)]                // SQLITE_IOERR, SQLITE_CANTOPEN: the small files beside the database could not be made
    [InlineData(14, 4096L, true)]
    [InlineData(10, 5_000_000_000L, false)]   // a disk that fails is not a full disk
    [InlineData(10, null, false)]
    [InlineData(11, 0L, false)]               // SQLITE_CORRUPT
    public void Only_a_full_disk_is_called_full(int code, long? free, bool full) => Assert.Equal(full, DatabaseService.DiskIsFull(new SqliteException("x", code), () => free));

    private static byte[] Shared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = new byte[file.Length];
        file.ReadExactly(content);
        return content;
    }
}
