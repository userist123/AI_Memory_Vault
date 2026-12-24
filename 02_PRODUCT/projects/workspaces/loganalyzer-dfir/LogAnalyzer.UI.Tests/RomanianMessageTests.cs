using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests;

/// <summary>
/// An event exported without its XML has only its message, in the language of the station that wrote it. The same fact is judged the same in English and in Romanian, and a
/// message whose labels are not known is told as unread, never as an event without that data. The Romanian texts are written after those of Windows, not taken from an export.
/// </summary>
public sealed class RomanianMessageTests
{
    private static ParsedEvent InRomanian(ParsedEvent e, string message)
    {
        e.Message = message;
        e.XmlData = "";
        return e;
    }

    private static string Service(string file, string start = "pornire automată") =>
        $"Un serviciu a fost instalat în sistem.\r\n\r\nNume serviciu:  Actualizare\r\nNume fișier serviciu:  {file}\r\nTip serviciu:  serviciu în mod utilizator\r\nTip pornire serviciu:  {start}\r\nCont serviciu:  LocalSystem";

    [Theory]
    [InlineData("fișier")]
    [InlineData("fişier")]   // the older texts, with a cedilla
    [InlineData("fisier")]   // an export that lost the marks
    public void A_new_service_is_judged_the_same_in_both_languages(string spelled)
    {
        const string file = @"C:\Users\Public\upd.exe";
        var english = EventRules.Judge(WindowsEvents.MessageOnly(WindowsEvents.ServiceInstalled("Actualizare", file)))!;
        var romanian = EventRules.Judge(InRomanian(WindowsEvents.ServiceInstalled("Actualizare", file), Service(file).Replace("fișier", spelled)))!;
        Assert.Equal("Medium", english.Severity);
        Assert.Equal((english.Title, english.Severity, english.Technique, english.Seen, english.Plain), (romanian.Title, romanian.Severity, romanian.Technique, romanian.Seen, romanian.Plain));
        Assert.Contains($"cu fișierul „{file}”", romanian.Seen);
    }

    [Fact]
    public void How_a_service_starts_is_read_in_romanian()
    {
        const string file = @"C:\Program Files\X\x.exe";
        string Plain(string start) => EventRules.Judge(InRomanian(WindowsEvents.ServiceInstalled("Actualizare", file), Service(file, start)))!.Plain;
        Assert.Contains("care pornește singur programul", Plain("pornire automată"));
        Assert.Contains("care folosește programul", Plain("pornire la cerere"));
        Assert.Contains("care folosește programul", Plain("dezactivat"));
    }

    [Fact]
    public void A_service_that_stops_the_antivirus_is_seen_in_a_romanian_message() =>
        Assert.Contains("Comandă de oprire sau dezactivare a unui serviciu Microsoft Defender",
            EventRules.Judge(InRomanian(WindowsEvents.ServiceInstalled("x", "x"), Service("cmd /c sc stop WinDefend"))) is { } j ? j.Title + j.Seen : "");

    [Fact]
    public void A_message_in_an_unknown_language_is_told_as_unread()
    {
        var german = EventRules.Judge(InRomanian(WindowsEvents.ServiceInstalled("x", "x"), "Im System wurde ein Dienst installiert.\r\n\r\nDienstname:  x\r\nDienstdateiname:  C:\\Users\\Public\\upd.exe"))!;
        Assert.Contains("mesajul evenimentului nu a putut fi citit în această limbă", german.Seen);
        Assert.Contains("citiți calea lui în textul evenimentului", german.Caution);
        var withoutPath = WindowsEvents.ServiceInstalled("x", "x");
        withoutPath.XmlData = withoutPath.XmlData!.Replace("<Data Name='ImagePath'>x</Data>", "");
        Assert.Contains("lipsește din datele evenimentului", EventRules.Judge(withoutPath)!.Seen);
        foreach (var e in new[] { german, EventRules.Judge(withoutPath)! }) Assert.DoesNotContain("nu arată fișierul", e.Explanation);
    }

    [Fact]
    public void A_started_program_and_who_started_it_are_read_from_a_romanian_message()
    {
        var e = InRomanian(WindowsEvents.Started("x", "x"),
            "A fost creat un proces nou.\r\n\r\nSubiect creator:\r\n\tID de securitate:\t\tLAB\\ana\r\n\tNume cont:\t\tana\r\n\tDomeniu cont:\t\tLAB\r\n\r\nSubiect țintă:\r\n\tNume cont:\t\t-\r\n\r\n" +
            "Informații proces:\r\n\tNume proces nou:\tC:\\Windows\\System32\\sc.exe\r\n\tNume proces creator:\tC:\\Windows\\explorer.exe\r\n\tLinie de comandă proces:\tsc stop WinDefend\r\n");
        Assert.Equal("ana", EventFacts.ActorName(e));
        Assert.Equal("Comandă de oprire sau dezactivare a unui serviciu Microsoft Defender", EventRules.Judge(e)!.Title);
        Assert.Contains("explorer.exe", EventRules.Judge(e)!.Seen);
    }

    [Theory]
    [InlineData("Se creează textul blocului de script (1 din 1):", "ID bloc de script: ", false)]
    [InlineData("Se creează textul blocului de script (2 din 3):", "ID bloc de script: ", true)]
    [InlineData("Skriptblocktext wird erstellt (1 von 1):", "ScriptBlock-ID: ", false)]
    public void A_script_is_read_from_a_message_in_any_language(string first, string id, bool continued)
    {
        var e = InRomanian(WindowsEvents.Script("x"), $"{first}\r\nGet-Date\r\nStop-Service WinDefend\r\n\r\n{id}00000000-0000-0000-0000-000000000001\r\nCale: ");
        var script = EventFacts.Script(e)!;
        Assert.Equal(("Get-Date\nStop-Service WinDefend", continued), (script.Text, script.Continued));
        Assert.Contains("Comandă de oprire sau dezactivare a unui serviciu Microsoft Defender", EventRules.Judge(e)!.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("text")]
    [InlineData("(1 din 1):")]
    [InlineData("Text (unu din unu):\r\nx")]
    [InlineData("Text (1 din 1):")]
    public void A_message_without_a_script_gives_none(string message) => Assert.Null(EventFacts.Script(InRomanian(WindowsEvents.Script("x"), message)));
}
