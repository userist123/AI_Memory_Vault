using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// An older build on the same Windows account uses the same file and works there in its own tables. A start of it alone may not cost a row of what this version stored, and what it imports is
/// what the pages show afterwards: whole, and never together with the import before (review R11A, H1).
/// </summary>
public sealed class OlderVersionOnTheSameDatabaseTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-older-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseOfVersion100 _old;

    public OlderVersionOnTheSameDatabaseTests() => _old = new DatabaseOfVersion100(_dir, Key);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private DatabaseService Start()
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        return db;
    }

    private static List<ParsedEvent> Events(string name, int count) => [.. Enumerable.Range(0, count).Select(i => new ParsedEvent
    {
        EventId = i, TimeCreated = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), ProviderName = "p", MachineName = "LAB-PC", Level = "Information", Message = $"{name} {i}",
    })];

    private static List<TimelineItem> Rows(string name, int count) => [.. Events(name, count).Select(e => new TimelineItem { Timestamp = e.TimeCreated, Source = "EVTX", Category = "EID " + e.EventId, UserOrHost = "LAB-PC", Description = e.Message! })];

    private static (int Events, int Timeline, int Registry) Shown(DatabaseService db) => (db.GetEventsCount(null!, null!, null!), db.GetTimelineCount(null!), db.GetRegistryArtifactsCount(null!));

    /// <summary>The names of the imports whose events are on the pages, with the number of different events of each.</summary>
    private static string Imports(DatabaseService db) =>
        string.Join(", ", db.GetEvents(100_000, 0, null!, null!, null!).Select(e => e.Message!).Distinct().GroupBy(m => m.Split(' ')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}: {g.Count()}"));

    private void Import(DatabaseService db, string name, int count)
    {
        db.ClearDatabase();
        db.SaveEvents(Events(name, count));
        db.SaveTimeline(Rows(name, count));
        db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = "HKLM\\Software\\Exemplu", ValueName = name }]);
    }

    private object? Run(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_dir, "LogAnalyzer.db")};Pooling=False");
        connection.Open();
        object? answer = null;
        foreach (var statement in new[] { $"PRAGMA key = \"x'{Convert.ToHexString(Key).ToLowerInvariant()}'\"", sql })
        {
            using var command = connection.CreateCommand();
            command.CommandText = statement;
            answer = command.ExecuteScalar();
        }
        return answer;
    }

    /// <summary>What every import and every opened case of version 1.0.0 begins with (ClearDatabase at commit 6c3472d8d; <see cref="DatabaseOfVersion100"/> does not hold it).</summary>
    private void OldClears()
    {
        Run("DELETE FROM Events; DELETE FROM RegistryArtifacts; DELETE FROM Timeline;");
        Run("VACUUM;");
    }

    private void OldSaves(string name, int count)
    {
        _old.SaveEvents(Events(name, count));
        _old.SaveTimeline(Rows(name, count));
    }

    /// <summary>Reads until the given transaction of the conversion is done, then the page is not wanted any more.</summary>
    private void ConvertUntil(int commit)
    {
        using var stop = new CancellationTokenSource();
        var commits = 0;
        var db = new DatabaseService(_dir, Key) { Opened = connection => raw.sqlite3_commit_hook(connection.Handle, _ => { if (Interlocked.Increment(ref commits) == commit) stop.Cancel(); return 0; }, null) };
        Assert.ThrowsAny<OperationCanceledException>(() => db.GetEventsCount(null!, null!, null!, stop.Token));
    }

    [Fact]
    public void A_start_of_version_1_0_0_alone_costs_no_row()
    {
        var open = Start();
        Import(open, "nou", 5000);
        for (var start = 0; start < 2; start++)
        {
            _old.InitializeDatabase();
            Assert.Equal((5000, 5000, 1), Shown(Start()));
            Assert.Equal((5000, 5000, 1), Shown(open));             // the window that was open meanwhile
            Assert.Equal(0L, Run("SELECT count(*) FROM sqlite_master WHERE name = 'idx_events_eid'"));   // the mark the builds before this one drop the blocks for
        }
        Assert.Equal("nou: 5000", Imports(open));

        // and what this version does afterwards works as before
        Import(open, "alt", 700);
        Assert.Equal((700, 700, 1), Shown(Start()));
        Assert.Equal("alt: 700", Imports(Start()));
    }

    [Fact]
    public void A_start_of_version_1_0_0_in_the_middle_of_the_conversion_costs_no_row()
    {
        _old.InitializeDatabase();
        OldSaves("vechi", 10_000);
        ConvertUntil(8);
        Assert.InRange(_old.GetEventsCount(null!, null!, null!), 1, 9_999);   // the part it can still see
        _old.InitializeDatabase();
        Assert.Equal((10_000, 10_000, 0), Shown(Start()));
        Assert.Equal("vechi: 10000", Imports(Start()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_database_of_a_build_that_did_not_watch_the_older_tables_keeps_its_rows_too(bool imported)
    {
        Import(Start(), "nou", 2000);
        Run("DROP TABLE IF EXISTS OlderTables");
        _old.InitializeDatabase();
        if (imported)
        {
            OldClears();
            OldSaves("a", 300);
        }
        var db = Start();
        Assert.Equal(imported ? (300, 300, 0) : (2000, 2000, 1), Shown(db));
        Assert.Equal(imported ? "a: 300" : "nou: 2000", Imports(db));
    }

    [Fact]
    public void What_an_open_version_1_0_0_imports_part_by_part_is_shown_whole_and_alone()
    {
        var db = Start();
        Import(db, "nou", 1000);
        _old.InitializeDatabase();                                  // it stays open from here on
        Assert.Equal((1000, 1000, 1), Shown(db));
        OldClears();
        OldSaves("a", 300);
        Assert.Equal((300, 300, 0), Shown(db));                     // a page is read between two parts of its import
        OldSaves("a2", 200);
        Assert.Equal((500, 500, 0), Shown(db));
        Assert.Equal("a: 300, a2: 200", Imports(db));

        OldClears();                                                // its next import, without a new start of it
        OldSaves("b", 40);
        Assert.Equal((40, 40, 0), Shown(db));
        Assert.Equal("b: 40", Imports(Start()));

        Import(db, "nou2", 60);                                     // and one of this version while the older one is still open
        Assert.Equal("nou2: 60", Imports(db));
        OldClears();
        OldSaves("c", 7);
        Assert.Equal((7, 7, 0), Shown(db));
        Assert.Equal("c: 7", Imports(db));
    }

    [Fact]
    public void That_the_older_version_replaced_the_data_is_said_once_and_only_when_it_did()
    {
        _old.InitializeDatabase();
        OldSaves("vechi", 600);
        var db = Start();
        Assert.Equal((600, 600, 0), Shown(db));
        Assert.False(db.OlderVersionReplacedTheData());             // the first start after an update: nothing of this version was lost
        Import(db, "nou", 1000);
        _old.InitializeDatabase();
        Assert.Equal((1000, 1000, 1), Shown(db));
        Assert.False(db.OlderVersionReplacedTheData());             // it was only started
        OldClears();
        OldSaves("a", 300);
        Assert.Equal((300, 300, 0), Shown(db));
        Assert.True(db.OlderVersionReplacedTheData());
        Assert.False(db.OlderVersionReplacedTheData());
        OldSaves("a2", 200);                                        // more of the same import: said already
        Assert.Equal((500, 500, 0), Shown(db));
        Assert.False(db.OlderVersionReplacedTheData());
    }

    [Fact]
    public void An_import_of_version_1_0_0_without_events_is_not_shown_beside_the_events_of_the_one_before()
    {
        var db = Start();
        Import(db, "nou", 1000);
        _old.InitializeDatabase();
        OldClears();
        Run("INSERT INTO RegistryArtifacts (KeyPath, ValueName) VALUES ('HKLM\\Software\\Exemplu', 'v1'), ('HKLM\\Software\\Exemplu', 'v2')");
        Assert.Equal((0, 0, 2), Shown(db));
        Assert.Equal((0, 0, 2), Shown(Start()));
    }

    /// <summary>
    /// Version 1.0.0 empties its tables, hashes the files and only then stores rows. A page read in between finds nothing new; without a registry value of before, its first rows then look
    /// like a further part of an import that was begun (review R13A, H1: 300 events of another station were shown together with the 5,000 of the case, without a word).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_page_read_while_version_1_0_0_hashes_its_files_does_not_mix_the_two_imports(bool emptiedBefore)
    {
        var db = Start();
        if (emptiedBefore) db.ClearDatabase();                      // as every import and every case does
        db.SaveEvents(Events("caz", 5000));                         // a .evtx file: no registry value
        db.SaveTimeline(Rows("caz", 5000));
        _old.InitializeDatabase();
        OldClears();
        Assert.Equal((5000, 5000, 0), Shown(db));                   // it has stored nothing yet: what is here is still whole
        Assert.False(db.OlderVersionReplacedTheData());
        OldSaves("alta", 300);
        Assert.Equal((300, 300, 0), Shown(db));
        Assert.Equal("alta: 300", Imports(db));
        Assert.True(db.OlderVersionReplacedTheData());
        OldSaves("alta2", 200);                                     // the next part of its import belongs to the first one
        Assert.Equal((500, 500, 0), Shown(db));
        Assert.Equal("alta: 300, alta2: 200", Imports(Start()));
        Assert.False(db.OlderVersionReplacedTheData());

        OldClears();                                                // its next import, again with a page read before its first rows
        Assert.Equal((500, 500, 0), Shown(db));
        OldSaves("b", 40);
        Assert.Equal((40, 40, 0), Shown(db));
        Assert.Equal("b: 40", Imports(Start()));
        Assert.True(db.OlderVersionReplacedTheData());
    }

    [Fact]
    public void Registry_values_that_version_1_0_0_stored_after_such_a_read_are_not_shown_beside_the_events_of_before()
    {
        var db = Start();
        db.ClearDatabase();
        db.SaveEvents(Events("caz", 1000));
        _old.InitializeDatabase();
        OldClears();
        Assert.Equal((1000, 0, 0), Shown(db));
        Run("INSERT INTO RegistryArtifacts (KeyPath, ValueName) VALUES ('HKLM\\Software\\Exemplu', 'v1'), ('HKLM\\Software\\Exemplu', 'v2')");
        Assert.Equal((0, 0, 2), Shown(db));
        Assert.True(db.OlderVersionReplacedTheData());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void That_an_import_or_a_case_without_events_was_replaced_is_said_too(bool withRegistryValue)
    {
        var db = Start();
        db.ClearDatabase();                                         // the pages say whose data they show, also when no event is in it
        if (withRegistryValue) db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = "HKLM\\Software\\Exemplu", ValueName = "caz" }]);
        Assert.Equal((0, 0, withRegistryValue ? 1 : 0), Shown(db));
        _old.InitializeDatabase();
        Assert.Equal((0, 0, withRegistryValue ? 1 : 0), Shown(db));
        Assert.False(db.OlderVersionReplacedTheData());
        OldClears();
        OldSaves("alta", 300);
        Assert.Equal((300, 300, 0), Shown(db));
        Assert.True(db.OlderVersionReplacedTheData());
    }

    [Fact]
    public void The_database_of_a_build_that_did_not_keep_whether_the_set_is_whole_keeps_its_rows_and_is_watched_from_then_on()
    {
        Import(Start(), "nou", 2000);
        Run("ALTER TABLE OlderTables DROP COLUMN Whole; UPDATE OlderTables SET SchemaVersion = (SELECT schema_version FROM pragma_schema_version)");
        var db = Start();
        Assert.Equal((2000, 2000, 1), Shown(db));
        Assert.False(db.OlderVersionReplacedTheData());
        Assert.Equal(1L, Run("SELECT Whole FROM OlderTables"));
        db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = "HKLM\\Software\\Exemplu", ValueName = "încă una" }]);
        Assert.Equal((2000, 2000, 2), Shown(db));                   // what this version stores itself is no sign of an older one
        Assert.False(db.OlderVersionReplacedTheData());
        Run("INSERT INTO Events (EventId, TimeCreated, Message) VALUES (1, '2026-12-01T00:00:00.0000000Z', 'alta 1')");
        Assert.Equal((1, 0, 2), Shown(db));
        Assert.True(db.OlderVersionReplacedTheData());
    }

    [Fact]
    public void The_part_already_converted_is_never_shown_as_everything_when_version_1_0_0_emptied_the_rest()
    {
        _old.InitializeDatabase();
        OldSaves("vechi", 10_000);
        ConvertUntil(7);
        _old.InitializeDatabase();
        OldClears();                                                // an import of files that hold nothing
        Assert.Equal((0, 0, 0), Shown(Start()));
    }
}
