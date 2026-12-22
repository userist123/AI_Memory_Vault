using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The level of an event does not depend on the language of Windows.</summary>
public class EventLevelTests
{
    [Theory]
    [InlineData((byte)0, "Information")]
    [InlineData((byte)1, "Critical")]
    [InlineData((byte)2, "Error")]
    [InlineData((byte)3, "Warning")]
    [InlineData((byte)4, "Information")]
    [InlineData((byte)5, "Verbose")]
    [InlineData((byte)16, "16")]
    public void The_level_comes_from_the_number(byte number, string expected) => Assert.Equal(expected, EventLevels.FromNumber(number));

    [Theory]
    [InlineData("Critic", "Critical")]
    [InlineData("Eroare", "Error")]
    [InlineData("Avertisment", "Warning")]
    [InlineData("Informații", "Information")]
    [InlineData("Warnung", "Warning")]
    [InlineData("Info", "Information")]
    [InlineData("High", "High")]
    public void A_translated_name_is_held_as_the_invariant_value(string name, string expected) => Assert.Equal(expected, new ParsedEvent { Level = name }.Level);

    [Fact]
    public void The_evtx_parser_does_not_read_the_translated_name()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.Infrastructure"))) dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.Infrastructure", "Parsers", "EvtxParser.cs"));
        Assert.DoesNotContain("record.LevelDisplayName", code);
        Assert.Contains("EventLevels.FromNumber(record.Level)", code);
    }

    [Theory]
    [InlineData("Critical", "Critic")]
    [InlineData("High", "Eroare")]
    [InlineData("Medium", "Avertisment")]
    [InlineData("Info", "Informații")]
    public void The_severity_filter_finds_rows_stored_with_romanian_names(string filter, string stored)
    {
        var dir = Directory.CreateTempSubdirectory("la-level").FullName;
        try
        {
            var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
            var db = new DatabaseService(dir, key);
            db.InitializeDatabase();
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(dir, "LogAnalyzer.db")};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(key).ToLowerInvariant()}'\";";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "INSERT INTO Events (EventId, TimeCreated, Level) VALUES (1, '2026-12-01T10:00:00.0000000Z', $l)";   // as version 1.0.0 wrote it
                cmd.Parameters.AddWithValue("$l", stored);
                cmd.ExecuteNonQuery();
            }
            var rows = db.GetEvents(10, 0, $"[FILTER:LEVELS:{filter}]", "", []).ToList();
            Assert.Single(rows);
            Assert.Equal(EventLevels.Canonical(stored), rows[0].Level);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(dir, true); }
    }
}
