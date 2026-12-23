using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The event pages labelled local time "UTC", and the database kept local time with its offset, so the text order was not the time order in the repeated
/// hour at the end of daylight-saving time. The tests give the database its key (no DPAPI) and use explicit offsets: no result depends on the machine's zone.
/// </summary>
public sealed class EventPagesTimeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-h2-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private DatabaseService Db()
    {
        var db = new DatabaseService(_dir, _key);
        db.InitializeDatabase();
        return db;
    }

    private static ParsedEvent Ev(int id, DateTime time) => new() { EventId = id, TimeCreated = time, ProviderName = "p", MachineName = "LAB-PC", Level = "Information", Message = "m" + id };

    /// <summary>Puts a row in the database as the older version wrote it.</summary>
    private void InsertOld(int eventId, string timeCreated)
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_dir, "LogAnalyzer.db")};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(_key).ToLowerInvariant()}'\";";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "INSERT INTO Events (EventId, TimeCreated, Level, Message) VALUES ($id, $t, 'Information', 'old')";
        cmd.Parameters.AddWithValue("$id", eventId);
        cmd.Parameters.AddWithValue("$t", timeCreated);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void A_row_of_the_old_version_and_a_row_of_the_new_version_show_the_same_instant()
    {
        var db = Db();
        var instant = new DateTime(2026, 12, 22, 0, 15, 30, DateTimeKind.Utc).AddTicks(1234567);
        InsertOld(1, "2026-12-22T02:15:30.1234567+02:00");
        db.SaveEvents([Ev(2, instant.ToLocalTime())]);
        var rows = db.GetEvents(10, 0, null!, null!, null!).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal("2026-12-22T00:15:30.1234567Z", DateDisplay.IsoUtc(r.TimeCreated)));
        Assert.All(rows, r => Assert.Equal("22.12.2026 00:15:30", DateDisplay.Utc(r.TimeCreated)));
    }

    [Fact]
    public void The_repeated_hour_of_october_neither_collapses_nor_reverses_after_the_upgrade()
    {
        var db = Db();
        // Europe/Bucharest 2026-10-25: 03:30 (+03:00) is 00:30Z; one hour later the clock shows 03:30 (+02:00) = 01:30Z; 03:10 (+02:00) = 01:10Z
        InsertOld(1, "2026-10-25T03:30:00.0000000+03:00");
        InsertOld(2, "2026-10-25T03:10:00.0000000+02:00");
        InsertOld(3, "2026-10-25T03:30:00.0000000+02:00");
        db.InitializeDatabase();   // the upgrade at start-up
        var rows = db.GetEvents(10, 0, null!, null!, null!).ToList();
        Assert.Equal([3, 2, 1], rows.Select(r => r.EventId));
        Assert.Equal(["25.10.2026 01:30:00", "25.10.2026 01:10:00", "25.10.2026 00:30:00"], rows.Select(r => DateDisplay.Utc(r.TimeCreated)));
    }

    [Fact]
    public void Times_are_stored_as_utc_and_a_missing_time_stays_missing()
    {
        Assert.Equal("2026-12-22T00:15:30.0000000Z", StoredTime.Write(new DateTime(2026, 12, 22, 0, 15, 30, DateTimeKind.Utc)));
        Assert.EndsWith("Z", StoredTime.Write(DateTime.Now));
        var db = Db();
        db.SaveEvents([Ev(1, default)]);
        db.InitializeDatabase();
        var row = Assert.Single(db.GetEvents(10, 0, null!, null!, null!));
        Assert.Equal(default, row.TimeCreated);
        Assert.Equal(DateDisplay.UnknownTime, DateDisplay.Utc(row.TimeCreated));
        Assert.Null(DateDisplay.IsoUtc(row.TimeCreated));
    }

    [Fact]
    public void Paging_with_a_filter_is_limited_and_the_total_matches_the_filter()
    {
        var db = Db();
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        db.SaveEvents(Enumerable.Range(0, 250).Select(i => Ev(i % 2 == 0 ? 4624 : 4625, t.AddSeconds(i))));
        const string filter = "[FILTER:EVENTIDS:4625]";
        Assert.Equal(125, db.GetEventsCount(filter, null!, null!));
        Assert.Equal(100, db.GetEvents(100, 0, filter, null!, null!).Count());
        var last = db.GetEvents(100, 100, filter, null!, null!).ToList();
        Assert.Equal(25, last.Count);
        Assert.All(last, r => Assert.Equal(4625, r.EventId));
        Assert.Empty(db.GetEvents(-1, -5, filter, null!, null!));     // a negative LIMIT would mean "everything" in SQLite
    }

    [Fact]
    public void Search_text_is_a_parameter_and_provider_and_station_filters_find_their_rows()
    {
        var db = Db();
        db.SaveEvents([Ev(1, DateTime.UtcNow)]);
        Assert.Equal(0, db.GetEventsCount("x%' OR 1=1 --", null!, null!));
        Assert.Equal(1, db.GetEventsCount("LAB-PC", null!, null!));
        Assert.Equal(0, db.GetTimelineCount("x%' OR 1=1 --"));
    }

    [Fact]
    public void Severity_filters_apply_to_the_timeline_words_and_none_chosen_shows_nothing()
    {
        var db = Db();
        db.SaveTimeline([new TimelineItem { Timestamp = DateTime.UtcNow, Source = "EVTX", Category = "c", UserOrHost = "LAB-PC", Description = "d" }]);
        db.SaveEvents([Ev(1, DateTime.UtcNow)]);
        Assert.Equal(1, db.GetTimelineCount("[FILTER:LEVELS:High,Medium,Info]"));   // the default severity is "Informativ"
        Assert.Equal(0, db.GetTimelineCount("[FILTER:LEVELS:Critical]"));
        Assert.Equal(0, db.GetTimelineCount("[FILTER:LEVELS:]"));
        Assert.Equal(0, db.GetEventsCount("[FILTER:LEVELS:]", null!, null!));
    }

    [Fact]
    public void The_grids_label_utc_and_sort_by_the_time_itself()
    {
        var events = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "EventExplorerView.xaml"));
        Assert.Contains("{conv:ClockHeader 'Marcaj de timp'}", events);
        Assert.Contains("SortMemberPath=\"TimeCreated\"", events);
        Assert.Contains("{conv:TableTime TimeCreated}", events);
        var timeline = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "IncidentTimelineView.xaml"));
        Assert.DoesNotContain("HH:mm:ss}", timeline);
        Assert.Contains("ConverterParameter=UTC", timeline);
    }
}

internal static class AppSource
{
    public static string Dir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }
}
