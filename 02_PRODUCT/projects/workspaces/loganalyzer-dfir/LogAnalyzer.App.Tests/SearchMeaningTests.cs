using System.Diagnostics;
using System.IO;
using System.Text;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.Testing;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// „Nimic găsit” for something that is in the data is the worst answer of a search: „ștefan” did not find „Cont: Ștefan”, the parent program and the hash of a Sysmon event were not searched
/// at all, and „svc_sql” counted „svcasql” too.
/// </summary>
[Collection(HashSetsTests.Serial)]     // the last test measures time
public sealed class SearchMeaningTests(ITestOutputHelper output) : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-meaning-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_dir)) return;
        foreach (var file in Directory.EnumerateFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private DatabaseService Database()
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        return db;
    }

    private static int Events(DatabaseService db, string text)
    {
        // the count, the pages and the ordered pages of the same text say the same
        var count = db.GetEventsCount(text, null!, null!);
        Assert.Equal(count, db.GetEvents(1000, 0, text, null!, null!).Count());
        Assert.Equal(count, db.GetEvents(new LogAnalyzer.Core.Interfaces.EventOrder(LogAnalyzer.Core.Interfaces.EventColumn.EventId, true), 1000, 0, text, null, CancellationToken.None).Count);
        return count;
    }

    public static TheoryData<string[]> SameLetters => new()
    {
        new[] { "stefan", "STEFAN", "ștefan", "Ștefan", "ȘTEFAN", "ştefan", "ŞTEFAN", "s\u0326tefan" },
        new[] { "turcanu", "Țurcanu", "ţurcanu", "ȚURCANU", "ŢURCANU" },
        new[] { "andre", "André", "ANDRÉ", "andré", "andre\u0301" },
        new[] { "muller", "Müller", "MÜLLER", "müller" },
        new[] { "faraiasi", "Fărâiași", "FĂRÂIAȘI", "fărâiaşi" },
        new[] { "инженер", "ИНЖЕНЕР" }, new[] { "σταθμος", "ΣΤΑΘΜΌΣ", "σταθμός" },
    };

    [Theory]
    [MemberData(nameof(SameLetters))]
    public void Capitals_and_diacritics_do_not_matter_on_either_side(string[] spellings)
    {
        var db = Database();
        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < spellings.Length; i++)
        {
            var said = spellings[i];
            db.SaveEvents([new ParsedEvent { EventId = 1, TimeCreated = at.AddMinutes(i), Message = $"Cont: {said}, sesiune nouă" }, new ParsedEvent { EventId = 2, TimeCreated = at, ProviderName = "Serviciul " + said },
                new ParsedEvent { EventId = 3, TimeCreated = at, MachineName = said + "-PC" }, new ParsedEvent { EventId = 4, TimeCreated = at, Message = "alt text", XmlData = $"<Event><EventData><Data Name='User'>LAB\\{said}</Data></EventData></Event>" },
                new ParsedEvent { EventId = 5, TimeCreated = at, Message = "nimic de găsit aici" }]);
            db.SaveTimeline([new TimelineItem { Timestamp = at, Source = "EVTX", Description = $"Cont: {said}" }, new TimelineItem { Timestamp = at, Source = "EVTX", UserOrHost = said, Description = "-" }]);
            db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = @"Software\" + said, ValueName = "a" }, new RegistryArtifact { KeyPath = "b", ValueName = said }, new RegistryArtifact { KeyPath = "c", ValueData = said },
                new RegistryArtifact { KeyPath = "d", Category = said }, new RegistryArtifact { KeyPath = "altceva" }]);
        }
        foreach (var typed in spellings)
        {
            Assert.Equal((typed, 4 * spellings.Length), (typed, Events(db, typed)));
            Assert.Equal((typed, 2 * spellings.Length), (typed, db.GetTimelineCount(typed)));
            Assert.Equal((typed, 4 * spellings.Length), (typed, db.GetRegistryArtifactsCount(typed)));
            Assert.Equal(4 * spellings.Length, db.GetRegistryArtifacts(1000, 0, typed).Count());
        }
    }

    [Fact]
    public void What_a_person_types_are_characters_not_wildcards()
    {
        var db = Database();
        string[] texts = ["contul svc_sql", "contul svcasql", "disc plin 100%", "disc plin 100 la sută", @"C:\Temp\a.txt", "[a] în paranteze", "rândul a", "o\0ascuns"];
        db.SaveEvents(texts.Select((t, i) => new ParsedEvent { EventId = i, Message = t }));
        db.SaveRegistryArtifacts(texts[..^1].Select(t => new RegistryArtifact { KeyPath = t }));
        foreach (var (typed, found) in new[] { ("svc_sql", 1), ("svcasql", 1), ("_", 1), ("%", 1), ("100%", 1), ("100", 2), ("%%", 0), ("[a]", 1), ("[", 1), ("]", 1), (@"\", 1), (@"\Temp\", 1), ("a_b", 0), ("a%b", 0), ("'", 0), ("' OR 1=1 --", 0) })
        {
            Assert.Equal((typed, found), (typed, Events(db, typed)));
            Assert.Equal((typed, found), (typed, db.GetRegistryArtifactsCount(typed)));
        }
        Assert.Equal(1, Events(db, "ascuns"));               // a NUL in a text of the evidence does not hide what follows it
        Assert.Equal(0, Events(db, "\u0301"));               // a mark alone is no letter: it does not find every row
    }

    private const string Sysmon = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-Sysmon' Guid='{5770385f-c22a-43e0-bf4c-06f5698ffbd9}'/><EventID>1</EventID>"
        + "<EventRecordID>9947110</EventRecordID><Channel>Canalul/Operational</Channel><Computer>LAB-PC</Computer><Security UserID='S-1-5-21-77-88-99-1001'/></System><EventData><Data Name='RuleName'>-</Data>"
        + "<Data Name='CommandLine'>\"C:\\Program Files\\Office\\WINWORD.EXE\" /n &quot;C:\\Users\\user\\ordin &amp; anexă.docm&quot; &lt;x&gt;</Data><Data Name='Hashes'>SHA256=5E8842E1AA6A2C7F0E9D11B2A3C4D5E6</Data>"
        + "<Data Name='ParentImage'>C:\\Windows\\explorer.exe</Data><Data Name='Note'>&#206;ncheiat &#x219;i &#39;semnat&#39;</Data></EventData></Event>";

    [Theory]
    [InlineData("winword", 1)]
    [InlineData("explorer.exe", 1)]
    [InlineData("5e8842e1aa6a2c7f0e9d11b2a3c4d5e6", 1)]
    [InlineData("SHA256=5E88", 1)]
    [InlineData("ParentImage", 1)]                       // the name of a field
    [InlineData("ordin & anexa.docm", 1)]                // written &amp; in the XML
    [InlineData("\" /n \"C:", 1)]                        // a quotation mark as itself and as &quot;
    [InlineData("<x>", 1)]
    [InlineData("încheiat și 'semnat'", 1)]              // characters written as their numbers
    [InlineData("S-1-5-21-77-88-99-1001", 1)]            // the account stands only in the part „System”
    [InlineData("9947110", 0)]                           // the number of the record is no field: „4711” would find it for an event 4711
    [InlineData("<Data", 0)]
    [InlineData("Data Name", 0)]
    [InlineData("schemas.microsoft.com", 0)]
    [InlineData("&quot;", 0)]
    [InlineData("userdoc", 0)]                           // two fields are not one text
    public void The_fields_of_an_event_are_searched_and_its_tags_are_not(string typed, int found)
    {
        var db = Database();
        db.SaveEvents(Enumerable.Range(0, 300).Select(i => new ParsedEvent
        {
            EventId = 1, Message = "un text", XmlData = i == 200 ? Sysmon : i % 7 == 0 ? null : i % 7 == 1 ? "" : "<Event><System><EventRecordID>" + i + "</EventRecordID></System><EventData><Data Name='A'>altă valoare</Data></EventData></Event>",
        }));
        Assert.Equal(found, Events(db, typed));
        if (found == 1) Assert.Equal(Sysmon, db.GetEvents(1, 0, typed, null!, null!).Single().XmlData);
    }

    [Theory]
    [InlineData("<UserData><LogFileCleared xmlns='http://x/y'><SubjectUserName>ionescu</SubjectUserName></LogFileCleared></UserData>", "ionescu", true)]
    [InlineData("<UserData><LogFileCleared xmlns='http://x/y'><SubjectUserName>ionescu</SubjectUserName></LogFileCleared></UserData>", "x/y", false)]
    [InlineData("<Task><Command>cmd /c a < b & c</Command></Task>", "a < b & c", true)]        // a row made from a table is not escaped
    [InlineData("<Task><Command>cmd <b>text</Command>", "text", true)]
    [InlineData("<Task Name=\"neterminat", "neterminat", true)]                                       // a tag that is never closed
    [InlineData("<![CDATA[cu <semne> &amp;]]>", "cu <semne> &amp;", true)]
    [InlineData("doar text", "doar", true)]
    [InlineData("a &nbsp; b &#0; c &#xD800; d &;", "&nbsp;", true)]
    [InlineData("<a/>", "a", false)]
    [InlineData("<", "<", true)]
    [InlineData("<a", "a", true)]
    [InlineData("</", "/", true)]
    [InlineData("<System/><Data>după</Data>", "dupa", true)]
    [InlineData("<System><Data>nu</Data></System><Data>da</Data>", "da", true)]
    [InlineData("<Event><System><Data>nu</Data></System><Data>da</Data></Event>", "nu", false)]
    [InlineData("<Event><System><EventID>7<Computer>nu</System><Data>da</Data></Event>", "da", true)]
    // only the part „System” right under „Event” has columns of its own: any other one was not written by Windows, and its text is searched (review R16A-L3)
    [InlineData("<System><Data>nu</Data></System><Data>da</Data>", "nu", true)]
    [InlineData("<Event><System><EventID>7</EventID></System><UserData><System>mimikatz</System></UserData></Event>", "mimikatz", true)]
    [InlineData("<Event><System><EventID>7</EventID></System><UserData><a><System x='mimikatz'/></a></UserData></Event>", "mimikatz", true)]
    [InlineData("<Event><System><EventID>7</EventID></System><System>mimikatz</System></Event>", "mimikatz", true)]
    [InlineData("<Event><System/><System>mimikatz</System></Event>", "mimikatz", true)]
    [InlineData("<Event><System><System>7</System>mimikatz</System></Event>", "mimikatz", true)]
    [InlineData("<Event><System><EventData><Data>mimikatz</Data></EventData></Event>", "mimikatz", true)]     // the part „System” never ends
    [InlineData("<Event><!-- mimikatz \"' --><EventData/></Event>", "mimikatz \"'", true)]
    [InlineData("<Event><System><!--mimikatz--></System></Event>", "mimikatz", true)]
    [InlineData("<Event><EventData><?a mimikatz '?></EventData></Event>", "mimikatz '", true)]
    [InlineData("<Event><EventData><!-- mimikatz", "mimikatz", true)]
    [InlineData("<Event><EventData><!DOCTYPE mimikatz>", "mimikatz", true)]
    [InlineData("<Event><EventData><![CDATA[mimikatz", "mimikatz", true)]
    public void Xml_of_any_shape_is_read_without_losing_text(string xml, string typed, bool found)
    {
        var db = Database();
        db.SaveEvents([new ParsedEvent { EventId = 7, Message = "-", XmlData = xml }]);
        Assert.Equal(found ? 1 : 0, Events(db, typed));
    }

    /// <summary>
    /// Review R16A-M1: one event, that an attacker can write into a log, ended every search with an error. The attributes of a tag that is never closed were written into the room twice; an
    /// instruction or a comment with an odd number of quotes, which are well-formed XML, look like such a tag.
    /// </summary>
    [Theory]
    [InlineData("<Event><EventData><a b=\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa logon\" c=\"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"")]
    [InlineData("<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><EventData><?a 'qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq logon' '?></EventData></Event>")]
    [InlineData("<Event><EventData><!-- 'qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq logon' \" --></EventData></Event>")]
    public void One_event_written_to_break_the_search_does_not_end_it(string xml)
    {
        var db = Database();
        db.SaveEvents([new ParsedEvent { EventId = 1, Message = "-", XmlData = "<Event><EventData><Data Name='LogonType'>3</Data></EventData></Event>" }, new ParsedEvent { EventId = 2, Message = "-", XmlData = xml },
            new ParsedEvent { EventId = 3, Message = "-", XmlData = "<Event><EventData><Data Name='A'>alt text</Data></EventData></Event>" }]);
        Assert.Equal(2, Events(db, "logon"));
        Assert.Equal(1, Events(db, "alt text"));
        Assert.Equal(0, Events(db, "nu este nicăieri"));
    }

    /// <summary>20,000 texts made of pieces of markup in any order, and 200 written to be as large as possible once read: none throws, none needs more room than it is given.</summary>
    [Fact]
    public void No_text_of_an_event_breaks_the_reading_of_its_fields()
    {
        string[] pieces = ["<", ">", "/", "'", "\"", "=", " ", "\t", "!", "?", "&", ";", "#", "--", "<!--", "-->", "<?", "?>", "<![cdata[", "]]>", "<system", "</system>", "<system>", "<event>", "</event>", "<event ", "security", "userid='",
            "xmlns='", "a", "b='", "&amp;", "&lt;", "&#9;", "&#xccb;", "&#3275;", "&#x1d160;", "&#0;", "&#xd800;", "&#99999999999;", "zebra", "ș", "\u09CB", "<a>", "</a>", "<a/>", "<a b='c'>"];
        var random = new Random(17);
        var texts = Enumerable.Range(0, 20_000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 40)).Select(_ => pieces[random.Next(pieces.Length)]))).ToList();
        string[] starts = ["<a", "<?a", "<!--", "<!", "<a>", "<system", "<event><system><security", "</a", "<![cdata[", "&#3275;"], repeated = [" b='&#3275;'", " b=\"x\"", "''", "&#xccb;", "<", "'\"", "\u09CB", "&", "<a b='c'", "x"], ends = ["", "'"];
        texts.AddRange(from start in starts from again in repeated from end in ends select start + string.Concat(Enumerable.Repeat(again, 400)) + end);
        Assert.Equal(20_200, texts.Count);
        var searches = new[] { "zebra", "x", "'", "\u09CB", "&" }.Select(t => new LikePattern(t)).ToList();
        foreach (var text in texts)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Span<int> starting = [0], lengths = [bytes.Length];
            using var folded = new FoldedTexts(bytes, starting, lengths);
            var xml = folded.Content.Slice(folded.Starts[0], folded.Lengths[0]);
            var room = new byte[xml.Length + EventXml.Room];
            Assert.InRange(EventXml.Fields(xml, room), 0, room.Length);
            foreach (var search in searches)
            {
                Span<bool> hit = [false];
                search.MarkFields(folded, [true], hit);
                // what is found in the fields is in the text; and an event without tags is searched whole
                if (!text.Contains('&') && hit[0]) Assert.True(search.Matches(text), text);
                if (!text.Contains('<') && !text.Contains('&')) Assert.Equal(search.Matches(text), hit[0]);
            }
        }
    }

    /// <summary>Well-formed events with the text in every place where XML can hold one: it is found, unless it stands in the part „System” that has columns of its own.</summary>
    [Fact]
    public void A_text_is_found_wherever_somebody_puts_it()
    {
        var random = new Random(170);
        string Tree(int depth, string? hold)
        {
            var name = new[] { "Data", "System", "Security", "UserData", "b" }[random.Next(5)];
            if (hold is not null && (depth == 0 || random.Next(3) == 0))
                return random.Next(6) switch
                {
                    0 => $"<{name}>{hold}</{name}>", 1 => $"<{name} a='1' b=\"{hold}\"/>", 2 => $"<!-- ' {hold} -->", 3 => $"<?a \" {hold}?>", 4 => $"<{name}><![CDATA[< {hold}]]></{name}>", _ => $"<{name} c='&quot;{hold}' ><x/></{name}>",
                };
            if (depth == 0) return "<x>1</x>";
            var at = random.Next(3);
            return $"<{name} n='v'>" + string.Concat(Enumerable.Range(0, 3).Select(i => i == at || random.Next(2) == 0 ? Tree(depth - 1, i == at ? hold : null) : "text")) + $"</{name}>";
        }
        var search = new LikePattern("Zebră");
        for (var i = 0; i < 3000; i++)
        {
            var inSystem = i % 5 == 0;
            var xml = $"<Event xmlns='x'><System><Provider Name='p'/>{(inSystem ? "<Computer>zebra</Computer>" : "<EventID>7</EventID>")}</System>{Tree(random.Next(5), inSystem ? null : "zebra")}</Event>";
            var bytes = Encoding.UTF8.GetBytes(xml);
            Span<int> starts = [0], lengths = [bytes.Length];
            using var folded = new FoldedTexts(bytes, starts, lengths);
            Span<bool> hit = [false];
            search.MarkFields(folded, [true], hit);
            Assert.True(hit[0] == !inSystem, xml);
        }
    }

    [Fact]
    public void Every_character_becomes_the_same_as_its_capital_and_its_small_letter_and_none_breaks_the_search()
    {
        Span<byte> one = stackalloc byte[64], other = stackalloc byte[64];
        for (var c = 0; c <= 0x10FFFF; c++)
        {
            if (!Rune.IsValid(c)) continue;
            var rune = new Rune(c);
            var length = LikePattern.Fold(rune, one);
            Assert.True(length <= LikePattern.LongestFolded, $"U+{c:X4} becomes {length} bytes");
            if (rune.IsBmp && c >= 0x80)
            {
                Assert.Equal(length, LikePattern.Fold(rune, other));                     // asked a second time, it comes from the table
                Assert.True(one[..length].SequenceEqual(other[..length]), $"U+{c:X4}");
            }
            if (c < 0x80 || Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;     // a mark alone becomes nothing (the capital of U+0345 is a letter)
            foreach (var same in new[] { Rune.ToUpperInvariant(rune), Rune.ToLowerInvariant(rune) })
            {
                var size = LikePattern.Fold(same, other);
                LikePattern.Fold(other[..size]);
                LikePattern.Fold(one[..length]);
                Assert.True(one[..length].SequenceEqual(other[..size]), $"U+{c:X4} and U+{same.Value:X4}");
            }
        }
        // a text of characters that get longer, next to plain ones
        var longer = string.Concat(Enumerable.Range(0, 5000).Select(i => "Ⱥ\u09CB" + (char)('a' + i % 26)));
        Assert.True(new LikePattern("ⱥ\u09CBz").Matches(longer));
        Assert.False(new LikePattern("zz").Matches(longer));
    }

    /// <summary>The largest log the application is meant for; a person waits for the answer. The worst case is a text that is nowhere: every field of every event is read.</summary>
    [Fact]
    public void A_text_that_is_nowhere_in_150000_events_is_answered_in_less_than_two_seconds()
    {
        const int count = 150_000;
        var writer = Database();
        var programs = new[] { "cmd.exe", "powershell.exe", "svchost.exe", "winword.exe", "explorer.exe" };
        var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var part = 0; part < 10; part++)
            writer.SaveEvents(Enumerable.Range(part * count / 10, count / 10).Select(i =>
            {
                string program = @"C:\Windows\System32\" + programs[i % 5], id = $"0x{i * 7919L:x}";
                return new ParsedEvent
                {
                    EventId = 4688, TimeCreated = start.AddSeconds(i), Level = "Information", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC-" + i % 40,
                    Message = $"A fost creat un proces nou. Subiect: cont user{i % 60}, ID conectare {id}. Informații despre proces: {program}, linie de comandă: {program} /c {i}" + (i % 1000 == 0 ? " pentru Ștefan" : ""),
                    XmlData = $"<Event><System><EventID>4688</EventID><EventRecordID>{i}</EventRecordID></System><EventData><Data Name='SubjectUserSid'>S-1-5-21-1-2-3-{i % 60}</Data><Data Name='SubjectUserName'>user{i % 60}</Data>"
                        + $"<Data Name='SubjectLogonId'>{id}</Data><Data Name='NewProcessId'>{id}</Data><Data Name='NewProcessName'>{program}</Data><Data Name='TokenElevationType'>%%1936</Data><Data Name='CommandLine'>&quot;{program}&quot; /c {i}</Data>"
                        + $"<Data Name='ParentProcessName'>{program}</Data><Data Name='Hashes'>SHA256={i * 2654435761L:X16}{i * 40503L:X16}{i:X16}</Data></EventData></Event>",
                };
            }));
        TimeSpan Fastest(string text, int found)
        {
            var best = TimeSpan.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var db = new DatabaseService(_dir, Key);
                db.GetEventsCount(null!, null!, null!);
                var clock = WorkClock.StartNew();
                Assert.Equal(found, db.GetEventsCount(text, null!, null!));
                if (clock.Elapsed < best) best = clock.Elapsed;
            }
            output.WriteLine($"„{text}”: {best.TotalMilliseconds:0} ms");
            return best;
        }
        var slowest = new[] { Fastest("nu există așa ceva", 0), Fastest("stefan", count / 1000), Fastest("ParentProcessName", count), Fastest("\" /c 4711", 11) }.Max();
        Assert.True(slowest < TimeSpan.FromSeconds(2), $"the slowest search took {slowest.TotalMilliseconds:0} ms");
    }
}
