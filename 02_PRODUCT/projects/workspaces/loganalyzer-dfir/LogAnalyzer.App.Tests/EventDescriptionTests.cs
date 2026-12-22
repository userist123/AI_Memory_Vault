using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The text of an event on the log page. When Windows has a description it is that one, unchanged; when it has none the row carries the values of the event, so that a search finds them, and
/// says why. What is not installed is asked once: a log of 150,000 events whose program had been removed spent 28 of 49 seconds on questions Windows had already answered.
/// </summary>
public sealed class EventDescriptionTests
{
    private const string Head = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Proba'/><EventID Qualifiers='0'>1003</EventID><Computer>LAB-PC</Computer></System>";
    private static string Classic(params string[] values) => Head + "<EventData>" + string.Concat(values.Select(v => $"<Data>{v}</Data>")) + "</EventData></Event>";
    private static string Named(params (string Name, string Value)[] values) => Head + "<EventData>" + string.Concat(values.Select(v => $"<Data Name='{v.Name}'>{v.Value}</Data>")) + "</EventData></Event>";
    private static readonly (string?, bool) None = (null, true);

    [Fact]
    public void The_description_of_Windows_stays_as_it_is()
    {
        var texts = new EventDescriptions();
        Assert.Equal("Un cont a fost conectat.\r\n\r\nSubiect:\t-", texts.For("P", 1, 0, null, Classic("x"), () => ("Un cont a fost conectat.\r\n\r\nSubiect:\t-", false), () => throw new InvalidOperationException("not asked")));
    }

