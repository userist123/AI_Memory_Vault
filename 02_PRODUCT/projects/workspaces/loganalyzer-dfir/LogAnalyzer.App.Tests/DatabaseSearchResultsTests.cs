using System.Globalization;
using System.IO;
using System.Text;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The events and the timeline are searched outside SQL. The same rows go into a database of version 1.0.0 and into one of today and both are asked the same questions (letters in both
/// cases, Romanian letters, the wildcards and quotes of SQL, all filters of the page): the filters, the order and the pages have to be those of version 1.0.0. What "holds the text" means
/// changed since: capitals and diacritics do not matter, % and _ are characters, the fields of an event are searched too. The old database gets that meaning as its LIKE, written here a
/// second time in the plainest way (<see cref="Holds"/>).
/// </summary>
public sealed class DatabaseSearchResultsTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-search-" + Guid.NewGuid().ToString("N"));
    private string OldDir => Path.Combine(_dir, "old");
    private string NewDir => Path.Combine(_dir, "new");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // ---- today's meaning, for the old database. It ends a text at its first NUL, so there a NUL is another character; and it has no fields, so they stand after the text of the event.

    private const char Nul = '\uE000', Fields = '\uE002', NoText = '\uE003';

    private static string Plain(string text) => string.Concat(text.EnumerateRunes()
        .SelectMany(r => (r.Value is 0xFFFE or 0xFFFF ? r.ToString() : r.ToString().Normalize(NormalizationForm.FormD)).EnumerateRunes().Where(p => Rune.GetUnicodeCategory(p) != UnicodeCategory.NonSpacingMark))
        .Select(r => Rune.ToLowerInvariant(r).ToString()));

    private static bool Holds(string pattern, string? value)
    {
        var typed = Plain(pattern[1..^1].Split(Nul)[0]);
        return value is not null && typed.Length > 0 && Plain(value).Contains(typed, StringComparison.Ordinal);
    }

    /// <summary>The same, over a whole row.</summary>
    internal static bool Holds(string typed, ParsedEvent e) =>
        new[] { e.Message, e.ProviderName, e.MachineName, e.EventId.ToString(CultureInfo.InvariantCulture), string.IsNullOrEmpty(e.XmlData) ? null : e.XmlData["<Event>".Length..^"</Event>".Length] }.Any(t => Holds($"%{typed}%", t));
    internal static bool Holds(string typed, TimelineItem t) => new[] { t.Description, t.Category, t.UserOrHost }.Any(v => Holds($"%{typed}%", v));

    private static DatabaseOfVersion100 Old(string dir) => new(dir, Key, connection => connection.CreateFunction("like", (string pattern, string? value) => Holds(pattern, value)));

    private static string? In(string? text) => text?.Replace('\0', Nul);
    private static string? Out(string? text) => text?.Replace(Nul, '\0');

    private static ParsedEvent In(ParsedEvent e) => new()
    {
        EventId = e.EventId, TimeCreated = e.TimeCreated, ProviderName = In(e.ProviderName), Level = e.Level, MachineName = e.MachineName, XmlData = In(e.XmlData), OfficialDescription = In(e.OfficialDescription),
        TacticalExample = e.TacticalExample, ReferenceUrl = e.ReferenceUrl, PotentialCriticality = e.PotentialCriticality,
        Message = (In(e.Message) ?? NoText.ToString()) + (string.IsNullOrEmpty(e.XmlData) ? "" : Fields + In(e.XmlData)!["<Event>".Length..^"</Event>".Length]),
    };

    private static ParsedEvent Out(ParsedEvent e)
    {
        var text = e.Message!.Split(Fields)[0];
        (e.ProviderName, e.XmlData, e.OfficialDescription, e.Message) = (Out(e.ProviderName), Out(e.XmlData), Out(e.OfficialDescription), text.Length == 1 && text[0] == NoText ? null : Out(text));
        return e;
    }

    private static TimelineItem In(TimelineItem t) => new() { Timestamp = t.Timestamp, Source = t.Source, Category = In(t.Category)!, Severity = t.Severity, MitreTags = t.MitreTags, UserOrHost = t.UserOrHost, Description = In(t.Description)! };
    private static TimelineItem Out(TimelineItem t) { (t.Category, t.Description) = (Out(t.Category)!, Out(t.Description)!); return t; }

    // İ and the Kelvin sign are i and k in a comparison that knows Unicode; U+FFFE, U+FFFF and half a surrogate pair are no characters
    private static readonly string[] Words =
    [
        "logon", "Logon", "LOGON", "winword.exe", "raport_42", "raport 42", "raportX42", "100%", "100 %", "Ștefan", "ștefan", "Ştefan", "ȚURCANU", "Țurcanu", "Ţurcanu", "ăâîșț", "ĂÂÎȘȚ",
        "'", "\"", "\\", @"C:\Temp\", "[a]", "a", "A", "b", "B", "ab", "_", "%", "-", " ", "  ", "\r\n", "\t", "\0", "\uFFFD", "\uFFFE", "\uFFFF", "😀", "\uD83D", "\uDE00", "İ", "ı", "\u212A", "k", "@", "`", "{", "z", "Z",
    ];

    private static string Text(Random r, int words) => string.Concat(Enumerable.Range(0, r.Next(words + 1)).Select(_ => Words[r.Next(Words.Length)]));
    private static T Pick<T>(Random r, params T[] of) => of[r.Next(of.Length)];

    private static DateTime Time(Random r, DateTime now)
    {
        if (r.Next(40) == 0) return default;
        // few different instants (their rows keep the order in which they were saved), none near the limits of "the last 24 hours" and "the last 7 days"
        var utc = now.AddMinutes(-37 * r.Next(-3, 400) - 11);
        foreach (var limit in new[] { now.AddDays(-1), now.AddDays(-7) }) if ((utc - limit).Duration() < TimeSpan.FromMinutes(10)) utc = utc.AddMinutes(25);
        return r.Next(3) switch { 0 => utc, 1 => utc.ToLocalTime(), _ => DateTime.SpecifyKind(utc, DateTimeKind.Unspecified) };
    }

    internal static List<ParsedEvent> Events(Random r, int count, DateTime now) => [.. Enumerable.Range(0, count).Select(i => new ParsedEvent
    {
        EventId = Pick(r, 4624, 4625, 4688, 1, 46, 0, -4624, 7045), TimeCreated = Time(r, now),
        ProviderName = Pick(r, null, "", "Microsoft-Windows-Security-Auditing", "Serviciu Ștefan", "p_1", "p%1", "logon\0ascuns", "a"),
        Level = Pick(r, "Error", "Critical", "Warning", "Information", "Verbose", null, "", "High", "error", "Eroare"),
        MachineName = Pick(r, "LAB-PC", "lab-pc", null, "ȘTEFAN-PC", "PC_2"),
        Message = r.Next(12) == 0 ? null : Text(r, 12), XmlData = Pick(r, null, "", "<Event>" + Text(r, 6) + "</Event>"), OfficialDescription = Pick(r, null, "logon", Text(r, 3)),
        TacticalExample = Pick(r, null, "winword"), ReferenceUrl = Pick(r, null, "https://exemplu.ro/" + i), PotentialCriticality = Pick(r, null, "", "T1110"),
    })];

    internal static List<TimelineItem> Items(Random r, int count, DateTime now) => [.. Enumerable.Range(0, count).Select(_ => new TimelineItem
    {
        Timestamp = Time(r, now), Source = Pick(r, "EVTX", "logon", ""), Category = Pick(r, "EID 4624", "EID 4625", "Ștefan", "a_b", "", Text(r, 2)), Severity = Pick(r, "High", "Critic", "Informativ", "Medium", null, "Info", "high"),
        MitreTags = Pick(r, null, "T1059", "logon"), UserOrHost = Pick(r, "LAB-PC", "Ștefan", "", "100%"), Description = Text(r, 12),
    })];

    internal static string Row(ParsedEvent e) => string.Join('\u0001', e.EventId, e.TimeCreated.Ticks, e.TimeCreated.Kind, S(e.ProviderName), S(e.Level), S(e.MachineName), S(e.Message), S(e.XmlData),
        S(e.OfficialDescription), S(e.TacticalExample), S(e.ReferenceUrl), S(e.PotentialCriticality));
    internal static string Row(TimelineItem t) => string.Join('\u0001', t.Timestamp.Ticks, t.Timestamp.Kind, S(t.Source), S(t.Category), S(t.Severity), S(t.MitreTags), S(t.UserOrHost), S(t.Description));
    private static string S(string? text) => text is null ? "null" : "=" + text;

    private static readonly string[] Filters =
    [
        "[FILTER:LEVELS:High]", "[FILTER:LEVELS:Critical,Medium]", "[FILTER:LEVELS:critical,HIGH,Medium,Info]", "[FILTER:LEVELS:]", "[FILTER:LEVELS:altul]", "[FILTER:EVENTIDS:4624]", "[FILTER:EVENTIDS:4625,1,x,-4624]",
        "[FILTER:EVENTIDS:]", "[FILTER:TIMEFRAME:24H]", "[FILTER:TIMEFRAME:7D]", "[FILTER:TIMEFRAME:30D]", "[FILTER:LEVELS:High,Info;EVENTIDS:4688,4624;TIMEFRAME:7D]", "[FILTER:LEVELS:Medium;TIMEFRAME:24H]",
    ];

    private static readonly string?[] Questions =
    [
        null, "", " ", "\t\r\n", "%", "%%", "_", "__", "_%_", "%a", "a%", "a%b", "a%%b", "a_b", "%_a", "100%", "100% ", "raport_42", "raport%42", "_aport", "raport__", "'", "''", "\"", "\\", "' OR 1=1 --", "x%' OR 1=1 --",
        "[", "]", "[a]", "*", "?", "logon", "LoGoN", "ș", "Ș", "ş", "ștefan", "ŞTEFAN", "țurcanu", "ĂÂÎ", "i", "İ", "ı", "k", "K", "\u212A", "😀", "\uD83D", "\uFFFD", "\uFFFE", "\uFFFD_", "46", "4624", "-", "-46", "624", "LAB-PC", "pc",
        "p_1", "p%1", "ascuns", "\0", "a\0", "a\0b", "_\0", "%\0", "a%\0", "%a\0", "logon\0", "  logon", "logon ", "@", "`", "{", "[FILTER:", "[FILTER:]a", "[FILTER:LEVELS:High", "[FILTER:LEVELS:High] logon ", "[filter:levels:high]",
        "[FILTER:LEVELS:High]]", "[FILTER:TIMEFRAME:7D]%", "[FILTER:LEVELS:High:Info]a", "[FILTER:X:Y]b",
    ];

    // the first page or the last, and one of: a page in the middle, a page after the end, two that are no page
    private static (int Limit, int Offset)[] PagesOf(Random r, int count) =>
        [r.Next(2) == 0 ? (40, 0) : (40, (Math.Max(count, 1) - 1) / 40 * 40), Pick(r, (9, count / 2), (9, count / 3), (9, 2 * count / 3), (5, count), (-1, 0), (3, -5))];

    private static IEnumerable<string?> Asked(Random r, List<string> texts) => Questions.Concat(Filters).Concat(Enumerable.Range(0, 260).Select(_ =>
    {
        // a piece of a text that is there, now and then with a wildcard or another case in it; or words that may be nowhere
        var text = r.Next(4) == 0 ? Text(r, 3) : texts[r.Next(texts.Count)];
        if (text.Length > 0) { var from = r.Next(text.Length); text = text.Substring(from, Math.Min(r.Next(1, 14), text.Length - from)); }
        if (text.Length > 0 && r.Next(3) == 0) { var at = r.Next(text.Length); text = text[..at] + Pick(r, "%", "_", "%%", "_%") + text[(at + r.Next(2))..]; }
        if (r.Next(4) == 0) text = r.Next(2) == 0 ? text.ToUpperInvariant() : text.ToLowerInvariant();
        return (r.Next(3) == 0 ? Filters[r.Next(Filters.Length)] : "") + text;
    }));

    [Theory]
    [InlineData(1)]      // more seeds when this code changes: 14 were run for each when it was written
    public void Every_search_filter_and_page_of_the_events_gives_the_rows_that_hold_the_text(int seed)
    {
        var r = new Random(seed);
        var now = DateTime.UtcNow;
        var old = Old(OldDir); old.InitializeDatabase();
        DatabaseService db = new(NewDir, Key); db.InitializeDatabase();
        var texts = new List<string>();
        foreach (var count in new[] { 1, 254, 255, 256, 3, 531 })                // blocks hold 255 rows
        {
            var rows = Events(r, count, now);
            texts.AddRange(rows.Select(e => e.Message).Concat(rows.Select(e => e.ProviderName)).OfType<string>().Where(t => t.Length > 0));
            old.SaveEvents(rows.Select(In)); db.SaveEvents(rows);
        }
        Assert.Equal(old.GetUniqueHostsCount(), db.GetUniqueHostsCount());
        var hits = 0;
        foreach (var search in Asked(r, texts))
        {
            var ids = Pick(r, null, null, null, [], [4624, 1], new List<int> { 7045, 99999 });
            var asked = $"\"{search?.Replace("\0", "<NUL>")}\" ({string.Join(",", search?.Select(c => ((int)c).ToString("X4")) ?? [])}), ids {(ids is null ? "-" : string.Join(",", ids))}";
            var expected = old.GetEventsCount(In(search)!, null!, ids!);
            Assert.True(expected == db.GetEventsCount(search!, null!, ids!), $"{asked}: {expected} rows expected, now {db.GetEventsCount(search!, null!, ids!)}");
            foreach (var (limit, offset) in PagesOf(r, expected))
            {
                List<string> before = [.. old.GetEvents(limit, offset, In(search)!, null!, ids!).Select(e => Row(Out(e)))], after = [.. db.GetEvents(limit, offset, search!, null!, ids!).Select(Row)];
                Assert.True(before.SequenceEqual(after), $"{asked}, {limit} rows from {offset}:\n{string.Join("\n", before)}\n--- now\n{string.Join("\n", after)}");
            }
            if (expected > 0 && expected < 1300 && !string.IsNullOrWhiteSpace(search)) hits++;
        }
        Assert.True(hits > 150, $"only {hits} questions had an answer that is not empty and not everything");
    }

    [Theory]
    [InlineData(1)]      // more seeds when this code changes: 14 were run for each when it was written
    public void Every_search_filter_and_page_of_the_timeline_gives_the_rows_that_hold_the_text(int seed)
    {
        var r = new Random(seed);
        var now = DateTime.UtcNow;
        var old = Old(OldDir); old.InitializeDatabase();
        DatabaseService db = new(NewDir, Key); db.InitializeDatabase();
        var texts = new List<string>();
        foreach (var count in new[] { 255, 2, 511, 254, 278 })
        {
            var rows = Items(r, count, now);
            texts.AddRange(rows.Select(t => t.Description).Concat(rows.Select(t => t.Category)).Where(t => t.Length > 0));
            old.SaveTimeline(rows.Select(In)); db.SaveTimeline(rows);
        }
        var hits = 0;
        foreach (var search in Asked(r, texts))
        {
            var asked = $"\"{search?.Replace("\0", "<NUL>")}\" ({string.Join(",", search?.Select(c => ((int)c).ToString("X4")) ?? [])})";
            var expected = old.GetTimelineCount(In(search)!);
            Assert.True(expected == db.GetTimelineCount(search!), $"{asked}: {expected} rows expected, now {db.GetTimelineCount(search!)}");
            foreach (var (limit, offset) in PagesOf(r, expected))
            {
                List<string> before = [.. old.GetTimeline(limit, offset, In(search)!).Select(t => Row(Out(t)))], after = [.. db.GetTimeline(limit, offset, search!).Select(Row)];
                Assert.True(before.SequenceEqual(after), $"{asked}, {limit} rows from {offset}:\n{string.Join("\n", before)}\n--- now\n{string.Join("\n", after)}");
            }
            if (expected > 0 && expected < 1300 && !string.IsNullOrWhiteSpace(search)) hits++;
        }
        Assert.True(hits > 150, $"only {hits} questions had an answer that is not empty and not everything");
    }

    [Fact]
    public void A_text_matches_exactly_when_sqlite_says_that_it_is_like_it()
    {
        // short texts over few characters, so that signs, ends, repeated letters and characters of several bytes meet in every way; what a person types is escaped for LIKE. SQLite knows only
        // the capitals of A-Z and ends a text at a NUL: the letters where it differs are in SearchMeaningTests
        string[] characters = ["a", "A", "b", "ș", "😀", "\uFFFD", "\uD83D", "%", "_", "\\", "[", "]"];
        var r = new Random(5);
        SQLitePCL.Batteries_V2.Init();
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT $value LIKE $pattern ESCAPE '\\'";
        var value = command.Parameters.Add("$value", SqliteType.Text);
        var pattern = command.Parameters.Add("$pattern", SqliteType.Text);
        int matched = 0;
        for (var i = 0; i < 60_000; i++)
        {
            string text = string.Concat(Enumerable.Range(0, r.Next(12)).Select(_ => Pick(r, characters))), typed = string.Concat(Enumerable.Range(0, 1 + r.Next(3)).Select(_ => Pick(r, characters)));
            (value.Value, pattern.Value) = (text, $"%{typed.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%");
            var expected = Convert.ToInt64(command.ExecuteScalar()) == 1;
            Assert.True(expected == new LikePattern(typed).Matches(text), $"text {Codes(text)}, typed {Codes(typed)}: SQLite says {expected}");
            if (expected) matched++;
        }
        Assert.InRange(matched, 5_000, 50_000);
        static string Codes(string text) => string.Join(' ', text.Select(c => ((int)c).ToString("X4")));
    }
}
