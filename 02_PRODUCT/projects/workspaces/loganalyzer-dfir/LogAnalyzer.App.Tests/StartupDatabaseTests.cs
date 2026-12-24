using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A working database that can no longer be read (lost key, damaged file) must not stop every later start: the operator is asked, the old files are kept under another name
/// and a new database is created. Other failures are not answered with a new database.
/// </summary>
public sealed class StartupDatabaseTests : IDisposable
{
    private static readonly byte[] KeyA = [.. Enumerable.Repeat((byte)0xA1, 32)], KeyB = [.. Enumerable.Repeat((byte)0xB2, 32)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la_startdb_" + Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_dir, "LogAnalyzer.db");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void Fill(byte[] key)
    {
        var db = new DatabaseService(_dir, key);
        db.InitializeDatabase();
        db.SaveEvents([new ParsedEvent { EventId = 4624, TimeCreated = DateTime.UtcNow, ProviderName = "p", MachineName = "m", Message = "vechi" }]);
    }

    [Fact]
    public void A_readable_database_opens_without_a_question()
    {
        Fill(KeyA);
        var db = new DatabaseService(_dir, KeyA);
        Assert.True(StartupDatabase.Open(db, _ => throw new InvalidOperationException("no question expected"), _ => throw new InvalidOperationException("nothing to record")));
        Assert.Equal(1, db.GetEventsCount(null!, null!, null!));                              // the same key reads what an earlier run stored
    }

    [Fact]
    public void Refusing_the_replacement_changes_nothing_and_does_not_open_the_application()
    {
        Fill(KeyA);
        var before = File.ReadAllBytes(DbPath);
        Assert.False(StartupDatabase.Open(new DatabaseService(_dir, KeyB), _ => false, _ => throw new InvalidOperationException("nothing to record")));
        Assert.Equal(before, File.ReadAllBytes(DbPath));
        Assert.Empty(Directory.GetFiles(_dir, "*necitibil*"));
        Assert.Equal(1, new DatabaseService(_dir, KeyA).GetEventsCount(null!, null!, null!));
    }

    [Fact]
    public void With_the_agreement_of_the_operator_the_old_database_is_kept_aside_and_a_new_one_works()
    {
        Fill(KeyA);
        var before = File.ReadAllBytes(DbPath);
        string? asked = null; var recorded = new List<string>();
        var db = new DatabaseService(_dir, KeyB);
        Assert.True(StartupDatabase.Open(db, q => { asked = q; return true; }, recorded.Add));

        Assert.Contains("scris cu altă cheie", asked);
        Assert.Contains("Dosarele de caz", asked);
        Assert.Contains("nu se șterge", asked);
        Assert.Contains("scris cu altă cheie", Assert.Single(recorded));
        Assert.Equal(0, db.GetEventsCount(null!, null!, null!));                              // new and usable
        db.SaveEvents([new ParsedEvent { EventId = 1, Message = "nou" }]);
        Assert.Equal(1, db.GetEventsCount(null!, null!, null!));
        Assert.Equal(before, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_dir, "LogAnalyzer.db.necitibil-*"))));
    }

    [Fact]
    public void A_damaged_file_is_unreadable_too()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(DbPath, [.. Enumerable.Range(0, 8192).Select(i => (byte)(i * 7))]);
        Assert.True(StartupDatabase.Open(new DatabaseService(_dir, KeyA), _ => true, _ => { }));
    }

    [Fact]
    public void A_failure_that_is_not_the_content_of_the_database_is_never_answered_with_a_new_one()
    {
        Directory.CreateDirectory(DbPath);                                                   // the file cannot be opened at all
        Assert.ThrowsAny<Exception>(() => StartupDatabase.Open(new DatabaseService(_dir, KeyA), _ => throw new InvalidOperationException("no question expected"), _ => { }));
        Assert.True(Directory.Exists(DbPath));
        var db = new DatabaseService(_dir, KeyA);
        Assert.Null(db.WhyUnreadable(new Microsoft.Data.Sqlite.SqliteException("database is locked", 5)));
        Assert.Null(db.WhyUnreadable(new Microsoft.Data.Sqlite.SqliteException("database or disk is full", 13)));
        Assert.Null(db.WhyUnreadable(new IOException("x")));
    }
}
