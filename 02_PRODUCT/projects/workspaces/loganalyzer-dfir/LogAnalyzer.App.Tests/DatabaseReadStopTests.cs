using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A read a page does not want any more ends inside the database, not after it has read everything; the totals of an import are known without a read.</summary>
public sealed class DatabaseReadStopTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-stop-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseService _db;

    public DatabaseReadStopTests()
    {
        _db = new DatabaseService(_dir, Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        _db.InitializeDatabase();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void A_search_that_is_not_wanted_any_more_stops_in_the_middle_of_the_statement()
    {
        _db.SaveRegistryArtifacts(Enumerable.Range(0, 120_000).Select(i => new RegistryArtifact { Category = "Config", KeyPath = @"HKLM\Software\Exemplu\" + i, ValueName = "valoare" + i, ValueData = new string('d', 200) }));
        // a statement that does not listen runs to its end and gives a count, every time; one of ten is enough, whatever else the machine does
        var stopped = Enumerable.Range(0, 10).Any(_ =>
        {
            using var stop = new CancellationTokenSource();
            var other = new Thread(() => { Thread.Sleep(20); stop.Cancel(); });
            other.Start();
            try { Assert.Equal(0, _db.GetRegistryArtifactsCount("nu există", stop.Token)); return false; }
            catch (OperationCanceledException) { return true; }
            finally { other.Join(); }
        });
        Assert.True(stopped, "no search was stopped before its end");
    }

    [Fact]
    public void A_read_that_was_replaced_before_it_began_reads_nothing()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetEvents(100, 0, "", "", [], stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetEventsCount("", "", [], stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetTimeline(100, 0, "", stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetTimelineCount("", stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetRegistryArtifacts(100, 0, "", stop.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => _db.GetUniqueHostsCount(stop.Token));
    }

    [Fact]
    public void The_totals_of_an_import_are_the_counts_of_the_database_and_are_not_guessed_before()
    {
        Assert.Null(_db.KnownTotals);   // an earlier session may have left rows: nothing is said before they are counted
        _db.SaveEvents([new ParsedEvent { EventId = 1, MachineName = "A" }]);
        Assert.Null(_db.KnownTotals);
        _db.ClearDatabase();
        Assert.Equal((0, 0, 0), Totals());
        _db.SaveEvents([new ParsedEvent { EventId = 1, MachineName = "A" }, new ParsedEvent { EventId = 2, MachineName = "a" }, new ParsedEvent { EventId = 3 }]);
        _db.SaveEvents([new ParsedEvent { EventId = 4, MachineName = "A" }]);
        _db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = "k" }, new RegistryArtifact()]);
        Assert.Equal((4, 2, 2), Totals());
        Assert.Equal((_db.GetEventsCount(null!, null!, null!), _db.GetRegistryArtifactsCount(null!), _db.GetUniqueHostsCount()), Totals());

        // a batch that fails is not in the database and not in the totals
        Assert.Throws<InvalidOperationException>(() => _db.SaveEvents(Enumerable.Range(0, 3).Select(i => i < 2 ? new ParsedEvent { EventId = i } : throw new InvalidOperationException())));
        Assert.Equal((4, 2, 2), Totals());
        Assert.Equal(4, _db.GetEventsCount(null!, null!, null!));

        (int, int, int) Totals() => _db.KnownTotals is { } t ? (t.Events, t.RegistryValues, t.Hosts) : (-1, -1, -1);
    }
}