    [Fact]
    public void Without_a_description_the_row_carries_the_values_and_says_why()
    {
        var texts = new EventDescriptions();
        Assert.Equal("Descrierea acestui eveniment nu este instalată pe această stație. Date: Cont=proba7; Fișier=C:\\Lucru\\document 5.docx",
            texts.For("P", 1, 0, null, Named(("Cont", "proba7"), ("Fișier", "C:\\Lucru\\document 5.docx"), ("Gol", ""), ("Lipsă", "-")), () => None, () => true));
        Assert.Equal("Descrierea acestui eveniment nu este instalată pe această stație. Date: valoarea întâi; a doua",
            texts.For("P", 2, null, 16384, Classic("valoarea întâi", "a doua"), () => None, () => true));
        // an answer that says nothing about what is installed is told as what it is
        Assert.Equal("Windows nu a dat descrierea acestui eveniment. Date: A=1", texts.For("P", 3, 0, null, Named(("A", "1")), () => (null, false), () => true));
        Assert.Equal("Windows nu a dat descrierea acestui eveniment. Date: A=1", texts.For("P", 4, 0, null, Named(("A", "1")), () => ("", false), () => true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<Event><System><EventID>4103</EventID></System></Event>")]
    [InlineData("<Event><System/><EventData/></Event>")]
    [InlineData("<Event><System/><EventData></EventData></Event>")]
    [InlineData("<Event><System/><EventData><Data Name='A'></Data><Data>-</Data><Binary></Binary></EventData></Event>")]
    [InlineData("not xml")]
    public void An_event_without_values_keeps_its_number(string xml) => Assert.Equal("Event ID 4103", new EventDescriptions().For("P", 4103, 0, null, xml, () => None, () => true));

    [Fact]
    public void What_is_not_installed_is_asked_once_for_each_kind_of_event()
    {
        var texts = new EventDescriptions();
        int asked = 0, opened = 0;
        string Text(string provider, int id, int? version, int? qualifiers) => texts.For(provider, id, version, qualifiers, Classic("v" + asked), () => { asked++; return None; }, () => { opened++; return true; });
        for (int i = 0; i < 50; i++) Text("P", 1000, 0, 0);
        Assert.Equal((1, 1), (asked, opened));
        Text("P", 1001, 0, 0); Text("P", 1000, 1, 0); Text("P", 1000, 0, 16384); Text("P", 1000, null, null);      // each of them may have a text of its own
        Assert.Equal((5, 1), (asked, opened));
        Text("Q", 1000, 0, 0);
        Assert.Equal((6, 2), (asked, opened));
        Assert.StartsWith(EventDescriptions.NotInstalled, Text("P", 1000, 0, 0));      // the answer that is kept says the same, with the values of this event
        Assert.Equal(6, asked);
    }

    [Fact]
    public void A_provider_whose_texts_cannot_be_opened_is_asked_once_for_all_its_events()
    {
        var texts = new EventDescriptions();
        int asked = 0, opened = 0;
        for (int id = 1; id <= 50; id++)
            Assert.Equal($"{EventDescriptions.NotInstalled} Date: {id}", texts.For(id % 2 == 0 ? "Plecat" : "plecat", id, 0, null, Classic(id.ToString()), () => { asked++; return None; }, () => { opened++; return false; }));
        Assert.Equal((1, 1), (asked, opened));
    }

    [Fact]
    public void A_question_that_failed_or_an_empty_text_is_asked_again()
    {
        var texts = new EventDescriptions();
        int asked = 0;
        string Text(string? answer) => texts.For("P", 1, 0, null, Classic("v"), () => { asked++; return (answer, false); }, () => throw new InvalidOperationException("nothing was said about the provider"));
        Text(null); Text("");
        Assert.Equal("textul", Text("textul"));     // an insertion that was empty in one event has a value in the next
        Assert.Equal(3, asked);
    }

    [Fact]
    public void The_readers_of_a_file_share_what_Windows_has_answered()
    {
        var texts = new EventDescriptions();
        int asked = 0;
        Parallel.For(0, 4000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
            Assert.EndsWith($"Date: {i}", texts.For("P", i % 5, 0, null, Classic(i.ToString()), () => { Interlocked.Increment(ref asked); return None; }, () => true)));
        Assert.InRange(asked, 5, 5 * 4);            // at most each reader once, when they ask at the same moment
    }

    [Fact]
    public void Values_are_read_from_UserData_too_and_on_one_line()
    {
        Assert.Equal("SubjectUserName=user; SubjectDomainName=LAB-PC", EventValues.Of("<Event><System/><UserData><LogFileCleared xmlns='http://manifests.microsoft.com/win/2004/08/windows/eventlog'>\r\n  <SubjectUserName>user</SubjectUserName>\r\n  <SubjectDomainName>LAB-PC</SubjectDomainName>\r\n</LogFileCleared></UserData></Event>"));
        Assert.Equal("Script=linia unu linia doi; A & B <c>", EventValues.Of(Head + "<EventData><Data Name='Script'>linia unu\r\n\t linia doi \r\n</Data><Data>A &amp; B &lt;c&gt;</Data></EventData></Event>"));
        // the System part says nothing about what happened; the bytes of an older event are counted, not shown: 16 of them would look like the hash of a file
        Assert.Equal("disc; date binare, 16 octeți", EventValues.Of(Head + "<EventData><Data>disc</Data><Binary>0F000400010000000000000000000000</Binary></EventData></Event>"));
        // Windows writes a value as it is, with characters XML does not allow
        Assert.Equal("A=cu semn; B=2", EventValues.Of(Head + "<EventData><Data Name='A'>cu\u0001semn</Data><Data Name='B'>2</Data></EventData></Event>"));
        Assert.Equal("A=cu semn 𝛀; B=2", EventValues.Of(Head + "<EventData><Data Name='A'>cu&#x1;semn 𝛀</Data><Data Name='B'>2</Data></EventData></Event>"));
    }

    [Fact]
    public void At_most_600_characters_of_values_are_shown_and_a_cut_is_said()
    {
        var fits = new string('a', EventValues.Most - 2);
        Assert.Equal("N=" + fits, EventValues.Of(Named(("N", fits))));
        Assert.Equal("N= …", EventValues.Of(Named(("N", fits + "a"))));       // one word: nothing of it is shown instead of a part that means something else
        for (int length = 480; length < 700; length += 7)
        {
            var said = EventValues.Of(Named(("Primul", new string('a', length)), ("Comanda", "powershell.exe -enc " + new string('B', 400)), ("Ultimul", "z")));
            Assert.InRange(said.Length, 1, EventValues.Most);
            Assert.EndsWith(" …", said);
            Assert.DoesNotContain("Ultimul", said);
        }
        var words = string.Join(' ', Enumerable.Range(0, 400).Select(i => "cuvânt" + i));
        var cut = EventValues.Of(Named(("Text", words)));
        Assert.InRange(cut.Length, EventValues.Most - 12, EventValues.Most);
        Assert.StartsWith(cut[..^2], "Text=" + words + " ");
        Assert.EndsWith(" ", ("Text=" + words)[..(cut.Length - 1)]);          // it ends where a word ends
    }

    [Fact]
    public void A_cut_never_makes_an_address_or_a_hash_the_event_does_not_have()
    {
        // the indicators of the session are looked for in the messages of the alerts
        const string address = "10.20.30.124", hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        for (int before = 520; before < 610; before++)
            foreach (var value in new[] { address, hash })
            {
                var message = new EventDescriptions().For("P", 1, 0, null, Named(("A", new string('x', before)), ("B", value)), () => None, () => true);
                var issue = new DetectedIssue { Title = "t" };
                var matches = new EventMatches();
                matches.Add(new ParsedEvent { Message = message });
                matches.AttachTo(issue);
                Assert.All(SessionIndicators.Collect([issue]).Indicators, i => Assert.Equal(value, i.Value));
            }
    }
}
