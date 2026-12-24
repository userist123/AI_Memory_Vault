using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests;

/// <summary>The key file of the working database (DPAPI, this Windows account): reused at the next start, and refused when it is lost, empty or damaged.</summary>
public sealed class DatabaseKeyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-dbkey-" + Guid.NewGuid().ToString("N"));
    private string KeyPath => Path.Combine(_dir, "LogAnalyzer.key");

    public DatabaseKeyTests()
    {
        var db = new DatabaseService(_dir);
        db.InitializeDatabase();
        db.SaveEvents([new ParsedEvent { EventId = 4624, Message = "eveniment" }]);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void The_same_account_reads_the_database_again_and_the_key_is_not_stored_in_clear()
    {
        Assert.Equal(1, new DatabaseService(_dir).GetEventsCount(null!, null!, null!));
        var stored = File.ReadAllText(KeyPath);
        Assert.NotEqual(32, Convert.FromBase64String(stored).Length);
        Assert.Equal(32, Convert.FromBase64String(DpapiEncryptionService.Decrypt(stored)).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nu este base64")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]        // 32 bytes that this account never encrypted
    public void A_damaged_key_file_is_refused_and_recognised_as_unreadable(string content)
    {
        File.WriteAllText(KeyPath, content);
        var db = new DatabaseService(_dir);
        var ex = Assert.ThrowsAny<Exception>(db.InitializeDatabase);
        Assert.Contains("cheia bazei de lucru", db.WhyUnreadable(ex));
        db.SetAsideUnreadable();
        db.InitializeDatabase();
        Assert.Equal(0, db.GetEventsCount(null!, null!, null!));
        Assert.Single(Directory.GetFiles(_dir, "LogAnalyzer.key.necitibil-*"));
    }

    [Fact]
    public void A_lost_key_file_makes_the_database_unreadable_and_never_readable_with_another_key()
    {
        File.Delete(KeyPath);
        var db = new DatabaseService(_dir);
        var ex = Assert.ThrowsAny<Exception>(db.InitializeDatabase);
        Assert.Contains("altă cheie", db.WhyUnreadable(ex));
    }
}
