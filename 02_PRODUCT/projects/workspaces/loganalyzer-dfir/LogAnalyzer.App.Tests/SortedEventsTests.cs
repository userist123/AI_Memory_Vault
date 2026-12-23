using System.Diagnostics;
using System.IO;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.Testing;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.App.Tests;

/// <summary>A click on a header of „Jurnale Windows” orders all the stored events; until now it ordered the 100 rows of the page and looked as if the whole log were.</summary>
[Collection(HashSetsTests.Serial)]     // the memory measured is that of the whole process
public sealed class SortedEventsTests(ITestOutputHelper output) : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-sort-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_dir)) return;
        foreach (var file in Directory.EnumerateFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private DatabaseService Database()
    {
        var database = new DatabaseService(_dir, Key);
        database.InitializeDatabase();
        return database;
    }

    public static IEnumerable<object[]> Orders() => from column in Enum.GetValues<EventColumn>() from down in new[] { false, true } select new object[] { column, down };

    private static string? Value(ParsedEvent e, EventColumn column) => column switch
    {
        EventColumn.Level => e.Level, EventColumn.Provider => e.ProviderName, EventColumn.Station => e.MachineName, _ => null,
    };

    [Theory]
    [MemberData(nameof(Orders))]
    public void Every_column_orders_all_the_rows_and_loses_none(EventColumn column, bool descending)
    {
        var database = Database();
        var now = DateTime.UtcNow;
        database.SaveEvents(DatabaseSearchResultsTests.Events(new Random(20261222), 1500, now));
        var order = new EventOrder(column, descending);
        foreach (var (search, ids) in new (string, List<int>)[] { ("", []), ("logon", []), ("", [4624, 4688]), ("[FILTER:LEVELS:Critical,High;TIMEFRAME:7D]", []) })
        {
            var newest = database.GetEvents(int.MaxValue, 0, search, null!, ids).ToList();
            Assert.True(newest.Count > 200, "the filter leaves enough rows for more than one page");
            var pages = new List<ParsedEvent>();
            for (var offset = 0; offset < newest.Count; offset += 100) pages.AddRange(database.GetEvents(order, 100, offset, search, ids, CancellationToken.None));
            Assert.Equal(newest.Select(DatabaseSearchResultsTests.Row).Order(StringComparer.Ordinal), pages.Select(DatabaseSearchResultsTests.Row).Order(StringComparer.Ordinal));

            var place = newest.Select((e, i) => (Row: e, i)).GroupBy(x => DatabaseSearchResultsTests.Row(x.Row)).ToDictionary(g => g.Key, g => new Queue<int>(g.Select(x => x.i)));
            var at = pages.Select(e => place[DatabaseSearchResultsTests.Row(e)].Dequeue()).ToList();
            for (var i = 1; i < pages.Count; i++)
            {
                int compared = column switch
                {
                    EventColumn.Time => at[i - 1] < at[i] ? (descending ? 0 : 1) : (descending ? 1 : 0),        // the order that exists, or exactly the other way round
                    EventColumn.EventId => pages[i - 1].EventId.CompareTo(pages[i].EventId) * (descending ? -1 : 1),
                    _ => (string.IsNullOrWhiteSpace(Value(pages[i - 1], column)), string.IsNullOrWhiteSpace(Value(pages[i], column))) switch
                    {
                        (true, true) => 0, (true, false) => 1, (false, true) => -1,                              // rows without a value come last, both ways
                        _ => (column == EventColumn.Level ? EventOrder.SeverityOf(pages[i - 1].Level).CompareTo(EventOrder.SeverityOf(pages[i].Level))
                            : StringComparer.OrdinalIgnoreCase.Compare(Value(pages[i - 1], column), Value(pages[i], column))) * (descending ? -1 : 1),
                    },
                };
                Assert.True(compared <= 0, $"{order}: row {i} is before its place");
                if (compared == 0 && column != EventColumn.Time) Assert.True(at[i - 1] < at[i], $"{order}: rows {i - 1} and {i} have the same value and are not the newest first");
            }
            Assert.Equal(pages.Select(DatabaseSearchResultsTests.Row), order.Sort(newest).Select(DatabaseSearchResultsTests.Row));     // the list of the events of an alert, ordered in memory
        }
    }

    [Fact]
    public void Serious_levels_come_first_whatever_name_an_older_version_stored()
    {
        var database = Database();
        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        database.SaveEvents(new[] { "Information", null, "Warning", "Critical", "Verbose", "Eroare", "7" }.Select((level, i) => new ParsedEvent { EventId = i, Level = level, TimeCreated = at.AddMinutes(i) }));
        Assert.Equal(["Critical", "Error", "Warning", "Information", "Verbose", "7", null],
            database.GetEvents(new EventOrder(EventColumn.Level, true), 100, 0, "", [], CancellationToken.None).Select(e => e.Level));
    }

    /// <summary>The largest log the application is meant for has 200,000 events; the limit of the page is two seconds and 200 MB.</summary>
    [Fact]
    public void A_log_of_150000_events_is_ordered_by_any_column_in_less_than_two_seconds()
    {
        const int count = 150_000;
        var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var writer = Database();
        var programs = new[] { "cmd.exe", "powershell.exe", "svchost.exe", "winword.exe", "explorer.exe" };
        for (var part = 0; part < 10; part++)
            writer.SaveEvents(Enumerable.Range(part * count / 10, count / 10).Select(i => new ParsedEvent
            {
                EventId = (i * 7919 % 97) + 4600, TimeCreated = start.AddSeconds(i * 13 % 4_000_000), Level = new[] { "Information", "Warning", "Error", "Critical" }[i * 31 % 101 % 4],
                ProviderName = "Furnizor-" + i * 17 % 211, MachineName = "LAB-PC-" + i * 5 % 40, Message = $"A new process has been created. {programs[i % 5]} {i} " + new string('x', 150),
                XmlData = $"<Event><EventData><Data Name=\"NewProcessName\">C:\\Windows\\{programs[i % 5]}</Data><Data Name=\"SubjectUserName\">user{i % 60}</Data></EventData>{new string('y', 400)}</Event>",
            }));

        var database = new DatabaseService(_dir, Key);       // nothing in memory yet, as when the page is opened
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        long before = process.WorkingSet64, managed = GC.GetTotalMemory(true);
        var slowest = TimeSpan.Zero;
        foreach (var row in Orders())
        {
            var order = new EventOrder((EventColumn)row[0], (bool)row[1]);
            foreach (var offset in new[] { 0, count / 2, count - 100 })
            {
                var clock = WorkClock.StartNew();
                Assert.Equal(100, database.GetEvents(order, 100, offset, "", [], CancellationToken.None).Count);
                output.WriteLine($"{order.Column} {(order.Descending ? "descending" : "ascending")} from {offset}: {clock.ElapsedMilliseconds} ms");
                if (clock.Elapsed > slowest) slowest = clock.Elapsed;
            }
        }
        process.Refresh();
        long grown = (process.WorkingSet64 - before) / (1024 * 1024), kept = (GC.GetTotalMemory(true) - managed) / (1024 * 1024);
        output.WriteLine($"slowest {slowest.TotalMilliseconds:0} ms; the process grew {grown} MB, {kept} MB stay in memory");
        Assert.True(slowest < TimeSpan.FromSeconds(2), $"the slowest order took {slowest.TotalMilliseconds:0} ms");
        Assert.True(kept < 200 && grown < 200, $"the process grew {grown} MB, {kept} MB stay in memory");
    }
}
