using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What was typed in the search box of File Explorer (WordWheelQuery), read from synthetic NTUSER hives.</summary>
public sealed class ExplorerSearchesTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("cautari_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static byte[] Order(params uint[] places) => [.. places.SelectMany(BitConverter.GetBytes)];
    private const uint End = 0xFFFFFFFF;

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill, string originalPath = @"C:\Users\user\NTUSER.DAT", Action<byte[]>? change = null)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        fill(root.Sub(UserActivity.SearchesKey));
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".DAT");
        root.Sub(@"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU").Value("a", RegfBuilder.String, "winver\\1");
        var bytes = RegfBuilder.Build(root, "NTUSER.DAT");
        change?.Invoke(bytes);
        File.WriteAllBytes(file, bytes);
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = "ntuser_hive", StoredPath = file, OriginalPath = originalPath };
        var sink = new ListSink();
        var r = new UserHiveParser().Parse(item, file, sink, default);
        Assert.Contains(sink.Events, e => e.Source == "RunMRU");   // the rest of the hive is read, whatever is in this key
        return (sink.Events.Where(e => e.Source == UserActivityAnalysis.Searches).ToList(), r);
    }

    private static byte[] Text(string s) => System.Text.Encoding.Unicode.GetBytes(s + "\0");

    [Fact]
    public void The_searches_come_in_the_order_of_the_list_and_only_the_newest_has_a_time()
    {
        var (rows, r) = Parse(k =>
        {
            k.Value("0", RegfBuilder.Binary, Text("salarii 2026"));
            k.Value("1", RegfBuilder.Binary, Text("plan secret"));
            k.Value("2", RegfBuilder.Binary, Text("*.docx"));
            k.Value("MRUListEx", RegfBuilder.Binary, Order(2, 0, 1, End));
        });
        Assert.Equal(["*.docx", "salarii 2026", "plan secret"], rows.Select(e => e.Fields["SearchedText"]));
        Assert.Equal([T0, null, null], rows.Select(e => e.Time.Utc?.UtcDateTime));
        Assert.Equal("Text căutat în File Explorer, păstrat în profilul „user” (poziția 1 în listă): „*.docx”. Nu arată ce s-a găsit sau s-a deschis.", rows[0].Summary);
        Assert.Equal("Text căutat în File Explorer, păstrat în profilul „user” (poziția 2 în listă): „salarii 2026”. Nu arată ce s-a găsit sau s-a deschis.", rows[1].Summary);
        Assert.Equal("Căutări în Explorer: ultima scriere a cheii (ora celei mai noi intrări)", TimeSources.Ro(rows[0].TimeSemantics));
        Assert.Equal("Căutări în Explorer: fără oră proprie (numai cea mai nouă intrare are ora cheii)", TimeSources.Ro(rows[1].TimeSemantics));
        Assert.All(rows, e => Assert.Equal(("user", "", ""), (e.User, e.Path, e.Process)));
        Assert.Equal(@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\WordWheelQuery\2", rows[0].Locator);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == UserActivityAnalysis.Searches);
    }

    /// <summary>The first number of the list is the newest search. When nothing says which it is, no search gets the time of the key.</summary>
    [Theory]
    [InlineData(new byte[] { 1, 0, 0 }, 0)]                                                    // shorter than one number
    [InlineData(new byte[0], 0)]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 0)]                                     // an empty list
    [InlineData(new byte[] { 7, 0, 0, 0, 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF }, 0)]             // the newest has no value
    [InlineData(new byte[] { 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF }, 1)] // repeated
    [InlineData(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0, 9, 9 }, 1)]                               // not a multiple of four, no end
    public void A_list_that_was_changed_gives_the_time_to_nobody_it_does_not_name(byte[] order, int dated)
    {
        var (rows, r) = Parse(k =>
        {
            k.Value("0", RegfBuilder.Binary, Text("unu"));
            k.Value("1", RegfBuilder.Binary, Text("doi"));
            k.Value("MRUListEx", RegfBuilder.Binary, order);
        });
        Assert.Equal(["doi", "unu"], rows.Select(e => e.Fields["SearchedText"]).Order());
        Assert.Equal(dated, rows.Count(e => e.Time.IsKnown));
        if (dated == 1) Assert.Equal("doi", rows.Single(e => e.Time.IsKnown).Fields["SearchedText"]);
        bool good = order.Length == 4;
        Assert.Equal(!good, r.Gaps.Any(g => g.Artifact == UserActivityAnalysis.Searches && g.Reason.StartsWith("MRUListEx din")));
    }

    [Fact]
    public void Without_a_list_the_searches_are_listed_without_a_place_and_without_a_time()
    {
        var (rows, r) = Parse(k => k.Value("0", RegfBuilder.Binary, Text("unu")));
        Assert.Equal("Text căutat în File Explorer, păstrat în profilul „user” (fără loc în ordinea listei): „unu”. Nu arată ce s-a găsit sau s-a deschis.", Assert.Single(rows).Summary);
        Assert.False(rows[0].Time.IsKnown);
        Assert.Contains(r.Gaps, g => g.Artifact == UserActivityAnalysis.Searches);
    }

    [Fact]
    public void Values_written_by_somebody_else_are_cut_and_cleaned_and_open_no_row_of_a_table()
    {
        var (rows, r) = Parse(k =>
        {
            k.Value("0", RegfBuilder.Binary, new byte[] { (byte)'a', 0, (byte)'b', 0, (byte)'c' });   // odd, without an end
            k.Value("1", RegfBuilder.Binary, new byte[0]);
            k.Value("2", RegfBuilder.Binary, Text("x\u202efals\u0001\r\nrând;nou, „închis”"));
            k.Value("3", RegfBuilder.Binary, Text(new string('ș', 512 * 1024)));
            k.Value("4", RegfBuilder.Binary, Text("=HYPERLINK(\"http://exemplu.example\")"));
            k.Value("5", RegfBuilder.Binary, new byte[] { 0, 0, 65, 0 });
            k.Value("nume", RegfBuilder.Binary, Text("nu este o căutare"));
            k.Value("MRUListEx", RegfBuilder.Binary, Order(0, 1, 2, 3, 4, 5, End));
        });
        Assert.Equal(4, rows.Count);
        Assert.Equal("ab", rows[0].Fields["SearchedText"]);
        Assert.All(rows, e => { Assert.DoesNotContain(e.Summary, char.IsControl); Assert.DoesNotContain('\u202e', e.Summary); Assert.True(e.Summary.Length < 800); });
        Assert.Equal(2, rows[1].Summary.Count(c => c is '„') );   // the quotes of the profile and of the text, none from the text
        Assert.Contains("ș…”", rows[2].Summary);
        Assert.Contains(r.Gaps, g => g.Reason == "2 căutări din Explorer nu au putut fi citite (valoare goală sau fără text)");
        var csv = Path.Combine(_dir, "t.csv");
        TimelineCsv.Write(csv, rows);
        Assert.Equal(rows.Count, TimelineCsv.Read(csv).Count);
    }

    [Fact]
    public void A_damaged_key_is_a_gap()
    {
        // the list of the values leads out of the file
        var (rows, r) = Parse(k => k.Value("0", RegfBuilder.Binary, Text("unu")), change: bytes =>
        {
            int at = bytes.AsSpan().IndexOf("WordWheelQuery"u8);
            Assert.True(at > 0);
            BitConverter.GetBytes(0x7FFFFF00).CopyTo(bytes, at - 0x4C + 0x28);
        });
        Assert.Empty(rows);
        Assert.Contains(r.Gaps, g => g.Artifact == UserActivityAnalysis.Searches && g.Status != EvidenceStatus.Success);
    }

    [Fact]
    public void A_list_of_a_hundred_thousand_numbers_is_read_once()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (rows, r) = Parse(k =>
        {
            k.Value("0", RegfBuilder.Binary, Text("unu"));
            k.Value("MRUListEx", RegfBuilder.Binary, Order([.. Enumerable.Repeat(0u, 100_000)]));
        });
        Assert.Single(rows);
        Assert.Single(r.Gaps, g => g.Artifact == UserActivityAnalysis.Searches);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), clock.Elapsed.ToString());
    }

    [Fact]
    public void More_searches_than_the_limit_are_said()
    {
        var (rows, r) = Parse(k =>
        {
            for (int i = 0; i < UserActivity.MaxSearches + 2; i++) k.Value(i.ToString(), RegfBuilder.Binary, Text("t" + i));
            k.Value("MRUListEx", RegfBuilder.Binary, Order([.. Enumerable.Range(0, UserActivity.MaxSearches + 2).Select(i => (uint)i), End]));
        });
        Assert.Equal(UserActivity.MaxSearches, rows.Count);
        Assert.Contains(r.Gaps, g => g.Reason == "peste 2.000 de căutări în Explorer; restul nu au fost citite");
    }

    [Fact]
    public void The_hive_of_a_service_says_nothing_about_a_person()
    {
        var row = Assert.Single(Parse(k => { k.Value("0", RegfBuilder.Binary, Text("unu")); k.Value("MRUListEx", RegfBuilder.Binary, Order(0, End)); }, @"C:\Windows\ServiceProfiles\LocalService\NTUSER.DAT").Rows);
        Assert.Equal("Text căutat în File Explorer, păstrat într-un registru de utilizator despre care nu se știe al cui este (poziția 1 în listă): „unu”. Nu arată ce s-a găsit sau s-a deschis.", row.Summary);
        Assert.Equal("", row.User);
    }

    /// <summary>A search is the free text of a person: no pattern would find „Ionescu divorț”, so all of it is hidden, in a case just analysed and in a reopened one.</summary>
    [Fact]
    public void The_masked_output_hides_every_word_that_was_searched()
    {
        var (rows, _) = Parse(k =>
        {
            k.Value("0", RegfBuilder.Binary, Text("Ionescu divorț"));
            k.Value("1", RegfBuilder.Binary, Text("salariu: „Maria” 192.0.2.7"));
            k.Value("MRUListEx", RegfBuilder.Binary, Order(1, 0, End));
        }, @"C:\Users\stoenescu\NTUSER.DAT");
        var csv = Path.Combine(_dir, "timeline.csv");
        TimelineCsv.Write(csv, rows);
        foreach (var timeline in new[] { rows, TimelineCsv.Read(csv) })
        {
            var masker = PiiMasker.FromTimeline(timeline);
            Assert.Equal(["Text căutat în File Explorer, păstrat în profilul „Utilizator-1” (poziția 1 în listă): „[ascuns]”. Nu arată ce s-a găsit sau s-a deschis.",
                          "Text căutat în File Explorer, păstrat în profilul „Utilizator-1” (poziția 2 în listă): „[ascuns]”. Nu arată ce s-a găsit sau s-a deschis."], timeline.Select(e => masker.Mask(e).Summary));
            foreach (var m in timeline.Select(masker.Mask))
            {
                Assert.All(new[] { "Ionescu", "divorț", "Maria", "salariu", "stoenescu" }, s => Assert.DoesNotContain(s, m.Summary + m.User + m.Locator + string.Join("|", m.Fields.Values), StringComparison.OrdinalIgnoreCase));
                Assert.Equal(m.Summary, masker.Mask(m.Summary));
            }
            // a sentence cut in the middle, as a table cell cuts it, hides the rest too
            Assert.EndsWith("„[ascuns]", masker.Mask(timeline[1].Summary[..(timeline[1].Summary.IndexOf("Ionescu") + 9)]));
        }
    }

    [Fact]
    public void The_page_of_the_activity_lists_the_searches_and_never_reads_them_as_paths()
    {
        var (rows, _) = Parse(k => { k.Value("0", RegfBuilder.Binary, Text(@"E:\clasificat\plan")); k.Value("MRUListEx", RegfBuilder.Binary, Order(0, End)); });
        var report = UserActivityAnalysis.Analyze(rows, [new ClassifiedRoot(@"E:\clasificat", [])], ["E"]);
        var i = Assert.Single(report.Items);
        Assert.Equal((@"E:\clasificat\plan", "Căutări în Explorer (WordWheelQuery)", "ora ultimei scrieri a cheii WordWheelQuery: se aplică doar celei mai noi căutări", "—", false), (i.Path, i.SourceLabel, i.TimeMeaning, i.Relevance, i.IsRelevant));
        Assert.Contains("Coș de reciclare 0, căutări în Explorer 1)", report.Summary);
    }
}
