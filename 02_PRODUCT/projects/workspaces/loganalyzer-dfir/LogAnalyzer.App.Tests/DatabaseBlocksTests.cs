using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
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
    public void Pages_read_during_a_new_import_never_fail_and_never_mix_two_imports()
    {
        // the import empties the database and fills it again while the pages ask for counts, searches and rows
        using var over = new CancellationTokenSource();
        var problems = new List<string>();
        var reads = 0;
        var readers = Enumerable.Range(0, 3).Select(n => Task.Run(() =>
        {
            for (var i = n; !over.IsCancellationRequested; i++)
            {
                try
                {
                    var search = (i % 4) switch { 0 => null, 1 => "jurnalul", 2 => "import_1", _ => "[FILTER:LEVELS:Info]rândul" };
                    if (i % 5 == 0) { _db.GetEventsCount(search!, null!, null!); _db.GetUniqueHostsCount(); _db.GetTimelineCount(search!); _db.GetRegistryArtifactsCount(null!); continue; }
                    var rows = _db.GetEvents(2000, 0, search!, null!, null!).ToList();
                    if (rows.Any(e => e.Message is null || !e.Message.Contains(e.MachineName!)) || rows.Select(e => e.MachineName).Distinct().Count() > 1)
                        lock (problems) problems.Add("rows of two imports on a page: " + string.Join(", ", rows.Select(e => e.MachineName).Distinct()));
                    Interlocked.Increment(ref reads);
                }
                catch (Exception ex) { lock (problems) problems.Add(ex.GetType().Name + ": " + ex.Message); }
            }
        })).ToArray();
        for (var import = 1; import <= 40; import++)
        {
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
        Assert.True(reads > 20, $"only {reads} reads");
    }

    [Fact]
    public void A_search_of_the_events_that_is_not_wanted_any_more_ends_with_the_block_it_is_in()
    {
        _db.SaveEvents(Enumerable.Range(0, 40 * 255).Select(i => Event(i, "rândul " + i)));
        using var stop = new CancellationTokenSource();
        var opened = 0;
        // the first connection reads the heads of the blocks, the next ones their texts: the request is replaced at that moment
        var table = new BlockTable(DatabaseService.EventColumns, () => { if (Interlocked.Increment(ref opened) == 2) stop.Cancel(); return Open(); }, new object());
        Assert.ThrowsAny<OperationCanceledException>(() => table.Count(new BlockFilter("nu există", null, [], 0), stop.Token));
        Assert.True(opened >= 2, "no text was read");
        Assert.Equal(1, table.Count(new BlockFilter("rândul 10199", null, [], 0), CancellationToken.None));      // the next one is whole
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
