using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The library that encrypts the working database was changed on 2026-12-23: SQLCipher 4.5.2 (SQLitePCLRaw.bundle_e_sqlcipher 2.1.10, no longer maintained) to SQLite3 Multiple Ciphers.
/// The file stays in the format of SQLCipher 4, so a database that the old library wrote is opened, read and written on. Fixtures/baza_sqlcipher_4_5_2.bin was written by the
/// application at commit ccaa825e1 with the old library: three events, one value of the registry, one line of the timeline, all invented.
/// </summary>
public sealed class DatabaseOfTheOldLibraryTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Directory.CreateTempSubdirectory("la-old-library-").FullName;
    private string DbPath => Path.Combine(_dir, "LogAnalyzer.db");

    public DatabaseOfTheOldLibraryTests()
    {
        using var from = typeof(DatabaseOfTheOldLibraryTests).Assembly.GetManifestResourceStream("LogAnalyzer.App.Tests.Fixtures.baza_sqlcipher_4_5_2.bin")!;
        using var to = File.Create(DbPath);
        from.CopyTo(to);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>Opens a file by itself, not through the service.</summary>
    private static SqliteConnection Open(string path, byte[]? key)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        if (key != null) One(connection, DatabaseService.KeyOf(key));
        return connection;
    }

    private static object? One(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static object? IntegrityOf(string path, byte[]? key)
    {
        using var connection = Open(path, key);
        return One(connection, "PRAGMA integrity_check");
    }

    private static bool IsPlain(string path) => File.ReadAllBytes(path).AsSpan().StartsWith("SQLite format 3"u8);

    [Fact]
    public void A_database_written_by_the_old_library_is_read_and_written_on()
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();

        Assert.Equal(["Un serviciu a fost instalat", "Jurnalul de securitate a fost golit", "Autentificare eșuată pentru contul „operator”"],
            db.GetEvents(10, 0, null!, null!, null!).Select(e => e.Message));
        Assert.Equal("Autentificare eșuată", Assert.Single(db.GetTimeline(10, 0, null!)).Description);
        Assert.Equal(@"SYSTEM\CurrentControlSet\Services\Exemplu", Assert.Single(db.GetRegistryArtifacts(10, 0, null!)).KeyPath);
        Assert.Equal(1102, Assert.Single(db.GetEvents(10, 0, "golit", null!, null!)).EventId);

        db.SaveEvents([new ParsedEvent { EventId = 4720, TimeCreated = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc), ProviderName = "Microsoft-Windows-Security-Auditing", Message = "după schimbare" }]);
        Assert.Equal("după schimbare", new DatabaseService(_dir, Key).GetEvents(1, 0, null!, null!, null!).Single().Message);
        Assert.Equal(4, new DatabaseService(_dir, Key).GetEventsCount(null!, null!, null!));
    }

    /// <summary>Whoever takes the file without its key reads nothing of it, before and after this version wrote in it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Without_its_key_or_with_another_one_the_file_does_not_open(bool written)
    {
        if (written) new DatabaseService(_dir, Key).SaveEvents([new ParsedEvent { EventId = 1, TimeCreated = DateTime.UtcNow, Message = "Autentificare după schimbare" }]);

        Assert.All(Directory.GetFiles(_dir), file => Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf("Autentificare"u8)));
        Assert.False(IsPlain(DbPath));
        Assert.All(new byte[]?[] { null, [.. Key.Reverse()] }, other => Assert.Equal(26, Assert.Throws<SqliteException>(() => IntegrityOf(DbPath, other)).SqliteErrorCode));   // SQLITE_NOTADB
        Assert.Equal("ok", IntegrityOf(DbPath, Key));
    }

    /// <summary>A page changed on the disk is refused, not read as other rows: every page has its own HMAC.</summary>
    [Fact]
    public void A_changed_page_is_refused()
    {
        var bytes = File.ReadAllBytes(DbPath);
        bytes[5 * 4096 + 100] ^= 1;
        File.WriteAllBytes(DbPath, bytes);

        object? said = null;
        try { said = IntegrityOf(DbPath, Key); } catch (SqliteException) { }
        Assert.NotEqual("ok", said);
    }

    /// <summary>The key cannot be given to a file that ends before its salt: that is told, and not hidden behind the errors of a connection that stayed without a key (review R24, 1).</summary>
    [Fact]
    public void A_file_that_ends_before_its_salt_is_told_as_damaged_and_nothing_is_written_in_it()
    {
        byte[] cut = [1, 2, 3, 4, 5];
        File.WriteAllBytes(DbPath, cut);
        var db = new DatabaseService(_dir, Key);
        var error = Assert.Throws<SqliteException>(db.InitializeDatabase);
        Assert.Equal((522, "fișierul bazei de lucru este deteriorat"), (error.SqliteExtendedErrorCode, db.WhyUnreadable(error)));
        Assert.Equal(cut, File.ReadAllBytes(DbPath));
    }

    /// <summary>Two windows, or a window and its first reads, open a new database at the same moment: each gets it, none is told that it is damaged (review R23, 1).</summary>
    [Fact]
    public void Connections_that_open_a_new_database_at_the_same_moment_all_get_it()
    {
        for (int round = 0; round < 10; round++)
        {
            var dir = Path.Combine(_dir, "nou" + round);
            using var start = new Barrier(3);
            Task.WaitAll([.. Enumerable.Range(0, 3).Select(i => Task.Factory.StartNew(() =>
            {
                var db = new DatabaseService(dir, Key);
                start.SignalAndWait();
                db.SaveEvents([new ParsedEvent { EventId = i, TimeCreated = DateTime.UtcNow, Message = "m" }]);
            }, TaskCreationOptions.LongRunning))]);
            Assert.Equal(3, new DatabaseService(dir, Key).GetEventsCount(null!, null!, null!));
        }
    }

    /// <summary>The database of the versions before the encryption: everything in it is written in the new one, which nobody opens without the key.</summary>
    [Fact]
    public void A_database_without_a_key_is_copied_whole_into_an_encrypted_one()
    {
        string plain = Path.Combine(_dir, "fara_cheie.db"), encrypted = Path.Combine(_dir, "cifrata.db");
        using (var old = Open(plain, null))
            One(old, """"
                CREATE TABLE Events (Id INTEGER PRIMARY KEY AUTOINCREMENT, EventId INTEGER, Message TEXT);
                CREATE TABLE "alt ""nume""" (a TEXT, n REAL, b BLOB);
                CREATE INDEX idx_eid ON Events(EventId);
                CREATE VIEW Vechi AS SELECT Message FROM Events;
                CREATE TRIGGER la_scriere AFTER INSERT ON Events BEGIN UPDATE "alt ""nume""" SET n = n + 1; END;
                INSERT INTO "alt ""nume""" VALUES ('ș', 1.5, x'00ff');
                INSERT INTO Events (EventId, Message) VALUES (4625, 'eșuată'), (1102, 'golit');
                """");

        using (var connection = Open(encrypted, Key))
        {
            DatabaseService.CopyPlain(connection, plain);

            Assert.Equal("Events,alt \"nume\",idx_eid,Vechi,la_scriere", One(connection, "SELECT group_concat(name) FROM (SELECT name FROM sqlite_master WHERE name NOT LIKE 'sqlite%' ORDER BY rowid)"));
            Assert.Equal("1 4625 eșuată;2 1102 golit", One(connection, "SELECT group_concat(Id || ' ' || EventId || ' ' || Message, ';') FROM Events"));
            Assert.Equal("ș 3.5 00FF", One(connection, "SELECT a || ' ' || n || ' ' || hex(b) FROM \"alt \"\"nume\"\"\""));   // the trigger did not run again while the rows were copied
            One(connection, "INSERT INTO Events (EventId) VALUES (1)");
            Assert.Equal(3L, One(connection, "SELECT max(Id) FROM Events"));
            Assert.Equal(1L, One(connection, "SELECT count(*) FROM pragma_database_list"));
        }
        Assert.Equal("ok", IntegrityOf(encrypted, Key));
        Assert.False(IsPlain(encrypted));
        Assert.True(IsPlain(plain));
    }
}
