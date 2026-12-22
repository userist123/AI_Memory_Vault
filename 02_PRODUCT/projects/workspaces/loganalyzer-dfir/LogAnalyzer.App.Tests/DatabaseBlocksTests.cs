using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using SQLitePCL;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A search of a large log took a minute because every row was read where it lay, kilobytes for each. The rows lie packed in blocks now: what goes in comes out, a page never fails and never
/// mixes two imports, and a search that is not wanted any more ends.
/// </summary>
public sealed class DatabaseBlocksTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-blocks-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public DatabaseBlocksTests()
    {
        _db = new DatabaseService(_dir, Key);
        _db.InitializeDatabase();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static ParsedEvent Event(int i, string message, int xml = 0) => new()
    {
        EventId = 4600 + i % 60, TimeCreated = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", Level = "Information", Message = message,
        XmlData = xml == 0 ? null : string.Concat(Enumerable.Range(0, xml).Select(n => $"<Data Name='Field{n}'>value {n} of record {i}</Data>")),
    };

    [Fact]
    public void A_log_takes_less_room_in_the_file_than_its_text()
    {
        // what a search has to decrypt; one row per event took more than the text itself (5.8 KB for a real event of 3.5 KB)
        var events = Enumerable.Range(0, 3000).Select(i => Event(i, $"An account was successfully logged on. Logon ID: 0x{i * 7919:X}", 40)).ToList();
        _db.SaveEvents(events);
        long text = events.Sum(e => (long)e.Message!.Length + e.XmlData!.Length), file = new FileInfo(Path.Combine(_dir, "LogAnalyzer.db")).Length;
        Assert.True(file < text / 4, $"{file} bytes for {text} characters of text");
        Assert.Equal(3000, _db.GetEventsCount(null!, null!, null!));
    }

    [Fact]
    public void What_is_packed_comes_out_as_it_was()
    {
        // 300 different values in a column that is meant to hold few, texts over a megabyte, text that does not get smaller, missing and empty texts, one row, no row
        var r = new Random(1);
        string noise = string.Concat(Enumerable.Range(0, 3000).Select(_ => (char)r.Next(0x100, 0xD7FF))), large = new string('x', 700_000) + "Ș😀";
        var events = Enumerable.Range(0, 700).Select(i => new ParsedEvent
        {
            EventId = i % 5 == 0 ? int.MinValue + i : i * 1_000_003, TimeCreated = i % 50 == 0 ? default : new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(i * 1234567L), ProviderName = "furnizor " + i % 300,
            MachineName = i % 3 == 0 ? null : "PC-" + i, Level = i % 2 == 0 ? "" : null, Message = i % 7 == 0 ? null : i % 11 == 0 ? "" : i % 100 == 1 ? large : i % 13 == 0 ? noise : "m\0" + i, XmlData = i % 200 == 3 ? large : null,
            OfficialDescription = i % 4 == 0 ? noise : "", TacticalExample = null, ReferenceUrl = "u" + i, PotentialCriticality = i % 9 == 0 ? "T1110 (acces la credențiale)" : null,
        }).ToList();
        _db.SaveEvents([]);
        _db.SaveEvents(events.Take(1));
        _db.SaveEvents(events.Skip(1));
        var read = new DatabaseService(_dir, Key).GetEvents(1000, 0, null!, null!, null!).ToDictionary(e => e.EventId);   // another start of the application
        Assert.Equal(events.Count, read.Count);
        foreach (var e in events)
        {
            var same = read[e.EventId];
            Assert.Equal((StoredTime.Read(StoredTime.Write(e.TimeCreated)), e.ProviderName, e.MachineName, e.Level), (same.TimeCreated, same.ProviderName, same.MachineName, same.Level));
            Assert.True((e.Message, e.XmlData, e.OfficialDescription, e.TacticalExample, e.ReferenceUrl, e.PotentialCriticality) ==
                        (same.Message, same.XmlData, same.OfficialDescription, same.TacticalExample, same.ReferenceUrl, same.PotentialCriticality), "row " + e.ReferenceUrl);
        }
    }

    [Fact]
    public void A_crafted_log_with_endless_names_does_not_stay_in_memory_and_nothing_of_it_is_lost()
    {
        // the stations, sources and categories of all rows are kept in memory: 20,000 events with a station name of 20 KB each took 767 MB, at every start again
        static string Long(string what, int i) => what + new string('x', 20_000) + "_capăt" + i;
        var events = Enumerable.Range(0, 300).Select(i => Event(i, "mesajul " + i)).ToList();
        foreach (var e in events) (e.MachineName, e.ProviderName) = (Long("stație", e.EventId * 1000 + (int)e.TimeCreated.Ticks % 7), e.EventId == 4600 ? null : Long("sursă", e.EventId));
        events[7].Message = null;
        var stations = events.Select(e => e.MachineName).Distinct().Count();
        _db.ClearDatabase();
        _db.SaveEvents(events);
        _db.SaveTimeline(events.Select(e => new TimelineItem { Timestamp = e.TimeCreated, Source = "EVTX", Category = e.ProviderName ?? "-", UserOrHost = e.MachineName!, Description = "rândul" }));
        Assert.Equal(stations, _db.KnownTotals!.Hosts);
        foreach (var db in new[] { _db, new DatabaseService(_dir, Key) })
        {
            var rows = db.GetEvents(1000, 0, null!, null!, null!).ToList();
            Assert.All(rows, e => Assert.InRange(e.MachineName!.Length, 1000, 1024));
            Assert.All(rows, e => Assert.True(e.ProviderName is null || (e.ProviderName.Length <= 1024 && e.ProviderName.Contains("text tăiat"))));
            Assert.All(db.GetTimeline(1000, 0, null!), t => Assert.True(t.Category.Length <= 1024 && t.UserOrHost.Length <= 1024));
            Assert.Equal(stations, db.GetUniqueHostsCount());           // two different names stay two
            foreach (var e in new[] { events[0], events[7], events[299] })
            {
                Assert.Contains(db.GetEvents(1000, 0, e.MachineName!, null!, null!), found => found.EventId == e.EventId && found.TimeCreated.ToUniversalTime() == e.TimeCreated);   // the whole name is still found
                Assert.NotEqual(0, db.GetTimelineCount(e.MachineName!));
            }
            Assert.StartsWith("mesajul 299", rows[0].Message);
        }
    }

    [Fact]
    public void Pages_read_during_a_new_import_never_fail_and_never_mix_two_imports()
    {
        // the import empties the database and fills it again while the pages ask for counts, searches and rows
        using var over = new CancellationTokenSource();
        var problems = new List<string>();
        var reads = 0;
        var otherWindow = new DatabaseService(_dir, Key);        // the application may be open twice: the second one does not know of the import
        using var begun = new CountdownEvent(3);
        var readers = Enumerable.Range(0, 3).Select(n => Task.Factory.StartNew(() =>      // threads of their own: the tests that run beside this one may hold all the shared ones
        {
            var db = n == 2 ? otherWindow : _db;
            begun.Signal();
            for (var i = n; !over.IsCancellationRequested; i++)
            {
                try
                {
                    var search = (i % 4) switch { 0 => null, 1 => "jurnalul", 2 => "import_1", _ => "[FILTER:LEVELS:Info]rândul" };
                    if (i % 5 == 0) { db.GetEventsCount(search!, null!, null!); db.GetUniqueHostsCount(); db.GetTimelineCount(search!); db.GetRegistryArtifactsCount(null!); continue; }
                    var rows = db.GetEvents(2000, 0, search!, null!, null!).ToList();
                    if (rows.Any(e => e.Message is null || !e.Message.Contains(e.MachineName!)) || rows.Select(e => e.MachineName).Distinct().Count() > 1)
                        lock (problems) problems.Add("rows of two imports on a page: " + string.Join(", ", rows.Select(e => e.MachineName).Distinct()));
                    Interlocked.Increment(ref reads);
                }
                catch (Exception ex) { lock (problems) problems.Add(ex.GetType().Name + ": " + ex.Message); }
            }
        }, TaskCreationOptions.LongRunning)).ToArray();
        Assert.True(begun.Wait(TimeSpan.FromSeconds(20)));
        for (var import = 1; import <= 20; import++)
        {
            // each import begins right after one of the pages was read, while the other two are being read
            var before = Volatile.Read(ref reads);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reads) > before, TimeSpan.FromSeconds(60)), "no page was read any more: " + string.Join("; ", problems));
            _db.ClearDatabase();
            for (var batch = 0; batch < 3; batch++)
            {
                var rows = Enumerable.Range(batch * 600, 600).Select(i => Event(i, $"import_{import:000} rândul {i} din jurnalul stației")).ToList();
                foreach (var e in rows) e.MachineName = $"import_{import:000}";
                _db.SaveEvents(rows);
                _db.SaveTimeline(rows.Select(e => new TimelineItem { Timestamp = e.TimeCreated, Source = "EVTX", Description = e.Message! }));
            }
            Assert.Equal((1800, 1800), (_db.GetEventsCount(null!, null!, null!), _db.GetTimelineCount($"import_{import:000}")));
        }
        over.Cancel();
        Task.WaitAll(readers);
        Assert.Empty(problems.Distinct());
    }

    [Fact]
    public void A_page_read_while_another_window_empties_the_database_is_read_again()
    {
        // for a moment the file has no tables: this read has found the database in order, then the import of the other window begins
        _db.SaveEvents([Event(1, "de dinainte")]);
        using var read = new ManualResetEventSlim();
        using var emptied = new ManualResetEventSlim();
        var page = new DatabaseService(_dir, Key)
        {
            Opened = connection => raw.sqlite3_trace(connection.Handle, (_, sql) =>
            {
                if (emptied.IsSet || !sql.Contains("max(Id)")) return;
                read.Set();
                emptied.Wait(TimeSpan.FromSeconds(20));
            }, null),
        };
        var count = Task.Factory.StartNew(() => page.GetEventsCount(null!, null!, null!), TaskCreationOptions.LongRunning);
        Assert.True(read.Wait(TimeSpan.FromSeconds(20)));
        var import = new DatabaseService(_dir, Key) { Opened = connection => raw.sqlite3_commit_hook(connection.Handle, _ => { emptied.Set(); Thread.Sleep(200); return 0; }, null) };   // its new tables are not there yet
        import.ClearDatabase();
        import.SaveEvents([Event(1, "a"), Event(2, "b")]);
        Assert.InRange(count.Result, 0, 2);                      // what was there when it was read again
        Assert.Equal(2, page.GetEventsCount(null!, null!, null!));
    }

    [Fact]
    public void The_threads_of_a_search_never_keep_each_other_out_of_the_database()
    {
        // the first connection to the file makes the index of its -wal and the last one removes it, and each keeps every other out for that moment: one search in sixty waited a whole
        // second for its own threads. They open one after another, and none closes before the last one has finished.
        _db.SaveEvents(Enumerable.Range(0, 6000).Select(i => Event(i, "rândul " + i)));
        int opening = 0, together = 0, closed = 0;
        var connections = new List<Microsoft.Data.Sqlite.SqliteConnection>();
        var db = new DatabaseService(_dir, Key)
        {
            Opened = connection =>
            {
                var now = Interlocked.Increment(ref opening);
                Thread.Sleep(30);   // longer than the blocks take the threads that are already reading
                lock (connections)
                {
                    together = Math.Max(together, now);
                    closed += connections.Skip(1).Count(c => c.State != System.Data.ConnectionState.Open);   // the first one is not of a thread: it asks what is new
                    connections.Add(connection);
                }
                Interlocked.Decrement(ref opening);
            },
        };
        for (var search = 0; search < 10; search++)
        {
            connections.Clear();
            Assert.Equal(1, db.GetEventsCount("rândul 59" + search + "7", null!, null!));
            Assert.All(connections, c => Assert.Equal(System.Data.ConnectionState.Closed, c.State));
        }
        Assert.Equal((1, 0), (together, closed));
    }

    [Fact]
    public void Work_is_shared_among_threads_of_its_own()
    {
        // a collection or an import may hold every thread of the pool, and Parallel.For ends only when the pool has come to each of its parts: a page would wait for that
        var done = new int[1000];
        var shared = 0;
        void Work(int i, int thread)
        {
            Interlocked.Increment(ref done[i]);
            if (Thread.CurrentThread.IsThreadPoolThread) Interlocked.Increment(ref shared);
        }
        Task.Factory.StartNew(() => BlockTable.Share(done.Length, 3, Work), TaskCreationOptions.LongRunning).Wait();
        Assert.All(done, times => Assert.Equal(1, times));
        Assert.Equal(0, shared);
        BlockTable.Share(0, 3, Work);
        BlockTable.Share(1, 1, Work);
        Assert.Equal(2, done[0]);

        // the first failure ends it and comes out as it was, when no thread works any more
        int working = 0, begun = 0;
        var error = Assert.Throws<InvalidDataException>(() => BlockTable.Share(1_000_000, 3, (i, thread) =>
        {
            Interlocked.Increment(ref working);
            Interlocked.Increment(ref begun);
            try { if (i == 10) throw new InvalidDataException("rândul 10"); Thread.Sleep(1); }
            finally { Interlocked.Decrement(ref working); }
        }));
        Assert.Equal(("rândul 10", 0), (error.Message, working));
        Assert.True(begun < 1000, $"{begun} parts were begun after the failure");
    }

    [Fact]
    public void A_search_of_the_events_that_is_not_wanted_any_more_ends_with_the_block_it_is_in()
    {
        _db.SaveEvents(Enumerable.Range(0, 40 * 255).Select(i => Event(i, "rândul " + i)));
        using var stop = new CancellationTokenSource();
        var opened = 0;
        // the first connection reads the heads of the blocks, the next ones their texts: the request is replaced at that moment
        var table = new BlockTable(DatabaseService.EventColumns, () => { if (Interlocked.Increment(ref opened) == 2) stop.Cancel(); return Open(); }, new WriteTurn());
        Assert.ThrowsAny<OperationCanceledException>(() => table.Count(new BlockFilter("nu există", null, [], 0), stop.Token));
        Assert.True(opened >= 2, "no text was read");
        Assert.Equal(1, table.Count(new BlockFilter("rândul 10199", null, [], 0), CancellationToken.None));      // the next one is whole
    }

    [Fact]
    public void An_import_that_is_cut_off_leaves_a_database_that_opens_with_its_whole_batches()
    {
        // a connection that stays open keeps the last batches in the file SQLite writes first (-wal), which a crash or a power cut leaves behind whole or cut anywhere
        using var other = Open();
        using (var command = other.CreateCommand()) { command.CommandText = "SELECT count(*) FROM DataSet"; command.ExecuteScalar(); }
        for (var batch = 0; batch < 6; batch++)
            _db.SaveEvents(Enumerable.Range(batch * 300, 300).Select(i => Event(i, $"rândul {i} al lotului {batch}", 5)));
        byte[] database = Shared(Path.Combine(_dir, "LogAnalyzer.db")), log = Shared(Path.Combine(_dir, "LogAnalyzer.db-wal"));
        Assert.True(log.Length > 100_000, $"nothing to cut: {log.Length}");
        var found = new HashSet<int>();
        var r = new Random(4);
        for (var cut = 0; cut <= 24; cut++)
        {
            var copy = Path.Combine(_dir, "copie" + cut);
            Directory.CreateDirectory(copy);
            File.WriteAllBytes(Path.Combine(copy, "LogAnalyzer.db"), database);
            File.WriteAllBytes(Path.Combine(copy, "LogAnalyzer.db-wal"), log[..(cut == 24 ? log.Length : (int)((long)log.Length * cut / 24) - (cut == 0 ? 0 : r.Next(500)))]);
            var db = new DatabaseService(copy, Key);
            db.InitializeDatabase();
            var rows = db.GetEvents(10_000, 0, null!, null!, null!).ToList();
            found.Add(rows.Count);
            Assert.Equal(0, rows.Count % 300);
            Assert.Equal(rows.Count, db.GetEventsCount("al lotului", null!, null!));
            Assert.All(rows.GroupBy(e => e.Message![^1]), batch => Assert.Equal(300, batch.Count()));
            db.SaveEvents([Event(9999, "după întrerupere")]);
            Assert.Equal(rows.Count + 1, db.GetEventsCount(null!, null!, null!));
        }
        Assert.Contains(1800, found);
        Assert.True(found.Count >= 5, "the cuts did not reach different batches: " + string.Join(", ", found));
    }

    private static byte[] Shared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = new byte[file.Length];
        file.ReadExactly(content);
        return content;
    }

    private Microsoft.Data.Sqlite.SqliteConnection Open()
    {
        var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_dir, "LogAnalyzer.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(Key).ToLowerInvariant()}'\";";
        command.ExecuteNonQuery();
        return connection;
    }
}
