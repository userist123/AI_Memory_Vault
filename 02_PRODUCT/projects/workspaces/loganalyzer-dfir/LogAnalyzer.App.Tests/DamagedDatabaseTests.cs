using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A damaged page of the working database is met by the first read, not by the start (which reads no rows). What fails says so in Romanian, wherever it is shown, and there is a way on: a new
/// import, or the old file set aside while the application runs (review R11A, M1).
/// </summary>
public sealed class DamagedDatabaseTests : IDisposable
{
    private const string Reason = "fișierul bazei de lucru este deteriorat";
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-damaged-" + Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "LogAnalyzer.db");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static List<ParsedEvent> Events(int count) => [.. Enumerable.Range(0, count).Select(i => new ParsedEvent
    {
        EventId = 4624, TimeCreated = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), ProviderName = "p", MachineName = "LAB-PC", Message = $"eveniment {i} " + new string('x', 300),
    })];

    /// <summary>A database of version 1.0.0 with one page in the middle overwritten; the start does not notice.</summary>
    private DatabaseService Damaged()
    {
        var old = new DatabaseOfVersion100(_dir, Key);
        old.InitializeDatabase();
        old.SaveEvents(Events(20_000));
        using (var file = new FileStream(DbPath, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Position = file.Length / 2 / 4096 * 4096 + 1000;
            file.Write(new byte[200]);
        }
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        return db;
    }

    [Fact]
    public void A_read_that_meets_the_damaged_page_says_it_in_Romanian()
    {
        var db = Damaged();
        Action[] reads = [() => db.GetEventsCount(null!, null!, null!), () => db.GetEvents(10, 0, null!, null!, null!), () => db.GetUniqueHostsCount()];
        foreach (var read in reads)
        {
            var error = Assert.ThrowsAny<Exception>(read);
            Assert.Equal((Reason, Reason), (error.Message, db.WhyUnreadable(error)));
            Assert.IsAssignableFrom<IOException>(error);             // what the callers that go on without the database already expect
        }
        Assert.Equal(0, db.GetTimelineCount(null!));                 // what is not damaged can be read
    }

    [Fact]
    public void A_new_import_works_in_a_damaged_database()
    {
        var db = Damaged();
        Assert.ThrowsAny<Exception>(() => db.GetEventsCount(null!, null!, null!));
        db.ClearDatabase();
        db.SaveEvents(Events(30));
        Assert.Equal(30, db.GetEventsCount(null!, null!, null!));
        Assert.Equal(30, new DatabaseService(_dir, Key).GetEventsCount(null!, null!, null!));
    }

    [Fact]
    public void The_damaged_file_can_be_set_aside_while_pages_go_on_asking()
    {
        var db = Damaged();
        Assert.ThrowsAny<Exception>(() => db.GetEventsCount(null!, null!, null!));
        using var over = new CancellationTokenSource();
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        var pages = Enumerable.Range(0, 3).Select(_ => Task.Factory.StartNew(() =>
        {
            while (!over.IsCancellationRequested)
                try { db.GetTimelineCount(null!); db.GetEventsCount(null!, null!, null!); }
                catch (Exception ex) { if (ex.Message != Reason) problems.Add(ex.GetType().Name + ": " + ex.Message); }
        }, TaskCreationOptions.LongRunning)).ToArray();
        db.SetAsideUnreadable();
        db.InitializeDatabase();
        db.SaveEvents(Events(5));
        Assert.Equal(5, db.GetEventsCount(null!, null!, null!));
        over.Cancel();
        Task.WaitAll(pages);
        Assert.Empty(problems.Distinct());
        Assert.Equal(5, new DatabaseService(_dir, Key).GetEventsCount(null!, null!, null!));
        Assert.True(new FileInfo(Assert.Single(Directory.GetFiles(_dir, "LogAnalyzer.db.necitibil-*"))).Length > 5_000_000);   // kept, not deleted
    }
}
