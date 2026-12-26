using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A file can be named so that a table shows another name than it has: „raport‹U+202E›fdp.exe” is drawn „raportexe.pdf”. The reports take such characters out and name them; the tables and the
/// detail sheet of the investigation write them out where they stand. The rows keep the original.
/// </summary>
[Collection(GlobalStateCollection.Name)]   // PlainStory.CurrentPersonOf: a users register loaded by another test would tell the stored sentences again
public sealed class VisibleTextOnScreensTests : IDisposable
{
    private readonly Func<string, string?>? _personOf = PlainStory.CurrentPersonOf;
    public VisibleTextOnScreensTests() { if (_personOf is not null) PlainStory.CurrentPersonOf = null; }
    public void Dispose() { if (PlainStory.CurrentPersonOf != _personOf) PlainStory.CurrentPersonOf = _personOf; }

    private static string Shown(System.Windows.Data.IValueConverter converter, object? text) => (string)converter.Convert(text!, typeof(string), "", CultureInfo.InvariantCulture);

    [Fact]
    public void A_name_that_turns_the_line_around_is_written_out()
    {
        Assert.Equal(@"C:\Lucru\raport⟨U+202E⟩fdp.exe", Shown(VisibleTextConverter.Instance, "C:\\Lucru\\raport\u202Efdp.exe"));
        Assert.Equal("", Shown(VisibleTextConverter.Instance, null));
    }

    [Fact]
    public void A_summary_loses_its_password_and_its_hidden_characters()
    {
        var shown = Shown(SecretFreeConverter.Instance, "net use \\\\srv\\a /user:ana test-Parola1 \u202Etxt");
        Assert.DoesNotContain("test-Parola1", shown);
        Assert.EndsWith("⟨U+202E⟩txt", shown);
    }

    /// <summary>„Ce s-a întâmplat”, „Proces”, „Sursă” and the reasons are made by their own converters: they hold names of the evidence too (R29-5).</summary>
    [Fact]
    public void The_columns_that_make_their_own_text_write_hidden_characters_out()
    {
        const string turned = "raport\u202Efdp.exe", shown = "raport⟨U+202E⟩fdp.exe";
        var finding = new Finding { FindingId = "F-1", RuleId = "R-1", Title = "t", Description = "d", Plain = $"Cineva a pornit programul {turned}." };
        Assert.Equal($"Cineva a pornit programul {shown}.", Shown(PlainStoryConverter.Instance, finding));
        // with a users register the sentence is told again, from the title: it goes through the same place
        PlainStory.CurrentPersonOf = _ => null;
        Assert.Equal($"S-a observat: program ascuns: {shown}.", Shown(PlainStoryConverter.Instance, new Finding { FindingId = "F-2", RuleId = "R-1", Title = $"program ascuns: {turned}", Description = "d", Plain = "x" }));
        TimelineEvent Row(string source) => new() { Time = Timestamp.Unknown(), Source = source, EvidenceId = "E-1", Process = turned, Summary = "s" };
        Assert.Equal(shown, Shown(TimelineProgramConverter.Instance, Row("EventLog:Security")));
        Assert.Equal(shown, Shown(TimelineProgramConverter.Instance, Row("LNK")));   // a document that hides as a program is still shown as it is
        Assert.Equal($"Jurnalul Windows „{shown}”", Shown(TimelineSourceConverter.Instance, "EventLog:" + turned));
    }

    /// <summary>
    /// Every text column of the case page writes hidden characters out, or is made from a time, a number or the words of the program. A new column that is bound without one of these converters
    /// fails here, until somebody has looked where its text comes from.
    /// </summary>
    [Fact]
    public void No_column_of_the_case_page_shows_a_text_that_nobody_looked_at()
    {
        string[] neutral = ["VisibleText", "SecretFree", "PlainStory", "TimelineProgram", "TimelineSource", "AntiForensicReason"];
        string[] words = ["SeverityText", "ClassificationWording", "StandardStateLabel", "BookmarkMark", "AirGapAuthorized", "ChecklistStatusText", "TaskStatusText"];   // one of a few words, or a sign
        // numbers, codes and words of the program; the texts of the two tables of counts are made neutral where the rows are made (LogonSummary, EventCounts)
        string[] looked = ["RuleId", "StartLocalText", "EndLocalText", "StateText", "ApplicationVersion", "CollectorCount", "ItemCount", "VerificationText", "Title, Mode=OneWay", "Version", "StatusText", "ManifestShort",
            "Kind.Log", "Kind.Provider", "Kind.EventId", "Kind.CountText", "Meaning", "Account", "From", "Kind", "Result", "CountText", "Report.Machine", "SignatureStatus", "Report.Indicators.Count", "EvidenceId", "Sid",
            "Logons", "FailedLogons", "SourceLabel", "TimeText", "TimeMeaning", "Origin.EvidenceId", "Type", "Direction", "Relation", "Classification", "Confidence", "Technique", "ResultRomanian", "Evidence.Count", "Attack",
            "Id", "SeverityText", "DecisionText", "FindingId", "TaskId", "WhenLocal", "RunId", "Inputs", "Findings", "Integrity"];
        var xaml = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Views", "InvestigationView.xaml"));
        var bindings = Regex.Matches(xaml, @"<DataGridTextColumn\s[^>]*?\sBinding=""(?<b>[^""]+)""").Select(m => m.Groups["b"].Value).ToList();
        Assert.Equal(Regex.Matches(xaml, @"<DataGridTextColumn\s").Count, bindings.Count);
        Assert.True(bindings.Count > 100, bindings.Count.ToString(CultureInfo.InvariantCulture));
        Assert.All(bindings, b =>
        {
            if (b.StartsWith("{local:TableTime ", StringComparison.Ordinal)) return;
            if (Regex.Match(b, @"Converter=\{x:Static local:(?<c>\w+?)Converter\.Instance\}\}$") is { Success: true } made) { Assert.Contains(made.Groups["c"].Value, neutral.Concat(words)); return; }
            Assert.Contains(b, looked.Select(m => "{Binding " + m + "}"));
        });
    }

    /// <summary>
    /// The columns filled with names, paths and sentences of the evidence; a new one that is bound without a converter fails here. „Colector” holds the words of the program.
    /// </summary>
    [Theory]
    [InlineData("InvestigationView.xaml", "OriginalName|DisplayName|NameHistory|User|Path|Who|Detail|Label|OtherLabel|Title|Description|Summary")]
    [InlineData("GenericDetailWindow.xaml", "Value|Summary")]
    public void The_columns_with_text_of_the_evidence_write_hidden_characters_out(string view, string members)
    {
        var xaml = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Views", view));
        var columns = Regex.Matches(xaml, $@"<DataGridTextColumn (?!Header=""Colector"")[^>]*Binding=""\{{Binding (?<m>{members})(?<rest>[^""]*)""");
        Assert.True(columns.Count >= 2);
        Assert.All(columns, c => Assert.Matches(@"^, Converter=\{x:Static (local|views):(VisibleText|SecretFree)Converter\.Instance\}\}$", c.Groups["rest"].Value));
    }
}
