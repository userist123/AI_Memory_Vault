using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>One record with a character XML does not allow keeps its data; it never ends the reading of the log.</summary>
public sealed class EvtxRecordXmlTests
{
    private static string Event(string data) =>
        $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Level>3</Level></System><EventData><Data Name='ScriptBlockText'>{data}</Data></EventData></Event>";

    [Theory]
    [InlineData("a\u001b[31mb")]
    [InlineData("a&#27;[31mb")]
    [InlineData("a&#x1B;[31mb")]
    public void A_forbidden_character_is_replaced_and_the_record_is_counted(string data)
    {
        var fields = new Dictionary<string, string>();
        Assert.Equal(EvtxParser.XmlOutcome.Cleaned, EvtxParser.ReadFields(() => Event(data), fields));
        Assert.Equal("a\uFFFD[31mb", fields["ScriptBlockText"]);
    }

    [Fact]
    public void A_lone_surrogate_is_replaced()   // built at run time: an attribute cannot carry one
    {
        var fields = new Dictionary<string, string>();
        Assert.Equal(EvtxParser.XmlOutcome.Cleaned, EvtxParser.ReadFields(() => Event("a" + (char)0xD800 + "b"), fields));
        Assert.Equal("a\uFFFDb", fields["ScriptBlockText"]);
    }

    [Fact]
    public void Normal_text_is_untouched_and_broken_xml_is_named()
    {
        var fields = new Dictionary<string, string>();
        Assert.Equal(EvtxParser.XmlOutcome.Clean, EvtxParser.ReadFields(() => Event("x &amp;#27; &#10; 😀"), fields));
        Assert.Equal("x &#27; \n 😀", fields["ScriptBlockText"]);
        Assert.Equal(EvtxParser.XmlOutcome.Unreadable, EvtxParser.ReadFields(() => "<Event>", fields));
        var problems = new EvtxParser.RecordProblems();
        Assert.Null(problems.Gap("x.evtx"));
        problems.Lost.Add("record 7");
        Assert.Contains("record 7", problems.Gap("x.evtx")!.Reason);
    }
}
